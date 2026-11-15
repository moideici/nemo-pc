# Vérification sur écran réel — checklist (plan E29)

Cette liste dit ce qui a été **vérifié sur du vrai matériel** et ce qu'il reste à contrôler à la main, avec comment. Machine de la dernière vérification (04/11/2026) : portable Windows 11, un seul écran 1920 × 1200 mis à l'échelle à 125 % (1536 × 960 logiques, 120 DPI), carte AMD Radeon 780M ; téléphone Motorola Moto G56 5G (Android, débogage USB).

## Fait

| Contrôle | Résultat | Comment |
|---|---|---|
| Installation du build CI sur le PC | OK (0.1.65) | `scripts/install.ps1 -Silent` |
| Mise à jour silencieuse : aucune fenêtre, résultat écrit | OK | `%LOCALAPPDATA%\NemoPc\update-result.json` : `ok: true`, version, date ; l'app tourne 25 s après le lancement (contrôle du script) |
| Accueil à 125 % : cartes, textes, barre de défilement | OK | capture `--preview home` (voir ci-dessous) |
| Thèmes d'écran sur le PC : Néon (lueur + quadrillé), Cosmos (lueur), Cahier (quadrillé + écriture manuscrite), Crépuscule (dégradé) | OK | captures `NEMO_PREVIEW_THEME=<id> --preview home --shot` |
| Décor de fête sur l'accueil du PC | OK | `NEMO_PREVIEW_TODAY=2026-12-24 NEMO_PREVIEW_DECOR=14,3` : « Ton sapin : 7 boules, 3 cadeaux » |
| Installation de l'APK sur le téléphone, données et jeton conservés | OK (0.17.141) | `scripts/update-app.ps1`, `adb install -r` |
| Diagnostic de signature | OK | `update-app.ps1 -Diagnose` : mêmes certificats (SHA-256 `bdeb26ec…`) |
| Accueil du téléphone avec le thème Néon (lueur rose, quadrillé léger, bouton cyan, « Quoi de neuf ») | OK | `adb exec-out screencap` |

Capture d'aperçu en ligne de commande, utile à chaque changement visuel :

```powershell
dotnet run --project src/NemoPc -- --preview home --shot accueil.png
# options : NEMO_PREVIEW_THEME=neon, NEMO_PREVIEW_TODAY=2026-12-24, NEMO_PREVIEW_DECOR=14,3, NEMO_PREVIEW_SCROLL=900, NEMO_PREVIEW_DELAY=1400
```

## À contrôler à la main (non vérifiable depuis cette session)

- [ ] **Sobre** : vérifier clair/sombre Windows, les huit teintes matière (dont EPS et Éducation physique et sportive), matière inconnue neutre, et les quatre polices. Changer de thème puis revenir : accueil complet, navigation utilisable.
- [ ] **Animations Sobre** : cascade, barres, anneau et compteurs aux trois niveaux ; seul le point session respire en marqué. Activer « Réduire les animations », le mouvement réduit du profil ou désactiver les animations Windows pendant un mouvement : état final immédiat. Vérifier aussi navigation, fermeture et redimensionnement pendant les animations.

- [ ] **Accueil clair (15/11/2026)** : à 100, 125 et 150 %, clair et sombre : « Commencer ma séance · 25 min » seule action en grand, « Ou bien » en dessous, rien de coupé ; le cahier de texte passe à la ligne ; barres Matières visibles.
- [ ] **Clavier** : dans la fenêtre principale, Tab parcourt les pastilles de navigation, les segments de durée, les champs, les boutons, les cartes et les raccourcis ; l'anneau de focus se voit en clair et en sombre ; Entrée et Espace activent.
- [ ] **Paramètres et Session interrompue à 150 % sur un écran 1080p** : la fenêtre tient dans l'écran, le contenu défile, « Enregistrer » / « Tester la connexion » restent visibles en bas ; « Reprendre » et « Recommencer à zéro » sur une ou deux lignes, jamais coupés ; Échap ferme (= plus tard).
- [ ] **Icône de la barre des tâches** : un simple clic gauche ouvre Nemo ; « Ouvrir Nemo » en gras dans le menu ; Réviser → « Commencer ma séance ».
- [ ] **Session interrompue au démarrage** (veille pendant un créneau, réveil en heure neutre puis relance) : le mode concentration et Phiby démarrent sans attendre la réponse ; la fenêtre de choix apparaît une seule fois même après un second réveil.
- [ ] **Réglages → IA et comptes / Système** : « Afficher : réglages avancés » déplie le modèle de l'assistant, le connecteur, les prompts longs et le diagnostic ; l'état reste en changeant d'onglet.

À cocher à chaque version qui touche le verrou, le focus ou les fenêtres. Chaque ligne dit quoi faire et ce qu'on doit voir.

