using System.Text.Json;

namespace NemoPc.Core.Ai;

/// <summary>Où est la dernière capture d'écran sur le bureau : sert à convertir les coordonnées que le modèle lit sur l'IMAGE (réduite) en pixels d'écran.</summary>
public sealed record CaptureGeometry(int Left, int Top, int Width, int Height, double Scale)
{
    /// <summary>Pixels de l'image → pixels d'écran. Faux si le point est hors de l'image.</summary>
    public bool TryToScreen(int x, int y, out int screenX, out int screenY)
    {
        screenX = Left + (int)Math.Round(x / Scale);
        screenY = Top + (int)Math.Round(y / Scale);
        return x >= 0 && y >= 0 && x <= Width * Scale && y <= Height * Scale;
    }
}

/// <summary>
/// Une action du clavier ou de la souris demandée par Phiby. <c>Type</c> : move, click, double_click, right_click, drag, scroll, type, key, wait. Les coordonnées
/// (<c>X</c>, <c>Y</c>, <c>ToX</c>, <c>ToY</c>) sont d'abord celles de l'image de la capture, puis converties en pixels d'écran avant l'exécution.
/// </summary>
public sealed record ControlAction(string Type, int X = 0, int Y = 0, int ToX = 0, int ToY = 0, string? Text = null, string? Keys = null, int Amount = 0, int Ms = 0);

public sealed record ControlOutcome(bool Ok, string Message, int Done);

/// <summary>Ce qui exécute réellement les actions (SendInput sous Windows). Abstrait pour les tests.</summary>
public interface IPhibyControl
{
    Task<ControlOutcome> RunAsync(IReadOnlyList<ControlAction> actions, CancellationToken ct);
}

/// <summary>Un raccourci clavier lu dans un texte (« ctrl+c », « alt+tab », « enter »), ou refusé s'il est dangereux.</summary>
public static class KeyCombo
{
    private static readonly HashSet<string> Modifiers = new(StringComparer.OrdinalIgnoreCase) { "ctrl", "control", "alt", "shift" };
    private static readonly HashSet<string> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        "enter", "tab", "escape", "esc", "backspace", "delete", "space", "up", "down", "left", "right", "home", "end", "pageup", "pagedown", "insert",
        "f1", "f2", "f3", "f4", "f5", "f6", "f7", "f8", "f9", "f10", "f11", "f12"
    };

    /// <summary>Les modificateurs puis la touche, en minuscules. Null et <paramref name="problem"/> si le raccourci est inconnu ou interdit.</summary>
    public static (IReadOnlyList<string> Modifiers, string Key)? Parse(string? text, out string? problem)
    {
        problem = null;
        var parts = (text ?? "").Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(p => p.ToLowerInvariant()).ToList();
        if (parts.Count == 0) { problem = "raccourci vide."; return null; }
        if (parts.Any(p => p is "win" or "windows" or "meta" or "cmd" or "super"))
        {
            problem = "la touche Windows est interdite (elle ouvre le menu Démarrer et lance des programmes).";
            return null;
        }
        var key = parts[^1];
        var mods = parts[..^1].Select(m => m == "control" ? "ctrl" : m).Distinct().ToList();
        if (mods.Any(m => !Modifiers.Contains(m))) { problem = $"modificateur inconnu dans « {text} »."; return null; }
        if (key == "esc") key = "escape";
        var known = key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]) || Named.Contains(key) || key is "," or "." or ";" or "-" or "=" or "/";
        if (!known) { problem = $"touche inconnue : « {key} »."; return null; }
        if (key == "f4" && mods.Contains("alt")) { problem = "Alt+F4 est interdit (il ferme la fenêtre sans demander)."; return null; }
        if (key == "delete" && mods.Contains("ctrl") && mods.Contains("alt")) { problem = "Ctrl+Alt+Suppr est interdit."; return null; }
        if (key == "escape" && mods.Contains("ctrl") && mods.Contains("shift")) { problem = "Ctrl+Maj+Échap est interdit (gestionnaire des tâches)."; return null; }
        return (mods, key);
    }
}

