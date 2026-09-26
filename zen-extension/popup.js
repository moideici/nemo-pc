// Lit l'état directement depuis background.js (getBackgroundPage) plutôt que par messages : plus
// simple, et l'extension n'a qu'une seule page d'arrière-plan persistante (manifest v2 classique).
browser.runtime.getBackgroundPage().then((bg) => {
  const statusEl = document.getElementById("status");
  const domainsEl = document.getElementById("domains");
  const metaEl = document.getElementById("meta");

  if (bg.lastError) {
    statusEl.textContent = "nemo-pc injoignable";
    statusEl.className = "status error";
    metaEl.textContent = "Erreur : " + bg.lastError + " — vérifie que nemo-pc est lancé sur cette machine.";
  } else if (bg.blockedDomains.length > 0) {
    statusEl.textContent = bg.blockedDomains.length + " domaine(s) bloqué(s) en ce moment";
    statusEl.className = "status blocking";
    const ul = document.createElement("ul");
    bg.blockedDomains.forEach((d) => {
      const li = document.createElement("li");
      li.textContent = d;
      ul.appendChild(li);
    });
    domainsEl.appendChild(ul);
  } else {
    statusEl.textContent = "Actif — rien de bloqué actuellement";
    statusEl.className = "status ok";
  }

  if (bg.lastCheckedAt) {
    const time = bg.lastCheckedAt.toLocaleTimeString();
    metaEl.textContent = metaEl.textContent ? `${metaEl.textContent} (à ${time})` : `Dernière vérification : ${time}`;
  } else {
    metaEl.textContent = "Pas encore vérifié.";
  }
});
