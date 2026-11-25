using System.Security.Cryptography;
using System.Text.Json;

namespace NemoPc.Core.Homework.Bridge;

/// <summary>
/// Les demandes de Jacob à un SITE qui attendent leur réponse (relecture, plan). L'app ne lit pas la page du site : l'assistant remet son résultat par les
/// outils « publier » du pont. Chaque demande a un numéro ; seule une demande ouverte accepte une réponse, une seule fois. La relecture publiée est revalidée
/// par le MÊME filtre que la relecture native (<see cref="ReviewParser"/> : lieu et raison obligatoires, aucun champ de texte corrigé, pistes bornées).
/// </summary>
public sealed class SiteExchange(Func<DateTimeOffset>? now = null)
{
    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.Now);
    private readonly object _gate = new();
    private readonly Dictionary<string, Pending> _pending = new();

    private sealed class Pending(string id, bool review, HomeworkItem item, string provider)
    {
        public string Id { get; } = id;
        public bool Review { get; } = review;
        public HomeworkItem Item { get; } = item;
        public string Provider { get; } = provider;
        public List<ReviewSource> Sources { get; } = [];
        public TaskCompletionSource<ReviewResult> ReviewDone { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> PlanDone { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static string NewId(string prefix) => prefix + "-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

    /// <summary>Ouvre une relecture : les sources disent d'emblée ce qui n'est pas autorisé ; elles passent à « lue » quand le pont les lit vraiment.</summary>
    public (string Id, Task<ReviewResult> Result) OpenReview(HomeworkItem item, JacobRights rights, string provider)
    {
        var pending = new Pending(NewId("r"), true, item, provider);
        pending.Sources.Add(new ReviewSource("devoir", "Consigne EcoleDirecte", "read", item.Subject));
        pending.Sources.Add(Source("fichier", "Fichier ouvert", rights.OpenFile));
        pending.Sources.Add(Source("ecran", "Écran", rights.Screen));
        pending.Sources.Add(Source("dossier", "Cours et manuel de référence", rights.Folder));
        lock (_gate) _pending[pending.Id] = pending;
        return (pending.Id, pending.ReviewDone.Task);
        static ReviewSource Source(string key, string label, bool allowed) => allowed ? new ReviewSource(key, label, "unavailable", "non consulté") : new ReviewSource(key, label, "denied");
    }

    public (string Id, Task<string> Steps) OpenPlan(HomeworkItem item, string provider)
    {
        var pending = new Pending(NewId("p"), false, item, provider);
        lock (_gate) _pending[pending.Id] = pending;
        return (pending.Id, pending.PlanDone.Task);
    }

    public void Close(string id)
    {
        Pending? pending;
        lock (_gate)
        {
            if (!_pending.Remove(id, out pending)) return;
        }
        pending.ReviewDone.TrySetCanceled();
        pending.PlanDone.TrySetCanceled();
    }

    public bool Any { get { lock (_gate) return _pending.Count > 0; } }

    /// <summary>Les demandes en attente, pour pc_etat.</summary>
    public IReadOnlyList<object> Describe()
    {
        lock (_gate)
            return _pending.Values.Select(p => (object)new { demande = p.Id, type = p.Review ? "relecture" : "plan", matiere = p.Item.Subject, devoir = p.Item.Title }).ToList();
    }

    /// <summary>Le pont vient de lire une source : les relectures ouvertes le notent (« lue »), pour dire à l'élève sur quoi la relecture s'appuie.</summary>
    public void MarkRead(string key, string? detail = null)
    {
        lock (_gate)
            foreach (var pending in _pending.Values.Where(p => p.Review))
                for (var i = 0; i < pending.Sources.Count; i++)
                    if (pending.Sources[i].Key == key) pending.Sources[i] = pending.Sources[i] with { State = "read", Detail = detail ?? "consulté" };
    }

    public BridgeResult PublishReview(JsonElement args)
    {
        var pending = Find(args, review: true);
        if (pending is null) return BridgeResult.Refuse("Aucune relecture n'attend ce numéro de demande (déjà remise, annulée ou expirée). Ne la republie pas : dis à l'élève de relancer la relecture dans Jacob.");
        List<ReviewSource> sources;
        lock (_gate) sources = pending.Sources.ToList();
        var parse = ReviewParser.Parse(args.GetRawText(), sources, pending.Provider, _now());
        if (parse.Result is not { } result) return BridgeResult.Refuse("Relecture refusée par Jacob : " + parse.Problem + " Corrige et republie avec le même numéro de demande.");
        Remove(pending.Id);
        pending.ReviewDone.TrySetResult(result);
        var dropped = parse.Dropped > 0 ? $" {parse.Dropped} remarque(s) incomplète(s) écartée(s)." : "";
        return new BridgeResult(true, $"Jacob a reçu la {result.Summary()}.{dropped} L'élève est prévenu sur son PC : dis-lui en une phrase de regarder Jacob, sans recopier la relecture.");
    }

    public BridgeResult PublishPlan(JsonElement args)
    {
        var pending = Find(args, review: false);
        if (pending is null) return BridgeResult.Refuse("Aucun plan n'attend ce numéro de demande (déjà remis, annulé ou expiré). Dis à l'élève de redemander un plan dans Jacob.");
        var raw = args.GetRawText();
        if (JacobPlan.ParseSteps(raw) is not { } steps) return BridgeResult.Refuse($"Plan refusé : {JacobPlan.MinSteps} à {JacobPlan.MaxSteps} étapes courtes, {JacobPlan.MaxTotalMinutes} minutes au plus au total. Republie avec le même numéro.");
        Remove(pending.Id);
        pending.PlanDone.TrySetResult(raw);
        return new BridgeResult(true, $"Plan reçu par Jacob ({steps.Count} étapes). L'élève le voit sur son PC et peut le modifier.");
    }

    private Pending? Find(JsonElement args, bool review)
    {
        if (!args.TryGetProperty("demande", out var d) || d.ValueKind != JsonValueKind.String || d.GetString() is not { } id) return null;
        lock (_gate) return _pending.TryGetValue(id.Trim(), out var pending) && pending.Review == review ? pending : null;
    }

    private void Remove(string id) { lock (_gate) _pending.Remove(id); }
}
