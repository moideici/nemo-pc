using System.Text.Encodings.Web;
using System.Text.Json;
using NemoPc.Core.Models;

namespace NemoPc;

/// <summary>
/// Le prompt pré-rempli dans Claude (claude.ai) au début de la phase de construction d'une session, et le script
/// qui l'insère dans l'éditeur de la page. Regroupés ici (comme <see cref="WebShim"/> pour le pont JS) pour rester
/// faciles à retoucher sans replonger dans l'orchestration du verrou.
/// </summary>
internal static class ClaudeBuildPrompt
{
    public static string BuildPromptText(PlanSession session)
    {
        var minutes = session.Minutes > 0 ? session.Minutes : 30;
        return $"C'est l'heure de ma session de révision (~{minutes} min, jusqu'à {session.EndsAt.ToLocalTime():HH:mm}). "
            + "Utilise le MCP nemo : suggest_focus() pour cibler l'effort, un QCM facile en échauffement, puis "
            + "publish_exercise ou publish_session pour la suite (enchaîne plusieurs étapes avec publish_session si "
            + "besoin). Termine par UN SEUL publish (pas une proposition à valider) dès que c'est prêt.";
    }

    /// <summary>
    /// Insère <paramref name="text"/> dans l'éditeur de message de la page (boucle courte : l'éditeur n'existe pas
    /// encore juste après la navigation). `execCommand('insertText', ...)` plutôt qu'un `textContent =` direct :
    /// c'est ce que l'éditeur (React) observe réellement comme une vraie saisie clavier.
    /// Best-effort : si l'éditeur n'apparaît jamais (page changée, pas connecté...), échoue silencieusement —
    /// l'utilisateur tape alors lui-même, ce n'est jamais bloquant.
    /// </summary>
    public static string FillComposerScript(string text)
    {
        var json = JsonSerializer.Serialize(text, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return $$"""
        (function () {
            var text = {{json}};
            var tries = 0;
            var timer = setInterval(function () {
                tries++;
                var el = document.querySelector('div[contenteditable="true"]');
                if (el) {
                    clearInterval(timer);
                    el.focus();
                    document.execCommand('insertText', false, text);
                } else if (tries > 40) {
                    clearInterval(timer);
                }
            }, 250);
        })();
        """;
    }
}
