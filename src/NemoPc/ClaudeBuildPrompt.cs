using System.Text.Encodings.Web;
using System.Text.Json;
using NemoPc.Core.Assistants;
using NemoPc.Core.Models;

namespace NemoPc;

/// <summary>
/// Les prompts pré-remplis dans Claude (claude.ai) selon le contexte, et le script qui les insère dans l'éditeur
/// de la page. Regroupés ici (comme <see cref="WebShim"/> pour le pont JS) pour rester faciles à retoucher sans
/// replonger dans l'orchestration du verrou. Chaque texte se termine par une ligne vide où l'utilisateur tape ses
/// précisions : `execCommand('insertText', ...)` place le curseur à la fin du texte inséré, donc cette ligne doit
/// toujours être la dernière.
/// </summary>
internal static class ClaudeBuildPrompt
{
    private const string FiveParts =
        "Construis une session en au moins 5 parties, dans cet ordre :\n" +
        "1. Échauffement multi-matière (rapide) pour réveiller les neurones.\n" +
        "2. Une partie par cours vu aujourd'hui — focus sur les notions nouvelles/les ajouts du jour, pas une révision générale de la matière.\n" +
        "3. Une partie par devoir de révision pour demain — révision lourde, QCM blind en priorité. Si une matière du point 2 a aussi un devoir pour demain, une seule partie (version devoir), pas de doublon.\n" +
        "4. Une partie pour chaque autre matière (pas de devoir précis pour demain) — plus légère, QCM blind en priorité (tu peux t'en écarter si ça se justifie).\n" +
        "5. Une mise en pratique pour finir.";

    /// <summary>
    /// Constaté en usage réel : même en listant plusieurs « parties » (une par matière...), Claude appelle
    /// parfois <c>publish_exercise</c> une fois PAR partie au lieu d'un seul <c>publish_session</c> avec une
    /// étape par partie. Or nemo-pc bascule sur le TOUT PREMIER contenu publié et arrête d'écouter la
    /// conversation — tout ce qui est publié après devient invisible pour l'élève (une seule matière vue sur
    /// les N prévues). D'où la consigne martelée, avec la raison, dans les deux variantes ci-dessous.
    /// </summary>
    private const string PublishSession =
        "IMPORTANT, à respecter à la lettre : Nemo PC bascule sur le TOUT PREMIER contenu publié dans cette " +
        "conversation et arrête aussitôt d'écouter la suite — tout ce que tu publierais après devient invisible, " +
        "perdu pour de bon. Donc quel que soit le nombre de parties/matières ci-dessus (1, 3, ou 8), UN SEUL " +
        "appel de publication à la toute fin : publish_session, avec une étape (item) par partie dans le tableau " +
        "items, dans l'ordre. JAMAIS plusieurs publish_exercise (un par matière, par exemple) : la première " +
        "efface les suivantes aux yeux de l'élève. Prépare le contenu de chaque étape AVANT cet unique appel.";

    private static readonly JsonSerializerOptions CallJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// L'appel du tool « brief » du MCP nemo, écrit tel que Claude doit le passer : <c>prepare_full_session({"minutes":45})</c>.
    /// Un tool par scénario (voir nemo-https/src/mcp-briefing.js) remplace la dizaine d'appels que ces prompts faisaient
    /// enchaîner à la main (agenda, devoirs, notes, cours, notions à revoir, erreurs...) : le dossier complet et le squelette de
    /// la session arrivent en UNE réponse. Les arguments absents (null) sont omis ; les chaînes sont échappées (JSON), donc une
    /// matière avec des guillemets ne casse jamais l'appel.
    /// </summary>
    internal static string ToolCall(string tool, params (string Key, object? Value)[] args)
    {
        var dict = new Dictionary<string, object?>();
        foreach (var (key, value) in args)
            if (value is not null) dict[key] = value;
        return $"{tool}({JsonSerializer.Serialize(dict, CallJson)})";
    }

    private static string? Clean(string? subject) => string.IsNullOrWhiteSpace(subject) ? null : subject.Trim();

    /// <summary>« Commence par appeler … » : l'appel unique qui prépare tout, puis le repli si le tool n'existe pas (serveur plus ancien).</summary>
    private static string Prepare(string call, string what, string fallback) =>
        $"Commence par appeler {call} sur le MCP nemo : {what} Ne refais pas ces lectures à la main. S'il est indisponible, repli : {fallback}.";

