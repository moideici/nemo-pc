# nemo-pc

App Windows de révision espacée : elle lit ton **planning** sur le serveur
[nemo-https](../nemo-https) (emploi du temps EcoleDirecte − tes plages indisponibles → créneaux de révision), et
**à l'heure d'une session, elle verrouille le PC** sur la page de révision — façon contrôle parental — jusqu'à ce que
tu aies fini la session (ou que le créneau se termine).

Les exercices sont exactement ceux du téléphone : l'app affiche les pages web de nemo dans WebView2. Le « cœur
natif » (planificateur, verrou, démarrage auto) est en C#.

## Comment ça marche

```
nemo-https (serveur)             nemo-pc (ce PC)
  /api/plan  ───────────────►  planning (cache disque, hors ligne 24 h)
  /api/plan/start ◄──────────  à l'heure d'une session : "prépare-moi 30 min"
                                 └► notions dues (Leitner) ou parcours généré
                               verrou plein écran → page de la session (WebView2)
  /api/exercise/:id/result ◄── la page envoie le résultat ─► pont WebView2 ─► déverrouillage
```

- **Prévenu 2 min avant** (notification de la barre des tâches), puis verrou plein écran sur **tous** les écrans.
- **Déverrouillage** : dès que la session est **terminée**, ou à l'**heure de fin du créneau**. Arrêter en cours de route
  (« Terminer maintenant ») ne déverrouille pas : un bouton « Nouvelle série » relance de quoi réviser.
- **Icône de la barre des tâches** : prochaine session, état de la connexion, « Réviser maintenant (sans verrou) »,
  ouvrir le planning, paramètres, démarrage avec Windows.

## Garde-fous (pour ne jamais t'enfermer)

Ils sont dans le cœur testé (`NemoPc.Core`) :

- **Jamais de verrou sans planning fiable** : si le serveur dit `reliable:false` (EcoleDirecte injoignable, emploi du
  temps de plus de 48 h) ou si le planning en cache a plus de 24 h → aucun verrou.
- **Plafond dur** : le verrou ne dépasse jamais l'heure de fin du créneau, ni 95 min quoi que dise le serveur.
- **Jamais de verrou sans page à afficher** : si la page de révision reste inaccessible (serveur en panne, hors ligne,
  WebView2 qui ne démarre pas en 20 s), le PC est libéré.
- Une session **déjà traitée** ne reverrouille pas (même après un redémarrage de l'app) ; un créneau presque fini
  (moins de 5 min) n'est pas rattrapé au réveil du PC.
- Si la préparation d'une session échoue 3 fois, elle est abandonnée **sans verrou**.

## Limites (à connaître)

C'est un **verrou à friction**, pas une prison : il maintient la fenêtre au premier plan sur chaque écran, mais
Ctrl+Alt+Suppr, le Gestionnaire des tâches et le mode sans échec restent possibles sur un compte administrateur.
Le vrai rempart serait un compte Windows standard dont quelqu'un d'autre détient le mot de passe administrateur.
Blocage des touches Win/Alt+Tab et relance automatique si l'app est tuée : phase suivante.

## Installer

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

Compile dans `%LOCALAPPDATA%\Programs\NemoPc` (dossier stable, pour le démarrage automatique) et lance l'app. Au premier
démarrage, elle demande l'adresse du serveur et **ton jeton** (celui d'un profil de nemo ; il doit avoir accès
EcoleDirecte pour que les cours soient pris en compte), puis active le démarrage avec Windows (décochable dans le
menu). Le jeton est chiffré sur le disque avec DPAPI (compte Windows). Prérequis : Windows 11 (WebView2 inclus) et le
runtime .NET 9 Desktop.

Fichiers de l'app : `%LOCALAPPDATA%\NemoPc` (`config.json`, `state.json`, `plan-cache.json`, `nemo-pc.log`).

## Développement

```powershell
dotnet test                       # 54 tests du cœur (planificateur, machine d'état du verrou, client API, stockage)
dotnet run --project src\NemoPc   # lance l'app (icône dans la barre des tâches)
```

Options de test (ne servent qu'au développement) :

| Option | Effet |
|---|---|
| `--dev` | Esc ×3 déverrouille |
| `--test-lock N --test-url URL` | verrouille N secondes sur une page, sans serveur ni planning |
| `--self-complete MS` | après MS ms, la page poste elle-même un résultat « terminé » (teste le déverrouillage de bout en bout) |

`NEMO_PC_DATA` redirige le dossier de données ; `NEMO_PC_URL` / `NEMO_PC_TOKEN` fournissent la configuration sans
passer par la fenêtre de paramètres.

## Structure

- `src/NemoPc.Core` — logique pure, sans interface : `SessionScheduler` (quand prévenir / verrouiller),
  `LockSession` (comment le verrou se termine), `NemoApiClient`, stockage (état, configuration chiffrée, cache du planning).
- `src/NemoPc` — WPF + WebView2 : fenêtres du verrou, icône de la barre des tâches, paramètres, orchestration.
- `tests/NemoPc.Tests` — xUnit sur le cœur.
