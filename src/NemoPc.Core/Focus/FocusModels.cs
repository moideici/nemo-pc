namespace NemoPc.Core.Focus;

/// <summary>Une regle d'un mode : <see cref="Value"/> est un nom de processus (mode inclusion, ex.
/// "WINWORD.EXE") ou un domaine (mode exclusion) — nemo-pc n'interprete que les regles inclusion.</summary>
public sealed record FocusRule
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    public string Value { get; init; } = "";
}

public sealed record FocusRules
{
    public List<FocusRule> Inclusion { get; init; } = new();
    public List<FocusRule> Exclusion { get; init; } = new();
}

/// <summary>Un creneau ou le mode concentration est actif — meme forme que le focusZone de
/// nemo-https (voir focusPlan.js) : <see cref="Days"/> recurrent (1-7, lundi=1) OU <see cref="Date"/>
/// ponctuelle.</summary>
public sealed record FocusZone
{
    public string Id { get; init; } = "";
    public string Mode { get; init; } = ""; // "inclusion" | "exclusion"
    public string? Date { get; init; }
    public List<int>? Days { get; init; }
    public string Start { get; init; } = "";
    public string End { get; init; } = "";
    public string Label { get; init; } = "";
}

public sealed record FocusConfig
{
    public FocusRules Rules { get; init; } = new();
    public List<FocusZone> Zones { get; init; } = new();
}
