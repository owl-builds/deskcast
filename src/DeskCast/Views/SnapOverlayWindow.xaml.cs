using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Views;

/// <summary>
/// Полупрозрачный click-through оверлей для подсветки зон привязки и сетки зон.
/// </summary>
public partial class SnapOverlayWindow : Window, ISnapOverlayView
{
    private enum ActiveOverlayMode
    {
        None,
        EdgePreview,
        ShiftGrid
    }

    private sealed class GridTileVisual(SnapZoneKind kind, Border border)
    {
        public SnapZoneKind Kind { get; } = kind;
        public Border Border { get; } = border;
    }

    private static readonly SolidColorBrush HintTextBrush = CreateFrozenBrush(Color.FromArgb(0xEB, 0xF1, 0xF5, 0xF9));
    private static readonly SolidColorBrush HintBgBrush = CreateFrozenBrush(Color.FromArgb(0xB8, 0x11, 0x16, 0x22));
    private static readonly SolidColorBrush HintBorderBrush = CreateFrozenBrush(Color.FromArgb(0x66, 0x94, 0xA3, 0xB8));
    private static readonly SolidColorBrush FallbackTitleBrush = CreateFrozenBrush(Colors.White);
    private static readonly Thickness NormalTileThickness = new(1.5);
    private static readonly Thickness HoverTileThickness = new(2.5);
    private static readonly Thickness EdgePreviewThickness = new(2.5);
    private static readonly Thickness TargetPreviewThickness = new(2.0);
    private static readonly CornerRadius ZoneCornerRadius = new(10);

    private bool _allowClose;
    private nint _hwnd;

    // Кэш drag-сессии: исключает повторное чтение реестра DWM, пересоздание кистей и пересборку Canvas.
    private ActiveOverlayMode _activeMode = ActiveOverlayMode.None;
    private string _positionedMonitorKey = string.Empty;
    private double _positionedScale = 1.0;
    private string _gridMonitorKey = string.Empty;
    private string? _sessionAccentHex;
    private Color _sessionAccentColor;
    private double _sessionOpacity = -1;

    private Brush? _backdropBrush;
    private Brush? _edgeFillBrush;
    private Brush? _accentBorderBrush;
    private Brush? _targetPreviewFillBrush;
    private Brush? _normalTileBg;
    private Brush? _normalTileBorder;
    private Brush? _hoverTileBg;
    private Brush? _hoverTileBorder;

    private Border? _edgeBorder;
    private TextBlock? _edgeTitleText;

    private Border? _gridBackdrop;
    private Border? _gridTargetPreview;
    private readonly List<GridTileVisual> _gridTileVisuals = [];
    private readonly Dictionary<SnapZoneKind, GridTileVisual> _gridTileByKind = [];
    private Border? _hintBadge;
    private TextBlock? _hintText;
    private string _lastModifierLabel = string.Empty;
    private SnapZoneKind? _lastHoveredKind;
    private GridTileVisual? _lastHoveredVisual;
    private bool _hasLastHoveredState;

    public nint Handle => _hwnd;

