using System.Globalization;
using System.Text;

namespace NemoPc.Core.Ai;

public enum FeedKind { Info, Tool, Ok, Fail, Switch, Model }

/// <summary>
/// Une ligne du journal. <paramref name="Running"/> : l'action a commencé et n'a pas fini ; sinon <paramref name="Duration"/> est sa durée réelle.
/// <paramref name="Ok"/> : faux pour une action en échec (outil refusé, appel au modèle interrompu).
/// </summary>
public sealed record FeedEntry(int Id, DateTimeOffset At, FeedKind Kind, string Text, bool Running = false, TimeSpan? Duration = null, bool Ok = true)
{
    /// <summary>Le symbole de la ligne : → en cours, ✓ réussi, ✗ échec, ⇄ nouvel essai ou bascule, · information.</summary>
    public char Symbol => Kind switch
    {
        FeedKind.Switch => '⇄',
        FeedKind.Info => '·',
        FeedKind.Fail => '✗',
        FeedKind.Ok => '✓',
        _ => Running ? '→' : Ok ? '✓' : '✗'
    };

    /// <summary>« 14:04:10 ✓ Lit un cours · 1,2 s » : début, symbole, nom, durée (une fois finie).</summary>
    public string Line()
    {
        var time = At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        return $"{time} {Symbol} {Text}{(Duration is { } d ? " · " + Seconds(d) : "")}";
    }

    internal static string Seconds(TimeSpan span) => span.TotalSeconds < 10 ? span.TotalSeconds.ToString("0.0", CultureInfo.GetCultureInfo("fr-FR")) + " s"
        : span.TotalMinutes < 1 ? $"{(int)span.TotalSeconds} s" : $"{(int)span.TotalMinutes} min {span.Seconds:00} s";
}

/// <summary>
/// Le journal de la génération : une ligne par action RÉELLE de l'agent, dans l'ordre où elle a eu lieu — appel d'un outil du serveur Nemo (début, fin, durée,
/// réussi ou refusé), appel au modèle, nouvel essai ou bascule de compte ou de fournisseur. Rien n'est deviné : une ligne naît d'un événement observé
/// (<see cref="AgentToolStarted"/>, <see cref="AgentModelStarted"/>…) et se termine par l'événement de fin du même appel. Ni texte du modèle, ni arguments, ni
/// résultat d'outil : le journal ne contient aucun contenu de cours ni aucun jeton. Les fragments de texte (jetons) ne le touchent pas : il ne change que
/// pour une action. Sûr entre fils, pur : testable sans fenêtre.
/// </summary>
public sealed class GenerationFeed
{
    private readonly List<FeedEntry> _entries = [];
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private int _version;

    public GenerationFeed(Func<DateTimeOffset>? now = null) => _now = now ?? (() => DateTimeOffset.Now);

    public IReadOnlyList<FeedEntry> Entries { get { lock (_gate) return _entries.ToList(); } }

    /// <summary>Augmente à chaque ligne ajoutée ou terminée.</summary>
    public int Version { get { lock (_gate) return _version; } }

    /// <summary>Une information de l'app (connexion, nouvel essai, bascule, échec) : une ligne, sans durée.</summary>
    public void Note(FeedKind kind, string text)
    {
        lock (_gate) Append(kind, Short(text, 160));
    }

    /// <summary>Un événement de l'agent. Retourne vrai si le journal a changé (faux pour un fragment de texte : rien à redessiner).</summary>
    public bool Add(AgentEvent e)
    {
        lock (_gate)
        {
            switch (e)
            {
                case AgentModelStarted m: Append(FeedKind.Model, $"Appel au modèle ({m.Model})", running: true); return true;
                case AgentModelFinished m: Finish(FeedKind.Model, $"Appel au modèle ({m.Model})", m.Ok); return true;
                case AgentToolStarted s: Append(FeedKind.Tool, Describe(s.Name, s.ArgumentsJson), running: true); return true;
                case AgentToolFinished f: Finish(FeedKind.Tool, Describe(f.Name, f.ArgumentsJson), f.Ok); return true;
                default: return false; // texte, arguments en cours d'écriture, notes de garde : jamais dans le journal
            }
        }
    }

