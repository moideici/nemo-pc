/* Jacob, le mode Devoirs — la page du panneau. Elle ne connaît rien du réseau ni du disque ni de la liste des devoirs : TOUT vient de l'application (C#) par des
 * messages JSON versionnés (WebView2), et tout ce qu'elle demande passe par des commandes JSON bornées (voir Core/Homework/JacobBridge.cs).
 *
 * App -> page : state (l'état complet : liste, devoir choisi, droits, assistant, disposition, relecture…), chat (la conversation, au fil de la réponse), focusReview (aller sur la relecture)
 * Page -> app : ready, refresh, select, layout, status, stepToggle, stepAdd, stepRemove, stepRename, planAsk, ladder, tried, attempt, resume, chat, stop, finish, review, resolve, submit, blocked,
 *               right, autoReview, focus, move, openReview, settings, hide, link, resizeStart, resizeEnd, assistant, showSite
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
    send: '<path d="M4 12h15M13 6l6 6-6 6"/>', down: '<path d="M6 9l6 6 6-6"/>',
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
  const S = { st: null, tab: "liste", menu: false, more: false, adding: false, editing: null, dismissed: "", chat: [], chatBusy: false, drafts: {}, attemptHint: false, draftId: null, pendingSelect: null, timer: { id: null, left: 0, total: 0, run: false, acc: 0 }, lastSel: null };
  const app = $("app");
  const tintOf = (t) => ' data-tint="' + esc(t || "autre") + '"';
  const plural = (n, one, many) => n + " " + (n > 1 ? many : one);
  const fmtTimer = (s) => String(Math.floor(s / 60)).padStart(2, "0") + ":" + String(s % 60).padStart(2, "0");

  const RIGHTS = [["screen", "Mon écran", "Jacob regarde la fenêtre que tu utilisais (jamais un mot de passe ni un paiement)"], ["openFile", "Le fichier ouvert", "Jacob lit le fichier ouvert dans Word, Excel, PowerPoint ou un PDF : c'est ce qu'il relit"],
    ["folder", "Mon dossier de cours", "Jacob lit le dossier de cours choisi dans les réglages de Phiby"], ["clipboard", "Mon presse-papiers", "Jacob lit ce que tu as copié"], ["courses", "Mes cours Nemo", "Jacob lit tes cours, notes, devoirs et agenda Nemo"],
    ["edit", "Modifier mes fichiers texte", "Chaque changement demande ton accord et garde une sauvegarde"]];
  /** Le site choisi (objet de a.sites), ou undefined pour la voie native. */
  const siteOf = (a) => a.sites.find((s) => s.id === a.selected);

  // ------------------------------------------------------------------ squelette (créé une fois : le champ de saisie garde ce qu'on y tape)
  app.innerHTML =
    '<div class="grip" id="grip" title="Tirer pour changer la largeur" aria-hidden="true"></div>' +
    '<header class="pn-h" id="hdr"></header><div class="pop" id="pop" hidden></div><div id="notice"></div><div class="context" id="context" aria-live="polite"></div>' +
    '<nav class="pn-tabs" id="tabs" aria-label="Sections"></nav>' +
    '<div class="pn-body"><section class="col col-list" id="c-list" aria-label="Devoirs"></section><section class="col col-work" id="c-work" aria-label="Devoir"></section>' +
    '<section class="col col-chat" id="c-chat" aria-label="Aide de Jacob"><div class="chat-scroll" id="chat-scroll"><div id="chat-top"></div><div class="msgs" id="msgs" aria-label="Conversation"></div><div id="busy"></div><div id="chat-status" class="sr-only" role="status"></div></div>' +
    '<div class="helpbar" id="helpbar"></div><form class="send" id="sendf"><input type="text" id="msg" maxlength="2000" placeholder="Où es-tu bloqué ?" autocomplete="off" aria-label="Ton message à Jacob"><button class="btn blue" type="submit" aria-label="Envoyer" title="Envoyer">' + icon("send", 18) + "</button></form></section></div>";

  // ------------------------------------------------------------------ rendu
  function render() {
    const st = S.st;
    if (!st) return;
    const active = document.activeElement;
    const focusData = active && app.contains(active) && (active.dataset.act || active.dataset.change) ? { ...active.dataset } : null;
    const focusHeading = active && active.id === "work-heading";
    document.documentElement.dataset.theme = st.theme;
    document.body.classList.toggle("calm", !!st.calm);
    app.dataset.layout = st.layout.mode;
    // Une disposition sans colonne « liste » (moitié, atelier) ne laisse pas l'onglet sur une colonne cachée.
    if (st.layout.mode !== "quart" && S.tab === "liste") S.tab = "devoir";
    if (st.layout.mode === "quart" && S.tab === "devoir" && !st.selected) S.tab = "liste";
    app.dataset.tab = S.tab;
    app.hidden = false;
    $("loading").hidden = true;
    renderHeader(); renderPop(); renderNotice(); renderContext(); renderTabs();
    keepScroll("c-list", () => { $("c-list").innerHTML = listHtml(st); });
    keepScroll("c-work", () => { $("c-work").innerHTML = workHtml(st); });
    renderChat();
    tickTimer();
    if (S.pendingSelect && st.selected && S.pendingSelect === st.selected.id) {
      S.pendingSelect = null;
      const heading = $("work-heading"); if (heading) heading.focus();
    } else if (focusHeading && !document.contains(active)) {
      const heading = $("work-heading"); if (heading) heading.focus();
    } else if (focusData && !document.contains(active)) {
      const replacement = Array.from(app.querySelectorAll("[data-act], [data-change]")).find((el) => Object.keys(focusData).every((key) => el.dataset[key] === focusData[key]));
      if (replacement && !replacement.disabled) replacement.focus();
      else if (focusData.act === "ladder" && S.chatBusy) { const stop = $("busy").querySelector("button"); if (stop) stop.focus(); }
      else if (focusData.act === "stop" && !$("msg").disabled) $("msg").focus();
    }
  }

  function keepScroll(id, fill) { const el = $(id), top = el.scrollTop; fill(); el.scrollTop = top; }

  function renderHeader() {
    const st = S.st, unseen = st.unseenReviews || 0;
    $("hdr").innerHTML = '<span class="lj" aria-hidden="true"></span><span class="ttl">Jacob</span>' +
      (unseen ? '<button type="button" class="hbtn bell" data-act="bell" title="Une relecture est prête">Relecture prête</button>' : "") +
      '<button type="button" class="hbtn" data-act="menu" aria-expanded="' + S.menu + '" aria-label="Assistant, droits et disposition" title="Assistant, droits et disposition">' + (st.assistant.ready ? "" : '<span class="warn-dot"></span>') + '<span class="dots">⋯</span></button>' +
      '<button type="button" class="hbtn" data-act="hide" title="Ranger Jacob (Échap)" aria-label="Ranger Jacob">' + icon("cross", 16) + "</button>";
  }

  /** Tout ce qui se règle rarement, au même endroit : qui aide, ce qu'il peut lire, la disposition. */
  function renderPop() {
    const st = S.st, a = st.assistant, pop = $("pop");
    if (!S.menu) { pop.hidden = true; pop.innerHTML = ""; return; }
    const site = siteOf(a);
    const who = [{ id: "auto", label: "Dans l'app" }].concat(a.sites.map((s) => ({ id: s.id, label: s.name })))
      .map((s) => '<button type="button" data-act="assistant" data-id="' + esc(s.id) + '" aria-pressed="' + (s.id === "auto" ? !site : a.selected === s.id) + '">' + esc(s.label) + "</button>").join("");
    const rights = RIGHTS.map(([k, label, hint]) => '<label class="opt" title="' + esc(hint) + '"><input type="checkbox" data-change="right" data-key="' + k + '"' + (st.rights[k] ? " checked" : "") + "> " + esc(label) + "</label>").join("");
    const layouts = [["quart", "Quart", true], ["moitie", "Moitié", st.layout.canHalf], ["atelier", "Atelier", st.layout.canWorkshop]]
      .map(([m, label, ok]) => '<button type="button" data-act="layout" data-mode="' + m + '" aria-pressed="' + (st.layout.mode === m) + '" title="' + esc(ok ? label : m === "moitie" ? "Il faut un 2e écran" : "Écran trop étroit (1 600 px au moins)") + '"' + (ok ? "" : " disabled") + ">" + icon(m, 14) + label + "</button>").join("");
    pop.hidden = false;
    pop.innerHTML = '<h5>Qui t\'aide</h5><div class="seg" role="group">' + who + "</div>" +
      "<p>" + esc(a.ready ? a.label : a.reason || "Pas prêt.") + (site && a.ready ? " · le site ne lit que ce que tu coches" : "") + "</p>" +
      "<h5>Autorisations de Jacob</h5>" + rights + "<p>Chaque écriture demande ton accord et garde une sauvegarde. Jacob ne contrôle pas ton PC.</p>" +
      '<h5>Disposition</h5><div class="seg" role="group">' + layouts + "</div>" + (st.layout.note ? "<p>" + esc(st.layout.note) + "</p>" : "") +
      '<p><button type="button" class="link" data-act="settings">Tous les réglages</button></p>';
  }

  function renderNotice() {
    const text = S.st.notice;
    $("notice").innerHTML = text && text !== S.dismissed ? '<div class="notice" role="alert"><span>' + esc(text) + '</span><button type="button" class="link" data-act="dismiss">OK</button></div>' : "";
  }

  function nextAction(h) {
    if (!h) return "Choisis un devoir dans la liste.";
    if (h.status === "done") return "Ce devoir est marqué fait dans Nemo.";
    const next = h.steps.find((s) => !s.done);
    if (next) return "Prochaine étape : " + next.label;
    return h.steps.length ? "Étapes terminées : vérifie ton travail, puis indique si tu as fini." : "";
  }

  function renderContext() {
    const h = S.st.selected;
    const html = '<div><strong>' + esc(h ? h.subject + " · " + h.title : "Aucun devoir choisi") + '</strong>' + (nextAction(h) ? "<span>" + esc(nextAction(h)) + "</span>" : "") + '</div><button type="button" class="link" data-act="choose">' + (h ? "Changer" : "Choisir") + '</button>';
    if ($("context").innerHTML !== html) $("context").innerHTML = html;
  }

  function renderTabs() {
    const sel = S.st.selected, fix = sel && sel.review && sel.review.state === "result" ? sel.review.fix : 0;
    $("tabs").innerHTML = [["liste", "À faire", 0], ["devoir", "Devoir", fix], ["jacob", "Aide", 0]]
      .map(([t, l, badge]) => '<button type="button" data-act="tab" data-t="' + t + '" aria-pressed="' + (S.tab === t) + '">' + l + (badge ? '<span class="badge">' + badge + "</span>" : "") + "</button>").join("");
  }

  // ------------------------------------------------------------------ liste
  function listHtml(st) {
    const t = st.tonight;
    const headline = t.count > 0 ? "Ce soir : " + plural(t.count, "devoir", "devoirs") : st.list.empty ? "Aucun devoir" : "Rien pour demain";
    const sub = t.count > 0 ? t.text + " de travail environ" : t.week > 0 ? plural(t.week, "devoir", "devoirs") + " cette semaine" : "";
    let html = '<h2 class="summary">' + esc(headline) + "<small>" + esc(sub) + "</small></h2>";
    if (st.list.offline) html += '<p class="offline" role="status">Hors ligne : ' + (st.list.readAt ? "liste lue à " + esc(st.list.readAt) + ". " : "aucune liste en mémoire. ") + esc(st.list.error || "") + "</p>";
    if (st.list.empty) html += '<div class="empty">' + (st.list.error ? "Impossible de lire ta liste de devoirs pour l'instant." : "Aucun devoir dans EcoleDirecte.") + (st.busy.list ? "" : '<br><button type="button" class="btn small" data-act="refresh">Réessayer</button>') + "</div>";
    for (const g of st.groups) {
      html += '<div class="grp">' + esc(g.label) + "</div>";
      g.items.forEach((h, i) => { html += rowHtml(h, st, i, g.items.length); });
    }
    return html + '<div class="srcline"><span>' + (st.list.readAt ? "EcoleDirecte, lu à " + esc(st.list.readAt) : "Pas encore lu") + '</span><button type="button" class="link" data-act="refresh"' + (st.busy.list ? " disabled" : "") + ">" + (st.busy.list ? "Lecture…" : "Actualiser") + "</button></div>";
  }

  /** Une seule précision par ligne, la plus utile. */
  function flagOf(h) {
    if (h.reviewState === "running") return '<span class="flag"> · relecture…</span>';
    if (h.reviewState === "result" && h.status !== "done") return h.reviewFix ? '<span class="flag warn"> · ' + h.reviewFix + " à corriger</span>" : '<span class="flag"> · presque prêt</span>';
    if (h.exam) return '<span class="flag bad"> · ' + esc(h.exam) + "</span>";
    if (h.status === "doing") return '<span class="flag"> · en cours</span>';
    if (h.status === "postponed") return '<span class="flag dim"> · reporté</span>';
    return "";
  }

  function rowHtml(h, st, index, count) {
    const sel = st.selected && st.selected.id === h.id;
    return '<div class="hwrow"><button type="button" class="hw' + (h.status === "done" ? " done" : "") + '" data-act="sel" data-id="' + esc(h.id) + '"' + tintOf(h.tint) + ' aria-current="' + !!sel + '">' +
      '<span class="dot"></span><span class="t">' + esc(h.title) + '</span><span class="e" title="Durée estimée">' + esc(h.minutesText) + '</span><span class="s">' + esc(h.subject) + " · " + esc(h.due) + flagOf(h) + "</span></button>" +
      '<span class="mv">' + (index > 0 ? '<button type="button" data-act="move" data-id="' + esc(h.id) + '" data-dir="-1" aria-label="Monter" title="Monter">▲</button>' : "") +
      (index < count - 1 ? '<button type="button" data-act="move" data-id="' + esc(h.id) + '" data-dir="1" aria-label="Descendre" title="Descendre">▼</button>' : "") + "</span></div>";
  }

  // ------------------------------------------------------------------ devoir
  const SOURCE_NAMES = { devoir: "la consigne", fichier: "ton fichier", ecran: "ton écran", dossier: "ton cours" };

  function reviewHtml(sel) {
    const r = sel.review;
    if (!r) return "";
    const id = esc(sel.id);
    if (r.state === "running") return '<div class="rev" role="status"><span class="verdict"><span class="spin"></span> Jacob relit ton devoir</span><p class="fineprint">' + esc(r.message || "") + "</p></div>";
    const again = '<div class="acts"><button type="button" class="link" data-act="review" data-id="' + id + '">Relancer la relecture</button>' + (sel.status === "done" ? "" : '<button type="button" class="link" data-act="submit" data-id="' + id + '">Rendre quand même</button>') + "</div>";
    if (r.state !== "result") return '<div class="rev" role="status"><p>' + esc(r.message || "La relecture n'a pas abouti.") + "</p>" + again + "</div>";
    const verdict = r.verdict === "notyet" ? '<span class="verdict bad">Pas encore prêt : ' + r.fix + " à corriger" + (r.improve ? ", " + r.improve + " à améliorer" : "") + "</span>"
      : r.verdict === "almost" ? '<span class="verdict mid">Presque prêt : ' + r.improve + " à améliorer (facultatif)</span>" : '<span class="verdict good">' + icon("check", 15) + " Prêt à rendre</span>";
    const read = r.sources.filter((x) => x.state === "read").map((x) => SOURCE_NAMES[x.key] || x.label);
    const cards = r.remarks.map((x) => {
      const lab = x.kind === "fix" ? "À corriger" : x.kind === "imp" ? "À améliorer" : "Bien";
      return '<div class="fd ' + x.kind + (x.resolved ? " res" : "") + '"><div class="hd"><span>' + lab + '</span><span class="where">' + esc(x.where) + "</span></div>" +
        (x.quote ? "<q>« " + esc(x.quote) + " »</q>" : "") + "<p>" + esc(x.why) + "</p>" + (x.hint ? '<p class="hint">Piste : ' + esc(x.hint) + "</p>" : "") + (x.uncertain ? '<p class="unsure">Jacob n\'est pas sûr de celle-ci.</p>' : "") +
        (x.kind !== "good" ? '<label><input type="checkbox" data-change="resolve" data-id="' + id + '" data-index="' + x.index + '"' + (x.resolved ? " checked" : "") + "> C'est corrigé</label>" : "") + "</div>";
    }).join("");
    return '<div class="rev">' + verdict + (r.message ? '<p class="unsure">' + esc(r.message) + "</p>" : "") +
      '<div class="src" title="' + esc("Relecture de " + r.provider + " à " + r.at + ". Jacob ne donne jamais le texte corrigé et ne modifie pas ton document.") + '">Relu avec ' + esc(read.join(", ") || "la consigne") + "</div>" + cards + again + "</div>";
  }

  function stepsHtml(h, busy) {
    const id = esc(h.id);
    const steps = h.steps.map((s, i) => {
      const edit = S.editing && S.editing.id === h.id && S.editing.index === i;
      return '<div class="step' + (s.done ? " on" : "") + '">' + (edit
        ? '<input type="text" maxlength="80" data-edit="' + i + '" value="' + esc(s.label) + '" aria-label="Nom de l\'étape"><button type="button" class="btn small" data-act="stepsave" data-index="' + i + '">OK</button>'
        : '<button type="button" class="tg" data-act="step" data-id="' + id + '" data-index="' + i + '" title="Cocher"><span class="bx">' + (s.done ? icon("check", 12) : "") + '</span><span class="l">' + esc(s.label) + "</span><em>" + s.minutes + ' min</em></button><button type="button" class="x" data-act="stepedit" data-id="' + id + '" data-index="' + i + '" aria-label="Renommer l\'étape" title="Renommer">' + icon("edit", 13) + '</button><button type="button" class="x" data-act="stepdel" data-id="' + id + '" data-index="' + i + '" aria-label="Retirer l\'étape" title="Retirer">' + icon("cross", 13) + "</button>") + "</div>";
    }).join("");
    const ask = '<button type="button" class="link" data-act="planask" data-id="' + id + '"' + (busy.plan ? " disabled" : "") + ">" + (busy.plan ? "Jacob réfléchit…" : h.steps.length ? "Reproposer" : "Proposer un plan") + "</button>";
    const add = S.adding || h.steps.length
      ? (S.adding ? '<form class="addstep" data-form="addstep" data-id="' + id + '"><input type="text" maxlength="80" placeholder="Nouvelle étape" aria-label="Nouvelle étape"><button type="submit" class="btn small">Ajouter</button></form>' : '<button type="button" class="link" data-act="adding">+ Ajouter une étape</button>')
      : "";
    return '<div class="sec-t">Plan' + ask + "</div>" + steps + (h.steps.length || S.adding ? add : '<button type="button" class="link" data-act="adding">ou écrire mes étapes</button>');
  }

  /** Ce qui sert rarement, replié : état, minuteur, relecture, blocage, journal. */
  function moreHtml(h, st) {
    const head = '<div class="more"><button type="button" data-act="more" aria-expanded="' + S.more + '">Plus d\'options' + icon("down", 14) + "</button>";
    if (!S.more) return head + "</div>";
    const id = esc(h.id), t = S.timer, mine = t.id === h.id, left = mine ? t.left : st.focusMinutes * 60;
    const statuses = [["todo", "À faire"], ["doing", "En cours"], ["postponed", "Reporté"], ["done", "Fait"]]
      .map(([k, l]) => '<button type="button" data-act="status" data-id="' + id + '" data-status="' + k + '" aria-pressed="' + (h.status === k) + '">' + l + "</button>").join("");
    const journal = h.journal.length ? '<ul class="journal">' + h.journal.map((j) => "<li>" + esc(j.at) + " · " + esc(j.text) + "</li>").join("") + "</ul>" : "";
    return head + '<div class="seg" role="group" aria-label="État du devoir">' + statuses + "</div>" +
      '<div class="row"><b class="tm">' + fmtTimer(left) + '</b><button type="button" class="btn small" data-act="timer" data-id="' + id + '">' + (mine && t.run ? "Pause" : "Minuteur " + st.focusMinutes + " min") + "</button>" + (mine && (t.run || t.left < t.total) ? '<button type="button" class="link" data-act="timerreset">Arrêter</button>' : "") + "</div>" +
      '<label class="opt"><input type="checkbox" data-change="auto"' + (st.autoReview ? " checked" : "") + "> Relire quand je clique « J'ai fini »</label>" +
      '<div class="row"><button type="button" class="btn small" data-act="review" data-id="' + id + '"' + (st.assistant.ready ? "" : " disabled") + '>Faire relire</button><button type="button" class="btn small" data-act="blocked" data-id="' + id + '"' + (h.blockedSent ? " disabled" : "") + ">" + (h.blockedSent ? "Ajouté à tes révisions" : "Je suis bloqué") + "</button></div>" +
      journal + '<p class="fineprint">« Fait » reste dans Nemo : EcoleDirecte n\'est pas modifié' + (h.submitOnline ? " (ce devoir se rend en ligne, là-bas)" : "") + ". Le journal reste sur ton PC.</p></div>";
  }

  function workHtml(st) {
    const h = st.selected;
    if (!h) return '<div class="empty">Choisis un devoir dans la liste.</div>';
    const fin = h.status === "done" ? '<span class="done-line">' + icon("check", 16) + " Fait" + (h.remoteDone ? " (aussi dans EcoleDirecte)" : "") + "</span>"
      : '<button type="button" class="btn blue" data-act="fini" data-id="' + esc(h.id) + '">' + icon("check", 16) + " J'ai fini</button>";
    return '<div class="wk"' + tintOf(h.tint) + '><h3 id="work-heading" tabindex="-1">' + esc(h.title) + '</h3><div class="meta" title="' + esc(h.minutesSource) + '"><span class="dot"></span>' + esc(h.subject) + " · pour " + esc(h.due) + " · environ " + esc(h.minutesText) + (h.exam ? ' · <span class="flag bad">' + esc(h.exam) + "</span>" : "") + "</div>" +
      reviewHtml(h) + '<div class="consigne">' + esc(h.text || "(pas de texte : voir les pièces jointes sur EcoleDirecte)") + "</div>" +
      (h.attachments.length ? '<div class="atts">' + h.attachments.map((a) => "<span>" + icon("clip", 13) + " " + esc(a) + "</span>").join("") + "</div>" : "") +
      stepsHtml(h, st.busy) + moreHtml(h, st) +
      '<div class="actionbar">' + fin + '<button type="button" class="btn to-help" data-act="tab" data-t="jacob">' + icon("chat", 16) + " De l'aide</button></div></div>";
  }

  // ------------------------------------------------------------------ aide
  function renderChat() {
    const st = S.st, a = st.assistant, sel = st.selected, site = siteOf(a);
    let about = "";
    if (site) about = '<div class="about"><button type="button" class="link" data-act="showsite" title="La conversation se déroule dans une fenêtre cachée">Voir ' + esc(site.name) + "</button></div>";
    $("chat-top").innerHTML = about + (a.ready ? "" : '<p class="offline">' + esc(a.reason || "Pas prêt.") + "</p>");
    $("helpbar").innerHTML = sel ? helpHtml(sel, st) : "";
    S.chat = st.chat; S.chatBusy = st.busy.chat;
    $("msg").placeholder = sel && sel.stage === 2 ? "Écris ici ce que tu as essayé" : "Où es-tu bloqué ?";
    $("msg").disabled = !sel || st.busy.chat || !a.ready;
    $("sendf").querySelector("button").disabled = !sel || st.busy.chat || !a.ready;
    renderMsgs();
  }

  /** Les cinq étapes de l'aide (celle en cours est marquée) et UN seul bouton principal : le prochain pas, ou « Reprendre » quand une aide s'est interrompue. */
  function helpHtml(sel, st) {
    const id = esc(sel.id), off = st.busy.chat || !st.assistant.ready ? " disabled" : "";
    const dots = sel.stages.map((l, i) => "<li" + (i === sel.stage ? ' class="on" aria-current="step"' : i < sel.stage ? ' class="past"' : "") + ">" + esc(l) + "</li>").join("");
    const btn = (act, label, extra) => '<button type="button" class="btn blue" data-act="' + act + '" data-id="' + id + '"' + (extra || "") + off + ">" + esc(label) + "</button>";
    let main = "", side = "";
    if (!st.assistant.ready) main = '<button type="button" class="btn blue" data-act="settings">Connecter une IA</button>';
    else if (sel.resume) main = btn("resume", "Reprendre : " + sel.resume.label.toLowerCase());
    else if (sel.stage === 0) main = btn("ladder", "Un indice", ' data-level="0"');
    else if (sel.stage === 1) { main = btn("tried", "J'essaie"); side = '<button type="button" class="link" data-act="ladder" data-id="' + id + '" data-level="1"' + off + ">Méthode</button>"; }
    else if (sel.stage === 2 || (sel.stage === 3 && !sel.attempt)) main = btn("attempt", "Vérifier mon essai");
    else if (sel.stage === 3) main = btn("ladder", "Voir une correction", ' data-level="3"');
    else if (sel.stage === 4 && sel.status !== "done") main = '<button type="button" class="btn blue" data-act="fini" data-id="' + id + '">J\'ai fini</button>';
    const hint = S.attemptHint ? '<p class="hint" role="status">Écris ton essai dans la zone en bas, puis reclique.</p>' : "";
    return '<ol class="stages" aria-label="Étapes de l\'aide">' + dots + "</ol>" + (main ? '<div class="helprow">' + main + side + "</div>" : "") + hint;
  }

  function renderMsgs() {
    const box = $("chat-scroll"), sel = S.st && S.st.selected, id = sel ? sel.id : null;
    const near = id !== S.lastSel || box.scrollHeight - box.scrollTop - box.clientHeight < 80; // un autre devoir : on repart du bas
    S.lastSel = id;
    const msgs = S.chat;
    $("msgs").innerHTML = msgs.length ? msgs.map((m) => '<div class="m ' + (m.me ? "me" : m.tag === "Jacob regarde" || m.tag === "Pont" ? "ia look" : "ia") + '">' + (m.tag && !/^Palier/.test(m.tag) ? '<span class="tag">' + esc(m.tag === "Pont" ? "" : m.tag) + "</span>" : "") + (m.me ? "<p>" + esc(m.text) + "</p>" : renderMarkdown(m.text)) + "</div>").join("")
      : S.st.assistant.ready ? '<div class="m ia"><p>Dis-moi où tu bloques, ou demande un indice. Je t\'aide à le faire toi-même.</p></div>' : "";
    const elsewhere = S.chatBusy && S.st.busy.chatTaskId && S.st.busy.chatTaskId !== id;
    const busyHtml = S.chatBusy ? '<div class="busy"><span class="spin"></span> ' + (elsewhere ? 'Jacob répond sur un autre devoir.' : 'Réponse en cours…') + ' <button type="button" class="link" data-act="stop">Arrêter la réponse</button></div>' : "";
    if ($("busy").innerHTML !== busyHtml) $("busy").innerHTML = busyHtml;
    const status = S.chatBusy ? (elsewhere ? "Réponse en cours sur un autre devoir." : "Réponse en cours. Tu peux lire le texte qui arrive ou arrêter la réponse.")
      : S.wasBusy ? "Réponse terminée ou arrêtée. Consulte la conversation." : $("chat-status").textContent;
    S.wasBusy = S.chatBusy;
    if ($("chat-status").textContent !== status) $("chat-status").textContent = status;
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
      const cell = bg.cells[r * bg.cols + q], wave = calm ? 0 : Math.max(0, Math.sin(q * 0.28 + r * 0.42 - t * 0.0007) - 0.6) / 0.4;
      const a = 0.055 + (calm ? 0 : 0.015 * Math.sin(t * 0.0006 + cell.p)) + wave * 0.11;
      x.fillStyle = wave > 0.15 ? acc : ink; x.globalAlpha = Math.min(0.22, a); x.fillText(cell.g, q * cw, r * ch);
    }
    x.globalAlpha = 1;
  }
  setInterval(() => { if (!document.hidden && S.st && !document.body.classList.contains("calm")) { try { paintChars(); } catch (e) { /* pas encore prêt */ } } }, 220);
  window.addEventListener("resize", () => { try { paintChars(); } catch (e) { /* idem */ } });

  // ------------------------------------------------------------------ actions
  const dataset = (el) => el.dataset;
  app.addEventListener("click", (e) => {
    const el = e.target.closest("[data-act]");
    if (!el || el.disabled) return;
    const d = dataset(el), st = S.st;
    switch (d.act) {
      case "layout": send("layout", { mode: d.mode }); break;
      case "tab": S.tab = d.t; S.menu = false; render(); break;
      case "choose": S.tab = "liste"; S.menu = false; render(); { const first = document.querySelector('.hw'); if (first) first.focus(); } break;
      case "sel": S.pendingSelect = d.id; S.adding = false; S.editing = null; S.more = false; S.tab = "devoir"; S.menu = false; send("select", { id: d.id }); break;
      case "refresh": send("refresh"); break;
      case "move": send("move", { id: d.id, dir: Number(d.dir) }); break;
      case "status": send("status", { id: d.id, status: d.status }); break;
      case "step": send("stepToggle", { id: d.id, index: Number(d.index) }); break;
      case "stepdel": send("stepRemove", { id: d.id, index: Number(d.index) }); break;
      case "stepsave": saveEdit(Number(d.index)); break;
      case "stepedit": S.editing = { id: d.id, index: Number(d.index) }; render(); { const input = document.querySelector("[data-edit]"); if (input) { input.focus(); input.select(); } } break;
      case "planask": send("planAsk", { id: d.id }); break;
      case "ladder": send("ladder", { id: d.id, level: Number(d.level) }); break;
      case "tried": send("tried", { id: d.id, value: true }); break;
      case "resume": send("resume", { id: d.id }); break;
      case "attempt": {
        const text = $("msg").value.trim();
        if (text.length < 20) { S.attemptHint = true; renderChat(); $("msg").focus(); break; }
        S.attemptHint = false; send("attempt", { id: d.id, text }); $("msg").value = ""; S.drafts[d.id] = ""; break;
      }
      case "fini": reportFocus(); send("finish", { id: d.id }); break;
      case "review": send("review", { id: d.id }); break;
      case "submit": send("submit", { id: d.id }); break;
      case "blocked": send("blocked", { id: d.id }); S.tab = st.layout.mode === "atelier" ? S.tab : "jacob"; render(); break;
      case "more": S.more = !S.more; render(); break;
      case "adding": S.adding = true; render(); { const input = document.querySelector(".addstep input"); if (input) input.focus(); } break;
      case "showsite": send("showSite"); break;
      case "timer": toggleTimer(d.id); break;
      case "timerreset": reportFocus(); S.timer = { id: null, left: 0, total: 0, run: false, acc: 0 }; render(); break;
      case "stop": send("stop"); break;
      case "bell": { const first = st.groups.flatMap((g) => g.items).find((h) => h.reviewState === "result" && h.reviewUnseen); if (first) send("openReview", { id: first.id }); break; }
      case "menu": S.menu = !S.menu; render(); break;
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
    if (el.dataset.change === "right") send("right", { key: el.dataset.key, value: el.checked });
    if (el.dataset.change === "resolve") send("resolve", { id: el.dataset.id, index: Number(el.dataset.index), value: el.checked });
  });

  app.addEventListener("keydown", (e) => {
    if (e.key === "Escape") { if (S.editing || S.adding) { S.editing = null; S.adding = false; render(); } else if (S.menu) { S.menu = false; render(); } else send("hide"); return; }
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
      if (!text || !S.st || !S.st.selected || S.st.busy.chat || !S.st.assistant.ready) return;
      send("chat", { id: S.st.selected.id, text });
      input.value = ""; S.drafts[S.st.selected.id] = "";
    } else if (form.dataset.form === "addstep") {
      const input = form.querySelector("input"), label = input.value.trim();
      if (label.length >= 3) { send("stepAdd", { id: form.dataset.id, label, minutes: 10 }); input.value = ""; S.adding = false; }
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
      const id = m.selected ? m.selected.id : null;
      if (id !== S.draftId) {
        if (S.draftId) S.drafts[S.draftId] = $("msg").value;
        $("msg").value = id ? (S.drafts[id] || "") : "";
        S.draftId = id;
      }
      S.st = m;
      if (m.notice !== S.dismissed && !m.notice) S.dismissed = "";
      render();
    } else if (m.type === "chat" && S.st && S.st.selected && S.st.selected.id === m.id) {
      S.chat = m.messages; S.chatBusy = !!m.busy; renderMsgs();
    } else if (m.type === "focusReview") {
      S.tab = "devoir"; S.menu = false; if (S.st) render();
    }
  }
  if (host) host.addEventListener("message", onMessage);
  send("ready");
})();
