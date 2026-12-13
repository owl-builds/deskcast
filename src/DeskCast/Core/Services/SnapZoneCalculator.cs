using DeskCast.Core.Models;

namespace DeskCast.Core.Services;

/// <summary>
/// Чистая математика расчёта зон привязки окон, хит-тестинга краёв и Shift-сетки без UI-зависимостей.
/// </summary>
public static class SnapZoneCalculator
{
    public static int GetEdgeThresholdPx(double scaleFactor)
    {
        double safeScale = Math.Max(0.5, scaleFactor);
        return Math.Max(12, (int)Math.Round(18 * safeScale));
    }

    public static SnapZoneDefinition GetZone(MonitorInfo monitor, SnapZoneKind kind)
    {
        WindowRect work = GetWorkRect(monitor);
        int halfW = work.Width / 2;
        int halfH = work.Height / 2;
        int thirdH1 = work.Height / 3;
        int thirdH2 = (work.Height - thirdH1) / 2;
        int thirdH3 = work.Height - thirdH1 - thirdH2;

        return kind switch
        {
            SnapZoneKind.FullWorkArea => new SnapZoneDefinition(kind, "Весь экран", work.Clone()),
            SnapZoneKind.TopHalf => new SnapZoneDefinition(kind, "Верхняя половина", new WindowRect(work.Left, work.Top, work.Width, halfH)),
            SnapZoneKind.BottomHalf => new SnapZoneDefinition(kind, "Нижняя половина", new WindowRect(work.Left, work.Top + halfH, work.Width, work.Height - halfH)),
            SnapZoneKind.TopThird => new SnapZoneDefinition(kind, "Верхняя треть", new WindowRect(work.Left, work.Top, work.Width, thirdH1)),
            SnapZoneKind.MiddleThird => new SnapZoneDefinition(kind, "Центральная треть", new WindowRect(work.Left, work.Top + thirdH1, work.Width, thirdH2)),
            SnapZoneKind.BottomThird => new SnapZoneDefinition(kind, "Нижняя треть", new WindowRect(work.Left, work.Top + thirdH1 + thirdH2, work.Width, thirdH3)),
            SnapZoneKind.LeftHalf => new SnapZoneDefinition(kind, "Левая половина", new WindowRect(work.Left, work.Top, halfW, work.Height)),
            SnapZoneKind.RightHalf => new SnapZoneDefinition(kind, "Правая половина", new WindowRect(work.Left + halfW, work.Top, work.Width - halfW, work.Height)),
            SnapZoneKind.TopLeftQuarter => new SnapZoneDefinition(kind, "Верхняя левая четверть", new WindowRect(work.Left, work.Top, halfW, halfH)),
            SnapZoneKind.TopRightQuarter => new SnapZoneDefinition(kind, "Верхняя правая четверть", new WindowRect(work.Left + halfW, work.Top, work.Width - halfW, halfH)),
            SnapZoneKind.BottomLeftQuarter => new SnapZoneDefinition(kind, "Нижняя левая четверть", new WindowRect(work.Left, work.Top + halfH, halfW, work.Height - halfH)),
            SnapZoneKind.BottomRightQuarter => new SnapZoneDefinition(kind, "Нижняя правая четверть", new WindowRect(work.Left + halfW, work.Top + halfH, work.Width - halfW, work.Height - halfH)),
            _ => new SnapZoneDefinition(SnapZoneKind.FullWorkArea, "Весь экран", work.Clone())
        };
    }

    public static IReadOnlyList<SnapZoneDefinition> GetZonesForMonitor(MonitorInfo monitor)
    {
        if (IsPortraitMonitor(monitor))
        {
            return
            [
                GetZone(monitor, SnapZoneKind.FullWorkArea),
                GetZone(monitor, SnapZoneKind.TopHalf),
                GetZone(monitor, SnapZoneKind.BottomHalf),
                GetZone(monitor, SnapZoneKind.TopThird),
                GetZone(monitor, SnapZoneKind.MiddleThird),
                GetZone(monitor, SnapZoneKind.BottomThird)
            ];
        }

        return
        [
            GetZone(monitor, SnapZoneKind.FullWorkArea),
            GetZone(monitor, SnapZoneKind.LeftHalf),
            GetZone(monitor, SnapZoneKind.RightHalf),
            GetZone(monitor, SnapZoneKind.TopLeftQuarter),
            GetZone(monitor, SnapZoneKind.TopRightQuarter),
            GetZone(monitor, SnapZoneKind.BottomLeftQuarter),
            GetZone(monitor, SnapZoneKind.BottomRightQuarter)
        ];
    }