- [ ] **Mode focus, un écran** : lancer une séance de 15 min. Le verrou couvre l'écran, la barre du haut montre le temps restant, « Déverrouiller » n'est proposé qu'après la fin ou avec une sortie d'urgence.
- [ ] **Double écran, exercice ordinaire** (deux moniteurs) : lancer une séance de QCM. La question est seule, en grand, sur l'écran principal Windows ; l'autre écran montre la progression, le temps, les zones, un grand brouillon et la calculatrice. Répondre : la progression avance aussi sur l'autre écran. Aucune réponse ni résultat n'est envoyé deux fois (vérifier le bilan de fin et la page Statistiques).
- [ ] **Double écran, problème sur documents** : dans un parcours, une étape « problème » met l'énoncé et les documents sur l'autre écran ; l'étape suivante (ordinaire) y remet le suivi et les outils, sans fermer ni faire clignoter la fenêtre.
- [ ] **Tout sur un seul écran** : cliquer « Tout sur un seul écran » sur le 2e écran : tout revient sur l'écran principal, l'autre redevient une couverture, jusqu'à la fin de la séance.
- [ ] **Double écran après l'essai du 15/11/2026** (problème dans un parcours, deux moniteurs). Avant : noter dans Paramètres > Système > Écran la résolution et l'échelle de chaque écran. Après : lire le journal (`%LOCALAPPDATA%\NemoPc`, par la tâche planifiée) ; chaque ligne citée ci-dessous doit y être.
  - [ ] **Étape « problème »** : à l'arrivée, le 2e écran garde la couverture (fond de caractères) jusqu'au chargement, puis montre l'énoncé et les documents seuls, jamais la page complète avec « Un deuxième écran est branché / Séparer sur 2 écrans ». Pendant le chargement, l'écran principal montre tout (pas « Énoncé et documents sur l'autre écran »). Journal : `Page : « problem » annoncé par … — retenu`, puis `« single » … — ignoré (le document a déjà dit « problem »)`, puis `Double écran : Open — ouverture ; 2e fenêtre docs … ; page problème` et enfin `Keep — à jour … principale « work »`.
  - [ ] **Tout regrouper puis Séparer** sur cette étape : « Tout regrouper ici » ferme la 2e fenêtre (couverture) et met tout dans la page ; « Séparer sur 2 écrans » rouvre l'énoncé et les documents (rôle docs, jamais outils). Recommencer 3 fois rapidement : une seule 2e fenêtre, l'état final suit le dernier clic. Journal : `« Tout regrouper » cliqué`, `« Séparer sur 2 écrans » cliqué`.
  - [ ] **« Tout sur un seul écran » depuis le 2e écran** (documents, puis outils) : tout revient sur l'écran principal ; « Séparer » dans la page principale le rouvre.
  - [ ] **Étape suivante (ordinaire)** : la même fenêtre passe aux outils (`Switch — rôle docs -> aside`), sans boîte « Quitter le site ? » et sans `2e fenêtre lente à charger` dans le journal.
  - [ ] **Liens dans la 2e fenêtre** : cliquer un lien d'étape ou « Quitter » dans la copie : rien ne se passe (journal : `navigation de la page vers … refusée`).
  - [ ] **Placement** : journal `2e fenêtre (docs) : écran \\.\DISPLAY2 1360×768 en (…), fenêtre 1360×768 en (…), 96 DPI (100 %) — calée`. Une ligne « DÉCALÉE » qui ne se corrige pas dans la seconde est un défaut. À l'œil : aucun bord du bureau visible sur le 2e écran. Pour une capture fiable, capturer **ce seul écran** (Win+Maj+S, plein écran sur le 2e) : une capture de tous les écrans montre en noir la zone hors écran quand les écrans n'ont pas la même hauteur.
  - [ ] **Échelle 125 % ou 150 % sur le 2e écran** : même contrôle ; une ligne `échelle 96 -> 144 DPI, recalage` suivie d'une ligne « calée ».
  - [ ] **Débrancher le 2e écran sur une étape problème** : tout revient dans la page principale (`Close`), pas d'écran libre. Le rebrancher : documents rouverts (`Open`). Journal : `Écrans changés : …`.
  - [ ] **Pause d'urgence sur une étape problème** : la 2e fenêtre ne réapparaît pas pendant la pause ; à la reprise elle revient au bon rôle, couverture devant tant qu'elle n'est pas prête.
  - [ ] **Fin de séance** sur un problème puis page de résultats : la 2e fenêtre se ferme, plus de couverture, PC libre.
  - [ ] **Jamais coincé** : couper le réseau pendant un changement d'étape : `2e fenêtre lente à charger … nouvel essai dans 10 s`, la page principale garde tout et l'élève peut répondre.
- [ ] **Échelles différentes** (100 % sur un écran, 150 % sur l'autre, et l'inverse) : sur chaque écran, la fenêtre occupe exactement l'écran ; le bas de la page (boutons, barre du bas) est visible ; la carte défile quand la question est longue.
- [ ] **Débrancher l'écran principal en pleine séance** : la question passe sur l'écran restant, sans écran libre ni fenêtre hors champ. Rebrancher : la 2e fenêtre revient.
- [ ] **Écran unique, petite hauteur** (portable 1366×768, ou échelle 150 %) : aucune ligne de choix écrasée ni texte coupé ; la carte défile si besoin.
- [ ] **Plusieurs écrans** : brancher un second écran (étendre). Chaque écran reçoit sa fenêtre de couverture (`CoverWindow`), aucune fenêtre n'est hors champ ; débrancher en pleine séance ne laisse pas d'écran libre.
- [ ] **DPI différents** (100 % sur un écran, 150 % sur l'autre) : les textes et boutons restent nets et entiers des deux côtés ; l'accueil ne se rogne pas.
- [ ] **Export PDF** d'un exercice (menu d'impression de la page, puis « Enregistrer en PDF ») : mise en page A4 propre, pas de bouton parasite.
- [ ] **Notification hors focus** : hors séance, une notification de l'app (rappel de révision) apparaît, un clic ouvre l'accueil ; pendant une séance, aucune notification ne perce.
- [ ] **Bascule des thèmes à minuit** : laisser l'app ouverte au passage d'une fenêtre de fête (ou changer l'heure Windows de quelques minutes avant minuit, date de Paris) : le thème de la fête s'applique sans redémarrer, puis le thème choisi revient à la fin.
- [ ] **Migration du blocage de sites (15/11/2026)** sur le PC qui a l'ancienne tâche : lancer `install.ps1` ; **une** fenêtre UAC « NemoPcHostsHelper.exe ». Ensuite : `%ProgramFiles%\NemoPc\HostsHelper\NemoPcHostsHelper.exe` existe ; `%ProgramFiles%\NemoPc\logs\hosts-helper.log` dit « Surveillant installé et actif » ; dans un PowerShell administrateur, `schtasks /Query /TN NemoPcHostsHelper /V /FO LIST` montre « Exécuter en tant que : SYSTEM » et la commande dans Program Files ; plus aucun `NemoPc.exe` élevé. Une 2e mise à jour de l'app sans changement du surveillant : **aucune** fenêtre UAC.
- [ ] **Blocage de sites après migration** : pendant un créneau « maison », un site exclu ne s'ouvre pas dans Edge, Chrome et Firefox ; le journal du surveillant note « Fichier hosts : N domaine(s) bloqué(s) » ; à la fin du créneau, le bloc `# NEMO-FOCUS-START` disparaît du fichier `hosts`. Créer `%LOCALAPPDATA%\NemoPc\hosts-watch.stop` ou y écrire `hosts-domains.json` ne change plus rien.
- [ ] **Options de test ignorées** : ajouter `--dev` à la tâche `NemoPc` (ou lancer le binaire installé avec `--dev --test-lock 30 --test-url …`) : l'app démarre normalement, Échap ×3 ne fait rien, aucun faux verrou.
- [ ] **Retour en arrière de la mise à jour** : (en essai seulement) remplacer `NemoPc.exe` d'un build par un fichier cassé dans un artefact local puis lancer `install.ps1 -Silent -Run <id>` : l'ancienne version doit revenir seule, `update-result.json` dire `ok: false`, et la notification « Mise à jour annulée » apparaître au démarrage suivant.
- [ ] **Téléphone** : widget « Nemo aujourd'hui » posé sur l'écran d'accueil, aux couleurs du thème ; verrou du téléphone aux couleurs du thème ; décor de fête sur l'accueil un jour de fête.
- [ ] **Pause d'urgence pendant un verrou** : cliquer « Pause 5 min » dans la barre (deux appuis). Les fenêtres du verrou disparaissent, la petite fenêtre « PAUSE » en bas à droite compte à rebours ; le PC est utilisable. À la fin (ou « Reprendre maintenant ») le verrou revient au premier plan sur tous les écrans, sans que le créneau ait bougé. Épuiser les 2 pauses du jour (aussi depuis le téléphone) : le bouton annonce « Plus de pause aujourd'hui ». Lancer une pause dans les 5 dernières minutes : elle s'arrête à l'heure de fin et libère le PC.
- [ ] **Barre du verrou sur le lecteur de séance** : avec une séance d'exercice, une seule indication du temps restant (celle de la page) ; la barre native est fine (pause, avis), sans pastille de compte à rebours, et ne rogne pas la page. Sur la page d'attente ou Claude, la pastille native est visible.
