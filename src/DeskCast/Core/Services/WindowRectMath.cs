using DeskCast.Core.Models;

namespace DeskCast.Core.Services;

/// <summary>
/// Чистая математика расчёта координат окон, DWM-компенсации и выбора монитора.
/// </summary>
public static class WindowRectMath
{
    /// <summary>
    /// Компенсирует невидимые DWM-рамки, вычисляя точный прямоугольник для SetWindowPos
    /// так, чтобы видимые границы окна совпали с targetVisible.
    /// </summary>
    public static WindowRect CalculateCompensatedBounds(
        WindowRect targetVisible,
        WindowRect currentRaw,
        WindowRect currentVisible)
    {
        if (currentRaw.IsEmpty || currentVisible.IsEmpty)
        {
            return targetVisible.Clone();
        }

        int padLeft = Math.Max(0, currentVisible.Left - currentRaw.Left);
        int padTop = Math.Max(0, currentVisible.Top - currentRaw.Top);
        int padRight = Math.Max(0, currentRaw.Right - currentVisible.Right);
        int padBottom = Math.Max(0, currentRaw.Bottom - currentVisible.Bottom);

        return new WindowRect(
            targetVisible.Left - padLeft,
            targetVisible.Top - padTop,
            targetVisible.Width + padLeft + padRight,
            targetVisible.Height + padTop + padBottom);
    }

    /// <summary>
    /// На Windows 10 убирает 1–2 px полупрозрачного внешнего контура рамки из DWMWA_EXTENDED_FRAME_BOUNDS,
    /// ориентируясь на клиентскую область (GetClientRect + ClientToScreen).
    /// На Windows 11 (build >= 22000) возвращает чистый DWMWA_EXTENDED_FRAME_BOUNDS без 1px-подрезки.
    /// </summary>
    public static WindowRect ResolveOpaqueVisibleBounds(
        WindowRect rawBounds,
        WindowRect dwmVisibleBounds,
        WindowRect? clientScreenBounds,
        bool hasStandardCaptionFrame = false,
        bool isWindows11 = false)
    {
        if (isWindows11 ||
            rawBounds.IsEmpty ||
            dwmVisibleBounds.IsEmpty ||
            clientScreenBounds is null ||
            clientScreenBounds.IsEmpty)
        {
            return dwmVisibleBounds.Clone();
        }

        int padLeft = Math.Max(0, dwmVisibleBounds.Left - rawBounds.Left);
        int padRight = Math.Max(0, rawBounds.Right - dwmVisibleBounds.Right);
        int padBottom = Math.Max(0, rawBounds.Bottom - dwmVisibleBounds.Bottom);

        int cliOffsetLeft = clientScreenBounds.Left - dwmVisibleBounds.Left;
        int cliOffsetRight = dwmVisibleBounds.Right - clientScreenBounds.Right;
        int cliOffsetBottom = dwmVisibleBounds.Bottom - clientScreenBounds.Bottom;

        int extraLeft = padLeft > 0 && cliOffsetLeft is >= 1 and <= 2 ? cliOffsetLeft : 0;
        int extraRight = padRight > 0 && cliOffsetRight is >= 1 and <= 2 ? cliOffsetRight : 0;
        int extraBottom = padBottom > 0 && cliOffsetBottom is >= 1 and <= 2 ? cliOffsetBottom : 0;
        int extraTop = hasStandardCaptionFrame &&
                       extraLeft == 1 &&
                       extraRight == 1 &&
                       rawBounds.Top == dwmVisibleBounds.Top
            ? 1
            : 0;

        if (extraLeft == 0 && extraRight == 0 && extraBottom == 0 && extraTop == 0)
        {
            return dwmVisibleBounds.Clone();
        }

        int left = dwmVisibleBounds.Left + extraLeft;
        int top = dwmVisibleBounds.Top + extraTop;
        int right = dwmVisibleBounds.Right - extraRight;
        int bottom = dwmVisibleBounds.Bottom - extraBottom;

        if (right <= left || bottom <= top)
        {
            return dwmVisibleBounds.Clone();
        }

        return WindowRect.FromEdges(left, top, right, bottom);
    }

