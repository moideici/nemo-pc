# Légèreté de l'app PC sous Windows (22/12/2026)

Mission : rendre l'app plus légère et plus rapide **sans retirer de fonction** et sans toucher aux garanties du verrou (30 minutes au plus, séance sans verrou en cas de panne).

## Mesurer

`powershell -File scripts/perf.ps1 -Label x` (environ 3 min 30, `-SkipBuild` pour réutiliser une publication) :

- publie l'app comme la CI (`-c Release -r win-x64 --self-contained false`) avec `-p:NemoPerfProbe=true` : cette sonde (jamais dans la CI) permet seulement `NEMO_PC_DATA`, `NEMO_PC_URL`, `NEMO_PC_TOKEN` et `NEMO_PC_PORT`, et coupe le surveillant du fichier hosts, la migration de l'ancienne tâche, le démarrage avec Windows et la fenêtre « Quoi de neuf » ;
- lance chaque instance dans un dossier de données temporaire, contre un faux serveur local (`scripts/perf-fake-server.mjs`, qui compte aussi les requêtes) et sur un autre port local que 58734 : l'app installée peut tourner à côté, `%LOCALAPPDATA%\NemoPc` n'est jamais lu ;
- 5 démarrages à froid (de `Process.Start` à la fenêtre « Nemo » visible, animation de 2,3 s comprise), puis une instance `--tray` laissée 2 minutes ;
- mémoire = jeu de travail privé de l'app + de ses WebView2 ; processeur = temps cumulé sur 2 min (et sur la dernière minute) ; réveils = changements de contexte des fils (compteur Windows) par minute sur la dernière minute ; WebView2 = processus `msedgewebview2` descendants ; journal = octets écrits sur la dernière minute, ramenés à l'heure ;
- n'arrête que les processus qu'il a lancés, puis efface le dossier temporaire. Résultat dans `artifacts/perf-<label>.json`.

« Avant » = le commit `ec2053d` (code d'origine + sonde), « après » = la branche, même script, même machine, l'une après l'autre.

## Avant / après

| Mesure | Avant | Après |
|---|---|---|
| Démarrage à froid → accueil visible (médiane de 5, animation de 2,3 s comprise) | 3 417 ms | 3 314 ms |
| Mémoire privée au repos après 2 min (app + WebView2) | 163 Mo (54 + 109) | 48 Mo |
| Processus WebView2 au repos | 6 | 0 |
| Processeur au repos, 2 min (app + WebView2, % d'un cœur) | 2,5 % | 0,39 % |
| Processeur, dernière minute (app + WebView2) | 0,37 % | 0,23 % |
| Réveils de l'app par minute (changements de contexte) | 6 221 | 1 627 |
| Réveils des WebView2 par minute | 1 823 | 0 |
| Requêtes au serveur par minute (sync de présence) | 2 | 2 |
| Journal, régime établi | 0 octet/h | 0 octet/h |
| Journal au démarrage | 936 octets, 11 lignes | 868 octets, 10 lignes |
| `/blocklist`, médiane | 1 ms | 1 ms |

Le bruit existe : trois passages « avant » ont donné 3 123, 6 221 et 7 491 réveils par minute, deux passages « après » 560 et 1 627 ; la mémoire (163 → 48 Mo) et les 6 → 0 processus sont stables d'un passage à l'autre. Le démarrage est dominé par l'animation d'accueil (2,3 s, voulue) : le gain réel est de l'ordre de 100 à 300 ms (essai alterné de 8 lancements : médiane de l'accueil 3 919 → 3 590 ms).

## Causes et corrections

1. **Phiby préchargé** (`PhibyController.Start`) : 4 s après chaque lancement, une fenêtre cachée chargeait la page de Phiby dans WebView2, soit six processus et environ 110 Mo, toute la journée, même si l'élève n'ouvrait jamais Phiby. Elle est maintenant créée à la première ouverture (raccourci, menu, accueil) : la toute première ouverture prend un peu plus de temps, c'est le seul changement visible. Jacob, le scan des contrôles et les fenêtres de séance étaient déjà créés à la demande.
2. **Minuteries** (sur le fil de l'interface, chacune coûte un réveil, soit 4 à 10 changements de contexte) :
   - Phiby : 150 ms (6,7 réveils/s) → 500 ms, et 150 ms seulement quand le survol du bord est réglé et le panneau caché ;
   - Jacob : 500 ms → 2 s tant que rien n'est ouvert (ni fenêtre, ni pont, ni reprise en attente) ; la fenêtre utilisée est relue à chaque ouverture ;
   - mode concentration : le passage de 2 s (programmes du mode inclusion, apps à fermer, fin du bypass) ne tourne plus que s'il a quelque chose à faire ; les limites de temps passent de 5 s à 15 s quand il n'y en a aucune (le compte repart de l'arrivée d'une limite, rien n'est rattrapé à tort) ;
   - inchangées : synchro de présence (30 s, 10 s seulement si une séance est à moins de 30 min ou en cours), planificateur 15 s, garde des programmes lourds (pendant un verrou seulement), relecture du planning 15 min.
3. **Serveur local de l'extension Zen** : la boucle traitait les requêtes l'une après l'autre ; une seule lente (par exemple `/open`, qui attend l'app) retenait `/blocklist` et `/ping` derrière elle. Une requête par tâche maintenant, liste lue à la demande, sérialiseur chauffé au démarrage. Le test `LocalBlocklistServerTests` bloque un `/open` et vérifie que `/blocklist` répond en moins de 2 s.
4. **Journal** : trois expressions régulières compilées (Reflection.Emit) et la relecture des deux anciens fichiers (jusqu'à 2 Mo) dans la toute première ligne écrite, donc avant la fenêtre. Expressions interprétées, nettoyage en tâche de fond.
5. **Publication** : ReadyToRun (code précompilé, seulement pour `dotnet publish -r …`, comme la CI), ramasse-miettes sans fil de fond, pas de profilage du JIT, un ramassage complet unique 30 s après le démarrage.

## Choix et limites

- **7 s sur `/blocklist` : pas reproduit.** Sur l'app d'origine, `/blocklist` et `/ping` répondent en 1 à 10 ms, au démarrage comme au repos (essai en rafale dès le lancement ; l'app installée a aussi été sondée en lecture, sans rien lire de ce qu'elle renvoie). La cause la plus probable, vue dans le code, est la boucle séquentielle ci-dessus ; le correctif et son test visent celle-là. Si la lenteur revient, elle vient d'ailleurs : relever l'heure de la requête et le journal.
- **Non touché** : `LockController` et `SessionRunner` (un autre agent y travaille), les durées du verrou, le repli sans verrou.
- **À regarder plus tard** : Phiby et Jacob gardent leur WebView2 une fois ouverts (fermeture après une longue inactivité ?) ; la page d'accueil ouverte garde un fond animé à 4 images/s (déjà figé sur batterie) ; le démarrage reste dominé par la création des menus WinForms de la zone de notification (~120 ms) et l'animation d'accueil.
- **ReadyToRun** : vérifié en local (`dotnet publish -r win-x64 -p:PublishReadyToRun=true`, 37 s) mais pas par la CI : surveiller le premier build (NemoPc.dll passe de 1,5 à 3,4 Mo).