    private const string PublishSimple =
        "IMPORTANT, à respecter à la lettre : Nemo PC bascule sur le TOUT PREMIER contenu publié dans cette " +
        "conversation et arrête aussitôt d'écouter la suite — tout ce qui serait publié après devient invisible. " +
        "Prépare tout avec le MCP nemo, puis UN SEUL appel de publication à la fin : publish_exercise s'il n'y a vraiment " +
        "qu'une seule partie, sinon publish_session avec une étape par partie (jamais plusieurs appels, jamais " +
        "un publish_exercise par matière).";

    /// <summary>
    /// Trois erreurs de contenu constatées en usage réel : (1) un exercice de maths qui reprend tel quel
    /// l'exemple chiffré (voire la fonction elle-même) du cours n'entraîne rien, juste du recopiage ; (2) une
    /// frise chronologique qui ne garde qu'un sous-ensemble de dates choisi arbitrairement laisse des dates à
    /// apprendre hors de la révision ; (3) une étape pas-à-pas (stepwise) qui demande un calcul sur "la
    /// fonction f"/"les valeurs précédentes" SANS les redonner — l'élève ne voit qu'UNE étape à la fois
    /// (jamais l'historique des précédentes), donc une donnée définie plus tôt et jamais rappelée rend la
    /// question tout simplement impossible à faire.
    /// </summary>
    private const string QualityNotes =
        "Attention qualité : pour les maths (et toute matière à valeurs numériques), ne réutilise JAMAIS les " +
        "nombres NI la fonction/l'expression de l'exemple du cours — change LES DEUX, sinon ce n'est pas un " +
        "entraînement mais du recopiage (suggest_variation si besoin). Pour une frise chronologique " +
        "(date-timeline), inclus TOUTES les dates que le cours indique comme à connaître, pas un sous-ensemble " +
        "choisi arbitrairement. CHAQUE question/étape doit être AUTO-SUFFISANTE : si elle porte sur une " +
        "fonction/donnée que tu as introduite dans une étape précédente (courant en pas-à-pas, stepwise), " +
        "RE-DONNE cette fonction/donnée dans l'énoncé de CETTE étape précise — jamais « la courbe de f » sans " +
        "rappeler f(x) = …, jamais « avec les valeurs précédentes » sans les répéter.";

    private const string TrailingBlank = "\n\nPrécisions éventuelles : ";

    /// <summary>
    /// La consigne « une seule matière » d'une session demandée depuis /planning : contredit volontairement les
    /// listes multi-matières des parties (FiveParts...), d'où le rappel explicite. Vide sans matière — le texte des
    /// prompts existants ne change alors pas d'un caractère. Insérée juste après le premier paragraphe de chaque
    /// prompt (le contexte), avant les consignes de construction.
    /// </summary>
    internal static string SubjectInstruction(string? subject) =>
        string.IsNullOrWhiteSpace(subject)
            ? ""
            : $"\n\nTravaille uniquement sur la matière : {subject.Trim()}. Toutes les étapes de la session portent sur cette seule matière, " +
              "aucune autre, même si la liste ci-dessous parle de plusieurs matières (s'il n'y a rien de nouveau aujourd'hui pour elle, " +
              "prends ses derniers cours et mes lacunes récentes).";

