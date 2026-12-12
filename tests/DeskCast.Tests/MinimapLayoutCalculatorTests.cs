using DeskCast.Core.Models;
using DeskCast.Core.Services;
using Xunit;

namespace DeskCast.Tests;

public sealed class MinimapLayoutCalculatorTests
{
    private static MonitorInfo CreateHorizontalPrimary() => new()
    {
        DeviceId = "MON_PRIMARY",
        DeviceName = @"\\.\DISPLAY1",
        FriendlyName = "Main 27",
        Bounds = new WindowRect(0, 0, 1920, 1080),
        WorkArea = new WindowRect(0, 0, 1920, 1040),
        Orientation = MonitorOrientation.Landscape,
        IsPrimary = true
    };

    private static MonitorInfo CreateVerticalLeftNegative() => new()
    {
        DeviceId = "MON_VERTICAL",
        DeviceName = @"\\.\DISPLAY2",
        FriendlyName = "Side Vertical",
        Bounds = new WindowRect(-1080, -420, 1080, 1920),
        WorkArea = new WindowRect(-1080, -420, 1080, 1880),
        Orientation = MonitorOrientation.Portrait,
        IsPrimary = false
    };

    [Fact]
    public void Calculate_HandlesNegativeVirtualCoordinates_AndPreservesAspectRatio()
    {
        var monitors = new[] { CreateHorizontalPrimary(), CreateVerticalLeftNegative() };
        var windows = new[]
        {
            new WindowSnapshot
            {
                Id = Guid.NewGuid(),
                IsEnabled = true,
                ProcessName = "code",
                Title = "DeskCast",
                MonitorDeviceId = "MON_VERTICAL",
                MonitorDeviceName = @"\\.\DISPLAY2",
                MonitorOrientation = MonitorOrientation.Portrait,
                MonitorWidth = 1080,
                MonitorHeight = 1920,
                VisibleBounds = new WindowRect(-1080, -420, 1080, 940),
                WindowState = SavedWindowState.Normal
            }
        };

        MinimapLayout layout = MinimapLayoutCalculator.Calculate(monitors, windows, 360, 180, padding: 10);

        Assert.Equal(2, layout.Monitors.Count);
        Assert.Single(layout.Windows);

        MinimapMonitorRect monPrimary = layout.Monitors[0];
        MinimapMonitorRect monVert = layout.Monitors[1];

        // Все координаты должны быть положительными и в пределах холста.
        Assert.All(layout.Monitors, m =>
        {
            Assert.True(m.X >= 10 - 0.01);
            Assert.True(m.Y >= 10 - 0.01);
            Assert.True(m.X + m.Width <= 350 + 0.01);
            Assert.True(m.Y + m.Height <= 170 + 0.01);
        });

        // Вертикальный монитор расположен левее и выше основного.
        Assert.True(monVert.X < monPrimary.X);
        Assert.True(monVert.Y < monPrimary.Y);

        // Сохранение пропорций 16:9 и 9:16.
        Assert.Equal(1920.0 / 1080.0, monPrimary.Width / monPrimary.Height, precision: 2);
        Assert.Equal(1080.0 / 1920.0, monVert.Width / monVert.Height, precision: 2);

        // Окно находится внутри вертикального монитора.
        MinimapWindowRect win = layout.Windows[0];
        Assert.True(win.X >= monVert.X - 0.01);
        Assert.True(win.X + win.Width <= monVert.X + monVert.Width + 0.01);
    }

    [Fact]
    public void Calculate_MaximizedWindow_MapsToWorkArea()
    {
        MonitorInfo primary = CreateHorizontalPrimary();
        var win = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            IsEnabled = true,
            ProcessName = "chrome",
            Title = "Browser",
            MonitorDeviceId = primary.DeviceId,
            MonitorWidth = 1920,
            MonitorHeight = 1080,
            VisibleBounds = new WindowRect(100, 100, 800, 600),
            WindowState = SavedWindowState.Maximized
        };

        MinimapLayout layout = MinimapLayoutCalculator.Calculate([primary], [win], 400, 220, padding: 10);

        MinimapMonitorRect monProj = layout.Monitors[0];
        MinimapWindowRect winProj = layout.Windows[0];

