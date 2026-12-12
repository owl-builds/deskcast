using DeskCast.Core.Models;
using DeskCast.Core.Services;
using Xunit;

namespace DeskCast.Tests;

public sealed class SnapZoneCalculatorTests
{
    private static MonitorInfo CreatePortraitMonitor(int left = -1080, double scale = 1.0) => new()
    {
        DeviceName = @"\\.\DISPLAY2",
        Bounds = new WindowRect(left, 0, 1080, 1920),
        WorkArea = new WindowRect(left, 0, 1080, 1880),
        Orientation = MonitorOrientation.Portrait,
        ScaleFactor = scale
    };

    private static MonitorInfo CreateLandscapeMonitor(int left = 0, double scale = 1.0) => new()
    {
        DeviceName = @"\\.\DISPLAY1",
        Bounds = new WindowRect(left, 0, 1920, 1080),
        WorkArea = new WindowRect(left, 0, 1920, 1040),
        Orientation = MonitorOrientation.Landscape,
        ScaleFactor = scale,
        IsPrimary = true
    };

    [Fact]
    public void PortraitZones_CoverWorkAreaWithoutGaps_EvenWhenHeightNotDivisibleByThree()
    {
        MonitorInfo portrait = CreatePortraitMonitor(left: -1080);

        SnapZoneDefinition topHalf = SnapZoneCalculator.GetZone(portrait, SnapZoneKind.TopHalf);
        SnapZoneDefinition bottomHalf = SnapZoneCalculator.GetZone(portrait, SnapZoneKind.BottomHalf);
        Assert.Equal(portrait.WorkArea.Top, topHalf.Bounds.Top);
        Assert.Equal(topHalf.Bounds.Bottom, bottomHalf.Bounds.Top);
        Assert.Equal(portrait.WorkArea.Bottom, bottomHalf.Bounds.Bottom);

        SnapZoneDefinition topThird = SnapZoneCalculator.GetZone(portrait, SnapZoneKind.TopThird);
        SnapZoneDefinition midThird = SnapZoneCalculator.GetZone(portrait, SnapZoneKind.MiddleThird);
        SnapZoneDefinition botThird = SnapZoneCalculator.GetZone(portrait, SnapZoneKind.BottomThird);

        Assert.Equal(-1080, topThird.Bounds.Left);
        Assert.Equal(portrait.WorkArea.Top, topThird.Bounds.Top);
        Assert.Equal(topThird.Bounds.Bottom, midThird.Bounds.Top);
        Assert.Equal(midThird.Bounds.Bottom, botThird.Bounds.Top);
        Assert.Equal(portrait.WorkArea.Bottom, botThird.Bounds.Bottom);
        Assert.Equal(portrait.WorkArea.Height, topThird.Bounds.Height + midThird.Bounds.Height + botThird.Bounds.Height);
    }

    [Fact]
    public void LandscapeZones_HalvesAndQuarters_AlignEdgeToEdge()
    {
        MonitorInfo landscape = CreateLandscapeMonitor();

        SnapZoneDefinition left = SnapZoneCalculator.GetZone(landscape, SnapZoneKind.LeftHalf);
        SnapZoneDefinition right = SnapZoneCalculator.GetZone(landscape, SnapZoneKind.RightHalf);
        Assert.Equal(left.Bounds.Right, right.Bounds.Left);
        Assert.Equal(landscape.WorkArea.Width, left.Bounds.Width + right.Bounds.Width);

        SnapZoneDefinition tl = SnapZoneCalculator.GetZone(landscape, SnapZoneKind.TopLeftQuarter);
        SnapZoneDefinition bl = SnapZoneCalculator.GetZone(landscape, SnapZoneKind.BottomLeftQuarter);
        SnapZoneDefinition tr = SnapZoneCalculator.GetZone(landscape, SnapZoneKind.TopRightQuarter);
        SnapZoneDefinition br = SnapZoneCalculator.GetZone(landscape, SnapZoneKind.BottomRightQuarter);

        Assert.Equal(tl.Bounds.Bottom, bl.Bounds.Top);
        Assert.Equal(tl.Bounds.Right, tr.Bounds.Left);
        Assert.Equal(tr.Bounds.Bottom, br.Bounds.Top);
        Assert.Equal(landscape.WorkArea.Bottom, br.Bounds.Bottom);
    }

