using NemoPc.Core.Ai;

namespace NemoPc.Core.Homework;

/// <summary>Ce que le moteur demande à la fenêtre (Windows) : sans elle il ne sait ni si un verrou est en cours, ni si l'élève regarde Jacob, ni comment le prévenir.</summary>
public interface IJacobHost
{
    /// <summary>Un verrou de révision est en cours : Jacob ne fait RIEN (comme Phiby : l'élève est censé réviser).</summary>
    bool IsLocked { get; }
    /// <summary>La fenêtre de Jacob est affichée ET active.</summary>
    bool WindowFocused { get; }
    /// <summary>Une notification Windows (sans fenêtre de Jacob au premier plan, jamais pendant un verrou : le moteur l'a déjà vérifié).</summary>
    void NotifyReview(ReviewNotice.Message message, string taskId);
    /// <summary>Amène la page sur la relecture de ce devoir (clic sur la notification ou sur la cloche).</summary>
    void FocusReview(string taskId);
}

public sealed record JacobLayoutInfo(string Mode, bool CanHalf, bool CanWorkshop, string? Note);
public sealed record JacobLook(bool Dark, string Accent, bool Calm);

/// <summary>
/// Le cœur de Jacob, SANS fenêtre : il reçoit les commandes de la page (<see cref="JacobCommand"/>) et tient l'état (liste des devoirs, statuts locaux, étapes, paliers d'aide, conversation,
/// relectures). Tout ce qui touche Windows (verrou, notification, disposition) passe par <see cref="IJacobHost"/> et des fonctions injectées ; l'IA par <see cref="IJacobAssistant"/>. Testé avec de
/// faux modèles, un faux serveur Nemo et un faux disque. Les commandes d'AFFICHAGE (disposition, poignée, fermeture, liens) restent à la fenêtre.
/// </summary>
public sealed class JacobEngine
{
    public const int MaxChatMessages = 60;
    /// <summary>« Marquer fait » reste LOCAL : on ne sait pas si EcoleDirecte accepte une écriture (plan §4) ; la page le dit.</summary>
    public const string LocalDoneNote = "« Fait » reste local à Nemo : EcoleDirecte n'est pas modifié.";

    private readonly HomeworkService _homework;
    private readonly HomeworkStore _store;
    private readonly Func<IJacobAssistant> _assistant;
    private readonly Func<JacobPrefs> _prefs;
    private readonly Action<Func<JacobPrefs, JacobPrefs>> _updatePrefs;
    private readonly IJacobHost _host;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<string, string, string?, CancellationToken, Task<string?>> _addNotion;
    private readonly Func<IReadOnlyList<ExamHint>> _exams;
    private readonly Func<string?> _studentName;
    private readonly Func<JacobLayoutInfo> _layout;
    private readonly Func<JacobLook> _look;
    private readonly Func<string> _hotkey;

    private readonly object _gate = new();
    private HomeworkSnapshot _snapshot;
    private string? _selected;
    private readonly Dictionary<string, List<JacobChatMessage>> _chats = new();
    private readonly Dictionary<string, ReviewUi> _live = new();
    private readonly Dictionary<string, CancellationTokenSource> _reviewRuns = new();
    private CancellationTokenSource? _chatRun;
    private string? _chatTaskId;
    private bool _chatBusy, _planBusy, _listBusy;
    private string? _notice;

    public event Action? Changed;
    /// <summary>La conversation d'un devoir a changé (au fil de la réponse) : l'hôte n'a besoin de renvoyer que ça à la page.</summary>
    public event Action<string>? ChatChanged;

    public JacobEngine(HomeworkService homework, HomeworkStore store, Func<IJacobAssistant> assistant, Func<JacobPrefs> prefs, Action<Func<JacobPrefs, JacobPrefs>> updatePrefs, IJacobHost host,
        Func<DateTimeOffset> now, Func<string, string, string?, CancellationToken, Task<string?>> addNotion, Func<IReadOnlyList<ExamHint>>? exams = null, Func<string?>? studentName = null,
        Func<JacobLayoutInfo>? layout = null, Func<JacobLook>? look = null, Func<string>? hotkey = null)
    {
        _homework = homework;
        _store = store;
        _assistant = assistant;
        _prefs = prefs;
        _updatePrefs = updatePrefs;
        _host = host;
        _now = now;
        _addNotion = addNotion;
        _exams = exams ?? (() => []);
        _studentName = studentName ?? (() => null);
        _layout = layout ?? (() => new JacobLayoutInfo("quart", false, false, null));
        _look = look ?? (() => new JacobLook(false, "#2563EB", false));
        _hotkey = hotkey ?? (() => "");
        _snapshot = homework.Cached(); // affichage immédiat : la dernière liste lue, avec son heure
    }

