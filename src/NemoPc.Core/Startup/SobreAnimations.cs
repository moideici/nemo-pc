namespace NemoPc.Core.Startup;

/// <summary>Contrat des mouvements Sobre ; les préférences de réduction l'emportent.</summary>
public sealed record SobreAnimationPlan(int EntryMs, int StepMs, int Distance, int GrowMs, int CounterMs, bool Loop)
{
    public bool Enabled => EntryMs > 0;
}

public static class SobreAnimations
{
    public static SobreAnimationPlan Plan(string? level, bool reduced = false) => reduced || level == "none"
        ? new(0, 0, 0, 0, 0, false)
        : level == "marked" ? new(672, 72, 16, 672, 700, true) : new(420, 45, 8, 420, 700, false);
}
