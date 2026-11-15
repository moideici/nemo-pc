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

À cocher à chaque version qui touche le verrou, le focus ou les fenêtres. Chaque ligne dit quoi faire et ce qu'on doit voir.

- [ ] **Mode focus, un écran** : lancer une séance de 15 min. Le verrou couvre l'écran, la barre du haut montre le temps restant, « Déverrouiller » n'est proposé qu'après la fin ou avec une sortie d'urgence.
- [ ] **Double écran, exercice ordinaire** (deux moniteurs) : lancer une séance de QCM. La question est seule, en grand, sur l'écran principal Windows ; l'autre écran montre la progression, le temps, les zones, un grand brouillon et la calculatrice. Répondre : la progression avance aussi sur l'autre écran. Aucune réponse ni résultat n'est envoyé deux fois (vérifier le bilan de fin et la page Statistiques).
- [ ] **Double écran, problème sur documents** : dans un parcours, une étape « problème » met l'énoncé et les documents sur l'autre écran ; l'étape suivante (ordinaire) y remet le suivi et les outils, sans fermer ni faire clignoter la fenêtre.
- [ ] **Tout sur un seul écran** : cliquer « Tout sur un seul écran » sur le 2e écran : tout revient sur l'écran principal, l'autre redevient une couverture, jusqu'à la fin de la séance.
- [ ] **Échelles différentes** (100 % sur un écran, 150 % sur l'autre, et l'inverse) : sur chaque écran, la fenêtre occupe exactement l'écran ; le bas de la page (boutons, barre du bas) est visible ; la carte défile quand la question est longue.
- [ ] **Débrancher l'écran principal en pleine séance** : la question passe sur l'écran restant, sans écran libre ni fenêtre hors champ. Rebrancher : la 2e fenêtre revient.
- [ ] **Écran unique, petite hauteur** (portable 1366×768, ou échelle 150 %) : aucune ligne de choix écrasée ni texte coupé ; la carte défile si besoin.
- [ ] **Plusieurs écrans** : brancher un second écran (étendre). Chaque écran reçoit sa fenêtre de couverture (`CoverWindow`), aucune fenêtre n'est hors champ ; débrancher en pleine séance ne laisse pas d'écran libre.
- [ ] **DPI différents** (100 % sur un écran, 150 % sur l'autre) : les textes et boutons restent nets et entiers des deux côtés ; l'accueil ne se rogne pas.
- [ ] **Export PDF** d'un exercice (menu d'impression de la page, puis « Enregistrer en PDF ») : mise en page A4 propre, pas de bouton parasite.
- [ ] **Notification hors focus** : hors séance, une notification de l'app (rappel de révision) apparaît, un clic ouvre l'accueil ; pendant une séance, aucune notification ne perce.
- [ ] **Bascule des thèmes à minuit** : laisser l'app ouverte au passage d'une fenêtre de fête (ou changer l'heure Windows de quelques minutes avant minuit, date de Paris) : le thème de la fête s'applique sans redémarrer, puis le thème choisi revient à la fin.
- [ ] **Retour en arrière de la mise à jour** : (en essai seulement) remplacer `NemoPc.exe` d'un build par un fichier cassé dans un artefact local puis lancer `install.ps1 -Silent -Run <id>` : l'ancienne version doit revenir seule, `update-result.json` dire `ok: false`, et la notification « Mise à jour annulée » apparaître au démarrage suivant.
- [ ] **Téléphone** : widget « Nemo aujourd'hui » posé sur l'écran d'accueil, aux couleurs du thème ; verrou du téléphone aux couleurs du thème ; décor de fête sur l'accueil un jour de fête.
- [ ] **Pause d'urgence pendant un verrou** : cliquer « Pause 5 min » dans la barre (deux appuis). Les fenêtres du verrou disparaissent, la petite fenêtre « PAUSE » en bas à droite compte à rebours ; le PC est utilisable. À la fin (ou « Reprendre maintenant ») le verrou revient au premier plan sur tous les écrans, sans que le créneau ait bougé. Épuiser les 2 pauses du jour (aussi depuis le téléphone) : le bouton annonce « Plus de pause aujourd'hui ». Lancer une pause dans les 5 dernières minutes : elle s'arrête à l'heure de fin et libère le PC.
- [ ] **Barre du verrou sur le lecteur de séance** : avec une séance d'exercice, une seule indication du temps restant (celle de la page) ; la barre native est fine (pause, avis), sans pastille de compte à rebours, et ne rogne pas la page. Sur la page d'attente ou Claude, la pastille native est visible.