/// <summary>Lecture et vérification de la liste d'actions de Phiby : bornée, et jamais une action qui sortirait du cadre prévu. Pur : testable sans Windows.</summary>
public static class ControlPlan
{
    public const int MaxActions = 20;
    public const int MaxTextLength = 500;
    public const int MaxWaitMs = 3000;

    private static readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase) { "move", "click", "double_click", "right_click", "drag", "scroll", "type", "key", "wait" };

    public static IReadOnlyList<ControlAction>? Parse(string argumentsJson, out string? problem)
    {
        problem = null;
        JsonElement root;
        try { root = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson).RootElement.Clone(); }
        catch (JsonException) { problem = "arguments illisibles (JSON attendu)."; return null; }
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("actions", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            problem = "« actions » est requis : une liste d'actions {type, ...}.";
            return null;
        }
        var actions = new List<ControlAction>();
        foreach (var item in list.EnumerateArray())
        {
            if (actions.Count >= MaxActions) { problem = $"trop d'actions d'un coup (maximum {MaxActions}) : coupe en plusieurs envois."; return null; }
            if (item.ValueKind != JsonValueKind.Object) { problem = $"action {actions.Count + 1} : un objet {{type, ...}} est attendu."; return null; }
            string? Str(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            int Int(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
            bool Has(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number;
            var type = (Str("type") ?? "").ToLowerInvariant();
            var at = $"action {actions.Count + 1} ({type})";
            if (!Types.Contains(type)) { problem = $"action {actions.Count + 1} : type « {Str("type")} » inconnu (move, click, double_click, right_click, drag, scroll, type, key, wait)."; return null; }
            switch (type)
            {
                case "move" or "click" or "double_click" or "right_click" or "scroll":
                    if (!Has("x") || !Has("y")) { problem = $"{at} : x et y sont requis (pixels de l'image de la capture)."; return null; }
                    break;
                case "drag":
                    if (!Has("x") || !Has("y") || !Has("to_x") || !Has("to_y")) { problem = $"{at} : x, y, to_x et to_y sont requis."; return null; }
                    break;
                case "type":
                    if (string.IsNullOrEmpty(Str("text"))) { problem = $"{at} : text est requis."; return null; }
                    if (Str("text")!.Length > MaxTextLength) { problem = $"{at} : texte trop long (maximum {MaxTextLength} caractères)."; return null; }
                    break;
                case "key":
                    if (KeyCombo.Parse(Str("keys"), out var keyProblem) is null) { problem = $"{at} : {keyProblem}"; return null; }
                    break;
            }
            actions.Add(new ControlAction(type, Int("x"), Int("y"), Int("to_x"), Int("to_y"), Str("text"), Str("keys")?.Trim(), Int("amount"), Math.Clamp(Int("ms"), 0, MaxWaitMs)));
        }
        if (actions.Count == 0) { problem = "aucune action."; return null; }
        return actions;
    }

    /// <summary>Passe les coordonnées de l'image de la capture aux pixels d'écran. Null et <paramref name="problem"/> si un point sort de l'image.</summary>
    public static IReadOnlyList<ControlAction>? ToScreen(IReadOnlyList<ControlAction> actions, CaptureGeometry geometry, out string? problem)
    {
        problem = null;
        var result = new List<ControlAction>();
        for (var i = 0; i < actions.Count; i++)
        {
            var a = actions[i];
            var needsPoint = a.Type is "move" or "click" or "double_click" or "right_click" or "scroll" or "drag";
            if (!needsPoint) { result.Add(a); continue; }
            if (!geometry.TryToScreen(a.X, a.Y, out var x, out var y)) { problem = $"action {i + 1} : le point ({a.X}, {a.Y}) est hors de l'image de la capture."; return null; }
            var toX = 0; var toY = 0;
            if (a.Type == "drag" && !geometry.TryToScreen(a.ToX, a.ToY, out toX, out toY)) { problem = $"action {i + 1} : le point d'arrivée ({a.ToX}, {a.ToY}) est hors de l'image."; return null; }
            result.Add(a with { X = x, Y = y, ToX = toX, ToY = toY });
        }
        return result;
    }
}