    [Fact]
    public void HitTestEdgeZone_Portrait_DetectsHalvesThirdsAndTaskbarStrip()
    {
        MonitorInfo portrait = CreatePortraitMonitor(left: -1080, scale: 1.25);

        // Верхний край по центру -> TopHalf.
        Assert.Equal(SnapZoneKind.TopHalf, SnapZoneCalculator.HitTestEdgeZone(-540, 4, portrait)?.Kind);

        // Полоса панели задач ниже WorkArea.Bottom (Y = 1905) -> всё равно BottomHalf!
        Assert.Equal(SnapZoneKind.BottomHalf, SnapZoneCalculator.HitTestEdgeZone(-540, 1905, portrait)?.Kind);

        // Левый край по трём вертикальным сегментам -> трети.
        Assert.Equal(SnapZoneKind.TopThird, SnapZoneCalculator.HitTestEdgeZone(-1076, 300, portrait)?.Kind);
        Assert.Equal(SnapZoneKind.MiddleThird, SnapZoneCalculator.HitTestEdgeZone(-1076, 940, portrait)?.Kind);
        Assert.Equal(SnapZoneKind.BottomThird, SnapZoneCalculator.HitTestEdgeZone(-1076, 1600, portrait)?.Kind);

        // Центр экрана -> null.
        Assert.Null(SnapZoneCalculator.HitTestEdgeZone(-540, 940, portrait));
    }

    [Fact]
    public void HitTestEdgeZone_Landscape_DetectsHalvesQuartersAndTopMaximize()
    {
        MonitorInfo landscape = CreateLandscapeMonitor();

        Assert.Equal(SnapZoneKind.FullWorkArea, SnapZoneCalculator.HitTestEdgeZone(960, 3, landscape)?.Kind);
        Assert.Equal(SnapZoneKind.TopLeftQuarter, SnapZoneCalculator.HitTestEdgeZone(4, 50, landscape)?.Kind);
        Assert.Equal(SnapZoneKind.LeftHalf, SnapZoneCalculator.HitTestEdgeZone(4, 520, landscape)?.Kind);
        Assert.Equal(SnapZoneKind.BottomLeftQuarter, SnapZoneCalculator.HitTestEdgeZone(4, 980, landscape)?.Kind);
        Assert.Equal(SnapZoneKind.TopRightQuarter, SnapZoneCalculator.HitTestEdgeZone(1916, 50, landscape)?.Kind);
        Assert.Equal(SnapZoneKind.RightHalf, SnapZoneCalculator.HitTestEdgeZone(1916, 520, landscape)?.Kind);
        Assert.Equal(SnapZoneKind.BottomRightQuarter, SnapZoneCalculator.HitTestEdgeZone(1916, 980, landscape)?.Kind);
        Assert.Null(SnapZoneCalculator.HitTestEdgeZone(960, 520, landscape));
    }

    [Theory]
    [InlineData(MonitorOrientation.Portrait)]
    [InlineData(MonitorOrientation.Landscape)]
    public void ShiftGridTiles_DoNotOverlap_AndHitTestMatchesEveryTile(MonitorOrientation orientation)
    {
        MonitorInfo monitor = orientation == MonitorOrientation.Portrait
            ? CreatePortraitMonitor()
            : CreateLandscapeMonitor();

        IReadOnlyList<SnapGridTile> tiles = SnapZoneCalculator.GetShiftGridTiles(monitor);
        Assert.NotEmpty(tiles);

        for (int i = 0; i < tiles.Count; i++)
        {
            WindowRect a = tiles[i].TileBounds;
            int cx = a.Left + a.Width / 2;
            int cy = a.Top + a.Height / 2;
            SnapGridTile? hit = SnapZoneCalculator.HitTestShiftGrid(cx, cy, monitor);
            Assert.NotNull(hit);
            Assert.Equal(tiles[i].TargetZone.Kind, hit!.TargetZone.Kind);

            for (int j = i + 1; j < tiles.Count; j++)
            {
                WindowRect b = tiles[j].TileBounds;
                bool overlaps = a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;
                Assert.False(overlaps, $"Плитки {tiles[i].TargetZone.Kind} и {tiles[j].TargetZone.Kind} пересекаются.");
            }
        }
    }