    public string? SelectedId { get { lock (_gate) return _selected; } }
    public bool ChatBusy { get { lock (_gate) return _chatBusy; } }
    public bool ReviewRunning(string id) { lock (_gate) return _live.TryGetValue(id, out var ui) && ui.State == "running"; }

    private DateOnly Today => DateOnly.FromDateTime(_now().LocalDateTime);
    private void Raise() => Changed?.Invoke();

    // ------------------------------------------------------------------ état pour la page

    public HomeworkView View()
    {
        HomeworkSnapshot snapshot;
        lock (_gate) snapshot = _snapshot;
        return HomeworkViews.Build(snapshot, _store, Today, _exams());
    }

    /// <summary>L'état complet pour la page (voir <see cref="JacobStateBuilder"/>).</summary>
    public object BuildState()
    {
        var view = View();
        lock (_gate)
        {
            if (_selected is not null && view.Entries.All(e => e.Item.Id != _selected)) _selected = null;
            var chat = _selected is not null && _chats.TryGetValue(_selected, out var messages) ? messages.ToList() : [];
            var layout = _layout();
            var look = _look();
            var unseen = view.Entries.Count(e => !_live.ContainsKey(e.Item.Id) && e.State.Review is { Result: not null, Seen: false });
            return JacobStateBuilder.Build(new JacobStateInput(_now(), view, _selected, chat, _assistant().Status(), _prefs(), layout.Mode, layout.CanHalf, layout.CanWorkshop, layout.Note, _hotkey(),
                _chatBusy, _planBusy, _listBusy, _notice, new Dictionary<string, ReviewUi>(_live), unseen, look.Dark, look.Accent, look.Calm, _chatTaskId));
        }
    }

    /// <summary>La conversation du devoir choisi (pour la mise à jour légère pendant la réponse).</summary>
    public IReadOnlyList<JacobChatMessage> ChatOf(string id)
    {
        lock (_gate) return _chats.TryGetValue(id, out var messages) ? messages.ToList() : [];
    }

    public int UnseenReviews => View().Entries.Count(e => !ReviewRunning(e.Item.Id) && e.State.Review is { Result: not null, Seen: false });

    // ------------------------------------------------------------------ le pont vers les sites

    /// <summary>
    /// Ce que pc_etat dit au site : les droits cochés et, seulement avec « Cours Nemo », le devoir ouvert dans Jacob et la liste avec ses états LOCAUX (EcoleDirecte ne les connaît pas).
    /// </summary>
    public object BridgeState(JacobRights rights)
    {
        var droits = new { ecran = rights.Screen, fichierOuvert = rights.OpenFile, pressePapiers = rights.Clipboard, dossierDeCours = rights.Folder, coursNemo = rights.Courses };
        if (!rights.Courses) return new { droits, devoirs = "non communiqués : « Cours Nemo » n'est pas coché dans Jacob." };
        var view = View();
        var selected = view.Entries.FirstOrDefault(e => e.Item.Id == SelectedId);
        return new
        {
            droits,
            devoirOuvert = selected is null ? null : new
            {
                matiere = selected.Item.Subject, consigne = selected.Item.Text, pour = selected.Item.Due?.ToString("yyyy-MM-dd"), etat = JacobBridge.StatusId(selected.Status),
                etapes = selected.State.Steps.Select(s => new { etape = s.Label, minutes = s.Minutes, faite = s.Done }).ToList(),
                palierAtteint = selected.State.Level + 1, aDejaEssaye = JacobLadder.HasRealAttempt(selected.State), etapeAide = JacobStages.Labels[JacobStages.Current(selected.State)]
            },
            aFaire = view.Entries.Where(e => e.Status != HomeworkStatus.Done).Take(30)
                .Select(e => new { matiere = e.Item.Subject, devoir = e.Item.Title, pour = e.Item.Due?.ToString("yyyy-MM-dd"), etat = JacobBridge.StatusId(e.Status), minutes = e.Minutes }).ToList()
        };
    }