    /// <summary>
    /// Определяет зону при подведении курсора к краю экрана.
    /// Пороги считаются от границ WorkArea, чтобы полоса панели задач также активировала край.
    /// </summary>
    public static SnapZoneDefinition? HitTestEdgeZone(
        int cursorX,
        int cursorY,
        MonitorInfo monitor,
        int? customEdgeThresholdPx = null)
    {
        WindowRect bounds = monitor.Bounds;
        if (bounds.IsEmpty || !ContainsPoint(bounds, cursorX, cursorY))
        {
            return null;
        }

        WindowRect work = GetWorkRect(monitor);
        int edge = customEdgeThresholdPx ?? GetEdgeThresholdPx(monitor.ScaleFactor);

        bool nearTop = cursorY <= work.Top + edge;
        bool nearBottom = cursorY >= work.Bottom - edge;
        bool nearLeft = cursorX <= work.Left + edge;
        bool nearRight = cursorX >= work.Right - edge;

        if (!nearTop && !nearBottom && !nearLeft && !nearRight)
        {
            return null;
        }

        if (IsPortraitMonitor(monitor))
        {
            if (nearTop)
            {
                return GetZone(monitor, SnapZoneKind.TopHalf);
            }

            if (nearBottom)
            {
                return GetZone(monitor, SnapZoneKind.BottomHalf);
            }

            if (nearLeft || nearRight)
            {
                int thirdH1 = work.Height / 3;
                int thirdH2 = (work.Height - thirdH1) / 2;
                int relY = Math.Clamp(cursorY - work.Top, 0, Math.Max(0, work.Height - 1));

                if (relY < thirdH1)
                {
                    return GetZone(monitor, SnapZoneKind.TopThird);
                }

                if (relY < thirdH1 + thirdH2)
                {
                    return GetZone(monitor, SnapZoneKind.MiddleThird);
                }

                return GetZone(monitor, SnapZoneKind.BottomThird);
            }

            return null;
        }

        int cornerY = Math.Max(edge * 3, work.Height / 4);
        if (nearLeft)
        {
            if (cursorY < work.Top + cornerY)
            {
                return GetZone(monitor, SnapZoneKind.TopLeftQuarter);
            }

            if (cursorY > work.Bottom - cornerY)
            {
                return GetZone(monitor, SnapZoneKind.BottomLeftQuarter);
            }

            return GetZone(monitor, SnapZoneKind.LeftHalf);
        }

        if (nearRight)
        {
            if (cursorY < work.Top + cornerY)
            {
                return GetZone(monitor, SnapZoneKind.TopRightQuarter);
            }

            if (cursorY > work.Bottom - cornerY)
            {
                return GetZone(monitor, SnapZoneKind.BottomRightQuarter);
            }

            return GetZone(monitor, SnapZoneKind.RightHalf);
        }

        if (nearTop)
        {
            return GetZone(monitor, SnapZoneKind.FullWorkArea);
        }

        return null;
    }