    [Fact]
    public void IsResizeGeometryChange_DistinguishesResizeFromMove()
    {
        var initial = new WindowRect(100, 100, 800, 600);

        // Чистое перемещение: сдвигаются обе стороны, размер не меняется.
        Assert.False(SnapZoneCalculator.IsResizeGeometryChange(initial, new WindowRect(150, 120, 800, 600)));

        // Отрыв развёрнутого окна (двигаются и меняются сразу обе границы по X) — не считается ресайзом с фиксированным краем.
        Assert.False(SnapZoneCalculator.IsResizeGeometryChange(new WindowRect(0, 0, 1920, 1040), new WindowRect(200, 40, 1000, 700)));

        // Ресайз за правый край: левая граница на месте, правая сдвинулась.
        Assert.True(SnapZoneCalculator.IsResizeGeometryChange(initial, new WindowRect(100, 100, 920, 600)));

        // Ресайз за верхний край: нижняя граница на месте, верхняя сдвинулась.
        Assert.True(SnapZoneCalculator.IsResizeGeometryChange(initial, new WindowRect(100, 80, 800, 620)));
    }

    [Theory]
    [InlineData(MonitorOrientation.Portrait)]
    [InlineData(MonitorOrientation.Landscape)]
    public void ShiftGridTiles_DoesNotContainCancelTile_AndGapReturnsNull(MonitorOrientation orientation)
    {
        MonitorInfo monitor = orientation == MonitorOrientation.Portrait
            ? CreatePortraitMonitor()
            : CreateLandscapeMonitor();

        IReadOnlyList<SnapGridTile> tiles = SnapZoneCalculator.GetShiftGridTiles(monitor);
        Assert.NotEmpty(tiles);

        // В нижней части WorkArea зарезервировано место под подсказку — клик/отпускание там и в отступах даёт null.
        Assert.Null(SnapZoneCalculator.HitTestShiftGrid(monitor.WorkArea.Left + 2, monitor.WorkArea.Top + 2, monitor));
        Assert.Null(SnapZoneCalculator.HitTestShiftGrid(
            monitor.WorkArea.Left + monitor.WorkArea.Width / 2,
            monitor.WorkArea.Bottom - 20,
            monitor));
    }

    [Fact]
    public void ShiftGridTiles_FiltersDisabledGroupsAndRelayoutsWithoutOverlaps()
    {
        MonitorInfo landscape = CreateLandscapeMonitor();
        var halvesOnly = new SnapGridOptions(
            ShowFullScreen: false,
            ShowHalves: true,
            ShowQuarters: false,
            ShowThirds: false);

        IReadOnlyList<SnapGridTile> landscapeTiles = SnapZoneCalculator.GetShiftGridTiles(landscape, halvesOnly);
        Assert.Equal(2, landscapeTiles.Count);
        Assert.Contains(landscapeTiles, t => t.TargetZone.Kind == SnapZoneKind.LeftHalf);
        Assert.Contains(landscapeTiles, t => t.TargetZone.Kind == SnapZoneKind.RightHalf);
        Assert.True(landscapeTiles[0].TileBounds.Height > 900);

        MonitorInfo portrait = CreatePortraitMonitor();
        var thirdsOnly = new SnapGridOptions(
            ShowFullScreen: false,
            ShowHalves: false,
            ShowQuarters: false,
            ShowThirds: true);

        IReadOnlyList<SnapGridTile> portraitTiles = SnapZoneCalculator.GetShiftGridTiles(portrait, thirdsOnly);
        Assert.Equal(3, portraitTiles.Count);
        Assert.Contains(portraitTiles, t => t.TargetZone.Kind == SnapZoneKind.TopThird);
        Assert.Contains(portraitTiles, t => t.TargetZone.Kind == SnapZoneKind.MiddleThird);
        Assert.Contains(portraitTiles, t => t.TargetZone.Kind == SnapZoneKind.BottomThird);
    }

