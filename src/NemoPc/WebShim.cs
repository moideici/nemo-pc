namespace NemoPc;

/// <summary>
/// Le même « pont » que l'app Android (NemoAndroidBridge) : les pages de nemo appellent
/// window.NemoAndroid.onResultPostedFor(exerciseId) (ou onResultPosted() pour une vieille page) quand une session est TERMINÉE (voir
/// nemoNotifyAndroid, shared.js). Ce script, injecté avant chaque page, le fournit et le relie à l'app via WebView2. Il ne lit plus le
/// corps posté : seul « Arrêter ici » (?finish=1) est repéré ; la fin elle-même est confirmée par le serveur (LockController).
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
/// pageLock : le lecteur de séance affiche déjà le temps restant (la barre native retire sa pastille).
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
      // Dernier envoi de résultat vu : seul « Arrêter ici » (?finish=1) dit quelque chose (completed:false) ; le corps posté par la page
      // n'est plus lu — la fin d'une séance, c'est le SERVEUR qui la confirme (GET /api/session/:id/status, voir LockController).
      var lastStop = {};
      function post(obj) { try { window.chrome.webview.postMessage(JSON.stringify(obj)); } catch (e) {} }
      var origFetch = window.fetch;
      window.fetch = function (input, init) {
        var url = typeof input === 'string' ? input : ((input && input.url) || '');
        var promise = origFetch.apply(this, arguments);
        var m = /\/api\/exercise\/([0-9a-f]{16})\/result/.exec(url);
        if (m && init && init.method === 'POST') {
          var stop = /[?&]finish=1/.test(url);
          promise.then(function (res) { if (res && res.ok) lastStop[m[1]] = stop; }, function () {});
        }
        return promise;
      };
      function pageExercise() { var m = /\/(?:exercise|fiche)\/([0-9a-f]{16})/.exec(location.pathname); return m ? m[1] : null; }
      // Double écran : la page se range selon `state` ({role: all|work|docs|aside, available}) et se parle
      // avec l'autre fenêtre via l'app (send/receive, bornés côté app). Sans l'app PC, ce stub n'existe pas : la page reste
      // en mode « tout dans la page » (onglets Documents / Travail).
      var dualState = function () { return window.__nemoDualInit || { role: 'all', available: false }; };
      window.nemoDual = {
        _l: [], _r: [],
        get state() { return dualState(); },
        set: function (s) { window.__nemoDualInit = s; this._l.forEach(function (f) { try { f(s); } catch (e) {} }); },
        receive: function (m) { this._r.forEach(function (f) { try { f(m); } catch (e) {} }); },
        onSet: function (f) { this._l.push(f); try { f(dualState()); } catch (e) {} },
        onReceive: function (f) { this._r.push(f); },
        send: function (data) { post({ type: 'dualSync', data: data }); },
        merge: function () { post({ type: 'dualMerge' }); },
        workspace: function (kind) { post({ type: 'workspace', kind: kind === 'problem' ? 'problem' : 'single' }); }
      };
      // Le lecteur de séance de nemo-https monte lui-même son temps restant et son bandeau de verrou (.session-lock) quand l'app lui
      // donne window.NEMO_LOCK : on le dit à l'app, qui retire alors sa pastille de compte à rebours (pas de double affichage).
      // Contrat : la page signe en montrant un élément .session-lock du lecteur de séance (jauge de sortie, #session-exit) ou tout
      // élément [data-nemo-lock] (autre gabarit qui affiche le temps restant), VISIBLE ; sinon (page qui ne charge pas, hors ligne,
      // erreur, jauge masquée faute d'heure de fin) l'app garde sa barre complète avec le temps restant. Revu toutes les 5 s.
      // Seuls les éléments DU LECTEUR comptent (critique sécurité tour 2) : la jauge #session-exit du lecteur de séance, la pastille
      // #pb-pill du lecteur de problèmes ; un [data-nemo-lock] glissé dans le CONTENU d'un exercice ne masque plus la barre native.
      var lockShown = null;
      function readerLock() {
        var ids = ['session-exit', 'pb-pill'];
        for (var i = 0; i < ids.length; i++) {
          var el = document.getElementById(ids[i]);
          if (!el) continue;
          if (ids[i] === 'session-exit' && !(el.classList.contains('session-lock') && el.closest('#nemo-session'))) continue;
          if (ids[i] === 'pb-pill' && !el.hasAttribute('data-nemo-lock')) continue;
          if (document.querySelectorAll('#' + ids[i]).length !== 1) continue; // un doublon d'identifiant venu du contenu : on ne croit personne
          return el;
        }
        return null;
      }
      function probeLock() {
        var el = readerLock();
        var handled = !!el && !el.hidden && !(el.closest && el.closest('[hidden]'));
        if (handled !== lockShown) { lockShown = handled; post({ type: 'pageLock', handled: handled }); }
      }
      setInterval(probeLock, 5000);
      document.addEventListener('DOMContentLoaded', probeLock);
      window.addEventListener('load', probeLock);
      document.addEventListener('nemo:lock', probeLock);
      setTimeout(probeLock, 800);
      setTimeout(probeLock, 3000);
      window.NemoAndroid = {
        // Ancienne page (sans identifiant) : l'exercice affiché. L'app ignore un exercice qui n'est pas celui qu'elle montre.
        onResultPosted: function () { var id = pageExercise(); post({ type: 'resultPosted', exerciseId: id, completed: id && lastStop[id] ? false : null }); },
        onResultPostedFor: function (id) {
          var clean = typeof id === 'string' && /^[0-9a-f]{16}$/.test(id) ? id : null;
          post({ type: 'resultPosted', exerciseId: clean, completed: clean && lastStop[clean] ? false : null });
        },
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
