namespace NemoPc;

/// <summary>
/// Le même « pont » que l'app Android (NemoAndroidBridge) : les pages de nemo appellent
/// window.NemoAndroid.onResultPosted() quand une session est TERMINÉE (voir nemoNotifyAndroid, shared.js).
/// Ce script, injecté avant chaque page, le fournit et le relie à l'app via WebView2. Il observe aussi l'envoi du
/// résultat pour savoir si l'élève a VRAIMENT fini (completed) ou arrêté en cours de route (« Terminer maintenant »).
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
      window.NemoAndroid = { onResultPosted: function () { post({ type: 'resultPosted', completed: lastCompleted }); } };
    })();
    """;
}