    public static IReadOnlyList<SnapGridTile> GetShiftGridTiles(MonitorInfo monitor, SnapGridOptions? options = null)
    {
        options ??= new SnapGridOptions();

        WindowRect work = GetWorkRect(monitor);
        double scale = Math.Max(0.5, monitor.ScaleFactor);
        int margin = Math.Max(8, (int)Math.Round(16 * scale));
        int gap = Math.Max(6, (int)Math.Round(10 * scale));

        int areaLeft = work.Left + margin;
        int areaTop = work.Top + margin;
        int areaWidth = Math.Max(120, work.Width - margin * 2);
        int areaHeight = Math.Max(120, work.Height - margin * 2);

        var tiles = new List<SnapGridTile>();

        bool isPortrait = IsPortraitMonitor(monitor);
        bool hasBody = isPortrait
            ? (options.ShowHalves || options.ShowThirds)
            : (options.ShowHalves || options.ShowQuarters);

        // Резервируем внизу компактную полосу под текстовую подсказку отмены, чтобы она не перекрывала плитки.
        int hintReserveHeight = Math.Clamp((int)Math.Round(40 * scale), 32, 48);
        int availableHeight = Math.Max(60, areaHeight - hintReserveHeight - gap);

        int bodyTop = areaTop;
        int bodyHeight = availableHeight;

        if (options.ShowFullScreen)
        {
            int topBarHeight = hasBody
                ? Math.Clamp((int)Math.Round(72 * scale), 44, Math.Max(44, availableHeight / 5))
                : availableHeight;

            tiles.Add(new SnapGridTile(
                GetZone(monitor, SnapZoneKind.FullWorkArea),
                new WindowRect(areaLeft, areaTop, areaWidth, topBarHeight)));

            bodyTop = areaTop + topBarHeight + gap;
            bodyHeight = Math.Max(60, availableHeight - topBarHeight - gap);
        }

        if (hasBody)
        {
            if (isPortrait)
            {
                if (options.ShowHalves && options.ShowThirds)
                {
                    int leftColW = (areaWidth - gap) / 2;
                    int rightColW = areaWidth - gap - leftColW;
                    int rightColLeft = areaLeft + leftColW + gap;

                    AddPortraitHalves(monitor, tiles, areaLeft, bodyTop, leftColW, bodyHeight, gap);
                    AddPortraitThirds(monitor, tiles, rightColLeft, bodyTop, rightColW, bodyHeight, gap);
                }
                else if (options.ShowHalves)
                {
                    AddPortraitHalves(monitor, tiles, areaLeft, bodyTop, areaWidth, bodyHeight, gap);
                }
                else if (options.ShowThirds)
                {
                    AddPortraitThirds(monitor, tiles, areaLeft, bodyTop, areaWidth, bodyHeight, gap);
                }
            }
            else
            {
                if (options.ShowQuarters && options.ShowHalves)
                {
                    int sideColW = (int)Math.Round((areaWidth - gap * 2) * 0.28);
                    int centerColW = areaWidth - gap * 2 - sideColW * 2;
                    int centerColLeft = areaLeft + sideColW + gap;
                    int rightSideLeft = centerColLeft + centerColW + gap;

                    int rowH1 = (bodyHeight - gap) / 2;
                    int rowH2 = bodyHeight - gap - rowH1;

                    tiles.Add(new SnapGridTile(
                        GetZone(monitor, SnapZoneKind.TopLeftQuarter),
                        new WindowRect(areaLeft, bodyTop, sideColW, rowH1)));
                    tiles.Add(new SnapGridTile(
                        GetZone(monitor, SnapZoneKind.BottomLeftQuarter),
                        new WindowRect(areaLeft, bodyTop + rowH1 + gap, sideColW, rowH2)));

                    int centerHalfW1 = (centerColW - gap) / 2;
                    int centerHalfW2 = centerColW - gap - centerHalfW1;

                    tiles.Add(new SnapGridTile(
                        GetZone(monitor, SnapZoneKind.LeftHalf),
                        new WindowRect(centerColLeft, bodyTop, centerHalfW1, bodyHeight)));
                    tiles.Add(new SnapGridTile(
                        GetZone(monitor, SnapZoneKind.RightHalf),
                        new WindowRect(centerColLeft + centerHalfW1 + gap, bodyTop, centerHalfW2, bodyHeight)));

                    tiles.Add(new SnapGridTile(
                        GetZone(monitor, SnapZoneKind.TopRightQuarter),
                        new WindowRect(rightSideLeft, bodyTop, sideColW, rowH1)));
                    tiles.Add(new SnapGridTile(
                        GetZone(monitor, SnapZoneKind.BottomRightQuarter),
                        new WindowRect(rightSideLeft, bodyTop + rowH1 + gap, sideColW, rowH2)));
                }
                else if (options.ShowHalves)
                {
                    int halfW1 = (areaWidth - gap) / 2;
                    int halfW2 = areaWidth - gap - halfW1;

                    tiles.Add(new SnapGridTile(
                        GetZone(monitor, SnapZoneKind.LeftHalf),
                        new WindowRect(areaLeft, bodyTop, halfW1, bodyHeight)));
                    tiles.Add(new SnapGridTile(
                        GetZone(monitor, SnapZoneKind.RightHalf),
                        new WindowRect(areaLeft + halfW1 + gap, bodyTop, halfW2, bodyHeight)));
                }
                else if (options.ShowQuarters)
                {
                    int colW1 = (areaWidth - gap) / 2;
                    int colW2 = areaWidth - gap - colW1;
                    int rowH1 = (bodyHeight - gap) / 2;
                    int rowH2 = bodyHeight - gap - rowH1;

                    tiles.Add(new SnapGridTile(
                        GetZone(monitor, SnapZoneKind.TopLeftQuarter),
                        new WindowRect(areaLeft, bodyTop, colW1, rowH1)));
                    tiles.Add(new SnapGridTile(
                        GetZone(monitor, SnapZoneKind.TopRightQuarter),
                        new WindowRect(areaLeft + colW1 + gap, bodyTop, colW2, rowH1)));
                    tiles.Add(new SnapGridTile(
                        GetZone(monitor, SnapZoneKind.BottomLeftQuarter),
                        new WindowRect(areaLeft, bodyTop + rowH1 + gap, colW1, rowH2)));
                    tiles.Add(new SnapGridTile(
                        GetZone(monitor, SnapZoneKind.BottomRightQuarter),
                        new WindowRect(areaLeft + colW1 + gap, bodyTop + rowH1 + gap, colW2, rowH2)));
                }
            }
        }

        return tiles;
    }

