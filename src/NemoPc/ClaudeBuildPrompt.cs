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
/// <para>
/// Volontairement COURTS : le prompt ne dit que ce que seule l'app sait (le scénario, l'appareil `pc`, le créneau du
/// planning, la durée, la matière, ce que l'élève a vu) et la règle de publication propre au PC. Les règles de format,
/// de qualité (varier les nombres, questions autonomes, quotas de QCM…) et le squelette de la session viennent du brief
/// (prepare_…) et du prompt serveur (nemo-https, serverInstructions.js) : recopiées ici, elles divergeaient
/// (« QCM blind en priorité » contredisait « application d'abord, QCM ≤ 30 % »).
/// </para>
/// </summary>
internal static class ClaudeBuildPrompt
{
    /// <summary>
    /// LA règle de publication, écrite une seule fois (sans parenthèse : dans la commande courte, elle termine la ligne de repli
    /// entre parenthèses, que <see cref="AssistantSite.Adapt"/> réécrit pour ChatGPT). Ce que fait vraiment le PC : il suit la publication la plus récente depuis
    /// l'envoi du prompt et l'ouvre après 10 s sans nouvelle publication (<c>SessionRunner.SettleDelay</c>), ou prend aussitôt le
    /// lien du créneau du planning — et côté serveur le PREMIER lien publié sur un créneau gagne (nemo-https slotClaim.js,
    /// publishSlot). Une republication minutes plus tard (consigne serveur « sessionLength.short → republie ») n'est donc vue ni
    /// par ce PC ni par les autres appareils : on demande de compléter AVANT l'unique appel. Constaté aussi en usage réel : sans
    /// cette règle, Claude publiait un publish_exercise par matière et l'élève n'en voyait qu'une.
    /// Depuis le 15/11/2026, le dryRun du serveur contrôle aussi la COMPOSITION (nemo-https sessionComposition.js : leçon complète sur une notion
    /// non maîtrisée, études de document tirées des cours de l'élève) : la règle le dit, pour que Claude corrige avant l'unique publication.
    /// </summary>
    internal const string PublishRule =
        "Nemo PC n'ouvre que la PREMIÈRE session publiée : publish_session dryRun true vérifie durée et composition : " +
        "leçon complète sur mes lacunes, études de mes documents ; corrige, " +
        "puis UN SEUL appel de publication à la fin. Ne republie pas.";

    private static readonly JsonSerializerOptions CallJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// L'appel du tool « brief » du MCP nemo, écrit tel que Claude doit le passer : <c>prepare_full_session({"minutes":30})</c>.
    /// Un tool par scénario (voir nemo-https/src/mcp-briefing.js) rend en UNE réponse le dossier complet, le squelette de la
    /// session et ses règles. Les arguments absents (null) sont omis ; les chaînes sont échappées (JSON), donc une matière avec
    /// des guillemets ne casse jamais l'appel.
    /// </summary>
    internal static string ToolCall(string tool, params (string Key, object? Value)[] args)
    {
        var dict = new Dictionary<string, object?>();
        foreach (var (key, value) in args)
            if (value is not null) dict[key] = value;
        return $"{tool}({JsonSerializer.Serialize(dict, CallJson)})";
    }

    private static string? Clean(string? subject) => string.IsNullOrWhiteSpace(subject) ? null : subject.Trim();

    private const string TrailingBlank = "\n\nPrécisions éventuelles : ";

    /// <summary>
    /// La consigne « une seule matière » (session demandée depuis /planning) : vide sans matière. Le brief reçoit aussi la matière
    /// (`subject`) et restreint tout dès l'appel ; la phrase couvre le cas où le brief ne répond pas. Juste après la phrase de contexte.
    /// </summary>
    internal static string SubjectInstruction(string? subject) =>
        string.IsNullOrWhiteSpace(subject)
            ? ""
            : $"\n\nTravaille uniquement sur la matière : {subject.Trim()}. Toutes les étapes portent sur elle, aucune autre " +
              "(rien de nouveau aujourd'hui : ses derniers cours et mes lacunes récentes).";