    /// <summary>
    /// Вычисляет корректирующий внешний прямоугольник для SetWindowPos,
    /// если фактические видимые границы (DWM) отличаются от целевых на 1–2 px.
    /// </summary>
    public static bool TryCalculateCorrectionBounds(
        WindowRect targetVisible,
        WindowRect actualRaw,
        WindowRect actualVisible,
        out WindowRect correctedRaw)
    {
        if (actualRaw.IsEmpty || actualVisible.IsEmpty)
        {
            correctedRaw = targetVisible.Clone();
            return false;
        }

        int deltaLeft = targetVisible.Left - actualVisible.Left;
        int deltaTop = targetVisible.Top - actualVisible.Top;
        int deltaWidth = targetVisible.Width - actualVisible.Width;
        int deltaHeight = targetVisible.Height - actualVisible.Height;

        if (deltaLeft == 0 && deltaTop == 0 && deltaWidth == 0 && deltaHeight == 0)
        {
            correctedRaw = actualRaw.Clone();
            return false;
        }

        correctedRaw = new WindowRect(
            actualRaw.Left + deltaLeft,
            actualRaw.Top + deltaTop,
            Math.Max(1, actualRaw.Width + deltaWidth),
            Math.Max(1, actualRaw.Height + deltaHeight));
        return true;
    }

    /// <summary>
    /// Вычисляет корректирующий внешний прямоугольник только для позиции Left/Top (без изменения размера),
    /// чтобы окна с дискретным шагом размера (например, консоль) прижимались к краю ровно в 0 px.
    /// </summary>
    public static bool TryCalculatePositionCorrectionBounds(
        WindowRect targetVisible,
        WindowRect actualRaw,
        WindowRect actualVisible,
        out WindowRect correctedRaw)
    {
        if (actualRaw.IsEmpty || actualVisible.IsEmpty)
        {
            correctedRaw = targetVisible.Clone();
            return false;
        }

        int deltaLeft = targetVisible.Left - actualVisible.Left;
        int deltaTop = targetVisible.Top - actualVisible.Top;

        if (deltaLeft == 0 && deltaTop == 0)
        {
            correctedRaw = actualRaw.Clone();
            return false;
        }

        correctedRaw = new WindowRect(
            actualRaw.Left + deltaLeft,
            actualRaw.Top + deltaTop,
            actualRaw.Width,
            actualRaw.Height);
        return true;
    }

    /// <summary>
    /// Выбирает целевой монитор по цепочке:
    /// MonitorDeviceId -> MonitorDeviceName -> совпадение ориентации и разрешения -> основной монитор.
    /// </summary>
    public static MonitorInfo? ResolveTargetMonitor(
        WindowSnapshot snapshot,
        IReadOnlyList<MonitorInfo> monitors)
    {
        if (monitors.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.MonitorDeviceId))
        {
            var byId = monitors.FirstOrDefault(m =>
                string.Equals(m.DeviceId, snapshot.MonitorDeviceId, StringComparison.OrdinalIgnoreCase));
            if (byId is not null)
            {
                return byId;
            }
        }

        if (!string.IsNullOrWhiteSpace(snapshot.MonitorDeviceName))
        {
            var byName = monitors.FirstOrDefault(m =>
                string.Equals(m.DeviceName, snapshot.MonitorDeviceName, StringComparison.OrdinalIgnoreCase));
            if (byName is not null)
            {
                return byName;
            }
        }

        if (snapshot.MonitorWidth > 0 && snapshot.MonitorHeight > 0)
        {
            var byGeometry = monitors.FirstOrDefault(m =>
                m.Orientation == snapshot.MonitorOrientation &&
                m.Bounds.Width == snapshot.MonitorWidth &&
                m.Bounds.Height == snapshot.MonitorHeight);
            if (byGeometry is not null)
            {
                return byGeometry;
            }
        }

