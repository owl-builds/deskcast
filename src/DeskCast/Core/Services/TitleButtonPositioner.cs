using System.Diagnostics;
using DeskCast.Core.Models;
using DeskCast.Core.Native;

namespace DeskCast.Core.Services;

/// <summary>
/// Чистый расчёт экранных координат кнопки переноса окна с поиском свободного участка HTCAPTION
/// через WM_NCHITTEST и валидацией DWMWA_CAPTION_BUTTON_BOUNDS.
/// </summary>
public static class TitleButtonPositioner
{
    public const int MaxHitTestProbes = 20;
    public const int MaxHitTestScanMs = 25;
    /// <summary>
    /// Упаковывает экранные координаты (включая отрицательные на вторичных мониторах) в LPARAM для WM_NCHITTEST
    /// без знакового расширения на x64.
    /// </summary>
    public static nint PackHitTestLParam(int screenX, int screenY)
    {
        uint packed = ((uint)(screenY & 0xFFFF) << 16) | (uint)(screenX & 0xFFFF);
        return (nint)(nuint)packed;
    }

    public static WindowRect? CalculateButtonRect(
        WindowRect rawBounds,
        WindowRect visibleBounds,
        WindowRect? captionButtonsRelativeBounds,
        bool isMaximized,
        double scaleFactor,
        int buttonWidthDip = 30,
        int buttonHeightDip = 24)
    {
        if (visibleBounds.IsEmpty || rawBounds.IsEmpty)
        {
            return null;
        }

        double scale = Math.Max(0.5, scaleFactor);
        int minWindowWidth = (int)Math.Round(280 * scale);
        if (visibleBounds.Width < minWindowWidth)
        {
            return null;
        }

        int btnW = Math.Max(22, (int)Math.Round(buttonWidthDip * scale));
        int btnH = Math.Max(18, (int)Math.Round(buttonHeightDip * scale));

        int x;
        int y;

        if (IsValidCaptionButtonBounds(rawBounds, visibleBounds, captionButtonsRelativeBounds, scale))
        {
            WindowRect cap = captionButtonsRelativeBounds!;
            int capScreenLeft = rawBounds.Left + cap.Left;
            int capScreenTop = isMaximized
                ? Math.Max(visibleBounds.Top, rawBounds.Top + cap.Top)
                : rawBounds.Top + cap.Top;
            int gap = Math.Max(4, (int)Math.Round(8 * scale));

            x = capScreenLeft - gap - btnW;
            y = capScreenTop + Math.Max(0, (cap.Height - btnH) / 2);
        }
        else
        {
            int fallbackRightInset = (int)Math.Round(144 * scale);
            int topInset = (int)Math.Round(4 * scale);

            x = visibleBounds.Right - fallbackRightInset - btnW;
            y = visibleBounds.Top + topInset;
        }

        int minAllowedLeft = visibleBounds.Left + (int)Math.Round(60 * scale);
        if (x < minAllowedLeft || x + btnW > visibleBounds.Right - 4)
        {
            return null;
        }

        int minY = visibleBounds.Top + 2;
        int maxY = Math.Max(minY, visibleBounds.Bottom - btnH - 2);
        y = Math.Clamp(y, minY, maxY);

        return new WindowRect(x, y, btnW, btnH);
    }

    /// <summary>
    /// Ищет первый непрерывный свободный участок заголовка (HTCAPTION) справа налево левее системных кнопок,
    /// чтобы не перекрывать кастомные кнопки и панели в браузерах/IDE/Electron.
    /// Если свободный участок HTCAPTION не найден, использует безопасный fallback-отступ.
    /// </summary>
    public static WindowRect? FindCaptionButtonPlacement(
        WindowRect rawBounds,
        WindowRect visibleBounds,
        WindowRect? captionButtonsRelativeBounds,
        bool isMaximized,
        double scaleFactor,
        Func<int, int, int> hitTestProvider,
        int buttonWidthDip = 30,
        int buttonHeightDip = 24)
    {
        return FindCaptionButtonPlacement(
            rawBounds,
            visibleBounds,
            captionButtonsRelativeBounds,
            isMaximized,
            scaleFactor,
            hitTestProvider,
            out _,
            buttonWidthDip,
            buttonHeightDip);
    }