    /// <summary>Le site vient de lire quelque chose sur le PC : dit dans la conversation du devoir ouvert et noté dans son journal.</summary>
    public void BridgeActivity(string who, string what)
    {
        if (SelectedId is not { } id || Entry(id) is null) return;
        _store.Update(id, t => t with { Journal = Journal(t, "bridge", who + " " + what) });
        Say(id, new JacobChatMessage(false, "Pont", who + " " + what + "."));
        Raise();
    }

    /// <summary>La page du site vient de se montrer : dire à l'élève, dans la conversation du devoir ouvert, ce qu'on attend de lui.</summary>
    public void SiteNeedsStudent(string text)
    {
        if (SelectedId is not { } id || Entry(id) is null) { SetNotice(text); return; }
        Say(id, new JacobChatMessage(false, "Pont", text));
        Raise();
    }

    /// <summary>Le devoir d'une demande de plan (voir <see cref="JacobPlan.PlanQuestion"/>).</summary>
    public HomeworkItem? ItemOfPlanQuestion(string question) => View().Entries.Select(e => e.Item)
        .FirstOrDefault(i => question.StartsWith($"Matière : {i.Subject}\n{JacobData.Wrap("consigne EcoleDirecte", i.Text)}\n", StringComparison.Ordinal));

    // ------------------------------------------------------------------ commandes

    /// <summary>Exécute une commande de la page. Ne lève jamais : une panne devient un message dans la page.</summary>
    public async Task HandleAsync(JacobCommand command)
    {
        try
        {
            await DispatchAsync(command).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SetNotice("Jacob a rencontré un problème : " + ex.Message);
        }
    }

    private async Task DispatchAsync(JacobCommand command)
    {
        switch (command)
        {
            case JacobCommand.Ready: Raise(); break;
            case JacobCommand.Refresh: await RefreshAsync(force: true).ConfigureAwait(true); break;
            case JacobCommand.Select s: Select(s.Id); break;
            case JacobCommand.SetStatus s: SetStatus(s.Id, s.Status); break;
            case JacobCommand.StepToggle s: EditSteps(s.Id, steps => s.Index < steps.Count ? Replace(steps, s.Index, steps[s.Index] with { Done = !steps[s.Index].Done }) : steps); break;
            case JacobCommand.StepAdd s: EditSteps(s.Id, steps => steps.Count >= 12 ? steps : [.. steps, new StepState(s.Label, s.Minutes, false)]); break;
            case JacobCommand.StepRemove s: EditSteps(s.Id, steps => s.Index < steps.Count ? steps.Where((_, i) => i != s.Index).ToList() : steps); break;
            case JacobCommand.StepRename s: EditSteps(s.Id, steps => s.Index < steps.Count ? Replace(steps, s.Index, steps[s.Index] with { Label = s.Label }) : steps); break;
            case JacobCommand.PlanAsk s: await PlanAsync(s.Id).ConfigureAwait(true); break;
            case JacobCommand.Ladder s: await LadderAsync(s.Id, s.Level).ConfigureAwait(true); break;
            case JacobCommand.Tried s: _store.Update(s.Id, t => t with { Tried = s.Value, Journal = s.Value && !t.Tried ? Journal(t, "tried", "« J'ai essayé par moi-même » confirmé") : t.Journal }); Raise(); break;
            case JacobCommand.Attempt s: await AttemptAsync(s.Id, s.Text).ConfigureAwait(true); break;
            case JacobCommand.Resume s: await ResumeAsync(s.Id).ConfigureAwait(true); break;
            case JacobCommand.Chat s: await ChatAsync(s.Id, s.Text).ConfigureAwait(true); break;
            case JacobCommand.Stop: StopChat(); break;
            case JacobCommand.Finish s: Finish(s.Id); break;
            case JacobCommand.Review s: StartReview(s.Id, manual: true); break;
            case JacobCommand.Resolve s: Resolve(s.Id, s.Index, s.Value); break;
            case JacobCommand.SubmitAnyway s: Complete(s.Id, "Rendu sans attendre la relecture (c'est ton choix : Jacob conseille, il ne bloque pas)."); break;
            case JacobCommand.Blocked s: await BlockedAsync(s.Id).ConfigureAwait(true); break;
            case JacobCommand.Right s: SetRight(s.Key, s.Value); break;
            case JacobCommand.AutoReview s: _updatePrefs(p => p with { AutoReview = s.Value }); Raise(); break;
            case JacobCommand.Focus s: AddFocus(s.Id, s.Seconds); break;
            case JacobCommand.Move s: Move(s.Id, s.Direction); break;
            case JacobCommand.OpenReview s: Select(s.Id); _host.FocusReview(s.Id); break;
        }
    }

