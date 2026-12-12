using DeskCast.Core.Models;
using DeskCast.Core.Services;
using Xunit;

namespace DeskCast.Tests;

public sealed class TitleButtonPositionerTests
{
    [Fact]
    public void CalculateButtonRect_UsesValidCaptionButtonBounds_OnNormalWindow()
    {
        var raw = new WindowRect(-900, 100, 820, 700);
        var visible = new WindowRect(-893, 100, 806, 693);
        var captionBounds = new WindowRect(665, 1, 138, 30);

        WindowRect? result = TitleButtonPositioner.CalculateButtonRect(
            raw,
            visible,
            captionBounds,
            isMaximized: false,
            scaleFactor: 1.0);

        Assert.NotNull(result);
        // capScreenLeft = -900 + 665 = -235; gap = 8; btnW = 30 => x = -273.
        Assert.Equal(-273, result!.Left);
        Assert.Equal(104, result.Top);
        Assert.Equal(30, result.Width);
        Assert.Equal(24, result.Height);
    }

    [Fact]
    public void CalculateButtonRect_FallsBackWhenCaptionBoundsIsTooNarrow_SuchAsChromium()
    {
        var raw = new WindowRect(100, 50, 1200, 800);
        var visible = new WindowRect(107, 50, 1186, 793);
        // Некорректно узкий прямоугольник, который иногда возвращают кастомные заголовки Chromium/Electron.
        var narrowCaptionBounds = new WindowRect(1120, 2, 48, 28);

        WindowRect? result = TitleButtonPositioner.CalculateButtonRect(
            raw,
            visible,
            narrowCaptionBounds,
            isMaximized: false,
            scaleFactor: 1.0);

        Assert.NotNull(result);
        // Fallback: visible.Right (1293) - 144 - 30 = 1119.
        Assert.Equal(1119, result!.Left);
        Assert.Equal(54, result.Top);
    }

    [Fact]
    public void CalculateButtonRect_ClampsMaximizedWindowTopToVisibleBounds()
    {
        var raw = new WindowRect(-8, -8, 1936, 1056);
        var visible = new WindowRect(0, 0, 1920, 1040);
        var captionBounds = new WindowRect(1780, 0, 140, 32);

        WindowRect? result = TitleButtonPositioner.CalculateButtonRect(
            raw,
            visible,
            captionBounds,
            isMaximized: true,
            scaleFactor: 1.25);

        Assert.NotNull(result);
        Assert.True(result!.Top >= visible.Top + 2);
        Assert.True(result.Right <= visible.Right - 4);
    }

    [Fact]
    public void CalculateButtonRect_ReturnsNullForVeryNarrowWindow()
    {
        var raw = new WindowRect(100, 100, 240, 300);
        var visible = new WindowRect(107, 100, 226, 293);

        WindowRect? result = TitleButtonPositioner.CalculateButtonRect(
            raw,
            visible,
            captionButtonsRelativeBounds: null,
            isMaximized: false,
            scaleFactor: 1.0);

        Assert.Null(result);
    }

    [Fact]
    public void FindCaptionButtonPlacement_SkipsCustomClientButtonsAndPlacesInFirstFreeHtCaption()
    {
        var raw = new WindowRect(0, 0, 1200, 800);
        var visible = new WindowRect(7, 0, 1186, 793);
        var captionBounds = new WindowRect(1045, 1, 138, 30);

        // Справа от X=920 до X=1039 находятся кастомные кнопки (HTCLIENT = 1),
        // а левее (X < 920) начинается свободный заголовок (HTCAPTION = 2).
        WindowRect? result = TitleButtonPositioner.FindCaptionButtonPlacement(
            raw,
            visible,
            captionBounds,
            isMaximized: false,
            scaleFactor: 1.0,
            hitTestProvider: (x, _) => x >= 920 ? 1 : 2);

        Assert.NotNull(result);
        Assert.True(result!.Right <= 920);
        Assert.True(result.Left >= visible.Left + 60);
    }

    [Fact]
    public void FindCaptionButtonPlacement_FallsBackSafelyWhenNoFreeHtCaptionIsFound()
    {
        var raw = new WindowRect(0, 0, 1200, 800);
        var visible = new WindowRect(7, 0, 1186, 793);
        var captionBounds = new WindowRect(1045, 1, 138, 30);

        // Вся верхняя панель занята кастомными элементами (HTCLIENT = 1) или таймаутом.
        WindowRect? result = TitleButtonPositioner.FindCaptionButtonPlacement(
            raw,
            visible,
            captionBounds,
            isMaximized: false,
            scaleFactor: 1.0,
            hitTestProvider: (_, _) => 1,
            out bool usedFallback);

        Assert.True(usedFallback);
        Assert.NotNull(result);
        // Fallback ставит кнопку слева от системных кнопок заголовка (1045 - 8 - 30 = 1007).
        Assert.Equal(1007, result!.Left);
    }

    [Fact]
    public void PackHitTestLParam_PacksNegativeCoordinatesWithoutSignExtension()
    {
        nint packed = TitleButtonPositioner.PackHitTestLParam(-500, -120);

        ulong rawBits = unchecked((ulong)packed.ToInt64());
        Assert.Equal(0UL, rawBits >> 32);

        short unpackedX = unchecked((short)(rawBits & 0xFFFF));
        short unpackedY = unchecked((short)((rawBits >> 16) & 0xFFFF));
        Assert.Equal((short)-500, unpackedX);
        Assert.Equal((short)-120, unpackedY);
    }

    [Fact]
    public void FindCaptionButtonPlacement_ScansBelowTopResizeBorder()
    {
        var raw = new WindowRect(-1080, 0, 1080, 900);
        var visible = new WindowRect(-1073, 0, 1066, 893);
        var captionBounds = new WindowRect(920, 0, 140, 20);
        var scannedYs = new List<int>();

        TitleButtonPositioner.FindCaptionButtonPlacement(
            raw,
            visible,
            captionBounds,
            isMaximized: false,
            scaleFactor: 1.0,
            hitTestProvider: (_, y) =>
            {
                scannedYs.Add(y);
                return 2; // HTCAPTION
            });

        Assert.NotEmpty(scannedYs);
        Assert.All(scannedYs, y => Assert.True(y >= visible.Top + 16));

        scannedYs.Clear();
        TitleButtonPositioner.FindCaptionButtonPlacement(
            raw,
            visible,
            captionBounds,
            isMaximized: true,
            scaleFactor: 1.0,
            hitTestProvider: (_, y) =>
            {
                scannedYs.Add(y);
                return 2; // HTCAPTION
            });

        Assert.NotEmpty(scannedYs);
        Assert.All(scannedYs, y => Assert.True(y >= visible.Top + 14));
    }
}