    /// <summary>Ce que l'élève dit avoir vu aujourd'hui : une ligne, au plus 400 caractères ; null si vide. Guide le choix des passages du cours (paramètre `seen` du brief, argument `vu:` des commandes).</summary>
    internal static string? CleanSeen(string? seen)
    {
        if (string.IsNullOrWhiteSpace(seen)) return null;
        var one = string.Join(' ', seen.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Trim();
        return one.Length == 0 ? null : one.Length > 400 ? one[..400] : one;
    }

    /// <summary>
    /// Vrai = le prompt sans commande (phrase de contexte + appel du brief + règle de publication) ; faux (défaut) = la commande
    /// courte <c>/nemo-prompt-…</c> — les consignes vivent côté serveur (commandes MCP de nemo-https, mcp-briefing.js) et changent
    /// sans réinstaller l'app. Basculé depuis le menu de la barre des tâches, si Claude ne reconnaît pas les commandes.
    /// </summary>
    internal static bool LongPrompts { get; set; }

    /// <summary>L'appareil transmis à chaque commande (`appareil:pc`) et à chaque brief (`device`) : le serveur adapte la forme de la session à un grand écran.</summary>
    internal const string Device = "pc";

    /// <summary>Claude liste les commandes d'un serveur MCP sous « serveur:commande » (/nemo:nemo-prompt-full), pas sous le nom seul : sans ce préfixe la commande n'est pas reconnue (constaté le 22/11/2026).</summary>
    internal const string ServerPrefix = "nemo:";

    /// <summary>La commande d'un scénario, suivie de ses arguments (<c>/nemo-prompt-full minutes:45 matiere:Maths</c>).</summary>
    internal static string Command(string name, params (string Key, string? Value)[] args)
    {
        var parts = new List<string> { "/" + ServerPrefix + name };
        foreach (var (key, value) in args)
            if (!string.IsNullOrWhiteSpace(value)) parts.Add($"{key}:{value.Trim().Replace('\n', ' ')}");
        return string.Join(' ', parts);
    }

    /// <summary>
    /// Ce que l'app transmet pour un scénario : la commande MCP et l'appel du brief équivalent (mêmes arguments).
    /// `appareil:pc` / `device` : le serveur ajoute sa consigne d'appareil (grand écran) aux règles du brief.
    /// `creneau:` / `slot` : le créneau du planning (nemo-https slotClaim.js) ; le serveur rattache la session publiée à ce
    /// créneau, les autres appareils l'ouvrent au lieu d'en générer une.
    /// </summary>
    private static (string Command, string Call) Scenario(BuildReason reason, int minutes, DateTimeOffset endsAt, string? subject, string? seen, string? slot)
    {
        minutes = NemoPc.Core.Scheduling.SessionDuration.Clamp(minutes);
        var name = Clean(subject);
        var vu = CleanSeen(seen);
        var id = Clean(slot);
        (string, string?) dev = ("appareil", Device), cren = ("creneau", id);
        (string, object?) device = ("device", Device), slotArg = ("slot", id), seenArg = ("seen", vu);
        return reason switch
        {
            BuildReason.Scheduled or BuildReason.FreeNormal => (
                Command("nemo-prompt-full", ("minutes", minutes.ToString()), ("matiere", name), ("vu", vu), dev, cren) + (reason == BuildReason.Scheduled ? $"   (session programmée, jusqu'à {endsAt.ToLocalTime():HH:mm})" : ""),
                ToolCall("prepare_full_session", ("minutes", minutes), ("subject", name), seenArg, device, slotArg)),
            BuildReason.ReviewToday => (Command("nemo-prompt-today", ("matiere", name), ("vu", vu), dev, cren), ToolCall("prepare_review_today", ("subject", name), seenArg, device, slotArg)),
            BuildReason.DeepDive => (Command("nemo-prompt-deep", ("matieres", name), dev, cren), ToolCall("prepare_deep_dive", ("subjects", name is null ? null : new[] { name }), seenArg, device, slotArg)),
            BuildReason.EarlyStopRestart => (Command("nemo-prompt-easier", dev, cren), ToolCall("prepare_restart", ("mode", "easier"), device, slotArg)),
            BuildReason.CompletionRestart => (Command("nemo-prompt-further", dev, cren), ToolCall("prepare_restart", ("mode", "deeper"), device, slotArg)),
            _ => throw new ArgumentOutOfRangeException(nameof(reason))
        };
    }

    /// <summary>
    /// Le prompt COURT : la commande, une ligne de repli et la règle de publication, puis la ligne « Précisions » où l'élève
    /// tape ses détails (le curseur se place à la fin du texte inséré, voir <see cref="FillComposerScript"/>).
    /// </summary>
    internal static string BuildCommandPromptText(BuildReason reason, int minutes, DateTimeOffset endsAt, string? subject, string? seen = null, string? slot = null)
    {
        var (command, call) = Scenario(reason, minutes, endsAt, subject, seen, slot);
        return $"{command}\n\n(Si la commande ci-dessus n'existe pas dans le MCP nemo : appelle {call} sur le MCP nemo et suis sa réponse. {PublishRule}){TrailingBlank}";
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
    /// <param name="slot">Créneau du planning (nemo-https slotClaim.js) : passé à la commande (`creneau:`) et au brief (`slot`) ; null = aucun.</param>
    public static string BuildPromptText(BuildReason reason, int minutes, DateTimeOffset endsAt, string? subject = null, string? seen = null, string? slot = null) =>
        LongPrompts ? BuildLongPromptText(reason, minutes, endsAt, subject, seen, slot) : BuildCommandPromptText(reason, minutes, endsAt, subject, seen, slot);

    /// <summary>
    /// Le prompt sans commande (repli, voir <see cref="LongPrompts"/>) : une phrase de contexte, la matière, ce que l'élève a vu,
    /// l'appel du brief (qui porte le squelette et les règles), la règle de publication. Plus de liste de parties ni de règles
    /// de qualité recopiées : elles sont dans le brief et le prompt serveur.
    /// </summary>
    internal static string BuildLongPromptText(BuildReason reason, int minutes, DateTimeOffset endsAt, string? subject = null, string? seen = null, string? slot = null)
    {
        minutes = NemoPc.Core.Scheduling.SessionDuration.Clamp(minutes);
        var context = reason switch
        {
            BuildReason.Scheduled => $"C'est l'heure de ma session de révision programmée (~{minutes} min, jusqu'à {endsAt.ToLocalTime():HH:mm}).",
            BuildReason.FreeNormal => $"Je veux faire une session de révision complète (~{minutes} min).",
            BuildReason.EarlyStopRestart => "J'ai arrêté la série en cours avant la fin : prépare-moi plus facile, sur les mêmes notions.",
            BuildReason.CompletionRestart => "J'ai terminé la session et je veux continuer : va plus loin, sur ce que j'ai raté.",
            BuildReason.ReviewToday => "Je veux revoir ce qu'on a fait aujourd'hui : une révision synthétique par matière vue aujourd'hui.",
            BuildReason.DeepDive => "Je veux approfondir les matières où j'ai le plus de lacunes.",
            _ => throw new ArgumentOutOfRangeException(nameof(reason))
        };
        var seenLine = CleanSeen(seen) is { } s ? $"\n\nCe que j'ai vu aujourd'hui : {s}" : "";
        var (_, call) = Scenario(reason, minutes, endsAt, subject, seen, slot);
        return $"{context}{SubjectInstruction(subject)}{seenLine}\n\n" +
               $"Commence par appeler {call} sur le MCP nemo : en un seul appel, il rassemble mes cours, devoirs, notes et erreurs, et te rend le squelette de la session et ses règles.\n\n" +
               $"{PublishRule}{TrailingBlank}";
    }

    /// <summary>
    /// Les conversations sont en mode « manuel » : chaque outil du connecteur Nemo demande « Autoriser / Toujours autoriser », et la génération attend
    /// un clic qui ne vient jamais (surtout en arrière-plan, fenêtre cachée). Ce petit guetteur, lancé avec le prompt, clique tout seul « Autoriser une
    /// fois » (ChatGPT : « Confirmer ») dès que la demande apparaît, uniquement pendant 30 minutes. Best-effort : si la page change, l'élève garde la main.
    /// <para>
    /// SEULEMENT pour le connecteur Nemo, identifié par la STRUCTURE de la boîte (revue sécurité tour 3, M6) : avant, une expression régulière cherchait
    /// « nemo » dans TOUT le texte de la demande, arguments compris — un connecteur « nemo-mail », ou l'appel d'un autre outil dont les arguments citaient
    /// Nemo, passait. Désormais :
    /// - seul l'EN-TÊTE de la boîte compte (les 4 premiers éléments de texte, avant tout bloc d'arguments : <c>pre</c>, <c>code</c>, <c>details</c>,
    ///   <c>table</c>, <c>dl</c>, <c>textarea</c>, <c>input</c>) ;
    /// - si le titre (1er élément) nomme un connecteur (« … de X ? », « … from X »), X doit valoir exactement « nemo » (« de nemo-mail » ne passe pas) ;
    ///   sinon l'un des 2 premiers éléments doit valoir EXACTEMENT « nemo », un nom d'outil propre à Nemo ou « nemo: outil » ;
    /// - « Toujours autoriser » n'est JAMAIS cliqué (une autorisation permanente survivrait à la séance) ; jamais « Refuser ».
    /// Chaque clic et chaque demande ignorée sont journalisés dans la console et dans <c>window.__nemoAutoAllowLog</c>.
    /// </para>
    /// </summary>
    internal const string AutoAllowScript = """
        if (!window.__nemoAutoAllow) {
            window.__nemoAutoAllow = true;
            (function () {
                var started = Date.now();
                var never = /^(toujours autoriser|always allow|allow always|toujours permettre)$/i;
                var once = /^(autoriser une fois|autoriser|allow once|allow|confirmer|confirm|continuer|continue)$/i;
                var deny = /^(refuser|deny|annuler|cancel|decline)$/i;
                // Les outils qui n'existent que chez Nemo (un autre connecteur peut avoir un read_course, pas un publish_session). Anciens ET nouveaux noms (regroupement du MCP) ; « generate » et « validate » restent dehors : trop génériques pour l'auto-autorisation.
                var tools = ['publish_session', 'publish_exercise', 'prepare_full_session', 'prepare_review_today', 'prepare_deep_dive', 'prepare_restart',
                    'prepare_exam_scan', 'wait_for_result', 'get_format_doc', 'get_exercise_status', 'declare_exam', 'finish_exam_scan', 'update_progression',
                    'create_followup_exercise', 'suggest_variation', 'prepare', 'get_result', 'get_followup', 'get_insight', 'get_school',
                    'list_documents', 'read_document'];
                var args = 'pre, code, details, table, dl, textarea, input, [contenteditable="true"]';
                var log = window.__nemoAutoAllowLog = window.__nemoAutoAllowLog || [];
                var ignored = typeof WeakSet === 'function' ? new WeakSet() : null;
                function clean(t) { return String(t || '').replace(/\s+/g, ' ').trim(); }
                function label(b) { return clean(b.innerText || b.textContent); }
                function visible(b) { return !b.disabled && b.offsetParent !== null; }
                function note(what, text) {
                    var entry = { at: new Date().toISOString(), what: what, prompt: clean(text).slice(0, 160) };
                    if (log.length < 50) log.push(entry);
                    try { console.info('[nemo-auto-allow] ' + what + ' : ' + entry.prompt); } catch (e) {}
                }
                // L'identité exacte, lue dans l'en-tête : si le TITRE (1er élément) nomme un connecteur (« … de X », « … from X »), c'est lui qui décide
                // (X doit valoir « nemo ») ; sinon l'un des 2 premiers éléments vaut exactement « nemo », un outil propre à Nemo ou « nemo: outil ».
                function norm(text) { return clean(text).toLowerCase().replace(/[?.!:]+$/, '').trim(); }
                function exact(t) {
                    if (t === 'nemo' || tools.indexOf(t) >= 0) return true;
                    var pair = t.match(/^nemo\s*[:\/·>-]\s*([a-z0-9_]+)$/);
                    return !!pair && tools.indexOf(pair[1]) >= 0;
                }
                function isNemo(head) {
                    if (!head.length) return false;
                    var named = norm(head[0]).match(/(?:^|\s)(?:de|du connecteur|from|via|on)\s+(\S+)$/);
                    if (named) return named[1] === 'nemo';
                    return head.slice(0, 2).some(function (h) { return exact(norm(h)); });
                }
                // L'en-tête de la boîte : ses premiers éléments de texte (texte propre, hors boutons), dans l'ordre du document, jusqu'au premier bloc
                // d'arguments. Rien de ce qui suit (arguments de l'appel, aperçu de contenu) n'est lu.
                function header(scope) {
                    var out = [], walker = document.createTreeWalker(scope, NodeFilter.SHOW_ELEMENT), n = walker.currentNode;
                    while (n && out.length < 4) {
                        if (n !== scope) {
                            if (n.matches(args)) break;
                            if (n.closest('button, [role="button"]')) { n = walker.nextNode(); continue; }
                        }
                        var own = '';
                        for (var c = n.firstChild; c; c = c.nextSibling) if (c.nodeType === 3) own += c.nodeValue;
                        own = clean(own);
                        if (own) out.push(own);
                        n = walker.nextNode();
                    }
                    return out;
                }
                // La boîte de la demande : la boîte de dialogue qui contient le bouton, sinon le plus proche parent (6 niveaux) qui contient aussi
                // un bouton de refus.
                function box(b) {
                    var dialog = b.closest && b.closest('[role="dialog"], [role="alertdialog"]');
                    var n = b.parentElement, found = null;
                    for (var depth = 0; n && depth < 6 && !found; depth++, n = n.parentElement) {
                        var inside = Array.prototype.some.call(n.querySelectorAll('button, [role="button"]'), function (x) { return x !== b && deny.test(label(x)); });
                        if (inside) found = n;
                    }
                    if (!found) return null;
                    return dialog && dialog.contains(found) ? dialog : found;
                }
                function tick() {
                    if (Date.now() - started > 30 * 60 * 1000) { clearInterval(timer); window.__nemoAutoAllow = false; return; }
                    var buttons = Array.prototype.filter.call(document.querySelectorAll('button, [role="button"]'), visible);
                    // « Autoriser une fois » / « Confirmer » seulement, et seulement dans une vraie demande (un refus à côté).
                    var candidates = buttons.filter(function (b) { var l = label(b); return once.test(l) && !never.test(l); });
                    for (var i = 0; i < candidates.length; i++) {
                        var b = candidates[i], scope = box(b);
                        if (!scope) continue;
                        var head = header(scope);
                        if (!isNemo(head)) {
                            if (ignored && !ignored.has(scope)) { ignored.add(scope); note('ignoree (pas Nemo)', head.join(' | ')); }
                            continue;
                        }
                        note('autorise (' + label(b) + ')', head.join(' | '));
                        b.click();
                        return;
                    }
                }
                var timer = setInterval(tick, 700);
            })();
        }
        """;

    /// <summary>
    /// Insère <paramref name="text"/> dans l'éditeur de message de la page (boucle d'attente : l'éditeur peut apparaître
    /// après le chargement et l'hydratation de ChatGPT), PUIS envoie le message — indispensable pour une session VRAIMENT sans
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
    /// <param name="autoAllow">Faux pour Jacob : ni clic automatique sur « Autoriser », ni mode « Auto » (les outils du pont touchent au PC de l'élève : c'est lui qui dit oui).</param>
    public static string FillComposerScript(string text, ModelPick? pick = null, bool autoAllow = true)
    {
        var allow = autoAllow ? AutoAllowScript : "";
        var autoMode = autoAllow ? ModelPicker.AutoModeScript : "function nemoSetAutoMode() { return Promise.resolve(); }";
        var picker = pick is { IsNone: false } ? ModelPicker.Script(pick) : "";
        var json = JsonSerializer.Serialize(text, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return $$"""
        (function () {
            var text = {{json}};
            {{allow}}
            {{picker}}
            var tries = 0;
            var sendTries = 0;
            function start() { timer = setInterval(tick, 250); }
            var timer = null;
            function tick() {
                tries++;
                var el = composer();
                if (el) {
                    clearInterval(timer);
                    insert(el);
                    // Marge le temps que React re-rende (bouton d'envoi désactivé->actif) avant de l'envoyer.
                    setTimeout(sendMessage, 250);
                } else if (tries > 240) {
                    clearInterval(timer);
                    window.__nemoComposerStatus = 'no-composer';
                }
            }

            function usable(el) {
                if (!el || el.getClientRects().length === 0 || el.disabled || el.getAttribute('aria-disabled') === 'true') return false;
                return el.isContentEditable || el.tagName === 'TEXTAREA' || el.tagName === 'INPUT' || el.getAttribute('role') === 'textbox';
            }

            // ChatGPT a utilisé textarea et contenteditable sous le même id ; d'abord cet éditeur précis, puis un champ du formulaire de chat.
            function composer() {
                var exact = document.querySelector('#prompt-textarea');
                if (usable(exact)) return exact;
                var formField = Array.prototype.find.call(document.querySelectorAll('main form textarea, main form [role="textbox"], main form [contenteditable="true"], form #prompt-textarea'), usable);
                if (formField) return formField;
                // Claude utilise un éditeur contenteditable sans id stable.
                return Array.prototype.find.call(document.querySelectorAll('div[contenteditable="true"]'), usable) || null;
            }

            function insert(el) {
                el.focus();
                if (el instanceof HTMLTextAreaElement || el instanceof HTMLInputElement) {
                    var proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
                    var setter = Object.getOwnPropertyDescriptor(proto, 'value').set;
                    setter.call(el, text);
                    el.setSelectionRange(text.length, text.length);
                    el.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: text }));
                    el.dispatchEvent(new Event('change', { bubbles: true }));
                    return;
                }
                var selection = window.getSelection();
                var range = document.createRange();
                range.selectNodeContents(el);
                selection.removeAllRanges();
                selection.addRange(range);
                var inserted = document.execCommand('insertText', false, text);
                if (!inserted || el.textContent !== text) {
                    el.textContent = text;
                    var end = document.createRange();
                    end.selectNodeContents(el);
                    end.collapse(false);
                    selection.removeAllRanges();
                    selection.addRange(end);
                    el.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: text }));
                }
            }

            function sendMessage() {
                var testId = document.querySelector('button[data-testid="send-button"]');
                if (testId && !testId.disabled && testId.getAttribute('aria-disabled') !== 'true') { testId.click(); window.__nemoComposerStatus = 'sent'; return; }
                var byLabel = Array.prototype.filter.call(document.querySelectorAll('button[aria-label]'), function (b) {
                    var label = b.getAttribute('aria-label').toLowerCase();
                    return label.indexOf('send') !== -1 || label.indexOf('envoyer') !== -1;
                });
                var btn = byLabel.find(function (b) { return !b.disabled && b.getAttribute('aria-disabled') !== 'true'; });
                if (btn) { btn.click(); window.__nemoComposerStatus = 'sent'; return; }
                if (sendTries++ < 20) { setTimeout(sendMessage, 250); return; }
                // Repli : simule Entree (beaucoup d'editeurs de chat envoient sur Entree sans Maj).
                var box = composer();
                if (!box) return;
                ['keydown', 'keypress', 'keyup'].forEach(function (type) {
                    box.dispatchEvent(new KeyboardEvent(type, { key: 'Enter', code: 'Enter', keyCode: 13, which: 13, bubbles: true, cancelable: true }));
                });
                window.__nemoComposerStatus = 'sent-enter';
            }

            // Le modele d'abord (menu de l'assistant), le message ensuite ; sans choix a faire, on ecrit tout de suite.
            // puis le mode « Auto » (sinon chaque outil attend un clic), puis le message
            {{autoMode}}
            function afterModel() { nemoSetAutoMode().then(start, start); }
            if (typeof nemoPickModel === 'function') nemoPickModel().then(afterModel, afterModel); else afterModel();
        })();
        """;
    }
}