    private static List<StepState> Replace(List<StepState> steps, int index, StepState value)
    {
        var copy = steps.ToList();
        copy[index] = value;
        return copy;
    }

    private List<JournalEntry> Journal(TaskState state, string kind, string text) => [.. state.Journal.TakeLast(60), new JournalEntry(_now(), kind, text)];

    private void SetNotice(string? text)
    {
        lock (_gate) _notice = text;
        Raise();
    }

    public void ClearNotice() => SetNotice(null);

    private HomeworkEntry? Entry(string id) => View().Entries.FirstOrDefault(e => e.Item.Id == id);

    // ------------------------------------------------------------------ liste

    public async Task RefreshAsync(bool force)
    {
        lock (_gate) { if (_listBusy) return; _listBusy = true; }
        Raise();
        try
        {
            var snapshot = await _homework.GetAsync(force, CancellationToken.None).ConfigureAwait(true);
            lock (_gate)
            {
                _snapshot = snapshot;
                if (_selected is not null && snapshot.Items.All(item => item.Id != _selected)) _selected = null;
            }
        }
        finally
        {
            lock (_gate) _listBusy = false;
            Raise();
        }
    }

    private void Select(string id)
    {
        if (Entry(id) is null) return;
        lock (_gate) _selected = id;
        var state = _store.Find(id);
        if (state?.Review is { Seen: false } review) _store.Update(id, t => t with { Review = review with { Seen = true } });
        Raise();
    }

    private void SetStatus(string id, HomeworkStatus status)
    {
        if (Entry(id) is not { } entry) return;
        if (status == HomeworkStatus.Done) { Complete(id, "Marqué fait. " + LocalDoneNote); return; }
        _store.Update(id, t => t with
        {
            Status = status,
            PostponedUntil = status == HomeworkStatus.Postponed ? Today.AddDays(1) : null,
            Journal = Journal(t, "status", status switch { HomeworkStatus.Postponed => "Reporté à demain", HomeworkStatus.Doing => "En cours", _ => "Rouvert" })
        });
        Raise();
    }

    /// <summary>Le devoir est fait (par l'élève, ou parce que la relecture dit « prêt à rendre ») : statut local, durée réelle retenue pour mieux estimer la suite.</summary>
    private void Complete(string id, string journal)
    {
        if (Entry(id) is not { } entry) return;
        var spent = entry.State.SpentSeconds / 60;
        _store.Update(id, t => t with { Status = HomeworkStatus.Done, PostponedUntil = null, Journal = Journal(t, "status", journal) });
        if (spent >= 3 && entry.Status != HomeworkStatus.Done) _store.AddRealDuration(entry.Item.Subject, spent);
        Raise();
    }

    private void Move(string id, int direction)
    {
        var view = View();
        if (view.Entries.FirstOrDefault(e => e.Item.Id == id) is not { } entry) return;
        var group = view.Entries.Where(e => e.Group == entry.Group).Select(e => e.Item.Id).ToList();
        var at = group.IndexOf(id);
        var to = at + direction;
        if (at < 0 || to < 0 || to >= group.Count) return;
        (group[at], group[to]) = (group[to], group[at]);
        for (var i = 0; i < group.Count; i++)
        {
            var rank = i;
            _store.Update(group[i], t => t with { Rank = rank });
        }
        Raise();
    }

    private void AddFocus(string id, int seconds)
    {
        _store.Update(id, t => t with { SpentSeconds = Math.Min(t.SpentSeconds + seconds, 60 * 60 * 24), Status = t.Status == HomeworkStatus.Todo ? HomeworkStatus.Doing : t.Status });
        Raise();
    }