    /// <summary>
    /// Ищет первый непрерывный свободный участок заголовка (HTCAPTION) справа налево левее системных кнопок
    /// с безопасным fallback-отступом, если WM_NCHITTEST не вернул HTCAPTION.
    /// </summary>
    public static WindowRect? FindCaptionButtonPlacement(
        WindowRect rawBounds,
        WindowRect visibleBounds,
        WindowRect? captionButtonsRelativeBounds,
        bool isMaximized,
        double scaleFactor,
        Func<int, int, int> hitTestProvider,
        out bool usedFallback,
        int buttonWidthDip = 30,
        int buttonHeightDip = 24)
    {
        usedFallback = false;

        if (visibleBounds.IsEmpty || rawBounds.IsEmpty)
        {
            return null;
        }

        double scale = Math.Max(0.5, scaleFactor);
        int minWindowWidth = (int)Math.Round(280 * scale);
        if (visibleBounds.Width < minWindowWidth)
        {
            return null;
        }

        int btnW = Math.Max(22, (int)Math.Round(buttonWidthDip * scale));
        int btnH = Math.Max(18, (int)Math.Round(buttonHeightDip * scale));
        int requiredWidth = btnW + (int)Math.Round(12 * scale);
        int marginRight = Math.Max(4, (int)Math.Round(6 * scale));
        int step = Math.Max(12, (int)Math.Round(14 * scale));

        int minSafeScanY = visibleBounds.Top + (int)Math.Round((isMaximized ? 14 : 16) * scale);
        int scanStartRight;
        int titleCenterY;

        if (IsValidCaptionButtonBounds(rawBounds, visibleBounds, captionButtonsRelativeBounds, scale))
        {
            WindowRect cap = captionButtonsRelativeBounds!;
            int capScreenLeft = rawBounds.Left + cap.Left;
            int capScreenTop = isMaximized
                ? Math.Max(visibleBounds.Top, rawBounds.Top + cap.Top)
                : rawBounds.Top + cap.Top;

            scanStartRight = capScreenLeft - (int)Math.Round(6 * scale);
            titleCenterY = Math.Max(minSafeScanY, capScreenTop + cap.Height / 2);
        }
        else
        {
            scanStartRight = visibleBounds.Right - (int)Math.Round(140 * scale);
            titleCenterY = minSafeScanY;
        }

        int scanMinLeft = visibleBounds.Left + (int)Math.Round(60 * scale);
        int scanRange = scanStartRight - scanMinLeft;
        if (scanRange >= requiredWidth)
        {
            int? runRight = null;
            int runLeft = 0;
            int probeCount = 0;
            bool aborted = false;
            var sw = Stopwatch.StartNew();

            for (int x = scanStartRight; x >= scanMinLeft && probeCount < MaxHitTestProbes; x -= step)
            {
                if (probeCount > 0 && sw.ElapsedMilliseconds >= MaxHitTestScanMs)
                {
                    aborted = true;
                    break;
                }

                probeCount++;
                int hit = hitTestProvider(x, titleCenterY);
                if (hit == int.MinValue)
                {
                    // Окно не отвечает или истёк таймаут WM_NCHITTEST — немедленно уходим в fallback.
                    aborted = true;
                    break;
                }

                if (hit == NativeConstants.HTCAPTION)
                {
                    if (runRight is null)
                    {
                        runRight = x;
                    }

                    runLeft = x;
                    if (runRight.Value - runLeft >= requiredWidth)
                    {
                        WindowRect? placement = BuildPlacement(runRight.Value, marginRight, btnW, btnH, titleCenterY, scanMinLeft, visibleBounds);
                        if (placement is not null)
                        {
                            return placement;
                        }
                    }
                }
                else
                {
                    if (runRight is not null && runRight.Value - runLeft >= requiredWidth)
                    {
                        WindowRect? placement = BuildPlacement(runRight.Value, marginRight, btnW, btnH, titleCenterY, scanMinLeft, visibleBounds);
                        if (placement is not null)
                        {
                            return placement;
                        }
                    }

                    runRight = null;
                }
            }

            if (!aborted && runRight is not null && runRight.Value - runLeft >= requiredWidth)
            {
                WindowRect? placement = BuildPlacement(runRight.Value, marginRight, btnW, btnH, titleCenterY, scanMinLeft, visibleBounds);
                if (placement is not null)
                {
                    return placement;
                }
            }
        }

        usedFallback = true;
        return CalculateButtonRect(
            rawBounds,
            visibleBounds,
            captionButtonsRelativeBounds,
            isMaximized,
            scaleFactor,
            buttonWidthDip,
            buttonHeightDip);
    }

    private static WindowRect? BuildPlacement(
        int runRight,
        int marginRight,
        int btnW,
        int btnH,
        int titleCenterY,
        int minAllowedLeft,
        WindowRect visibleBounds)
    {
        int x = runRight - marginRight - btnW;
        if (x < minAllowedLeft || x + btnW > visibleBounds.Right - 4)
        {
            return null;
        }

        int minY = visibleBounds.Top + 2;
        int maxY = Math.Max(minY, visibleBounds.Bottom - btnH - 2);
        int y = Math.Clamp(titleCenterY - btnH / 2, minY, maxY);
        return new WindowRect(x, y, btnW, btnH);
    }

    private static bool IsValidCaptionButtonBounds(
        WindowRect rawBounds,
        WindowRect visibleBounds,
        WindowRect? captionBounds,
        double scale)
    {
        if (captionBounds is null || captionBounds.IsEmpty)
        {
            return false;
        }

        int minCapWidth = (int)Math.Round(90 * scale);
        int minCapHeight = (int)Math.Round(16 * scale);
        if (captionBounds.Width < minCapWidth || captionBounds.Height < minCapHeight)
        {
            return false;
        }

        int maxCapBottom = Math.Max(rawBounds.Height / 2, (int)Math.Round(120 * scale));
        if (captionBounds.Top < 0 || captionBounds.Bottom > maxCapBottom)
        {
            return false;
        }

        int screenRight = rawBounds.Left + captionBounds.Right;
        int screenLeft = rawBounds.Left + captionBounds.Left;
        int midpoint = visibleBounds.Left + visibleBounds.Width / 2;

        return screenLeft >= midpoint && screenRight <= visibleBounds.Right + 16;
    }
}
