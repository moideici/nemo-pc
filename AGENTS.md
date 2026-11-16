# AGENTS.md — nemo-pc

Règles pour les agents IA (Claude Code, Codex…) et pour toute personne qui travaille sur ce dépôt.
Vue d'ensemble de Nemo : dépôt `moideici/nemo-docs` (`ARCHITECTURE.md`).

## Commandes
- Tests : `dotnet test -c Release` (SDK .NET 9, voir `global.json`).
- Mettre à jour l'app : le bouton « Installer » de l'accueil (zip publié par la CI dans R2 `nemo-releases`, téléchargé depuis le serveur Nemo sans gh, taille et SHA-256 vérifiés, puis `install.ps1 -Source` ; README, « Mise à jour en un clic »).
- Première installation ou poste de développeur : `scripts/install.ps1` (télécharge par gh le dernier build CI réussi de `main`, vérifie `manifest.json`). **Il arrête l'app et peut demander une fenêtre UAC** (installation, mise à jour ou migration du surveillant du blocage, `%ProgramFiles%\NemoPc\HostsHelper`, compte SYSTEM) : à lancer par l'élève ou avec son accord explicite, jamais en silence. Désinstaller : `scripts/uninstall.ps1`.
- Sécurité : seul `NemoPcHostsHelper.exe` tourne élevé, depuis `%ProgramFiles%` ; ne jamais faire lancer avec élévation un fichier d'un dossier modifiable par l'élève, ni faire lire au surveillant en mode service (`--serve`) un fichier ou une variable que l'élève contrôle. Les options de test (`--dev`, `--test-*`…) n'existent qu'en build Debug (README, « Sécurité du PC »). Ne jamais modifier la vraie tâche `NemoPcHostsHelper` ni le vrai fichier `hosts` pendant un développement. Le surveillant n'est lancé avec élévation que si l'empreinte de ses fichiers égale celle gravée dans `NemoPc.exe` par la CI (`-p:NemoHelperDigest`, voir README « Verrou inviolable ») : garder la publication du surveillant AVANT celle de l'app dans `pc-build.yml`. La première fenêtre UAC ne s'accepte qu'après une installation fraîche depuis le canal officiel (README).

## Règles de travail
- Cette machine n'est pas la machine principale : chaque changement est **commité ET poussé**, avec un message clair.
- **Le build Windows n'est construit que par la CI** (workflow `Nemo PC`, version `0.1.<n° de build>`) : on ne compile pas une version à installer sur une machine.
- Une branche par sujet (`feature/…`, `fix/…`), fusion par pull request, **branche supprimée après fusion**.
- **Documentation toujours à jour** : tout changement de comportement met à jour `README.md`.
- **Changement de doc seule** : ajouter `[skip ci]` au message de commit (sinon un build complet est relancé).
- Si une demande de nouvelle fonction arrive alors qu'un point plus important ou plus grave est en attente, le dire avant de commencer.
- Ne jamais écrire de secret (jetons, clés) dans le dépôt, un brief ou un message de commit.