    private void SetRight(string key, bool value)
    {
        // « Commentaires Word » : la couture existe (droit, page), l'écriture n'est pas implémentée dans cette version : le droit ne peut pas être coché.
        if (key == "wordComments") value = false;
        _updatePrefs(p => p with { Rights = p.Rights.With(key, value) });
        Raise();
    }

    // ------------------------------------------------------------------ plan en étapes

    private void EditSteps(string id, Func<List<StepState>, List<StepState>> change)
    {
        _store.Update(id, t =>
        {
            var steps = change(t.Steps.ToList());
            return t with { Steps = steps, EstimateMinutes = steps.Count == 0 ? null : steps.Sum(s => s.Minutes), Status = t.Status == HomeworkStatus.Todo && steps.Any(s => s.Done) ? HomeworkStatus.Doing : t.Status };
        });
        Raise();
    }

    private async Task PlanAsync(string id)
    {
        if (Entry(id) is not { } entry) return;
        if (Refuse(out var why)) { SetNotice(why); return; }
        lock (_gate) { if (_planBusy) return; _planBusy = true; _notice = null; }
        Raise();
        try
        {
            var history = _store.RealDurations(entry.Item.Subject).Select(m => m.ToString()).ToList();
            var reply = await _assistant().CompleteAsync(JacobPlan.PlanSystem, JacobPlan.PlanQuestion(entry.Item, history), CancellationToken.None).ConfigureAwait(true);
            if (JacobPlan.ParseSteps(reply) is { } steps)
            {
                _store.Update(id, t => t with { Steps = steps.ToList(), EstimateMinutes = steps.Sum(s => s.Minutes), Journal = Journal(t, "plan", $"Plan proposé : {steps.Count} étapes") });
            }
            else SetNotice("Jacob n'a pas réussi à proposer un plan lisible : réessaie, ou écris tes étapes toi-même.");
        }
        catch (LlmException ex)
        {
            SetNotice(JacobFailureText.For(BuildFailure.FromLlm(ex), "Le plan"));
        }
        finally
        {
            lock (_gate) _planBusy = false;
            Raise();
        }
    }

    // ------------------------------------------------------------------ aide à paliers et conversation

    /// <summary>Pas d'IA pendant un verrou de révision, ni sans assistant prêt. Renvoie vrai avec la raison à montrer.</summary>
    private bool Refuse(out string why)
    {
        if (_host.IsLocked) { why = "Pas pendant une séance verrouillée : finis ta révision d'abord."; return true; }
        var status = _assistant().Status();
        if (!status.Ready) { why = status.Reason ?? "Aucune IA n'est connectée."; return true; }
        why = "";
        return false;
    }

    private void Say(string id, JacobChatMessage message)
    {
        lock (_gate)
        {
            if (!_chats.TryGetValue(id, out var list)) _chats[id] = list = [];
            list.Add(message);
            if (list.Count > MaxChatMessages) list.RemoveRange(0, list.Count - MaxChatMessages);
        }
        ChatChanged?.Invoke(id);
    }

    private Task LadderAsync(string id, int level) => HelpAsync(id, level, null, false);

    /// <summary>L'essai écrit de l'élève : compté seulement s'il a de la substance, puis vérifié. C'est lui (ou un travail lu par Jacob) qui débloque la correction.</summary>
    private async Task AttemptAsync(string id, string text)
    {
        if (Entry(id) is null) return;
        text = text.Trim();
        if (text.Length < JacobLadder.MinAttemptChars) { SetNotice("Écris un peu plus : ce que tu as tenté, en une ou deux phrases."); return; }
        await HelpAsync(id, 2, text, false).ConfigureAwait(true);
    }

    /// <summary>L'aide interrompue ou échouée repart au même palier, avec le même essai : rien n'avance, rien n'est compté deux fois.</summary>
    private async Task ResumeAsync(string id)
    {
        if (Entry(id) is not { } entry || entry.State.Pending is not { } pending) return;
        await HelpAsync(id, pending.Level, pending.Attempt, true).ConfigureAwait(true);
    }

