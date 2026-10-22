namespace NemoPc.Core.Ai;

/// <summary>
/// Un raccourci clavier global (« Ctrl+Alt+Space »), prêt pour RegisterHotKey : modificateurs (Alt=1, Ctrl=2, Shift=4, Win=8) et code de touche
/// virtuel Windows. Au moins un modificateur est exigé : une touche seule volerait la frappe à toutes les applications.
/// </summary>
public readonly record struct Hotkey(int Modifiers, int VirtualKey)
{
    public const int Alt = 1, Ctrl = 2, Shift = 4, Win = 8;

    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var modifiers = 0;
        int? key = null;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control" or "ctl": modifiers |= Ctrl; continue;
                case "alt": modifiers |= Alt; continue;
                case "shift" or "maj": modifiers |= Shift; continue;
                case "win" or "windows" or "meta": modifiers |= Win; continue;
            }
            if (key is not null || VirtualKeyOf(raw) is not { } vk) return false; // deux touches, ou touche inconnue
            key = vk;
        }
        if (key is null || modifiers == 0) return false;
        hotkey = new Hotkey(modifiers, key.Value);
        return true;
    }

    private static int? VirtualKeyOf(string name)
    {
        if (name.Length == 1)
        {
            var c = char.ToUpperInvariant(name[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') return c;
        }
        if (name.Length is 2 or 3 && (name[0] is 'f' or 'F') && int.TryParse(name.AsSpan(1), out var n) && n is >= 1 and <= 12) return 0x70 + n - 1;
        return name.ToLowerInvariant() switch
        {
            "space" or "espace" => 0x20,
            "tab" => 0x09,
            "enter" or "entrée" or "entree" => 0x0D,
            "`" or "backtick" or "²" => 0xDE,
            _ => null
        };
    }

    /// <summary>Le texte affichable dans les réglages (« Ctrl+Alt+Space »).</summary>
    public string Display()
    {
        var parts = new List<string>();
        if ((Modifiers & Ctrl) != 0) parts.Add("Ctrl");
        if ((Modifiers & Alt) != 0) parts.Add("Alt");
        if ((Modifiers & Shift) != 0) parts.Add("Shift");
        if ((Modifiers & Win) != 0) parts.Add("Win");
        parts.Add(VirtualKey switch
        {
            0x20 => "Space",
            0x09 => "Tab",
            0x0D => "Enter",
            0xDE => "²",
            >= 0x70 and <= 0x7B => "F" + (VirtualKey - 0x70 + 1),
            _ => ((char)VirtualKey).ToString()
        });
        return string.Join('+', parts);
    }
}
