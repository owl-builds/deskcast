using DeskCast.Core.Models;
using DeskCast.Core.Services;
using Xunit;

namespace DeskCast.Tests;

public sealed class WindowRectMathTests
{
    [Fact]
    public void CalculateCompensatedBounds_AddsDwmInvisibleBorders()
    {
        // Типичные невидимые рамки Windows 10/11: 7px слева, справа и снизу, 0 сверху.
        var targetVisible = new WindowRect(0, 0, 1280, 1400);
        var currentRaw = new WindowRect(100 - 7, 100, 800 + 14, 600 + 7);
        var currentVisible = new WindowRect(100, 100, 800, 600);

        WindowRect compensated = WindowRectMath.CalculateCompensatedBounds(targetVisible, currentRaw, currentVisible);

        Assert.Equal(-7, compensated.Left);
        Assert.Equal(0, compensated.Top);
        Assert.Equal(1294, compensated.Width);
        Assert.Equal(1407, compensated.Height);
    }

    [Fact]
    public void TryCalculatePositionCorrectionBounds_FixesOnePixelLeftTopGapWithoutChangingSize()
    {
        var targetVisible = new WindowRect(-1080, 0, 1080, 940);
        var actualRaw = new WindowRect(-1086, 0, 1090, 938);
        var actualVisible = new WindowRect(-1079, 1, 1076, 931);

        bool needsFix = WindowRectMath.TryCalculatePositionCorrectionBounds(
            targetVisible,
            actualRaw,
            actualVisible,
            out WindowRect correctedRaw);

        Assert.True(needsFix);
        Assert.Equal(-1087, correctedRaw.Left);
        Assert.Equal(-1, correctedRaw.Top);
        Assert.Equal(1090, correctedRaw.Width);
        Assert.Equal(938, correctedRaw.Height);
    }

    [Fact]
    public void ResolveTargetMonitor_PrefersDeviceId_ThenName_ThenGeometry_ThenPrimary()
    {
        var primary = new MonitorInfo
        {
            DeviceId = "DEV_1",
            DeviceName = @"\\.\DISPLAY1",
            Bounds = new WindowRect(0, 0, 2560, 1440),
            Orientation = MonitorOrientation.Landscape,
            IsPrimary = true
        };
        var vertical = new MonitorInfo
        {
            DeviceId = "DEV_2",
            DeviceName = @"\\.\DISPLAY2",
            Bounds = new WindowRect(2560, 0, 1080, 1920),
            Orientation = MonitorOrientation.Portrait,
            IsPrimary = false
        };
        var monitors = new List<MonitorInfo> { primary, vertical };

        // 1. Поиск по DeviceId (даже если DeviceName изменился).
        var snapById = new WindowSnapshot
        {
            MonitorDeviceId = "DEV_2",
            MonitorDeviceName = @"\\.\DISPLAY9"
        };
        Assert.Same(vertical, WindowRectMath.ResolveTargetMonitor(snapById, monitors));

        // 2. Поиск по DeviceName, если DeviceId пуст/изменился.
        var snapByName = new WindowSnapshot
        {
            MonitorDeviceId = "UNKNOWN",
            MonitorDeviceName = @"\\.\DISPLAY2"
        };
        Assert.Same(vertical, WindowRectMath.ResolveTargetMonitor(snapByName, monitors));

        // 3. Поиск по ориентации и разрешению.
        var snapByGeometry = new WindowSnapshot
        {
            MonitorDeviceId = "UNKNOWN",
            MonitorDeviceName = @"\\.\DISPLAY9",
            MonitorOrientation = MonitorOrientation.Portrait,
            MonitorWidth = 1080,
            MonitorHeight = 1920
        };
        Assert.Same(vertical, WindowRectMath.ResolveTargetMonitor(snapByGeometry, monitors));

        // 4. Фолбэк на основной монитор.
        var snapFallback = new WindowSnapshot
        {
            MonitorDeviceId = "UNKNOWN",
            MonitorDeviceName = @"\\.\DISPLAY9",
            MonitorOrientation = MonitorOrientation.Portrait,
            MonitorWidth = 900,
            MonitorHeight = 1600
        };
        Assert.Same(primary, WindowRectMath.ResolveTargetMonitor(snapFallback, monitors));
    }

    [Fact]
    public void AdaptRectToMonitor_ClampsToWorkArea_WhenTargetMonitorIsSmaller()
    {
        var target = new MonitorInfo
        {
            DeviceId = "DEV_SMALL",
            DeviceName = @"\\.\DISPLAY1",
            Bounds = new WindowRect(0, 0, 1920, 1080),
            WorkArea = new WindowRect(0, 0, 1920, 1040),
            Orientation = MonitorOrientation.Landscape,
            IsPrimary = true
        };

        var snapshot = new WindowSnapshot
        {
            MonitorDeviceId = "OLD_DEV",
            MonitorDeviceName = @"\\.\DISPLAY2",
            MonitorOrientation = MonitorOrientation.Landscape,
            MonitorWidth = 2560,
            MonitorHeight = 1440,
            VisibleBounds = new WindowRect(0, 0, 2200, 1200)
        };

        WindowRect adapted = WindowRectMath.AdaptRectToMonitor(snapshot, target);

        Assert.True(adapted.Width <= target.WorkArea.Width);
        Assert.True(adapted.Height <= target.WorkArea.Height);
        Assert.True(adapted.Left >= target.WorkArea.Left);
        Assert.True(adapted.Top >= target.WorkArea.Top);
    }

