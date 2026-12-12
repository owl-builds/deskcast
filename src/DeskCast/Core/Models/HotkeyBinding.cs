using System.Windows.Input;

namespace DeskCast.Core.Models;

/// <summary>
/// Флаги модификаторов для RegisterHotKey.
/// </summary>
[Flags]
public enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008
}

/// <summary>
/// Привязка глобальной горячей клавиши.
/// </summary>
public sealed class HotkeyBinding : IEquatable<HotkeyBinding>
{
    public HotkeyModifiers Modifiers { get; set; }
    public int VirtualKey { get; set; }
    public string DisplayText { get; set; } = string.Empty;

    public bool IsValid => VirtualKey > 0;

    public static HotkeyBinding CreateDefaultQuickSwitcher()
    {
        const HotkeyModifiers modifiers = HotkeyModifiers.Alt;
        const int tildeVk = 0xC0; // VK_OEM_3 (~ / Ё)
        return new HotkeyBinding
        {
            Modifiers = modifiers,
            VirtualKey = tildeVk,
            DisplayText = FormatDisplayText(modifiers, tildeVk)
        };
    }

    public static string FormatDisplayText(HotkeyModifiers modifiers, int virtualKey)
    {
        if (virtualKey <= 0)
        {
            return string.Empty;
        }

        var parts = new List<string>(5);
        if (modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");

        Key key = KeyInterop.KeyFromVirtualKey(virtualKey);
        string keyName = key switch
        {
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => $"Num{key - Key.NumPad0}",
            Key.Oem3 => "~",
            _ => key.ToString()
        };
        parts.Add(keyName);
        return string.Join("+", parts);
    }

    public HotkeyBinding Clone()
    {
        return new HotkeyBinding
        {
            Modifiers = Modifiers,
            VirtualKey = VirtualKey,
            DisplayText = string.IsNullOrWhiteSpace(DisplayText)
                ? FormatDisplayText(Modifiers, VirtualKey)
                : DisplayText
        };
    }

    public bool Equals(HotkeyBinding? other)
    {
        if (other is null) return false;
        return Modifiers == other.Modifiers && VirtualKey == other.VirtualKey;
    }

    public override bool Equals(object? obj) => Equals(obj as HotkeyBinding);

    public override int GetHashCode() => HashCode.Combine(Modifiers, VirtualKey);
}
