# nemo-pc

Dernière mise à jour: 21/12/2026 (séance sans verrou par défaut, Jacob en cinq étapes, NVIDIA, suivi des générations et des sources)

## Sommaire

- [Règle de session (décembre 2026)](#règle-de-session-décembre-2026)
- [Écosystème Nemo](#écosystème-nemo)
- [Comment ça marche](#comment-ça-marche)
- [IA native et Phiby](#ia-native-et-phiby-21102026)
  - [Comptes multiples, migration, interface et animations](#comptes-multiples-migration-interface-et-animations-22102026)
  - [Phiby : contexte, tests et actions](#phiby--contexte-tests-et-actions)
  - [Phiby : visionneuse web et formats](#phiby--visionneuse-web-et-formats-16112026)
- [Jacob, le mode Devoirs (25/11/2026)](#jacob-le-mode-devoirs-25112026)
- [Une session par créneau, entre appareils](#une-session-par-créneau-entre-appareils)
- [Génération en arrière-plan (24/11/2026)](#génération-en-arrière-plan-24112026)
- [Garde-fous](#garde-fous-pour-ne-jamais-tenfermer)
- [Démarrage depuis le planning](#démarrage-depuis-le-planning)
- [Autorisations automatiques limitées au connecteur Nemo](#autorisations-automatiques-limitées-au-connecteur-nemo-16112026)
- [Concentration et blocage des sites](#concentration-et-blocage-des-sites)
- [Limites](#limites-à-connaître)
- [Sécurité du PC](#sécurité-du-pc-15112026)
  - [Verrou inviolable (revue du 16/11/2026)](#verrou-inviolable-revue-sécurité-du-16112026)
  - [Première fenêtre UAC : seulement après une installation officielle](#première-fenêtre-uac--seulement-après-une-installation-officielle)
- [Installer et mettre à jour](#installer)
- [Développement](#développement)
- [Structure](#structure)
- [Logo et bandeau vivants](#logo-et-bandeau-vivants)
- [Charte graphique](#charte-graphique)

App Windows de révision espacée : elle lit ton **planning** sur le serveur
[nemo-https](https://github.com/moideici/nemo-https) (emploi du temps EcoleDirecte − tes plages indisponibles → créneaux de révision), et
**à l'heure d'une session, elle t'ouvre ta séance** — et, si tu l'as choisi sur ce PC, elle **verrouille le PC** (façon contrôle parental)
jusqu'à ce que tu aies fini la session (ou que le créneau se termine). Le verrou est **facultatif et éteint par défaut** : voir [Règle de session](#règle-de-session-décembre-2026).

La session elle-même est construite avec les outils MCP Nemo, **par l'IA connectée à l'app** (OpenAI, Claude par clé d'API, Gemini ou NVIDIA, configurés dans
**Réglages → IA et comptes**) : depuis le 24/11/2026 c'est le chemin **par défaut** pour tout, sans page à l'écran. Le site de Claude ou de ChatGPT, piloté dans WebView2,
n'est plus que le **dernier repli** (si aucune IA n'est connectée, ou si toutes ont échoué) — voir [Génération en arrière-plan](#génération-en-arrière-plan-24112026).
La préparation peut commencer avant le créneau ; si un autre appareil l'a déjà préparé, le PC reprend son lien.
Une fois l'exercice/parcours publié, l'app bascule automatiquement dessus (verrouillée seulement si le verrou est posé).
Les exercices sont exactement ceux du téléphone. Le « cœur natif » (planificateur,
verrou, démarrage auto) est en C#.

> Historique : le verrou s'ouvrait uniquement sur `claude.ai/new`, avec un prompt pré-rempli à préciser puis valider.
> Les mentions de Claude ci-dessous décrivent ce parcours historique ; le site de l'assistant peut aussi être ChatGPT.

## Règle de session (décembre 2026)

Contrat commun : nemo-https `docs/contrats-2026-12.md` §1. Détail et tests : [docs/regle-de-session.md](docs/regle-de-session.md).

- **Une séance dure 30 minutes au plus**, reprise comprise (redémarrage du PC, horloge changée : le temps restant ne se rallonge jamais). Un bail serveur plus court que demandé est accepté tel quel ; un plus long ne prolonge rien.
- **Le verrou est facultatif et éteint par défaut** (« Bloquer le PC pendant mes séances » : UN interrupteur, celui du serveur). Éteint, ou serveur injoignable / lent / qui répond mal (HTML, JSON sans `granted`), bail refusé ou sans échéance, signe de vie refusé, verrou perdu en cours de route :
  **la séance s'ouvre, ou continue, sans verrou, toute seule, sans clic de plus**, avec une notification courte (« Séance sans verrou. » / « Verrou levé : ta séance continue. »). Une demande « Commencer sur le PC » avec verrou démarre elle aussi, sans verrou, et reçoit son accusé `started`.
- **Une réponse envoyée après 30 minutes est gardée** par le serveur (`late: true`) : l'app ne dit jamais qu'elle est perdue (« Temps écoulé. Tes réponses sont gardées. »).

## Écosystème Nemo

| Brique | Dépôt | Rôle | Mise à jour |
|---|---|---|---|
| Serveur + site (Cloudflare) | moideici/nemo-https | MCP, cours, planning, API | automatique par la CI à chaque fusion sur `master` |
| App PC Windows | moideici/nemo-pc | surveillance et blocage, sessions sur le PC | bouton « Installer » de l'app (build CI publié sur le serveur) ; première installation : `scripts/install.ps1` |
| App Android | moideici/nemo-app | app téléphone | `scripts/update-app.ps1` (dernier APK construit par la CI) |
| Charte + architecture | moideici/nemo-docs | identité visuelle, vue d'ensemble (`ARCHITECTURE.md`) | n/a |

`scripts/update-app.ps1` appartient à la brique Android ; il n'est pas dans ce dépôt PC.

## Comment ça marche

```
nemo-https (serveur)                      nemo-pc (ce PC)
  /api/plan  ────────────────────────►  planning (cache disque, fiable 24 h par défaut)
                                        avant / à l'heure d'une session :
  /api/slot/claim ◄─────────────────  réclame le créneau partagé (PC et téléphone)
                                        reprend le lien prêt, attend l'autre appareil ou construit ici
                                        (fournisseur natif ou site de l'assistant, outils MCP Nemo)
  /api/slot ; /api/exercises/recent   attend le lien du créneau / la publication
                                        bascule → page de l'exercice (toujours verrouillé)
  /api/exercise/:id/result ◄──────────  la page envoie le résultat ─► déverrouillage
```

- **Prévenu avant le créneau** (notification de la barre des tâches), puis verrou plein écran sur **tous** les écrans.
  Le préavis est réglé par `settings.warnLeadMinutes` du planning (`GET /api/plan/config`), **5 min par défaut**.
  Peu de notifications : un préavis et une fin, courts. « Verrouillé » ne répète pas un préavis qui vient de partir.
  L'ancienne indication « 2 min avant » est obsolète.
- **Séance toujours prête** (23/12/2026, `PreparePolicy`, testé) : la séance du **prochain** créneau (au plus une d'avance, 36 h au plus) se prépare dès la fin du précédent,
  au lancement ou au réveil, sans fenêtre, notification ni son. Une séance pas finie (`GET /api/sessions`, `toResume`) est reprise au lieu d'en écrire une. Le créneau est d'abord
  réclamé au serveur : une seule génération, tous appareils confondus ; un autre appareil qui s'en charge ou un serveur muet = on repasse 5 min plus tard. Échec : nouvel essai
  après 5 min, 20 min, 1 h puis 3 h, puis plus rien avant le préavis, le tout dans le budget d'appels du créneau. La séance prête est gardée (`PreparedSession`) et s'ouvre à l'heure
  sans écran d'attente, même après un redémarrage.
- **Séance déjà finie au créneau** (faite avant l’heure) : validée par le serveur, aucun verrou ni bilan rouvert ; pas validée, le verrou propose « Nouvelle série ».
- **Sortie du verrou (15/11/2026, contrat commun web / PC / Android : nemo-https `docs/verrou-fin-confirmee.md`).** Le PC se libère
  à l'heure de fin, ou une fois la séance **finie et confirmée par le serveur** : tout de suite si elle finit dans les **30 dernières
  minutes**, sinon **5 min après** la fin (`ReleaseRule` : fini à T-60 → sortie à T-55 ; T-31 → T-26 ; T-30 ou T-5 → tout de suite). Avec le plafond local de 30 minutes, une fin confirmée libère donc immédiatement.
  La page ne libère jamais rien : sa fin (`resultPosted`, `localResult`, avec l'identifiant de l'exercice) déclenche
  `GET /api/session/:id/status` avec le jeton du PC, toutes les 15 s tant qu'il ne répond pas ; seul `confirmed: true` (toutes les
  étapes enregistrées par le serveur, vraies réponses, rythme plausible), pour l'exercice affiché et une séance de CE verrou (rattachée
  au créneau ou publiée pendant le verrou), avance la sortie (`SessionStatusPolicy`). Un résultat d'un autre exercice (file d'envoi
  rejouée) est ignoré ; `completed:null` ne vaut plus « fini ». Le bandeau dit une seule phrase, la même que la page (relayée par
  l'événement `exit`) : « Fini : sortie dans 4:32 », « Fini : confirmation du serveur en attente… » ; la page reçoit l'heure de sortie
  (`NEMO_LOCK.release: 2`, `releaseAt`). Une session faite sur un autre appareil libère seulement si le créneau est **confirmé** par
  le serveur (`Slots.ConfirmedDone`, `sinceConfirmedMs`). Ancien serveur (route absente) : jamais confirmé, verrou jusqu'à l'heure de fin.
  **Fin refusée** (raison définitive `arretee`, `trop-rapide`, `reponses-manquantes`, `confirmed: true` d'une autre séance, ou 12 réponses
  « en cours ») : `LockSession.OnServerRefused` — plus d'« en attente » ; avis « Séance non validée par le serveur : le PC reste verrouillé
  jusqu'à HH:mm. » avec « Nouvelle série », redit par « Retour » ; la fin du créneau compte alors comme `SlotEnded` (ni « bravo », ni
  « fait partout »). Une nouvelle série finie relance la vérification. La page reçoit le même refus (`NEMO_LOCK.refused: { reason }` / `nemo:lock` `detail.refused`, `PageLockContract`, nemo-https `fix/verrou-refus-page`) :
  « Séance non validée : sortie à HH:MM » + raison courte, au lieu de « confirmation en attente » ; une nouvelle série finie l'efface. Avant (constat du 16/11/2026) : « Retour » ré-affichait
  « Fini : confirmation du serveur en attente… » jusqu'à la fin du créneau.
- **Horloge** : pendant un verrou, le temps est compté par un compteur monotone (`LockClock`, `Environment.TickCount64`) ; changer
  l'heure de Windows ne le raccourcit plus. Le planificateur suit l'heure du serveur (`serverTime` du sync) quand le PC dérive de plus
  de 2 min (`ServerClock`).
- **Fin du créneau en pleine question** : la page reste affichée en fenêtre normale (PC libéré), jamais fermée net ; une séance finie
  sur ce PC à cet instant compte comme faite (« fait partout » envoyé avec l'exercice, que le serveur vérifie).
- **Démarrage** : un seul à la fois. Le planificateur pose son drapeau avant les attentes réseau (annonce, créneau, bail) ; un second
  appel ne touche ni au bail ni à l'état du verrou en cours. Une page impossible à afficher (`LockEnd.Failed`) ne marque plus le
  créneau traité : il pourra reverrouiller après le délai entre deux essais.
- **Préavis** : il annonce le verrou seulement si l'élève l'a activé sur ce PC ; sinon la séance est proposée sans verrou. Une séance
  suffisante faite plus tôt le même jour (confirmée par le serveur) valide le créneau : pas de verrou ensuite (`/api/slot/claim` avec
  `endsAt`, `/api/lock/lease`).
- **`state.json` chiffré** (DPAPI, compte Windows) : le modifier à la main (« session traitée ») fait repartir l'état de zéro, verrous compris.
- **Fin de session : la page de résultats reste à l'écran.** Dès que la session est menée au bout, le PC est libéré
  (écrans secondaires rendus, fenêtre ordinaire, plus de premier plan forcé) mais le bilan de la page reste affiché ;
  **« Retour à Claude »** (bouton du bandeau, et bouton de la page elle-même via `backToClaude()`) bascule cette même
  fenêtre sur la conversation qui a construit la session, pour le débrief. Avant, la fenêtre se fermait au tick suivant
  (250 ms) et Claude s'ouvrait par-dessus : le bilan n'était jamais lu. Même chose pour « Réviser maintenant » (avec
  « Réitérer » en plus). Arrêter en cours de route (« Terminer maintenant ») ne déverrouille
  pas tant que la session n'est pas allée à son terme une première fois : un bouton « Nouvelle série » relance la
  construction avec Claude.
- **PC allumé ou réveillé pendant un créneau** (éteint ou en veille pendant le préavis, ou l'app vient de démarrer) :
  **il se verrouille aussitôt si l'option locale est activée** ; sinon la séance est simplement proposée. Claude construit
  alors la session sur l'écran de verrou, comme d'habitude. Un créneau à moins de 5 min de sa fin n'est pas rattrapé
  par défaut (`settings.minRemainingToStartMinutes`, configurable sur le serveur).
  Interrompu en cours de route (session déjà construite) : reprise **verrouillée** sur le même exercice si le créneau
  est toujours d'actualité, sinon (heure neutre) une fenêtre propose de reprendre ou de repartir de zéro (« Reprendre » rend
  **le temps qui restait**, sans prolonger l'échéance initiale ni dépasser 30 min : le temps déjà fait est noté chaque minute pendant le verrou ; après l'échéance il faut commencer une nouvelle séance,
  `SessionScheduler.ResumeMinutes`) ; un nouveau
  créneau actif abandonne l'ancien sans rien demander. Verrouillage désactivé ou suspendu : simple proposition, sans verrou.
- **« Blocage inactif »** : si le verrou facultatif est activé mais que rien ne verrouillera ce PC, une notification courte le dit, au plus
  une fois par jour et par problème, redémarrages compris (une phrase qui change, comme l'âge du planning, ne compte pas). Raisons, dans l'ordre
  (`LockSetupCheck`, testé) : planning jamais lu (serveur injoignable ou jeton refusé → clic : Paramètres), Nemo ne
  démarre pas avec Windows (clic : le réactive), verrouillage désactivé, planning non fiable (emploi du temps), planning
  en cache trop vieux, aucun créneau à venir (clic : page Planning). Une pause n'en est pas une : elle a une fin.
- **Fenêtre principale Nemo** : en-tête avec le logo « nem● », la navigation en **pastilles** (la page courante en jaune, ombre dure) et l'état de l'IA et de la connexion ; pages Accueil, Ma session, Phiby, Planning, Protection et Réglages. Lancement normal :
  l'accueil s'affiche ; lancement avec Windows (`--tray`) : Nemo reste discret. Cliquer (ou double-cliquer) l'icône système ou
  relancer l'exécutable ramène l'accueil. Fermer l'accueil laisse les protections actives (et met en pause son rafraîchissement : plus de lecture
  réseau des chiffres toutes les minutes, fenêtre fermée).
- **Bouton « Ouvrir l'app Nemo » du site = lancer ce que le lien demande** : le petit serveur local (127.0.0.1:58734) répond `/ping` avec
  `open:true, openPath:true` et accepte `POST /open` — réservé aux pages du site Nemo configuré (`LocalOpenPolicy`, en-tête `Origin`). Le corps
  (lu comme du JSON quel que soit le `Content-Type`, `text/plain` compris ; vide = ancien comportement) est `{"path":"/exercise/<16 hex>?step=n"}`,
  `"/planning"`, `"/jalons"` ou `"/"`. Le chemin est validé par une liste blanche stricte (`LocalOpenRequest`, testé : jamais d'adresse complète, seul `step`
  est gardé, l'app rebâtit l'adresse sur son propre serveur configuré). Un exercice s'ouvre dans la fenêtre de révision de l'app ; `/planning` ouvre la
  section Planning ; `/` lance la prochaine séance si elle commence dans moins de 30 min ou est en cours (sans verrou, déclenchée par le clic), sinon
  ouvre la fenêtre principale. Pendant un verrou : exercice et séance refusés (409 `locked`). Réponse : `{"ok":true,"launched":"exercise|planning|session|window"}`.
- **Liens Nemo cliqués dans l'app** (réponses de Phiby…) : un lien `/exercise/<id>` ou `/fiche/<id>` du serveur configuré s'ouvre dans le lecteur de l'app ;
  les autres liens http(s) vont au navigateur par défaut.
- **Notes de version (« Quoi de neuf »)** : `src/NemoPc/ReleaseNotes.json` (embarqué dans l'app) liste `{id, date, title, highlights:[{icon?, title, text}]}`, la plus récente
  en premier, `id` stable (ex. `2026-11-03-phiby-tests`). Au lancement, si l'id le plus récent n'est pas celui déjà vu (`lastSeenNotesId`, dans `local-prefs.json`), une fenêtre
  « Quoi de neuf » s'ouvre (cartes qui apparaissent une à une, confettis légers ; sans animation si elles sont coupées) ; **« C'est parti »** retient l'id vu, fermer la fenêtre
  sans cliquer la laisse revenir. Jamais à la toute première installation (la fenêtre de bienvenue existe déjà : l'id est alors retenu sans rien afficher) ni pendant un verrou.
  Réglages → Système → À propos : **« Revoir les nouveautés »**. Décision pure et testée : `Core/Startup/ReleaseNotes.cs`.
  **Règle : chaque version qui change quelque chose de visible ajoute une entrée en tête de `ReleaseNotes.json`.**
- **Réduire les animations** : Réglages → Système (en plus des réglages Windows et du mode confort du profil) ; vaut pour Nemo et pour le panneau de Phiby (`local-prefs.json`).
- **Diagnostic** (Réglages → Système) : version, dernière synchro du planning, erreur de synchro en cours et dernières erreurs rangées (Phiby / synchro / autres), avec un bouton
  **Copier le diagnostic**. Les clés, jetons et paramètres `key=…` en sont retirés avant la copie (`Core/Startup/DiagnosticReport.cs`, testé). Les erreurs viennent d'un tampon en mémoire du journal (`Log.Recent`).
- **Test au clavier** (Phiby) : touches **1 à 6** pour choisir la réponse d'un QCM, **Entrée** pour valider puis passer à la suite (Entrée dans un champ numérique valide déjà) ;
  les choix sont annoncés comme des boutons radio (`role="radio"`, `aria-checked`), un anneau de focus épais et contrasté (clair et sombre) apparaît partout au clavier.
- **Couleurs de la fenêtre principale** : une couleur de la palette par section (pastille de la barre latérale, bouton actif, trait sous le titre),
  des cartes colorées (session principale désormais rose ; ancien accueil : modèles jaune/vert/ciel), une couleur par JOUR dans le planning, l'assistant choisi en
  corail (Claude) ou vert (ChatGPT). Tout texte sur fluo est à l'encre fixe, lisible en clair comme en sombre.
- **Réglages communs (14/10/2026)** : le **mode confort** (thème clair/sombre forcé, appliqué dès le lancement depuis `prefs.json`) et les **heures calmes**
  (pas d'annonce de révision ni de préavis, jamais le verrou) se règlent UNE fois sur le site (« Réglages et outils ») et valent pour le site, le téléphone et
  le PC (`GET /api/me/prefs`, `PrefsState`). Le **préavis** est dédoublonné avec le téléphone (`POST /api/notice/claim`, kind `warn` : le premier appareil qui
  réclame annonce, la pré-construction a lieu dans tous les cas).
- **Relier sans copier le jeton** : Paramètres → « code de liaison » (affiché sur le site, valable 5 min, à usage unique) remplit l'adresse et le jeton.
- **Mise à jour** : au lancement puis toutes les 6 h (30 min après un échec, jamais pendant un verrou), l'app compare sa version (`version.txt`) à `latest.json` de `maj.moideici.tech/nemo-pc` ; une notification courte, une seule fois par version (`UpdateWatcher`), et une carte de l'accueil préviennent
  (« Une mise à jour est prête » ou « Mise à jour nécessaire ») avec un bouton **Installer** qui fait tout, sans outil de développeur (voir
  [Mise à jour en un clic](#mise-à-jour-en-un-clic-16112026)). La version s'affiche en bas de la fenêtre principale.
- **« Ce qu'on a vu aujourd'hui » (17/10/2026)** : sur l'accueil, le champ est **pré-rempli avec le cahier de texte** de tes profs (`GET /api/me/taught`, relu toutes les 5 min) ; tu le corriges
  ou le complètes, et il part avec la demande : argument `vu:` de la commande, paramètre `seen` du brief, qui s'en sert pour choisir les passages de ton cours (la FIN du cours, le plus récent, à défaut — les
  cours sont des monolithes, voir nemo-https `docs/pertinence-sessions.md`). Une fois corrigé à la main, il n'est plus réécrit. Valable pour « Lancer ma session », « Revoir aujourd'hui » et « Approfondir ».
- **Session en stock (17/10/2026)** : une session construite dont la **première question n'a même pas été faite** (aucune réponse reçue de la page) reste « en stock » **36 heures** au lieu de 2 :
  au prochain « Lancer ma session », l'app propose de la reprendre (« Une session déjà préparée t'attend ») avant d'en reconstruire une. Dès la première réponse, elle redevient une session commencée (2 h).
  Code : `FreeResumable.Unstarted` / `IsFresh`, `SessionRunner.RunFreeWindowAsync`.
- **Modèle de l'assistant du site (16/10/2026)** : Réglages → Assistant du site → « Modèle de l'assistant » : Claude (Haiku, Sonnet, Opus **et l'effort**, faible / moyen / élevé),
  ChatGPT (le plus petit, ou réflexion). Le choix est fait dans le menu de la page de l'assistant, avant d'écrire la demande (`NemoPc.Core/Assistants/ModelChoice.cs` :
  motifs en français et en anglais, script `ModelPicker` ; **au mieux** : si la page a changé, il s'arrête sans rien casser et le résultat — `ok:model`, `no-button`,
  `no-model`… — est écrit dans le journal, ligne « Modèle (… ) »). **En arrière-plan** (pré-construction d'une session, détection des contrôles) l'app prend par
  défaut **le plus petit modèle** (case à décocher). « Par défaut » ne change rien.
- **Détection des contrôles (16/10/2026)** : toutes les 22 h au plus, un essai par jour (rien si un autre appareil vient de la faire), quand rien d'autre ne se passe (ni verrou,
  ni construction, ni heures calmes), l'app ouvre l'assistant **hors écran** avec le plus petit modèle et lui fait lire les énoncés de tes devoirs
  (`/nemo-prompt-scan-exams`) : il déclare lui-même les contrôles à **date sûre** sur la page Contrôles (outils `declare_exam` / `finish_exam_scan` du serveur) et l'app
  te le dit par une notification. Avec un fournisseur natif configuré, lui seul est essayé (l'outil `finish_exam_scan` réussi suffit à la reconnaître) ; le site ne sert que sans fournisseur natif.
  Case « Détecter mes contrôles… » dans Réglages → Assistant du site. Code : `ExamScanner.cs`, `SessionRunner.MaybeScanExamsAsync`.
- **Refonte de l'accueil et des réglages (d'après le canvas de référence)** : l'accueil est une grille à 4 colonnes — grande carte rose **Prochaine session** (2 x 2 : légende en DM Mono avec l'heure
  et le compte à rebours, titre, durée ; durée / matière / « ce qu'on a vu » ; bouton jaune **Démarrer** ; trois barres = temps écoulé, seulement pendant une session en cours), carte **Cette semaine**
  (barres lundi-dimanche tirées de `activity` : jour courant jaune, jours sans exercice ou à venir en pointillés), carte **Matières** (barres colorées = dernier score, clic = matière de la session),
  carte bleue **Demander à Phiby** (champ + raccourci) ; en dessous les chiffres de la semaine et « aujourd'hui ». Aucune valeur inventée : sans chiffres, les cartes le disent. Contours 2 px, rayon 14,
  ombre dure 3 px, polices embarquées (repli système). **Réglages** : quatre onglets (Profil, IA et comptes, Apparence, Système) en cartes à contour franc ; ce qui sert rarement (modèle et effort de l'assistant du site, détection des contrôles, connecteur « tout en automatique », prompts longs, diagnostic) est replié sous **« Afficher : réglages avancés »**.
  Aperçus : `NemoPc.exe --preview home|apparence --shot f.png` (`NEMO_PREVIEW_THEME=neon` pour un thème).
- **Thèmes d'écran natifs** : le catalogue du site (`nemo-https/src/themes.js`, 18 thèmes, dont Sobre accessible dès le jour 0, paliers de **série de jours** : 0, 1, 3, 5, 7, 10, 14, 20, 25, 30, 40, 50, 60, 80, 100, 150, 200) porté en C# pur et testé
  (`Core/Startup/NativeThemes.cs` : `Resolve(choix, série)` = « auto » (dernier débloqué) ou un thème précis tant qu'il est débloqué, `Style` traduit les variables CSS --bg --bg-card --text --text-secondary --line
  --border --accent --on-accent --accent-bg --radius --stroke --shadow et les polices). `Charte` applique couleurs, rayon, trait, ombre dure et polices (`Charte.ApplyTheme`, `AppThemes`) ; l'accueil et les
  réglages se redessinent à chaud, les autres fenêtres (séance, verrou…) prennent le thème à leur prochaine ouverture. La série vient de `streak` (/api/me/overview, la série du jeu ; repli sur l'ancien `streakDays`), gardée dans
  `local-prefs.json` (`streakDays`, `themeChoice`) pour s'appliquer dès le lancement. **Réglages → Apparence** : Auto ou un thème (aperçu peint, verrou « encore N jours »). Limites : une ombre floue
  (néon, cosmos) devient « sans ombre », les fonds quadrillés ou dégradés ne sont pas repris, Phiby (page web) garde ses couleurs.
- **Thèmes de fête automatiques** : les 21 fêtes du site (`nemo-https/src/themeEvents.js` : Nouvel an, Épiphanie, Nouvel an chinois, Saint-Valentin, Mardi gras, Pi Day, Saint-Patrick, Printemps,
  Poisson d'avril, Pâques, Jour de la Terre, Journée du livre, 1er mai, 4 mai, Fête de la musique, 14 juillet, Rentrée, Automne, Halloween, Fête des lumières, Noël) portées en C# pur et testé
  (`Core/Startup/NativeThemeEvents.cs` : `ActiveEvent(date)`, `Windows(année)`, `Style`, Pâques calculé, Nouvel an chinois en table jusqu'en 2040 — hors table, pas de fête cette année-là).
  Pendant la fenêtre [jour J − avant, jour J + après] (date de **Paris** ; 1 jour de chaque côté, plus pour Noël 22-26 déc., Halloween 28 oct.-1er nov., Nouvel an chinois +2, Rentrée +2), le thème de la fête
  **remplace** le thème de la série (même un thème choisi) dans les fenêtres natives, avec le même redessin à chaud (`AppThemes.Current`). Appliqué au lancement et à minuit : `AppThemes.StartDayWatcher`
  compare la date de Paris chaque minute (résiste à la mise en veille). Préférence locale `festiveThemes` (`local-prefs.json`, **activée par défaut**). **Réglages → Apparence** : interrupteur
  « Thèmes de fête automatiques » + liste des 21 fêtes avec leurs dates de l'année et leurs pastilles de couleurs, la fête en cours en évidence. Mêmes limites que les thèmes de série (ombre floue ignorée).
- **Accueil « Mon espace » (15/10/2026, disposition revue depuis)** : au lieu de la liste de modèles, un vrai tableau de bord — **Ma session** en grand (durée 15/25/30 min,
  matière facultative, « Lancer ma session », « Revoir aujourd'hui », « Approfondir »), les **chiffres de la semaine** (note sur 20, série, exercices,
  questions) et l'**activité sur 14 jours** à droite de la session. En dessous : les **matières en liste** (score, tendance, bouton « Réviser »)
  et les tuiles **Phiby** (question envoyée depuis l'accueil) et **aujourd'hui** (prochaine séance avec compte à rebours, prochain contrôle, bilan, notions à revoir, raccourcis).
  L'ancienne disposition « une carte par matière et aujourd'hui à droite de la session » est remplacée. Les chiffres
  viennent de `GET /api/me/overview` (les mêmes que le site et le téléphone), relus chaque minute. **Une seule série** : la carte « Jours d'affilée » montre la série
  du jeu (`streak`, avec « N repos sur 2 cette semaine »), la même que l'accueil du site, la pastille et /jalons ; les notions à revoir (`due`, « Revoir
  aujourd'hui (N) ») sont le `due` de `GET /api/review/today`, qui compte aussi les notions des séances (sources `cards:<matière>`, que
  `POST /api/review/start {listId}` sait lancer) ; sans eux (serveur ancien ou injoignable) la session
  reste disponible. Code : `HomeDashboard.cs`, `RingMark.cs`, `Api/Overview.cs` ; aperçu sans serveur : `NemoPc.exe --preview home --shot accueil.png`
  (en PowerShell, `$env:NEMO_PREVIEW_SCROLL = '1000'` pour voir le bas).
  `SubjectCleaner` fusionne les variantes de matières, écarte les libellés génériques et limite l'affichage à 12 matières sans supprimer les données serveur.
- **Section « Ma session »** (ex-« Assistant », même nom et même couleur que sur le téléphone et le site) : assistant, préparer un contrôle, examen blanc,
  bilan de la semaine (pages du site dans la fenêtre intégrée). Les commandes portent `appareil:pc` (le serveur adapte la forme à un grand écran).
- **Modèles de session** : session complète, revoir aujourd'hui ou approfondir, avec durée et matière facultative.
  Un écran d'attente accompagne la préparation ; « Voir l'assistant et préciser la demande » affiche la conversation.
  `GenerationView` montre le journal des actions réelles de l'assistant (plus de jeux : supprimés le 22/12/2026). La séance s'ouvre dès sa publication.
  **Sous verrou** (18/11/2026), ce texte est aussi branché : pendant la construction lancée par le verrou, et pendant une pré-construction
  native encore en cours à l'heure du créneau (`SessionRunner.WatchPendingPreview` → `LockController.AwaitPendingBuildAsync`).
  Avant, seul le mode libre l'affichait : sous verrou, l'écran d'attente restait vide.
  **L'écran d'attente se ferme à la réussite** (`WaitingGate`, testé) : lien obtenu, page de séance affichée ou fin du verrou le ferment, et une ligne du journal arrivée
  après ne le rouvre pas.
  **Bonne session, bon créneau** (18/11/2026) : sous verrou, la première construction d'un vrai créneau du planning est rattachée à CE créneau
  (`slot` dans le prompt, attente du lien du créneau via `WaitForSlotOrBuiltAsync`) ; « Recommencer » et « Nouvelle série » restent sur la
  dernière publication. L'attente d'une publication compare l'heure du serveur, plus celle du PC (`RecentExercisePolicy`, testée) : un PC en
  avance ne manque plus sa session, un PC en retard ne prend plus celle d'un autre créneau.
  **Pré-construction native** : une erreur passagère est retentée une fois (15 s) ; si elle échoue encore, la main revient au verrou, qui
  construit à l'écran (journal des actions) au lieu de passer par une WebView2 cachée hors de l'écran. Le site de l'assistant reste utilisé
  en arrière-plan seulement quand aucun fournisseur natif n'est connecté (ou choisi « Site seulement », voir ci-dessous).
  Une pré-construction qui n'aboutit pas ne dit rien : elle est retentée plus tard (voir « Séance toujours prête »).
  **Cause réelle de l'échec en arrière-plan (constatée par `--test-prewarm`, 18/11/2026)** : le « plus petit modèle » retombait sur `gpt-5-mini`,
  refusé par un compte ChatGPT (Codex) — la construction échouait à chaque fois. Le catalogue du compte ne contient pas de « mini » mais des
  « Luna » : `ModelChoiceResolver.Smallest` les connaît maintenant, et sans correspondance OpenAI garde le modèle habituel (plus de nom inventé).
  `--test-prewarm` charge aussi le fournisseur et le modèle choisis (avant, il ignorait le natif et passait par le site).
  **Bouton de l'écran d'attente** (18/11/2026, remplacé le 22/12/2026 par « Changer de fournisseur », voir plus bas) : « Passer par l'assistant à la place » (avant « Voir … et préciser la demande », qui masquait l'écran et montrait
  l'accueil ou le « Claudy » d'attente : pendant une construction native il n'y a aucune conversation à voir). Il abandonne la construction native
  (`NativeBuildRun.GiveUp`) et ouvre le site de l'assistant, sous verrou comme en séance libre.
  **UAC en boucle** : si le surveillant vient d'être installé mais reste injoignable, l'app ne relance plus l'installation (une seule tentative par lancement)
  — avant, une fenêtre UAC revenait toutes les 10 s (`HostsBlocker.RequestApply`).
  **Cause du blocage qui ne marchait pas (18/11/2026)** : depuis un compte normal, Windows refuse d'ouvrir un processus SYSTEM (`OpenProcess` : accès refusé, 40/40
  testés) ; l'app ne pouvait donc jamais lire le chemin du surveillant, le prenait pour un imposteur (« tube tenu par un autre programme (inconnu) »), coupait la
  connexion, et le surveillant plantait sur le tube coupé (`AggregateException`, « Pipe is broken ») en boucle. Maintenant : chemin illisible → l'app contrôle le
  **propriétaire du tube** (SYSTEM, `S-1-5-18`, `HelperLocation.IsTrustedPipeServer`, testé ; lisible depuis un compte normal, vérifié sur le vrai tube) ; chemin lisible →
  il doit toujours être celui du dossier protégé. Un élève sans droits d'administrateur ne peut pas créer un tube dont SYSTEM est propriétaire. Le surveillant ne
  s'arrête plus sur un tube coupé ou une demande trop lente (`PipeServer.Run`).
  **Génération solide (18/11/2026)** :
  - **Repli en chaîne** : le fournisseur choisi d'abord, puis les autres déjà connectés — OpenAI, Claude (clé), et **Gemini en tout dernier recours** (`NativeBuildRun.BuildChain`) ;
    chaque fournisseur passe d'abord tous ses comptes (`FailoverClient`). Le site de l'assistant ne sert qu'après l'échec de tous, et c'est **toujours le site de Claude**
    (le connecteur Nemo y marche ; sur ChatGPT gratuit il est « indisponible » et rien ne peut être publié).
  - **Modèle relancé** s'il s'arrête sans publier (une relance : `SessionBuildAgent.PublishNudge`) ; en arrière-plan le plus petit modèle tourne à l'effort **moyen**, plus bas.
  - **OAuth ChatGPT** : les requêtes Responses annoncent le numéro de client déjà utilisé pour le catalogue des modèles ; un 401 de jeton déclenche un renouvellement forcé puis un nouvel essai, tandis qu'un refus `invalid_api_key` garde le jeton OAuth intact (un refresh ne corrige pas ce refus). Les renouvellements simultanés d'un même compte sont regroupés. Une seule requête de génération par profil peut appeler un modèle à la fois, quel que soit le PC ; le bail est renouvelé pendant le flux et l'appel échoue si le serveur Nemo ne peut pas le garantir. Le journal masque les clés `sk-…` renvoyées par le serveur et conserve son identifiant de requête pour le diagnostic.
  - **Journal de génération** (`GenerationFeed` + `GenerationView`) : une ligne par action RÉELLE, dans l'ordre où elle a eu lieu — chaque appel d'outil MCP (nom lisible, début,
    durée, → en cours / ✓ réussi / ✗ refusé), chaque appel au modèle, chaque nouvel essai ou bascule de compte ou de fournisseur (⇄). Une ligne naît d'un événement observé
    (`AgentToolStarted`, `AgentModelStarted`…) et se ferme par l'événement de fin du même appel : aucune étape déduite. Ni arguments, ni résultat d'outil, ni texte du modèle,
    ni jeton. « Copier le journal » pour le partager. **Pas de gel** (22/12/2026) : avant, chaque fragment de texte reconstruisait tout le journal puis les 500 dernières lignes
    de la fenêtre ; maintenant les fragments ne touchent pas le journal, `ChangeCoalescer` limite l'envoi à l'interface à ~5 par seconde (priorité Background) et la vue ne
    retouche que les lignes changées.
  - **Langue** (`LanguagePolicy`) : tout prompt système (séance, Phiby, Jacob, relecture) impose le français, sauf en cours de langue vivante où la consigne de l'exercice dit la langue.
    Après coup, comme `languageProblem` du serveur : une publication surtout en anglais est refusée UNE fois par `BuildToolGuard` (le modèle réécrit), une réponse de Phiby ou Jacob
    détectée non française est redemandée UNE fois (`PhibyChat`). Les étapes d'une matière de langue sont ignorées.
  - **Son « séance prête »** (`ReadySound`, `Assets/Sounds/seance-prete.wav`) : joué sur un autre fil quand une séance est publiée (pas pour un échec, une annulation ni la
    détection des contrôles). Réglage « Son quand la séance est prête » (IA et comptes, activé par défaut), coupé en mode Concentration et pendant les heures calmes
    (`ReadySoundPolicy`).
  - **« Connecter un autre compte »** : accueil (page « Ma séance »), réglages (IA et comptes) et écran d'attente hors verrou (`AiSettingsUi.ConnectAnotherAccount`).
  - **« Changer de fournisseur »** (22/12/2026), seul bouton de l'écran d'attente : il déplie les fournisseurs prêts (celui en cours marqué, avec son modèle), les comptes à
    reconnecter grisés avec leur raison, Claude (site), ChatGPT (site, hors verrou) et, en dernière ligne, « Connecter un autre compte » (`ProviderChoices`, `AiRuntime.ProviderOptions`).
    Un clic arrête la construction (`ProviderSwitch.StopAsync` : annulation, attente de l'arrêt réel, puis recherche d'une séance déjà publiée — dans ce cas elle est gardée et rien n'est relancé)
    puis relance la même séance (même créneau, durée et matière) avec ce fournisseur en tête de chaîne (`NativeBuildRun.TryStart(prefer:)`). Une pré-construction en arrière-plan est annulée avant la relance.
    « Toujours celui-ci » écrit le réglage « Qui construit mes séances ? » (`ProviderChoices.Remember`) ; un site ne se garde pas (lignes grisées quand la case est cochée). Sans la case, le choix ne vaut que pour cette séance.
    Le journal de gauche est en police normale, l'heure dans sa colonne (chiffres tabulaires).
  **Contrainte de temps retirée** (côté serveur nemo-https, 18/11/2026) : plus de « trop-rapide », plus de durée minimale du créneau, plus de refus « séance trop courte » ; la fin n'est
  confirmée que sur de vraies réponses — le minuteur de sortie « Fini : sortie dans 4:32 » apparaît donc dès que la séance est rendue.
  **Boucle « Rendre la copie → Retour à ChatGPT → même page » (18/11/2026)** : après un redémarrage de l'app en plein créneau, elle reprend l'exercice DÉJÀ fini ; sa page est
  restaurée « terminée » et n'envoie plus d'événement de fin, donc le PC ne demandait jamais au serveur (« la séance n'est pas finie, le verrou continue »). Maintenant le statut de
  l'exercice affiché est redemandé toutes les 20 s tant que la fin n'est pas confirmée (`PollShownExerciseAsync`), et l'exercice repris compte pour le créneau même s'il a été publié
  avant le redémarrage (`Counts`).
  **Gemini en repli, forfait lisible (18/11/2026)** :
  - Gemini refusait TOUS les outils (« Unknown name "$schema" ») : `GeminiSchema.Sanitize` ne garde que le sous-ensemble d'OpenAPI qu'il comprend (plus de `$schema`, `additionalProperties`…, `$ref` remplacés, un outil sans paramètre n'envoie pas `parameters`).
    Vérifié de bout en bout : OpenAI en limite → Gemini → séance publiée.
  - **Limite d'usage lisible** (`UsageLimit`) : « Limite d'usage atteinte — forfait Free : revient dans 21 j (vers 16:12) » ; le compte est mis en pause jusqu'au renouvellement annoncé (`LlmException.RetryAfter`).
  - **« Vérifier le forfait »** (Réglages → IA et comptes, sur chaque compte) : OpenAI → forfait et consommation de chaque fenêtre (`GET /backend-api/wham/usage`, `OpenAiUsage`) ; Claude et Gemini → validité de la clé
    (ces fournisseurs ne donnent pas le quota restant).
  - Une panne passagère d'un fournisseur (« forte demande », 503) est réessayée 3 fois (6 s d'écart) avant de passer au suivant.
- **Prompt de construction** (`ClaudeBuildPrompt.cs`) : la commande `/nemo:nemo-prompt-…` (Claude liste les commandes MCP sous « serveur:commande ») avec ce que seule l'app sait (durée `minutes:`, `matiere:`, `vu:`,
  `appareil:pc`, créneau du planning `creneau:`), une ligne de repli qui appelle le brief `prepare_…` avec les mêmes arguments (`device`, `slot`),
  puis la règle de publication, écrite une seule fois. Les règles de format et de qualité et le squelette de la séance viennent du brief et du
  prompt serveur, plus recopiés dans l'app (environ 450 à 550 caractères ; le prompt sans commande, repli du menu, environ 750 au lieu de 2 000 à 3 000).
  Le PC ouvre la **première** session publiée (10 s sans nouvelle publication, ou le lien du créneau, où le premier lien gagne) :
  le prompt demande donc de compléter la séance avant l'unique `publish_session` et de ne pas republier, même si `sessionLength.short`.
  Le serveur vérifie aussi la **composition** (leçon complète sur une notion non maîtrisée, études de document tirées des cours de l'élève, voir nemo-https `docs/lecons-completes-documents.md`) : la règle le rappelle. Pas de `dryRun` préalable : un refus ne publie rien.
- **Assistant sans modèle** : ouvre Claude ou ChatGPT dans Nemo sans remplir ni envoyer de message. La détection
  de publication reste active. Après « Retour à l'assistant », elle reprend pour permettre de demander un autre test.
  Les liens d'anciens exercices et les boutons ChatGPT restent utilisables pendant toute la conversation.
- **Icône de la barre des tâches** : ouvrir Nemo, ouvrir l'assistant sans modèle, prochaine session, état de la connexion, « Réviser maintenant (sans verrou) »,
  ouvrir le planning, **« Assistant : Claude / ChatGPT »** (choix sauvegardé, appliqué sans redémarrage aux prochaines
  sessions manuelles et programmées ; les fenêtres déjà ouvertes gardent leur assistant),
  **« Se connecter à Claude… »** ou **« Se connecter à ChatGPT… »**, **« Ajouter Nemo à ChatGPT… »**,
  paramètres, démarrage avec Windows.
- La génération ouvre automatiquement la séance publiée et affiche une notification quand elle est prête. Les boutons
  « Commencer ma séance Nemo » de ChatGPT ouvrent la séance dans la fenêtre de révision, même s'ils demandent une
  nouvelle fenêtre. Une génération manuelle longue reste surveillée après dix minutes, jusqu'à sa publication,
  la fermeture de la fenêtre ou « Relancer » ; ce dernier abandonne l'ancienne attente.
- En mode site ChatGPT, le remplissage attend le chargement de l'éditeur et reprend après le retour d'une page de connexion.
  Pendant la génération, la navigation reste limitée à ChatGPT et à ses domaines de connexion usuels.
- **« Ajouter Nemo à ChatGPT… »** : ouvre chatgpt.com/plugins (connexion d'abord si besoin, la fenêtre y revient seule)
  et remplit tout seul le formulaire « Ajouter un serveur MCP personnalisé » avec l'adresse du MCP de CE profil
  (`<serveur>/mcp?key=<jeton>`, authentification « Aucune ») — possible même sur un compte ChatGPT gratuit. Le script
  qui pilote la page est servi par nemo-https (`/static/chatgpt-connecteur.js`), pas embarqué : si ChatGPT change sa
  page, on le corrige côté serveur. S'il bloque, la fenêtre reste ouverte sur le formulaire avec ce qu'il reste à faire.

## IA native et Phiby (21/10/2026)

Jusqu'ici, toute l'IA passait par le **site** d'un assistant (claude.ai / chatgpt.com) piloté dans WebView2. Deux ajouts : les fournisseurs natifs, qui depuis le
24/11/2026 construisent les séances **en premier** (le site sert de dernier repli), et Phiby.

- **Fournisseurs natifs** (`src/NemoPc.Core/Ai/`) : l'app appelle elle-même le modèle, sans aucune page à l'écran. Réglages → **IA et comptes**, bloc « Fournisseurs et comptes »
  (ancien intitulé « Fournisseurs d'IA »).

  | Fournisseur | Connexion | Appel |
  |---|---|---|
  | OpenAI (abonnement ChatGPT) | **navigateur** (`OpenAiBrowserLogin` : PKCE, écoute `127.0.0.1:1455` puis `1457`, `/auth/callback`, comme « Sign in with ChatGPT » du CLI Codex) ou **code d'appareil** (`OpenAiDeviceAuth`) ; `auth.openai.com`, jetons renouvelés tout seuls (une panne passagère ne déconnecte pas ; le coffre est relu et verrouillé entre processus) | `chatgpt.com/backend-api/codex/responses` |
  | Gemini | clé d'API Google AI Studio (palier gratuit) | `streamGenerateContent?alt=sse`, clé dans `x-goog-api-key` |
  | Claude (clé d'API) | clé de la Console Anthropic, facturée au token | `POST /v1/messages` (jamais `thinking` ni `temperature`, refusés par les modèles Claude 5) |
  | NVIDIA (21/12/2026) | clé d'API (build.nvidia.com), chiffrée DPAPI comme les autres ; **éteint par défaut** | API compatible OpenAI : `POST https://integrate.api.nvidia.com/v1/chat/completions` en flux, clé dans `Authorization` ; modèle réglable (`nvidia/nemotron-3.5-super-vl-120b-a12b` par défaut, secours `nvidia/nemotron-3.5-lightning-30b-a3b`), pas d'effort |

  NVIDIA n'entre dans l'ordre automatique (OpenAI, Claude, Gemini, puis NVIDIA en dernier) **que si une clé est enregistrée** ; sans clé il est absent de la chaîne et de Phiby. Une clé jamais affichée ni journalisée (`nvapi-…` est masquée dans les erreurs). Tests avec un faux serveur (`NvidiaClientTests`), aucun appel réel.

  **L'abonnement Claude Pro/Max n'est pas utilisable ici** (interdit hors des outils d'Anthropic) ; l'abonnement Gemini non plus (Google l'interdit aux logiciels
  tiers) : Claude garde le site, ou une clé d'API. Clés et jetons sont chiffrés avec DPAPI dans `secrets.json` (`SecretVault`), jamais journalisés.
- **Construire les sessions sans le site** : Réglages → IA et comptes → « Qui construit mes sessions ? ». Le modèle reçoit la même demande que sur le site (la commande
  `/nemo-prompt-…` écrite en consigne, comme pour ChatGPT) et les mêmes outils du serveur Nemo par **MCP** (`McpClient`, même adresse que le connecteur). La
  publication est détectée comme avant (`/api/exercises/recent`). **Repli automatique sur le site de l'assistant** si le fournisseur échoue ou s'arrête sans
  rien publier (verrou, session libre, pré-construction, détection des contrôles : `NativeBuildRun`). En arrière-plan : le plus petit modèle du fournisseur.
- **Modèle et effort** par fournisseur (champ libre pour le modèle : un nouveau modèle se tape sans mise à jour de Nemo). Effort : auto / faible / moyen / élevé.
  Les menus utilisent désormais **la liste lue chez le fournisseur**, gardée dans `models-catalog.json` (fraîcheur : 12 h),
  avec une liste de secours sans compte connecté. « Actualiser les modèles » relit cette liste ; un échec garde la précédente et **dit pourquoi** (clé refusée, réseau, réponse illisible, panne du fournisseur).
  La lecture passe par le client du compte **sans** le bail de génération (22/12/2026 : le bail enveloppait le client, qui n'était plus un lecteur de liste, donc « Actualiser » échouait en silence pour tous les fournisseurs).
  NVIDIA : `GET /v1/models` est public (clé jointe si elle existe, délai 15 s) ; seuls les modèles de conversation sont gardés (ni embedding, rerank, image, sécurité, traduction, `/v1/decisions`), Nemotron Ultra, Super, Lightning en tête. « Vérifier le forfait » ne peut pas prouver la clé (liste publique) : « Tester » le fait par une vraie question.
  Si un modèle enregistré n'y existe plus, le premier modèle proposé prend sa place ; les efforts proposés suivent ceux du modèle quand ils sont connus.
- **Phiby, le compagnon de révision** : raccourci clavier **global** (défaut `Ctrl+Alt+P`, modifiable ; `Ctrl+Alt+Espace` est pris par l'app Claude) qui ouvre un
  panneau collé au bord droit, au premier plan, sur l'écran de la fenêtre que tu utilisais. L'ancienne indication « 1/6 de la largeur, toute la hauteur »
  était approximative : il occupe la hauteur de travail disponible et vise 1/6 de la largeur, avec un minimum de 400 unités logiques et un plafond de la moitié de cette largeur.
  Le test utilise un panneau élargi. Pendant que tu tapes
  ta question, tu choisis fournisseur, modèle, effort, prof (auto ou une matière) et ce que Phiby peut voir. Il ouvre dès l'appui sur le raccourci : prénom et outils
  Nemo sont préparés pendant que tu écris.
  - **Autorisations** (désormais dans le menu **+**, valeurs par défaut dans la section **Phiby**) : *Écran* (captures), *Dossier* (dossier de cours, rien au-dessus :
    `SafePath` refuse `..`, chemins absolus et liens/jonctions), *Presse-papiers*, *Cours Nemo* (outils Nemo **en lecture seule** : jamais de publication).
    Relues à chaque appel d'outil ; un outil refusé dit au modèle quelle case cocher.
  - **Sécurité** : l'ancienne règle « lecture seule, aucun clic ni frappe » est **obsolète** : les actions sont possibles avec les autorisations décrites ci-dessous,
    désactivées par défaut. Les outils *Cours Nemo* restent en lecture seule. Le panneau est exclu des captures par Windows ; une fenêtre au titre sensible (gestionnaire de mots
    de passe, « mot de passe », « paiement »…) n'est jamais capturée ; pas de Phiby pendant un verrou de révision ; seules les 2 dernières captures restent en mémoire.
  - **Dossier de cours** : texte, Office, LibreOffice, `.epub`, `.html`/`.mhtml`, `.rtf`, `.ipynb`, images et PDF (envoyé tel quel au modèle) ; `chercher_dans_dossier` cherche dans les noms ET le contenu (cours mal rangés).
  - **Méthode du prof** : *entre-deux* (défaut : étape par étape, sauf si tu forces — bouton « Donne la réponse » ou tes mots), *toujours étape par étape*, *direct*.
  - Code : `PhibyController`, `PhibyWindow`, `PhibyNative` (raccourci, capture), `Core/Ai/Phiby*.cs` (outils, consigne, conversation : testés sans fenêtre).
- **Limites connues** : les protocoles OpenAI, Gemini et Claude ont des tests avec de faux serveurs. **Note historique du 21/10 :** les points d'accès avaient été vérifiés
  avec les erreurs d'authentification attendues, mais pas avec un compte connecté. Ce constat d'essai n'est pas vérifiable dans le dépôt ; les boutons *Tester* et la migration
  permettent aujourd'hui de vérifier un compte connecté. Le mode « site Gemini » (gemini.google.com
  avec le connecteur Nemo) n'est pas fait : les connecteurs MCP personnalisés de l'app Gemini grand public semblent réservés à certains forfaits.
- Aperçus : `NemoPc.exe --preview phiby|phibypage|ia --theme dark|light --shot fichier.png`.

### Comptes multiples, migration, interface et animations (22/10/2026)

- **Plusieurs comptes par fournisseur** (`AiAccount`, `FailoverClient`) : Réglages → IA et comptes. Plusieurs abonnements ChatGPT, plusieurs clés Gemini ou Claude ; chaque compte a un nom, un bouton
  *Tester* (vrai appel du modèle + outils Nemo), *Reconnecter* (ChatGPT), *Supprimer*, et *Répondre en premier*. Un compte qui atteint sa limite (429, quota, 402, 5xx, jeton refusé) **cède la main au suivant sans rien
  demander** et passe en pause 10 min (1 h si la connexion est refusée) ; une erreur en plein milieu d'une réponse n'est jamais rejouée ailleurs (réponse coupée ou doublée). Les anciens secrets uniques
  (un seul compte ChatGPT, une clé par fournisseur) deviennent « Compte principal » au premier lancement. Pour un 2e compte ChatGPT, se déconnecter de ChatGPT dans le navigateur avant d'ouvrir la page du code.
- **Migrer de l'ancien système ChatGPT** (`MigrationWindow`, `ChatGptMigration`, `AiHealthCheck`) : UN bouton (Réglages → IA et comptes, proposé tant que ChatGPT passe par son site). Il connecte le compte (code
  d'appareil), pose une vraie question au modèle, joint les vrais outils Nemo (`prepare_full_session` ou `prepare`, et `publish_session`, doivent exister : l'ancien ou le nouveau nom suffit), puis bascule sessions et Phiby sur OpenAI avec le modèle équivalent
  (réglage « plus petit » → le plus petit modèle du catalogue, effort faible ; « réflexion » → le premier modèle proposé, effort élevé ; sinon le premier et l'effort par défaut).
  L'ancien exemple fixe « gpt-5-mini / gpt-5.1 » ne décrit plus le choix avec catalogue ; les noms de secours ne servent qu'en l'absence de liste.
  **Rien n'est basculé si le test échoue**, l'ancien système reste le repli, et la migration s'annule d'un clic.
- **Phiby, page web locale** (`Assets/Phiby`, WebView2) : même rendu que les questions et réponses du site — Markdown complet (titres, listes, tableaux, citations, code avec bouton *Copier*) et maths KaTeX
  (`$…$`, `$$…$$`, `\(…\)`, `\[…\]`) avec les mêmes bibliothèques (markdown-it, KaTeX, embarquées hors ligne, licences dans `Assets/Phiby/vendor/LICENSES.txt`). Choix personnalisés (pastilles de fournisseur, jauge d'effort à 4 crans,
  menus de modèle et de prof, autorisations désormais dans le menu **+** — les anciennes tuiles ont été remplacées), roses déclinés, thème clair/sombre, réponse qui s'écrit en direct, un compte au choix quand il y en a plusieurs. La page se précharge hors écran 4 s après
  le démarrage : le raccourci ouvre le panneau instantanément. Les choix se replient en une ligne dès la première question.
- **Interface principale** : barre latérale par groupes (Réviser · Organiser · Réglages) avec l'état de l'IA et de la connexion toujours visibles ; réglages en onglets (Profil · IA et comptes · Assistant du site · Système) ;
  accueil refait (bandeau de bienvenue avec pastilles « sessions » et « Phiby », session en grand, chiffres de la semaine en un bloc, côté « aujourd'hui » plus sobre, Phiby en rose) ; composants communs dans `Ui.cs`
  (sélecteur à segments, pastilles, panneaux). Menu de la barre des tâches rangé : **Ouvrir Nemo** (en gras, action par défaut) / Phiby · état · Réviser (« Commencer ma séance »…) / Planning / Assistant · Réglages · Quitter.
- **Clarté et accessibilité (15/11/2026)** : sur l'accueil, **une seule action principale**, « Commencer ma séance · N min » ; « Revoir aujourd'hui », « Approfondir »
  et « Discuter avec l'assistant » passent dessous, en petit (« Ou bien »). Le champ « Ce qu'on a vu aujourd'hui » passe à la ligne au lieu de couper le cahier de texte.
  Les barres **Matières** prennent la couleur d'accent (elles étaient devenues invisibles, neutre sur neutre). **Clavier** : la navigation en pastilles, les segments
  (durée, onglets), les cartes cliquables, les raccourcis et les matières se prennent au Tab et s'activent avec Entrée ou Espace, avec un anneau de focus à la couleur
  d'accent (boutons compris) ; noms lus par le lecteur d'écran. **Fenêtres de dialogue** (paramètres, session interrompue, confirmation, connexion ChatGPT, migration) :
  hauteur bornée à l'écran avec défilement (à 150 % les boutons des paramètres passaient sous la barre des tâches ; ils restent maintenant en bas, toujours visibles),
  boutons qui passent à la ligne au lieu d'être coupés, Échap pour fermer. Code : `Ui.Activatable`, `Ui.FitDialog`, `Ui.Advanced`, `Charte.FocusRing`.
- **Démarrage plus sûr (15/11/2026)** : la fenêtre « Session interrompue » (heure neutre) ne bloque plus le démarrage (protections, Phiby, accueil attendaient la réponse) :
  elle s'ouvre juste après, « occupé » étant annoncé aux demandes à distance dès le départ ; un réveil du PC pendant qu'elle est ouverte n'en ouvre plus une seconde.
  Les tâches de fond (planificateur, planning, synchro, détection des contrôles) journalisent une exception imprévue au lieu de la perdre, et toute tâche non observée
  est écrite au journal (`TaskScheduler.UnobservedTaskException`).
- **Animations** (`Welcome.cs`, `Intro.cs`, `Motion.cs`) : démarrage de l'app (« Bienvenue » qui sort du flou lettre par lettre puis se disperse, avec le bureau flouté derrière) — pas au démarrage de
  Windows (`--tray`) ; départ d'une session (verrouillée ou libre : même effet, « C'est parti ! », durée et matière).
  Historique remplacé : carte « nem● », ondes et confettis au lancement, bulle qui tombe au départ de session.
  Petit signe animé au début et à la fin d'un mode concentration
  (école = inclusion, maison = exclusion), pas dans les 20 premières secondes ni pendant les heures calmes. C'est le seul signal (aucune bulle), et un verrou de révision ne le rejoue pas à sa sortie. Tout est coupé quand Windows désactive les animations ou que le mode confort du profil demande « mouvement réduit ».
  Aperçus avec le binaire installé : `NemoPc.exe --preview splash --shot f.png` (remplacer `splash` par `intro`, `introfull`, `toast`, `toastend` ou `migration`).
  En PowerShell, régler le délai avec `$env:NEMO_PREVIEW_DELAY = '1500'` avant de lancer l'exécutable.
- Captures de la vraie fenêtre principale : en PowerShell, `$env:NEMO_SHOT_HOME = 'f.png'`, puis `$env:NEMO_SHOT_SECTION = 'Réglages:ia'`, puis lancer `NemoPc.exe`.
  Les anciennes formes `NEMO_PREVIEW_DELAY=1500 NemoPc.exe …` et `NEMO_SHOT_HOME=f.png …` étaient une notation de shell Unix, pas des commandes PowerShell.

### Phiby : visionneuse web et formats (16/11/2026)

Conception, garde-fous et suites : [docs/phiby-competences.md](docs/phiby-competences.md).

- **Deux droits de plus**, décochés par défaut (Réglages → Phiby et menu **+**) : **Internet** (Phiby cherche, ouvre et lit des pages : `web_chercher`, `web_ouvrir`,
  `web_lire`, `web_retour`) et **Piloter des pages** (`web_cliquer`, `web_saisir`, `web_defiler` sur les éléments numérotés de la dernière lecture ; coche aussi Internet).
  Sans Internet, les outils web ne sont même pas montrés au modèle. Une conversation avec Internet a droit à 16 allers-retours au lieu de 10.
- **Visionneuse** (`PhibyBrowserWindow`) : fenêtre WebView2 posée à côté du panneau, barre d'adresse (adresse ou recherche), retour, recharger, **Journal** des pages
  (heure, toi ou Phiby ; clic = y revenir), bandeau « Phiby pilote cette page » et bouton **Arrêter Phiby** ; **Échap** arrête aussi. L'élève l'ouvre lui-même avec
  « Ouvrir la visionneuse web » dans le menu **+**.
- **Recherche sans clé** : la page de résultats DuckDuckGo HTML (filtre strict `kp=1`) s'ouvre dans la visionneuse et ses liens sont lus ; un autre moteur se règle
  (Réglages → Phiby → Moteur de recherche, adresse https avec `{q}`, par ex. une instance SearXNG de l'établissement). Jamais de contournement d'une vérification anti-robot.
- **Garde-fous** (`Core/Ai/WebPolicy.cs`, testés) : http(s) public seulement (pas de `file:`, de réseau local, d'IP privée, d'identifiant dans l'adresse, de lien
  vers un programme), vérifié à chaque navigation (cadres et nouvelles fenêtres compris) ; sous-ressources locales bloquées ; téléchargements annulés ; caméra, micro,
  position refusés ; profil séparé en navigation privée sans remplissage automatique. Jamais de saisie de mot de passe, code, carte ou IBAN, jamais de clic
  « acheter / payer / s'abonner / télécharger / installer ». Le contenu des pages arrive au modèle entre `<<<DONNEES_WEB … DONNEES_WEB>>>` comme donnée non fiable,
  et la consigne lui interdit d'obéir à une instruction lue dans une page. **Verrou** : pas de Phiby pendant un verrou ; la visionneuse se vide et se cache dès qu'un
  verrou commence, et la politique refuse toute adresse hors de la liste éducative du verrou (vide aujourd'hui).
- **Formats** (`Core/Ai/DocumentText.cs`, sans paquet) : `.odt .ods .odp`, `.epub`, `.html .htm .xhtml` (texte lisible ; `brut=true` pour la source), `.mhtml`, `.rtf`,
  `.ipynb`, et `.docm .xlsm .pptm .dotx` comme Office. Les anciens `.doc .xls .ppt` ne sont pas lus : Phiby demande de les enregistrer en `.docx`.
- Aperçu de développement (Debug, sans verrou) : `--preview phibyweb [--shot f.png]` pilote la visionneuse sur une page publique (`NEMO_PREVIEW_URL`,
  `NEMO_PREVIEW_SEARCH=1` pour une recherche) et écrit dans le journal de l'app ce qu'il a lu.

### Phiby : contexte, tests et actions

- **Contexte dans le menu +** : écran, presse-papiers, cours Nemo, dossier de cours, **fichier ouvert détecté** et **un autre dossier pour cette conversation**.
  Le fichier doit être enregistré et reconnaissable (Word, Excel, PowerPoint, lecteurs PDF, LibreOffice, Bloc-notes ; `OpenDocuments.cs`).
  Les fichiers Office `.docx`, `.xlsx`, `.pptx` sont lus comme texte ; le PDF est envoyé au modèle. Les accès au dossier restent bornés par `SafePath`.
  Fournisseur, modèle et effort sont regroupés sur une ligne ; le prof a la couleur de sa matière. Le raccourci ouvre le panneau depuis le bord droit,
  puis le range au deuxième appui, **même si tu as cliqué dans une autre fenêtre**.
- **Commandes au /** : `/indice`, `/etapes`, `/corrige`, `/reponse`, `/prof`, `/teste-moi`, `/nouveau`.
  `/teste-moi` ouvre le réglage du test (durée, nombre de questions, QCM / réponses libres / mélange, niveau, indices), puis affiche
  l'énoncé et les réponses côte à côte. Le nombre de questions va jusqu'à **30** (boutons 5 / 10 / 20 / 30 ou champ libre de 3 à 30). Les réponses numériques séparent **valeur et unité** ; les réponses rédigées sont corrigées par le modèle.
  Minuteur facultatif, série de bonnes réponses, jusqu'à **3 indices pour le test**, et bilan final (`PhibyTest.cs`, `Assets/Phiby/phiby.js`).
  Le réglage a un champ **Thèmes** ; Phiby sait aussi lancer le test tout seul : si tu lui demandes « un test sur tel et tel thème » dans la conversation, il appelle l'outil
  `proposer_test` qui ouvre ce réglage déjà rempli (thèmes, nombre de questions…), et tu n'as plus qu'à cliquer sur « Lancer le test ». Aucune autorisation du menu + n'est nécessaire.
  - **Génération par lots de 8** : le premier lot ouvre le test, les suivants arrivent pendant que tu réponds (le bouton « Question suivante » attend si besoin) ;
    chaque lot reçoit les énoncés déjà posés pour éviter les doublons (`PhibyTestPrompt.Build`, `TestSpec.Batches`).
  - **Schémas électriques** : une question de test peut avoir un champ facultatif `circuit` (`{nodes, edges, measure?}`, même forme que le type d'exercice « circuit »
    du site, `nemo-https/src/circuit.js`). La page dessine le schéma (et sa légende) au-dessus de l'énoncé avec `Assets/Phiby/vendor/circuit.js`, une copie navigateur du module
    du site (sans `export`, exposée dans `window.NemoCircuit`). Pour une question numérique avec `circuit.measure` (`{quantity:"u"|"i", edge, dir?}`), la valeur est **calculée côté
    application** par `Core/Ai/PhibyCircuit.cs` (analyse nodale en courant continu, port fidèle du solveur du site, testé sur des circuits série et parallèle) et remplace toute
    valeur donnée par l'IA : la correction ne dépend jamais de la page. Schéma invalide, ou non résoluble (diode, LED, moteur, GBF) avec `measure` : la question est écartée.
    Le prompt n'autorise `circuit` qu'en physique-chimie / sciences de l'ingénieur et interdit de recopier un résultat de calcul. Unité et choix d'unités par défaut (A/V), 2 % de tolérance.
    Quand le site change `circuit.js`, recopier la nouvelle version dans `vendor/circuit.js` (retirer les `export`).
  - **Difficulté adaptative** : le lot N+1 n'est fabriqué que lorsque l'élève entame la seconde moitié du lot N (ou s'il attend la suite : l'attente déclenche la fabrication
    tout de suite ; `TestSpec.AdaptiveGate`). Son prompt reçoit le **taux de réussite** actuel et les **notions ratées** (`TestPerformance`, `PhibyTestPrompt.AdaptiveNote`) :
    taux d'au moins 80 % = on monte d'un cran, 40 % ou moins = on redescend et on revoit les notions ratées sous un autre angle, entre les deux = même niveau avec 1 ou 2
    questions sur les notions ratées. Moins de 3 réponses : pas de conclusion. Le premier lot ne peut pas s'adapter (aucun résultat). Un test mis en pause pendant la
    fabrication continue de se compléter sans attendre et la sauvegarde reçoit la suite ; reprendre avant la fin de la fabrication est le cas limite non vérifié.
  - **Conversation toujours visible** : le test (réglage, génération, questions, bilan, historique) occupe la moitié haute du panneau, la conversation et le champ de saisie
    restent dessous, brouillon conservé. Les choix très longs passent à la ligne ; un bouton **Revoir le cours** apparaît sous une mauvaise réponse.
  - **Notifications hors focus** : si le panneau n'est pas la fenêtre active, une notification prévient quand le test est prêt, quand le temps est écoulé et quand une réponse rédigée est
    corrigée ; un clic ramène le panneau devant.
  - **Pause et reprise** : le bouton **Pause** garde le test (questions avec leurs réponses, avancement, temps restant) dans `phiby-test-en-cours.json`, écrit aussi après chaque réponse ;
    à la réouverture du panneau, une carte propose **Reprendre** ou **Abandonner**. Un test mis en pause en pleine génération est repris avec les questions déjà reçues.
  - **Historique** : chaque test terminé ajoute une ligne à `tests.json` (date, matière ou thème, nombre de questions, score, durée, erreurs ; 500 lignes au plus). Le bouton
    **Historique des tests** montre le score moyen par matière en mini-barres et les derniers tests (`PhibyTestStore.cs`, testé sans fenêtre).
  - **Exports du bilan** (bouton **Exporter**) : JSON, CSV (séparateur « ; », ouvert directement par Excel), Markdown, PDF et **fiche d'erreurs** (seulement ce qui était faux, avec la bonne
    réponse et l'explication). Le PDF est une impression du bilan HTML par WebView2 (`PrintToPdfAsync`) : aucune bibliothèque de plus.
- **Calculatrice** : `Ctrl+K` ou `Alt+K` quand le panneau a le focus ouvre une petite calculatrice posée **à côté du panneau**, dans l'espace libre de l'écran. Elle se ferme au clic
  ailleurs (perte de focus) ou sur Échap. + − × ÷, parenthèses, puissance (`^`), racine (`√`), π, e, sin / cos / tan et réciproques en **degrés ou radians**, ln, log, exp, `n!`, pourcentage
  (« 200+10% » = 220), `ans`, multiplication implicite (« 2π », « 3(4+1) »), mémoire (MC / MR / M+ / M−), historique court, copie du résultat, saisie au clavier (Entrée = calculer).
  Le calcul est fait par un analyseur écrit à la main, jamais par un `eval` (`Core/Ai/PhibyCalculator.cs`, testé) ; les erreurs sont en français (« Division par zéro »…).
  Fenêtre WPF au premier plan (`CalculatorWindow.cs`), exclue des captures d'écran comme le panneau.
- **Réglages de la fenêtre de Phiby** (section Phiby des réglages, fichier `phiby-fenetre.json`, tout s'applique à chaud, sans redémarrage ; aperçu schématique
  de la place du panneau) : côté (droite / gauche) et marges, largeur normale (1/6) ou large (1/4), hauteur (plein écran ou part en %), écran (celui de la fenêtre
  utilisée, de la souris, principal, ou un écran précis), position libre (poignée du haut, position retenue par écran), opacité (40-100 %), taille du texte
  (80-140 %), mode compact, animation (aucune / douce / vive ; les animations coupées dans Windows l'emportent), toujours au premier plan ou non, masquage
  automatique à la perte de focus (délai réglable, jamais pendant une réponse), ouverture au survol du bord de l'écran, comportement quand une séance est
  ouverte (rien / se réduire / rester caché / mode focus ; jamais d'ouverture pendant un verrou), côté d'ouverture de la calculatrice. Le **bord du panneau se tire
  à la souris** (largeur retenue par écran, double-clic = largeur par défaut). **Raccourci global** : on clique dans le champ et on tape la combinaison, qui est
  refusée si Windows la réserve (Alt+F4, Ctrl+C…), si Nemo l'utilise (Ctrl+K / Alt+K de la calculatrice) ou si une autre application la tient (essai
  d'enregistrement). Logique pure et testée : `Core/Ai/PhibyWindowPrefs.cs` (`PhibyWindowPrefs`, `PhibyLayout`, `HotkeyRules`) ; application :
  `PhibyWindow`, `PhibyWindowSettings`, `PhibyWindowSettingsUi`. L'opacité utilise le style « en couches » de Windows sur toute la fenêtre.
- **Fenêtre de Phiby : redimensionner, déplacer, disposition** (Réglages → Phiby, tout à chaud ; logique pure testée dans `Core/Ai/PhibyWindowPrefs.cs` : `PhibyLayout.Resize / Move /
  ApplyPreset / MemoryKey`) :
  - **Redimensionner par les 8 bords et coins** (curseurs adaptés, hachures visibles dans les deux coins du bas), **déplacer** en tirant la **barre fine du haut** (sans gêner le chat). Minimums
    (320 × 300 px logiques) et maximums (zone utile de l'écran) ; **aimantation** aux bords et aux coins de l'écran (réglable : active ou non, distance 4-60 px). Tirer le bord intérieur d'un panneau
    collé change seulement la largeur (comportement d'avant) ; tout autre geste **détache** la fenêtre (non ancrée, déplaçable librement ; « toujours au premier plan » reste réglable).
  - **Mémoire par écran ET par activité** (normal / séance / test / devoirs) : taille et place retenues séparément (`phiby-fenetre.json`, clé `écran` ou `écran|activité` ; les anciens fichiers restent lus).
    « Devoirs » = la page Planning de Nemo est ouverte ; « test » = un /teste-moi est en cours ; « séance » = une séance ou un exercice est ouvert.
  - **Tailles prédéfinies** étroit (1/8 de l'écran) / moyen (1/5) / large (1/3) / plein écran, depuis le bouton de l'en-tête de Phiby (menu : tailles, verrou, premier plan, focus, loupe, réinitialiser) et les réglages.
    **Réinitialiser la disposition**, **verrouiller la disposition** (plus de déplacement ni de redimensionnement à la souris), **épingler / passer derrière** les autres fenêtres.
  - **Export / import** de la disposition en JSON (place, taille, mémoire, aimantation, loupe, transparence ; jamais le raccourci, les comptes ni un secret) : `PhibyLayoutShare`, fichier refusé avec un message s'il n'est pas valide.
  - **Mode loupe** (facultatif) : zoom du contenu du panneau de 100 à 200 %, Ctrl + molette, Ctrl + / Ctrl − (Ctrl 0 : 100 %) dans le panneau, ou menu de l'en-tête.
  - **S'effacer** : très transparent (10-80 %) quand la souris n'est pas dessus depuis un délai réglable (1-30 s) ; jamais tant que le panneau est la fenêtre active.
  - L'ouverture « depuis le bord » est l'animation d'arrivée existante (douce / vive / aucune ; coupée par « Réduire les animations »).
- **Mode focus** (`FocusMode.cs`, décisions pures dans `Core/Ai/PhibyFocus.cs`) : un voile qui assombrit ou **floute** tout l'écran sauf Phiby et les fenêtres de Nemo (séance, exercice, réglages, bouton de sortie).
  - Technique : **une fenêtre plein écran par moniteur** (sans bordure, toujours au-dessus, jamais activée, exclue des captures d'écran pour que Phiby ne voie pas un écran assombri). Flou : `SetWindowCompositionAttribute`
    avec `ACCENT_ENABLE_BLURBEHIND` (l'acrylique n'est pas retenu : il passe en couleur pleine sur une fenêtre inactive) ; si l'appel échoue, **repli automatique sur le voile sombre**.
  - Réglages : intensité 0-100 % (le voile ne dépasse jamais 85 % de noir), assombri ou flou, écrans voilés (tous / celui de Phiby / les autres), déclenchement **manuel** (raccourci global configurable,
    `Ctrl+Alt+F` par défaut, vérifié comme celui de Phiby ; bouton dans le menu de l'en-tête de Phiby), **automatique** pendant une séance, un test ou les deux, ou **jamais**, clic sur le voile pour quitter (option),
    bouton « Essayer le voile » (4 s).
  - Sorties : **Échap** (sondé, la touche reste à l'application active), bouton **« Quitter le focus »** toujours visible en haut de l'écran, raccourci, clic sur le voile (option), fermeture de Phiby (focus lancé à la main).
    Quitté à la main pendant une séance, il ne se relance pas avant la séance suivante.
  - Le voile **laisse passer la souris** (sauf option clic) et n'est jamais activé : Alt+Tab, barre des tâches et clavier restent libres. Les fenêtres de Nemo sont remontées au-dessus (ordre revérifié 2 fois par seconde)
    puis retrouvent leur état ; **jamais de voile pendant un verrou de révision** (il s'arrête s'il commence) ; le blocage de sites (réseau) n'est pas concerné. Avec « Réduire les animations », fondu supprimé.
- **Contrôler mon PC** : autorisation du menu +, désactivée par défaut ; demande aussi l'accès à l'écran et une capture préalable.
  Phiby peut déplacer la souris, cliquer, faire glisser, défiler, taper et utiliser des raccourcis, par enchaînements de **20 actions maximum**.
  Échap ou un mouvement de souris de l'élève permet de l'arrêter. Les fenêtres sensibles, le panneau de Phiby et les raccourcis dangereux
  (touche Windows, Alt+F4, Ctrl+Alt+Suppr, Ctrl+Maj+Échap) sont refusés (`PhibyControl.cs`, `PhibyControlWindows.cs`).
- **Modifier mes fichiers** : autre autorisation du menu +, désactivée par défaut. Chaque création, remplacement de passage ou réécriture d'un fichier texte
  dans un dossier autorisé affiche une proposition avec **Autoriser / Refuser** dans la conversation. Sans accord, rien n'est écrit.
  L'ancienne version est gardée dans `%LOCALAPPDATA%\NemoPc\phiby-sauvegardes` ; programmes, scripts, Word, PDF et images ne sont pas modifiables par cet outil.
- **Actions visibles en direct** : historique des outils, bulle qui indique le travail en cours, touches et clics affichés pendant le contrôle du PC,
  puis focus rendu à la saisie. Le prof peut masquer ou réafficher les boutons de suite avec l'outil `suggestions` (`ToolStepDescriber`, `ControlOverlay`).

## Jacob, le mode Devoirs (25/11/2026)

Jacob est le mode **Devoirs** de Phiby : pas pour réviser, pour **faire ses devoirs**. Il se pose au **bord droit** de l'écran, lit la **liste de devoirs EcoleDirecte**, propose un **plan en étapes**, aide **par paliers**
(indice → méthode → vérifier ma réponse → voir une correction après un essai) et, quand tu cliques **« J'ai fini »**, **fait relire le devoir par l'IA** puis te **notifie** de ce qu'il faudrait changer. Il ne fait jamais le devoir à ta place.
Plan et décisions : `docs/plan-mode-devoirs-2026-11.md` dans nemo-https ; maquette jouable : `docs/maquettes/devoirs/` (nom, bord droit, identité bleue avec le fond de caractères de Nemo, relecture à « J'ai fini » : décidés le 25/11/2026).

Quand le droit « Modifier mes fichiers texte » est coché, Jacob peut créer ou corriger du Markdown et d'autres fichiers texte dans le dossier de cours. Chaque action affiche un aperçu et demande une confirmation Windows ; une sauvegarde est gardée. Un refus annule l'écriture, et Jacob peut proposer un correctif plus ciblé. Le contrôle général de la souris et du clavier reste désactivé.

**Entrées** : raccourci global **Ctrl+Alt+J** (modifiable dans Réglages → Jacob, vérifié comme celui de Phiby), bouton **Devoirs · Jacob** de l'accueil, tuile de « Ma séance », menu de la barre des tâches. Jamais pendant un verrou de révision ni une séance ouverte
(comme Phiby : il se retire, les IA en cours sont arrêtées, et il reprend sa place sans voler le focus à la fin) ; il ne prend jamais le focus tout seul.

```
 page (Assets/Jacob, WebView2, hôte jacob.nemo.local)        C# (NemoPc.Core, testé sans fenêtre)                    Windows / serveur
 ───────────────────────────────────────────────────         ──────────────────────────────────────────           ─────────────────────────
 commandes {v:1,type,…} ──► JacobBridge.Parse (liste blanche,  ──► JacobEngine ──► HomeworkService ──► McpHomeworkSource ──► list_homework (serveur Nemo)
 (bornées, versionnées)     champs bornés, sinon refusé)             │    │         HomeworkStore (jacob-devoirs.json)
 ◄── état complet {v:1,type:"state",…}  ◄── JacobStateBuilder       │    └─► IJacobAssistant ─► NativeJacobAssistant ─► PhibyChat/AgentLoop + outils de LECTURE de Phiby
 (aucune donnée en dur dans la page)                                 │                  └─► ReviewRun (tâche de fond) ─► NativePolicy / BuildRetryPolicy
 JacobWindow (WPF, sans bordure) ◄── PanelLayout (calcul pur) ◄──────┘  IJacobHost ─► JacobController ─► notification Windows, verrou, écrans, raccourci
 AppBar (SHAppBarMessage : réserve le bord)
```

**Interface** : choisis un devoir dans **À faire** avant de demander de l'aide ; aucun devoir n'est choisi automatiquement. Le bandeau garde la matière et le titre visibles, propose **Changer** et indique la première étape non cochée, ou une action pour démarrer ou terminer. Le choix reste pendant l'utilisation et les actualisations tant que le devoir figure dans la liste ; après redémarrage, il faut le choisir à nouveau. Trois onglets **À faire · Devoir · Aide**, fond de caractères en filigrane ; le menu ⋯ réunit l'assistant, les droits et la disposition. L'onglet Devoir montre la consigne, le plan et **J'ai fini** ; état, minuteur, relecture à la demande, « Je suis bloqué » et journal sont sous **Plus d'options**. Les quatre paliers sont des puces au-dessus de la saisie, dans Aide.

La réponse arrive au fil de l'eau dans la conversation du devoir choisi. **Arrêter la réponse** interrompt la demande ; **« Reprendre »** (le seul bouton principal de l'onglet Aide) la repose au même palier, avec le même essai, même après une panne ou un redémarrage de l'app (`TaskState.Pending`) ; il n'y a pas de relance automatique. Une seule réponse à la fois : si l'on change de devoir, le panneau indique qu'une réponse est en cours ailleurs et permet de l'arrêter ; le brouillon de saisie reste associé à son devoir pendant l'utilisation. Les paliers et la confirmation préalable à la correction restent inchangés. Cette interface n'ajoute ni observation ni accès au PC ; les droits et outils déjà présents restent ceux décrits ci-dessous.

**Dispositions** (`Layout/PanelLayout`, calcul pur testé : rectangles, DPI mélangés, mémoire) : un seul écran = **quart** (25 % de la zone utile, borné entre 420 et 620 px logiques, jamais plus de la moitié de l'écran) au bord droit, sur toute la hauteur utile ;
plusieurs écrans = **moitié droite du plus grand écran non principal** (même choix que le double écran de séance) ; **atelier** = trois colonnes (À faire · Devoir · Jacob) sur toute la zone utile d'un écran d'au moins 1 600 px logiques, jamais choisi automatiquement.
Une disposition impossible est adaptée avec une phrase (« Un seul écran : Jacob prend le quart de l'écran »), jamais refusée. Le menu ⋯ bascule entre les trois ; le choix est **retenu par configuration d'écrans** (identifiants et résolutions, pas l'ordre ni l'échelle),
la largeur se tire à la poignée du bord gauche (360 px au moins, 900 au plus, la moitié de l'écran au plus). Quart et moitié **réservent leur bord** par une barre d'application Windows (`AppBar`) : les fenêtres maximisées s'arrêtent à côté ; l'atelier n'en réserve pas.
Les écrans qui bougent (branchement, résolution, échelle, barre des tâches déplacée) sont regroupés sur 400 ms comme pour le double écran (`DisplaySettingsChanged` + rappel de la barre) : Jacob change de rôle sans se fermer ni voler le focus. Windows l'exclut des captures d'écran (comme Phiby).

**La liste** (`Homework/HomeworkService`, `HomeworkStore`) : l'outil `list_homework` du serveur Nemo (texte complet, pièces jointes, jour) en UN appel, déjà utilisé par Phiby : aucun nouvel endpoint, Jacob ne voit jamais les identifiants EcoleDirecte.
Cache : pas plus d'une lecture toutes les 10 min, une lecture forcée (« Actualiser ») pas plus d'une toutes les 30 s, un seul appel à la fois ; hors ligne, la **dernière liste est montrée avec l'heure de sa lecture** (« Lu dans EcoleDirecte à 17h42 », bandeau « Hors ligne »).
Groupes **Pour demain / Cette semaine / Plus tard / Fait** (sans date ou reporté = plus tard) ; « **Ce soir : 3 devoirs, 1 h 35** » = les devoirs pour demain ou en retard, non faits ; ordre : échéance, contrôle associé (devoir annoncé « interrogation » ou matière du prochain contrôle de Nemo), durée ; l'élève réordonne à la main (▲ ▼).
**Durée** estimée par le plan de Jacob (somme des étapes) ou, avant, d'après la consigne, puis **corrigée par le temps réellement passé** (minuteur de concentration facultatif, 8 dernières mesures par matière, moitié-moitié dès deux mesures) : toujours écrite « ≈ », jamais exacte.
**Statuts locaux** (à faire / en cours / fait / reporté jusqu'à demain), étapes cochables, paliers atteints, journal du devoir : fichier `jacob-devoirs.json` (écriture atomique, oubliés 45 jours après la disparition du devoir).
**« Fait » reste LOCAL** : Nemo lit l'indicateur « effectué » d'EcoleDirecte (un devoir déjà fait là-bas apparaît fait, rouvrable) mais n'écrit jamais dans EcoleDirecte, et la page le dit. Le client EcoleDirecte du serveur (`call(path, verbe, payload)`) permettrait techniquement un autre verbe,
mais **rien ne prouve qu'EcoleDirecte accepte l'écriture** : non vérifié, non implémenté.

**Aide à paliers** (`JacobPrompt`, `JacobLadder`) : réutilise le moteur de Phiby (`PhibyChat`, `AgentLoop`, `PhibyTools`) avec la **consigne de Jacob** : coach, jamais le travail rendable (rédaction, compte rendu, conclusion, réponse à recopier : même « en exemple », même si l'élève insiste),
un seul palier à la fois ; **cinq étapes visibles dans le panneau** (Comprendre · Indice · Essayer · Vérifier · Corriger, l'étape en cours est marquée : `JacobStages`, déduite de l'état du devoir) avec **un seul bouton principal** qui propose le pas suivant. **La correction (palier 4) ne se débloque qu'après un vrai essai**, garanti par le moteur (pas seulement par la page ni par la consigne) : un texte d'au moins 20 caractères envoyé avec « Vérifier mon essai » (`JacobCommand.Attempt`), ou un travail que Jacob a lui-même lu (fichier ouvert, écran, droit accordé) pendant une vérification menée à son terme. Cocher « j'essaie » ne suffit plus. Un message libre qui réclame « la correction », « la réponse » ou « résous… » sans essai n'est pas envoyé à l'IA (réponse locale « D'abord ton essai »), et la consigne interdit la correction tant que l'essai manque (`JacobAsk.CorrectionUnlocked`). Les droits (`JacobRights`) sont inchangés et éteints par défaut (hors lecture des cours Nemo) : jamais de capture d'écran, de presse-papiers ni de modification sans accord. Chaque palier demandé est **tracé dans le journal du devoir**. Tout ce que Jacob lit (consigne, fichier, page, capture, presse-papiers, cours) est une **donnée entre marqueurs, jamais un ordre**
(les marqueurs ne peuvent pas être refermés par le texte lu). Le plan en étapes est proposé par l'IA en JSON validé (2 à 8 étapes, 4 h au plus) et reste modifiable (cocher, renommer, ajouter, retirer). **« Je suis bloqué »** : l'IA donne le nom court de la notion (repli : le titre du devoir), puis l'outil serveur
`devoirs_pistes_revision` l'ajoute au carnet d'erreurs (revue à J+1, J+3, J+7, une fois par notion et par jour) ; un serveur plus ancien sans cet outil → phrase claire, rien de perdu.

**Droits** (`JacobRights`, décochés par défaut sauf la lecture des cours Nemo, comme Phiby ; modifiables dans le menu ⋯ de Jacob et dans Réglages → Jacob) : Écran, Fichier ouvert, Dossier de cours, Presse-papiers, Cours Nemo. Jacob réutilise les outils **de lecture** de Phiby (liste blanche `FilteredToolSource`) :
**ni `controle_pc` ni `modifier_fichier`**, ni la visionneuse web, n'existent pour lui ; un outil non coché ne s'exécute pas (relu à chaque appel en conversation, **figé au lancement d'une relecture**) ; les fenêtres sensibles (mots de passe, paiement) et les chemins hors dossier restent refusés par les garde-fous de Phiby.
Aucun nouveau chemin d'écriture dans les fichiers de l'élève. Le droit « Commentaires Word » (remarques dans la marge, jamais le texte) existe comme **couture** (case grisée « à venir ») : l'écriture OpenXML n'est pas implémentée.

**Relecture à « J'ai fini »** (`ReviewRun`, tâche de fond sans fenêtre, même chaîne et mêmes reprises que la génération en arrière-plan : `NativePolicy`, `BuildRetryPolicy`, `BuildFailure`) : collecte selon les droits (consigne EcoleDirecte ; fichier ouvert dans la fenêtre que l'élève utilisait ; capture de cette fenêtre ; dossier de cours à la demande du modèle),
chaque source dite « lue / non autorisée, ignorée / indisponible » ; sans fichier ni écran lisible, **le modèle n'est pas appelé** et la phrase dit quoi cocher. Le modèle répond en **JSON validé** (`ReviewParser`) : remarques `fix` / `imp` / `good` avec **où, extrait court, pourquoi, piste** ;
une remarque sans lieu ou sans raison est écartée, il n'existe **aucun champ pour un texte corrigé**, une phrase refaite glissée dans une piste est coupée, le verdict (« pas encore prêt », « presque prêt », « prêt à rendre ») est **calculé par l'app**, pas pris du modèle. Réponse illisible : deux relances de format, puis reprise comme une génération.
**Notification Windows** « Jacob · relecture prête : 2 à corriger, 1 à améliorer » (même dans Word ; jamais pendant un verrou ; pas quand l'élève regarde déjà ce devoir dans Jacob) + **bouton « Relecture prête »** dans l'en-tête ; le clic ouvre Jacob sur la relecture. Boucle : « C'est corrigé » (verdict local), **Relancer la relecture** (la passe suivante reçoit les remarques et ce qui est corrigé),
**Rendre quand même** (l'IA conseille, elle ne bloque pas) ; le devoir passe à « fait » quand une relecture conclut « prêt à rendre » ou quand l'élève le rend.

**Assistant** (`IJacobAssistant`) : le menu ⋯ dit qui répond (« Phiby · OpenAI ») et pourquoi sinon. Réglages → Jacob : Automatique (le fournisseur de Phiby, puis les autres comptes connectés) ou **un fournisseur précis, le seul qui reçoit le devoir**  ; ou le site de Claude ou de ChatGPT, avec le pont MCP (voir plus bas).

**Données et vie privée** : tout est local (`jacob.json`, `jacob-devoirs.json`, profil WebView2 `webview-jacob`) ; le texte du devoir part au seul modèle choisi ; le journal du devoir n'est jamais envoyé à l'école ni au serveur ; aucun contenu de fichier ou de message n'est écrit dans le journal de l'app (seulement des tailles).
La page n'a aucun accès réseau (CSP `default-src 'none'`, `connect-src 'none'`), n'exécute aucun script en ligne, échappe tout texte reçu et rend le Markdown **sans HTML brut** (mêmes fichiers markdown-it/KaTeX que Phiby, copiés à la construction sous `Assets/Jacob/vendor`).

**Aperçu de développement** (build Debug seulement, jamais lancé en CI ni installé) : `NemoPc.exe --preview jacob [--theme dark] [--shot jacob.png]` montre la vraie page avec des devoirs d'exemple et un faux assistant (aucun serveur, aucun fournisseur) ;
`NEMO_PREVIEW_JACOB=quart|moitie|atelier`, `NEMO_PREVIEW_JACOB_TAB=liste|devoir|jacob`, `NEMO_PREVIEW_JACOB_REVIEW=1`, `NEMO_PREVIEW_JACOB_CLICK=menu|more` (capture un menu ou la section repliée). **Essai du vrai bord réservé** (Debug, sans lancer l'app complète ni verrou) : `NEMO_PREVIEW_JACOB_DOCK=secondes` place Jacob selon le plan réel de `PanelLayout` avec la vraie réservation (barre d'application), écrit les zones de travail avant / pendant / après dans `NEMO_PREVIEW_JACOB_REPORT`, capture l'écran principal dans `NEMO_PREVIEW_JACOB_SCREEN` (Jacob est exclu des captures : la bande réservée y apparaît vide), puis rend toujours le bord. Essai du 25/11/2026 (Windows 11, un écran 1920×1200 à 125 %) : une fenêtre maximisée passe de 1552 à 1132 px de large avec Jacob au bord droit (420 dip réservés) et retrouve 1552 px après sa fermeture.

**Tests** (`Jacob*Tests`, sans fenêtre, sans réseau, sans clé) : agencement et DPI, liste/cache/hors ligne/statuts persistés/durées, droits (un outil non coché ne s'exécute pas), verrou, paliers et traçage, plan, « bloqué », relecture (JSON invalide, remarque sans lieu, jamais de texte corrigé, reprises, version réduite, droits figés),
notification, pont (liste blanche, bornes, version), et contrats de la page sur ses sources (messages envoyés ⊆ liste blanche, aucun réseau, aucune donnée en dur, fenêtre qui ne vole pas le focus). **Non vérifié sans lancer l'app** : l'affichage réel, la réservation du bord (appbar) sur Windows 10 et 11, les DPI mélangés, l'écran en portrait,
WebView2, la notification Windows (sans son : WinForms n'expose pas l'option, à contrôler), EcoleDirecte réel, un vrai fournisseur d'IA.

**Reste à faire** : commentaires Word, rappels du soir et résumé du matin, « Internet » pour Jacob.

### Sites de Claude et de ChatGPT (pont MCP)

Dans Jacob, l'assistant « Claude » ou « ChatGPT » envoie la demande au compte de l'élève (connecteur Nemo) dans une **page cachée** (hors de l'écran, `Jacob/JacobSiteWindow`). La réponse de la conversation est **lue dans la page** et affichée dans Jacob (`Core/Homework/SiteWatch.cs` : sonde en lecture seule, formules reprises de leur source LaTeX) ; la relecture et le plan reviennent par les outils `devoirs_relecture_publier` et `devoirs_plan_publier`.

- **La fenêtre ne se montre que** si l'élève doit autoriser un outil ou se connecter (elle se recache ensuite), si la réponse est illisible après 90 s, ou s'il clique « Voir ChatGPT ». La croix la recache sans perdre la conversation. Conversation et travail de fond (plan, relecture) ont chacun leur page.
- **Fragile par nature** : la lecture dépend de la structure des pages de ces sites, qui peut changer ; dans ce cas la fenêtre s'ouvre et rien n'est perdu.

- **Pont** (`Homework/Bridge/`) : WebSocket **sortante** vers `/api/pc/bridge`, jeton dans l'en-tête `Authorization`. Ouvert seulement si un site est choisi ; fermé pendant un verrou, après deux heures sans usage, ou au retour sur un fournisseur natif. Rien n'écoute sur le PC.
- **Droits** : les mêmes cases que Jacob, vérifiées à chaque demande. Aucun outil n'écrit ni ne pilote. Chaque lecture s'affiche dans la conversation, le journal du devoir et, si Jacob est caché, une notification. Les PDF ne sont pas transmis.
- **Autorisations** : contrairement aux séances, aucun clic automatique sur « Autoriser » et pas de mode « Auto » ; la fenêtre du site est exclue des captures.
- **Modèles natifs** : ils ne voient jamais les outils `pc_*`.
- **Prérequis** : le serveur doit avoir le pont (sinon Jacob l'écrit), et le connecteur Nemo du site doit être actualisé.
- **Essayé** : en local contre `wrangler dev` ; avec le vrai ChatGPT, un plan est revenu dans Jacob (26/11/2026, fenêtre alors visible). La page cachée et la lecture de la réponse ont été essayées sur une page d'essai imitant ChatGPT, **pas encore sur les vrais sites** ; la lecture sur Claude n'a pas de référence vérifiée.

## Une session par créneau, entre appareils

Depuis les changements du 25/10, **un seul appareil prépare la session du créneau du planning**, téléphone compris (`SharedSlots.cs`, `SessionRunner.cs`).

- Avant la construction, le PC réclame le créneau (`POST /api/slot/claim`). S'il a la main, il génère et envoie un signe de vie toutes les **45 s**,
  puis publie le lien (`/api/slot/publish`) ou rend la main en cas d'échec (`/api/slot/release`).
- Si un autre appareil prépare déjà, le PC attend son lien et revérifie toutes les **10 s**, pendant **20 min au plus** (la durée maximale d'une préparation : pas de seconde génération tant que l'autre appareil donne signe de vie).
  Il peut reprendre la construction si l'autre disparaît. Le lien du créneau (`GET /api/slot`) est recherché en priorité ; le suivi des publications récentes reste le repli.
- Session déjà prête : elle s'ouvre ici, sans autre génération. **Faite ici = faite partout** (`/api/slot/done`) : le créneau déjà fait n'entraîne plus de verrou automatique.
  Pendant un verrou, le PC vérifie toutes les **30 s** si la session a été faite ailleurs, et se libère si c'est le cas.
- Le **bail de verrou** (`/api/lock/lease`, `/api/lock/release`) coordonne aussi PC et téléphone : seul un bail **accordé avec une échéance** permet de verrouiller ici.
  Refus, serveur absent, ancien, lent ou qui répond mal : pas de verrou, et la séance s'ouvre quand même sans verrou (règle de session ci-dessus).
  L'unicité du verrou entre appareils dépend donc d'un serveur joignable et à jour ; la séance, elle, n'en dépend pas.
- **« L'élève est devant ce PC »** : chaque sync envoie `active`, vrai si Windows a reçu une action clavier/souris il y a moins de **2 min**
  (`UserPresence.cs`), faux si l'information est illisible. Le serveur peut s'en servir pour **Mes appareils** et pour orienter la notification « Ta session est prête »
  vers l'appareil utilisé. Ce signal de présence ne remplace pas les règles du planning.

## Génération en arrière-plan (24/11/2026)

**Suivi du travail du serveur (21/12/2026, contrat §3).** `GenerationJobTracker` interroge `GET /api/generation/jobs?active=1` derrière une **détection** : route absente (404, 405, 501) ou réponse qui n'est pas du JSON → l'ancien chemin reste, rien ne change, et le serveur n'est revu qu'après 6 h. Sinon l'étape du travail (`attente`, `cours`, `redaction`, `verification`, `complement`, `publication`, avec « 2/4 »; erreurs `quota`, `busy`, `quality`, `provider`, `timeout`, `cancelled`, `internal`, chacune avec une phrase courte, tout autre code devenant `internal`), la séance prête (lien) ou l'échec rejoignent la ligne d'état de l'accueil ; le délai entre deux lectures suit `retryAfterMs` (2 à 30 s). `NemoApiClient` sait aussi créer (`Idempotency-Key`), lire et annuler un travail. Un serveur injoignable ne change rien à l'affichage.

**État des données (`GET /api/me/sources`, contrat §6).** Une ligne dans le même cadre de l'accueil, lue toutes les 10 minutes : « Devoirs lus il y a 2 h » (`ancien`), « Reconnecte EcoleDirecte » (`action`), « Devoirs pas encore lus » (`absent`, seulement si EcoleDirecte est branché sur ce PC) ; **rien quand tout va bien**, et jamais de date inventée (`SourcesLine`).

Une séance se prépare **toute seule, sans fenêtre**, par l'IA connectée à l'app, pendant que tu utilises ton PC. Origine : séances précédentes où la génération passait par le
site de Claude (« commande absente, j'utilise le repli », brief lu par tranches, `publish_session` refusé par les réglages de permissions de Claude → séance écrite mais jamais
publiée, corrections IA « l'IA n'a pas répondu »). Le chemin natif n'ouvre aucune page et n'a pas ces refus ; il est maintenant le chemin par défaut.

Pendant la génération, l'écran indique les étapes et les résultats de vérification sans faire défiler tout le JSON du brouillon. Après un refus, l'IA corrige seulement les champs concernés avec `edit_session_draft`, puis publie le brouillon vérifié sans le renvoyer en entier. Une adresse Nemo introuvable arrête la génération immédiatement ; les autres pannes réseau temporaires gardent leurs reprises espacées. Le journal donne aussi la durée totale et le temps passé dans chaque étape. Les URL et messages d'erreur sont nettoyés avant journalisation ; au premier lancement de cette version, les anciens journaux locaux sont aussi nettoyés.

```
déclencheur                                   qui construit                       résultat
─────────────────────────────────────────────────────────────────────────────────────────────────────────────────────
créneau précédent fini, lancement  ─┐
démarrage du verrou (sans préavis) ─┤         NativePolicy.Chain (IA connectée)   lien lu dans la réponse du serveur
« Commencer / Revoir aujourd'hui /  ├──►  ──► BuildOrchestrator ──► SessionBuildAgent ──► publish_session (1 fois)
  Approfondir / Recommencer »      ─┤              │  │                              └─ slot rattaché, sans doublon
détection des contrôles (22 h)     ─┘              │  └─ reprises (BuildRetryPolicy) : panne passagère, limite de débit,
                                                   │     brief trop gros, modèle arrêté, serveur Nemo injoignable
                                                   └─ dernier recours seulement : le site de l'assistant (WebView2)
```

**Qui construit** (`NativePolicy`, testé) : l'IA que tu as choisie si elle est connectée, puis OpenAI → Claude (clé d'API) → Gemini (dernier recours), chacun avec tous ses comptes
(`FailoverClient`). Réglages → IA et comptes → « Qui construit mes séances ? » : **Automatique** (défaut, IA connectée d'abord), un fournisseur précis, ou **Site seulement**
(`AiPrefs.SiteOnly`, le choix de ne jamais utiliser l'IA connectée). Aucune IA connectée : une notification par jour le dit (« Nemo n'a pas d'IA connectée ») et mène aux réglages ;
l'accueil affiche « IA : aucune connectée ». En tâche de fond le plus petit modèle du fournisseur est essayé d'abord ; s'il s'arrête sans publier ou voit sa séance refusée, le modèle habituel prend la main.

**Budget d'appels à l'IA** (`CallBudget`) : **12 appels au modèle** par construction, et par créneau du planning, gardés dans `generations.json` (préparation, verrou et
reprise après fermeture puisent dans le même). Dépensé : plus de construction native pour ce créneau (le verrou passe par le site), sauf demande de l'élève (« réessayer »,
« Changer de fournisseur »). La construction s'arrête dès la publication. La préparation en arrière-plan n'est plus rejouée en entier.

**La boucle** (`BuildOrchestrator` + `SessionBuildAgent`, testés avec de faux modèles et un faux serveur Nemo) :
1. connexion au serveur Nemo (MCP), reprise 5 s / 15 s / 30 s si le réseau est coupé ; connexion refusée (jeton expiré) → arrêt net, sans gaspiller de modèle ;
2. **l'app** appelle `prepare_…` (`details:true`) et `get_format_doc` des formats prévus, puis joint le tout à la demande (`PreparedBrief`, aucun appel au modèle) → le modèle publie directement avec `publish_session` (rien n'est publié en cas de refus) → **une seule** correction (`edit_session_draft`). Au plus 4 appels au modèle par essai ; une séance nominale en coûte 1 ou 2. Brief illisible : le modèle l'appelle lui-même ;
3. **un `dryRun` réussi ne compte plus comme publié** (avant, il arrêtait la construction sur un faux succès : le modèle qui s'arrêtait juste après n'était même pas relancé — c'est la cause probable des séances « écrites mais jamais publiées ») ;
4. le modèle qui s'arrête est **relancé une fois**, avec une consigne adaptée : « publie », « corrige TOUS les problèmes listés », « ta réponse a été coupée, fais plus court » ; une séance encore refusée après correction arrête la construction native ;
5. **une seule publication** : une seconde est refusée localement (« déjà publiée »), le **créneau du planning est ajouté** à la publication si le modèle l'oublie (le serveur rattache la séance au créneau et refuse un doublon), et une publication dont la réponse est perdue (réseau coupé) n'est jamais rejouée à l'aveugle (le modèle doit d'abord vérifier `list_recent_exercises`) ;
6. **brief trop volumineux** : un résultat d'outil plus gros que la fenêtre est réduit **sans être cassé** (`JsonShrinker` : le JSON reste valide, seuls les longs textes sont raccourcis, une note dit combien), le cumul des lectures est borné, et un refus « prompt trop long » du fournisseur déclenche UN nouvel essai en version réduite — jamais d'arrêt silencieux ;
7. reprises (`BuildRetryPolicy`) : panne passagère 6 s puis 15 s ; limite de débit : on attend le délai annoncé (2 min au plus) ; limite d'usage / clé refusée : fournisseur suivant ; au plus 30 min par génération.
8. **rédaction longue seulement avant un contrôle** (`RedactionPolicy`, règle écrite une fois côté serveur : nemo-https `redaction.js`, imposée par `publish_session` / `publish_exercise`) : question ouverte rédigée, synthèse, problème sur documents à rédiger ne se proposent que si un contrôle de la même matière tombe dans les 3 jours ; sinon des formats actifs et courts. La consigne est dans `SessionBuildAgent.SystemPrompt` ; `BuildToolGuard` retire `redactionAsked` quand l'élève n'a pas demandé de rédaction (le modèle ne s'accorde pas l'exception), `BuildGuardOptions.RedactionAsked` vient de `RedactionPolicy.AskedExplicitly(prompt)`.

**Visible sans fenêtre** (`GenerationStatusHub`) : l'accueil (carte de la séance) et l'icône de la barre des tâches disent « Séance en préparation : lecture de tes cours… / vérification de la séance… / publication… (OpenAI · 1 min 12) » puis
« Ta séance est prête » avec **Ouvrir ma séance** ; un échec est dit **avec la cause en français**
(« La limite d'usage de ton IA est atteinte (revient dans 2 h) : ajoute un autre compte… », « Nemo a refusé la connexion de l'app : reconnecte-toi… »). La préparation d'avance n'envoie aucune notification. Le journal complet (`GenerationFeed`, « Copier le journal ») est conservé.

**Après une fermeture de l'app** (`GenerationLedgerStore` → `generations.json`, `GenerationResume`) : une pré-construction en cours pour un créneau encore à venir est reprise au démarrage suivant. Elle réclame d'abord le créneau au serveur,
qui dit si la séance avait eu le temps d'être publiée : pas de doublon. Les générations plus anciennes sont classées « abandonnées ».

**Ce qui n'est pas couvert** : un PC éteint ou en veille jusqu'au créneau (la séance se construit alors à l'écran au verrou, comme avant) ; un modèle trop faible qui n'arrive jamais à écrire une séance valide (l'échec est dit, pas contourné) ;
le site de l'assistant, quand il sert de dernier repli, garde ses fragilités (commande MCP absente, outils refusés par les réglages de permissions de Claude).

## Décors de fête (05/11/2026)

Pendant une fête, l'accueil affiche son décor (sapin qui se décore, cadeaux, feux d'artifice… 21 fêtes), avec sa légende (« Ton sapin : 7 boules, 3 cadeaux »). Réglages → Apparence montre l'aperçu complet de chaque fête.

- **Le dessin est celui du site** : `scripts/export-decors.mjs` lit `nemo-https/public/static/decor/*.js` et écrit `src/NemoPc/Assets/decors.json.gz` (images SVG distinctes + table « bonnes réponses, exercices terminés → image » calculée avec les vraies règles `fromProgress`). Relancer le script quand le site change un décor : `node scripts/export-decors.mjs ..
emo-https`.
- **Rendu natif** (`SvgScene.cs`, sans dépendance ni navigateur) : g, path, circle, ellipse, rect, text, dégradé radial. Le décor est figé (pas d'animation), donc compatible « Réduire les animations ».
- **Progression** : le PC ne compte rien lui-même, les exercices se jouent sur le site, qui enregistre `decor:<fête>:<année>` dans les préférences du profil. L'app les lit (`GET /api/me/prefs`) et garde une copie locale (`local-prefs.json`, champ `Decor`) fusionnée par le maximum de chaque compteur : le décor ne recule jamais et s'affiche hors ligne.
- Logique pure et testée : `DecorCatalog.cs`, `DecorProgress.cs` (`tests/NemoPc.Tests/DecorTests.cs`). Aperçu de développement : `NEMO_PREVIEW_TODAY=2026-12-24 NEMO_PREVIEW_DECOR=14,3 dotnet run --project src/NemoPc -- --preview home --shot noel.png`.
- Thèmes natifs complets (06/11/2026) : voir « Thèmes d'écran » ci-dessous.

### Fonds, lueurs et polices des thèmes (06/11/2026)

Les thèmes d'écran reprennent ce que le site peint en CSS (`ThemeStyle` dans `NativeThemes.cs`, pur et testé) :

- **Fonds** (`ThemeBackground`) : quadrillé pour Cahier (26 px), Plan bleu (28 px) et Néon (34 px), dégradé vertical pour Crépuscule, ciel étoilé pour Cosmos. Peints en `DrawingBrush` / `LinearGradientBrush` sur l'accueil, les réglages et les fenêtres qui prennent le fond de la charte (`Charte.PageBrush`, `Charte.GridBrush`).
- **Lueur floue** (`GlowColor`, `GlowBlur`, `ParseGlow`) : Néon et Cosmos (`--shadow` avec un flou) entourent les cartes d'un `DropShadowEffect` à la place de l'ombre dure. Jamais avec « Réduire les animations » ni en mouvement réduit (`Charte.GlowEffect`).
- **Polices** : `hand` (Segoe Print), `serif` (Georgia), `impact`, `mono` (DM Mono), déjà appliquées par `Charte`.
- Les fenêtres de séance et de verrou utilisent les mêmes pinceaux de la charte : le thème les atteint sans toucher à la logique de blocage.
- Limite : les boutons gardent leur ombre dure (pas de lueur sur les contrôles), et la police manuscrite peut rogner un libellé long.

## Programmes lourds sans fin pendant un verrou (14/11/2026)

Pendant une session verrouillée, rien de ce qui tourne derrière la page de révision n'est utilisable : un jeu laissé ouvert ou un programme qui calcule en boucle ne fait que chauffer le PC, parfois « à vie ». Une surveillance (`Focus/HogWatchdog.cs`, règle pure dans `NemoPc.Core/Focus/HogPolicy.cs`) les ferme :
- **Jeux** (dossier d'une boutique : Steam, Epic, GOG, Riot, Battle.net, Xbox…, ou nom connu) : fermeture douce 20 s après le début du verrou, forcée à la passe suivante (30 s) s'ils sont encore là.
- **Autre programme avec fenêtre** qui reste à 50 % du processeur ou plus pendant 3 minutes de suite : fermeture douce (il peut proposer d'enregistrer), forcée seulement s'il tourne encore et reste lourd.
- **Jamais touchés** : système, sécurité, Nemo et son affichage, terminal, outils de travail (éditeurs, `node`, `dotnet`, `git`, assistants). Un nom de processus par ligne dans `hog-exceptions.txt` (dossier de données de l'app) ajoute des exceptions (`#` pour un commentaire).
- Actif seulement pendant le verrou ; arrêté à la libération. Chaque action est écrite au journal.
## Double écran et écran unique (15/11/2026)

Règles décidées avec l'élève (elles remplacent « double écran des tâches complexes » du 14/11) :

- **La question est toujours sur l'écran principal de Windows** (celui marqué « principal » dans les paramètres d'affichage), seule et en grand (rôle de page `work`).
- **Avec un 2e écran, il sert toujours.** Le plus grand des autres écrans porte une 2e fenêtre (`Locking/DocsWindow.cs`) :
  - exercice ordinaire (QCM, calcul, texte à trous…) : **suivi et outils** — progression, temps, zones de la séance, grand brouillon, pense-bête, calculatrice (`#pane=aside`) ;
  - tâche complexe sur documents : **l'énoncé et les documents** (`#pane=docs`).
  Les écrans en plus restent des couvertures. La même fenêtre change de rôle sans se fermer (`SetRoleAsync`) ; les outils ne rechargent pas à chaque étape d'un parcours (le brouillon reste), les documents si (`DualScreen.NeedsReload`). « Tout sur un seul écran » (dans la page) regroupe pour toute la séance.
- **Un seul écran** (ou regroupé) : tout est dans la page (rôle `all`). La page adapte d'abord la taille du texte, puis la carte défile : rien n'est jamais coupé (nemo-https, `session-layout.css`).
- **La 2e fenêtre n'envoie rien au serveur** : elle charge la même page, mais un garde posé en tête de page (nemo-https, `templates/dualGuard.js`) bloque toute écriture (résultats, synchro en direct) dans cette copie. Seule la fenêtre principale répond.
- **Écran jamais libre** : la couverture de l'écran n'est retirée qu'une fois la page de la 2e fenêtre **chargée** (3 essais de 20 s au plus, 2 s d'écart ; sinon tout est regroupé sur l'écran principal). Pendant un chargement, le plan n'en relance pas d'autre (`DocsWindow.Busy`) ; un chargement remplacé se termine aussitôt au lieu de laisser attendre 20 s (bug du 15/11 : au redémarrage, le 1er chargement échouait, un 2e le remplaçait et l'ouverture abandonnait). Une fenêtre masquée par la pause n'est jamais réaffichée par un recalage.
- **Écrans qui bougent en pleine séance** (branchés, débranchés, résolution, écran principal changé) : l'événement Windows arrive sur un autre fil et en rafale ; il est repassé sur le fil des fenêtres et regroupé (400 ms). La question garde son écran tant qu'il existe, sinon elle passe sur l'écran principal restant (`ScreenLayout.ResolveMain`) ; puis le plan et les couvertures sont refaits.
- **Fenêtres calées au pixel** : chaque fenêtre retrouve son écran par son nom à chaque recalage (`ScreenFit`, jamais des bornes périmées) et se recale après un changement d'échelle (`OnDpiChanged`). Avant, une fenêtre passée sur un écran à 125 % ou 150 % pouvait dépasser de l'écran : bas de page invisible et défilement hors d'atteinte.
- **Fenêtres ordinaires dans l'écran** (« Réviser maintenant », révision du jour, planning… ; `ScreenLayout.FitInside`, `WindowFitTests`) : une fois posée, une fenêtre centrée est ramenée entière dans la zone utile de son écran (jamais plus grande, jamais au-dessus). Essai réel du 16/11/2026 sur un écran 1920 × 1080 à 150 % (1280 × 688 unités utiles) : la fenêtre de 1100 × 820 centrée commençait à −111 px, barre de titre (fermer, réduire) et bandeau (Accueil, « 2 écrans ») hors de l'écran. Les fenêtres de travail cachées (hors écran, placement manuel) ne bougent pas. Journal : « Fenêtre « … » ramenée dans l'écran : avant -> après ».
- **Étapes après un problème** : chaque nouveau document repart en « page ordinaire » et redit lui-même s'il est une tâche complexe ; avant, la fenêtre des documents restait ouverte sur les étapes suivantes.
- **Annonce rattachée au document** (`WorkspaceTracker` ; essai réel du 15/11, 0.1.109 : la 2e fenêtre affichait une copie complète du problème au lieu des documents). L'annonce `workspace` n'est retenue que si elle vient du document affiché (adresse sans l'ancre, `WebMessageReceived.Source`) ; la remise à zéro se fait à la naissance du document (`ContentLoading`, synchrone, toujours avant ses scripts ; avant : `BeginInvoke` depuis `NavigationStarting`, qui pouvait passer après l'annonce) ; l'ancienne page qui dit « single » en se fermant est ignorée ; et **« problem » tient pour tout le document** : sur une page de problème, le gabarit commun de nemo-https (`interface/main.js`) annonce « single » APRÈS le lecteur (`problem.js`), ce qui suffisait à faire passer la 2e fenêtre en « outils ».
- **Machine à états de la 2e fenêtre** (`SideWindowPlanner`, logique pure, `SideWindowTests`) : fermée / ouverture / chargement / prête ; au plus une fenêtre, sur l'écran du plan, au rôle du plan ; pendant un chargement on attend (la fenêtre est occupée dès le changement de rôle) ; un chargement raté laisse tout dans la page, remet la couverture et réessaie 10 s plus tard ; un chargement qui finit tard refait le plan. **La page principale ne passe en « work » (énoncé ou outils sur l'autre écran) qu'une fois la 2e fenêtre prête au bon rôle** : avant, l'élève lisait « Énoncé et documents sur l'autre écran » devant un écran encore vide. Pendant l'ouverture, la couverture reste DEVANT la fenêtre qui charge.
- **Regrouper / séparer** : les deux boutons de la page envoient le même `dualMerge` ; l'intention se lit dans ce que la page montre (« work » : regrouper, « all » : séparer) au lieu d'un basculement qui pouvait s'inverser. Depuis la 2e fenêtre : toujours regrouper.
- **La 2e fenêtre reste sur sa page** : un lien ou un script de la copie qui change d'adresse est refusé (journalisé) ; la boîte « Quitter le site ? » (garde de verrou du lecteur de séance, active aussi dans la copie) est acceptée d'office : elle pouvait bloquer le rechargement demandé par l'app ; l'annulation d'un ancien chargement ne termine plus le nouveau en échec.
- **Bandes noires sur une capture** : une capture Windows de tous les écrans montre en noir ce qui est hors écran. Le 15/11, le 2e écran faisait 1360 × 768 (placé en (1920, 177) à côté d'un 1920 × 1080) : la fenêtre le couvrait exactement (768 lignes de page, mesurées sur la capture) ; les bandes noires étaient la zone hors écran, pas un défaut de la fenêtre.
- **Journal** : chaque décision (« Double écran : Open/Switch/Close/Wait/Keep — raison ; rôle ; écran ; page problème/ordinaire (adresse) ; principale work/all »), chaque annonce de la page (retenue ou ignorée, et pourquoi), chaque placement de la 2e fenêtre (bornes de l'écran, rectangle réel, DPI, « calée » ou « DÉCALÉE ») et chaque changement d'écrans.
- **Une seule source de vérité : la fenêtre de la question** (contrat commun avec nemo-https, `docs/double-ecran.md`, « Contrat »). Elle envoie l'état de la séance (étape, total, fin, horloge, série, meilleure série, XP, justes / répondues) ; la 2e fenêtre ne fait que l'afficher. Essai réel du 15/11 : la copie calculait son propre temps, sa série et son XP (50:06 ×2 +2 XP sur la question, 40:45 ×7 +0 XP sur le 2e écran).
- **Commandes et focus natif** : Alt+K (ou le bouton Calculatrice) sur l'écran de la question envoie « calc » : la calculatrice du 2e écran s'ouvre et **l'app met la 2e fenêtre au premier plan** (`DocsWindow.FocusPage` ; la page ne peut pas prendre le focus d'une autre fenêtre) — plus de 2e calculatrice sur l'écran principal. « draft » : focus du brouillon du 2e écran. Une zone cliquée sur le 2e écran envoie « jump » : l'étape s'ouvre dans la fenêtre de la question, qui reprend le clavier (`DualScreen.FocusTarget`). Pendant un verrou, le maintien au premier plan laisse le focus à la 2e fenêtre (`DualCoordinator.Owns`). **La 2e fenêtre ne prend jamais le clavier toute seule** (essai réel du 15/11, 0.1.142 : en se chargeant, sa page donnait le focus à la calculatrice ou à un onglet, WebView2 faisait passer la fenêtre au premier plan, et les touches de l'élève — réponses, A–D, Alt+K — partaient dans la copie) : elle s'ouvre sans être activée (`ShowActivated = false`), et une activation sans clic ni demande dans les 5 s qui suivent un chargement rend le clavier à la page de la question (`SideFocusGuard`, `LockWindow.FocusPage`, qui donne aussi le focus à la page WebView2 et pas seulement à la fenêtre).
- **Synchronisation** : relais trié par `DualScreen.SanitizeSync(raw, sender)` : champs connus et bornés seulement (document, étape, défilement, zoom, passage surligné, état de séance — dont le bilan cumulé du lecteur : justes / répondues, XP de séance, série de jours, jauge de sortie du verrou (état, phrase de 160 caractères au plus, avancée) —, brouillon libre 4000 caractères, commande), 16 Ko max ; **`from` imposé par l'app** (« work » pour la fenêtre principale, sinon le rôle de la 2e), jamais lu dans le message ; l'état de séance n'est accepté que de « work » ; commandes permises : `calc` et `draft` depuis « work », `jump` (avec étape) depuis « aside ». Le JSON relayé est échappé (`<`, `'`, U+2028…) avant d'être injecté dans la page. Vecteurs miroirs de nemo-https (`DualSyncContractTests`).
- **Double écran hors verrou** (« Réviser maintenant », révision du jour ; `Locking/FreeDualScreen.cs`) : mêmes rôles, même relais, même regroupement / séparation, sans couverture. C'est l'élève qui choisit : bouton **« 2 écrans » / « 1 écran »** du bandeau (visible seulement avec un 2e écran et un exercice affiché) ou « Sur 2 écrans » dans la page ; le choix est retenu sur le PC (`dual-screen.txt` du dossier de données ; absent = un seul écran : hors verrou, l'autre écran peut servir à autre chose). La 2e fenêtre est une fenêtre ordinaire (pas au-dessus de tout, dans la barre des tâches), plein écran sur le plus grand des autres écrans ; la fermer (Alt+F4) revient à tout regrouper. Déplacer la fenêtre de la question sur l'autre écran fait passer la 2e fenêtre sur le premier ; réduire la question masque la 2e fenêtre.
- **Contrat page** (`window.nemoDual`, `WebShim.cs`) : `state {role: all|work|docs|aside, available, contract}` (`contract` = `DualScreen.Contract`, 2 : la page n'emploie l'état partagé et les commandes que si l'app l'annonce ; une app plus ancienne garde l'ancien comportement), `onSet`, `onReceive`, `send`, `merge`, `workspace`. Essai sans l'app : nemo-https, `?dual=work` et `?dual=aside` (ou `?dual=docs`) dans deux onglets ; le relais de test trie comme l'app.
- Code : logique pure dans `NemoPc.Core/Locking/DualScreen.cs`, `SideWindow.cs` et `ScreenLayout.cs` (`DualScreenTests`, `DualScreenAsideTests`, `SideWindowTests`, `DualSyncContractTests`) ; orchestration commune au verrou et aux fenêtres ordinaires dans `NemoPc/Locking/DualCoordinator.cs` (extrait de `LockController` le 15/11/2026 : le verrou n'y garde que les couvertures et la pause) ; fenêtres dans `NemoPc/Locking` (`LockController`, `FreeDualScreen`, `DocsWindow`, `CoverWindow`, `ScreenFit`).

## Interface unique (14/11/2026)

L'interface native suit celle du site (nemo-https, `public/static/interface/tokens.css`) : **une seule apparence**, claire ou sombre selon Windows, surfaces plates (aucune ombre, aucun halo), cartes à 24 px, boutons en pilule, trait fin, **aucun emoji**. Les thèmes d'écran (Sobre, terminal, Néon…) ne se choisissent plus ; Réglages → Apparence ne propose que la **couleur d'accent** (6, les mêmes que le site et l'app Android, `NativeAppearance`) et le **mode fêtes** (les 21 fêtes gardent leurs couleurs). Les anciens fonds de couleur (jaune, corail, vert, rose, ciel) sont devenus un neutre ; la bulle du logo garde son corail. Police : Segoe UI Variable (Segoe UI sinon).

- **Fond en caractères** (`CharField.cs`) : grille de glyphes qui bouge doucement derrière l'accueil et l'écran de couverture du second écran, brève vague à la couleur d'accent sur une **bonne** réponse seulement ; **4 images par seconde au repos** (7 pendant la vague), arrêtée quand la fenêtre est cachée, figée avec « Réduire les animations » et **sur batterie** (seule la vague s'anime alors), voir `CharFieldCadence`.
- **Une erreur ne se signale que dans la carte de la question** (revue de style du 15/11, C1) : l'écran de couverture n'affiche que « ✓ n justes · combo ×n », sans compteur d'erreurs, sans éclair rouge ni logo qui secoue ; le bandeau natif non plus (pas de voile rose, pastille « ✓ n justes »).
- **Mots communs aux trois plateformes** : « série » = le jeu de questions ; « combo ×n » = bonnes réponses d'affilée (bandeau, couverture, test de Phiby) ; « jours d'affilée » = la série de jours du jeu, avec ses repos (tuile de l'accueil) ; « Sortie d'urgence » = le bouton natif qui libère le PC.
- **Réduire les animations partout** (`Motion.Enabled` : Windows, mode confort du profil, réglage de l'app) : rebond des pastilles et voile du bandeau, annonce de matière et vague de la couverture, réactions du logo.
- **Accessibilité du verrou** : noms et aides `AutomationProperties` (barre, bouton de sortie d'urgence, temps restant, avis annoncé quand il change, fenêtre de sortie d'urgence, couverture). Au clavier, **Tab** sort de la fin de la page vers les boutons de la barre (WebView2 relaie `MoveFocusRequested`, la fenêtre boucle) et **F6** saute de la page à la barre et retour.
- **Zoom et lecteur d'écran (audit WCAG 2.2 du 15/11)** : dans la fenêtre du verrou, la 2e fenêtre (documents) et Phiby, le zoom est
  permis **même verrouillé** : Ctrl + molette, et Ctrl + / Ctrl − / Ctrl 0 gérés par l'app (`WebZoom`, paliers de `WebZoomPolicy` de 50 à
  300 %) ; les autres touches du navigateur restent coupées (Ctrl+N, F12, Ctrl+P…). Départ à 100 % pour les pages Nemo (elles appliquent
  déjà « Taille du texte » du profil, un zoom en plus doublerait l'agrandissement), à la taille du profil pour Phiby (grand 110 %, très
  grand 125 %). Pastilles nommées avec leur valeur (« Matière en cours : Maths », « Combo : 3 bonnes réponses d'affilée »), temps restant
  lu avec sa valeur et annoncé une seule fois à 10, 5 et 1 minute (`LockBarPolicy.CountdownAnnouncement`). Anneau de focus à deux tons :
  l'accent **lisible** (`NativeAppearance.ReadableAccent`, même calcul que le site, ≥ 4,5:1 pour les 6 accents) et un liseré du fond.
- **Aide de Phiby en sombre** : les touches affichées quand Phiby pilote le PC (`ControlOverlay`) prennent le fond carte et l'encre du thème (elles étaient blanc sur blanc en sombre).
- **Revue du tour 2 (15/11)** :
  - **Phiby dit ce qu'il peut faire** : « par défaut il ne fait que lire », mais on peut l'autoriser à modifier un fichier ou à piloter la souris et le clavier ; ces deux droits (décochés par défaut) sont aussi dans Réglages → Phiby, avec les mêmes libellés que dans le panneau.
  - **Couleurs d'état** : `Charte.SetStatus` montre erreur (✕ rouge), attention (⚠ ambre, `WarnColor`) et réussite (✓ vert) par un trait de 4 px à gauche et une icône, sans fond criard ; lues « Erreur : … » par le Narrateur. Les pastilles des jours actifs de « Jours d'affilée » sont pleines à l'accent (elles paraissaient toujours vides) ; plus de pastilles de légende muettes.
  - **Temps restant lisible** : « Fin à 22:13 · encore 22 min » (secondes seulement sous 2 min, heures au-delà d'une heure ; `LockBarPolicy.CountdownText`, testé) au lieu de « jusqu'à 22:13 · reste 22:22 ».
  - **Erreurs en français** (`NemoPc.Core/Api/UserMessage.cs`, testé) : plus de `ex.Message` ni de « (401) » dans les notifications, l'attente de construction, Phiby ou les Réglages ; une phrase par cas (connexion, PC plus relié, serveur, droits, fichier) et le détail au journal.
  - **« séance » côté élève** partout (accueil « Commencer ma séance », « Prochaine séance », menu « Ma séance », notifications, verrou) ; « session » reste le mot du code.
  - **Premier lancement** : fenêtre « Relie ce PC à ton compte Nemo » où le code de liaison est l'action principale (il relie et enregistre d'un coup) ; adresse et jeton repliés sous « Avec un jeton ». Fermer sans relier demande confirmation. La fenêtre s'appelle « Réglages » une fois relié.
  - **Sous verrou** : « Recommencer plus facile » après une série arrêtée (c'est ce que fait la reconstruction), « Ça bloque ? Relancer la préparation » au lieu de « Relancer », seulement après une minute d'attente ou une erreur.
  - **Panneau de Phiby** aux couleurs de l'interface unique (plat, trait fin, accent choisi, teintes douces par matière ; plus de rose ni d'ombres décalées) ; fournisseur, modèle et effort rangés sous « Avancé ». Fenêtre « Passer par ton compte ChatGPT » réécrite pour l'élève.
  - **Mise à jour impossible** : une phrase simple (« demande à ton parent… ») au lieu des consignes `gh` / `winget` / `scripts\install.ps1`, qui restent au journal et dans ce README.
  - Mineurs : confirmation destructive (« Supprimer », « Fermer ») avec le choix sûr en principal et l'action en rouge ; logo intact (plus de « ×4 » dans la bulle, le combo est dans sa pastille) ; fond uni sous la ligne de résultats de la couverture ; section « Distractions » (« Blocage des distractions ») au lieu de « Protection » ; textes des notifications du mode concentration concrets (« Jeux et réseaux sociaux bloqués… »).
- **Code** : `Charte.cs` (jetons, pilules, aucun halo), `AppThemes.cs` (le thème de base est toujours l'interface d'origine ; seules les fêtes changent les couleurs), `AppearanceSettingsUi.cs`, `NemoPc.Core/Startup/NativeAppearance.cs` (accents, contraste AA vérifié par test).
- Les pages affichées pendant une session sont les pages du site : elles ont la même interface.

## Garde-fous (pour ne jamais t'enfermer)

Ils sont dans le cœur testé (`NemoPc.Core`) :

- **Vacances.** Le planning est lu sur **14 jours** (et non 3) pour voir les vacances à l'avance. Une session du mode vacances de `/planning` porte `holiday`, `manual`, `label` et
  `reason` (`PlanSession`, champs absents d'un ancien serveur : sans effet) : la fenêtre **Planning** y met un badge **Vacances** (et le nom de la session s'il est personnalisé).
  Un jour de vacances (`PlanDay.IsHoliday`) n'a plus de « fenêtre après les cours » qui compte : le rappel de révision du jour (`ReviewNotificationPolicy`) y suit la règle d'un jour
  libre (dès 9 h, jamais après 21 h 30) au lieu d'attendre la fin des cours.
- **Jamais de verrou automatique sans planning fiable** : si le serveur dit `reliable:false` (EcoleDirecte injoignable, emploi du
  temps trop ancien) ou si le planning en cache dépasse l'âge autorisé → aucun verrou automatique.
  **24 h est le repli local** ; `settings.planTrustMaxAgeHours` reçu de `/api/plan/config` peut le changer.
  L'ancienne mention « emploi du temps de plus de 48 h » décrit une règle serveur, pas une constante vérifiée par le PC.
- **30 minutes maximum** : les créneaux reçus (y compris les anciens créneaux plus longs), les demandes manuelles et les reprises sont bornés localement. Le verrou ne dépasse ni la fin du créneau borné, ni 30 minutes, ni un plafond serveur plus court. Les données originales du planning restent conservées : seule leur vue utilisée par le PC est bornée.
- **Verrou facultatif, UN interrupteur** : « Bloquer le PC pendant mes séances », dans « Blocage des distractions », est le même réglage que sur le site (Moi et Planning) : le serveur (`settings.lockEnabled`) est la seule source. Le cocher écrit sur le serveur (`PUT /api/plan/config`, `NemoApiClient.SetLockEnabledAsync`) ; hors ligne ou refusé (séance bloquée en cours), rien ne change et l'app le dit. Le choix retenu ici (`SessionLockOptIn`, pour un démarrage hors ligne) suit le serveur à chaque sync (`LockSwitch.Follow`) : plus d'interrupteur local qui contredit le serveur sans que l'élève le voie. Éteint par défaut, y compris si le serveur ne dit rien. La suspension (`pausedUntil`) et le planning « non fiable » restent des règles à part. Une demande distante avec verrou démarre sans verrou si ce choix n'est pas coché. Le mode concentration et les limites quotidiennes ont leurs propres règles, inchangées.
- **Séance libre** : les durées proposées sont 15, 25 ou 30 minutes. Le minuteur démarre à l'ouverture de l'exercice, pas pendant sa préparation ; à échéance la fenêtre se ferme. Avant l'échéance, une reprise conserve le temps restant, y compris après redémarrage ; après, il faut commencer une nouvelle séance. Les anciens états sans échéance reçoivent une nouvelle limite au premier usage. Le minuteur facultatif de Jacob est aussi borné à 30 minutes.
- **Heure de fin donnée à la page** (`PageLockContract`, `LockWindow.SetLockEnd`) : pendant un verrou, chaque page de la fenêtre
  de révision naît avec `window.NEMO_LOCK = { endsAt: <ms epoch> }` (contrat du lecteur de séance de nemo-https) ; la page ouverte
  est prévenue par l'événement `nemo:lock`. Le lecteur affiche alors le temps restant réel et protège ses sorties. À la libération
  (page de résultats), `endsAt: null` retire cet affichage. Le verrou du PC reste fait par l'app, pas par la page.
- **Barre native au strict minimum quand la page montre le verrou** (`LockBarPolicy.Mode`, événement `pageLock` du `WebShim` ;
  15/11/2026 : en double écran, la moitié de la hauteur de l'écran 1 partait dans l'habillage, dont ~72 px de barre native). La page
  **signe le contrat** en affichant un élément de verrou VISIBLE : la jauge de sortie du lecteur de séance (`#nemo-session .session-lock`,
  `#session-exit`) ou tout élément `[data-nemo-lock]` d'un autre gabarit qui montre le temps restant (revu au chargement, à `nemo:lock`
  et toutes les 5 s ; une jauge masquée faute d'heure de fin ne signe pas). Alors : **barre masquée** s'il n'y a rien d'autre à offrir,
  **compacte** (sortie d'urgence seule, texte plus petit mais bouton de 32 px de haut au moins) pendant un vrai verrou. Elle redevient **complète**, avec « jusqu'à HH:mm · reste
  mm:ss », dès que la page ne montre pas le temps (attente, Claude, problèmes sur documents sans `data-nemo-lock`, page qui ne charge
  pas, hors ligne, erreur — chaque navigation remet la signature à zéro), qu'un avis est à lire (connexion perdue, série pas finie,
  « Nouvelle série »), ou à la libération (page de résultats). Le temps restant est donc toujours visible quelque part (testé). Un
  avis long passe sur deux lignes (texte complet en infobulle). La barre native reste au-dessus de la page, jamais par-dessus.
- **Sortie d'urgence** (`LockPause`, `PauseWindow`, bouton « Sortie d'urgence (5 min · n restantes) » de la barre) : même règle et même
  nom qu'Android, c'est la **sortie d'urgence du profil** (`POST /api/emergency/use`, 2 par jour, 5 min, compteur partagé entre appareils,
  repli sur le compteur local si le serveur ne répond pas — `EmergencyExits`). Deux appuis (« Confirmer la sortie d'urgence ? », 4 s). Le
  serveur peut refuser (« Plus de sortie d'urgence aujourd'hui »). **Vocabulaire commun** (web, PC, Android) : « Pause » est la pause du
  lecteur web, qui ne libère rien ; le bouton natif qui libère le PC ne s'appelle jamais « Pause » (testé, `LockPauseTests`). Pendant la pause les fenêtres du verrou sont masquées, la surveillance des programmes
  lourds et le premier plan forcé sont suspendus, et une petite fenêtre en bas à droite affiche le temps restant avec « Reprendre
  maintenant ». **Le créneau ne s'allonge jamais** : la pause est tronquée à l'heure de fin, qui libère le PC même en pause ; pas de
  pause dans la dernière minute ; une seule à la fois (un double clic ne consomme qu'une sortie, clé `sessionId@minute`).
- **Jamais de verrou sans page à afficher** : si la page de révision reste inaccessible (serveur en panne, hors ligne,
  WebView2 qui ne démarre pas en 20 s), le PC est libéré.
- **Réserve hors ligne** : le PC tente de préparer et pré-visiter une session de secours de 20 min quand la réserve a plus d'un jour : d'abord sans IA (notions dues) ; l'IA seulement si la réserve manque, a été jouée ou a plus de 6 jours, une tentative par jour au plus (`ReservePolicy`). Une réserve jouée (le serveur le dit) est remplacée ; une page jamais chargée est remise en cache à la relecture suivante du planning, sans redemander la séance.
  Une réserve de moins de **7 jours** peut servir si la construction échoue entièrement avant tout exercice affiché (`RefreshReserveExerciseAsync`, `ReserveMaxAge`).
  La finir pendant le verrou le lève, comme une séance du créneau.
  Elle est distincte de la session libre « en stock » de 36 h.
- **Une coupure en pleine session ne la fait plus perdre** : la page pré-charge *toutes* les étapes du parcours
  (service worker de nemo-https) et l'annonce à l'app (`offlineReady`). Une page injoignable ne libère JAMAIS le PC
  (depuis le 15/11, même avant qu'un exercice soit affiché : rapport M12, couper le réseau libérait le PC en ~12 s) : la
  réserve hors ligne est tentée, puis on réessaie (5 s, puis jusqu'à 30 s : « Pas de connexion : le verrou tient jusqu'à… »)
  jusqu'au retour du réseau ou à l'heure de fin ; la pause d'urgence reste disponible. Seule une page impossible à afficher
  (WebView2 qui ne démarre pas) libère le PC.
- **Fin de session hors ligne** : le résultat est enregistré dans la file d'envoi de la page et signalé à l'app tout de
  suite (`localResult`) ; le PC se libère seulement quand le serveur confirme la fin (plus de libération au bout de 45 s :
  hors ligne, le verrou tient jusqu'à l'heure de fin). Un arrêt volontaire (« Terminer maintenant ») ne libère jamais rien.
- **Une séance finie ne se ferme jamais (22/12/2026)** : à la fin (résultat confirmé, finie ici, finie sur un autre appareil, créneau ou temps écoulé), un éventuel blocage se lève (bail rendu, écrans libérés, sites débloqués) et la page de fin reste affichée telle quelle jusqu'à ce que l'élève ferme la fenêtre ; sans verrou, ce n'est qu'une fenêtre normale. Rien ne s'ouvre tout seul (ni Claude ni ChatGPT : « Retour à… » reste un clic), pas de retour forcé à l'accueil. Finie sur un autre appareil : ce PC se débloque sans fermer la page en cours (avant, `End()` la fermait). Fenêtre libre : l'expiration du temps ne la ferme plus si la séance est finie. Règles dans `EndOfSessionPolicy` (testées).
- Une session **déjà traitée** ne reverrouille pas automatiquement (même après un redémarrage de l'app) ; un créneau presque fini
  (moins de 5 min par défaut, réglage `minRemainingToStartMinutes`) n'est pas rattrapé au réveil du PC.
- Si le verrou échoue (page inaccessible, exception avant ou pendant la pose), la séance s'ouvre **tout de suite sans verrou** avec le contenu déjà connu, sinon la réserve hors ligne ; sans contenu, « Nemo ne répond pas » avec « Réessayer » (`SessionFallback`), jamais une annulation muette.
- **Verrou perdu en cours de route** (signe de vie refusé, ou serveur muet malgré 2 nouveaux essais à 5 s ; option décochée) : le PC est libéré. Si l'exercice est déjà affiché, la page reste ouverte (« Le verrou est levé : tu peux continuer ta séance librement ») ; sinon une séance libre s'ouvre pour le temps qui reste (`notAfter` : jamais au-delà de la fin d'origine).

## Démarrage depuis le planning

Le bouton **« Commencer sur le PC »** de la page `/planning` démarre une session sur ce PC, tout de suite.

- **Sync adaptative : 10 s, ou 30 s au repos.** 10 s quand une séance est en cours (verrou, session libre, démarrage) ou commence dans moins de 30 minutes, sinon 30 s
  (`SyncSchedule`). Le serveur compte le PC en ligne pendant **40 s** (`PC_ONLINE_MS` de nemo-https) : 30 s est donc le maximum, à ne jamais dépasser.
  Le PC ne peut pas être joint directement : il interroge le serveur
  (`POST /api/pc/sync`, avec son état — `idle`, `starting`, `locked` ou `free` — et sa version). C'est aussi le témoin
  de présence (« PC connecté / vu il y a… » sur la page, identifiant d'appareil et indicateur `active` pour **Mes appareils**) et le canal des réglages du verrouillage.
- **Planning et concentration relus quand ils changent** (`ConfigRevisions`, revue perf du 15/11/2026) : le sync rapporte aussi `planRev` (révision du planning)
  et `focusRev` (dernière modification du mode concentration). Un changement fait sur le site est relu au sync suivant (30 s au plus) ;
  sans changement, relecture de sécurité toutes les **15 min** (au lieu de 5 min sans condition : chaque passage coûtait 5 à 8 appels
  à la Durable Object du serveur). Un serveur plus ancien, sans ces champs : seule la relecture des 15 min joue.
- **Une demande est réclamée une seule fois** : le serveur la remet au premier sync qui suit, les suivants renvoient
  `request: null`. Le PC y répond toujours (`POST /api/pc/ack`) : `started`, ou `refused` avec `busy` (déjà verrouillé,
  en démarrage ou dans une session libre) ou `error` (le démarrage a échoué, détail joint ; le PC n'est jamais laissé
  verrouillé par une erreur).
- **Avec ou sans verrou, au choix de la page.** Avec verrou : le même verrou et les mêmes garde-fous qu'un créneau, sur
  la durée demandée (5 à 30 min côté PC), si l'élève a activé le verrou facultatif sur ce PC ; sinon (ou si le verrou ne peut pas se poser) la séance démarre sans verrou et l'accusé `started` part quand la fenêtre est affichée. L'accusé `started` part juste avant le verrou, sans attendre le
  réseau. Sans verrou : la fenêtre ordinaire de « Réviser maintenant → Session complète », amenée au premier plan. La
  matière demandée, s'il y en a une, est ajoutée au prompt de Claude (« Travaille uniquement sur la matière : … »). La
  session n'apparaît pas dans le planning (identifiant `now-…`) ; comme les autres, elle est marquée traitée à sa fin.
  Une demande explicite ignore la pause et l'interrupteur serveur ci-dessous, mais jamais le choix local facultatif.
- **Suspendre / désactiver le verrouillage.** Le sync renvoie l'interrupteur et la pause (`lockEnabled`,
  `pausedUntil`) : appliqués aussitôt, sans attendre le rafraîchissement du planning, et retenus pour un
  redémarrage hors ligne. *Suspendu* : ni préavis, ni pré-construction, ni verrou ; si la pause prend fin en plein
  créneau, la session est seulement proposée (pas de verrou surprise, tant que l'app a tourné pendant la pause — un PC
  rallumé après la pause, lui, verrouille). *Désactivé* : préavis et pré-construction
  restent, mais le PC ne se verrouille jamais tout seul — la session est proposée (notification cliquable) et lancée sans
  verrou, y compris la reprise d'une session interrompue. Un verrou déjà en cours n'est pas levé. Le menu de la barre
  des tâches dit « Verrouillage suspendu jusqu'à … » ou « Verrouillage désactivé ».
- **Silencieux.** Une panne du sync n'affiche rien et ne change rien : une seule ligne de journal par panne (pas une
  à chaque sync), jamais de notification. Le verrou et la logique hors ligne (planning en cache
  24 h par défaut) n'en dépendent pas. En revanche, constater qu'une session a été faite sur un autre appareil dépend bien d'une synchronisation réussie.

## Autorisations automatiques limitées au connecteur Nemo (16/11/2026)

Pour qu'une session se construise sans personne devant l'écran (verrou programmé, préconstruction cachée), le script envoyé avec le prompt (`ClaudeBuildPrompt.AutoAllowScript`) clique « Autoriser une fois » (ChatGPT : « Confirmer ») pendant 30 minutes. **Jamais « Toujours autoriser »** (une autorisation permanente survivrait à la séance), jamais « Refuser ».

Il ne clique que si la demande vient du connecteur **nemo**, reconnu par la **structure** de la boîte, pas par une recherche dans tout son texte (revue sécurité du 16/11/2026, M6 : avant, un connecteur `nemo-mail` ou l'appel d'un autre outil dont les arguments citaient « Nemo » passait) :
- seul l'**en-tête** de la boîte compte : ses 4 premiers éléments de texte, avant tout bloc d'arguments (`pre`, `code`, `details`, `table`, `dl`, champs). Les arguments de l'appel ne sont jamais lus ;
- si le titre nomme un connecteur (« … de X ? », « … from X »), X doit valoir exactement `nemo` (« de nemo-mail » ou « de Gmail » : refusé, même si la suite cite Nemo) ;
- sinon, l'un des 2 premiers éléments doit valoir exactement `nemo`, un outil propre à Nemo (`publish_session`, `prepare_full_session`, `wait_for_result`…) ou `nemo: outil`.

Une demande non reconnue est laissée à l'élève. Chaque clic et chaque demande ignorée sont notés dans la console de la page et dans `window.__nemoAutoAllowLog`. Limite : si claude.ai change sa boîte (titre sans nom de connecteur, outil dans un bloc `code`), l'auto-autorisation s'abstient et la construction attend un clic ; elle ne devient jamais plus permissive.

## Concentration et blocage des sites

La section **Protection** affiche les protections actives et les limites du jour ; « Gérer les protections » ouvre la page `/focus` du site.
`FocusRunner` relit la configuration toutes les **15 min** (et tout de suite quand le sync signale un changement, `focusRev`), évalue le mode toutes les **15 s** et applique les fermetures d'applications toutes les **2 s**.

- **École (inclusion)** : ferme les applications à fenêtre hors liste autorisée (`ProcessWatchdog`). Jamais fermés : Nemo, WebView2, et tout
  ce que protège `CriticalProcesses` (système et session Windows, sécurité, outils d'accessibilité comme le clavier visuel, la loupe ou le
  Narrateur, tout programme du dossier Windows, tout processus d'une autre session ou des services).
- **Maison (exclusion)** : bloque les domaines par le fichier Windows `hosts`. L'app reste sans privilèges (`HostsBlocker`) et envoie la liste au
  surveillant protégé `NemoPcHostsHelper.exe` (compte SYSTEM, `%ProgramFiles%\NemoPc\HostsHelper`) par un tube nommé local. Le premier besoin de
  blocage l'installe, avec **une** fenêtre UAC. Chaque domaine est validé (voir [Sécurité du PC](#sécurité-du-pc-15112026)). Le DNS sécurisé est
  désactivé pendant un blocage dans Edge, Chrome, Brave et Firefox (stratégies machine), sinon le fichier `hosts` ne bloque rien.
- **Extension Zen/Firefox** (`zen-extension/`, manifeste v2, version **1.0.0**) : interroge `http://127.0.0.1:58734/blocklist` toutes les **5 s**
  et annule les requêtes vers les domaines bloqués et leurs sous-domaines, même si le navigateur contourne le fichier `hosts`.
  Le popup montre l'état de la liaison et les domaines ; un `!` signale que Nemo est injoignable. Dans ce cas, l'extension cesse de bloquer.
  Le script d'installation PC n'installe pas cette extension.
- **Sortie d'urgence du mode concentration** : pause de **5 min**, **2 fois par jour**, compteur partagé par profil entre appareils
  (`/api/emergency`, `/api/emergency/use`) ; si le serveur ne répond pas, repli sur le compteur local (`EmergencyExits`).
  Pendant un verrou de révision ou un bypass, le mode concentration et les limites de temps n'appliquent pas de blocage.

Les limites quotidiennes par site ou application et leur méthode de décompte sont détaillées dans [Développement](#développement).

## Limites (à connaître)

C'est un **verrou à friction**, pas une prison : il maintient la fenêtre au premier plan sur chaque écran, mais
Ctrl+Alt+Suppr, le Gestionnaire des tâches et le mode sans échec restent possibles sur un compte administrateur.
Le vrai rempart serait un compte Windows standard dont quelqu'un d'autre détient le mot de passe administrateur.
Blocage des touches Win/Alt+Tab : phase suivante. Relance si l'app est tuée pendant un créneau : la garde `NemoPcGarde` (voir
[Verrou inviolable](#verrou-inviolable-revue-sécurité-du-16112026)).

## Sécurité du PC (15/11/2026)

Revue externe du 15/11/2026 (points C1, C2, M10, M11 et mineurs PC). Ce qui est en place :

**Un seul programme élevé, dans un dossier protégé (C1).** Avant, la tâche `NemoPcHostsHelper` lançait `NemoPc.exe` **avec les droits
administrateur, sans invite, depuis `%LOCALAPPDATA%\Programs\NemoPc`**, un dossier modifiable par l'élève et par tout programme qui tourne
sous son compte : remplacer l'exe ou une DLL suffisait pour obtenir les droits administrateur à la connexion suivante. Le processus élevé écrivait
aussi son journal dans `%LOCALAPPDATA%\NemoPc`. Maintenant :
- le blocage de sites est fait par un petit programme à part, `NemoPcHostsHelper.exe` (projet `src/NemoPc.HostsHelper`, sans interface), copié dans
  `%ProgramFiles%\NemoPc\HostsHelper`. Les droits de `%ProgramFiles%\NemoPc` sont posés par l'installation : propriétaire Administrateurs, héritage
  coupé, SYSTEM et Administrateurs en écriture, Utilisateurs en lecture seule ;
- la tâche `NemoPcHostsHelper` tourne sous le compte **SYSTEM**, au démarrage du PC et à chaque connexion, relancée en cas d'échec, avec un argument
  fixe (`--serve`). En mode service, le programme refuse de tourner ailleurs que dans son dossier protégé ou sous un autre compte, ne lit **aucun**
  fichier d'un dossier de l'élève ni `NEMO_PC_DATA`, et écrit son journal dans `%ProgramFiles%\NemoPc\logs\hosts-helper.log` (lisible par tous,
  modifiable par les seuls administrateurs). Les crochets de démarrage .NET sont désactivés (`StartupHookSupport=false`) ;
- l'installation (`NemoPcHostsHelper.exe --install`, **la seule étape élevée**, une fenêtre UAC) lit le manifeste `manifest.json` de la CI et les
  fichiers du surveillant **en mémoire**, vérifie chaque SHA-256, puis écrit ces mêmes octets dans le dossier protégé : rien ne peut être échangé
  entre le contrôle et la copie. Le XML de la tâche est écrit dans le dossier protégé, jamais dans `%TEMP%` ;
- `NemoPc.exe --hosts-watch` / `--hosts-setup` (anciennes options) quitte immédiatement, sans rien lire ni écrire : une ancienne tâche encore en
  place ne fait plus rien d'utile avec ses droits ;
- il n'y a pas de certificat de signature de code : pas d'Authenticode. L'intégrité repose sur le manifeste SHA-256 de la CI (téléchargé par `gh`
  sur HTTPS) puis sur les droits du dossier protégé.

**Fichier hosts : validation stricte et canal authentifié (C2).**
- `HostsDomains` (NemoPc.Core) n'accepte qu'un nom d'hôte DNS ordinaire : étiquettes lettres-chiffres-tirets de 1 à 63 caractères, au moins un
  point, 253 caractères au plus, TLD alphabétique ou punycode ; IDN converti en punycode (`bücher.example` → `xn--bcher-kva.example`) ; refus des
  espaces, retours à la ligne, tabulations, caractères de contrôle ou invisibles, `#`, adresses IP, `localhost`, ports, chemins, jokers ; 1 000
  domaines au plus. La validation est faite par l'app **et** refaite par le surveillant ; `HostsFile.Rewrite` ne peut écrire que
  `127.0.0.1 <nom-valide>` entre les marqueurs `# NEMO-FOCUS-START` / `# NEMO-FOCUS-END`, et retire en entier un ancien bloc (y compris une ligne
  injectée par une version d'avant).
- Plus de fichier `hosts-domains.json` ni de fichier `hosts-watch.stop` (l'élève levait tout le blocage en écrivant `[]` ou en créant le fichier
  stop). L'app parle au surveillant par le tube nommé `\\.\pipe\NemoPcHostsHelper` : accès réservé à SYSTEM, aux Administrateurs et au **seul compte
  Windows de l'élève** enregistré à l'installation, tout accès réseau refusé ; une demande d'application n'est acceptée que de ce compte **et** de
  l'exécutable de l'app enregistré (`%ProgramFiles%\NemoPc\helper.json`, modifiable par les seuls administrateurs). Dans l'autre sens, l'app ne
  parle qu'à un serveur de tube lancé depuis le dossier protégé (un programme qui aurait pris le nom du tube avant le surveillant est ignoré).
  Demande d'une ligne JSON, 64 Ko au plus, 5 s au plus. Chaque changement de la liste est journalisé dans le dossier protégé.
- Le surveillant ne s'arrête plus sur demande de l'élève : seul un administrateur arrête la tâche. Une mise à jour de l'app seule ne le touche pas
  (il est dans un autre dossier), donc **aucune fenêtre UAC** ; il n'est remplacé que si ses fichiers changent.
- Désinstallation : `scripts\uninstall.ps1` (une fenêtre UAC) retire les tâches, le surveillant, le bloc Nemo du fichier `hosts`, les valeurs
  `DnsOverHttpsMode = off` d'Edge, Chrome et Brave et la stratégie DNS-over-HTTPS de Firefox, l'app et son raccourci ; `-RemoveData` efface aussi
  `%LOCALAPPDATA%\NemoPc`.

**Options de développement absentes du binaire livré (M10).** `--dev` (Échap ×3 sort du verrou), `--test-lock`, `--test-url`, `--test-free`,
`--self-complete`, `--test-prewarm`, `--cache-reserve`, `--test-limits`, `--preview`, `--shot`, `--theme` et les variables `NEMO_PC_URL`,
`NEMO_PC_TOKEN`, `NEMO_SHOT_*` n'existent que dans un build **Debug** (`BuildFlags.DevToolsAllowed`, `#if DEBUG`) : le binaire Release de la CI les
retire avant de lire la ligne de commande (`DevFlags.Filter`, testé). Ajouter `--dev` à la tâche `NemoPc` ne change donc rien. En Release,
`NEMO_PC_DATA` est aussi ignorée (un autre dossier remettrait à zéro l'état du verrou et les compteurs locaux), et l'app retire de son
environnement toute variable `WEBVIEW2_*` (arguments du navigateur dont le débogage distant, autre exécutable, autre profil) avant de créer un
WebView2 : un programme local ne peut plus piloter la page du verrou par ce moyen. Pour tester, les
développeurs construisent en Debug (`dotnet build src\NemoPc`, le binaire est dans `src\NemoPc\bin\Debug\net9.0-windows\`), jamais installé.

**Mise à jour (M11).**
- `install.ps1` vérifie chaque fichier téléchargé contre `manifest.json` (présent, même SHA-256, aucun fichier en plus) **avant** de toucher à quoi
  que ce soit.
- Contrôle de santé : il suit le processus `NemoPc.exe` **lancé après l'installation** depuis le dossier d'installation (chemin, date de
  création, ligne de commande sans `--hosts-`) et exige qu'il tourne depuis au moins 15 s, 25 s après le lancement. Avant, le surveillant relancé
  (le même exe) faisait passer le contrôle : une interface qui plantait au démarrage ne déclenchait jamais le retour arrière.
- Artefacts de `main` conservés 14 jours (3 pour les autres branches) ; actions GitHub épinglées par commit ; `permissions: contents: read`.
- **Jeton GitHub en lecture seule** : `gh auth login` par le navigateur crée un jeton qui peut pousser du code (`repo`, `workflow`). Sur le PC de
  l'élève, préférer un jeton *fine-grained* (github.com → Settings → Developer settings → Fine-grained tokens) limité au seul dépôt
  `moideici/nemo-pc`, permissions **Actions : Read-only**, **Contents : Read-only** (Metadata : Read-only est automatique), avec une date
  d'expiration ; puis `gh auth logout` et `gh auth login --with-token` (coller le jeton). `install.ps1` avertit (sans bloquer) si le jeton a des
  droits d'écriture. Ce jeton reste lisible par l'élève : il donne accès en lecture au code et aux builds de nemo-pc, rien de plus.

**Pendant une session verrouillée.** « Quitter » est refusé (avec une notification), les Réglages s'ouvrent en lecture seule (rien n'est
enregistré : changer de serveur ou de jeton libérerait le verrou), et décocher « Démarrer avec Windows » est annulé.

**Serveur local `127.0.0.1:58734`.** Il répondait `Access-Control-Allow-Origin: *` : n'importe quel site lisait la liste des sites bloqués.
Maintenant (`LocalServerAccess`, testé) : `/blocklist` et `/ping` ne répondent qu'aux requêtes sans origine (extension en arrière-plan,
programme local), à une extension (`moz-extension://`, `chrome-extension://`) ou au site Nemo configuré ; `/open` au seul site Nemo ; l'en-tête
CORS renvoie l'origine autorisée, jamais `*` ; l'en-tête Host doit être `127.0.0.1` ou `localhost`. Une autre page reçoit 403 (elle peut encore
voir que le port est ouvert, pas lire la réponse).

**Processus jamais fermés.** La surveillance des programmes lourds (pendant un verrou), le mode inclusion et les limites de temps d'une app ne
ferment jamais ce que protège `CriticalProcesses` (voir plus haut). La fermeture forcée d'un programme lourd ne vise plus que ce processus, jamais
son arbre (un descendant pouvait être un outil ou un processus protégé).

**Risques qui restent.**
- L'élève contrôle son propre compte Windows : un programme écrit par lui peut se faire passer pour l'app (remplacer `NemoPc.exe` dans
  `%LOCALAPPDATA%\Programs\NemoPc`, ou agir dans le processus de l'app) et demander « rien à bloquer ». Le verrou reste un verrou à friction ; le
  vrai rempart est un compte **standard** dont un parent garde le mot de passe administrateur (avec un compte administrateur, l'élève accepte
  lui-même les fenêtres UAC). Pour aller plus loin : que le surveillant lise lui-même les règles sur le serveur (nécessite une route serveur).
- Le surveillant n'est pas signé (pas de certificat de code) : la confiance repose sur `gh`/HTTPS, le manifeste SHA-256 et les droits de
  `%ProgramFiles%\NemoPc`. Une fenêtre UAC acceptée sur un artefact déjà modifié avant le contrôle installerait ce contenu : l'invite est le
  consentement de l'administrateur.
- Le surveillant est *framework-dependent* : il utilise le runtime .NET installé pour la machine (`%ProgramFiles%\dotnet`), qui n'est modifiable que
  par un administrateur. Les variables d'environnement de l'utilisateur ne s'appliquent pas à une tâche SYSTEM.
- Zen et les navigateurs qui ignorent ces stratégies restent couverts seulement par l'extension `zen-extension/`.
- `hog-exceptions.txt` est modifiable par l'élève (il peut y mettre un jeu).
- L'app tourne sous le compte de l'élève : il peut la tuer (Gestionnaire des tâches). Depuis le 16/11/2026, la garde la relance pendant un
  créneau et le serveur note un PC muet (voir ci-dessous) ; l'élève peut encore supprimer la garde, mais pas le constat côté serveur.

### Verrou inviolable (revue sécurité du 16/11/2026)

Revue « tour 3 », points C1, C3, M4, M5 et M6 côté PC (le serveur, nemo-https, porte la même revue : fin confirmée, durée liée au créneau).

- **PC et téléphone bloqués ensemble.** Sous verrou, le PC réclame le créneau avant d'écrire quoi que ce soit (`SlotPolicy.ForLock`) : la
  séance du créneau passe avant celle gardée ici, sinon il attend le téléphone qui l'écrit. S'il l'écrit lui-même, il le signale (6 min au
  plus). La sortie d'urgence ne met en pause que cet appareil ; le quota (2 par jour) est commun.
- **Un créneau « fait » sans confirmation ne dispense plus du verrou (C1).** Avant, un `POST /api/slot/done` envoyé avec le jeton de l'élève
  (ou une fin annoncée par un autre PC) suffisait : le PC ne verrouillait plus. Désormais `SlotPolicy.Decide` ne saute le créneau que si le
  serveur le dit **confirmé** (`confirmed: true` et `sinceConfirmedMs`) ; un créneau seulement « fait » se traite comme un créneau ordinaire
  (son lien s'il en a un, sinon une génération ici). Un bail refusé avec `done: true` sans `confirmed: true` (ancien serveur, fin annoncée)
  ne donne **pas** de verrou (`LeaseOutcome.Fallback`) : la séance s'ouvre sans verrou. Une fin annoncée par un autre PC (`activeLock.completedAt`) est revérifiée sur le
  créneau partagé avant de renoncer au verrou.
- **Serveur figé (C3).** En Release, l'adresse du serveur doit être en `https://` (réglages, code de liaison, `config.json` relu au démarrage :
  une adresse `http://` enregistrée fait revenir la fenêtre de réglages) ; `http://` reste permis dans un build Debug (serveur local). Les
  réglages restent en lecture seule pendant un verrou. Nouveau : un verrou interrompu (app tuée, PC redémarré) puis repris garde le serveur de
  **son début** (`ResumableSession.ServerUrl`, `AppConfig.PinnedServerForResume`) : tuer l'app, pointer `config.json` vers son propre serveur
  et la relancer ne fait plus confirmer la fin par ce serveur.
- **Garde du verrou (M5).** Une 2e tâche planifiée, `NemoPcGarde` (utilisateur courant, sans élévation), lance `NemoPc.exe --watchdog` toutes
  les **2 min**. L'app tourne déjà : ce lancement se tait et s'arrête. Elle ne tourne pas : elle n'est relancée que **pendant un créneau du
  planning en cache (ou 10 min avant), ou s'il y a un verrou interrompu à reprendre** (`Watchdog.ShouldRelaunch`) ; en dehors, « Quitter »
  reste respecté. La tâche est créée avec le démarrage automatique, vérifiée (et réactivée) à chaque lancement, suspendue par `install.ps1`
  pendant la copie, supprimée avec le démarrage automatique et par `uninstall.ps1`.
- **Signe de vie (M5).** Pendant tout le verrou, l'app envoie `POST /api/lock/heartbeat {sessionId, deviceId, device:"pc"}` (jeton du PC)
  dès le début puis toutes les **60 s** (`LockHeartbeat`), sans jamais bloquer ni prévenir l'élève (4 s au plus par envoi, erreurs et ancien
  serveur ignorés). Le serveur note dans le journal du créneau un appareil muet plus de 3 min : c'est le seul contrôle que l'élève ne peut pas
  supprimer de son PC.
- **Séance jouée connectée (C2 côté serveur).** Le serveur ne confirme la fin d'une séance de créneau que si ses résultats ont été postés par
  l'élève **connecté**. La première page d'exercice que le verrou ouvre porte donc le jeton (`?key=`, `ExerciseSignIn.WithKey`, seulement vers
  une page `/exercise/` ou `/fiche/` du serveur configuré) : le serveur pose le cookie de session et revient aussitôt à l'adresse sans le jeton.
  L'adresse est masquée dans le journal (`DiagnosticReport.Redact`).
- **Auto-autorisation stricte et Phiby (M6).** Voir [Autorisations automatiques](#autorisations-automatiques-limitées-au-connecteur-nemo-16112026).
  Phiby : après la lecture d'un contenu non fiable (page web, résultat de recherche, document, écran, presse-papiers, cours), `web_ouvrir`
  vers une adresse **nouvelle** (autre site, ou adresse avec des paramètres, qui n'a pas été vue telle quelle comme résultat de recherche ou
  lien d'une page lue) demande l'accord de l'élève (« Ouvrir cette page ? ») ; refusé, rien n'est ouvert (`WebOpenPolicy`).
- **Surveillant contrôlé avant l'invite UAC (M4).** La CI publie le surveillant d'abord, calcule l'empreinte de l'ensemble de ses fichiers et
  la grave dans `NemoPc.exe` (`-p:NemoHelperDigest=…`, `HelperDigest`). Avant toute fenêtre UAC, l'app relit les fichiers du surveillant en
  mémoire : empreinte différente, ou build livré sans empreinte (construit hors CI) → **pas d'invite** (journal : « NON lancé avec
  élévation »). L'empreinte est passée au surveillant élevé (`--expect-digest`, aussi par `install.ps1`), qui la recalcule sur les octets
  qu'il copie dans `%ProgramFiles%` : un fichier échangé entre le contrôle et la copie est refusé (code 20).

**Ce qui reste (honnêtement).**
- M4 : `NemoPc.exe` est dans le même dossier modifiable que le surveillant. Qui peut remplacer le surveillant peut aussi remplacer `NemoPc.exe`
  (avec une empreinte à sa convenance) ; l'invite UAC affiche « éditeur inconnu » dans tous les cas. Le contrôle ferme l'échange du seul
  surveillant (ou de sa DLL) et la course entre contrôle et copie, pas un remplacement complet. Il reste aussi une petite fenêtre entre le
  contrôle de l'app et le démarrage de l'exécutable élevé : un exécutable échangé à cet instant tourne en administrateur (il ne fera pas le
  contrôle). Vraie parade : signature Authenticode vérifiée avant l'élévation, et première installation du surveillant par le parent.
- M5 : la garde est une tâche au nom de l'élève, qu'il peut supprimer ; `plan-cache.json` et `state.json` restent modifiables par lui (la garde
  peut donc être trompée). Le constat serveur (« appareil muet ») ne peut pas l'être ; il n'y a pas encore de notification au parent.
- C3 : `state.json` est sous le contrôle de l'élève (DPAPI au nom de son compte) : effacer l'état du verrou interrompu supprime aussi le serveur
  épinglé. Le serveur de production n'est pas épinglé en dur côté PC (un autre serveur https reste réglable hors verrou).
- M6 : la confirmation Phiby ne couvre que `web_ouvrir` ; `web_saisir` dans un formulaire d'une page déjà ouverte reste possible avec le droit
  « Piloter des pages » (déjà limité : jamais de mot de passe ni de donnée personnelle).

### Première fenêtre UAC : seulement après une installation officielle

La fenêtre UAC « NemoPcHostsHelper.exe, éditeur inconnu » donne les droits **administrateur puis SYSTEM** au programme qu'elle lance. Elle
vient d'un dossier que l'élève (et tout programme qui tourne sous son compte) peut modifier, et le programme n'est pas signé. Donc :

1. **N'accepter la première fenêtre UAC qu'après une installation fraîche depuis le canal officiel** : `scripts\install.ps1` lancé par le
   parent (il télécharge le build de la CI de `moideici/nemo-pc` avec `gh` et vérifie chaque fichier contre `manifest.json`), jamais depuis un
   exécutable reçu autrement (clé USB, pièce jointe, dossier partagé).
2. Idéalement, l'installer **pendant que le parent est devant le PC**, juste après le téléchargement, puis vérifier dans
   `%ProgramFiles%\NemoPc\logs\hosts-helper.log` la ligne « Surveillant installé et actif ».
3. Une invite UAC Nemo **inattendue** (aucune installation ni mise à jour en cours) : la refuser et réinstaller depuis le canal officiel.
4. Sur un compte élève **standard** (recommandé), c'est le parent qui tape le mot de passe administrateur : il choisit donc à chaque fois.

### Migration de l'installation existante (avant le 15/11/2026)

Sur un PC où l'ancienne tâche `NemoPcHostsHelper` existe (elle lance `NemoPc.exe --hosts-watch` depuis le dossier de l'élève, en administrateur) :

1. Lancer `scripts\install.ps1` (ou cliquer « Mettre à jour »). Il télécharge et vérifie le build, puis voit l'ancienne tâche (ou un ancien
   `NemoPc.exe` qui tourne en administrateur) et demande **une fenêtre UAC** : « NemoPcHostsHelper.exe, éditeur inconnu ». L'accepter.
2. Cette étape copie le surveillant dans `%ProgramFiles%\NemoPc\HostsHelper`, arrête l'ancien surveillant, **remplace** la tâche
   `NemoPcHostsHelper` par la tâche SYSTEM et la démarre. Puis l'app est mise à jour comme d'habitude, sans autre invite.
3. Si la fenêtre a été refusée : l'ancienne tâche reste, mais la nouvelle version de `NemoPc.exe` qu'elle lance ne fait plus rien en
   administrateur (elle quitte aussitôt). Au prochain lancement, l'app repère l'ancienne tâche et redemande la migration (une fenêtre UAC par
   lancement tant qu'elle n'est pas faite). Si l'ancien surveillant tourne encore, `install.ps1` demande aussi une fenêtre UAC pour l'arrêter.
4. Vérifier : `%ProgramFiles%\NemoPc\logs\hosts-helper.log` contient « Surveillant installé et actif » ; `schtasks /Query /TN NemoPcHostsHelper`
   (dans un PowerShell administrateur) montre la tâche, avec l'utilisateur `SYSTEM`.

Sur un PC neuf, rien n'est demandé à l'installation : la fenêtre UAC n'apparaît qu'au premier besoin de blocage de sites. Ensuite, une mise à jour
de l'app ne demande rien, sauf si le surveillant lui-même change (une fenêtre UAC).

## Installer

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

**L'app n'est construite que par GitHub Actions** (`.github/workflows/pc-build.yml` : `dotnet test -c Release`, puis publication Release
win-x64, artefact `nemo-pc-win-x64` avec `version.txt` = `0.1.<numéro du build> <commit>`), comme les APK de nemo-app
(décision du 12/10/2026 : une seule origine pour chaque version installée). Le script télécharge avec `gh` (connecté :
dépôt privé) l'artefact du dernier build réussi de la branche par défaut — `-Run <id>` pour un build précis — et ne
touche à l'app en place qu'une fois le téléchargement réussi. En local, seulement `dotnet test`.

Le workflow tourne sur `windows-latest`, sur **push**, **pull request** ou déclenchement manuel. Il publie avec
`--self-contained false` : le runtime n'est pas dans l'artefact. L'artefact contient aussi le surveillant (`hosts-helper/`) et `manifest.json`
(SHA-256 de chaque fichier), que le script vérifie avant d'installer. Les artefacts de `main` sont conservés **14 jours** (3 pour les autres
branches) ; au-delà, le script signale l'échec sans arrêter l'app installée : il faut un nouveau build CI disponible.

**Pour mettre à jour**, le bouton **Installer** de l'accueil (ou un clic sur la notification) suffit : voir [Mise à jour en un clic](#mise-à-jour-en-un-clic-16112026).
`scripts\install.ps1` à la main (avec `gh`) reste le chemin de la **première installation** et des développeurs.
Options vérifiées dans `scripts/install.ps1` : `-Source <dossier>` (paquet déjà téléchargé et extrait, sans `gh` : ce que lance le bouton), `-Run <id>` (un build précis), `-InstallDir <dossier>` (autre destination), `-NoStart` (ne lance pas l'app à la fin), `-Silent` (sans fenêtre, résultat annoncé au démarrage suivant).
Le script crée aussi le raccourci **Nemo PC** du menu Démarrer.

### Mise à jour en un clic (16/11/2026)

Revue du tour 2, C1 : l'élève bloqué par « Mise à jour nécessaire » n'a plus besoin de GitHub CLI.
1. **CI** (`pc-build.yml`, job `publish`, `main` seulement, jamais pour une PR) : le dossier construit (avec `manifest.json`) est compressé en `nemo-pc-<version>.zip` et
   envoyé dans le seau R2 `maj-moideici` (`nemo-pc/`), le zip d'abord, puis `nemo-pc/latest.json` en dernier. Format (comme Bulle, plus `minimum` et `notes` facultatifs) :
   `{ versionCode, versionName, file, sha256, size, minimum?, notes? }`, `versionCode` = n° de build ; `minimum` (version en dessous de laquelle l'app doit se mettre à jour)
   et `notes` viennent de `maj.json` à la racine du dépôt (à changer à la main quand une version devient obligatoire). Le jeton Cloudflare
   (secret `CLOUDFLARE_API_TOKEN`, conseillé : jeton R2 « Object Read & Write » limité au seau `maj-moideici`, avec `CLOUDFLARE_ACCOUNT_ID`) n'est donné qu'à l'étape d'envoi ; sans lui, rien n'est publié.
2. **Bouton « Installer »** (`SelfUpdater.cs`, logique testée dans `NemoPc.Core/Api/ServerUpdate.cs`) : `GET https://maj.moideici.tech/nemo-pc/latest.json`, public, **sans jeton**
   (« Mise à jour nécessaire » = version installée sous `minimum`) ; `file` doit être un simple nom `*.zip` ; refuse une version qui n'est pas plus récente ; demande confirmation ; télécharge `/nemo-pc/<file>` dans
   `%TEMP%\nemo-pc-update\<version>` en vérifiant **taille et SHA-256** (fichier effacé au moindre écart) ; extrait le zip (chemins hors du dossier refusés) ;
   lance le `scripts\install.ps1` **du paquet vérifié** avec `-Source` et `-Silent` (PowerShell caché), puis quitte. Refusé si une séance verrouillée commence pendant le téléchargement.
3. **Le script** revérifie chaque fichier contre `manifest.json`, garde l'ancienne version (`.previous`) et la remet en place si la nouvelle ne démarre pas ;
   une fenêtre UAC n'apparaît que si le surveillant du blocage de sites change (modèle du 15/11 inchangé). Le résultat est annoncé au démarrage suivant.
4. **Messages** : ni `gh`, ni `PowerShell`, ni `install.ps1` devant l'élève. Serveur de mises à jour injoignable : une phrase courte.
   Si rien n'est publié (404) et que `gh` est installé (poste de développeur), l'ancien chemin par `gh` est proposé ; sinon
   « Demande à ton parent… ».

Limites : le zip n'est pas signé Authenticode ; l'ancre de confiance est maj.moideici.tech en HTTPS (fichiers publics : taille et SHA-256 vérifiés, puis `manifest.json`). Une app installée
**avant** cette version garde l'ancien bouton, qui passe par le serveur Nemo (`/api/app/pc/latest`, relayé vers maj jusqu'au 31/01/2027), et se met à jour normalement.

**Mise à jour silencieuse et retour en arrière (06/11/2026, contrôle corrigé le 15/11/2026).** Avant de copier la nouvelle version, le script garde l'ancienne dans `<dossier d'installation>.previous`. Après le lancement, il vérifie que l'interface `NemoPc.exe` **lancée après l'installation** tourne encore 25 secondes plus tard (le surveillant n'est plus compté) ; sinon (ou si la copie échoue), il remet l'ancienne version en place, la relance et sort avec le code 3. Dans tous les cas il écrit `%LOCALAPPDATA%\NemoPc\update-result.json` (`ok`, `message`, `version`) : au démarrage suivant, l'app l'annonce par une notification (« Nemo PC est à jour » ou « Mise à jour annulée ») puis l'efface (`SelfUpdater.AnnounceResult`, logique pure `UpdateResult` dans `SelfUpdate.cs`, testée dans `SilentUpdateTests`). Lancé à la main, `install.ps1 -Silent` fait pareil sans fenêtre.

Une instance déjà lancée est arrêtée avant la mise à jour. Seule l'app (tâche `NemoPc`, **sans** privilèges) tourne depuis ce dossier ; le
surveillant du blocage de sites est dans `%ProgramFiles%\NemoPc\HostsHelper` (tâche `NemoPcHostsHelper`, compte SYSTEM) et n'est pas arrêté par une
mise à jour de l'app. Il n'est réinstallé (une fenêtre UAC) que si ses fichiers changent, ou pour migrer l'ancienne tâche (voir
[Migration](#migration-de-linstallation-existante-avant-le-15112026)). Un ancien surveillant `NemoPc.exe` élevé encore lancé (migration refusée)
est arrêté avec élévation (fenêtre UAC) ; refusée, le script s'arrête avec un message clair au lieu d'un « fichier verrouillé » à la copie.
Désinstaller : `scripts\uninstall.ps1` (voir [Sécurité du PC](#sécurité-du-pc-15112026)).
Copie dans `%LOCALAPPDATA%\Programs\NemoPc` (dossier stable, pour le démarrage automatique) et lance l'app. Au premier
démarrage, elle demande l'adresse du serveur et **ton jeton** (celui d'un profil de nemo ; il doit avoir accès
EcoleDirecte pour que les cours soient pris en compte), puis active le démarrage avec Windows (décochable dans le
menu). Le jeton est chiffré sur le disque avec DPAPI (compte Windows). Prérequis : Windows 11 (WebView2 inclus) et le
runtime **.NET 9 Desktop x64** pour le binaire `win-x64`, ainsi que **GitHub CLI (`gh`) connecté avec accès au dépôt** (de préférence un jeton
en lecture seule, voir [Sécurité du PC](#sécurité-du-pc-15112026)).
`global.json` fixe le **SDK 9.0.315**, avec `rollForward: latestFeature`, utilisé par la CI ; ce n'est pas une version du runtime à installer.
L'app cible `net9.0-windows`, les tests et le cœur `net9.0`.

**Avec le mode historique Claude, avant la première session verrouillée**, deux choses à faire une fois (menu de la barre des tâches, « Se
connecter à Claude… ») :

1. Te connecter à claude.ai dans la fenêtre qui s'ouvre — la session est conservée ensuite (même profil WebView2
   que le verrou).
2. Si ce n'est pas déjà fait sur ce compte claude.ai, ajouter le connecteur MCP `nemo` (Réglages → Connecteurs) :
   les instructions prêtes à l'emploi sont sur `<serveur>/agent-setup/prompt.md?key=<ton jeton>`.

Sans ça, le verrou s'ouvre quand même sur claude.ai, mais Claude ne peut pas construire de session (pas connecté,
ou pas d'accès à tes données).

Si tu choisis ChatGPT par son site, utilise « Se connecter à ChatGPT… » et « Ajouter Nemo à ChatGPT… ».
Pour le mode natif, connecte et teste un compte dans **Réglages → IA et comptes**, puis choisis « Qui construit mes sessions ? ».
Garde aussi le site de l'assistant prêt pour le repli. **Phiby** utilise un fournisseur natif connecté, choisi séparément dans sa section.

Fichiers de l'app : `%LOCALAPPDATA%\NemoPc` (`config.json`, `state.json`, `plan-cache.json`, `nemo-pc.log`,
`prefs.json`, `focus-state.json`, `secrets.json`, `models-catalog.json`, `phiby-sauvegardes/`, profils `webview/` et `webview-phiby/`).
Le journal note chaque lancement (pid, session, arguments) et chaque fin de processus avec son code ; s'il est
illisible, les lignes vont dans `%TEMP%\nemo-pc-secours.log`. Au démarrage du PC, tant que le planning ne peut pas être
lu (réseau pas prêt, « Hôte inconnu ») et que celui en cache est trop vieux pour verrouiller, un nouvel essai a lieu
toutes les 30 s au lieu de 15 min.

> Diagnostic : une application Windows « packagée » (MSIX — Claude Desktop, par exemple) et tout ce qu'elle lance voient
> une **copie privée** de `%LOCALAPPDATA%\NemoPc` (le dossier de l'app installée, lui, est partagé). Le 12/10, le journal
> y semblait muet depuis le 04/10 alors que le vrai journal était à jour, et une instance lancée de là tournait avec sa
> propre configuration. Pour lire le vrai dossier : le copier depuis une tâche planifiée ou un PowerShell ordinaire.
> `install.ps1` relance donc l'app par sa tâche `NemoPc` (contexte Windows normal).

## Développement

**Pas de compilation ni de lancement depuis les sources en local** (décision du 12/10/2026). Les modifications de l'app sont construites par la CI,
puis installées avec `scripts/install.ps1`. Pour les tests locaux seulement, le SDK est sélectionné par `global.json` ; la CI utilise la commande ci-dessous :

```powershell
dotnet test -c Release
```

> Obsolète : `dotnet run --project src\NemoPc` compilait puis lançait l'app en local. Ne plus l'utiliser ; lancer le binaire installé issu de la CI.

Les tests xUnit couvrent le cœur (planificateur, verrou, API, stockage, concentration/limites, créneaux partagés,
fournisseurs IA, comptes, modèles, Phiby, fichiers ouverts, tests de révision, contrôle du PC, aperçu du flux).
`ClaudeBuildPrompt.cs` est aussi lié au projet de tests. Ces tests ne valident pas l'interface WPF ni un compte IA réel.

Options de diagnostic, **seulement dans un build Debug** (15/11/2026 : le binaire Release de la CI, celui installé chez l'élève, les ignore ;
voir [Sécurité du PC](#sécurité-du-pc-15112026)) :

Dans les exemples, `NemoPc.exe` désigne un binaire **Debug** construit pour l'essai (`dotnet build src\NemoPc`, puis
`src\NemoPc\bin\Debug\net9.0-windows\NemoPc.exe`), jamais installé sur le PC de l'élève, suivi des options. La notation `a|b` dans les aperçus signifie « choisir a ou b » ;
ne pas passer la barre verticale au shell. Pour le thème, choisir `--theme dark` ou `--theme light`.

| Option | Effet |
|---|---|
| `--dev` | Esc ×3 déverrouille |
| `--test-lock N --test-url URL` | verrouille N secondes sur une page, sans serveur ni planning |
| `--dev --test-free N --test-url URL` | fenêtre de révision ORDINAIRE (comme « Réviser maintenant ») sur une page pendant N secondes, avec son double écran hors verrou (bouton « 2 écrans ») ; sans serveur ni planning |
| `--preview jacob` | la page de Jacob avec des devoirs d'exemple et un faux assistant (voir [Jacob](#jacob-le-mode-devoirs-25112026)) ; `--shot fichier.png` écrit une capture |
| `--self-complete MS` | après MS ms, la page poste elle-même un résultat « terminé » (teste le déverrouillage de bout en bout) |
| `--test-prewarm` | construit réellement une session en arrière-plan, sans verrou, puis la garde en réserve ; nécessite l'assistant et le serveur configurés |
| `--cache-reserve URL` | pré-visite une page et enregistre son URL comme réserve, sans reconstruire une session |
| `--test-limits type:minutes:valeur,…` | vérifie en vrai les **limites de temps** (ex. `app:1:notepad.exe,site:1:claude.ai`) : fenêtre au premier plan, app ouverte, notification à 5 min restantes, fermeture d'une app — sans serveur ni fichier hosts (un site épuisé journalise seulement les domaines qui seraient bloqués). À lancer avec `NEMO_PC_DATA` vers un dossier jetable |

**Limites de temps** (configurées sur `/planning`, onglet *Concentration PC*) : un temps maximum par jour sur un site ou
une app. `FocusRunner` compte l'usage toutes les 5 s (`LimitProbe` : app = fenêtre visible non réduite, site = nom du
site dans le titre de la fenêtre au premier plan ; `LimitTracker` : décompte pur, reprend après un redémarrage, repart de
zéro chaque jour), notifie à 5 min restantes puis réutilise les blocages existants — fichier hosts + extension Zen pour un
site (mêmes domaines que le mode exclusion, fusionnés), fermeture du processus (toutes les 2 s) pour une app. Rien n'est
compté ni bloqué pendant un verrou de révision ou un bypass.

En build Debug seulement : `NEMO_PC_DATA` redirige le dossier de données de l'app (jamais celui du surveillant, qui ne lit aucune variable),
`NEMO_PC_URL` / `NEMO_PC_TOKEN` fournissent la configuration sans passer par la fenêtre de paramètres, et les variables `WEBVIEW2_*` sont
transmises aux WebView2. Le binaire Release les ignore.

### Légèreté et mesure (22/12/2026)

- **Phiby ne se charge plus au démarrage** : sa page (WebView2, six processus) est créée à la première ouverture (raccourci, menu, accueil), pas 4 s après le lancement.
  Les réveils de l'app au repos sont rares : Phiby regarde l'écran toutes les 500 ms (150 ms seulement si le survol du bord est réglé), Jacob toutes les 2 s tant que rien n'est ouvert,
  les règles du mode concentration (2 s) ne tournent que pendant un mode inclusion, un bypass ou une app à fermer, les limites de temps toutes les 15 s quand il n'y en a aucune.
- **Serveur local de l'extension Zen** : une requête par tâche (un `/open` lent ne retient plus `/blocklist` ni `/ping`), la liste est lue à chaque requête, jamais gardée.
- **Publication précompilée** (ReadyToRun) sans ramasse-miettes en arrière-plan : démarrage plus court ; un ramassage complet 30 s après le lancement.
- **Mesurer** : `powershell -File scripts/perf.ps1 -Label x` (environ 3 min) publie une version de mesure (`-p:NemoPerfProbe=true`, jamais celle de la CI), la lance dans un
  dossier de données temporaire, contre un faux serveur local (`scripts/perf-fake-server.mjs`) et sur un autre port local, sans toucher au fichier hosts, au surveillant ni au démarrage avec Windows,
  puis écrit `artifacts/perf-x.json`. Résultats et méthode : [docs/perf-windows.md](docs/perf-windows.md).

## Structure

- `src/NemoPc.Core` — logique pure, sans interface : `SessionScheduler` (quand prévenir / verrouiller),
  `LockSession` (comment le verrou se termine), `RemoteStartPolicy` (accepter ou refuser un démarrage depuis le planning),
  `NemoApiClient`, créneaux partagés (`SharedSlots`), bail et sorties d'urgence (`SharedGuards`), concentration/limites,
  fournisseurs IA et comptes, génération en arrière-plan (`NativePolicy`, `BuildOrchestrator`, `SessionBuildAgent`, `BuildToolGuard`, `BuildFailure`, `GenerationStatusHub`, `GenerationLedgerStore`), outils Phiby, stockage (état, configuration chiffrée, cache du planning),
  Jacob (`Homework/` : liste, statuts, paliers, relecture, moteur, pont ; `Layout/PanelLayout` : dispositions d'écran).
- `src/NemoPc` — WPF + WebView2 : fenêtres du verrou, icône de la barre des tâches, paramètres, orchestration ; `Jacob/` (fenêtre, barre d'application, contrôleur, réglages) et `Assets/Jacob` (la page).
- `src/NemoPc.HostsHelper` — `NemoPcHostsHelper.exe`, le seul programme élevé : installé dans `%ProgramFiles%\NemoPc\HostsHelper`, tâche SYSTEM,
  tube nommé, écriture du fichier `hosts` et des stratégies DNS. Sa logique pure (validation, réécriture, manifeste, tâche) est dans
  `NemoPc.Core/Security`, testée dans `PcSecurityTests`.
- `tests/NemoPc.Tests` — xUnit sur le cœur.
- `zen-extension/` — extension de blocage réseau pour Zen/Firefox, avec popup de diagnostic ; distincte de l'app WPF.
- `scripts/install.ps1` — installation/mise à jour depuis la CI ; `scripts/uninstall.ps1` — désinstallation avec remise en état de `hosts` et des
  stratégies DNS ; `scripts/make-icon.ps1` — génération de l'icône.
- `.github/workflows/pc-build.yml` — tests et publication du binaire Windows.
- `.fiche-exemple/` — exemple de fiche HTML et son générateur `build.mjs` ; ce dernier dépend d'un chemin absolu vers le dépôt sœur
  et d'assets d'un serveur d'aperçu sur le port 8799. Ce n'est pas une commande autonome de construction de l'app.

## Logo et bandeau vivants

Le bandeau du verrou (et de « Réviser maintenant ») et l'écran secondaire suivent la session en direct, grâce aux
événements que les pages de nemo-https envoient par `onNemoEvent` (`public/static/logofx.js` : `answer`,
`transition`, `stage`, `sessionEnd` ; voir `WebShim.cs`) :

- **Logo** (`LogoMark.cs`) : la bulle prend exactement la place d'un « o » (centrée sur la hauteur des minuscules,
  mesurée sur la police) ; bonne réponse = saut + vert, erreur = secousse + rose, transition = petit bond, fin = rebond
  jaune ; série de 3 bonnes réponses ou plus = pastille corail « ×N ». Sans mouvement si Windows coupe les animations.
- **Bandeau** : depuis la mise en page « jauge » de nemo-https, la page d'exercice a son PROPRE bandeau de jeu (série
  gardée entre les étapes et les sessions, multiplicateur d'XP, niveau, progression, score, effets qui envahissent
  l'écran). Le bandeau natif se réduit alors au compte à rebours, aux avis et aux boutons du verrou (l'événement `stage`
  porte `gameBar: true`) ; il retrouve logo, matière, score et série sur une page qui n'a pas de bandeau de jeu (fiche
  imprimable) et pendant la construction avec Claude.
- **Écran secondaire** (`CoverWindow.cs`) : grand logo qui réagit pareil, matière en cours — annoncée en grand avec un
  rebond quand elle change (comme l'annonce plein écran de la page) —, score et série ; un écran branché en cours de
  route reprend l'état.

Aperçu : `NemoPc.exe --preview lockbar|cover --theme dark|light --shot fichier.png` (état de démonstration).

## Charte graphique

Les surfaces natives (barre du verrou, recouvrement des écrans secondaires, paramètres, reprise, confirmation, menu du
tray, popup de l'extension Zen) suivent la charte Nemo V1 : `src/NemoPc/Charte.cs` (palette clair/sombre selon Windows,
ou `NEMO_THEME=dark|light`), polices embarquées dans `src/NemoPc/Assets/Fonts` (OFL), icône du tray = la bulle
(`scripts/make-icon.ps1` régénère `app.ico`). Aperçu sans verrou :
`NemoPc.exe --preview settings|resume|confirm|cover|lockbar|tray --theme dark|light --shot fichier.png`.
Les notifications (bulles Windows) et les pages web (WebView2) ne sont pas stylables ici.

## Thème Sobre (13/11/2026)

Les nouveaux profils commencent avec le thème **Sobre**, clair ou sombre selon Windows, sans ombre ni lueur. Les choix déjà enregistrés, dont « Auto », restent inchangés et les thèmes de fête gardent la priorité. Dans Réglages → Apparence, le thème Sobre permet de choisir la police (charte, Georgia, Segoe UI ou DM Mono) et le niveau d'animation (aucune, sobre ou marquée). « Réduire les animations », le réglage de mouvement réduit du profil et l'option Windows coupent les animations.

Sur l'accueil Sobre, les matières gardent chacune leur teinte claire ou sombre : maths, français, SVT, histoire-géo, langues, physique-chimie/technologie, arts et EPS. La classification ignore accents et majuscules ; une matière inconnue reste neutre. Les barres utilisent la pastille de la palette matière, les libellés sa paire fond/encre.

Les cartes entrent en cascade (420 ms, décalage de 45 ms, glissement de 8 px), les barres de semaine et de matière poussent, l'anneau de note se trace et les compteurs montent en 700 ms. Une seule courbe CubicEase Out, sans rebond. En mode marqué, l'entrée et les barres durent 672 ms, le décalage passe à 72 ms et le glissement à 16 px ; seul le point « session » respire en boucle. Aucune animation ajoutée au verrou ou au blocage. Le dépôt PC ne contient pas l'interface Android « Teste-moi ».

## Documentation

`docs/README.md` indexe les documents de `docs/` avec leur statut (Réalisé, En cours, Obsolète, Idée) ; le test `DocsIndexTests` échoue si un fichier de `docs/` n'y figure pas ou si un statut est inconnu.

## EcoleDirecte lu par ce PC

Depuis fin novembre 2026, EcoleDirecte refuse le serveur Nemo. L'app peut lire le compte depuis le PC et envoyer au serveur l'emploi du temps, les devoirs et les notes (`Core/EcoleDirecte/`, `EcoleDirecte/`). Réglages → Profil et connexion → **EcoleDirecte**. Réservé au compte administrateur de Nemo.

- **Identifiants** : saisis par l'élève, chiffrés avec DPAPI dans `ecoledirecte.json`, gardés seulement après une connexion réussie, envoyés au seul service EcoleDirecte (aucune redirection suivie). « Oublier mes identifiants » supprime le fichier et efface les données du serveur.
- **Identité** : Nemo se présente sous son nom (`NemoRevision/1.0`), sans faux navigateur ni fausse origine. **S'il est refusé, il s'arrête** (12 h de pause) et ne cherche pas à passer le filtre.
- **Rythme** : toutes les 6 h ; **au démarrage de l'app et 30 s après une sortie de veille, dès que la dernière lecture réussie a plus de 3 h** (`EdSyncPolicy.OnStartOrWake`, `EdRuntime`) ; la pause qui suit un refus 403 (12 h) est toujours respectée, même après une veille. Un appel à la fois, jamais de renouvellement de jeton. Réseau coupé : nouvel essai après 10 min. Mot de passe refusé, compte bloqué ou question de sécurité : arrêt jusqu'à une action de l'élève. La question de sécurité n'est jamais devinée (un seul essai).
- **Essayé** : avec un faux EcoleDirecte, de bout en bout jusqu'aux outils du serveur local. Contre le vrai service, seule la première requête anonyme est acceptée à ce jour : **la connexion avec un vrai compte reste à essayer**.
- L'API n'est pas officielle : elle peut changer sans prévenir.
