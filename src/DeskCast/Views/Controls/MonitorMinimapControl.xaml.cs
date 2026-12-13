using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using DeskCast.Core.Models;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;
using Wpf.Ui.Appearance;

namespace DeskCast.Views.Controls;

/// <summary>
/// Интерактивная пропорциональная миникарта мониторов и окон пресета, адаптирующаяся к теме оформления.
/// </summary>
public partial class MonitorMinimapControl : UserControl
{

    public static readonly DependencyProperty MonitorsProperty = DependencyProperty.Register(
        nameof(Monitors),
        typeof(IReadOnlyList<MonitorInfo>),
        typeof(MonitorMinimapControl),
        new PropertyMetadata(null, OnVisualDataChanged));

    public static readonly DependencyProperty WindowsProperty = DependencyProperty.Register(
        nameof(Windows),
        typeof(IEnumerable<WindowSnapshot>),
        typeof(MonitorMinimapControl),
        new PropertyMetadata(null, OnVisualDataChanged));

    public static readonly DependencyProperty SelectedWindowIdProperty = DependencyProperty.Register(
        nameof(SelectedWindowId),
        typeof(Guid?),
        typeof(MonitorMinimapControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnVisualDataChanged));

    public static readonly DependencyProperty IsInteractiveProperty = DependencyProperty.Register(
        nameof(IsInteractive),
        typeof(bool),
        typeof(MonitorMinimapControl),
        new PropertyMetadata(true, OnVisualDataChanged));

    public static readonly DependencyProperty IconServiceProperty = DependencyProperty.Register(
        nameof(IconService),
        typeof(IIconService),
        typeof(MonitorMinimapControl),
        new PropertyMetadata(null, OnVisualDataChanged));

    public static readonly DependencyProperty RefreshTokenProperty = DependencyProperty.Register(
        nameof(RefreshToken),
        typeof(int),
        typeof(MonitorMinimapControl),
        new PropertyMetadata(0, OnVisualDataChanged));

    public IReadOnlyList<MonitorInfo>? Monitors
    {
        get => (IReadOnlyList<MonitorInfo>?)GetValue(MonitorsProperty);
        set => SetValue(MonitorsProperty, value);
    }

    public IEnumerable<WindowSnapshot>? Windows
    {
        get => (IEnumerable<WindowSnapshot>?)GetValue(WindowsProperty);
        set => SetValue(WindowsProperty, value);
    }

    public Guid? SelectedWindowId
    {
        get => (Guid?)GetValue(SelectedWindowIdProperty);
        set => SetValue(SelectedWindowIdProperty, value);
    }

    public bool IsInteractive
    {
        get => (bool)GetValue(IsInteractiveProperty);
        set => SetValue(IsInteractiveProperty, value);
    }

    public IIconService? IconService
    {
        get => (IIconService?)GetValue(IconServiceProperty);
        set => SetValue(IconServiceProperty, value);
    }

    public int RefreshToken
    {
        get => (int)GetValue(RefreshTokenProperty);
        set => SetValue(RefreshTokenProperty, value);
    }

    public MonitorMinimapControl()
    {
        InitializeComponent();
        MinimapCanvas.SizeChanged += (_, _) => RenderMinimap();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplicationThemeManager.Changed += OnApplicationThemeChanged;
        RenderMinimap();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ApplicationThemeManager.Changed -= OnApplicationThemeChanged;
    }

    private void OnApplicationThemeChanged(ApplicationTheme currentApplicationTheme, Color systemAccent)
    {
        Dispatcher.BeginInvoke(RenderMinimap);
    }

    private Brush ResolveBrush(string resourceKey) =>
        TryFindResource(resourceKey) as Brush ?? Brushes.Transparent;

