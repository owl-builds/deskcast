using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.Core.Services;

namespace DeskCast.Views;

/// <summary>
/// Полупрозрачный click-through оверлей для подсветки зон привязки и сетки зон.
/// </summary>
public partial class SnapOverlayWindow : Window
{
    private bool _allowClose;
    private nint _hwnd;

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
            long exStyle = NativeMethods.GetWindowLongPtrW(_hwnd, NativeConstants.GWL_EXSTYLE).ToInt64();
            exStyle |= NativeConstants.WS_EX_NOACTIVATE
                     | NativeConstants.WS_EX_TRANSPARENT
                     | NativeConstants.WS_EX_TOOLWINDOW
                     | NativeConstants.WS_EX_TOPMOST;
            NativeMethods.SetWindowLongPtrW(_hwnd, NativeConstants.GWL_EXSTYLE, (nint)exStyle);
        }
    }

    public void ShowEdgePreview(
        MonitorInfo monitor,
        SnapZoneDefinition zone,
        string accentColorHex = AppSettings.AutoGridColorValue,
        double fillOpacity = 0.35)
    {
        double scale = EnsureShownAndPositioned(monitor);
        OverlayCanvas.Children.Clear();

        Color accent = ParseAccentColor(accentColorHex);
        double clampedOpacity = Math.Clamp(fillOpacity, 0.15, 0.85);

        Border zoneBox = CreateZoneHighlightBorder(
            zone.DisplayName,
            new SolidColorBrush(Color.FromArgb(ToAlpha(clampedOpacity), accent.R, accent.G, accent.B)),
            new SolidColorBrush(accent),
            thickness: 2.5,
            showTitle: true);

        PlaceOnCanvas(zoneBox, monitor, zone.Bounds, scale, insetPx: 4);
        OverlayCanvas.UpdateLayout();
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
        OverlayCanvas.Children.Clear();

        Color accent = ParseAccentColor(accentColorHex);
        double clampedOpacity = Math.Clamp(fillOpacity, 0.15, 0.85);

        // Лёгкое затемнение экрана, чтобы окна за сеткой хорошо просматривались.
        var backdrop = new Border
        {
            Width = monitor.Bounds.Width / scale,
            Height = monitor.Bounds.Height / scale,
            Background = new SolidColorBrush(Color.FromArgb(ToAlpha(clampedOpacity * 0.45), 0x0A, 0x0E, 0x16))
        };
        Canvas.SetLeft(backdrop, 0);
        Canvas.SetTop(backdrop, 0);
        OverlayCanvas.Children.Add(backdrop);

        if (hoveredTile is not null)
        {
            Border targetPreview = CreateZoneHighlightBorder(
                string.Empty,
                new SolidColorBrush(Color.FromArgb(ToAlpha(clampedOpacity * 0.45), accent.R, accent.G, accent.B)),
                new SolidColorBrush(accent),
                thickness: 2.0,
                showTitle: false);
            PlaceOnCanvas(targetPreview, monitor, hoveredTile.TargetZone.Bounds, scale, insetPx: 2);
        }

        Brush normalBg = new SolidColorBrush(Color.FromArgb(ToAlpha(Math.Clamp(clampedOpacity + 0.08, 0.20, 0.85)), 0x16, 0x1B, 0x26));
        Brush normalBorder = new SolidColorBrush(Color.FromArgb(ToAlpha(0.65), accent.R, accent.G, accent.B));
        Brush hoverBg = new SolidColorBrush(Color.FromArgb(ToAlpha(Math.Clamp(clampedOpacity + 0.20, 0.30, 0.90)), accent.R, accent.G, accent.B));
        Brush hoverBorder = new SolidColorBrush(accent);

        foreach (SnapGridTile tile in tiles)
        {
            bool isHovered = hoveredTile is not null && hoveredTile.TargetZone.Kind == tile.TargetZone.Kind;
            Border tileBorder = CreateZoneHighlightBorder(
                tile.TargetZone.DisplayName,
                isHovered ? hoverBg : normalBg,
                isHovered ? hoverBorder : normalBorder,
                thickness: isHovered ? 2.5 : 1.5,
                showTitle: true);

            PlaceOnCanvas(tileBorder, monitor, tile.TileBounds, scale, insetPx: 0);
        }

        AddCancelHintBadge(monitor, scale, modifierKeyLabel);

        OverlayCanvas.UpdateLayout();
    }

    private void AddCancelHintBadge(MonitorInfo monitor, double scale, string modifierKeyLabel)
    {
        WindowRect work = monitor.WorkArea.IsEmpty ? monitor.Bounds : monitor.WorkArea;
        string keyText = string.IsNullOrWhiteSpace(modifierKeyLabel) ? "Shift" : modifierKeyLabel;

        var hintText = new TextBlock
        {
            Text = $"Чтобы отменить — отпустите {keyText}, не отпуская кнопку мыши",
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = new SolidColorBrush(Color.FromArgb(0xEB, 0xF1, 0xF5, 0xF9))
        };

        var hintBadge = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 6, 14, 6),
            Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x11, 0x16, 0x22)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x94, 0xA3, 0xB8)),
            BorderThickness = new Thickness(1),
            Child = hintText
        };

        hintBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size desired = hintBadge.DesiredSize;

        double workLeftDip = (work.Left - monitor.Bounds.Left) / scale;
        double workWidthDip = work.Width / scale;
        double workBottomDip = (work.Bottom - monitor.Bounds.Top) / scale;

        double leftDip = workLeftDip + Math.Max(8, (workWidthDip - desired.Width) / 2);
        double topDip = Math.Max(8, workBottomDip - desired.Height - 14);

        Canvas.SetLeft(hintBadge, leftDip);
        Canvas.SetTop(hintBadge, topDip);
        OverlayCanvas.Children.Add(hintBadge);
    }

    public void HideOverlay()
    {
        OverlayCanvas.Children.Clear();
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

    private double EnsureShownAndPositioned(MonitorInfo monitor)
    {
        if (!IsVisible)
        {
            Show();
        }

        if (_hwnd == nint.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
        }

        if (_hwnd != nint.Zero)
        {
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeConstants.HWND_TOPMOST,
                monitor.Bounds.Left,
                monitor.Bounds.Top,
                monitor.Bounds.Width,
                monitor.Bounds.Height,
                NativeConstants.SWP_NOACTIVATE | NativeConstants.SWP_SHOWWINDOW);
        }

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double scale = dpi.DpiScaleX > 0.1 ? dpi.DpiScaleX : Math.Max(0.5, monitor.ScaleFactor);
        OverlayCanvas.Width = monitor.Bounds.Width / scale;
        OverlayCanvas.Height = monitor.Bounds.Height / scale;
        return scale;
    }

    private void PlaceOnCanvas(Border element, MonitorInfo monitor, WindowRect rectPx, double scale, int insetPx)
    {
        double leftDip = (rectPx.Left - monitor.Bounds.Left + insetPx) / scale;
        double topDip = (rectPx.Top - monitor.Bounds.Top + insetPx) / scale;
        double widthDip = Math.Max(20, (rectPx.Width - insetPx * 2) / scale);
        double heightDip = Math.Max(20, (rectPx.Height - insetPx * 2) / scale);

        element.Width = widthDip;
        element.Height = heightDip;
        Canvas.SetLeft(element, leftDip);
        Canvas.SetTop(element, topDip);
        OverlayCanvas.Children.Add(element);
    }

    private Border CreateZoneHighlightBorder(
        string title,
        Brush background,
        Brush borderBrush,
        double thickness,
        bool showTitle)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = background,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(thickness)
        };

        if (showTitle && !string.IsNullOrWhiteSpace(title))
        {
            border.Child = new TextBlock
            {
                Text = title,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12),
                Foreground = TryFindThemeBrush("TextFillColorPrimaryBrush", Colors.White)
            };
        }

        return border;
    }

    private Brush TryFindThemeBrush(string key, Color fallbackColor)
    {
        if (TryFindResource(key) is Brush resourceBrush)
        {
            return resourceBrush;
        }

        return new SolidColorBrush(fallbackColor);
    }

    private static byte ToAlpha(double opacity)
    {
        return (byte)Math.Clamp((int)Math.Round(opacity * 255), 0, 255);
    }

    private static Color ParseAccentColor(string? hex)
    {
        return SystemAccentColorResolver.ResolveAccentColor(hex);
    }
}
