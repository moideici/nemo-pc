using System.Text.Encodings.Web;
using System.Text.Json;

namespace NemoPc;

/// <summary>Pourquoi on (re)construit une session avec Claude — détermine le texte du prompt pré-rempli.</summary>
internal enum BuildReason
{
    /// <summary>Créneau programmé (verrou) : session complète en 5 parties.</summary>
    Scheduled,
    /// <summary>« Réviser maintenant » → « Session complète » : même structure que Scheduled, sans verrou.</summary>
    FreeNormal,
    /// <summary>Arrêt anticipé pendant un verrou → « Nouvelle série ».</summary>
    EarlyStopRestart,
    /// <summary>Session finie pendant un verrou → « Réitérer ».</summary>
    CompletionRestart,
    /// <summary>« Réviser maintenant » → « Revoir aujourd'hui ».</summary>
    ReviewToday,
    /// <summary>« Réviser maintenant » → « Approfondir ».</summary>
    DeepDive
}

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

    private const string PublishSession = "Utilise le MCP nemo (suggest_focus, l'agenda, les devoirs...) pour construire tout ça, puis publish_session en UN SEUL appel (pas une proposition à valider) dès que c'est prêt.";
    private const string PublishSimple = "Utilise le MCP nemo, puis publish_exercise ou publish_session en UN SEUL appel dès que c'est prêt.";

    /// <summary>
    /// Deux erreurs de contenu constatées en usage réel : (1) un exercice de maths qui reprend tel quel l'exemple
    /// chiffré du cours n'entraîne rien, juste du recopiage ; (2) une frise chronologique qui ne garde qu'un
    /// sous-ensemble de dates choisi arbitrairement laisse des dates à apprendre hors de la révision.
    /// </summary>
    private const string QualityNotes =
        "Attention qualité : pour les maths (et toute matière à valeurs numériques), ne réutilise JAMAIS les " +
        "nombres de l'exemple du cours — génère de vraies valeurs différentes (suggest_variation si besoin), " +
        "sinon ce n'est pas un entraînement. Pour une frise chronologique (date-timeline), inclus TOUTES les " +
        "dates que le cours indique comme à connaître, pas un sous-ensemble choisi arbitrairement.";

    private const string TrailingBlank = "\n\nPrécisions éventuelles : ";

    public static string BuildPromptText(BuildReason reason, int minutes, DateTimeOffset endsAt) => reason switch
    {
        BuildReason.Scheduled =>
            $"C'est l'heure de ma session de révision programmée (~{minutes} min, jusqu'à {endsAt.ToLocalTime():HH:mm}).\n\n{FiveParts}\n\n{PublishSession}\n\n{QualityNotes}{TrailingBlank}",

        BuildReason.FreeNormal =>
            $"Je veux faire une session de révision complète (~{minutes} min).\n\n{FiveParts}\n\n{PublishSession}\n\n{QualityNotes}{TrailingBlank}",

        BuildReason.EarlyStopRestart =>
            "J'ai arrêté la série en cours avant la fin. Prépare-moi quelque chose de plus facile/accessible pour la suite.\n\n" +
            PublishSimple + "\n\n" + QualityNotes + "\n\nCe qui n'allait pas (si je veux préciser) : ",

        BuildReason.CompletionRestart =>
            "J'ai terminé la session, je veux continuer. Cette fois va plus loin : plus approfondi, des exemples plus variés, " +
            "et concentre-toi sur ce que j'ai raté ou eu du mal.\n\n" + PublishSimple + "\n\n" + QualityNotes + TrailingBlank,

        BuildReason.ReviewToday =>
            "Je veux juste revoir ce qu'on a fait aujourd'hui. Une révision synthétique par matière vue aujourd'hui, " +
            "focus sur les notions du jour, rien de plus.\n\n" + PublishSimple + "\n\n" + QualityNotes + TrailingBlank,

        BuildReason.DeepDive =>
            "Je veux approfondir.\n\n" +
            "Pour chaque matière, dans cet ordre, une matière ENTIÈRE avant de passer à la suivante (jamais réveil M1 puis réveil M2...) :\n" +
            "1. Réveil neurone (rapide)\n" +
            "2. Une leçon sur ce que je ne maîtrise pas (lis mes cours, complète par une vraie recherche d'approfondissement — dans les leçons ou sur internet)\n" +
            "3. Des flashcards\n" +
            "4. Un QCM (blind ou pas, à toi de juger)\n\n" +
            "Utilise le MCP nemo, puis publish_session en UN SEUL appel dès que c'est prêt (toutes les étapes dans une seule session, dans l'ordre).\n\n" +
            QualityNotes + "\n\n" +
            "Matière(s)/points si j'ai une préférence (sinon tu proposes toi-même à partir de mes lacunes récentes) : ",

        _ => throw new ArgumentOutOfRangeException(nameof(reason))
    };

    /// <summary>
    /// Insère <paramref name="text"/> dans l'éditeur de message de la page (boucle courte : l'éditeur n'existe pas
    /// encore juste après la navigation). `execCommand('insertText', ...)` plutôt qu'un `textContent =` direct :
    /// c'est ce que l'éditeur (React) observe réellement comme une vraie saisie clavier — et ça place le curseur à
    /// la fin du texte inséré (voir la ligne « Précisions » en fin de chaque prompt ci-dessus).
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