        Assert.Equal(monProj.WorkX, winProj.X, precision: 1);
        Assert.Equal(monProj.WorkY, winProj.Y, precision: 1);
        Assert.Equal(monProj.WorkWidth, winProj.Width, precision: 1);
        Assert.Equal(monProj.WorkHeight, winProj.Height, precision: 1);
    }

    [Fact]
    public void Calculate_TinyWindow_ClampsToMinimumClickableSize_AndPreservesDisabledFlag()
    {
        MonitorInfo primary = CreateHorizontalPrimary();
        var tinyDisabled = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            IsEnabled = false,
            ProcessName = "notepad",
            Title = "Tiny",
            MonitorDeviceId = primary.DeviceId,
            MonitorWidth = 1920,
            MonitorHeight = 1080,
            VisibleBounds = new WindowRect(1890, 1040, 20, 20),
            WindowState = SavedWindowState.Normal
        };

        MinimapLayout layout = MinimapLayoutCalculator.Calculate([primary], [tinyDisabled], 300, 160, padding: 10);

        MinimapWindowRect winProj = Assert.Single(layout.Windows);
        Assert.False(winProj.IsEnabled);
        Assert.True(winProj.Width >= 14.0);
        Assert.True(winProj.Height >= 14.0);
    }

    [Fact]
    public void Calculate_EmptyMonitors_ReturnsEmptyLayout()
    {
        MinimapLayout layout = MinimapLayoutCalculator.Calculate([], [], 300, 160);
        Assert.Empty(layout.Monitors);
        Assert.Empty(layout.Windows);
    }

    [Fact]
    public void Calculate_OrdersWindowsFromBottomToTop_ByZOrder()
    {
        MonitorInfo primary = CreateHorizontalPrimary();
        var topWindow = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            IsEnabled = true,
            ProcessName = "explorer",
            Title = "Верхнее окно",
            ZOrder = 0,
            MonitorDeviceId = primary.DeviceId,
            MonitorWidth = 1920,
            MonitorHeight = 1080,
            VisibleBounds = new WindowRect(200, 200, 600, 400)
        };
        var bottomWindow = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            IsEnabled = true,
            ProcessName = "browser",
            Title = "Нижнее окно",
            ZOrder = 2,
            MonitorDeviceId = primary.DeviceId,
            MonitorWidth = 1920,
            MonitorHeight = 1080,
            VisibleBounds = new WindowRect(100, 100, 900, 700)
        };

        MinimapLayout layout = MinimapLayoutCalculator.Calculate([primary], [topWindow, bottomWindow], 400, 220);

        Assert.Equal(2, layout.Windows.Count);
        Assert.Equal(bottomWindow.Id, layout.Windows[0].WindowId);
        Assert.Equal(topWindow.Id, layout.Windows[1].WindowId);
        Assert.True(layout.Windows[1].ZIndex > layout.Windows[0].ZIndex);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Calculate_TwoOrThreeHorizontalMonitors_FitWithTopLabelsInsideCanvas(int monitorCount)
    {
        var monitors = Enumerable.Range(0, monitorCount)
            .Select(i => new MonitorInfo
            {
                DeviceId = $"MON_{i + 1}",
                DeviceName = $@"\\.\DISPLAY{i + 1}",
                FriendlyName = i == 0 ? "M2401A" : $"PHL 223V5 #{i + 1}",
                Bounds = new WindowRect(i * 1920, 0, 1920, 1080),
                WorkArea = new WindowRect(i * 1920, 0, 1920, 1040),
                Orientation = MonitorOrientation.Landscape,
                IsPrimary = i == 0
            })
            .ToList();

        const double canvasW = 540.0;
        const double canvasH = 220.0;
        const double padding = 12.0;

        MinimapLayout layout = MinimapLayoutCalculator.Calculate(monitors, [], canvasW, canvasH, padding);

        Assert.Equal(monitorCount, layout.Monitors.Count);
        Assert.All(layout.Monitors, m =>
        {
            Assert.True(m.X >= padding - 0.01);
            Assert.True(m.X + m.Width <= canvasW - padding + 0.01);
            Assert.True(m.Y + m.Height <= canvasH - padding + 0.01);
            Assert.True(m.LabelHeight > 0);
            Assert.True(m.LabelY >= padding - 0.01);
            Assert.True(m.LabelY + m.LabelHeight <= m.Y + 0.01);
        });
    }
}
