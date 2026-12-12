using DeskCast.Core.Models;

namespace DeskCast.Core.Services;

/// <summary>
/// Контекст окна для проверки правил показа кнопки переноса на другой монитор.
/// </summary>
public sealed record TitleButtonWindowContext
{
    public bool IsFeatureEnabled { get; init; }
    public bool IsSuspended { get; init; }
    public int MonitorCount { get; init; }
    public bool IsMoveSizeActive { get; init; }
    public bool IsNotificationStateBlocking { get; init; }
    public bool IsOwnProcess { get; init; }
    public bool IsVisible { get; init; }
    public bool IsMinimized { get; init; }
    public bool IsCloaked { get; init; }
    public bool IsToolWindow { get; init; }
    public bool IsNoActivate { get; init; }
    public bool HasOwnerWithoutAppWindow { get; init; }
    public bool HasCaption { get; init; }
    public bool HasThickFrame { get; init; }
    public bool IsMaximized { get; init; }
    public bool IsTargetElevated { get; init; }
    public bool IsCurrentProcessElevated { get; init; }
    public string ClassName { get; init; } = string.Empty;
    public string ProcessName { get; init; } = string.Empty;
    public WindowRect RawBounds { get; init; } = new();
    public WindowRect VisibleBounds { get; init; } = new();
    public WindowRect MonitorBounds { get; init; } = new();
    public WindowRect MonitorWorkArea { get; init; } = new();
    public double ScaleFactor { get; init; } = 1.0;
    public IReadOnlyCollection<string> ExcludedProcesses { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Чистые правила видимости кнопки переноса окна на другой монитор без Win32-зависимостей.
/// </summary>
public static class TitleButtonVisibilityRules
{
    private static readonly HashSet<string> ExcludedClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "MultitaskingViewFrame",
        "ForegroundStaging",
        "ApplicationManager_DesktopShellWindow",
        "Xaml_WindowedPopupClass",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "#32768"
    };

    public static bool ShouldShowButton(TitleButtonWindowContext ctx)
    {
        return TryEvaluate(ctx, out _);
    }

    public static bool TryEvaluate(TitleButtonWindowContext ctx, out string reason)
    {
        if (!ctx.IsFeatureEnabled) { reason = "disabled"; return false; }
        if (ctx.IsSuspended) { reason = "suspended"; return false; }
        if (ctx.MonitorCount < 2) { reason = "monitors<2"; return false; }
        if (ctx.IsMoveSizeActive) { reason = "movesize"; return false; }
        if (ctx.IsNotificationStateBlocking) { reason = "notification_blocking"; return false; }
        if (ctx.IsOwnProcess) { reason = "own_process"; return false; }
        if (!ctx.IsVisible) { reason = "not_visible"; return false; }
        if (ctx.IsMinimized) { reason = "minimized"; return false; }
        if (ctx.IsCloaked) { reason = "cloaked"; return false; }
        if (ctx.IsToolWindow) { reason = "tool_window"; return false; }
        if (ctx.IsNoActivate) { reason = "no_activate"; return false; }
        if (ctx.HasOwnerWithoutAppWindow) { reason = "owned"; return false; }

        if (ctx.IsTargetElevated && !ctx.IsCurrentProcessElevated)
        {
            reason = "elevated";
            return false;
        }

        if (string.IsNullOrWhiteSpace(ctx.ClassName) || ExcludedClassNames.Contains(ctx.ClassName))
        {
            reason = "excluded_class";
            return false;
        }

        if (IsProcessExcluded(ctx.ProcessName, ctx.ExcludedProcesses))
        {
            reason = "excluded_process";
            return false;
        }

        if (ctx.VisibleBounds.IsEmpty)
        {
            reason = "too_small";
            return false;
        }

        double scale = Math.Max(0.5, ctx.ScaleFactor);
        int minW = (int)Math.Round(280 * scale);
        int minH = (int)Math.Round(120 * scale);
        if (ctx.VisibleBounds.Width < minW || ctx.VisibleBounds.Height < minH)
        {
            reason = "too_small";
            return false;
        }

        if (IsFullscreenWindow(
                ctx.RawBounds,
                ctx.VisibleBounds,
                ctx.MonitorBounds,
                ctx.MonitorWorkArea,
                ctx.IsMaximized,
                ctx.HasCaption,
                ctx.HasThickFrame))
        {
            reason = "fullscreen";
            return false;
        }

        reason = "ok";
        return true;
    }

    public static bool IsFullscreenWindow(
        WindowRect rawBounds,
        WindowRect visibleBounds,
        WindowRect monitorBounds,
        WindowRect monitorWorkArea,
        bool isMaximized,
        bool hasCaption,
        bool hasThickFrame)
    {
        if (monitorBounds.IsEmpty)
        {
            return false;
        }

        bool coversMonitor = CoversBounds(visibleBounds, monitorBounds) || CoversBounds(rawBounds, monitorBounds);
        if (!coversMonitor)
        {
            return false;
        }

        bool taskbarPresent = !monitorWorkArea.IsEmpty &&
                              (monitorWorkArea.Left != monitorBounds.Left ||
                               monitorWorkArea.Top != monitorBounds.Top ||
                               monitorWorkArea.Right != monitorBounds.Right ||
                               monitorWorkArea.Bottom != monitorBounds.Bottom);

        if (taskbarPresent)
        {
            return true;
        }

        return !isMaximized && (!hasCaption || !hasThickFrame);
    }

    public static bool IsProcessExcluded(string processName, IReadOnlyCollection<string> excludedProcesses)
    {
        if (string.IsNullOrWhiteSpace(processName) || excludedProcesses.Count == 0)
        {
            return false;
        }

        string normalizedTarget = NormalizeProcessName(processName);
        foreach (string item in excludedProcesses)
        {
            if (string.Equals(NormalizeProcessName(item), normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static string NormalizeProcessName(string processName)
    {
        string trimmed = processName.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;
    }

    private static bool CoversBounds(WindowRect windowRect, WindowRect monitorBounds)
    {
        if (windowRect.IsEmpty)
        {
            return false;
        }

        const int tolerance = 2;
        return windowRect.Left <= monitorBounds.Left + tolerance &&
               windowRect.Top <= monitorBounds.Top + tolerance &&
               windowRect.Right >= monitorBounds.Right - tolerance &&
               windowRect.Bottom >= monitorBounds.Bottom - tolerance;
    }
}
