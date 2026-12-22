# Documentation de Nemo PC

Dernière mise à jour : 2026-12-22

Pour installer ou utiliser l'app, commencer par le [README du dépôt](../README.md). Cet index liste les documents de `docs/` avec leur statut :
**Réalisé**, **En cours**, **Obsolète** ou **Idée**. Le test `DocsIndexTests` vérifie que chaque fichier de `docs/` y figure avec un statut connu.

| Document | Objectif en une phrase | Statut | Code concerné |
|---|---|---|---|
| [README.md](README.md) | Orienter dans les documents et expliquer leur état. | Réalisé | [README du dépôt](../README.md) |
| [verification-ecran-reel.md](verification-ecran-reel.md) | Dire ce qui a été vérifié sur du vrai matériel (écran 125 %, installation, mise à jour) et ce qu'il reste à contrôler à la main. | En cours | `src/NemoPc/`, `scripts/install.ps1` |
| [regle-de-session.md](regle-de-session.md) | Dire la règle de session de décembre 2026 : 30 minutes au plus, verrou facultatif et éteint par défaut, séance sans verrou si le verrou ne peut pas se poser. | Réalisé | `src/NemoPc/SessionRunner.cs`, `src/NemoPc.Core/Api/SharedGuards.cs`, `src/NemoPc.Core/Locking/LockSession.cs` |
| [perf-windows.md](perf-windows.md) | Mesurer et alléger l'app sous Windows (démarrage, mémoire, processeur, WebView2, réveils, journal, serveur local de l'extension Zen) : méthode, avant/après, choix. | Réalisé | `scripts/perf.ps1`, `src/NemoPc/PhibyController.cs`, `src/NemoPc/Focus/` |
| [phiby-competences.md](phiby-competences.md) | Décrire les nouvelles compétences de Phiby (visionneuse web, recherche, pilotage de pages, formats) et leurs garde-fous. | En cours | `src/NemoPc.Core/Ai/WebPolicy.cs`, `PhibyWebTools.cs`, `DocumentText.cs`, `src/NemoPc/PhibyBrowserWindow.cs` |
