using System.Text.Json;

namespace NemoPc.Core.Ai;

/// <summary>Ce que Phiby est en train de faire, en une ligne lisible pour l'historique d'actions du panneau (à la manière de « Lit le fichier… », « Édite… » d'un agent de code).</summary>
public sealed record ToolStep(string Label, string Detail, string Kind);

/// <summary>Traduit un appel d'outil en ligne d'historique. Pur : testable sans fenêtre. <c>Kind</c> : read, edit, control, screen, think (sert à l'icône et à l'animation de la bulle).</summary>
public static class ToolStepDescriber
{
    public static ToolStep Describe(string tool, string argumentsJson)
    {
        JsonElement root = default;
        try { root = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson).RootElement.Clone(); }
        catch (JsonException) { /* arguments illisibles : le détail reste vide */ }
        string Str(string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        static string Short(string text, int max = 70) => text.Length <= max ? text : text[..max] + "…";
        string Number(string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? $"[{v}]" : "";

        switch (tool)
        {
            case "suggestions":
                return new(root.ValueKind == JsonValueKind.Object && root.TryGetProperty("afficher", out var show) && show.ValueKind == JsonValueKind.False ? "Masque les boutons de suite" : "Affiche les boutons de suite", "", "think");
            case "proposer_test": return new("Prépare le réglage du test", Short(Str("themes")), "think");
            case "capture_ecran": return new("Regarde l'écran", "", "screen");
            case "fenetre_active": return new("Lit le titre de la fenêtre active", "", "screen");
            case "presse_papiers": return new("Lit le presse-papiers", "", "read");
            case "lister_dossier": return new("Liste le dossier", Short(Str("chemin") is { Length: > 0 } c ? c : "."), "read");
            case "chercher_dans_dossier": return new("Cherche dans le dossier", Short(Str("requete")), "read");
            case "lire_fichier": return new("Lit le fichier", Short(Str("chemin")), "read");
            case "lire_fichier_ouvert": return new("Lit le fichier ouvert", "", "read");
            case "modifier_fichier":
            {
                var replace = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("remplacer", out _);
                return new(replace ? "Édite le fichier" : "Écrit le fichier", Short(Str("chemin")), "edit");
            }
            case "controle_pc": return new("Contrôle le PC", Short(SummarizeActions(root), 120), "control");
            case "web_chercher": return new("Cherche sur le web", Short(Str("requete")), "web");
            case "web_ouvrir": return new("Ouvre la page", Short(Uri.TryCreate(Str("url"), UriKind.Absolute, out var u) ? u.Host + u.AbsolutePath : Str("url")), "web");
            case "web_lire": return new("Lit la page", "", "web");
            case "web_retour": return new("Revient à la page précédente", "", "web");
            case "web_cliquer": return new("Clique dans la page", Number("element"), "control");
            case "web_saisir": return new("Écrit dans la page", Number("element") + " « " + Short(Str("texte"), 40) + " »", "control");
            case "web_defiler": return new("Fait défiler la page", Str("sens"), "control");
        }
        if (tool.StartsWith("read_", StringComparison.Ordinal) || tool.StartsWith("list_", StringComparison.Ordinal)) return new("Lit tes cours Nemo", tool, "read");
        if (tool.StartsWith("search_", StringComparison.Ordinal)) return new("Cherche dans tes manuels", tool, "read");
        return new("Consulte tes données Nemo", tool, "read");
    }

    /// <summary>« clic (320, 240) → texte « bonjour » → Ctrl+S » : les actions d'un enchaînement, dans l'ordre.</summary>
    public static string SummarizeActions(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("actions", out var list) || list.ValueKind != JsonValueKind.Array) return "";
        var parts = new List<string>();
        foreach (var action in list.EnumerateArray())
        {
            if (action.ValueKind != JsonValueKind.Object) continue;
            parts.Add(Describe(action));
        }
        return string.Join(" → ", parts);
    }

    public static string Describe(JsonElement action)
    {
        string Str(string name) => action.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        string Pt() => action.TryGetProperty("x", out var x) && action.TryGetProperty("y", out var y) ? $" ({x}, {y})" : "";
        return Str("type") switch
        {
            "move" => "déplace" + Pt(),
            "click" => "clic" + Pt(),
            "double_click" => "double-clic" + Pt(),
            "right_click" => "clic droit" + Pt(),
            "drag" => "glisse" + Pt(),
            "scroll" => "défile" + Pt(),
            "type" => "texte « " + (Str("text").Length > 24 ? Str("text")[..24] + "…" : Str("text")) + " »",
            "key" => KeyLabel(Str("keys")),
            "wait" => "pause",
            var other => other
        };
    }

    /// <summary>« ctrl+s » → « Ctrl+S », « enter » → « Entrée » : le raccourci tel qu'on le lit sur un clavier.</summary>
    public static string KeyLabel(string keys)
    {
        var parts = keys.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(p => p.ToLowerInvariant() switch
        {
            "ctrl" or "control" => "Ctrl", "alt" => "Alt", "shift" => "Maj", "enter" => "Entrée", "tab" => "Tab", "escape" or "esc" => "Échap", "backspace" => "Retour arrière",
            "delete" => "Suppr", "space" => "Espace", "up" => "↑", "down" => "↓", "left" => "←", "right" => "→", "pageup" => "Page ↑", "pagedown" => "Page ↓",
            var k when k.Length == 1 => k.ToUpperInvariant(),
            var k => char.ToUpperInvariant(k[0]) + k[1..]
        });
        return string.Join("+", parts);
    }
}
