using NemoPc.Core.Assistants;

namespace NemoPc;

/// <summary>
/// Le modèle demandé à l'assistant, côté application : les réglages courants (gardés dans l'état de l'app), le choix pour un assistant et un contexte
/// (premier plan = le réglage de l'élève, arrière-plan = le plus petit modèle), et le compte rendu dans le journal de ce que la page a vraiment fait.
/// Les motifs et le script de choix sont dans NemoPc.Core (<see cref="ModelPrefs"/>, <see cref="ModelPicker"/>) : testés sans fenêtre.
/// </summary>
internal static class ModelSettings
{
    public static ModelPrefs Current { get; private set; } = ModelPrefs.Default;

    /// <summary>Appelé à chaque changement de réglage pour l'enregistrer (branché par SessionRunner sur l'état de l'app).</summary>
    public static Action<ModelPrefs>? Persist { get; set; }

    public static void Load(ModelPrefs prefs) => Current = prefs.Normalized();

    public static void Update(Func<ModelPrefs, ModelPrefs> change)
    {
        Current = change(Current).Normalized();
        Persist?.Invoke(Current);
    }

    public static ModelPick PickFor(AssistantSite assistant, bool background) => Current.PickFor(assistant, background);

    /// <summary>
    /// Quelques secondes plus tard, lit ce que le script de choix a fini par faire (« ok:model », « no-button »…) et l'écrit dans le journal : la page
    /// d'un assistant change souvent, c'est ainsi qu'on sait QUAND le choix du modèle a cessé de marcher. Sans effet si rien n'était à choisir.
    /// </summary>
    public static async void ReportLater(Locking.LockWindow window, ModelPick pick, string where)
    {
        if (pick.IsNone) return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(16));
            var raw = await window.RunScriptAsync("window.__nemoPick || ''");
            var status = raw.Trim('"');
            var line = $"Modèle ({where}, {pick.Site}) : {(string.IsNullOrEmpty(status) ? "pas de réponse" : status)} — voulu : {pick.Description}.";
            if (status.StartsWith("ok", StringComparison.Ordinal)) Log.Info(line); else Log.Warn(line);
        }
        catch (Exception)
        {
            // fenêtre déjà fermée : rien à dire
        }
    }
}
