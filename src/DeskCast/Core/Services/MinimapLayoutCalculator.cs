using DeskCast.Core.Models;

namespace DeskCast.Core.Services;

/// <summary>
/// Чистая математика проекции мониторов (включая отрицательные координаты) и окон на холст миникарты.
/// </summary>
public static class MinimapLayoutCalculator
{
    public const double MonitorLabelHeight = 16.0;
    private const double MinWindowPx = 14.0;

    public static MinimapLayout Calculate(
        IReadOnlyList<MonitorInfo> monitors,
        IReadOnlyList<WindowSnapshot> windows,
        double canvasWidth,
        double canvasHeight,
        double padding = 10.0,
        double topLabelReserve = MonitorLabelHeight)
    {
        if (monitors.Count == 0 || canvasWidth <= 0 || canvasHeight <= 0)
        {
            return MinimapLayout.Empty;
        }

        double safeLabelReserve = Math.Clamp(topLabelReserve, 0.0, Math.Max(0.0, canvasHeight - padding * 2 - 20.0));
        double topPadding = padding + safeLabelReserve;
        double availW = Math.Max(1.0, canvasWidth - padding * 2);
        double availH = Math.Max(1.0, canvasHeight - topPadding - padding);

        int minX = monitors.Min(m => m.Bounds.Left);
        int minY = monitors.Min(m => m.Bounds.Top);
        int maxX = monitors.Max(m => m.Bounds.Right);
        int maxY = monitors.Max(m => m.Bounds.Bottom);

        double totalW = Math.Max(1.0, maxX - minX);
        double totalH = Math.Max(1.0, maxY - minY);

        double scale = Math.Min(availW / totalW, availH / totalH);
        double scaledW = totalW * scale;
        double scaledH = totalH * scale;

        double offsetX = padding + (availW - scaledW) / 2.0;
        double offsetY = topPadding + (availH - scaledH) / 2.0;

        var projectedMonitors = new List<MinimapMonitorRect>(monitors.Count);
        var monitorProjections = new Dictionary<MonitorInfo, MinimapMonitorRect>(monitors.Count);

        foreach (MonitorInfo monitor in monitors)
        {
            WindowRect b = monitor.Bounds;
            WindowRect w = monitor.WorkArea.IsEmpty ? monitor.Bounds : monitor.WorkArea;

            double mx = offsetX + (b.Left - minX) * scale;
            double my = offsetY + (b.Top - minY) * scale;
            double mw = Math.Max(1.0, b.Width * scale);
            double mh = Math.Max(1.0, b.Height * scale);

            double wx = offsetX + (w.Left - minX) * scale;
            double wy = offsetY + (w.Top - minY) * scale;
            double ww = Math.Max(1.0, w.Width * scale);
            double wh = Math.Max(1.0, w.Height * scale);

            string label = string.IsNullOrWhiteSpace(monitor.FriendlyName)
                ? monitor.DeviceName
                : monitor.FriendlyName;

            var rect = new MinimapMonitorRect(
                monitor.DeviceId,
                monitor.DeviceName,
                label,
                mx,
                my,
                mw,
                mh,
                wx,
                wy,
                ww,
                wh,
                monitor.IsPrimary,
                monitor.Orientation,
                LabelY: Math.Max(padding, my - safeLabelReserve),
                LabelHeight: safeLabelReserve);

            projectedMonitors.Add(rect);
            monitorProjections[monitor] = rect;
        }

        // Рисуем от самого нижнего окна к самому верхнему (ZOrder = 0),
        // чтобы верхние окна на схеме перекрывали нижние так же, как на экране.
        var orderedWindows = windows
            .Select((snap, index) => (Snap: snap, Index: index))
            .OrderByDescending(x => x.Snap.ZOrder)
            .ThenByDescending(x => x.Index)
            .ToList();

        var projectedWindows = new List<MinimapWindowRect>(orderedWindows.Count);
        for (int i = 0; i < orderedWindows.Count; i++)
        {
            WindowSnapshot snap = orderedWindows[i].Snap;
            MonitorInfo? targetMonitor = WindowRectMath.ResolveTargetMonitor(snap, monitors);
            if (targetMonitor is null || !monitorProjections.TryGetValue(targetMonitor, out MinimapMonitorRect? monProj))
            {
                continue;
            }

            WindowRect targetRect = snap.WindowState == SavedWindowState.Maximized
                ? (targetMonitor.WorkArea.IsEmpty ? targetMonitor.Bounds : targetMonitor.WorkArea)
                : WindowRectMath.AdaptRectToMonitor(snap, targetMonitor);

            WindowRect clamped = ClampToMonitorBounds(targetRect, targetMonitor.Bounds);

            double rx = offsetX + (clamped.Left - minX) * scale;
            double ry = offsetY + (clamped.Top - minY) * scale;
            double rw = clamped.Width * scale;
            double rh = clamped.Height * scale;

            // Гарантируем минимальный кликабельный размер, не выходя за проекцию монитора.
            double minW = Math.Min(MinWindowPx, monProj.Width);
            double minH = Math.Min(MinWindowPx, monProj.Height);
            rw = Math.Max(rw, minW);
            rh = Math.Max(rh, minH);

            if (rx + rw > monProj.X + monProj.Width)
            {
                rx = Math.Max(monProj.X, monProj.X + monProj.Width - rw);
            }

            if (ry + rh > monProj.Y + monProj.Height)
            {
                ry = Math.Max(monProj.Y, monProj.Y + monProj.Height - rh);
            }

            string subtitle = !string.IsNullOrWhiteSpace(snap.ExplorerPath)
                ? snap.ExplorerPath
                : snap.Title;

            string boundsLabel = snap.WindowState == SavedWindowState.Maximized
                ? "Развёрнуто на весь экран"
                : $"{snap.VisibleBounds.Left}, {snap.VisibleBounds.Top} • {snap.VisibleBounds.Width}×{snap.VisibleBounds.Height}";

            projectedWindows.Add(new MinimapWindowRect(
                snap.Id,
                snap.ProcessName,
                snap.Title,
                subtitle,
                monProj.Label,
                boundsLabel,
                snap.ProcessPath,
                snap.AppUserModelId,
                rx,
                ry,
                rw,
                rh,
                snap.IsEnabled,
                snap.WindowState == SavedWindowState.Maximized,
                i + 1));
        }

        return new MinimapLayout(canvasWidth, canvasHeight, scale, projectedMonitors, projectedWindows);
    }

    private static WindowRect ClampToMonitorBounds(WindowRect rect, WindowRect monitorBounds)
    {
        if (monitorBounds.IsEmpty)
        {
            return rect;
        }

        int left = Math.Clamp(rect.Left, monitorBounds.Left, monitorBounds.Right);
        int top = Math.Clamp(rect.Top, monitorBounds.Top, monitorBounds.Bottom);
        int right = Math.Clamp(rect.Right, left, monitorBounds.Right);
        int bottom = Math.Clamp(rect.Bottom, top, monitorBounds.Bottom);

        return WindowRect.FromEdges(left, top, right, bottom);
    }
}
