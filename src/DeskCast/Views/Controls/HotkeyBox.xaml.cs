using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DeskCast.Core.Models;

namespace DeskCast.Views.Controls;

/// <summary>
/// Контрол для интерактивного захвата глобальной комбинации клавиш.
/// </summary>
public partial class HotkeyBox : UserControl
{
    private const string DefaultPlaceholder = "Не назначена (нажмите для записи)";

    public static readonly DependencyProperty HotkeyProperty =
        DependencyProperty.Register(
            nameof(Hotkey),
            typeof(HotkeyBinding),
            typeof(HotkeyBox),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnHotkeyPropertyChanged));

    public HotkeyBinding? Hotkey
    {
        get => (HotkeyBinding?)GetValue(HotkeyProperty);
        set => SetValue(HotkeyProperty, value);
    }

    public HotkeyBox()
    {
        InitializeComponent();
        UpdateText();
    }

    private static void OnHotkeyPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HotkeyBox box)
        {
            box.UpdateText();
        }
    }

    private void UpdateText()
    {
        InputBox.Text = Hotkey is not null && Hotkey.IsValid ? Hotkey.DisplayText : string.Empty;
    }

    private void InputBox_OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (Hotkey is null || !Hotkey.IsValid)
        {
            InputBox.PlaceholderText = "Нажмите клавиши с модификатором...";
        }
    }

    private void InputBox_OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        InputBox.PlaceholderText = DefaultPlaceholder;
        UpdateText();
    }

    private void InputBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            Keyboard.ClearFocus();
            return;
        }

        if (key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            Hotkey = null;
            return;
        }

        if (IsModifierKey(key))
        {
            return;
        }

        ModifierKeys wpfMods = Keyboard.Modifiers;
        if (wpfMods == ModifierKeys.None)
        {
            // Требуем хотя бы один модификатор, чтобы не перехватывать обычные буквы.
            return;
        }

        HotkeyModifiers mods = HotkeyModifiers.None;
        if (wpfMods.HasFlag(ModifierKeys.Control)) mods |= HotkeyModifiers.Control;
        if (wpfMods.HasFlag(ModifierKeys.Alt)) mods |= HotkeyModifiers.Alt;
        if (wpfMods.HasFlag(ModifierKeys.Shift)) mods |= HotkeyModifiers.Shift;
        if (wpfMods.HasFlag(ModifierKeys.Windows)) mods |= HotkeyModifiers.Win;

        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0)
        {
            return;
        }

        Hotkey = new HotkeyBinding
        {
            Modifiers = mods,
            VirtualKey = vk,
            DisplayText = HotkeyBinding.FormatDisplayText(mods, vk)
        };
    }

    private void ClearButton_OnClick(object sender, RoutedEventArgs e)
    {
        Hotkey = null;
    }

    private static bool IsModifierKey(Key key)
    {
        return key is Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin;
    }
}
