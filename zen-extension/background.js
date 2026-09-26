// Nemo Focus Blocker : bloque au niveau des requêtes réseau du navigateur, indépendamment du fichier
// hosts et du DNS sécurisé (Zen/Firefox a son propre mécanisme, distinct de celui d'Edge/Chrome, et ne
// respecte pas forcément le fichier hosts) — voir nemo-pc/src/NemoPc/Focus/LocalBlocklistServer.cs pour
// la source de la liste de domaines.

const BLOCKLIST_URL = "http://127.0.0.1:58734/blocklist";
const POLL_INTERVAL_MS = 5000;

let blockedDomains = [];

async function refreshBlocklist() {
  try {
    const response = await fetch(BLOCKLIST_URL, { cache: "no-store" });
    const data = await response.json();
    blockedDomains = Array.isArray(data.domains) ? data.domains : [];
  } catch (err) {
    // nemo-pc pas lancé, ou serveur local indisponible : on échoue OUVERT (rien de bloqué) plutôt que
    // de risquer de bloquer tout le web si nemo-pc n'est pas actif — jamais un vrai enfermement.
    blockedDomains = [];
  }
}

function isBlocked(hostname) {
  return blockedDomains.some((d) => hostname === d || hostname.endsWith("." + d));
}

browser.webRequest.onBeforeRequest.addListener(
  (details) => {
    let hostname;
    try {
      hostname = new URL(details.url).hostname;
    } catch (err) {
      return {};
    }
    return isBlocked(hostname) ? { cancel: true } : {};
  },
  { urls: ["<all_urls>"] },
  ["blocking"]
);

refreshBlocklist();
setInterval(refreshBlocklist, POLL_INTERVAL_MS);
