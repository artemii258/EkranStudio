using EkranStudio.Core.Models;

namespace EkranStudio.Core.Utils;

public sealed record ParsedHotkey(uint Modifiers, uint VirtualKey, string Normalized);

public static class HotkeyUtils
{
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_NOREPEAT = 0x4000;

    private static readonly Dictionary<string, uint> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20,
        ["Enter"] = 0x0D,
        ["Tab"] = 0x09,
        ["Backspace"] = 0x08,
        ["Delete"] = 0x2E,
        ["Insert"] = 0x2D,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["Up"] = 0x26,
        ["Down"] = 0x28,
        ["Left"] = 0x25,
        ["Right"] = 0x27,
        ["Minus"] = 0xBD,
        ["Equal"] = 0xBB,
        ["NumAdd"] = 0x6B,
        ["NumSub"] = 0x6D,
        ["NumMul"] = 0x6A,
        ["NumDiv"] = 0x6F,
    };

    private static readonly HashSet<string> ModifierNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Ctrl", "Control", "CommandOrControl", "Alt", "Shift", "Win", "Super",
    };

    public static ParsedHotkey? Parse(string? shortcut)
    {
        if (string.IsNullOrWhiteSpace(shortcut)) return null;

        var tokens = shortcut
            .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return null;

        uint mods = 0;
        var normParts = new List<string>();
        bool hasCtrl = false, hasAlt = false, hasShift = false;

        for (int i = 0; i < tokens.Length - 1; i++)
        {
            string t = tokens[i];
            if (t.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("Control", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("CommandOrControl", StringComparison.OrdinalIgnoreCase))
            {
                if (!hasCtrl) { mods |= MOD_CONTROL; hasCtrl = true; }
            }
            else if (t.Equals("Alt", StringComparison.OrdinalIgnoreCase))
            {
                if (!hasAlt) { mods |= MOD_ALT; hasAlt = true; }
            }
            else if (t.Equals("Shift", StringComparison.OrdinalIgnoreCase))
            {
                if (!hasShift) { mods |= MOD_SHIFT; hasShift = true; }
            }
            else
            {
                return null;
            }
        }

        string keyToken = tokens[^1];
        if (ModifierNames.Contains(keyToken)) return null;

        uint? vk = TryResolveVirtualKey(keyToken, out string canonicalKey);
        if (vk is null) return null;

        bool isFunctionKey = canonicalKey.StartsWith('F') && canonicalKey.Length >= 2 &&
                             int.TryParse(canonicalKey[1..], out int fn) && fn is >= 1 and <= 24;

        if (mods == 0 && !isFunctionKey) return null;

        if (hasCtrl) normParts.Add("Ctrl");
        if (hasAlt) normParts.Add("Alt");
        if (hasShift) normParts.Add("Shift");
        normParts.Add(canonicalKey);

        return new ParsedHotkey(mods, vk.Value, string.Join("+", normParts));
    }

    public static string FormatDisplay(string? shortcut)
    {
        if (string.IsNullOrWhiteSpace(shortcut)) return "Не задано";
        var parsed = Parse(shortcut);
        if (parsed is null) return shortcut;
        return parsed.Normalized.Replace("+", " + ").Replace("Space", "Пробел").Replace("Delete", "Del");
    }

    public static HotkeyAction? FindConflict(HotkeyConfig config, HotkeyAction target, string? candidate)
    {
        var parsedCandidate = Parse(candidate);
        if (parsedCandidate is null) return null;

        foreach (HotkeyAction action in Enum.GetValues<HotkeyAction>())
        {
            if (action == target) continue;
            var existing = Parse(config.Get(action));
            if (existing is not null &&
                existing.Modifiers == parsedCandidate.Modifiers &&
                existing.VirtualKey == parsedCandidate.VirtualKey)
            {
                return action;
            }
        }
        return null;
    }

    public static HotkeyConfig Sanitize(HotkeyConfig? input)
    {
        var defaults = HotkeyConfig.CreateDefault();
        if (input is null) return defaults;

        var result = new HotkeyConfig();
        foreach (HotkeyAction action in Enum.GetValues<HotkeyAction>())
        {
            string raw = input.Get(action) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(raw))
            {
                result.Set(action, string.Empty);
            }
            else
            {
                var parsed = Parse(raw);
                result.Set(action, parsed?.Normalized ?? defaults.Get(action));
            }
        }
        return result;
    }

    public static string GetActionTitle(HotkeyAction action) => action switch
    {
        HotkeyAction.ToggleRecording => "Старт / стоп записи",
        HotkeyAction.TogglePause => "Пауза / продолжить",
        HotkeyAction.SelectRegion => "Выбрать область",
        HotkeyAction.ToggleMic => "Вкл / выкл микрофон",
        _ => action.ToString(),
    };

    private static uint? TryResolveVirtualKey(string keyToken, out string canonical)
    {
        canonical = keyToken;
        if (keyToken.Length == 1)
        {
            char c = char.ToUpperInvariant(keyToken[0]);
            if (c is >= 'A' and <= 'Z')
            {
                canonical = c.ToString();
                return c;
            }
            if (c is >= '0' and <= '9')
            {
                canonical = c.ToString();
                return c;
            }
        }

        if (keyToken.StartsWith('F') || keyToken.StartsWith('f'))
        {
            if (int.TryParse(keyToken[1..], out int fn) && fn is >= 1 and <= 24)
            {
                canonical = $"F{fn}";
                return (uint)(0x70 + (fn - 1));
            }
        }

        if (NamedKeys.TryGetValue(keyToken, out uint vk))
        {
            canonical = NamedKeys.First(kv => kv.Value == vk).Key;
            return vk;
        }

        return null;
    }
}
