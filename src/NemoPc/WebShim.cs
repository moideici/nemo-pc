namespace NemoPc;

/// <summary>
/// Le même « pont » que l'app Android (NemoAndroidBridge) : les pages de nemo appellent
/// window.NemoAndroid.onResultPosted() quand une session est TERMINÉE (voir nemoNotifyAndroid, shared.js).
/// Ce script, injecté avant chaque page, le fournit et le relie à l'app via WebView2. Il observe aussi l'envoi du
/// résultat pour savoir si l'élève a VRAIMENT fini (completed) ou arrêté en cours de route (« Terminer maintenant »).
///
/// Second canal, propre à l'app PC : window.NemoAndroid.onNemoEvent(json), que les pages n'appellent QUE si la méthode
/// existe (l'app Android ne la connaît pas). Il remonte trois choses, toutes liées à la robustesse hors ligne :
///   - localResult  : la session est finie LOCALEMENT (résultat enregistré dans la file d'envoi de la page), avant
///                    même que le serveur l'ait reçu — sans ça, une coupure réseau au dernier écran garderait le PC
///                    verrouillé jusqu'à l'heure de fin ;
///   - offlineReady : le service worker a téléchargé TOUTES les étapes du parcours (une coupure ne peut plus le casser) ;
///   - outbox       : nombre de résultats encore en attente d'envoi.
/// Et, pour le logo et le bandeau natifs (envoyés par public/static/logofx.js de nemo-https) : answer (juste/faux,
/// série — la vraie, gardée entre les étapes, envoyée par game/combo.js), transition (question suivante), stage (matière,
/// ce qu'on va voir, annonce ou non, gameBar : la page a son propre bandeau de jeu), sessionEnd.
///
/// Troisième méthode, backToClaude() : la page de résultats l'appelle depuis son bouton « Retour à Claude » (le bouton
/// n'apparaît que si la méthode existe) — la page de résultats reste affichée tant que l'élève ne l'a pas cliqué.
/// </summary>
internal static class WebShim
{
    public const string Script = """
    (function () {
      if (window.__nemoPcShim) return;
      window.__nemoPcShim = true;
      var lastCompleted = null;
      function post(obj) { try { window.chrome.webview.postMessage(JSON.stringify(obj)); } catch (e) {} }
      var origFetch = window.fetch;
      window.fetch = function (input, init) {
        var url = typeof input === 'string' ? input : ((input && input.url) || '');
        var promise = origFetch.apply(this, arguments);
        if (/\/api\/exercise\/[0-9a-f]{16}\/result/.test(url) && init && init.method === 'POST') {
          var completed = null;
          if (/[?&]finish=1/.test(url)) completed = false;
          else if (typeof init.body === 'string') {
            try { var body = JSON.parse(init.body); if (typeof body.completed === 'boolean') completed = body.completed; } catch (e) {}
          }
          promise.then(function (res) { if (res && res.ok) lastCompleted = completed; }, function () {});
        }
        return promise;
      };
      window.NemoAndroid = {
        onResultPosted: function () { post({ type: 'resultPosted', completed: lastCompleted }); },
        backToClaude: function () { post({ type: 'backToClaude' }); },
        onNemoEvent: function (json) {
          try {
            var event = JSON.parse(json);
            if (event && typeof event.type === 'string') post(event);
          } catch (e) {}
        }
      };
    })();
    """;
}
