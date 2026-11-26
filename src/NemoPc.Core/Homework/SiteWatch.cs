using System.Text.Json;

namespace NemoPc.Core.Homework;

// La fenêtre du site reste CACHÉE : Jacob lit la réponse dans la page et l'affiche chez lui. La fenêtre ne se montre que quand l'élève doit agir
// (autoriser un outil, se connecter) ou quand la réponse est illisible. Rien n'est jamais cliqué à sa place : la sonde ne fait que LIRE la page.

/// <summary>Ce que la sonde voit de la page : combien de messages, le texte de la réponse en cours, et ce qui attend l'élève.</summary>
public sealed record SitePageState(bool Composer, int Users, int Assistants, string Reply, bool Busy, bool Permission, bool Login)
{
    public static SitePageState? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            bool Flag(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
            int Count(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
            var reply = r.TryGetProperty("reply", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
            return new SitePageState(Flag("composer"), Count("users"), Count("assistants"), reply.Length <= SiteProbe.MaxReplyChars ? reply : reply[..SiteProbe.MaxReplyChars], Flag("busy"), Flag("permission"), Flag("login"));
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Pourquoi la fenêtre du site doit se montrer.</summary>
public enum SiteNeed { Permission, SignIn, Unreadable }

/// <summary>La fin d'un suivi : la réponse lue, ou la raison pour laquelle l'élève doit la chercher dans la fenêtre.</summary>
public sealed record SiteAnswer(string? Reply, SiteNeed? Problem);

/// <summary>Ce que le suivi demande à la fenêtre : montrer (avec la raison) ou recacher.</summary>
public interface ISiteStage
{
    void Reveal(SiteNeed why);
    /// <summary>L'élève n'a plus rien à faire : la fenêtre repart hors de l'écran (sauf s'il l'a ouverte lui-même).</summary>
    void Conceal();
}

/// <summary>
/// Suit une demande déposée sur le site. <c>wantReply</c> : on attend le texte de la réponse (conversation) ; sinon le résultat arrive par le pont
/// (plan, relecture) et le suivi ne sert qu'à montrer la fenêtre quand l'élève doit agir, jusqu'à son annulation.
/// </summary>
public static class SiteFollower
{
    public static readonly TimeSpan Every = TimeSpan.FromMilliseconds(700);
    /// <summary>La réponse est finie quand le site ne travaille plus et que le texte n'a pas bougé depuis ce délai.</summary>
    public static readonly TimeSpan Stable = TimeSpan.FromSeconds(3.5);
    /// <summary>Sans zone de saisie et sans message parti au bout de ce délai : l'élève doit se connecter (ou passer une vérification).</summary>
    public static readonly TimeSpan SignInAfter = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan UnreadableAfter = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(6);

    public static async Task<SiteAnswer> RunAsync(Func<CancellationToken, Task<SitePageState?>> probe, SitePageState before, bool wantReply, ISiteStage stage,
        Func<TimeSpan> elapsed, Func<TimeSpan, CancellationToken, Task> delay, CancellationToken ct)
    {
        SiteNeed? shown = null;
        var text = "";
        var changedAt = TimeSpan.Zero;
        var waiting = TimeSpan.Zero; // le temps passé à attendre l'ÉLÈVE ne compte pas dans les délais
        var last = elapsed();
        void Show(SiteNeed why)
        {
            if (shown == why) return;
            shown = why;
            stage.Reveal(why);
        }
        try
        {
            while (true)
            {
                await delay(Every, ct).ConfigureAwait(false);
                var now = elapsed();
                if (shown is SiteNeed.Permission or SiteNeed.SignIn) waiting += now - last;
                last = now;
                var spent = now - waiting;
                var page = await probe(ct).ConfigureAwait(false);
                if (page is null)
                {
                    if (wantReply && spent >= GiveUpAfter) return Unreadable();
                    continue;
                }
                if (page.Permission) { Show(SiteNeed.Permission); continue; }
                var sent = page.Users > before.Users || page.Assistants > before.Assistants;
                if (page.Login || (!sent && !page.Composer && spent >= SignInAfter)) { Show(SiteNeed.SignIn); continue; }
                if (shown is not null)
                {
                    shown = null;
                    stage.Conceal();
                }
                if (!wantReply) continue;
                if (page.Reply != text)
                {
                    text = page.Reply;
                    changedAt = now;
                }
                if (text.Length > 0 && !page.Busy && now - changedAt >= Stable) return new SiteAnswer(text, null);
                if (text.Length == 0 && !page.Busy && spent >= UnreadableAfter) return Unreadable();
                if (spent >= GiveUpAfter) return Unreadable();
            }
        }
        catch (OperationCanceledException)
        {
            if (shown is not null) stage.Conceal();
            throw;
        }
        SiteAnswer Unreadable()
        {
            Show(SiteNeed.Unreadable);
            return new SiteAnswer(null, SiteNeed.Unreadable);
        }
    }
}

/// <summary>La sonde injectée dans la page du site : lecture seule (aucun clic, aucune saisie).</summary>
public static class SiteProbe
{
    public const int MaxReplyChars = 20_000;

    /// <param name="skip">Les messages de l'assistant déjà là avant la demande : seule la suite est lue.</param>
    public static string Script(int skip) => Source.Replace("__SKIP__", Math.Max(0, skip).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private const string Source = """
        (function () {
          function all(selector) { return Array.prototype.slice.call(document.querySelectorAll(selector)); }
          // Seulement les plus englobants : un message ne compte qu'une fois.
          function outer(list) { return list.filter(function (n) { return !list.some(function (o) { return o !== n && o.contains(n); }); }); }
          function messages(selectors) { for (var i = 0; i < selectors.length; i++) { var found = all(selectors[i]); if (found.length) return outer(found); } return []; }
          // ChatGPT d'abord, puis Claude.
          var assistants = messages(['[data-message-author-role="assistant"]', '.font-claude-response', '.font-claude-message']);
          var users = messages(['[data-message-author-role="user"]', '[data-testid="user-message"]']);
          function visible(n) { return !!(n && n.offsetParent !== null); }
          function label(n) { return String(n.innerText || n.textContent || '').replace(/\s+/g, ' ').trim(); }
          var busy = !!document.querySelector('button[data-testid="stop-button"], [data-is-streaming="true"]') ||
            all('button[aria-label]').some(function (b) { return visible(b) && /^(stop|arrêter|interrompre)/i.test(b.getAttribute('aria-label')); });
          // Une demande d'autorisation : un bouton pour accepter ET un bouton pour refuser dans la même boîte.
          var allow = /^(autoriser une fois|autoriser|toujours autoriser|allow once|allow|always allow|confirmer|confirm)$/i;
          var deny = /^(refuser|deny|decline|annuler|cancel)$/i;
          var buttons = all('button, [role="button"]').filter(visible);
          var permission = buttons.some(function (b) {
            if (!allow.test(label(b))) return false;
            for (var n = b.parentElement, depth = 0; n && depth < 6; depth++, n = n.parentElement) {
              if (buttons.some(function (x) { return x !== b && n.contains(x) && deny.test(label(x)); })) return true;
            }
            return false;
          });
          var composer = !!document.querySelector('#prompt-textarea, div[contenteditable="true"]');
          var login = /^(auth|accounts|login)\./i.test(location.hostname) || /^\/(auth|login|signin)/i.test(location.pathname);
          // La réponse en Markdown (la page de Jacob n'accepte aucun HTML) ; les formules reprennent leur source LaTeX.
          function inside(node) { var out = ''; for (var c = node.firstChild; c; c = c.nextSibling) out += md(c); return out; }
          function md(node) {
            if (node.nodeType === 3) return node.nodeValue;
            if (node.nodeType !== 1) return '';
            var tag = node.tagName, cls = node.classList;
            if (cls.contains('katex-display') || cls.contains('katex')) {
              var tex = node.querySelector('annotation[encoding="application/x-tex"]');
              if (tex) return cls.contains('katex-display') ? '\n\n$$' + tex.textContent + '$$\n\n' : '$' + tex.textContent + '$';
            }
            if (/^(BUTTON|SVG|STYLE|SCRIPT|NOSCRIPT)$/i.test(tag) || cls.contains('sr-only')) return '';
            if (/^H[1-6]$/.test(tag)) return '\n\n### ' + inside(node).trim() + '\n\n';
            if (tag === 'P') return '\n\n' + inside(node) + '\n\n';
            if (tag === 'BR') return '\n';
            if (tag === 'STRONG' || tag === 'B') return '**' + inside(node) + '**';
            if (tag === 'EM' || tag === 'I') return '*' + inside(node) + '*';
            if (tag === 'PRE') { var code = node.querySelector('code') || node; return '\n\n```\n' + String(code.textContent).replace(/\n$/, '') + '\n```\n\n'; }
            if (tag === 'CODE') return '`' + node.textContent + '`';
            if (tag === 'A') { var href = node.getAttribute('href') || ''; return /^https?:\/\//i.test(href) ? '[' + inside(node) + '](' + href + ')' : inside(node); }
            if (tag === 'UL' || tag === 'OL') {
              var items = Array.prototype.filter.call(node.children, function (li) { return li.tagName === 'LI'; });
              return '\n\n' + items.map(function (li, i) { return (tag === 'OL' ? (i + 1) + '. ' : '- ') + inside(li).trim().replace(/\n{2,}/g, '\n').replace(/\n/g, '\n   '); }).join('\n') + '\n\n';
            }
            if (tag === 'TABLE') {
              var rows = Array.prototype.map.call(node.querySelectorAll('tr'), function (tr) { return '| ' + Array.prototype.map.call(tr.children, function (cell) { return inside(cell).trim().replace(/\|/g, '\\|').replace(/\n+/g, ' '); }).join(' | ') + ' |'; });
              if (rows.length) rows.splice(1, 0, '|' + new Array(node.querySelector('tr').children.length + 1).join(' --- |'));
              return '\n\n' + rows.join('\n') + '\n\n';
            }
            return inside(node) + (tag === 'DIV' || tag === 'LI' ? '\n' : '');
          }
          var reply = assistants.slice(__SKIP__).map(md).join('\n\n').replace(/[ \t]+\n/g, '\n').replace(/\n{3,}/g, '\n\n').trim();
          return { composer: composer, users: users.length, assistants: assistants.length, reply: reply.slice(0, 20000), busy: busy, permission: permission, login: login };
        })()
        """;
}
