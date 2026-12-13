using DeskCast.Core.Models;
using DeskCast.Core.Services;
using DeskCast.ViewModels;
using Xunit;

namespace DeskCast.Tests;

public sealed class MultiMonitorDpiAndWin11MathTests
{
    [Fact]
    public void ResolveOpaqueVisibleBounds_OnWindows11_PreservesDwmBoundsWithoutOnePixelCrop()
    {
        var raw = new WindowRect(-7, 0, 974, 1047);
        var dwm = new WindowRect(0, 0, 960, 1040);
        var client = new WindowRect(1, 31, 958, 1008);

        WindowRect win11WithCaption = WindowRectMath.ResolveOpaqueVisibleBounds(
            raw,
            dwm,
            client,
            hasStandardCaptionFrame: true,
            isWindows11: true);

        Assert.Equal(dwm.Left, win11WithCaption.Left);
        Assert.Equal(dwm.Top, win11WithCaption.Top);
        Assert.Equal(dwm.Right, win11WithCaption.Right);
        Assert.Equal(dwm.Bottom, win11WithCaption.Bottom);

        WindowRect win11NoCaption = WindowRectMath.ResolveOpaqueVisibleBounds(
            raw,
            dwm,
            client,
            hasStandardCaptionFrame: false,
            isWindows11: true);

        Assert.Equal(dwm.Left, win11NoCaption.Left);
        Assert.Equal(dwm.Top, win11NoCaption.Top);
        Assert.Equal(dwm.Right, win11NoCaption.Right);
        Assert.Equal(dwm.Bottom, win11NoCaption.Bottom);
    }

    [Fact]
    public void ResolveOpaqueVisibleBounds_OnWindows10_PreservesExactOnePixelBorderCompensation()
    {
        var raw = new WindowRect(-7, 0, 974, 1047);
        var dwm = new WindowRect(0, 0, 960, 1040);
        var client = new WindowRect(1, 31, 958, 1008);

        WindowRect win10 = WindowRectMath.ResolveOpaqueVisibleBounds(
            raw,
            dwm,
            client,
            hasStandardCaptionFrame: true,
            isWindows11: false);

        Assert.Equal(1, win10.Left);
        Assert.Equal(1, win10.Top);
        Assert.Equal(959, win10.Right);
        Assert.Equal(1039, win10.Bottom);
    }

    [Fact]
    public void AdaptRectToMonitor_WithMonitorWorkArea_NonMultipleOffsetAndNegativeTop_MapsProportionally()
    {
        // Снимок снят на вертикальном мониторе справа от 2560x1440 с некратным смещением Left=2560 и отрицательным Top=-420.
        var snapshot = new WindowSnapshot
        {
            MonitorDeviceId = "OLD_PORTRAIT",
            MonitorDeviceName = @"\\.\DISPLAY2",
            MonitorOrientation = MonitorOrientation.Portrait,
            MonitorWidth = 1080,
            MonitorHeight = 1920,
            MonitorWorkArea = new WindowRect(2560, -420, 1080, 1880),
            // Окно занимает нижнюю правую четверть исходного монитора: relX=0.5, relY=0.5, widthRatio=0.5, heightRatio=0.5.
            VisibleBounds = new WindowRect(2560 + 540, -420 + 940, 540, 940)
        };

        var target = new MonitorInfo
        {
            DeviceId = "NEW_MAIN",
            DeviceName = @"\\.\DISPLAY1",
            Bounds = new WindowRect(0, 0, 1920, 1080),
            WorkArea = new WindowRect(0, 0, 1920, 1040),
            Orientation = MonitorOrientation.Landscape,
            IsPrimary = true
        };

        WindowRect adapted = WindowRectMath.AdaptRectToMonitor(snapshot, target);

        Assert.Equal(960, adapted.Left);
        Assert.Equal(520, adapted.Top);
        Assert.Equal(960, adapted.Width);
        Assert.Equal(520, adapted.Height);
    }