    private async Task HelpAsync(string id, int level, string? attempt, bool resuming)
    {
        if (Entry(id) is not { } entry) return;
        if (!JacobLadder.CanRequest(level, JacobLadder.HasRealAttempt(entry.State))) { SetNotice("Fais d'abord un essai : écris-le ici, puis demande la correction."); return; }
        if (Refuse(out var why)) { SetNotice(why); return; }
        if (!TryStartChat(id, out var cts)) return;
        var message = JacobLadder.Message(level, entry.Item, attempt);
        await AskAsync(entry, message, $"Palier {level + 1}" + (level == 3 ? " · tracé dans le journal" : ""), cts, () =>
        {
            // Tracé avant la réponse, même si l'IA échoue ensuite ; l'aide en cours est gardée jusqu'à sa fin (reprise au même endroit).
            _store.Update(id, t => t with
            {
                Level = Math.Max(t.Level, level),
                AttemptChars = attempt is null ? t.AttemptChars : Math.Max(t.AttemptChars, attempt.Length),
                Tried = t.Tried || attempt is not null,
                Pending = new PendingHelp(level, attempt),
                Journal = resuming ? Journal(t, "ladder", "Aide reprise au palier " + (level + 1))
                    : Journal(t, "ladder", JacobLadder.JournalText(level) + (attempt is null ? "" : $" ({attempt.Length} caractères écrits)"))
            });
            if (!resuming) Say(id, new JacobChatMessage(true, null, attempt ?? JacobLadder.Labels[level]));
        }, level).ConfigureAwait(true);
    }

    private async Task ChatAsync(string id, string text)
    {
        if (Entry(id) is not { } entry) return;
        if (Refuse(out var why)) { SetNotice(why); return; }
        if (!JacobLadder.HasRealAttempt(entry.State) && JacobLadder.AsksForAnswer(text))
        {
            // Garde du code : sans vrai essai, la réponse n'est même pas demandée à l'IA.
            Say(id, new JacobChatMessage(true, null, text));
            Say(id, new JacobChatMessage(false, "Jacob", "D'abord ton essai : écris ce que tu as tenté, je te dis ce qui va. Ensuite, la correction."));
            Raise();
            return;
        }
        if (!TryStartChat(id, out var cts)) return;
        await AskAsync(entry, text, null, cts, () => Say(id, new JacobChatMessage(true, null, text))).ConfigureAwait(true);
    }

    private bool TryStartChat(string id, out CancellationTokenSource cts)
    {
        lock (_gate)
        {
            if (_chatBusy || _selected != id) { cts = null!; return false; }
            _chatBusy = true;
            _chatTaskId = id;
            _notice = null;
            _chatRun = cts = new CancellationTokenSource();
            return true;
        }
    }

    private async Task AskAsync(HomeworkEntry entry, string text, string? tag, CancellationTokenSource cts, Action recordRequest, int? level = null)
    {
        var id = entry.Item.Id;
        var reply = new JacobChatMessage(false, tag, "");
        var wrote = false;
        var days = entry.Item.Due is { } due ? due.DayNumber - Today.DayNumber : 99;
        var readWork = false; // Jacob a lu le travail lui-même pendant une vérification
        try
        {
            recordRequest();
            Raise();
            await _assistant().AskAsync(new JacobAsk(id, entry.Item, text, _studentName(), days <= 0, JacobLadder.HasRealAttempt(_store.Get(id))), e =>
            {
                switch (e)
                {
                    case AgentText t:
                        lock (_gate)
                        {
                            if (!_chats.TryGetValue(id, out var list)) _chats[id] = list = []; // reprise après redémarrage : la conversation est vide
                            var index = wrote ? list.FindIndex(m => ReferenceEquals(m, reply)) : -1;
                            reply = reply with { Text = index < 0 ? t.Text : reply.Text + t.Text };
                            if (index < 0) { list.Add(reply); wrote = true; }
                            else list[index] = reply;
                        }
                        ChatChanged?.Invoke(id);
                        break;
                    case AgentToolStarted started when LookLabel(started.Name) is { } look:
                        if (level == 2 && started.Name is "lire_fichier_ouvert" or "capture_ecran") readWork = true;
                        Say(id, new JacobChatMessage(false, "Jacob regarde", look));
                        wrote = false; // la suite de la réponse reprendra une nouvelle bulle
                        break;
                }
            }, cts.Token).ConfigureAwait(true);
            // Arrivée au bout : l'aide n'est plus en attente, et un travail lu par Jacob compte comme un essai.
            if (_store.Find(id)?.Pending is not null || readWork)
                _store.Update(id, t => t with { Pending = null, AttemptRead = t.AttemptRead || readWork });
        }
        catch (OperationCanceledException)
        {
            Say(id, new JacobChatMessage(false, null, _store.Find(id)?.Pending is null
                ? "Réponse arrêtée. Choisis une aide ou écris un message pour reprendre."
                : "Réponse arrêtée. « Reprendre » te remet au même endroit."));
        }
        catch (LlmException ex)
        {
            SetNotice(JacobFailureText.For(BuildFailure.FromLlm(ex), "Jacob"));
        }
        finally
        {
            lock (_gate) { _chatBusy = false; _chatRun = null; _chatTaskId = null; }
            cts.Dispose();
            Raise();
        }
    }

