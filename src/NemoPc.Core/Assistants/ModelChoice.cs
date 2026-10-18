using System.Text.Encodings.Web;
using System.Text.Json;

namespace NemoPc.Core.Assistants;

/// <summary>
/// Le modèle (et, chez Claude, l'effort) demandé à l'assistant. Les valeurs sont celles des listes de Réglages ; « default » = ne rien changer
/// (l'assistant garde son modèle habituel). En ARRIÈRE-PLAN (pré-construction d'une session, détection des contrôles) on prend par défaut le plus
/// petit modèle : ces tâches n'ont pas besoin du grand, et c'est plus rapide et moins coûteux. Texte pur : testable sans fenêtre.
/// </summary>
public sealed record ModelPrefs(string ClaudeModel = "default", string ClaudeEffort = "default", string ChatGptModel = "default", bool BackgroundSmallest = true, bool ScanExams = true)
{
    public static readonly string[] ClaudeModels = ["default", "haiku", "sonnet", "opus"];
    public static readonly string[] ClaudeEfforts = ["default", "low", "medium", "high"];
    public static readonly string[] ChatGptModels = ["default", "smallest", "thinking"];

    public static ModelPrefs Default { get; } = new();

    /// <summary>Une valeur inconnue (fichier ancien ou modifié à la main) redevient « default » : jamais une exception.</summary>
    public ModelPrefs Normalized() => this with
    {
        ClaudeModel = ClaudeModels.Contains(ClaudeModel) ? ClaudeModel : "default",
        ClaudeEffort = ClaudeEfforts.Contains(ClaudeEffort) ? ClaudeEffort : "default",
        ChatGptModel = ChatGptModels.Contains(ChatGptModel) ? ChatGptModel : "default"
    };

    /// <summary>Le choix pour cet assistant : en arrière-plan le plus petit (si l'option est cochée), sinon le réglage de l'élève.</summary>
    public ModelPick PickFor(AssistantSite assistant, bool background)
    {
        var isChatGpt = assistant.Id == AssistantSite.ChatGpt.Id;
        if (background && BackgroundSmallest)
            return isChatGpt
                ? new ModelPick("chatgpt", Patterns.ChatGpt["smallest"], null, "le plus petit modèle (arrière-plan)")
                : new ModelPick("claude", Patterns.ClaudeModel["haiku"], Patterns.Effort["low"], "Haiku, effort faible (arrière-plan)");
        if (isChatGpt)
            return ChatGptModel == "default" ? ModelPick.None("chatgpt") : new ModelPick("chatgpt", Patterns.ChatGpt[ChatGptModel], null, ChatGptModel == "smallest" ? "le plus petit modèle" : "le mode réflexion");
        if (ClaudeModel == "default" && ClaudeEffort == "default") return ModelPick.None("claude");
        var parts = new List<string>();
        if (ClaudeModel != "default") parts.Add(ClaudeModel[..1].ToUpperInvariant() + ClaudeModel[1..]);
        if (ClaudeEffort != "default") parts.Add("effort " + ClaudeEffort);
        return new ModelPick("claude", ClaudeModel == "default" ? null : Patterns.ClaudeModel[ClaudeModel], ClaudeEffort == "default" ? null : Patterns.Effort[ClaudeEffort], string.Join(", ", parts));
    }

    /// <summary>Les motifs (expressions régulières, sans casse) qui retrouvent l'entrée voulue dans le menu de l'assistant, en français comme en anglais.</summary>
    internal static class Patterns
    {
        public static readonly Dictionary<string, string> ClaudeModel = new() { ["haiku"] = "haiku", ["sonnet"] = "sonnet", ["opus"] = "opus" };
        public static readonly Dictionary<string, string> Effort = new()
        {
            ["low"] = "(\\blow\\b|faible|\\bbas\\b|minim)",
            ["medium"] = "(medium|\\bmoyen|mod[ée]r)",
            ["high"] = "(\\bhigh\\b|[ée]lev[ée]|\\bmax)"
        };
        public static readonly Dictionary<string, string> ChatGpt = new()
        {
            ["smallest"] = "(\\bmini\\b|\\bnano\\b|instant|rapide|\\bfast\\b)",
            ["thinking"] = "(thinking|r[ée]flexion|reasoning)"
        };
    }
}