    [Fact]
    public void AdaptRectToMonitor_WithMonitorWorkArea_OnNegativeLeftSecondaryMonitor_PreservesTopHalf()
    {
        var snapshot = new WindowSnapshot
        {
            MonitorDeviceId = "LEFT_MON",
            MonitorDeviceName = @"\\.\DISPLAY2",
            MonitorOrientation = MonitorOrientation.Portrait,
            MonitorWidth = 1080,
            MonitorHeight = 1920,
            MonitorWorkArea = new WindowRect(-1080, -300, 1080, 1880),
            VisibleBounds = new WindowRect(-1080, -300, 1080, 940)
        };

        var target = new MonitorInfo
        {
            DeviceId = "OTHER_PORTRAIT",
            DeviceName = @"\\.\DISPLAY3",
            Bounds = new WindowRect(2560, 0, 1440, 2560),
            WorkArea = new WindowRect(2560, 0, 1440, 2500),
            Orientation = MonitorOrientation.Portrait
        };

        WindowRect adapted = WindowRectMath.AdaptRectToMonitor(snapshot, target);

        Assert.Equal(2560, adapted.Left);
        Assert.Equal(0, adapted.Top);
        Assert.Equal(1440, adapted.Width);
        Assert.Equal(1250, adapted.Height);
    }

    [Fact]
    public void AdaptRectToMonitor_LegacySnapshotWithoutWorkArea_ClampsSafelyWithoutOverflow()
    {
        // Старый снимок v1.1.0 (MonitorWorkArea == null) с координатами вторичного монитора (Left=2560, Top=-420).
        var legacySnapshot = new WindowSnapshot
        {
            MonitorDeviceId = "OLD_PORTRAIT",
            MonitorDeviceName = @"\\.\DISPLAY2",
            MonitorOrientation = MonitorOrientation.Portrait,
            MonitorWidth = 1080,
            MonitorHeight = 1920,
            MonitorWorkArea = null,
            VisibleBounds = new WindowRect(2700, -420, 800, 900)
        };

        var target = new MonitorInfo
        {
            DeviceId = "NEW_MAIN",
            DeviceName = @"\\.\DISPLAY1",
            Bounds = new WindowRect(0, 0, 1920, 1080),
            WorkArea = new WindowRect(0, 0, 1920, 1040),
            Orientation = MonitorOrientation.Landscape,
            IsPrimary = true
        };

        WindowRect adapted = WindowRectMath.AdaptRectToMonitor(legacySnapshot, target);

        Assert.InRange(adapted.Left, target.WorkArea.Left, target.WorkArea.Right - adapted.Width);
        Assert.InRange(adapted.Top, target.WorkArea.Top, target.WorkArea.Bottom - adapted.Height);
        Assert.True(adapted.Right <= target.WorkArea.Right);
        Assert.True(adapted.Bottom <= target.WorkArea.Bottom);
        Assert.Equal(800, adapted.Width);
        Assert.Equal(900, adapted.Height);
    }

    [Fact]
    public void MainViewModel_AreRequiredMonitorsPresent_BlocksAutoRestoreDuringDisplayPortSleep()
    {
        var mon1 = new MonitorInfo { DeviceId = "DEV_DP1", DeviceName = @"\\.\DISPLAY1" };
        var mon2 = new MonitorInfo { DeviceId = "DEV_DP2", DeviceName = @"\\.\DISPLAY2" };

        var dualMonitorPreset = new Preset
        {
            Name = "Работа (2 экрана)",
            Windows =
            [
                new WindowSnapshot { IsEnabled = true, MonitorDeviceId = "DEV_DP1", MonitorDeviceName = @"\\.\DISPLAY1" },
                new WindowSnapshot { IsEnabled = true, MonitorDeviceId = "DEV_DP2", MonitorDeviceName = @"\\.\DISPLAY2" }
            ]
        };

        // После выхода из DisplayPort-сна виден временно только 1 монитор -> автовосстановление запрещено.
        Assert.False(MainViewModel.AreRequiredMonitorsPresent(dualMonitorPreset, [mon1]));

        // Когда оба монитора проснулись -> автовосстановление разрешено.
        Assert.True(MainViewModel.AreRequiredMonitorsPresent(dualMonitorPreset, [mon1, mon2]));
    }
}
