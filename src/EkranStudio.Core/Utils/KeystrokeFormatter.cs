namespace EkranStudio.Core.Utils;

/// <summary>
/// Privacy-safe keystroke formatter for the optional Keystroke HUD overlay.
/// Formats chords with Ctrl/Alt/Win, function keys, and navigation/action keys;
/// intentionally ignores bare typing characters so passwords and private messages are never shown.
/// </summary>
public static class KeystrokeFormatter
{
    public static string? Format(int vkCode, bool ctrl, bool alt, bool shift, bool win)
    {
        // Ignore lone modifier key presses
        if (vkCode is 0x10 or 0xA0 or 0xA1 // Shift
                   or 0x11 or 0xA2 or 0xA3 // Ctrl
                   or 0x12 or 0xA4 or 0xA5 // Alt
                   or 0x5B or 0x5C)        // Win
        {
            return null;
        }

        string? mainKey = GetKeyLabel(vkCode);
        if (mainKey is null) return null;

        bool hasNonShiftModifier = ctrl || alt || win;
        bool isFunctionOrSpecial = IsFunctionKey(vkCode) || IsActionOrNavKey(vkCode);

        // Privacy rule: ignore bare alphanumeric/punctuation typing without Ctrl/Alt/Win
        if (!hasNonShiftModifier && !isFunctionOrSpecial)
        {
            return null;
        }

        var parts = new List<string>(5);
        if (ctrl) parts.Add("Ctrl");
        if (alt) parts.Add("Alt");
        if (shift) parts.Add("Shift");
        if (win) parts.Add("Win");
        parts.Add(mainKey);
        return string.Join(" + ", parts);
    }

    private static bool IsFunctionKey(int vk) => vk is >= 0x70 and <= 0x87; // F1..F24

    private static bool IsActionOrNavKey(int vk) => vk is
        0x08 or // Backspace
        0x09 or // Tab
        0x0D or // Enter
        0x1B or // Esc
        0x20 or // Space
        0x21 or // PgUp
        0x22 or // PgDn
        0x23 or // End
        0x24 or // Home
        0x25 or 0x26 or 0x27 or 0x28 or // Arrows
        0x2C or // PrintScreen
        0x2D or // Insert
        0x2E;   // Delete

    private static string? GetKeyLabel(int vk)
    {
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString(); // A-Z
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString(); // 0-9
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x6F}";       // F1-F24
        if (vk is >= 0x60 and <= 0x69) return $"Num{vk - 0x60}";     // Numpad 0-9

        return vk switch
        {
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x1B => "Esc",
            0x20 => "Space",
            0x21 => "PgUp",
            0x22 => "PgDn",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "←",
            0x26 => "↑",
            0x27 => "→",
            0x28 => "↓",
            0x2C => "PrtScr",
            0x2D => "Ins",
            0x2E => "Del",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            0x6A => "Num*",
            0x6B => "Num+",
            0x6D => "Num-",
            0x6E => "Num.",
            0x6F => "Num/",
            _ => null,
        };
    }
}
