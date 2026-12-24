# Règle de session (décembre 2026)

Dernière mise à jour : 2026-12-24

Contrat commun : nemo-https `docs/contrats-2026-12.md`. Ce document dit ce que fait l'app PC ; le [README](../README.md) garde le détail de chaque mécanisme.

## Ce qui est décidé
- **Bloqué = travail** : pas de verrou sans séance jouable, rien n'est généré sous verrou. Sinon PC libre, puis préavis d'une minute s'il reste 10 minutes (`LockGate`, README).
- **30 minutes au plus** par séance ou verrou, reprise comprise. Une reprise (redémarrage du PC, horloge changée) ne donne jamais plus que le temps restant (`SessionScheduler.ResumeMinutes`, `LockClock` monotone). Un bail serveur plus court est accepté tel quel (`LockSession.ApplyLease`), un plus long ne prolonge rien.
- **Verrou facultatif, éteint par défaut, UN interrupteur.** « Bloquer le PC pendant mes séances » = `settings.lockEnabled` du serveur, le même sur le site (Moi, Planning) et dans « Blocage des distractions » ; l'app le suit (`LockSwitch`) et l'écrit sur le serveur. Voir nemo-https `docs/verrou-un-interrupteur.md`. Sans verrou posé, la séance démarre ou continue seule : `SessionRunner.BeginSessionAsync` → `FreeInsteadAsync`. Cas couverts : option éteinte, serveur injoignable, délai de 4 s dépassé, réponse HTML, JSON sans `granted`, bail accordé sans échéance, bail refusé, signe de vie refusé, verrou perdu en cours de route (`LockEnd.AuthorityLost`).
- **Une réponse tardive est gardée** (`late: true` côté serveur) : aucun message de l'app ne dit qu'elle est perdue.

## Jacob
Cinq étapes visibles (comprendre, indice, essayer, vérifier, corriger), un seul bouton principal, la correction seulement après un vrai essai (code : `JacobLadder.HasRealAttempt`), aide interrompue reprise au même palier (`TaskState.Pending`). Droits inchangés.

## Fournisseurs d'IA
NVIDIA (API compatible OpenAI) est pris en charge mais éteint tant qu'aucune clé n'est donnée.

## Suivi du serveur
Générations en arrière-plan (`/api/generation/jobs`) et état des sources (`/api/me/sources`) : détection de la route, ancien chemin conservé si elle manque.

## Ce qui n'est pas fait
Le téléchargement des pièces jointes EcoleDirecte n'est pas demandé. La création d'un travail de génération par le PC n'est pas branchée (le client existe, testé, mais rien ne l'appelle encore).