/// <summary>Ce qu'il faut choisir dans l'assistant : un motif de modèle, un motif d'effort (l'un ou l'autre peut manquer), et de quoi le dire dans le journal.</summary>
public sealed record ModelPick(string Site, string? ModelPattern, string? EffortPattern, string Description)
{
    public static ModelPick None(string site) => new(site, null, null, "");
    public bool IsNone => ModelPattern is null && EffortPattern is null;
}

/// <summary>
/// Le script qui choisit le modèle dans l'interface WEB de l'assistant, avant d'écrire le message : ouvre le sélecteur de modèle, clique l'entrée
/// qui correspond, puis (Claude) rouvre le menu pour l'effort. Au mieux : si la page a changé ou l'élève n'est pas connecté, il s'arrête sans rien
/// casser et la conversation continue avec le modèle habituel. Le résultat (« ok:model », « no-button »…) est lisible dans <c>window.__nemoPick</c>.
/// </summary>
public static class ModelPicker
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Définit <c>nemoPickModel()</c> (qui rend une promesse) ; vide si rien n'est à choisir.</summary>
    public static string Script(ModelPick pick)
    {
        if (pick.IsNone) return "";
        var config = JsonSerializer.Serialize(new { site = pick.Site, model = pick.ModelPattern, effort = pick.EffortPattern }, Json);
        return PickerSource.Replace("__CONFIG__", config);
    }

    /// <summary>
    /// Définit <c>nemoSetAutoMode()</c> (promesse) : sur claude.ai le sélecteur d'autorisation à droite du modèle (« Auto » / mode manuel) est en manuel par
    /// défaut à chaque NOUVELLE conversation, et chaque outil demande alors un clic. Ce script le passe sur « Auto » avant l'envoi. Au mieux, comme
    /// <see cref="Script"/> : bouton introuvable ou déjà sur Auto = rien à faire. Résultat dans <c>window.__nemoAuto</c>. Ne touche pas ChatGPT.
    /// </summary>
    public const string AutoModeScript = """
        function nemoSetAutoMode() {
            return new Promise(function (resolve) {
                var finished = false;
                function finish(status) { if (finished) return; finished = true; window.__nemoAuto = status; resolve(status); }
                if (location.hostname.indexOf('claude.ai') === -1) return finish('skip');
                setTimeout(function () { finish('timeout'); }, 9000);
                function sleep(ms) { return new Promise(function (r) { setTimeout(r, ms); }); }
                function waitFor(fn, ms) {
                    return new Promise(function (r) {
                        var t0 = Date.now();
                        (function loop() { var v = null; try { v = fn(); } catch (e) {} if (v) return r(v); if (Date.now() - t0 > ms) return r(null); setTimeout(loop, 150); })();
                    });
                }
                function press(el) {
                    ['pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click'].forEach(function (type) {
                        var Ctor = type.indexOf('pointer') === 0 && window.PointerEvent ? PointerEvent : MouseEvent;
                        el.dispatchEvent(new Ctor(type, { bubbles: true, cancelable: true, button: 0, pointerType: 'mouse', view: window }));
                    });
                }
                function visible(el) { var r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0; }
                function txt(el) { return (el.textContent || '').replace(/\s+/g, ' ').trim(); }
                var modelRx = /(claude|sonnet|opus|haiku|fable)/i;
                // le bouton du mode : celui qui suit le sélecteur de modèle dans la barre du composeur (texte court : « Auto », « Manuel », « Demander »…)
                function modeButton() {
                    var all = Array.prototype.filter.call(document.querySelectorAll('button'), visible);
                    var i = -1;
                    all.forEach(function (b, k) { if (modelRx.test(txt(b)) && txt(b).length < 40) i = k; });
                    if (i === -1) return null;
                    for (var j = i + 1; j < Math.min(all.length, i + 4); j++) {
                        var t = txt(all[j]);
                        if (t && t.length <= 24 && !/^(envoyer|send|arrêter|stop)$/i.test(t)) return all[j];
                    }
                    return null;
                }
                function autoItem() {
                    var items = Array.prototype.filter.call(document.querySelectorAll('[role="menuitem"], [role="menuitemradio"], [role="option"], [role="menuitemcheckbox"]'), visible);
                    return items.filter(function (i) { return /^\s*auto/i.test(txt(i)); })[0] || null;
                }
                (async function () {
                    try {
                        var btn = await waitFor(modeButton, 6000);
                        if (!btn) return finish('no-button');
                        if (/^auto/i.test(txt(btn))) return finish('already-auto');
                        press(btn);
                        var item = await waitFor(autoItem, 2500);
                        if (!item) { document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', keyCode: 27, bubbles: true })); return finish('no-auto-item:' + txt(btn)); }
                        press(item);
                        await sleep(400);
                        finish('ok:' + txt(btn));
                    } catch (e) { finish('error:' + (e && e.message)); }
                })();
            });
        }
        """;

    private const string PickerSource = """
        function nemoPickModel() {
            var cfg = __CONFIG__;
            return new Promise(function (resolve) {
                var finished = false;
                function finish(status) { if (finished) return; finished = true; window.__nemoPick = status; resolve(status); }
                setTimeout(function () { finish('timeout'); }, 14000);
                function sleep(ms) { return new Promise(function (r) { setTimeout(r, ms); }); }
                function waitFor(fn, ms) {
                    return new Promise(function (r) {
                        var t0 = Date.now();
                        (function loop() { var v = null; try { v = fn(); } catch (e) {} if (v) return r(v); if (Date.now() - t0 > ms) return r(null); setTimeout(loop, 150); })();
                    });
                }
                // Les menus (Radix) s'ouvrent au pointeur, pas au simple click() : on joue toute la séquence.
                function press(el) {
                    ['pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click'].forEach(function (type) {
                        var Ctor = type.indexOf('pointer') === 0 && window.PointerEvent ? PointerEvent : MouseEvent;
                        el.dispatchEvent(new Ctor(type, { bubbles: true, cancelable: true, button: 0, pointerType: 'mouse', view: window }));
                    });
                }
                function visible(el) { var r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0; }
                function modelButton() {
                    var sels = cfg.site === 'chatgpt'
                        ? ['button[data-testid="model-switcher-dropdown-button"]', 'button[aria-label*="odel"]', 'button[aria-label*="odèle"]']
                        : ['button[data-testid="model-selector-dropdown"]', 'button[aria-label*="odel"]', 'button[aria-label*="odèle"]'];
                    for (var i = 0; i < sels.length; i++) { var el = document.querySelector(sels[i]); if (el && visible(el)) return el; }
                    var rx = /(claude|sonnet|opus|haiku|gpt|chatgpt|\bo\d\b|mini)/i;
                    var cands = Array.prototype.filter.call(document.querySelectorAll('button[aria-haspopup="menu"], button[aria-haspopup="listbox"]'), function (b) { return visible(b) && rx.test(b.textContent || ''); });
                    return cands[cands.length - 1] || null;
                }
                function items() {
                    return Array.prototype.filter.call(document.querySelectorAll('[role="menuitem"], [role="menuitemradio"], [role="menuitemcheckbox"], [role="option"]'), visible);
                }
                function findItem(pattern) {
                    var rx = new RegExp(pattern, 'i');
                    return items().filter(function (i) { return rx.test(i.textContent || ''); })[0] || null;
                }
                function closeMenu() { document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', keyCode: 27, bubbles: true })); }
                (async function () {
                    try {
                        var btn = await waitFor(modelButton, 6000);
                        if (!btn) return finish('no-button');
                        var done = [];
                        if (cfg.model) {
                            press(btn);
                            var item = await waitFor(function () { return findItem(cfg.model); }, 2500);
                            if (!item) {
                                var more = findItem('(plus de mod|more models|autres mod|other models)');
                                if (more) { press(more); item = await waitFor(function () { return findItem(cfg.model); }, 2000); }
                            }
                            if (!item) { closeMenu(); return finish('no-model'); }
                            press(item);
                            done.push('model');
                            await sleep(600);
                        }
                        if (cfg.effort) {
                            btn = await waitFor(modelButton, 2000);
                            var eff = null;
                            if (btn) { press(btn); eff = await waitFor(function () { return findItem(cfg.effort); }, 2500); }
                            if (eff) { press(eff); done.push('effort'); await sleep(300); }
                            closeMenu();
                            if (!eff) done.push('no-effort');
                        }
                        finish('ok:' + done.join('+'));
                    } catch (e) { finish('error:' + (e && e.message)); }
                })();
            });
        }
        """;
}