    /// <summary>Ce que l'élève dit avoir vu aujourd'hui : une ligne, au plus 400 caractères ; null si vide. Guide le choix des passages du cours (paramètre `seen` du brief, argument `vu:` des commandes).</summary>
    internal static string? CleanSeen(string? seen)
    {
        if (string.IsNullOrWhiteSpace(seen)) return null;
        var one = string.Join(' ', seen.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Trim();
        return one.Length == 0 ? null : one.Length > 400 ? one[..400] : one;
    }

    /// <summary>La précision « ce que j'ai vu » des anciens longs prompts (repli) : vide sans texte, donc le texte d'avant ne change pas d'un caractère.</summary>
    private static string SeenLine(string? seen) =>
        CleanSeen(seen) is { } s ? $"\n\nCe que j'ai vu aujourd'hui (il guide le choix des passages du cours ; passe-le en paramètre `seen` du brief) : {s}" : "";

    private static string PrepareFullSession(int minutes, string? subject, string? seen = null) =>
        Prepare(ToolCall("prepare_full_session", ("minutes", minutes), ("subject", subject), ("seen", CleanSeen(seen))),
            "il rassemble en UN seul appel l'agenda du jour, les devoirs, les notes, le texte des cours concernés, mes notions à revoir et mes erreurs récentes, " +
            "et te rend le squelette de la session (les parties ci-dessous, avec leurs sources déjà lues).",
            "suggest_focus, l'agenda, les devoirs et les cours du MCP nemo");

    private static string PrepareRestart(string mode) =>
        Prepare(ToolCall("prepare_restart", ("mode", mode)),
            "il te rend en un seul appel l'exercice que je viens de jouer, mes erreurs dessus et les cours de sa matière.",
            "list_recent_exercises puis create_followup_exercise");

    /// <summary>
    /// Vrai = l'ANCIEN long prompt (toutes les consignes dans le message) ; faux (défaut) = la commande courte
    /// <c>/nemo-prompt-…</c> — les consignes vivent côté serveur (commandes MCP de nemo-https, mcp-briefing.js) et changent
    /// sans réinstaller l'app. Basculé depuis le menu de la barre des tâches, à utiliser si Claude ne reconnaît pas les commandes.
    /// </summary>
    internal static bool LongPrompts { get; set; }

    /// <summary>L'appareil transmis à chaque commande (`appareil:pc`) : le serveur adapte alors la forme de la session à un grand écran.</summary>
    internal const string Device = "pc";

    /// <summary>La commande d'un scénario, suivie de ses arguments (<c>/nemo-prompt-full minutes:45 matiere:Maths</c>).</summary>
    internal static string Command(string name, params (string Key, string? Value)[] args)
    {
        var parts = new List<string> { "/" + name };
        foreach (var (key, value) in args)
            if (!string.IsNullOrWhiteSpace(value)) parts.Add($"{key}:{value.Trim().Replace('\n', ' ')}");
        return string.Join(' ', parts);
    }

    /// <summary>Le repli d'une commande courte : si Claude ne la reconnaît pas, il sait quoi appeler et comment publier.</summary>
    private static string CommandFallback(string call) =>
        $"(Si la commande ci-dessus n'existe pas dans le MCP nemo : appelle {call} sur le MCP nemo et suis sa réponse. " +
        "Nemo PC ne voit que le TOUT PREMIER contenu publié : UN SEUL appel de publication à la fin, publish_session avec une étape par partie.)";

    /// <summary>
    /// Le prompt COURT : la commande, une ligne de repli, puis la ligne « Précisions » où l'élève tape ses détails (le curseur
    /// se place à la fin du texte inséré, voir <see cref="FillComposerScript"/>).
    /// </summary>
    internal static string BuildCommandPromptText(BuildReason reason, int minutes, DateTimeOffset endsAt, string? subject, string? seen = null)
    {
        var name = Clean(subject);
        var vu = CleanSeen(seen);
        var seenArg = ("seen", (object?)vu);
        // `appareil:pc` / `device:"pc"` : le serveur ajoute sa consigne d'appareil (grand écran) aux règles du brief.
        var dev = ("appareil", (string?)Device);
        var deviceArg = ("device", (object?)Device);
        var (command, call) = reason switch
        {
            BuildReason.Scheduled or BuildReason.FreeNormal => (
                Command("nemo-prompt-full", ("minutes", minutes.ToString()), ("matiere", name), ("vu", vu), dev) + (reason == BuildReason.Scheduled ? $"   (session programmée, jusqu'à {endsAt.ToLocalTime():HH:mm})" : ""),
                ToolCall("prepare_full_session", ("minutes", minutes), ("subject", name), seenArg, deviceArg)),
            BuildReason.ReviewToday => (Command("nemo-prompt-today", ("matiere", name), ("vu", vu), dev), ToolCall("prepare_review_today", ("subject", name), seenArg, deviceArg)),
            BuildReason.DeepDive => (Command("nemo-prompt-deep", ("matieres", name), dev), ToolCall("prepare_deep_dive", ("subjects", name is null ? null : new[] { name }), seenArg, deviceArg)),
            BuildReason.EarlyStopRestart => (Command("nemo-prompt-easier", dev), ToolCall("prepare_restart", ("mode", "easier"), deviceArg)),
            BuildReason.CompletionRestart => (Command("nemo-prompt-further", dev), ToolCall("prepare_restart", ("mode", "deeper"), deviceArg)),
            _ => throw new ArgumentOutOfRangeException(nameof(reason))
        };
        return $"{command}\n\n{CommandFallback(call)}{TrailingBlank}";
    }

    /// <summary>
    /// La tâche courte « détecte mes contrôles » (voir nemo-https/src/examScan.js) : l'assistant lit mes devoirs, déclare les contrôles à date sûre
    /// (declare_exam) puis finit par finish_exam_scan. Aucune session, aucun exercice : rien à publier. Lancée en arrière-plan avec le plus petit modèle.
    /// </summary>
    internal static string BuildScanPromptText()
    {
        var call = ToolCall("prepare_exam_scan", ("device", Device));
        var command = Command("nemo-prompt-scan-exams", ("appareil", Device));
        return LongPrompts
            ? "Repère les contrôles annoncés dans mes devoirs et déclare-les sur ma page Contrôles. Tâche courte : aucune session, aucun exercice à publier.\n\n" +
              $"Commence par appeler {call} sur le MCP nemo : il te rend mes devoirs à venir (énoncés), les contrôles déjà déclarés et les règles. Pour chaque contrôle annoncé avec une date SÛRE, appelle declare_exam ; puis finish_exam_scan et une phrase."
            : $"{command}\n\n(Si la commande ci-dessus n'existe pas dans le MCP nemo : appelle {call} sur le MCP nemo et suis sa réponse. Pour chaque contrôle à date sûre : declare_exam ; puis finish_exam_scan. Aucun exercice à publier.)";
    }

    /// <param name="subject">Matière demandée (« Commencer sur le PC » sur /planning) ; null = au choix de Claude.</param>
    /// <param name="seen">Ce que l'élève dit avoir vu aujourd'hui (facultatif) : transmis au brief pour choisir les bons passages du cours.</param>
    /// <summary>
    /// Le créneau du planning ajouté à la demande (voir nemo-https slotClaim.js) : Claude le passe au brief et à publish_session, le serveur
    /// rattache la session publiée à ce créneau — les autres appareils l'ouvrent au lieu d'en générer une. Sans créneau : inchangée.
    /// </summary>
    public static string WithSlot(string prompt, string? slot)
    {
        var id = Clean(slot);
        if (id is null) return prompt;
        // Après le premier paragraphe : une commande (« /nemo-prompt-full … ») doit rester en tête, et la fin (« Précisions éventuelles : »)
        // reste la fin, où l'élève peut écrire.
        var line = $"Créneau du planning : passe slot:\"{id}\" au brief prepare_… et à publish_session (mes autres appareils ouvriront cette session au lieu d'en générer une).";
        var cut = prompt.IndexOf("\n\n", StringComparison.Ordinal);
        return cut < 0 ? prompt + "\n\n" + line : prompt[..cut] + "\n\n" + line + prompt[cut..];
    }

    public static string BuildPromptText(BuildReason reason, int minutes, DateTimeOffset endsAt, string? subject = null, string? seen = null) =>
        LongPrompts ? BuildLongPromptText(reason, minutes, endsAt, subject, seen) : BuildCommandPromptText(reason, minutes, endsAt, subject, seen);

    /// <summary>L'ancien prompt complet (repli, voir <see cref="LongPrompts"/>).</summary>
    internal static string BuildLongPromptText(BuildReason reason, int minutes, DateTimeOffset endsAt, string? subject = null, string? seen = null)
    {
        var only = SubjectInstruction(subject) + SeenLine(seen);
        var name = Clean(subject);
        return reason switch
        {
            BuildReason.Scheduled =>
                $"C'est l'heure de ma session de révision programmée (~{minutes} min, jusqu'à {endsAt.ToLocalTime():HH:mm}).{only}\n\n{PrepareFullSession(minutes, name, seen)}\n\n{FiveParts}\n\n{PublishSession}\n\n{QualityNotes}{TrailingBlank}",

            BuildReason.FreeNormal =>
                $"Je veux faire une session de révision complète (~{minutes} min).{only}\n\n{PrepareFullSession(minutes, name, seen)}\n\n{FiveParts}\n\n{PublishSession}\n\n{QualityNotes}{TrailingBlank}",

            BuildReason.EarlyStopRestart =>
                "J'ai arrêté la série en cours avant la fin. Prépare-moi quelque chose de plus facile/accessible pour la suite." + only + "\n\n" +
                PrepareRestart("easier") + "\n\n" +
                PublishSimple + "\n\n" + QualityNotes + "\n\nCe qui n'allait pas (si je veux préciser) : ",

            BuildReason.CompletionRestart =>
                "J'ai terminé la session, je veux continuer. Cette fois va plus loin : plus approfondi, des exemples plus variés, " +
                "et concentre-toi sur ce que j'ai raté ou eu du mal." + only + "\n\n" + PrepareRestart("deeper") + "\n\n" + PublishSimple + "\n\n" + QualityNotes + TrailingBlank,

            BuildReason.ReviewToday =>
                "Je veux juste revoir ce qu'on a fait aujourd'hui. Une révision synthétique par matière vue aujourd'hui, " +
                "focus sur les notions du jour, rien de plus." + only + "\n\n" +
                Prepare(ToolCall("prepare_review_today", ("subject", name), ("seen", CleanSeen(seen))),
                    "il te rend en un seul appel une partie par matière vue aujourd'hui (cours annulés ignorés), avec le texte des cours déjà lu.",
                    "l'agenda, list_recent_course_changes et les cours du MCP nemo") +
                "\n\n" + PublishSimple + "\n\n" + QualityNotes + TrailingBlank,

            BuildReason.DeepDive =>
                "Je veux approfondir." + only + "\n\n" +
                Prepare(ToolCall("prepare_deep_dive", ("subjects", name is null ? null : new[] { name }), ("seen", CleanSeen(seen))),
                    "il choisit, d'après mes notes, mes erreurs et mes notions à revoir, les matières qui en ont le plus besoin (passe `subjects` et `topic` si je précise quelque chose à la fin), " +
                    "et te rend en un seul appel les parties de chacune, dans l'ordre ci-dessous, avec les cours déjà lus.",
                    "suggest_focus, get_grades, list_homework et les cours du MCP nemo") + "\n\n" +
                "Pour chaque matière, dans cet ordre, une matière ENTIÈRE avant de passer à la suivante (jamais réveil M1 puis réveil M2...) :\n" +
                "1. Réveil neurone (rapide)\n" +
                "2. Une leçon sur ce que je ne maîtrise pas (lis mes cours, complète par une vraie recherche d'approfondissement — dans les leçons ou sur internet)\n" +
                "3. Des flashcards\n" +
                "4. Un QCM (blind ou pas, à toi de juger)\n\n" +
                "Puis publish_session en UN SEUL appel dès que c'est prêt (toutes les étapes dans une seule session, dans l'ordre).\n\n" +
                QualityNotes + "\n\n" +
                "Matière(s)/points si j'ai une préférence (sinon tu proposes toi-même à partir de mes lacunes récentes) : ",

            _ => throw new ArgumentOutOfRangeException(nameof(reason))
        };
    }

    /// <summary>
    /// Les conversations sont en mode « manuel » : chaque outil du connecteur Nemo demande « Autoriser / Toujours autoriser », et la génération attend
    /// un clic qui ne vient jamais (surtout en arrière-plan, fenêtre cachée). Ce petit guetteur, lancé avec le prompt, clique tout seul « Toujours
    /// autoriser » (sinon « Autoriser une fois » ; ChatGPT : « Confirmer ») dès que la demande apparaît. Libellés EXACTS seulement (jamais « Refuser »),
    /// et uniquement pendant 30 minutes. Best-effort : si la page change, l'élève garde la main.
    /// </summary>
    internal const string AutoAllowScript = """
        if (!window.__nemoAutoAllow) {
            window.__nemoAutoAllow = true;
            (function () {
                var started = Date.now();
                var always = /^(toujours autoriser|always allow|allow always|toujours permettre)$/i;
                var once = /^(autoriser une fois|autoriser|allow once|allow|confirmer|confirm|continuer|continue)$/i;
                function label(b) { return (b.innerText || b.textContent || '').replace(/\s+/g, ' ').trim(); }
                function visible(b) { return !b.disabled && b.offsetParent !== null; }
                function tick() {
                    if (Date.now() - started > 30 * 60 * 1000) { clearInterval(timer); window.__nemoAutoAllow = false; return; }
                    var buttons = Array.prototype.filter.call(document.querySelectorAll('button, [role="button"]'), visible);
                    var pick = buttons.find(function (b) { return always.test(label(b)); });
                    if (!pick) {
                        // « Autoriser une fois » / « Confirmer » seulement s'il y a aussi un refus à côté : c'est bien une demande d'autorisation
                        var hasDeny = buttons.some(function (b) { return /^(refuser|deny|annuler|cancel|decline)$/i.test(label(b)); });
                        if (hasDeny) pick = buttons.find(function (b) { return once.test(label(b)); });
                    }
                    if (pick) pick.click();
                }
                var timer = setInterval(tick, 700);
            })();
        }
        """;

    /// <summary>
    /// Insère <paramref name="text"/> dans l'éditeur de message de la page (boucle courte : l'éditeur n'existe pas
    /// encore juste après la navigation), PUIS envoie le message — indispensable pour une session VRAIMENT sans
    /// surveillance (verrou programmé, pré-construction en arrière-plan sans fenêtre visible, voir
    /// SessionRunner.StartBackgroundPreWarm) : avant, seul le remplissage était automatisé, ce qui ne faisait
    /// avancer la construction que si un humain était devant l'écran pour appuyer sur Entrée — jamais le cas
    /// pour une pré-construction hors écran, et pas garanti non plus au moment exact du verrou.
    /// `execCommand('insertText', ...)` plutôt qu'un `textContent =` direct : c'est ce que l'éditeur (React)
    /// observe réellement comme une vraie saisie clavier — ça place le curseur à la fin du texte inséré (voir la
    /// ligne « Précisions » en fin de chaque prompt ci-dessus) ET ça active le bouton d'envoi (désactivé tant que
    /// le champ est vide) sans qu'on ait besoin de le forcer.
    /// Avec <paramref name="pick"/> : choisit d'abord le modèle (et l'effort) dans le menu de l'assistant (voir <see cref="ModelPicker"/>), puis écrit.
    /// Best-effort partout : si un élément n'apparaît jamais (page changée, pas connecté...), échoue
    /// silencieusement — l'utilisateur reprend la main lui-même, ce n'est jamais bloquant.
    /// </summary>
    public static string FillComposerScript(string text, ModelPick? pick = null)
    {
        var picker = pick is { IsNone: false } ? ModelPicker.Script(pick) : "";
        var json = JsonSerializer.Serialize(text, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return $$"""
        (function () {
            var text = {{json}};
            {{AutoAllowScript}}
            {{picker}}
            var tries = 0;
            function start() { timer = setInterval(tick, 250); }
            var timer = null;
            function tick() {
                tries++;
                var el = composer();
                if (el) {
                    clearInterval(timer);
                    el.focus();
                    document.execCommand('insertText', false, text);
                    // Marge le temps que React re-rende (bouton d'envoi desactive->active) avant de le chercher.
                    setTimeout(sendMessage, 300);
                } else if (tries > 40) {
                    clearInterval(timer);
                }
            }

            // ChatGPT (#prompt-textarea) d'abord, puis l'editeur de Claude (voir AssistantSite).
            function composer() {
                return document.querySelector('#prompt-textarea[contenteditable="true"]') || document.querySelector('div[contenteditable="true"]');
            }

            function sendMessage() {
                var testId = document.querySelector('button[data-testid="send-button"]');
                if (testId && !testId.disabled) { testId.click(); return; }
                var byLabel = Array.prototype.filter.call(document.querySelectorAll('button[aria-label]'), function (b) {
                    var label = b.getAttribute('aria-label').toLowerCase();
                    return label.indexOf('send') !== -1 || label.indexOf('envoyer') !== -1;
                });
                var btn = byLabel.find(function (b) { return !b.disabled; }) || byLabel[0];
                if (btn) { btn.click(); return; }
                // Repli : simule Entree (beaucoup d'editeurs de chat envoient sur Entree sans Maj).
                var box = composer();
                if (!box) return;
                ['keydown', 'keypress', 'keyup'].forEach(function (type) {
                    box.dispatchEvent(new KeyboardEvent(type, { key: 'Enter', code: 'Enter', keyCode: 13, which: 13, bubbles: true, cancelable: true }));
                });
            }

            // Le modele d'abord (menu de l'assistant), le message ensuite ; sans choix a faire, on ecrit tout de suite.
            // puis le mode « Auto » (sinon chaque outil attend un clic), puis le message
            {{ModelPicker.AutoModeScript}}
            function afterModel() { nemoSetAutoMode().then(start, start); }
            if (typeof nemoPickModel === 'function') nemoPickModel().then(afterModel, afterModel); else afterModel();
        })();
        """;
    }
}