    private static void AddPortraitHalves(
        MonitorInfo monitor,
        List<SnapGridTile> tiles,
        int left,
        int top,
        int width,
        int height,
        int gap)
    {
        int halfTileH1 = (height - gap) / 2;
        int halfTileH2 = height - gap - halfTileH1;

        tiles.Add(new SnapGridTile(
            GetZone(monitor, SnapZoneKind.TopHalf),
            new WindowRect(left, top, width, halfTileH1)));
        tiles.Add(new SnapGridTile(
            GetZone(monitor, SnapZoneKind.BottomHalf),
            new WindowRect(left, top + halfTileH1 + gap, width, halfTileH2)));
    }

    private static void AddPortraitThirds(
        MonitorInfo monitor,
        List<SnapGridTile> tiles,
        int left,
        int top,
        int width,
        int height,
        int gap)
    {
        int thirdTileH1 = (height - gap * 2) / 3;
        int thirdTileH2 = (height - gap * 2 - thirdTileH1) / 2;
        int thirdTileH3 = height - gap * 2 - thirdTileH1 - thirdTileH2;

        tiles.Add(new SnapGridTile(
            GetZone(monitor, SnapZoneKind.TopThird),
            new WindowRect(left, top, width, thirdTileH1)));
        tiles.Add(new SnapGridTile(
            GetZone(monitor, SnapZoneKind.MiddleThird),
            new WindowRect(left, top + thirdTileH1 + gap, width, thirdTileH2)));
        tiles.Add(new SnapGridTile(
            GetZone(monitor, SnapZoneKind.BottomThird),
            new WindowRect(left, top + thirdTileH1 + gap + thirdTileH2 + gap, width, thirdTileH3)));
    }

    public static SnapGridTile? HitTestShiftGrid(int cursorX, int cursorY, MonitorInfo monitor, SnapGridOptions? options = null)
    {
        return HitTestShiftGrid(cursorX, cursorY, GetShiftGridTiles(monitor, options));
    }

    public static SnapGridTile? HitTestShiftGrid(int cursorX, int cursorY, IReadOnlyList<SnapGridTile> tiles)
    {
        foreach (SnapGridTile tile in tiles)
        {
            if (ContainsPoint(tile.TileBounds, cursorX, cursorY))
            {
                return tile;
            }
        }

        return null;
    }

    /// <summary>
    /// Определяет, является ли изменение прямоугольника окна изменением его размера (ресайзом),
    /// когда одна из противоположных границ осталась неподвижной, а вторая сдвинулась.
    /// </summary>
    public static bool IsResizeGeometryChange(WindowRect previousRaw, WindowRect currentRaw)
    {
        if (previousRaw.IsEmpty || currentRaw.IsEmpty)
        {
            return false;
        }

        bool widthChanged = currentRaw.Width != previousRaw.Width;
        bool heightChanged = currentRaw.Height != previousRaw.Height;
        if (!widthChanged && !heightChanged)
        {
            return false;
        }

        bool leftSame = currentRaw.Left == previousRaw.Left;
        bool rightSame = currentRaw.Right == previousRaw.Right;
        bool topSame = currentRaw.Top == previousRaw.Top;
        bool bottomSame = currentRaw.Bottom == previousRaw.Bottom;

        return (widthChanged && (leftSame ^ rightSame)) ||
               (heightChanged && (topSame ^ bottomSame));
    }

    private static bool IsPortraitMonitor(MonitorInfo monitor)
    {
        return monitor.Orientation == MonitorOrientation.Portrait ||
               (!monitor.Bounds.IsEmpty && monitor.Bounds.Height > monitor.Bounds.Width);
    }

    private static WindowRect GetWorkRect(MonitorInfo monitor)
    {
        return monitor.WorkArea.IsEmpty ? monitor.Bounds : monitor.WorkArea;
    }

    private static bool ContainsPoint(WindowRect rect, int x, int y)
    {
        return x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
    }
}