    [Fact]
    public void TryCalculateCorrectionBounds_FixesOneOrTwoPixelGap()
    {
        var targetVisible = new WindowRect(960, 0, 960, 1040);
        // Фактически окно сдвинулось на +1 px по Left и на 2 px уже по Width.
        var actualRaw = new WindowRect(954, 0, 972, 1047);
        var actualVisible = new WindowRect(961, 0, 958, 1040);

        bool needsCorrection = WindowRectMath.TryCalculateCorrectionBounds(
            targetVisible,
            actualRaw,
            actualVisible,
            out WindowRect correctedRaw);

        Assert.True(needsCorrection);
        Assert.Equal(953, correctedRaw.Left);
        Assert.Equal(0, correctedRaw.Top);
        Assert.Equal(974, correctedRaw.Width);
        Assert.Equal(1047, correctedRaw.Height);
    }

    [Fact]
    public void TryCalculateCorrectionBounds_ReturnsFalse_WhenVisibleMatchesTarget()
    {
        var targetVisible = new WindowRect(0, 0, 960, 1040);
        var actualRaw = new WindowRect(-7, 0, 974, 1047);
        var actualVisible = new WindowRect(0, 0, 960, 1040);

        bool needsCorrection = WindowRectMath.TryCalculateCorrectionBounds(
            targetVisible,
            actualRaw,
            actualVisible,
            out WindowRect correctedRaw);

        Assert.False(needsCorrection);
        Assert.Equal(actualRaw.Left, correctedRaw.Left);
        Assert.Equal(actualRaw.Width, correctedRaw.Width);
    }

    [Fact]
    public void ResolveOpaqueVisibleBounds_TrimsOnePixelWindows10TranslucentBorderWhenDwmPaddingPresent()
    {
        // Реальные числа Windows 10 (CabinetWClass / Chrome_WidgetWin_1):
        // RAW отстоит от DWM на 7 px, а непрозрачная клиентская область — ещё на 1 px глубже по Left/Right/Bottom.
        var raw = new WindowRect(-7, 0, 974, 1047);
        var dwm = new WindowRect(0, 0, 960, 1040);
        var client = new WindowRect(1, 0, 958, 1039);

        WindowRect opaque = WindowRectMath.ResolveOpaqueVisibleBounds(raw, dwm, client);

        Assert.Equal(1, opaque.Left);
        Assert.Equal(0, opaque.Top);
        Assert.Equal(959, opaque.Right);
        Assert.Equal(1039, opaque.Bottom);
    }

    [Fact]
    public void ResolveOpaqueVisibleBounds_LeavesBoundsUnchangedWithoutDwmPadOrWithLargeClientInset()
    {
        // Без DWM-тени (pad=0) или при большом внутреннем отступе (> 2 px) границы не меняются.
        var rawNoPad = new WindowRect(0, 0, 960, 1040);
        var dwm = new WindowRect(0, 0, 960, 1040);
        var client = new WindowRect(1, 0, 958, 1039);

        WindowRect unchangedNoPad = WindowRectMath.ResolveOpaqueVisibleBounds(rawNoPad, dwm, client);
        Assert.Equal(dwm.Left, unchangedNoPad.Left);
        Assert.Equal(dwm.Top, unchangedNoPad.Top);
        Assert.Equal(dwm.Right, unchangedNoPad.Right);
        Assert.Equal(dwm.Bottom, unchangedNoPad.Bottom);

        var rawWithPad = new WindowRect(-7, 0, 974, 1047);
        var wideInsetClient = new WindowRect(12, 32, 936, 996);
        WindowRect unchangedWideInset = WindowRectMath.ResolveOpaqueVisibleBounds(rawWithPad, dwm, wideInsetClient);
        Assert.Equal(dwm.Left, unchangedWideInset.Left);
        Assert.Equal(dwm.Top, unchangedWideInset.Top);
        Assert.Equal(dwm.Right, unchangedWideInset.Right);
        Assert.Equal(dwm.Bottom, unchangedWideInset.Bottom);
    }

    [Fact]
    public void ResolveOpaqueVisibleBounds_TrimsTopOnePixelForStandardCaptionFrame_AndCompensatesTopMinusOne()
    {
        var raw = new WindowRect(-7, 0, 974, 1047);
        var dwm = new WindowRect(0, 0, 960, 1040);
        var client = new WindowRect(1, 31, 958, 1008);

        WindowRect opaque = WindowRectMath.ResolveOpaqueVisibleBounds(raw, dwm, client, hasStandardCaptionFrame: true);

        Assert.Equal(1, opaque.Left);
        Assert.Equal(1, opaque.Top);
        Assert.Equal(959, opaque.Right);
        Assert.Equal(1039, opaque.Bottom);

        var target = new WindowRect(0, 0, 960, 1040);
        WindowRect compensated = WindowRectMath.CalculateCompensatedBounds(target, raw, opaque);
        Assert.Equal(-1, compensated.Top);
    }

    [Fact]
    public void ResolveOpaqueVisibleBounds_LeavesTopUnchanged_WithoutCaptionFrameOrWhenRawTopDiffers()
    {
        var raw = new WindowRect(-7, 0, 974, 1047);
        var dwm = new WindowRect(0, 0, 960, 1040);
        var client = new WindowRect(1, 31, 958, 1008);

        // Без стандартной рамки (Maximized / borderless) верх не сдвигается.
        WindowRect withoutFrame = WindowRectMath.ResolveOpaqueVisibleBounds(raw, dwm, client, hasStandardCaptionFrame: false);
        Assert.Equal(0, withoutFrame.Top);

        // Если raw.Top уже отличается от dwm.Top, верхний 1 px не подрезается.
        var rawShiftedTop = new WindowRect(-7, -1, 974, 1048);
        WindowRect shiftedTop = WindowRectMath.ResolveOpaqueVisibleBounds(rawShiftedTop, dwm, client, hasStandardCaptionFrame: true);
        Assert.Equal(0, shiftedTop.Top);
    }
}
