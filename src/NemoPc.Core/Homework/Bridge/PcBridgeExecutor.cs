using System.Text.Json;
using NemoPc.Core.Ai;

namespace NemoPc.Core.Homework.Bridge;

/// <summary>
/// Exécute une demande du pont (plan §7.4) : refusée pendant un verrou ; refusée si le droit n'est pas coché À CET INSTANT ; puis les MÊMES outils locaux de
/// lecture que Phiby (fenêtres sensibles refusées, dossier de cours borné), jamais un outil d'écriture ou de pilotage. Chaque lecture est signalée à l'élève.
/// </summary>
public sealed class PcBridgeExecutor
{
    private readonly Func<JacobRights> _rights;
    private readonly Func<bool> _locked;
    private readonly IToolSource _tools;
    private readonly SiteExchange _exchange;
    private readonly Func<JacobRights, object> _state;
    private readonly Func<ImagePart, ImagePart?> _shrink;
    private readonly Action<string, string> _activity;

    /// <param name="localTools">Construit les outils locaux de Phiby avec les droits relus à chaque appel.</param>
    /// <param name="state">L'état de Jacob pour pc_etat, borné aux droits (voir <see cref="JacobEngine.BridgeState"/>).</param>
    /// <param name="shrink">Réduit une image pour le transport (JPEG sous <see cref="PcBridgeProtocol.MaxImageChars"/>), null si impossible.</param>
    /// <param name="activity">(qui, quoi) : « Claude », « a lu ton fichier ouvert », affiché à l'élève et noté au journal du devoir.</param>
    public PcBridgeExecutor(Func<JacobRights> rights, Func<bool> locked, Func<Func<PhibyPermissions>, IToolSource> localTools, SiteExchange exchange,
        Func<JacobRights, object> state, Func<ImagePart, ImagePart?> shrink, Action<string, string> activity)
    {
        _rights = rights;
        _locked = locked;
        _tools = new FilteredToolSource(localTools(() => _rights().ToPhiby()), FilteredToolSource.JacobTools);
        _exchange = exchange;
        _state = state;
        _shrink = shrink;
        _activity = activity;
    }

    private static string Who(string? assistant) => assistant switch { "claude" => "Claude", "chatgpt" => "ChatGPT", _ => "L'assistant" };

    private static BridgeResult Unchecked(string box) =>
        BridgeResult.Refuse($"L'élève n'a pas coché « {box} » dans Jacob (bouton des droits en haut du panneau). Demande-lui de le cocher si tu en as besoin, sinon continue sans : n'invente pas ce que tu n'as pas lu.");