    [Fact]
    public void ShiftGridTiles_Portrait_HalvesAndThirds_PlacesHalvesOnLeftAndHitTestsBoth()
    {
        MonitorInfo portrait = CreatePortraitMonitor(left: -1080, scale: 1.25);

        // Полная комбинация: Весь экран сверху, слева 2 половины, справа 3 трети.
        IReadOnlyList<SnapGridTile> tiles = SnapZoneCalculator.GetShiftGridTiles(portrait);
        SnapGridTile topHalf = Assert.Single(tiles, t => t.TargetZone.Kind == SnapZoneKind.TopHalf);
        SnapGridTile bottomHalf = Assert.Single(tiles, t => t.TargetZone.Kind == SnapZoneKind.BottomHalf);
        SnapGridTile topThird = Assert.Single(tiles, t => t.TargetZone.Kind == SnapZoneKind.TopThird);

        Assert.True(topHalf.TileBounds.Right < topThird.TileBounds.Left);
        Assert.True(bottomHalf.TileBounds.Right < topThird.TileBounds.Left);
        Assert.Equal(portrait.WorkArea.Top, topHalf.TargetZone.Bounds.Top);
        Assert.Equal(portrait.WorkArea.Height / 2, topHalf.TargetZone.Bounds.Height);
        Assert.Equal(topHalf.TargetZone.Bounds.Bottom, bottomHalf.TargetZone.Bounds.Top);
        Assert.Equal(portrait.WorkArea.Bottom, bottomHalf.TargetZone.Bounds.Bottom);

        SnapGridTile? hitTop = SnapZoneCalculator.HitTestShiftGrid(
            topHalf.TileBounds.Left + topHalf.TileBounds.Width / 2,
            topHalf.TileBounds.Top + topHalf.TileBounds.Height / 2,
            portrait);
        Assert.Equal(SnapZoneKind.TopHalf, hitTop?.TargetZone.Kind);

        SnapGridTile? hitBottom = SnapZoneCalculator.HitTestShiftGrid(
            bottomHalf.TileBounds.Left + bottomHalf.TileBounds.Width / 2,
            bottomHalf.TileBounds.Top + bottomHalf.TileBounds.Height / 2,
            portrait);
        Assert.Equal(SnapZoneKind.BottomHalf, hitBottom?.TargetZone.Kind);

        // Только половины на вертикальном мониторе занимают всю ширину рабочей области.
        var halvesOnly = new SnapGridOptions(ShowFullScreen: false, ShowHalves: true, ShowQuarters: false, ShowThirds: false);
        IReadOnlyList<SnapGridTile> halvesTiles = SnapZoneCalculator.GetShiftGridTiles(portrait, halvesOnly);
        Assert.Equal(2, halvesTiles.Count);
        Assert.Equal(halvesTiles[0].TileBounds.Width, halvesTiles[1].TileBounds.Width);
        Assert.True(halvesTiles[0].TileBounds.Width > 1000);
    }

    [Fact]
    public void HitTestEdgeZone_PortraitCorners_PreferTopAndBottomHalvesOverThirds()
    {
        MonitorInfo portrait = CreatePortraitMonitor(left: -1080, scale: 1.0);

        Assert.Equal(SnapZoneKind.TopHalf, SnapZoneCalculator.HitTestEdgeZone(-1076, 4, portrait)?.Kind);
        Assert.Equal(SnapZoneKind.TopHalf, SnapZoneCalculator.HitTestEdgeZone(-4, 4, portrait)?.Kind);
        Assert.Equal(SnapZoneKind.BottomHalf, SnapZoneCalculator.HitTestEdgeZone(-1076, 1876, portrait)?.Kind);
        Assert.Equal(SnapZoneKind.BottomHalf, SnapZoneCalculator.HitTestEdgeZone(-4, 1876, portrait)?.Kind);
    }
}