    public SnapOverlayWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        if (_hwnd != nint.Zero)
        {
            NativeWindowOverlayHelper.ApplyClickThroughTopmostStyle(_hwnd);
        }
    }

    public void ShowEdgePreview(
        MonitorInfo monitor,
        SnapZoneDefinition zone,
        string accentColorHex = AppSettings.AutoGridColorValue,
        double fillOpacity = 0.35)
    {
        double scale = EnsureShownAndPositioned(monitor);
        bool brushesUpdated = EnsureSessionBrushes(accentColorHex, fillOpacity);

        if (_activeMode != ActiveOverlayMode.EdgePreview || _edgeBorder is null || _edgeTitleText is null)
        {
            ClearVisualTree();

            _edgeBorder = CreateZoneHighlightBorder(
                zone.DisplayName,
                _edgeFillBrush!,
                _accentBorderBrush!,
                EdgePreviewThickness,
                showTitle: true,
                out _edgeTitleText);

            OverlayCanvas.Children.Add(_edgeBorder);
            _activeMode = ActiveOverlayMode.EdgePreview;
        }
        else
        {
            if (brushesUpdated)
            {
                _edgeBorder.Background = _edgeFillBrush!;
                _edgeBorder.BorderBrush = _accentBorderBrush!;
            }

            _edgeTitleText.Text = zone.DisplayName;
        }

        PositionElementOnCanvas(_edgeBorder, monitor, zone.Bounds, scale, insetPx: 4);
    }

    public void ShowShiftGrid(
        MonitorInfo monitor,
        IReadOnlyList<SnapGridTile> tiles,
        SnapGridTile? hoveredTile,
        string accentColorHex = AppSettings.AutoGridColorValue,
        double fillOpacity = 0.35,
        string modifierKeyLabel = "Shift")
    {
        double scale = EnsureShownAndPositioned(monitor);
        bool brushesUpdated = EnsureSessionBrushes(accentColorHex, fillOpacity);
        string monitorKey = BuildMonitorKey(monitor);

        bool canReuseGrid = _activeMode == ActiveOverlayMode.ShiftGrid &&
                            string.Equals(_gridMonitorKey, monitorKey, StringComparison.Ordinal) &&
                            CanReuseTileVisuals(tiles);

        if (!canReuseGrid)
        {
            RebuildShiftGridVisuals(monitor, tiles, scale, modifierKeyLabel);
            _activeMode = ActiveOverlayMode.ShiftGrid;
            _gridMonitorKey = monitorKey;
            _lastModifierLabel = modifierKeyLabel;
            _hasLastHoveredState = false;
            brushesUpdated = true;
        }
        else if (brushesUpdated && _gridBackdrop is not null)
        {
            _gridBackdrop.Background = _backdropBrush!;
        }

        SnapZoneKind? nextHoveredKind = hoveredTile?.TargetZone.Kind;
        bool hoverChanged = !_hasLastHoveredState || _lastHoveredKind != nextHoveredKind;

        if (_gridTargetPreview is not null && (brushesUpdated || hoverChanged))
        {
            if (hoveredTile is not null)
            {
                if (brushesUpdated)
                {
                    _gridTargetPreview.Background = _targetPreviewFillBrush!;
                    _gridTargetPreview.BorderBrush = _accentBorderBrush!;
                }

                if (hoverChanged)
                {
                    PositionElementOnCanvas(_gridTargetPreview, monitor, hoveredTile.TargetZone.Bounds, scale, insetPx: 2);
                }

                _gridTargetPreview.Visibility = Visibility.Visible;
            }
            else
            {
                _gridTargetPreview.Visibility = Visibility.Collapsed;
            }
        }

        if (brushesUpdated || !_hasLastHoveredState)
        {
            GridTileVisual? nextVisual = null;
            foreach (GridTileVisual visual in _gridTileVisuals)
            {
                bool isHovered = nextHoveredKind.HasValue && visual.Kind == nextHoveredKind.Value;
                if (isHovered)
                {
                    nextVisual = visual;
                }

                ApplyTileStyle(visual.Border, isHovered);
            }

            _lastHoveredVisual = nextVisual;
            _lastHoveredKind = nextHoveredKind;
            _hasLastHoveredState = true;
        }
        else if (hoverChanged)
        {
            if (_lastHoveredVisual is not null)
            {
                ApplyTileStyle(_lastHoveredVisual.Border, isHovered: false);
            }

            GridTileVisual? nextVisual = nextHoveredKind.HasValue && _gridTileByKind.TryGetValue(nextHoveredKind.Value, out GridTileVisual? found)
                ? found
                : null;
            if (nextVisual is not null)
            {
                ApplyTileStyle(nextVisual.Border, isHovered: true);
            }

            _lastHoveredVisual = nextVisual;
            _lastHoveredKind = nextHoveredKind;
        }

        if (!string.Equals(_lastModifierLabel, modifierKeyLabel, StringComparison.Ordinal))
        {
            _lastModifierLabel = modifierKeyLabel;
            UpdateHintBadge(monitor, scale, modifierKeyLabel);
        }
    }

    public void HideOverlay()
    {
        ClearVisualTree();
        ResetSessionCache();

        if (IsVisible)
        {
            Hide();
        }
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            HideOverlay();
            return;
        }

        base.OnClosing(e);
    }

    private void RebuildShiftGridVisuals(
        MonitorInfo monitor,
        IReadOnlyList<SnapGridTile> tiles,
        double scale,
        string modifierKeyLabel)
    {
        ClearVisualTree();

        _gridBackdrop = new Border
        {
            Width = monitor.Bounds.Width / scale,
            Height = monitor.Bounds.Height / scale,
            Background = _backdropBrush!
        };
        Canvas.SetLeft(_gridBackdrop, 0);
        Canvas.SetTop(_gridBackdrop, 0);
        OverlayCanvas.Children.Add(_gridBackdrop);

        _gridTargetPreview = CreateZoneHighlightBorder(
            string.Empty,
            _targetPreviewFillBrush!,
            _accentBorderBrush!,
            TargetPreviewThickness,
            showTitle: false,
            out _);
        _gridTargetPreview.Visibility = Visibility.Collapsed;
        OverlayCanvas.Children.Add(_gridTargetPreview);

        foreach (SnapGridTile tile in tiles)
        {
            Border tileBorder = CreateZoneHighlightBorder(
                tile.TargetZone.DisplayName,
                _normalTileBg!,
                _normalTileBorder!,
                NormalTileThickness,
                showTitle: true,
                out _);

            PositionElementOnCanvas(tileBorder, monitor, tile.TileBounds, scale, insetPx: 0);
            OverlayCanvas.Children.Add(tileBorder);
            var visual = new GridTileVisual(tile.TargetZone.Kind, tileBorder);
            _gridTileVisuals.Add(visual);
            _gridTileByKind[visual.Kind] = visual;
        }

        _hintText = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = HintTextBrush
        };

        _hintBadge = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 6, 14, 6),
            Background = HintBgBrush,
            BorderBrush = HintBorderBrush,
            BorderThickness = new Thickness(1),
            Child = _hintText
        };
        OverlayCanvas.Children.Add(_hintBadge);
        UpdateHintBadge(monitor, scale, modifierKeyLabel);
    }

    private void UpdateHintBadge(MonitorInfo monitor, double scale, string modifierKeyLabel)
    {
        if (_hintBadge is null || _hintText is null)
        {
            return;
        }

        WindowRect work = monitor.WorkArea.IsEmpty ? monitor.Bounds : monitor.WorkArea;
        string keyText = string.IsNullOrWhiteSpace(modifierKeyLabel) ? "Shift" : modifierKeyLabel;
        _hintText.Text = $"Чтобы отменить — отпустите {keyText}, не отпуская кнопку мыши";

        _hintBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size desired = _hintBadge.DesiredSize;

        double workLeftDip = (work.Left - monitor.Bounds.Left) / scale;
        double workWidthDip = work.Width / scale;
        double workBottomDip = (work.Bottom - monitor.Bounds.Top) / scale;

        double leftDip = workLeftDip + Math.Max(8, (workWidthDip - desired.Width) / 2);
        double topDip = Math.Max(8, workBottomDip - desired.Height - 14);

        Canvas.SetLeft(_hintBadge, leftDip);
        Canvas.SetTop(_hintBadge, topDip);
    }

    private bool CanReuseTileVisuals(IReadOnlyList<SnapGridTile> tiles)
    {
        if (_gridTileVisuals.Count != tiles.Count)
        {
            return false;
        }

        for (int i = 0; i < tiles.Count; i++)
        {
            if (_gridTileVisuals[i].Kind != tiles[i].TargetZone.Kind)
            {
                return false;
            }
        }

        return true;
    }

    private void ClearVisualTree()
    {
        OverlayCanvas.Children.Clear();
        _activeMode = ActiveOverlayMode.None;
        _gridMonitorKey = string.Empty;
        _edgeBorder = null;
        _edgeTitleText = null;
        _gridBackdrop = null;
        _gridTargetPreview = null;
        _gridTileVisuals.Clear();
        _gridTileByKind.Clear();
        _hintBadge = null;
        _hintText = null;
        _lastModifierLabel = string.Empty;
        _lastHoveredKind = null;
        _lastHoveredVisual = null;
        _hasLastHoveredState = false;
    }

    private void ResetSessionCache()
    {
        _positionedMonitorKey = string.Empty;
        _positionedScale = 1.0;
        _sessionAccentHex = null;
        _sessionOpacity = -1;
        _backdropBrush = null;
        _edgeFillBrush = null;
        _accentBorderBrush = null;
        _targetPreviewFillBrush = null;
        _normalTileBg = null;
        _normalTileBorder = null;
        _hoverTileBg = null;
        _hoverTileBorder = null;
    }

    private bool EnsureSessionBrushes(string accentColorHex, double fillOpacity)
    {
        string normalizedHex = string.IsNullOrWhiteSpace(accentColorHex)
            ? AppSettings.AutoGridColorValue
            : accentColorHex.Trim();
        double clampedOpacity = Math.Clamp(fillOpacity, 0.15, 0.85);

        if (_backdropBrush is not null &&
            string.Equals(_sessionAccentHex, normalizedHex, StringComparison.OrdinalIgnoreCase) &&
            Math.Abs(_sessionOpacity - clampedOpacity) < 0.001)
        {
            return false;
        }

        // Читаем системный цвет акцента один раз на drag-сессию при изменении параметра.
        if (!string.Equals(_sessionAccentHex, normalizedHex, StringComparison.OrdinalIgnoreCase))
        {
            _sessionAccentColor = SystemAccentColorResolver.ResolveAccentColor(normalizedHex);
            _sessionAccentHex = normalizedHex;
        }

        _sessionOpacity = clampedOpacity;
        Color accent = _sessionAccentColor;

        _backdropBrush = CreateFrozenBrush(Color.FromArgb(ToAlpha(clampedOpacity * 0.45), 0x0A, 0x0E, 0x16));
        _edgeFillBrush = CreateFrozenBrush(Color.FromArgb(ToAlpha(clampedOpacity), accent.R, accent.G, accent.B));
        _accentBorderBrush = CreateFrozenBrush(accent);
        _targetPreviewFillBrush = CreateFrozenBrush(Color.FromArgb(ToAlpha(clampedOpacity * 0.45), accent.R, accent.G, accent.B));
        _normalTileBg = CreateFrozenBrush(Color.FromArgb(ToAlpha(Math.Clamp(clampedOpacity + 0.08, 0.20, 0.85)), 0x16, 0x1B, 0x26));
        _normalTileBorder = CreateFrozenBrush(Color.FromArgb(ToAlpha(0.65), accent.R, accent.G, accent.B));
        _hoverTileBg = CreateFrozenBrush(Color.FromArgb(ToAlpha(Math.Clamp(clampedOpacity + 0.20, 0.30, 0.90)), accent.R, accent.G, accent.B));
        _hoverTileBorder = _accentBorderBrush;
        return true;
    }

    private double EnsureShownAndPositioned(MonitorInfo monitor)
    {
        string monitorKey = BuildMonitorKey(monitor);
        if (IsVisible && _hwnd != nint.Zero && string.Equals(_positionedMonitorKey, monitorKey, StringComparison.Ordinal))
        {
            return _positionedScale;
        }

        if (!IsVisible)
        {
            Show();
        }

        if (_hwnd == nint.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
            NativeWindowOverlayHelper.ApplyClickThroughTopmostStyle(_hwnd);
        }

        if (_hwnd != nint.Zero)
        {
            NativeWindowOverlayHelper.PositionTopmostOverlay(_hwnd, monitor.Bounds);
            _positionedMonitorKey = monitorKey;
        }

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double scale = dpi.DpiScaleX > 0.1 ? dpi.DpiScaleX : Math.Max(0.5, monitor.ScaleFactor);
        _positionedScale = scale;
        OverlayCanvas.Width = monitor.Bounds.Width / scale;
        OverlayCanvas.Height = monitor.Bounds.Height / scale;
        return scale;
    }

    private void ApplyTileStyle(Border border, bool isHovered)
    {
        border.Background = isHovered ? _hoverTileBg! : _normalTileBg!;
        border.BorderBrush = isHovered ? _hoverTileBorder! : _normalTileBorder!;
        border.BorderThickness = isHovered ? HoverTileThickness : NormalTileThickness;
    }

    private static void PositionElementOnCanvas(Border element, MonitorInfo monitor, WindowRect rectPx, double scale, int insetPx)
    {
        double leftDip = (rectPx.Left - monitor.Bounds.Left + insetPx) / scale;
        double topDip = (rectPx.Top - monitor.Bounds.Top + insetPx) / scale;
        double widthDip = Math.Max(20, (rectPx.Width - insetPx * 2) / scale);
        double heightDip = Math.Max(20, (rectPx.Height - insetPx * 2) / scale);

        element.Width = widthDip;
        element.Height = heightDip;
        Canvas.SetLeft(element, leftDip);
        Canvas.SetTop(element, topDip);
    }

    private Border CreateZoneHighlightBorder(
        string title,
        Brush background,
        Brush borderBrush,
        Thickness thickness,
        bool showTitle,
        out TextBlock? titleBlock)
    {
        titleBlock = null;
        var border = new Border
        {
            CornerRadius = ZoneCornerRadius,
            Background = background,
            BorderBrush = borderBrush,
            BorderThickness = thickness
        };

        if (showTitle)
        {
            titleBlock = new TextBlock
            {
                Text = title,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12),
                Foreground = TryFindThemeBrush("TextFillColorPrimaryBrush")
            };
            border.Child = titleBlock;
        }

        return border;
    }

    private Brush TryFindThemeBrush(string key)
    {
        if (TryFindResource(key) is Brush resourceBrush)
        {
            return resourceBrush;
        }

        return FallbackTitleBrush;
    }

    private static string BuildMonitorKey(MonitorInfo monitor) =>
        $"{monitor.DeviceName}|{monitor.Bounds.Left},{monitor.Bounds.Top},{monitor.Bounds.Width}x{monitor.Bounds.Height}|{monitor.DpiX}";

    private static byte ToAlpha(double opacity) =>
        (byte)Math.Clamp((int)Math.Round(opacity * 255), 0, 255);

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