    private void Append(FeedKind kind, string text, bool running = false)
    {
        _entries.Add(new FeedEntry(_entries.Count, _now(), kind, text, running));
        _version++;
    }

    /// <summary>Termine la dernière action en cours de ce genre (les appels sont séquentiels) ; sans action ouverte, rien n'est inventé.</summary>
    private void Finish(FeedKind kind, string text, bool ok)
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            if (!_entries[i].Running || _entries[i].Kind != kind) continue;
            var open = _entries[i];
            _entries[i] = open with { Running = false, Ok = ok, Duration = _now() - open.At, Text = kind == FeedKind.Model ? open.Text : text };
            _version++;
            return;
        }
    }

    /// <summary>Le nom lisible d'un outil du serveur Nemo (le nom brut si l'app ne le connaît pas : on ne le devine pas).</summary>
    public static string Label(string tool, string? argumentsJson = null) => tool switch
    {
        "prepare" or "prepare_full_session" => "Prépare ta séance",
        "generate" => "Écrit un exercice",
        "get_result" => "Attend ton résultat",
        "get_followup" => "Prépare le rattrapage",
        "get_insight" => "Regarde ton suivi",
        "get_school" => "Consulte ton école",
        "list_documents" => "Liste tes cours",
        "read_document" => "Lit tes cours",
        "validate" => "Vérifie la séance",
        "prepare_review_today" => "Prépare la révision du jour",
        "prepare_deep_dive" => "Prépare l'approfondissement",
        "prepare_restart" => "Prépare la reprise",
        "prepare_exam_scan" => "Prépare la recherche de contrôles",
        "prepare_fiche" => "Prépare une fiche",
        "get_format_doc" => "Lit les règles d'un format",
        "publish_session" => PublishDetector.IsDryRun(argumentsJson) ? "Vérifie la séance" : "Publie la séance",
        "edit_session_draft" => PublishDetector.IsDryRun(argumentsJson) || !HasProperty(argumentsJson, "dryRun") ? "Corrige le brouillon" : "Publie le brouillon",
        "publish_exercise" => PublishDetector.IsDryRun(argumentsJson) ? "Vérifie l'exercice" : "Publie l'exercice",
        "declare_exam" => "Déclare un contrôle",
        "finish_exam_scan" => "Termine la recherche de contrôles",
        "list_class_courses" => "Liste les cours de la classe",
        "read_class_course" => "Lit un cours de la classe",
        "list_courses" => "Liste tes cours",
        "read_course" => "Lit un de tes cours",
        "list_manuals" => "Liste tes manuels",
        "read_manual" => "Lit un manuel",
        "search_manual" => "Cherche dans un manuel",
        "list_mindmaps" => "Liste tes cartes mentales",
        "read_mindmap" => "Lit une carte mentale",
        "list_recent_course_changes" => "Liste les cours modifiés",
        "list_recent_exercises" => "Liste tes derniers exercices",
        "list_homework" => "Lit tes devoirs",
        "get_homework_detail" => "Lit un devoir",
        "get_agenda" => "Lit ton agenda",
        "get_grades" => "Lit tes notes",
        "get_profile" => "Lit ton profil",
        "get_progression" => "Lit ta progression",
        "get_stats" => "Lit tes statistiques",
        "suggest_focus" => "Cherche tes priorités",
        "suggest_daily_review" => "Cherche ce qui a été vu",
        "wait_for_result" => "Attend ton résultat",
        _ => tool
    };

    private static string Describe(string tool, string? argumentsJson) => Label(tool, argumentsJson);

    private static bool HasProperty(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try { using var doc = System.Text.Json.JsonDocument.Parse(json); return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out _); }
        catch (System.Text.Json.JsonException) { return false; }
    }

    private static string Short(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    /// <summary>Le journal complet, une ligne par action (« 14:04:10 ✓ Prépare la séance complète · 3,2 s »).</summary>
    public string Render()
    {
        List<FeedEntry> entries;
        lock (_gate) entries = _entries.ToList();
        var text = new StringBuilder();
        foreach (var entry in entries) text.Append(entry.Line()).Append('\n');
        return text.ToString().TrimEnd();
    }
}