    private void StopChat()
    {
        CancellationTokenSource? cts;
        lock (_gate) cts = _chatRun;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private static string? LookLabel(string tool) => tool switch
    {
        "capture_ecran" or "fenetre_active" => "Ton écran (la fenêtre que tu utilisais).",
        "lire_fichier_ouvert" => "Le fichier ouvert dans ta fenêtre.",
        "presse_papiers" => "Ton presse-papiers.",
        "lister_dossier" or "chercher_dans_dossier" or "lire_fichier" => "Ton dossier de cours.",
        _ when tool.StartsWith("get_", StringComparison.Ordinal) || tool.StartsWith("list_", StringComparison.Ordinal) || tool.StartsWith("read_", StringComparison.Ordinal) || tool.StartsWith("search_", StringComparison.Ordinal) => "Tes cours et notes Nemo.",
        _ => null
    };

    // ------------------------------------------------------------------ « je suis bloqué »

    private async Task BlockedAsync(string id)
    {
        if (Entry(id) is not { } entry) return;
        if (entry.State.BlockedSent) { SetNotice("C'est déjà dans tes notions à revoir."); return; }
        if (_host.IsLocked) { SetNotice("Pas pendant une séance verrouillée : finis ta révision d'abord."); return; }
        string notion;
        try
        {
            var status = _assistant().Status();
            notion = status.Ready
                ? JacobPlan.NotionOrTitle(await _assistant().CompleteAsync(JacobPlan.NotionSystem, JacobPlan.NotionQuestion(entry.Item), CancellationToken.None).ConfigureAwait(true), entry.Item)
                : JacobPlan.NotionOrTitle(null, entry.Item);
        }
        catch (LlmException)
        {
            notion = JacobPlan.NotionOrTitle(null, entry.Item); // l'IA ne répond pas : le titre du devoir fait l'affaire, la notion reste ajoutée
        }
        var problem = await _addNotion(entry.Item.Subject, notion, "Bloqué sur : " + entry.Item.Title, CancellationToken.None).ConfigureAwait(true);
        if (problem is not null)
        {
            Say(id, new JacobChatMessage(false, "Jacob", "Je n'ai pas pu l'ajouter à tes révisions : " + problem));
            Raise();
            return;
        }
        _store.Update(id, t => t with { BlockedSent = true, Journal = Journal(t, "blocked", "Notion à revoir ajoutée : " + notion) });
        Say(id, new JacobChatMessage(false, "Jacob", $"C'est noté : « {notion} » est ajouté à tes notions à revoir. Tu la retrouveras dans tes prochaines séances de révision."));
        Raise();
    }

    // ------------------------------------------------------------------ « J'ai fini » et relecture

    private void Finish(string id)
    {
        if (Entry(id) is null) return;
        _store.Update(id, t => t with { Steps = t.Steps.Select(s => s with { Done = true }).ToList(), Status = HomeworkStatus.Doing, Journal = Journal(t, "status", "« J'ai fini » coché") });
        if (_prefs().AutoReview)
        {
            // Sans IA prête (ou pendant un verrou), StartReview le dit : le devoir reste « en cours », l'élève peut le rendre quand même.
            StartReview(id, manual: false);
            return;
        }
        Complete(id, "Fait, sans relecture (relecture automatique désactivée).");
        Say(id, new JacobChatMessage(false, "Jacob", "Bien joué. Je n'ai pas relu ton travail (relecture désactivée) : tu peux me le demander avec « Faire relire »."));
        Raise();
    }

    /// <summary>Lance la relecture en TÂCHE DE FOND (sans fenêtre) et rend la main tout de suite : la page montre « Jacob relit ton devoir », la notification arrive à la fin.</summary>
    private void StartReview(string id, bool manual)
    {
        if (Entry(id) is not { } entry) return;
        if (Refuse(out var why)) { SetNotice(why); return; }
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_reviewRuns.ContainsKey(id)) return;
            _reviewRuns[id] = cts = new CancellationTokenSource();
            _live[id] = new ReviewUi("running", null, "Il lit ce que tu l'autorises à lire, puis te prévient.");
            _notice = null;
        }
        Raise();
        var stored = entry.State.Review;
        // Droits FIGÉS ici : une case cochée ou décochée pendant la relecture ne change pas ce qui a été annoncé.
        var request = new ReviewRequest(entry.Item, _prefs().Rights, _studentName(), stored?.Result, stored?.Resolved);
        _ = Task.Run(async () =>
        {
            ReviewOutcome outcome;
            try
            {
                outcome = await _assistant().ReviewAsync(request, null, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                outcome = new ReviewOutcome(null, null, "Relecture arrêtée.", "");
            }
            catch (LlmException ex)
            {
                outcome = new ReviewOutcome(null, BuildFailure.FromLlm(ex), null, "");
            }
            catch (Exception ex)
            {
                outcome = new ReviewOutcome(null, BuildFailure.From(ex), null, "");
            }
            // Le travail est rendu AVANT de publier le résultat : dès que « en cours » disparaît, une nouvelle relecture doit pouvoir partir (sinon elle était ignorée en silence).
            lock (_gate) { _reviewRuns.Remove(id); }
            FinishReview(id, entry, outcome);
            cts.Dispose();
        });
    }