    public async Task<BridgeResult> ExecuteAsync(BridgeCall call, CancellationToken ct)
    {
        if (_locked()) return BridgeResult.Refuse("L'élève est en séance de révision verrouillée : Jacob est fermé et rien n'est lu sur son PC. Arrête-toi là.");
        var rights = _rights();
        var who = Who(call.Assistant);
        switch (call.Tool)
        {
            case "etat":
                return new BridgeResult(true, JsonSerializer.Serialize(_state(rights), JacobStateBuilder.Json));
            case "relecture_publier":
                return _exchange.PublishReview(call.Args);
            case "plan_publier":
                return _exchange.PublishPlan(call.Args);
            case "voir_ecran":
                if (!rights.Screen) return Unchecked("Écran");
                return await ReadAsync("capture_ecran", "{}", who, "a regardé ton écran", "ecran", ct).ConfigureAwait(false);
            case "fenetre_active":
                if (!rights.Screen) return Unchecked("Écran");
                return await ReadAsync("fenetre_active", "{}", who, "a lu le titre de ta fenêtre", null, ct).ConfigureAwait(false);
            case "presse_papiers":
                if (!rights.Clipboard) return Unchecked("Presse-papiers");
                return await ReadAsync("presse_papiers", "{}", who, "a lu ton presse-papiers", null, ct).ConfigureAwait(false);
            case "modifier_fichier":
                if (!rights.Edit) return Unchecked("Modifier mes fichiers texte");
                if (Text(call.Args, "chemin") is not { Length: > 0 and <= 400 } path)
                    return BridgeResult.Refuse("« chemin » est obligatoire (400 caractères au plus).");
                var editArgs = new Dictionary<string, object?> { ["chemin"] = path };
                foreach (var key in new[] { "remplacer", "par", "contenu" })
                    if (Text(call.Args, key) is { } value)
                    {
                        if (value.Length > 500_000) return BridgeResult.Refuse("Le texte proposé dépasse 500 000 caractères.");
                        editArgs[key] = value;
                    }
                ToolOutcome edit;
                try { edit = await _tools.CallAsync("modifier_fichier", JsonSerializer.Serialize(editArgs), ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return BridgeResult.Refuse("La modification proposée a échoué : " + (ex.Message.Length > 160 ? ex.Message[..160] + "…" : ex.Message));
                }
                if (edit.IsError) return BridgeResult.Refuse(edit.Text);
                _activity(who, "a modifié un fichier après ton autorisation");
                return new BridgeResult(true, edit.Text);
            case "fichier_ouvert":
                if (!rights.OpenFile) return Unchecked("Fichier ouvert");
                return await ReadAsync("lire_fichier_ouvert", Arguments(("debut", Number(call.Args, "debut"))), who, "a lu ton fichier ouvert", "fichier", ct).ConfigureAwait(false);
            case "dossier":
                if (!rights.Folder) return Unchecked("Dossier de cours");
                var (tool, arguments) = Text(call.Args, "action") switch
                {
                    "lister" => ("lister_dossier", Arguments(("chemin", Text(call.Args, "chemin")))),
                    "chercher" => ("chercher_dans_dossier", Arguments(("requete", Text(call.Args, "requete")))),
                    "lire" => ("lire_fichier", Arguments(("chemin", Text(call.Args, "chemin")), ("debut", Number(call.Args, "debut")))),
                    _ => ("", "{}")
                };
                if (tool.Length == 0) return BridgeResult.Refuse("« action » doit valoir lister, chercher ou lire.");
                return await ReadAsync(tool, arguments, who, "a consulté ton dossier de cours", "dossier", ct).ConfigureAwait(false);
            default:
                return BridgeResult.Refuse("Cette version de Nemo sur le PC ne connaît pas cette demande.");
        }
    }

    private async Task<BridgeResult> ReadAsync(string tool, string arguments, string who, string what, string? sourceKey, CancellationToken ct)
    {
        ToolOutcome outcome;
        try
        {
            outcome = await _tools.CallAsync(tool, arguments, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return BridgeResult.Refuse("La lecture sur le PC a échoué : " + (ex.Message.Length > 160 ? ex.Message[..160] + "…" : ex.Message));
        }
        if (outcome.IsError) return BridgeResult.Refuse(outcome.Text);
        ImagePart? image = null;
        if (outcome.Image is { } original)
        {
            if (!original.MimeType.StartsWith("image/", StringComparison.Ordinal))
                return BridgeResult.Refuse("C'est un PDF : le pont ne transmet pas les PDF. Demande à l'élève de copier le passage utile (presse-papiers) ou de l'afficher à l'écran, s'il l'autorise.");
            image = _shrink(original);
            if (image is null || image.Base64.Length > PcBridgeProtocol.MaxImageChars) return BridgeResult.Refuse("L'image est trop lourde pour être transmise. Demande à l'élève de n'afficher que la partie utile, ou de copier le texte.");
        }
        _activity(who, what);
        if (sourceKey is not null) _exchange.MarkRead(sourceKey, tool == "lire_fichier_ouvert" ? ReviewRun.OpenFileName(outcome.Text) : null);
        return new BridgeResult(true, outcome.Text, image);
    }

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static int? Number(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n > 0 ? n : null;

    /// <summary>Seuls les arguments prévus passent : jamais « source » ni « brut » venus du site.</summary>
    private static string Arguments(params (string Name, object? Value)[] fields) =>
        JsonSerializer.Serialize(fields.Where(f => f.Value is not null).ToDictionary(f => f.Name, f => f.Value!));
}