    private static void OnVisualDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MonitorMinimapControl control)
        {
            control.RenderMinimap();
        }
    }

    private void RenderMinimap()
    {
        MinimapCanvas.Children.Clear();

        IReadOnlyList<MonitorInfo>? monitors = Monitors;
        double width = MinimapCanvas.ActualWidth;
        double height = MinimapCanvas.ActualHeight;

        if (monitors is null || monitors.Count == 0)
        {
            EmptyStateText.Visibility = Visibility.Visible;
            return;
        }

        EmptyStateText.Visibility = Visibility.Collapsed;
        if (width <= 4 || height <= 4)
        {
            return;
        }

        var windowList = Windows?.ToList() ?? [];
        double padding = IsInteractive ? 12.0 : 8.0;
        MinimapLayout layout = MinimapLayoutCalculator.Calculate(monitors, windowList, width, height, padding);

        foreach (MinimapMonitorRect mon in layout.Monitors)
        {
            RenderMonitor(mon);
        }

        foreach (MinimapWindowRect win in layout.Windows)
        {
            RenderWindow(win);
        }
    }

    private void RenderMonitor(MinimapMonitorRect mon)
    {
        var frame = new Border
        {
            Width = mon.Width,
            Height = mon.Height,
            CornerRadius = new CornerRadius(6),
            Background = ResolveBrush("MinimapMonitorBodyBrush"),
            BorderBrush = ResolveBrush(mon.IsPrimary ? "MinimapMonitorPrimaryBorderBrush" : "MinimapMonitorBorderBrush"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true
        };

        var inner = new Grid();
        Brush taskbarBrush = ResolveBrush("MinimapTaskbarBrush");

        // Полоска панели задач по разнице Bounds и WorkArea.
        double bottomBar = (mon.Y + mon.Height) - (mon.WorkY + mon.WorkHeight);
        double topBar = mon.WorkY - mon.Y;
        double leftBar = mon.WorkX - mon.X;
        double rightBar = (mon.X + mon.Width) - (mon.WorkX + mon.WorkWidth);

        if (bottomBar >= 1.5)
        {
            inner.Children.Add(new Border
            {
                Height = Math.Max(3.0, bottomBar),
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = taskbarBrush
            });
        }
        else if (topBar >= 1.5)
        {
            inner.Children.Add(new Border
            {
                Height = Math.Max(3.0, topBar),
                VerticalAlignment = VerticalAlignment.Top,
                Background = taskbarBrush
            });
        }
        else if (leftBar >= 1.5)
        {
            inner.Children.Add(new Border
            {
                Width = Math.Max(3.0, leftBar),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = taskbarBrush
            });
        }
        else if (rightBar >= 1.5)
        {
            inner.Children.Add(new Border
            {
                Width = Math.Max(3.0, rightBar),
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = taskbarBrush
            });
        }

        frame.Child = inner;
        Canvas.SetLeft(frame, mon.X);
        Canvas.SetTop(frame, mon.Y);
        Panel.SetZIndex(frame, 0);
        MinimapCanvas.Children.Add(frame);

        if (mon.Width >= 32 && mon.LabelHeight >= 10)
        {
            string orient = mon.Orientation == MonitorOrientation.Portrait ? "Верт." : "Гориз.";
            string captionText = IsInteractive && mon.Width >= 110
                ? $"{mon.Label} • {orient}"
                : mon.Label;

            var caption = new TextBlock
            {
                Text = captionText,
                Width = Math.Max(1.0, mon.Width - 4),
                Height = mon.LabelHeight,
                FontSize = IsInteractive ? 10 : 8.5,
                Foreground = ResolveBrush("MinimapMonitorLabelBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false
            };

            Canvas.SetLeft(caption, mon.X + 2);
            Canvas.SetTop(caption, mon.LabelY);
            Panel.SetZIndex(caption, 5);
            MinimapCanvas.Children.Add(caption);
        }
    }

    private void RenderWindow(MinimapWindowRect win)
    {
        bool isSelected = SelectedWindowId.HasValue && SelectedWindowId.Value == win.WindowId;

        var container = new Grid
        {
            Width = win.Width,
            Height = win.Height,
            Opacity = win.IsEnabled ? 1.0 : 0.38
        };

        Brush normalBg = ResolveBrush("MinimapWindowNormalBackgroundBrush");
        Brush hoverBg = ResolveBrush("MinimapWindowHoverBackgroundBrush");
        Brush selectedBg = ResolveBrush("MinimapWindowSelectedBackgroundBrush");
        Brush disabledBg = ResolveBrush("MinimapWindowDisabledBackgroundBrush");
        Brush normalBorder = ResolveBrush("MinimapWindowNormalBorderBrush");
        Brush hoverBorder = ResolveBrush("MinimapWindowHoverBorderBrush");
        Brush selectedBorder = ResolveBrush("MinimapWindowSelectedBorderBrush");
        Brush disabledBorder = ResolveBrush("MinimapWindowDisabledBorderBrush");
        Brush titleBrush = ResolveBrush("MinimapWindowTitleBrush");
        Brush subBrush = ResolveBrush("MinimapWindowSubtitleBrush");

        var card = new Border
        {
            CornerRadius = new CornerRadius(4),
            Background = !win.IsEnabled
                ? disabledBg
                : (isSelected ? selectedBg : normalBg),
            BorderBrush = isSelected
                ? selectedBorder
                : (win.IsEnabled ? normalBorder : Brushes.Transparent),
            BorderThickness = new Thickness(isSelected ? 2.0 : (win.IsEnabled ? 1.0 : 0.0)),
            Padding = win.Width >= 34 && win.Height >= 20 ? new Thickness(4, 2, 4, 2) : new Thickness(2),
            ClipToBounds = true
        };

        var content = new Grid();
        if (win.Width >= 22 && win.Height >= 16)
        {
            ImageSource? iconSource = IconService?.GetIcon(win.ProcessPath, win.AppUserModelId);
            bool compactIconOnly = win.Width < 72;

            if (compactIconOnly)
            {
                if (iconSource is not null)
                {
                    double iconSize = Math.Clamp(Math.Min(win.Width, win.Height) - 6, 10, IsInteractive ? 16 : 13);
                    var iconImg = new Image
                    {
                        Source = iconSource,
                        Width = iconSize,
                        Height = iconSize,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.HighQuality);
                    content.Children.Add(iconImg);
                }
                else if (!string.IsNullOrWhiteSpace(win.ProcessName))
                {
                    content.Children.Add(new TextBlock
                    {
                        Text = win.ProcessName[..1].ToUpperInvariant(),
                        FontSize = IsInteractive ? 10 : 8.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = titleBrush,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
            }
            else
            {
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                if (iconSource is not null)
                {
                    double iconSize = Math.Clamp(Math.Min(win.Width, win.Height) - 6, 10, IsInteractive ? 15 : 12);
                    var iconImg = new Image
                    {
                        Source = iconSource,
                        Width = iconSize,
                        Height = iconSize,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 4, 0)
                    };
                    RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.HighQuality);
                    Grid.SetColumn(iconImg, 0);
                    content.Children.Add(iconImg);
                }

                var labelStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                labelStack.Children.Add(new TextBlock
                {
                    Text = win.ProcessName,
                    FontSize = IsInteractive ? 10 : 8.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = titleBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                if (win.Height >= 44 && !string.IsNullOrWhiteSpace(win.DisplaySubtitle))
                {
                    labelStack.Children.Add(new TextBlock
                    {
                        Text = win.DisplaySubtitle,
                        FontSize = IsInteractive ? 8.5 : 7.5,
                        Foreground = subBrush,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }

                Grid.SetColumn(labelStack, 1);
                content.Children.Add(labelStack);
            }
        }

        card.Child = content;
        container.Children.Add(card);

        // Пунктирная рамка для отключённых окон (IsEnabled == false).
        if (!win.IsEnabled)
        {
            var dashedBorder = new Rectangle
            {
                RadiusX = 4,
                RadiusY = 4,
                Stroke = isSelected ? selectedBorder : disabledBorder,
                StrokeThickness = isSelected ? 2.0 : 1.0,
                StrokeDashArray = [4, 2],
                IsHitTestVisible = false
            };
            container.Children.Add(dashedBorder);
        }

        if (IsInteractive)
        {
            string stateLabel = win.IsEnabled ? "Включено в пресет" : "Отключено (не применяется)";
            container.ToolTip = $"{win.ProcessName} — {win.DisplaySubtitle}\n{win.MonitorLabel} • {win.BoundsLabel}\n{stateLabel}";
            container.Cursor = Cursors.Hand;

            container.MouseEnter += (_, _) =>
            {
                if (SelectedWindowId != win.WindowId)
                {
                    card.Background = win.IsEnabled ? hoverBg : disabledBg;
                    if (win.IsEnabled)
                    {
                        card.BorderBrush = hoverBorder;
                    }
                }
            };

            container.MouseLeave += (_, _) =>
            {
                bool nowSelected = SelectedWindowId.HasValue && SelectedWindowId.Value == win.WindowId;
                card.Background = !win.IsEnabled
                    ? disabledBg
                    : (nowSelected ? selectedBg : normalBg);
                if (win.IsEnabled)
                {
                    card.BorderBrush = nowSelected ? selectedBorder : normalBorder;
                }
            };

            container.MouseLeftButtonDown += (_, e) =>
            {
                SelectedWindowId = win.WindowId;
                e.Handled = true;
            };
        }

        Canvas.SetLeft(container, win.X);
        Canvas.SetTop(container, win.Y);
        Panel.SetZIndex(container, isSelected ? 1000 : win.ZIndex);
        MinimapCanvas.Children.Add(container);
    }
}