    private void FinishReview(string id, HomeworkEntry entry, ReviewOutcome outcome)
    {
        var focused = _host.WindowFocused;
        var selectedNow = SelectedId == id;
        if (outcome.Result is { } result)
        {
            var seen = focused && selectedNow;
            _store.Update(id, t => t with
            {
                Review = new StoredReview("result", result, [], _now(), null, seen),
                Journal = Journal(t, "review", result.Summary().Replace("relecture prête", "Relecture")),
                // Pas de remarque à corriger ni à améliorer : prêt à rendre, donc fait.
                Status = result.Verdict() == "ready" ? HomeworkStatus.Done : t.Status
            });
            if (result.Verdict() == "ready" && entry.Status != HomeworkStatus.Done && entry.State.SpentSeconds / 60 >= 3) _store.AddRealDuration(entry.Item.Subject, entry.State.SpentSeconds / 60);
            lock (_gate) _live.Remove(id);
            if (ReviewNotice.For(result, entry.Item.Title, _host.IsLocked, focused && selectedNow) is { } message) _host.NotifyReview(message, id);
        }
        else if (outcome.Failure is { } failure)
        {
            lock (_gate) _live[id] = new ReviewUi("error", null, JacobFailureText.For(failure));
        }
        else
        {
            lock (_gate) _live[id] = new ReviewUi("notice", null, outcome.Notice ?? "Rien à relire.");
        }
        Raise();
    }

    private void Resolve(string id, int index, bool value)
    {
        var state = _store.Find(id);
        if (state?.Review is not { Result: { } result } review || index < 0 || index >= result.Remarks.Count) return;
        var resolved = review.Resolved.Where(i => i != index).ToList();
        if (value) resolved.Add(index);
        _store.Update(id, t => t with { Review = review with { Resolved = resolved.OrderBy(i => i).ToList() } });
        Raise();
    }

    /// <summary>Arrête les relectures et la conversation en cours (fermeture de l'app, verrou qui commence).</summary>
    public void CancelAll()
    {
        List<CancellationTokenSource> runs;
        lock (_gate) runs = [.. _reviewRuns.Values];
        foreach (var run in runs) { try { run.Cancel(); } catch (ObjectDisposedException) { } }
        StopChat();
    }
}
