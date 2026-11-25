/* Jacob, le mode Devoirs — la page du panneau. Elle ne connaît rien du réseau ni du disque ni de la liste des devoirs : TOUT vient de l'application (C#) par des
 * messages JSON versionnés (WebView2), et tout ce qu'elle demande passe par des commandes JSON bornées (voir Core/Homework/JacobBridge.cs).
 *
 * App -> page : state (l'état complet : liste, devoir choisi, droits, assistant, disposition, relecture…), chat (la conversation, au fil de la réponse), focusReview (aller sur la relecture)
 * Page -> app : ready, refresh, select, layout, status, stepToggle, stepAdd, stepRemove, stepRename, planAsk, ladder, tried, chat, stop, finish, review, resolve, submit, blocked,
 *               right, autoReview, focus, move, openReview, settings, hide, link, resizeStart, resizeEnd, assistant
 * Tout message porte { v: 1, type }. Les textes reçus (consigne du prof, réponses de l'IA, extraits du devoir) sont des DONNÉES : toujours échappés ou rendus par Markdown sans HTML. */
(function () {
  "use strict";

  const host = window.chrome && window.chrome.webview;
  const VERSION = 1;
  const send = (type, data) => { if (host) host.postMessage(Object.assign({ v: VERSION, type }, data || {})); };
  const $ = (id) => document.getElementById(id);
  const esc = (t) => String(t == null ? "" : t).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

  // ------------------------------------------------------------------ icônes (trait de 1,75 px, comme l'interface de Nemo)
  const P = {
    check: '<path d="M5 12.5l4.5 4.5L19 7.5"/>', cross: '<path d="M6 6l12 12M18 6L6 18"/>', clip: '<path d="M20 11l-8.5 8.5a5 5 0 01-7-7L13 4a3.5 3.5 0 015 5l-8.5 8.5a2 2 0 01-3-3L14 7"/>',
    lock: '<rect x="5" y="11" width="14" height="10" rx="3"/><path d="M8 11V8a4 4 0 118 0v3"/>', layers: '<path d="M12 3l9 5-9 5-9-5z"/><path d="M3 13l9 5 9-5"/>',
    edit: '<path d="M4 20h4L19 9l-4-4L4 16z"/>', chat: '<path d="M21 12a8 8 0 01-11.5 7.2L4 20l1.2-4.4A8 8 0 1121 12z"/>', bolt: '<path d="M13 2L4 14h7l-1 8 9-12h-7z"/>',
    target: '<circle cx="12" cy="12" r="9"/><circle cx="12" cy="12" r="4"/>', gear: '<circle cx="12" cy="12" r="3"/><path d="M12 2v3M12 19v3M2 12h3M19 12h3M4.9 4.9l2.1 2.1M17 17l2.1 2.1M19.1 4.9L17 7M7 17l-2.1 2.1"/>',
    quart: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M16 4v16"/>', moitie: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M12 4v16"/>', atelier: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M9 4v16M15 4v16"/>'
  };
  const icon = (name, size) => '<svg class="ic" width="' + (size || 16) + '" height="' + (size || 16) + '" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' + (P[name] || "") + "</svg>";

  // ------------------------------------------------------------------ Markdown + maths (les mêmes bibliothèques que Phiby, sans HTML brut)
  const md = window.NemoMd ? new window.NemoMd.MarkdownIt({ html: false, linkify: true, breaks: true }) : null;
  if (md) {
    md.renderer.rules.link_open = (tokens, i, options, env, self) => { tokens[i].attrSet("target", "_blank"); tokens[i].attrSet("rel", "noopener noreferrer"); return self.renderToken(tokens, i, options); };
  }
  function renderMarkdown(source) {
    const text = String(source == null ? "" : source);
    if (!md) return "<p>" + esc(text).replace(/\n/g, "<br>") + "</p>";
    const math = [];
    const stash = (tex, display) => { math.push({ tex, display }); return "@@M" + (math.length - 1) + "@@"; };
    const parts = text.split(/(```[\s\S]*?(?:```|$)|`[^`\n]*`)/g);
    for (let i = 0; i < parts.length; i += 2) {
      parts[i] = parts[i]
        .replace(/\$\$([\s\S]+?)\$\$/g, (_, t) => stash(t, true))
        .replace(/\\\[([\s\S]+?)\\\]/g, (_, t) => stash(t, true))
        .replace(/\\\(([\s\S]+?)\\\)/g, (_, t) => stash(t, false))
        .replace(/(^|[^\\$\d])\$(?!\s)([^$\n]+?)(?<!\s)\$(?!\d)/g, (_, pre, t) => pre + stash(t, false));
    }
    return md.render(parts.join("")).replace(/@@M(\d+)@@/g, (_, n) => {
      const { tex, display } = math[+n];
      try { return window.NemoMd.katex.renderToString(tex, { displayMode: display, throwOnError: true, strict: "ignore", trust: false, maxExpand: 500 }); }
      catch (e) { return '<code title="Formule non reconnue">' + esc(display ? "$$" + tex + "$$" : "$" + tex + "$") + "</code>"; }
    });
  }

  // ------------------------------------------------------------------ état de la page
  const S = { st: null, tab: "liste", droits: false, asst: false, editing: null, dismissed: "", chat: [], chatBusy: false, timer: { id: null, left: 0, total: 0, run: false, acc: 0 }, lastSel: null };
  const app = $("app");
  const tintOf = (t) => ' data-tint="' + esc(t || "autre") + '"';
  const plural = (n, one, many) => n + " " + (n > 1 ? many : one);
  const fmtTimer = (s) => String(Math.floor(s / 60)).padStart(2, "0") + ":" + String(s % 60).padStart(2, "0");

  const RIGHTS = [["screen", "Écran", "Jacob regarde la fenêtre que tu utilisais (jamais un mot de passe ni un paiement)"], ["openFile", "Fichier ouvert", "Jacob lit le fichier ouvert dans Word, Excel, PowerPoint ou un PDF : c'est ce qu'il relit"],
    ["folder", "Dossier de cours", "Jacob lit le dossier de cours choisi dans les réglages de Phiby"], ["clipboard", "Presse-papiers", "Jacob lit ce que tu as copié"], ["courses", "Cours Nemo", "Jacob lit tes cours, notes, devoirs et agenda Nemo"]];

  // ------------------------------------------------------------------ squelette (créé une fois : le champ de saisie garde ce qu'on y tape)
  app.innerHTML =
    '<div class="grip" id="grip" title="Tirer pour changer la largeur" aria-hidden="true"></div>' +
    '<header class="pn-h" id="hdr"></header><div class="pop" id="pop" hidden></div><div id="notice"></div>' +
    '<nav class="pn-tabs" id="tabs" aria-label="Sections"></nav>' +
    '<div class="pn-body"><section class="col col-list" id="c-list" aria-label="Devoirs"></section><section class="col col-work" id="c-work" aria-label="Devoir"></section>' +
    '<section class="col col-chat" id="c-chat" aria-label="Conversation avec Jacob"><div class="chat-scroll" id="chat-scroll"><div id="chat-top"></div><div class="msgs" id="msgs" aria-live="polite"></div><div id="busy"></div></div>' +
    '<form class="send" id="sendf"><input type="text" id="msg" maxlength="2000" placeholder="Où es-tu bloqué ?" autocomplete="off" aria-label="Ton message à Jacob"><button class="btn blue small" type="submit">Envoyer</button></form></section></div>' +
    '<nav class="pn-nav" id="nav" aria-label="Sections"></nav><footer class="pn-f" id="foot"></footer>';

  // ------------------------------------------------------------------ rendu
  function render() {
    const st = S.st;
    if (!st) return;
    document.documentElement.dataset.theme = st.theme;
    document.body.classList.toggle("calm", !!st.calm);
    app.dataset.layout = st.layout.mode;
    // Une disposition sans colonne « liste » (moitié, atelier) ne laisse pas l'onglet sur une colonne cachée.
    if (st.layout.mode !== "quart" && S.tab === "liste") S.tab = "devoir";
    if (st.layout.mode === "quart" && S.tab === "devoir" && !st.selected) S.tab = "liste";
    app.dataset.tab = S.tab;
    app.hidden = false;
    $("loading").hidden = true;
    renderHeader(); renderPop(); renderNotice(); renderTabs();
    keepScroll("c-list", () => { $("c-list").innerHTML = listHtml(st); });
    keepScroll("c-work", () => { $("c-work").innerHTML = workHtml(st); });
    renderChat();
    renderNav(); renderFoot(); tickTimer(); fitBars();
  }

  function keepScroll(id, fill) { const el = $(id), top = el.scrollTop; fill(); el.scrollTop = top; }

  function renderHeader() {
    const st = S.st, a = st.assistant, unseen = st.unseenReviews || 0, on = RIGHTS.filter((r) => st.rights[r[0]]).length;
    const seg = [["quart", "Quart de l'écran", true], ["moitie", "Moitié du 2e écran", st.layout.canHalf], ["atelier", "Atelier (trois colonnes)", st.layout.canWorkshop]]
      .map(([m, label, ok]) => '<button type="button" data-act="layout" data-mode="' + m + '" aria-pressed="' + (st.layout.mode === m) + '" title="' + esc(label + (ok ? "" : m === "moitie" ? " : il faut un 2e écran" : " : écran trop étroit (1 600 px au moins)")) + '" aria-label="' + esc(label) + '"' + (ok ? "" : " disabled") + ">" + icon(m, 15) + "</button>").join("");
    $("hdr").innerHTML = '<div class="lj" aria-hidden="true">J</div><div class="ttl">Jacob<small>Devoirs · propulsé par Phiby</small></div>' +
      (unseen ? '<button type="button" class="hbtn bell" data-act="bell" title="Une relecture est prête">' + icon("bolt", 14) + " Relecture prête <b>" + unseen + "</b></button>" : "") +
      '<button type="button" class="hbtn" data-act="drb" aria-expanded="' + S.droits + '" title="Ce que Jacob peut utiliser">' + icon("lock", 14) + " " + on + "/" + RIGHTS.length + "</button>" +
      '<button type="button" class="hbtn" data-act="asst" aria-expanded="' + S.asst + '" title="Assistant en cours"><span class="dot' + (a.ready ? "" : " off") + '"></span>' + esc(a.label) + "</button>" +
      '<span class="layouts" role="group" aria-label="Disposition">' + seg + "</span>" +
      '<button type="button" class="hbtn icon" data-act="hide" title="Ranger Jacob (Échap)" aria-label="Ranger Jacob">' + icon("cross", 15) + "</button>";
  }

  function rightsChips(st) {
    return RIGHTS.map(([k, label, hint]) => '<button type="button" class="chip" data-act="right" data-key="' + k + '" aria-pressed="' + !!st.rights[k] + '" title="' + esc(hint) + '"><span class="led"></span>' + esc(label) + "</button>").join("") +
      '<button type="button" class="chip" disabled title="Poser les remarques en commentaires dans la marge de ton document Word : pas encore disponible"><span class="led"></span>Commentaires Word (à venir)</button>';
  }

  function renderPop() {
    const st = S.st, pop = $("pop");
    if (S.droits) {
      pop.hidden = false;
      pop.innerHTML = "<h5>Ce que Jacob peut utiliser</h5><div class=\"chips\">" + rightsChips(st) + "</div><p>Rien n'est coché sans toi. Jacob ne modifie jamais tes fichiers et ne pilote pas ton PC.</p>";
    } else if (S.asst) {
      const a = st.assistant;
      pop.hidden = false;
      const site = siteOf(a);
      const choices = [{ id: "auto", label: "Natif" }].concat(a.sites).map((s) => '<button type="button" class="chip" data-act="assistant" data-id="' + esc(s.id) + '" aria-pressed="' + (s.id === "auto" ? !site : a.selected === s.id) + '"><span class="led"></span>' + esc(s.label) + "</button>").join("");
      pop.innerHTML = "<h5>Assistant</h5><div class=\"chips\">" + choices + "</div><p><b>" + esc(a.label) + "</b> — " + (a.ready ? (site ? "pont ouvert." : "prêt.") : esc(a.reason || "pas prêt.")) + "</p>" +
        "<p>" + (site ? "Jacob dépose ta demande dans la fenêtre du site, avec ton compte. Le site ne lit sur ton PC que ce que tu as coché, chaque lecture est signalée ici, et il ne modifie rien." : "Natif : Jacob appelle l'IA depuis ton PC, sans fenêtre de site.") + "</p>" +
        '<div class="acts"><button type="button" class="btn small" data-act="settings">' + icon("gear", 14) + " Réglages de Jacob</button></div>";
    } else { pop.hidden = true; pop.innerHTML = ""; }
  }

  /** Le site choisi (objet de a.sites), ou undefined pour la voie native. */
  const siteOf = (a) => a.sites.find((s) => s.id === a.selected);

  function renderNotice() {
    const text = S.st.notice;
    $("notice").innerHTML = text && text !== S.dismissed ? '<div class="notice" role="alert"><span>' + esc(text) + '</span><button type="button" data-act="dismiss">OK</button></div>' : "";
  }

  function renderTabs() {
    const items = [["liste", "À faire"], ["devoir", "Devoir"], ["jacob", "Jacob"]];
    $("tabs").innerHTML = items.map(([t, l]) => '<button type="button" data-act="tab" data-t="' + t + '" aria-pressed="' + (S.tab === t) + '">' + l + "</button>").join("");
  }

  function renderNav() {
    const st = S.st, sel = st.selected, fix = sel && sel.review && sel.review.state === "result" ? sel.review.fix : 0;
    $("nav").innerHTML = [["liste", "layers", "À faire", 0], ["devoir", "edit", "Devoir", fix], ["jacob", "chat", "Jacob", 0]]
      .map(([t, ic, l, badge]) => '<button type="button" data-act="tab" data-t="' + t + '" aria-pressed="' + (S.tab === t) + '">' + icon(ic, 20) + l + (badge ? '<span class="badge">' + badge + "</span>" : "") + "</button>").join("");
  }

  function renderFoot() { $("foot").innerHTML = '<span class="cap">DROITS</span>' + rightsChips(S.st); }

  // ------------------------------------------------------------------ liste
  function listHtml(st) {
    const t = st.tonight, p = st.progress, C = 2 * Math.PI * 30, pct = p.total ? p.done / p.total : 0;
    const ring = '<svg class="ring" viewBox="0 0 74 74" aria-label="' + p.done + " fait sur " + p.total + '"><circle cx="37" cy="37" r="30" fill="none" stroke="currentColor" opacity=".18" stroke-width="8"/><circle cx="37" cy="37" r="30" fill="none" stroke="var(--accent)" stroke-width="8" stroke-linecap="round" stroke-dasharray="' + (C * pct).toFixed(1) + " " + C.toFixed(1) + '" transform="rotate(-90 37 37)"/><text x="37" y="42" text-anchor="middle">' + p.done + "/" + p.total + "</text></svg>";
    const headline = t.count > 0 ? "Ce soir : " + plural(t.count, "devoir", "devoirs") : st.list.empty ? "Aucun devoir" : "Rien pour demain";
    const sub = t.count > 0 ? t.text + " de travail" : t.week > 0 ? plural(t.week, "devoir", "devoirs") + " cette semaine" : "";
    let html = '<div class="tonight">' + ring + "<div><b>" + esc(headline) + '</b><div class="big">' + esc(sub) + "</div></div></div>";
    html += '<div class="srcline"><span>' + (st.list.readAt ? "Lu dans EcoleDirecte à " + esc(st.list.readAt) : "Pas encore lu") + "</span><button type=\"button\" data-act=\"refresh\"" + (st.busy.list ? " disabled" : "") + ">" + (st.busy.list ? "Lecture…" : "Actualiser") + "</button></div>";
    if (st.list.offline) html += '<div class="offline" role="status">Hors ligne : ' + (st.list.readAt ? "voici la dernière liste, lue à " + esc(st.list.readAt) + ". " : "aucune liste en mémoire. ") + esc(st.list.error || "") + "</div>";
    if (st.list.empty) html += '<div class="empty">' + (st.list.error ? "Impossible de lire ta liste de devoirs pour l'instant." : "Aucun devoir dans EcoleDirecte.") + (st.busy.list ? "" : '<br><button type="button" class="btn small" data-act="refresh">Réessayer</button>') + "</div>";
    for (const g of st.groups) {
      html += '<div class="grp">' + esc(g.label) + "</div>";
      g.items.forEach((h, i) => { html += rowHtml(h, st, i, g.items.length); });
    }
    html += '<p class="note">« Fait » reste local à Nemo : EcoleDirecte n\'est pas modifié.</p>';
    return html;
  }

  function rowHtml(h, st, index, count) {
    const sel = st.selected && st.selected.id === h.id;
    let pills = "";
    if (h.exam) pills += '<span class="pill bad">' + esc(h.exam) + "</span>";
    if (h.reviewState === "running") pills += '<span class="pill">relecture…</span>';
    else if (h.reviewState === "result" && h.status !== "done") pills += h.reviewFix ? '<span class="pill warn">' + h.reviewFix + " à corriger</span>" : '<span class="pill">presque prêt</span>';
    else if (h.status === "doing") pills += '<span class="pill">en cours</span>';
    else if (h.status === "postponed") pills += '<span class="pill dim">reporté</span>';
    if (h.remoteDone && h.status === "done") pills += '<span class="pill dim">fait dans EcoleDirecte</span>';
    return '<div class="hwrow"><button type="button" class="hw' + (h.status === "done" ? " done" : "") + '" data-act="sel" data-id="' + esc(h.id) + '"' + tintOf(h.tint) + ' aria-current="' + !!sel + '">' +
      '<span class="dot"></span><span class="t">' + esc(h.title) + '</span><span class="e" title="Durée estimée">≈ ' + esc(h.minutesText) + '</span><span class="s">' + esc(h.subject) + " · pour " + esc(h.due) + pills + "</span></button>" +
      '<span class="mv">' + (index > 0 ? '<button type="button" data-act="move" data-id="' + esc(h.id) + '" data-dir="-1" aria-label="Monter" title="Monter">▲</button>' : "") +
      (index < count - 1 ? '<button type="button" data-act="move" data-id="' + esc(h.id) + '" data-dir="1" aria-label="Descendre" title="Descendre">▼</button>' : "") + "</span></div>";
  }

  // ------------------------------------------------------------------ devoir
  function reviewHtml(sel) {
    const r = sel.review;
    if (!r) return "";
    const srcLine = (s) => '<div class="' + (s.state === "read" ? "ok" : "no") + '">' + icon(s.state === "read" ? "check" : "cross", 14) + " " + esc(s.label) + (s.detail && s.state !== "denied" ? " : " + esc(s.detail) : "") + (s.state === "denied" ? " — droit non coché, ignoré" : "") + "</div>";
    if (r.state === "running") return '<div class="rev" role="status"><h4><span class="spin"></span> Jacob relit ton devoir</h4><div>' + esc(r.message || "") + "</div></div>";
    const again = '<div class="acts"><button type="button" class="btn blue small" data-act="review" data-id="' + esc(sel.id) + '">Relancer la relecture</button>' + (sel.status === "done" ? "" : '<button type="button" class="btn ghost small" data-act="submit" data-id="' + esc(sel.id) + '">Rendre quand même</button>') + "</div>";
    if (r.state !== "result") return '<div class="rev" role="status"><h4>' + icon("target", 18) + " Relecture de Jacob</h4><p>" + esc(r.message || "La relecture n'a pas abouti.") + "</p>" + again + "</div>";
    const verdict = r.verdict === "notyet" ? '<span class="verdict bad">Pas encore prêt : ' + r.fix + " à corriger" + (r.improve ? ", " + r.improve + " à améliorer" : "") + "</span>"
      : r.verdict === "almost" ? '<span class="verdict mid">Presque prêt : ' + r.improve + " à améliorer (facultatif)</span>" : '<span class="verdict good">' + icon("check", 14) + " Prêt à rendre</span>";
    const cards = r.remarks.map((x) => {
      const lab = x.kind === "fix" ? "À corriger" : x.kind === "imp" ? "À améliorer" : "Bien";
      return '<div class="fd ' + x.kind + (x.resolved ? " res" : "") + '"><div class="hd"><span>' + (x.resolved ? icon("check", 14) + " " : "") + lab + '</span><span class="where">' + esc(x.where) + "</span></div>" +
        (x.quote ? "<q>« " + esc(x.quote) + " »</q>" : "") + "<p>" + esc(x.why) + "</p>" + (x.hint ? '<p class="hint">Piste : ' + esc(x.hint) + "</p>" : "") + (x.uncertain ? '<p class="unsure">Jacob n\'est pas sûr de celle-ci.</p>' : "") +
        (x.kind !== "good" ? '<div class="acts">' + (x.resolved ? '<button type="button" data-act="resolve" data-id="' + esc(sel.id) + '" data-index="' + x.index + '" data-value="false">Pas encore corrigé</button>'
          : '<button type="button" data-act="resolve" data-id="' + esc(sel.id) + '" data-index="' + x.index + '" data-value="true">C\'est corrigé</button>') + "</div>" : "") + "</div>";
    }).join("");
    return '<div class="rev"><h4>' + icon("target", 18) + " Relecture de Jacob</h4>" + verdict + (r.message ? '<p class="unsure">' + esc(r.message) + "</p>" : "") +
      '<div class="src">' + r.sources.map(srcLine).join("") + "</div>" + cards + again +
      '<p class="note">Jacob dit où, pourquoi et par quelle piste corriger : jamais le texte corrigé, et il ne modifie pas ton document. Relecture de ' + esc(r.provider) + " à " + esc(r.at) + ".</p></div>";
  }

  function workHtml(st) {
    const h = st.selected;
    if (!h) return '<div class="empty">Choisis un devoir dans la liste.</div>';
    const id = esc(h.id), busy = st.busy;
    const statuses = [["todo", "À faire"], ["doing", "En cours"], ["postponed", "Reporté"], ["done", "Fait"]]
      .map(([k, l]) => '<button type="button" data-act="status" data-id="' + id + '" data-status="' + k + '" aria-pressed="' + (h.status === k) + '">' + l + "</button>").join("");
    const steps = h.steps.map((s, i) => {
      const edit = S.editing && S.editing.id === h.id && S.editing.index === i;
      return '<div class="step' + (s.done ? " on" : "") + '">' + (edit
        ? '<input type="text" maxlength="80" data-edit="' + i + '" value="' + esc(s.label) + '" aria-label="Nom de l\'étape"><button type="button" class="btn small" data-act="stepsave" data-index="' + i + '">OK</button>'
        : '<button type="button" class="tg" data-act="step" data-id="' + id + '" data-index="' + i + '" title="Cocher"><span class="bx">' + (s.done ? icon("check", 14) : "") + '</span><span class="l">' + esc(s.label) + "</span><em>" + s.minutes + ' min</em></button><button type="button" class="x" data-act="stepedit" data-id="' + id + '" data-index="' + i + '" aria-label="Renommer l\'étape" title="Renommer">' + icon("edit", 13) + '</button><button type="button" class="x" data-act="stepdel" data-id="' + id + '" data-index="' + i + '" aria-label="Retirer l\'étape" title="Retirer">' + icon("cross", 13) + "</button>") + "</div>";
    }).join("");
    const t = S.timer, mine = t.id === h.id, left = mine ? t.left : st.focusMinutes * 60;
    const rungs = h.ladder.map((r, i) => '<button type="button" class="rung" data-act="ladder" data-id="' + id + '" data-level="' + i + '"' + (r.locked || busy.chat ? " disabled" : "") + "><b>" + (i + 1) + ". " + esc(r.label) + (r.reached ? " " + icon("check", 13) : "") + "</b><span>" + (r.locked ? "Coche « j'ai essayé » d'abord" : esc(r.subtitle)) + "</span></button>").join("");
    const fin = h.status === "done" ? '<span class="verdict good">' + icon("check", 14) + " Fait" + (h.remoteDone ? " (aussi dans EcoleDirecte)" : "") + "</span>"
      : '<button type="button" class="btn blue small" data-act="fini" data-id="' + id + '">' + icon("check", 16) + " J'ai fini</button>" +
        '<label class="tried flat"><input type="checkbox" data-change="auto"' + (st.autoReview ? " checked" : "") + "> Relecture par Jacob</label>";
    const journal = h.journal.length ? '<details class="journal"><summary>Journal du devoir (' + h.journal.length + ')</summary><ul>' + h.journal.map((j) => "<li>" + esc(j.at) + " · " + esc(j.text) + "</li>").join("") + "</ul><p>Ce journal reste sur ton PC. Il n'est jamais envoyé à l'école.</p></details>" : "";
    return '<div class="wk"' + tintOf(h.tint) + '><div class="mini"' + tintOf(h.tint) + "><div><b>" + esc(h.title) + "</b><small>" + esc(h.subject) + " · pour " + esc(h.due) + '</small></div><span class="tm">' + fmtTimer(left) + "</span></div>" +
      '<div class="meta"><span class="pill first">' + esc(h.subject) + '</span><span class="pill dim">pour ' + esc(h.due) + '</span><span class="pill dim" title="' + esc(h.minutesSource) + '">≈ ' + esc(h.minutesText) + "</span>" + (h.exam ? '<span class="pill bad">' + esc(h.exam) + "</span>" : "") + "</div>" +
      '<div class="statusbar" role="group" aria-label="État du devoir">' + statuses + "</div><h3>" + esc(h.title) + "</h3>" + reviewHtml(h) +
      '<div class="consigne"><small>Consigne EcoleDirecte</small><div>' + esc(h.text || "(pas de texte : voir les pièces jointes sur EcoleDirecte)") + "</div></div>" +
      (h.attachments.length ? '<div class="atts">' + h.attachments.map((a) => '<span class="att">' + icon("clip", 14) + " " + esc(a) + "</span>").join("") + "</div>" : "") +
      '<div class="sec-t">' + (h.steps.length ? "Plan en " + plural(h.steps.length, "étape", "étapes") : "Plan en étapes") + '<button type="button" class="btn small" data-act="planask" data-id="' + id + '"' + (busy.plan ? " disabled" : "") + ">" + (busy.plan ? "Jacob réfléchit…" : h.steps.length ? "Reproposer" : "Proposer un plan") + "</button></div>" +
      (h.steps.length ? "" : '<p class="note">Jacob propose un plan en étapes courtes (modifiable) ; tu peux aussi écrire les tiennes.</p>') + steps +
      '<form class="addstep" data-form="addstep" data-id="' + id + '"><input type="text" maxlength="80" placeholder="Ajouter une étape" aria-label="Nouvelle étape"><button type="submit" class="btn small">Ajouter</button></form>' +
      '<div class="sec-t">Concentration</div><div class="focus"><b class="tm" id="tm">' + fmtTimer(left) + '</b><button type="button" class="btn small" data-act="timer" data-id="' + id + '">' + (mine && t.run ? "Pause" : "Lancer " + st.focusMinutes + " min") + "</button>" + (mine && (t.run || t.left < t.total) ? '<button type="button" class="btn ghost small" data-act="timerreset">Arrêter</button>' : "") + "<span>Facultatif · le temps passé corrige les durées estimées</span></div>" +
      '<div class="sec-t">Besoin d\'aide ? Par paliers</div><div class="ladder">' + rungs + "</div>" +
      '<label class="tried"><input type="checkbox" data-change="tried" data-id="' + id + '"' + (h.tried ? " checked" : "") + "> J'ai essayé par moi-même avant de demander une correction</label>" +
      '<div class="acts">' + fin + '<button type="button" class="btn ghost small" data-act="review" data-id="' + id + '"' + (st.assistant.ready ? "" : " disabled") + ">Faire relire</button></div>" +
      '<div class="acts"><button type="button" class="btn ghost small" data-act="blocked" data-id="' + id + '"' + (h.blockedSent ? " disabled" : "") + ">" + (h.blockedSent ? "Ajouté à tes révisions" : "Je suis bloqué : l'ajouter à mes révisions") + "</button></div>" +
      journal + '<p class="note">« Fait » reste local à Nemo : EcoleDirecte n\'est pas modifié' + (h.submitOnline ? " (ce devoir se rend en ligne sur EcoleDirecte : fais-le là-bas)" : "") + ".</p></div>";
  }

  // ------------------------------------------------------------------ conversation
  function renderChat() {
    const st = S.st, a = st.assistant, sel = st.selected;
    const on = RIGHTS.filter((r) => st.rights[r[0]]).map((r) => r[1]);
    $("chat-top").innerHTML = '<div class="mini"' + tintOf(sel && sel.tint) + "><div><b>" + esc(sel ? sel.title : "Jacob") + "</b><small>" + esc(sel ? sel.subject + " · pour " + sel.due : "") + '</small></div><span class="tm">' + fmtTimer(S.timer.id && sel && S.timer.id === sel.id ? S.timer.left : st.focusMinutes * 60) + "</span></div>" +
      '<div class="stat"><b><span class="dot' + (a.ready ? "" : " off") + '"></span>' + esc(a.label) + "</b><small>" + (!a.ready ? esc(a.reason || "") : siteOf(a) ? "Pont ouvert : tes messages partent dans la fenêtre du site et les réponses s'affichent là-bas. La relecture et le plan reviennent ici." : "Fournisseur natif : outils de ton PC directs, relecture en tâche de fond, aucune fenêtre de site.") + "</small>" +
      "<small>Jacob peut utiliser : " + (on.length ? esc(on.join(", ")) : "rien (tous les droits sont décochés)") + ".</small></div>";
    S.chat = st.chat; S.chatBusy = st.busy.chat;
    renderMsgs();
  }

  function renderMsgs() {
    const box = $("chat-scroll"), sel = S.st && S.st.selected, id = sel ? sel.id : null;
    const near = id !== S.lastSel || box.scrollHeight - box.scrollTop - box.clientHeight < 80; // un autre devoir : on repart du bas
    S.lastSel = id;
    const msgs = S.chat;
    $("msgs").innerHTML = msgs.length ? msgs.map((m) => '<div class="m ' + (m.me ? "me" : m.tag === "Jacob regarde" || m.tag === "Pont" ? "ia look" : "ia") + '">' + (m.tag ? '<span class="tag">' + esc(m.tag) + "</span>" : "") + (m.me ? "<p>" + esc(m.text) + "</p>" : renderMarkdown(m.text)) + "</div>").join("")
      : '<div class="m ia"><span class="tag">Jacob</span><p>Je suis là pour t\'aider à faire ce devoir toi-même : indice, méthode, vérification. Quand tu as fini, je relis ton travail et je te dis ce qu\'il faudrait changer.</p></div>';
    $("busy").innerHTML = S.chatBusy ? '<div class="busy"><span class="spin"></span> Jacob réfléchit… <button type="button" class="btn ghost small" data-act="stop">Arrêter</button></div>' : "";
    if (near) box.scrollTop = box.scrollHeight;
  }

  // ------------------------------------------------------------------ minuteur de concentration (facultatif)
  function reportFocus() { if (S.timer.id && S.timer.acc > 0) { send("focus", { id: S.timer.id, seconds: Math.min(S.timer.acc, 7200) }); S.timer.acc = 0; } }
  function tickTimer() {
    const t = S.timer;
    document.querySelectorAll(".tm").forEach((e) => {
      const sel = S.st && S.st.selected;
      e.textContent = fmtTimer(sel && t.id === sel.id ? t.left : (S.st ? S.st.focusMinutes * 60 : 1500));
    });
  }
  setInterval(() => {
    const t = S.timer;
    if (!t.run) return;
    t.left = Math.max(0, t.left - 1); t.acc += 1;
    if (t.acc >= 60) reportFocus();
    if (t.left === 0) { t.run = false; reportFocus(); render(); return; }
    tickTimer();
  }, 1000);

  // ------------------------------------------------------------------ fond de caractères de Nemo (translucide derrière les surfaces)
  const GL = "0123456789+−×÷=≠≤≥∑∫√π∞′∂Δxyzfnuvabc()%";
  const bg = { w: 0, h: 0, cols: 0, rows: 0, cells: [], dpr: 1 };
  function paintChars() {
    const c = $("chars"), W = window.innerWidth, H = window.innerHeight, dpr = Math.min(2, window.devicePixelRatio || 1), cw = 16, ch = 25;
    if (!W || !H) return;
    if (bg.w !== W || bg.h !== H || bg.dpr !== dpr) {
      bg.w = W; bg.h = H; bg.dpr = dpr; bg.cols = Math.ceil(W / cw); bg.rows = Math.ceil(H / ch);
      c.width = W * dpr; c.height = H * dpr;
      bg.cells = Array.from({ length: bg.cols * bg.rows }, () => ({ g: GL[Math.floor(Math.random() * GL.length)], p: Math.random() * 6.28 }));
    }
    const x = c.getContext("2d"), css = getComputedStyle(document.documentElement), ink = css.getPropertyValue("--bgchar").trim() || "#2F5FD0", acc = css.getPropertyValue("--accent").trim() || "#2563EB", t = performance.now(), calm = document.body.classList.contains("calm");
    x.setTransform(dpr, 0, 0, dpr, 0, 0); x.clearRect(0, 0, W, H); x.font = "15px Consolas, 'Cascadia Mono', ui-monospace, monospace"; x.textBaseline = "top";
    for (let r = 0; r < bg.rows; r++) for (let q = 0; q < bg.cols; q++) {
      const cell = bg.cells[r * bg.cols + q], wave = calm ? 0 : Math.max(0, Math.sin(q * 0.28 + r * 0.42 - t * 0.0011) - 0.6) / 0.4;
      const a = 0.20 + (calm ? 0 : 0.06 * Math.sin(t * 0.0006 + cell.p)) + wave * 0.40;
      x.fillStyle = wave > 0.15 ? acc : ink; x.globalAlpha = Math.min(0.85, a); x.fillText(cell.g, q * cw, r * ch);
    }
    x.globalAlpha = 1;
  }
  setInterval(() => { if (!document.hidden && S.st && !document.body.classList.contains("calm")) { try { paintChars(); } catch (e) { /* pas encore prêt */ } } }, 130);
  window.addEventListener("resize", () => { try { paintChars(); } catch (e) { /* idem */ } fitBars(); });

  /** Les barres du haut passent à la ligne quand la fenêtre est étroite : la popover se cale juste dessous. */
  function fitBars() { const h = $("hdr"); $("pop").style.top = (h.offsetHeight + 4) + "px"; }

  // ------------------------------------------------------------------ actions
  const dataset = (el) => el.dataset;
  app.addEventListener("click", (e) => {
    const el = e.target.closest("[data-act]");
    if (!el || el.disabled) return;
    const d = dataset(el), st = S.st;
    switch (d.act) {
      case "layout": send("layout", { mode: d.mode }); break;
      case "tab": S.tab = d.t; S.droits = false; S.asst = false; render(); break;
      case "sel": send("select", { id: d.id }); if (st.layout.mode === "quart") { S.tab = "devoir"; } S.droits = false; break;
      case "refresh": send("refresh"); break;
      case "move": send("move", { id: d.id, dir: Number(d.dir) }); break;
      case "status": send("status", { id: d.id, status: d.status }); break;
      case "step": send("stepToggle", { id: d.id, index: Number(d.index) }); break;
      case "stepdel": send("stepRemove", { id: d.id, index: Number(d.index) }); break;
      case "stepsave": saveEdit(Number(d.index)); break;
      case "stepedit": S.editing = { id: d.id, index: Number(d.index) }; render(); { const input = document.querySelector("[data-edit]"); if (input) { input.focus(); input.select(); } } break;
      case "planask": send("planAsk", { id: d.id }); break;
      case "ladder": send("ladder", { id: d.id, level: Number(d.level) }); S.tab = st.layout.mode === "quart" ? "jacob" : S.tab; render(); break;
      case "fini": reportFocus(); send("finish", { id: d.id }); break;
      case "review": send("review", { id: d.id }); break;
      case "resolve": send("resolve", { id: d.id, index: Number(d.index), value: d.value === "true" }); break;
      case "submit": send("submit", { id: d.id }); break;
      case "blocked": send("blocked", { id: d.id }); S.tab = st.layout.mode === "quart" ? "jacob" : S.tab; render(); break;
      case "right": send("right", { key: d.key, value: !st.rights[d.key] }); break;
      case "timer": toggleTimer(d.id); break;
      case "timerreset": reportFocus(); S.timer = { id: null, left: 0, total: 0, run: false, acc: 0 }; render(); break;
      case "stop": send("stop"); break;
      case "bell": { const first = st.groups.flatMap((g) => g.items).find((h) => h.reviewState === "result" && h.reviewUnseen); if (first) send("openReview", { id: first.id }); break; }
      case "drb": S.droits = !S.droits; S.asst = false; render(); break;
      case "asst": S.asst = !S.asst; S.droits = false; render(); break;
      case "assistant": send("assistant", { id: d.id }); break;
      case "settings": send("settings"); break;
      case "hide": send("hide"); break;
      case "dismiss": S.dismissed = st.notice; renderNotice(); break;
    }
  });

  app.addEventListener("change", (e) => {
    const el = e.target.closest("[data-change]");
    if (!el) return;
    if (el.dataset.change === "auto") send("autoReview", { value: el.checked });
    if (el.dataset.change === "tried") send("tried", { id: el.dataset.id, value: el.checked });
  });

  app.addEventListener("keydown", (e) => {
    if (e.key === "Escape") { if (S.editing) { S.editing = null; render(); } else if (S.droits || S.asst) { S.droits = S.asst = false; render(); } else send("hide"); return; }
    if (e.key === "Enter" && e.target.matches("[data-edit]")) { e.preventDefault(); saveEdit(Number(e.target.dataset.edit)); }
  });

  function saveEdit(index) {
    const input = document.querySelector("[data-edit]");
    const label = input ? input.value.trim() : "";
    const id = S.editing && S.editing.id;
    S.editing = null;
    if (id && label.length >= 3) send("stepRename", { id, index, label });
    render();
  }

  app.addEventListener("submit", (e) => {
    e.preventDefault();
    const form = e.target;
    if (form.id === "sendf") {
      const input = $("msg"), text = input.value.trim();
      if (!text || !S.st || !S.st.selected) return;
      send("chat", { id: S.st.selected.id, text });
      input.value = "";
    } else if (form.dataset.form === "addstep") {
      const input = form.querySelector("input"), label = input.value.trim();
      if (label.length >= 3) { send("stepAdd", { id: form.dataset.id, label, minutes: 10 }); input.value = ""; }
    }
  });

  function toggleTimer(id) {
    const t = S.timer, total = (S.st.focusMinutes || 25) * 60;
    if (t.id !== id) { reportFocus(); S.timer = { id, left: total, total, run: true, acc: 0 }; }
    else if (t.run) { t.run = false; reportFocus(); }
    else { if (t.left === 0) t.left = total; t.run = true; }
    render();
  }

  // Poignée de largeur : le pointeur est capturé ; l'application lit sa position à l'écran (cf. JacobWindow.BeginResize).
  const grip = $("grip");
  grip.addEventListener("pointerdown", (e) => { try { grip.setPointerCapture(e.pointerId); } catch (x) { /* ignoré */ } grip.classList.add("on"); send("resizeStart"); });
  const endGrip = () => { if (grip.classList.contains("on")) { grip.classList.remove("on"); send("resizeEnd"); } };
  grip.addEventListener("pointerup", endGrip); grip.addEventListener("pointercancel", endGrip); grip.addEventListener("lostpointercapture", endGrip);

  // ------------------------------------------------------------------ messages de l'application
  function onMessage(e) {
    const m = e.data;
    if (!m || m.v !== VERSION) return; // une version inconnue est ignorée, jamais interprétée
    if (m.type === "state") {
      S.st = m;
      if (m.notice !== S.dismissed && !m.notice) S.dismissed = "";
      render();
    } else if (m.type === "chat" && S.st && S.st.selected && S.st.selected.id === m.id) {
      S.chat = m.messages; S.chatBusy = !!m.busy; renderMsgs();
    } else if (m.type === "focusReview") {
      S.tab = "devoir"; S.droits = S.asst = false; if (S.st) render();
    }
  }
  if (host) host.addEventListener("message", onMessage);
  send("ready");
})();
