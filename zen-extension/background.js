// Nemo Focus Blocker : bloque au niveau des requêtes réseau du navigateur, indépendamment du fichier
// hosts et du DNS sécurisé (Zen/Firefox a son propre mécanisme, distinct de celui d'Edge/Chrome, et ne
// respecte pas forcément le fichier hosts) — voir nemo-pc/src/NemoPc/Focus/LocalBlocklistServer.cs pour
// la source de la liste de domaines.
//
// État exposé sur `window` (lu directement par popup.js via getBackgroundPage(), pas de passage par
// messages) : blockedDomains/lastError/lastCheckedAt — pour que l'utilisateur puisse voir si l'extension
// tourne vraiment et si elle arrive à joindre nemo-pc, plutôt qu'une boîte noire sans aucun retour.

const BLOCKLIST_URL = "http://127.0.0.1:58734/blocklist";
const POLL_INTERVAL_MS = 5000;

let blockedDomains = [];
let lastError = null;
let lastCheckedAt = null;

function updateBadge() {
  if (lastError) {
    browser.browserAction.setBadgeText({ text: "!" });
    browser.browserAction.setBadgeBackgroundColor({ color: "#c47a00" });
    browser.browserAction.setTitle({ title: "Nemo Focus Blocker — nemo-pc injoignable" });
  } else if (blockedDomains.length > 0) {
    browser.browserAction.setBadgeText({ text: String(blockedDomains.length) });
    browser.browserAction.setBadgeBackgroundColor({ color: "#c41230" });
    browser.browserAction.setTitle({ title: `Nemo Focus Blocker — ${blockedDomains.length} domaine(s) bloqué(s)` });
  } else {
    browser.browserAction.setBadgeText({ text: "" });
    browser.browserAction.setTitle({ title: "Nemo Focus Blocker — actif, rien de bloqué actuellement" });
  }
}

async function refreshBlocklist() {
  try {
    const response = await fetch(BLOCKLIST_URL, { cache: "no-store" });
    if (!response.ok) throw new Error("HTTP " + response.status);
    const data = await response.json();
    blockedDomains = Array.isArray(data.domains) ? data.domains : [];
    lastError = null;
  } catch (err) {
    // nemo-pc pas lancé, ou serveur local indisponible : on échoue OUVERT (rien de bloqué) plutôt que
    // de risquer de bloquer tout le web si nemo-pc n'est pas actif — jamais un vrai enfermement.
    blockedDomains = [];
    lastError = err && err.message ? err.message : String(err);
  }
  lastCheckedAt = new Date();
  updateBadge();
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

updateBadge(); // état "chargement" visible tout de suite, avant le tout premier refresh
refreshBlocklist();
setInterval(refreshBlocklist, POLL_INTERVAL_MS);
