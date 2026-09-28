# nemo-pc

App Windows de révision espacée : elle lit ton **planning** sur le serveur
[nemo-https](../nemo-https) (emploi du temps EcoleDirecte − tes plages indisponibles → créneaux de révision), et
**à l'heure d'une session, elle verrouille le PC** — façon contrôle parental — jusqu'à ce que tu aies fini la
session (ou que le créneau se termine).

La session elle-même est construite par **Claude** (via le connecteur MCP `nemo`), pas générée à froid : le verrou
s'ouvre sur une conversation Claude en plein écran (dans le même WebView2), avec un prompt pré-rempli — tu peux
ajouter des précisions puis valider. Une fois que Claude a publié un exercice/parcours, l'app bascule automatiquement
dessus (toujours verrouillé). Les exercices sont exactement ceux du téléphone. Le « cœur natif » (planificateur,
verrou, démarrage auto) est en C#.

## Comment ça marche

```
nemo-https (serveur)                      nemo-pc (ce PC)
  /api/plan  ────────────────────────►  planning (cache disque, hors ligne 24 h)
                                        à l'heure d'une session :
                                        verrou plein écran → claude.ai/new (prompt pré-rempli)
                                        toi + Claude (MCP nemo) construisez la session
  /api/exercises/recent?since= ◄──────  poll jusqu'à ce que Claude ait publié quelque chose
                                        bascule → page de l'exercice (toujours verrouillé)
  /api/exercise/:id/result ◄──────────  la page envoie le résultat ─► déverrouillage
```

- **Prévenu 2 min avant** (notification de la barre des tâches), puis verrou plein écran sur **tous** les écrans.
- **Fin de session** : un vrai choix (non bloquant) — **Réitérer** (Claude repart de zéro sur une nouvelle session)
  ou **Terminer la révision** (déverrouille). Arrêter en cours de route (« Terminer maintenant ») ne déverrouille
  pas tant que la session n'est pas allée à son terme une première fois : un bouton « Nouvelle série » relance la
  construction avec Claude.
- **PC réveillé pendant un créneau** (mise en veille, ou l'app vient de démarrer) : jamais de verrou surprise — une
  notification « Reprendre » ; le verrou ne se déclenche que si tu cliques dessus. Interrompu en cours de route
  (session déjà construite) : reprise sur le même exercice si le créneau est toujours d'actualité, sinon (heure
  neutre) une fenêtre propose de reprendre ou de repartir de zéro ; un nouveau créneau actif abandonne l'ancien sans
  rien demander.
- **Icône de la barre des tâches** : prochaine session, état de la connexion, « Réviser maintenant (sans verrou) »,
  ouvrir le planning, **« Se connecter à Claude… »** (une fois, voir Installer), paramètres, démarrage avec Windows.

## Garde-fous (pour ne jamais t'enfermer)

Ils sont dans le cœur testé (`NemoPc.Core`) :

- **Jamais de verrou sans planning fiable** : si le serveur dit `reliable:false` (EcoleDirecte injoignable, emploi du
  temps de plus de 48 h) ou si le planning en cache a plus de 24 h → aucun verrou.
- **Plafond dur** : le verrou ne dépasse jamais l'heure de fin du créneau, ni 95 min quoi que dise le serveur.
- **Jamais de verrou sans page à afficher** : si la page de révision reste inaccessible (serveur en panne, hors ligne,
  WebView2 qui ne démarre pas en 20 s), le PC est libéré.
- **Une coupure en pleine session ne la fait plus perdre** : la page pré-charge *toutes* les étapes du parcours
  (service worker de nemo-https) et l'annonce à l'app (`offlineReady`). Tant que c'est le cas, une page injoignable
  ne libère JAMAIS le PC : on réessaie toutes les 5 s (« Connexion perdue — nouvelle tentative… ») jusqu'au retour du
  réseau ou à l'heure de fin. Sans pré-chargement confirmé, 3 minutes de grâce avant de renoncer (avant : 8 secondes,
  et la session était perdue — constaté le 28/09).
- **Fin de session hors ligne** : le résultat est enregistré dans la file d'envoi de la page et signalé à l'app tout de
  suite (`localResult`) ; le PC se libère dès que le serveur confirme, ou au bout de 45 s au plus si le réseau ne
  revient pas (le résultat part alors à la prochaine ouverture d'une page nemo). Un arrêt volontaire
  (« Terminer maintenant ») ne libère jamais rien, hors ligne comme en ligne.
- **À la fin d'une session menée jusqu'au bout, Claude s'ouvre** : la conversation qui a construit la session si elle est
  connue (c'est là que Claude reçoit le résultat et débriefe), sinon une nouvelle conversation, dans une fenêtre
  ordinaire (même profil WebView2 que le verrou, donc déjà connectée). Jamais quand le créneau se termine simplement
  ou que la page était inaccessible.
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

**Avant la première session verrouillée**, deux choses à faire une fois (menu de la barre des tâches, « Se
connecter à Claude… ») :
1. Te connecter à claude.ai dans la fenêtre qui s'ouvre — la session est conservée ensuite (même profil WebView2
   que le verrou).
2. Si ce n'est pas déjà fait sur ce compte claude.ai, ajouter le connecteur MCP `nemo` (Réglages → Connecteurs) :
   les instructions prêtes à l'emploi sont sur `<serveur>/agent-setup/prompt.md?key=<ton jeton>`.

Sans ça, le verrou s'ouvre quand même sur claude.ai, mais Claude ne peut pas construire de session (pas connecté,
ou pas d'accès à tes données).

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