        return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }

    /// <summary>
    /// Адаптирует целевые координаты окна к рабочей области выбранного монитора.
    /// Если монитор соответствует сохранённой геометрии, возвращает исходные координаты с проверкой видимости.
    /// </summary>
    public static WindowRect AdaptRectToMonitor(WindowSnapshot snapshot, MonitorInfo targetMonitor)
    {
        WindowRect src = snapshot.VisibleBounds;
        WindowRect work = targetMonitor.WorkArea.IsEmpty ? targetMonitor.Bounds : targetMonitor.WorkArea;

        bool exactMonitorMatch =
            (!string.IsNullOrWhiteSpace(snapshot.MonitorDeviceId) &&
             string.Equals(snapshot.MonitorDeviceId, targetMonitor.DeviceId, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(snapshot.MonitorDeviceName) &&
             string.Equals(snapshot.MonitorDeviceName, targetMonitor.DeviceName, StringComparison.OrdinalIgnoreCase));

        bool sameResolution =
            snapshot.MonitorWidth == targetMonitor.Bounds.Width &&
            snapshot.MonitorHeight == targetMonitor.Bounds.Height &&
            snapshot.MonitorOrientation == targetMonitor.Orientation;

        if (exactMonitorMatch && sameResolution && !src.IsEmpty)
        {
            return ClampToWorkArea(src, work);
        }

        int minW = Math.Min(240, work.Width);
        int minH = Math.Min(180, work.Height);

        // Новые снимки (v1.2+): точное пропорциональное масштабирование относительно сохранённой рабочей области исходного монитора.
        if (snapshot.MonitorWorkArea is { IsEmpty: false } srcWork)
        {
            int srcWidth = src.Width > 0 ? src.Width : srcWork.Width / 2;
            int srcHeight = src.Height > 0 ? src.Height : srcWork.Height / 2;

            double widthRatio = (double)srcWidth / srcWork.Width;
            double heightRatio = (double)srcHeight / srcWork.Height;

            int scaledWidth = Math.Clamp((int)Math.Round(widthRatio * work.Width), minW, work.Width);
            int scaledHeight = Math.Clamp((int)Math.Round(heightRatio * work.Height), minH, work.Height);

            double relX = Math.Clamp((double)(src.Left - srcWork.Left) / srcWork.Width, 0.0, 1.0);
            double relY = Math.Clamp((double)(src.Top - srcWork.Top) / srcWork.Height, 0.0, 1.0);

            int scaledLeft = Math.Clamp(
                work.Left + (int)Math.Round(relX * work.Width),
                work.Left,
                Math.Max(work.Left, work.Right - scaledWidth));
            int scaledTop = Math.Clamp(
                work.Top + (int)Math.Round(relY * work.Height),
                work.Top,
                Math.Max(work.Top, work.Bottom - scaledHeight));

            return new WindowRect(scaledLeft, scaledTop, scaledWidth, scaledHeight);
        }

        // Безопасный fallback для старых снимков v1.1.0 без MonitorWorkArea (без ошибочного деления координат).
        int width = Math.Clamp(src.Width > 0 ? src.Width : work.Width / 2, minW, work.Width);
        int height = Math.Clamp(src.Height > 0 ? src.Height : work.Height / 2, minH, work.Height);

        int left;
        int top;
        if (snapshot.MonitorWidth > 0 &&
            snapshot.MonitorHeight > 0 &&
            src.Left >= 0 &&
            src.Left < snapshot.MonitorWidth &&
            src.Top >= 0 &&
            src.Top < snapshot.MonitorHeight)
        {
            int relX = (int)Math.Round((double)src.Left / snapshot.MonitorWidth * work.Width);
            int relY = (int)Math.Round((double)src.Top / snapshot.MonitorHeight * work.Height);
            left = Math.Clamp(work.Left + relX, work.Left, Math.Max(work.Left, work.Right - width));
            top = Math.Clamp(work.Top + relY, work.Top, Math.Max(work.Top, work.Bottom - height));
        }
        else
        {
            left = Math.Clamp(src.Left, work.Left, Math.Max(work.Left, work.Right - width));
            top = Math.Clamp(src.Top, work.Top, Math.Max(work.Top, work.Bottom - height));
        }

        return new WindowRect(left, top, width, height);
    }

    private static WindowRect ClampToWorkArea(WindowRect rect, WindowRect work)
    {
        int width = Math.Min(Math.Max(rect.Width, 200), work.Width);
        int height = Math.Min(Math.Max(rect.Height, 150), work.Height);
        int left = Math.Clamp(rect.Left, work.Left, Math.Max(work.Left, work.Right - width));
        int top = Math.Clamp(rect.Top, work.Top, Math.Max(work.Top, work.Bottom - height));
        return new WindowRect(left, top, width, height);
    }

    /// <summary>
    /// Возвращает следующий монитор по кругу в стабильном порядке слева направо (затем сверху вниз).
    /// </summary>
    public static MonitorInfo? GetNextMonitor(MonitorInfo currentMonitor, IReadOnlyList<MonitorInfo> monitors)
    {
        if (monitors.Count < 2)
        {
            return null;
        }

        var ordered = monitors
            .OrderBy(m => m.Bounds.Left)
            .ThenBy(m => m.Bounds.Top)
            .ThenBy(m => m.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int currentIndex = ordered.FindIndex(m => IsSameMonitor(m, currentMonitor));
        if (currentIndex < 0)
        {
            return ordered[0];
        }

        return ordered[(currentIndex + 1) % ordered.Count];
    }

    /// <summary>
    /// Адаптирует геометрию обычного окна при переносе на другой монитор с сохранением пропорций
    /// или аккуратным вписыванием при смене ориентации (Landscape ↔ Portrait).
    /// </summary>
    public static WindowRect AdaptWindowForTargetMonitor(
        WindowRect currentVisibleBounds,
        MonitorInfo sourceMonitor,
        MonitorInfo targetMonitor)
    {
        WindowRect srcWork = sourceMonitor.WorkArea.IsEmpty ? sourceMonitor.Bounds : sourceMonitor.WorkArea;
        WindowRect dstWork = targetMonitor.WorkArea.IsEmpty ? targetMonitor.Bounds : targetMonitor.WorkArea;

        int minW = Math.Min(240, dstWork.Width);
        int minH = Math.Min(180, dstWork.Height);

        int srcWidth = currentVisibleBounds.Width > 0 ? currentVisibleBounds.Width : srcWork.Width / 2;
        int srcHeight = currentVisibleBounds.Height > 0 ? currentVisibleBounds.Height : srcWork.Height / 2;

        int targetWidth;
        int targetHeight;

        if (sourceMonitor.Orientation == targetMonitor.Orientation && !srcWork.IsEmpty)
        {
            double widthRatio = (double)srcWidth / srcWork.Width;
            double heightRatio = (double)srcHeight / srcWork.Height;
            targetWidth = Math.Clamp((int)Math.Round(widthRatio * dstWork.Width), minW, dstWork.Width);
            targetHeight = Math.Clamp((int)Math.Round(heightRatio * dstWork.Height), minH, dstWork.Height);

            double relX = srcWork.Width > srcWidth
                ? Math.Clamp((double)(currentVisibleBounds.Left - srcWork.Left) / (srcWork.Width - srcWidth), 0.0, 1.0)
                : 0.0;
            double relY = srcWork.Height > srcHeight
                ? Math.Clamp((double)(currentVisibleBounds.Top - srcWork.Top) / (srcWork.Height - srcHeight), 0.0, 1.0)
                : 0.0;

            int freeX = Math.Max(0, dstWork.Width - targetWidth);
            int freeY = Math.Max(0, dstWork.Height - targetHeight);

            int sameOriLeft = dstWork.Left + (int)Math.Round(relX * freeX);
            int sameOriTop = dstWork.Top + (int)Math.Round(relY * freeY);

            return new WindowRect(sameOriLeft, sameOriTop, targetWidth, targetHeight);
        }

        // При смене ориентации (Landscape ↔ Portrait) сохраняем естественный размер, если он помещается,
        // иначе аккуратно вписываем с комфортным отступом и центрируем в WorkArea целевого монитора.
        const int comfortMargin = 40;

        if (srcWidth <= dstWork.Width - comfortMargin)
        {
            targetWidth = Math.Max(minW, srcWidth);
        }
        else if (dstWork.Width > minW + comfortMargin * 2)
        {
            targetWidth = dstWork.Width - comfortMargin * 2;
        }
        else
        {
            targetWidth = Math.Clamp(srcWidth, minW, dstWork.Width);
        }

        if (srcHeight <= dstWork.Height - comfortMargin)
        {
            targetHeight = Math.Max(minH, srcHeight);
        }
        else if (dstWork.Height > minH + comfortMargin * 2)
        {
            targetHeight = dstWork.Height - comfortMargin * 2;
        }
        else
        {
            targetHeight = Math.Clamp(srcHeight, minH, dstWork.Height);
        }

        int centeredLeft = dstWork.Left + Math.Max(0, (dstWork.Width - targetWidth) / 2);
        int centeredTop = dstWork.Top + Math.Max(0, (dstWork.Height - targetHeight) / 2);

        return new WindowRect(centeredLeft, centeredTop, targetWidth, targetHeight);
    }

    private static bool IsSameMonitor(MonitorInfo a, MonitorInfo b)
    {
        if (!string.IsNullOrWhiteSpace(a.DeviceId) && !string.IsNullOrWhiteSpace(b.DeviceId))
        {
            return string.Equals(a.DeviceId, b.DeviceId, StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(a.DeviceName) && !string.IsNullOrWhiteSpace(b.DeviceName))
        {
            return string.Equals(a.DeviceName, b.DeviceName, StringComparison.OrdinalIgnoreCase);
        }

        return a.Bounds.Left == b.Bounds.Left &&
               a.Bounds.Top == b.Bounds.Top &&
               a.Bounds.Width == b.Bounds.Width &&
               a.Bounds.Height == b.Bounds.Height;
    }
}
