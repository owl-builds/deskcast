using DeskCast.Core.Models;
using DeskCast.Core.Services;
using Xunit;

namespace DeskCast.Tests;

public sealed class WindowRectMathTransferTests
{
    private static MonitorInfo PortraitLeft() => new()
    {
        DeviceId = "MON_PORTRAIT",
        DeviceName = @"\\.\DISPLAY2",
        Bounds = new WindowRect(-1080, 0, 1080, 1920),
        WorkArea = new WindowRect(-1080, 0, 1080, 1880),
        Orientation = MonitorOrientation.Portrait,
        ScaleFactor = 1.0
    };

    private static MonitorInfo LandscapeMain() => new()
    {
        DeviceId = "MON_MAIN",
        DeviceName = @"\\.\DISPLAY1",
        Bounds = new WindowRect(0, 0, 1920, 1080),
        WorkArea = new WindowRect(0, 0, 1920, 1040),
        Orientation = MonitorOrientation.Landscape,
        ScaleFactor = 1.25,
        IsPrimary = true
    };

    [Fact]
    public void GetNextMonitor_CyclesPredictablyLeftToRight()
    {
        MonitorInfo portrait = PortraitLeft();
        MonitorInfo main = LandscapeMain();
        var monitors = new[] { main, portrait };

        Assert.Equal("MON_MAIN", WindowRectMath.GetNextMonitor(portrait, monitors)?.DeviceId);
        Assert.Equal("MON_PORTRAIT", WindowRectMath.GetNextMonitor(main, monitors)?.DeviceId);
        Assert.Null(WindowRectMath.GetNextMonitor(main, [main]));
    }

    [Fact]
    public void AdaptWindowForTargetMonitor_LandscapeToPortrait_CentersAndShrinksWithComfortMarginWhenNeeded()
    {
        MonitorInfo main = LandscapeMain();
        MonitorInfo portrait = PortraitLeft();

        // Широкое окно 1400x800 на горизонтальном мониторе переносится на вертикальный шириной 1080.
        // По ширине не помещается -> уменьшается с отступом 40 px по краям (1080 - 80 = 1000), по высоте сохраняется (800),
        // и центрируется строго по центру WorkArea вертикального монитора.
        var current = new WindowRect(200, 100, 1400, 800);
        WindowRect adapted = WindowRectMath.AdaptWindowForTargetMonitor(current, main, portrait);

        Assert.Equal(1000, adapted.Width);
        Assert.Equal(800, adapted.Height);
        Assert.Equal(portrait.WorkArea.Left + 40, adapted.Left);
        Assert.Equal(portrait.WorkArea.Top + (portrait.WorkArea.Height - 800) / 2, adapted.Top);
    }

    [Fact]
    public void AdaptWindowForTargetMonitor_PortraitToLandscape_CentersWindowRegardlessOfOldOffset()
    {
        MonitorInfo portrait = PortraitLeft();
        MonitorInfo main = LandscapeMain();

        // Окно 900x700 у левого/верхнего края вертикального монитора переносится на горизонтальный (1920x1040):
        // размер сохраняется (помещается с запасом > 40 px) и окно ставится строго по центру WorkArea.
        var current = new WindowRect(-1070, 30, 900, 700);
        WindowRect adapted = WindowRectMath.AdaptWindowForTargetMonitor(current, portrait, main);

        Assert.Equal(900, adapted.Width);
        Assert.Equal(700, adapted.Height);
        Assert.Equal(main.WorkArea.Left + (main.WorkArea.Width - 900) / 2, adapted.Left);
        Assert.Equal(main.WorkArea.Top + (main.WorkArea.Height - 700) / 2, adapted.Top);
    }

    [Fact]
    public void AdaptWindowForTargetMonitor_SameOrientation_PreservesRelativePosition()
    {
        MonitorInfo left = LandscapeMain();
        var right = new MonitorInfo
        {
            DeviceId = "MON_RIGHT",
            DeviceName = @"\\.\DISPLAY3",
            Bounds = new WindowRect(1920, 0, 1920, 1080),
            WorkArea = new WindowRect(1920, 0, 1920, 1040),
            Orientation = MonitorOrientation.Landscape,
            ScaleFactor = 1.0
        };

        var current = new WindowRect(1920 - 800, 200, 800, 600);
        WindowRect adapted = WindowRectMath.AdaptWindowForTargetMonitor(current, left, right);

        Assert.Equal(800, adapted.Width);
        Assert.Equal(600, adapted.Height);
        // Окно было прижато к правому краю исходного монитора -> остаётся у правого края целевого.
        Assert.Equal(right.WorkArea.Right, adapted.Right);
    }
}
