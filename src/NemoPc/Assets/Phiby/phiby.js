/* Phiby — la page du panneau. Elle ne connaît rien du réseau ni du disque : tout passe par des messages JSON avec l'application (WebView2).
 *
 * App -> page : init, providers, testQuestions, testMore, testResult, testPaused, testResume, testHistory, openDoc, extraFolder, assistantStart, delta, assistantEnd, activity, busy, notice, clear, focus, mascot
 * Page -> app : ready, calc, testNeedMore, testStart, testAnswer, testSave, testFinish, testResume, testExport, testHistory, send, force, stop, new, hide, choice, action, copy, link, pickFolder, clearFolder
 */
(function () {
  "use strict";

  const host = window.chrome && window.chrome.webview;
  const post = (msg) => { if (host) host.postMessage(msg); };
  const $ = (id) => document.getElementById(id);

  const EFFORTS = [["auto", "Auto"], ["low", "Faible"], ["medium", "Moyen"], ["high", "Élevé"]];
  const PERMS = [
    ["screen", "Écran", "Voir ce que tu regardes", '<path d="M3 5h18v11H3zM8 20h8M12 16v4"/>'],
    ["folder", "Dossier", "Lire ton dossier de cours", '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>'],
    ["clipboard", "Copié", "Lire ton presse-papiers", '<rect x="6" y="4" width="12" height="17" rx="2"/><path d="M9 4h6v3H9z"/>'],
    ["courses", "Cours Nemo", "Tes cours, notes, devoirs", '<path d="M4 5a2 2 0 0 1 2-2h13v16H6a2 2 0 0 0-2 2zM8 7h7M8 11h5"/>']
  ];
  const SUGGESTIONS = [
    "Explique-moi ce que j'ai à l'écran",
    "Interroge-moi sur mon dernier cours",
    "Aide-moi à comprendre cet exercice, étape par étape"
  ];

  const state = {
    providers: [], subjects: [], hotkey: "",
    choice: { provider: "", account: "", model: "", effort: "auto", subject: "", permissions: { screen: false, folder: false, clipboard: false, courses: true, openFile: false, control: false, edit: false, web: false, webControl: false } },
    openDoc: null, extraFolder: null, quickOn: true,
    busy: false, live: null, buffer: ""
  };

  // ------------------------------------------------------------------ Markdown + maths (mêmes bibliothèques que le site)

  const md = new window.NemoMd.MarkdownIt({ html: false, linkify: true, breaks: true });
  const esc = (s) => s.replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));

  md.renderer.rules.fence = (tokens, i) => {
    const t = tokens[i];
    const lang = (t.info || "").trim().split(/\s+/)[0] || "texte";
    return '<div class="code"><div class="bar"><span>' + esc(lang) + '</span><button type="button" data-copy-code>Copier</button></div><pre><code>' + esc(t.content) + "</code></pre></div>";
  };
  md.renderer.rules.code_block = md.renderer.rules.fence;
  const defaultTableOpen = md.renderer.rules.table_open;
  md.renderer.rules.table_open = (tokens, i, o, e, self) => '<div class="table-wrap">' + (defaultTableOpen ? defaultTableOpen(tokens, i, o, e, self) : "<table>");
  md.renderer.rules.table_close = () => "</table></div>";
  md.renderer.rules.link_open = (tokens, i, options, env, self) => {
    tokens[i].attrSet("target", "_blank");
    tokens[i].attrSet("rel", "noopener noreferrer");
    return self.renderToken(tokens, i, options);
  };

  /** Met les formules à l'abri (le Markdown abîmerait « x_1 » ou « a*b »), rend le texte, puis remet les formules rendues par KaTeX. */
  function renderMarkdown(source) {
    const math = [];
    const stash = (tex, display) => { math.push({ tex, display }); return "@@M" + (math.length - 1) + "@@"; };
    // Le code (bloc ou en ligne) n'est jamais lu comme des maths.
    const parts = source.split(/(```[\s\S]*?(?:```|$)|`[^`\n]*`)/g);
    for (let i = 0; i < parts.length; i += 2) {
      parts[i] = parts[i]
        .replace(/\$\$([\s\S]+?)\$\$/g, (_, t) => stash(t, true))
        .replace(/\\\[([\s\S]+?)\\\]/g, (_, t) => stash(t, true))
        .replace(/\\\(([\s\S]+?)\\\)/g, (_, t) => stash(t, false))
        // $…$ : ni espace collé aux $, ni « 5 $ et 6 $ » (un montant n'est pas une formule)
        .replace(/(^|[^\\$\d])\$(?!\s)([^$\n]+?)(?<!\s)\$(?!\d)/g, (_, pre, t) => pre + stash(t, false));
    }
    let html = md.render(parts.join(""));
    html = html.replace(/@@M(\d+)@@/g, (_, n) => {
      const { tex, display } = math[+n];
      try { return window.NemoMd.katex.renderToString(tex, { displayMode: display, throwOnError: true, strict: "ignore", trust: false, maxExpand: 500 }); }
      catch (e) { return '<code class="math-error" title="Formule non reconnue">' + esc(display ? "$$" + tex + "$$" : "$" + tex + "$") + "</code>"; }
    });
    return html;
  }

  /** Comme renderMarkdown, pour une ligne (choix, donnée, correction) : formules rendues, sans le paragraphe qui l'entoure. */
  function renderInline(source) {
    const html = renderMarkdown(String(source == null ? "" : source)).trim();
    const one = /^<p>([\s\S]*)<\/p>$/.exec(html);
    return one && one[1].indexOf("<p>") < 0 ? one[1] : html;
  }

  // ------------------------------------------------------------------ Matières : une teinte douce par matière (celles du site et d'Android, plus de fluos)
  // Teintes claires : le texte posé dessus reste l'encre foncée, en clair comme en sombre.

  const SUBJECT_COLORS = [
    [/math/i, "#E3ECF4"], [/physi|chim/i, "#DDEEF0"], [/svt|vie et la terre|biolog/i, "#E1EFE7"], [/^\s*s\.?i\.?\s*$|ing[ée]nieur/i, "#F4E5DC"],
    [/fran[cç]ais|lettre|litt[ée]r/i, "#F1E6EE"], [/hist|g[ée]o|emc/i, "#F2EBD9"], [/angl/i, "#E8E6F4"], [/espagnol|lv2|allemand|italien|langue/i, "#E8E6F4"],
    [/philo/i, "#ECE6F4"], [/nsi|info/i, "#E3EEDF"], [/[ée]co|ses/i, "#F2EBD9"]
  ];
  const AUTO_COLOR = "var(--rose-300)"; // le rose de Phiby quand aucune matière n'est choisie
  const OTHER_COLOR = "#E9ECEF";
  function subjectColor(name) {
    if (!name) return AUTO_COLOR;
    const hit = SUBJECT_COLORS.find(([re]) => re.test(name));
    return hit ? hit[1] : OTHER_COLOR;
  }

  // ------------------------------------------------------------------ Commandes (tape « / »)

  const COMMANDS = [
    { name: "indice", hint: "un coup de pouce, sans la réponse", text: "Donne-moi un indice pour avancer, sans me donner la réponse." },
    { name: "etapes", hint: "on avance pas à pas", text: "Aide-moi étape par étape : pose-moi la première question utile." },
    { name: "corrige", hint: "vérifie mon fichier ou mon écran", text: "Corrige mon travail (le fichier que j'ai ouvert, ou ce que tu vois à l'écran) : dis-moi ce qui est juste, ce qui est faux et pourquoi, sans tout réécrire.", needsContext: true },
    { name: "reponse", hint: "je force : la réponse directe", force: true },
    { name: "prof", hint: "changer de matière", action: "prof" },
    { name: "teste-moi", hint: "un test, avec réponses à droite", action: "test" },
    { name: "nouveau", hint: "nouvelle conversation", action: "new" }
  ];
  const QUICK = [["Un indice, pas la réponse", "indice"], ["Étape par étape", "etapes"], ["Donne-moi la solution", "reponse"]];
  const norm = (s) => s.normalize("NFD").replace(/[̀-ͯ]/g, "").toLowerCase();

  // ------------------------------------------------------------------ Choix

  function currentProvider() { return state.providers.find((p) => p.id === state.choice.provider) || state.providers[0]; }
  const effortLabel = (value) => (EFFORTS.find((e) => e[0] === value) || EFFORTS[0])[1];

  function emitChoice() {
    renderChoice();
    post({ type: "choice", choice: state.choice });
  }

  /** Les Efforts que le modèle choisi accepte (la liste du fournisseur les donne) ; tous ceux du fournisseur si on ne sait pas. */
  function allowedEfforts() {
    const p = currentProvider();
    const base = p ? p.efforts : ["auto"];
    const model = p && p.models.find((m) => m.id === state.choice.model);
    if (!model || !model.efforts || !model.efforts.length) return base;
    return base.filter((e) => e === "auto" || model.efforts.includes(e));
  }

  function fixEffort() {
    const allowed = allowedEfforts();
    if (!allowed.includes(state.choice.effort)) state.choice.effort = allowed.includes("medium") ? "medium" : allowed[0];
  }

  /** Tout ce qui dépend du choix : le prof (couleur de la matière), les trois pastilles du bas et les pastilles de contexte. */
  function renderChoice() {
    fixEffort();
    const p = currentProvider();
    const subject = state.choice.subject;
    document.documentElement.style.setProperty("--subj", subjectColor(subject));
    $("subtitle").textContent = subject ? "Prof · " + subject : "Prof auto";
    if (p) {
      const model = p.models.find((m) => m.id === state.choice.model);
      const acc = p.accounts.length > 1 ? " · " + ((p.accounts.find((a) => a.id === state.choice.account) || p.accounts[0] || {}).label || "") : "";
      $("sel-provider-label").textContent = p.short + acc;
      $("sel-model-label").textContent = (model && model.label) || state.choice.model || "—";
      $("sel-effort-label").textContent = effortLabel(state.choice.effort);
    }
    renderCtx();
  }

  function renderCtx() {
    const box = $("ctx");
    box.textContent = "";
    const perms = state.choice.permissions;
    const chips = [];
    if (perms.screen) chips.push({ label: "Écran", off: () => setPerm("screen", false) });
    if (perms.openFile) chips.push({ label: state.openDoc ? state.openDoc.name : "Fichier ouvert", file: true, off: () => setPerm("openFile", false) });
    if (perms.folder) chips.push({ label: "Dossier de cours", off: () => setPerm("folder", false) });
    if (state.extraFolder) chips.push({ label: "Dossier : " + state.extraFolder, off: () => { state.extraFolder = null; post({ type: "clearFolder" }); renderCtx(); } });
    if (perms.clipboard) chips.push({ label: "Copié", off: () => setPerm("clipboard", false) });
    if (perms.courses) chips.push({ label: "Cours Nemo", off: () => setPerm("courses", false) });
    if (perms.web && !perms.webControl) chips.push({ label: "Internet", off: () => setPerm("web", false) });
    if (perms.edit) chips.push({ label: "Modifier mes fichiers", warn: true, off: () => setPerm("edit", false) });
    if (perms.control) chips.push({ label: "Contrôle du PC · Échap = stop", warn: true, off: () => setPerm("control", false) });
    if (perms.webControl) chips.push({ label: "Internet · pilote les pages · Échap = stop", warn: true, off: () => setPerm("webControl", false) });
    chips.filter(Boolean).forEach((c) => {
      const el = document.createElement("span");
      el.className = "chip-ctx" + (c.file ? " file" : "") + (c.sub ? " sub" : "") + (c.warn ? " warn" : "");
      el.appendChild(document.createTextNode(c.label));
      if (c.off) {
        const x = document.createElement("button");
        x.type = "button";
        x.textContent = "✕";
        x.setAttribute("aria-label", "Retirer : " + c.label);
        x.addEventListener("click", c.off);
        el.appendChild(x);
      }
      box.appendChild(el);
    });
    box.hidden = box.childElementCount === 0;
  }

  function setPerm(key, value) {
    state.choice.permissions[key] = value;
    if (key === "web" && !value) state.choice.permissions.webControl = false; // piloter suppose de voir les pages
    emitChoice();
  }

  function renderAll() { renderChoice(); }

  // ------------------------------------------------------------------ Popovers

  const pop = $("popover");
  function closePopover() { pop.hidden = true; pop.textContent = ""; pop.dataset.for = ""; }
  function openPopover(anchor, build, key) {
    if (!pop.hidden && pop.dataset.for === key) { closePopover(); return; }
    pop.textContent = "";
    build(pop);
    pop.dataset.for = key || "";
    pop.hidden = false;
    const r = anchor.getBoundingClientRect();
    pop.style.minWidth = Math.max(230, Math.min(r.width, 330)) + "px";
    const w = pop.offsetWidth;
    pop.style.left = Math.max(8, Math.min(window.innerWidth - w - 8, r.left)) + "px";
    const below = r.bottom + 6;
    pop.style.top = below + "px";
    if (below + pop.offsetHeight > window.innerHeight - 8) pop.style.top = Math.max(8, r.top - pop.offsetHeight - 6) + "px";
  }
  document.addEventListener("mousedown", (e) => {
    if (!pop.hidden && !pop.contains(e.target) && !e.target.closest(".sel, .plus, .prof")) closePopover();
    if (!slash.hidden && !slash.contains(e.target) && e.target !== input) closeSlash();
  });
  document.addEventListener("keydown", (e) => {
    // Ctrl+K ou Alt+K : la calculatrice s'ouvre à gauche du panneau (voir CalculatorWindow)
    if ((e.ctrlKey || e.altKey) && !e.shiftKey && !e.metaKey && (e.key === "k" || e.key === "K")) { e.preventDefault(); closePopover(); closeSlash(); post({ type: "calc" }); return; }
    if (e.ctrlKey && !e.altKey && !e.metaKey && (e.key === "+" || e.key === "=" || e.key === "-" || e.key === "0")) { e.preventDefault(); if (L.loupe) post({ type: "zoom", direction: e.key === "-" ? "out" : e.key === "0" ? "reset" : "in" }); return; }
    if (e.key === "Escape") { if (!layMenu.hidden) { closeLayMenu(); return; } if (!pop.hidden) closePopover(); else if (!slash.hidden) closeSlash(); else post({ type: "hide" }); }
    testKeys(e);
  });

  /**
   * Test au clavier : 1 à 6 choisissent la réponse d'un QCM, Entrée valide (sur la réponse choisie, ou n'importe où hors d'un champ). Sans effet pendant la frappe d'une
   * valeur ou d'une rédaction (le champ garde ses touches) ; Entrée dans un champ numérique valide déjà.
   */
  function testKeys(e) {
    if (e.ctrlKey || e.altKey || e.metaKey || test.hidden || test.dataset.state !== "run" || !T.run) return;
    const tag = (e.target.tagName || "").toLowerCase();
    const typing = tag === "input" || tag === "textarea" || tag === "select";
    const valid = document.querySelector("#t-answer .tvalid");
    if (!typing && /^[1-6]$/.test(e.key)) {
      const option = document.querySelectorAll("#t-answer .opt-q")[Number(e.key) - 1];
      if (option && !option.disabled) { e.preventDefault(); option.click(); option.focus(); }
    } else if (e.key === "Enter" && !typing && valid && !valid.disabled && (tag !== "button" || e.target.classList.contains("on"))) {
      e.preventDefault();
      valid.click();
    }
  }

  const CHECK = '<svg viewBox="0 0 24 24"><path d="M5 12l5 5 9-10"/></svg>';
  const WEB_ICON = '<circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3c3 3.2 3 14.8 0 18M12 3c-3 3.2-3 14.8 0 18"/>';

  /** Le menu « + » : tout ce que Phiby peut voir, en cases à allumer ; le fichier ouvert détecté et un dossier de plus. */
  $("btn-plus").addEventListener("click", (e) => {
    openPopover(e.currentTarget, (root) => {
      root.insertAdjacentHTML("beforeend", "<h4>Ajouter au contexte</h4>");
      const item = (key, title, hint, icon, on, disabled, click) => {
        const b = document.createElement("button");
        b.type = "button";
        b.className = "menu-item" + (on ? " on" : "");
        b.disabled = !!disabled;
        b.innerHTML = '<svg class="ico" viewBox="0 0 24 24">' + icon + '</svg><span class="t">' + esc(title) + (hint ? "<small>" + esc(hint) + "</small>" : "") + '</span><span class="check">' + CHECK + "</span>";
        b.addEventListener("click", click);
        root.appendChild(b);
      };
      const perms = state.choice.permissions;
      const toggle = (key) => () => { state.choice.permissions[key] = !state.choice.permissions[key]; emitChoice(); closePopover(); };
      item("screen", "Mon écran", "Une capture quand Phiby en a besoin", PERMS[0][3], perms.screen, false, toggle("screen"));
      const doc = state.openDoc;
      item("openFile", doc ? doc.name : "Le fichier ouvert", doc ? "Ouvert dans " + doc.app + " — détecté" : "Aucun fichier détecté (Word, Excel, PowerPoint, PDF enregistré)", '<path d="M6 3h8l4 4v14H6zM14 3v4h4"/>', perms.openFile, !doc, toggle("openFile"));
      item("folder", "Mon dossier de cours", "Celui choisi dans les réglages de Phiby", PERMS[1][3], perms.folder, false, toggle("folder"));
      item("extra", state.extraFolder ? "Dossier : " + state.extraFolder : "Un autre dossier…", state.extraFolder ? "Ajouté à cette conversation — clique pour en changer" : "En plus du dossier de cours, pour cette conversation", '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2zM12 10v6M9 13h6"/>', !!state.extraFolder, false, () => { closePopover(); post({ type: "pickFolder" }); });
      item("clipboard", "Ce que j'ai copié", "Le texte du presse-papiers", PERMS[2][3], perms.clipboard, false, toggle("clipboard"));
      item("courses", "Mes cours Nemo", "Cours, notes, devoirs, agenda", PERMS[3][3], perms.courses, false, toggle("courses"));
      item("web", "Internet", "Chercher et lire des pages, sous tes yeux", WEB_ICON, perms.web, false, () => {
        const on = !state.choice.permissions.web;
        state.choice.permissions.web = on;
        if (!on) state.choice.permissions.webControl = false;
        emitChoice(); closePopover();
      });
      if (perms.web) item("browser", "Ouvrir la visionneuse web", "Pour chercher ou lire toi-même, à côté du panneau", '<path d="M3 5h18v14H3zM3 9h18M7 7h.01M10 7h.01"/>', false, false, () => { closePopover(); post({ type: "browser" }); });
      root.insertAdjacentHTML("beforeend", "<h4>Laisser Phiby agir (désactivé par défaut)</h4>");
      item("edit", "Modifier mes fichiers", "Fichiers texte du dossier. Tu autorises chaque modification dans la conversation ; une sauvegarde est gardée.", '<path d="M4 20h4L19 9l-4-4L4 16zM13 7l4 4"/>', perms.edit, false, toggle("edit"));
      item("control", "Contrôler mon PC", "Souris et clavier, par enchaînements (clics, texte, raccourcis). Échap ou un coup de souris l'arrête.", '<path d="M5 3l5 15 2-6 6-2zM13 13l5 5"/>', perms.control, false, () => {
        const on = !state.choice.permissions.control;
        state.choice.permissions.control = on;
        if (on) state.choice.permissions.screen = true; // pour agir, Phiby doit voir l'écran
        emitChoice(); closePopover();
      });
      item("webControl", "Piloter des pages", "Cliquer, écrire, défiler · jamais d'achat · Échap l'arrête", WEB_ICON, perms.webControl, false, () => {
        const on = !state.choice.permissions.webControl;
        state.choice.permissions.webControl = on;
        if (on) state.choice.permissions.web = true; // pour piloter une page, Phiby doit pouvoir l'ouvrir
        emitChoice(); closePopover();
      });
    }, "plus");
  });

  $("sel-provider").addEventListener("click", (e) => {
    openPopover(e.currentTarget, (root) => {
      root.insertAdjacentHTML("beforeend", "<h4>Fournisseur</h4>");
      state.providers.forEach((p) => {
        const b = document.createElement("button");
        b.className = "opt" + (p.id === state.choice.provider ? " on" : "");
        b.innerHTML = '<span class="pill-dot ' + (p.ready ? "ok" : "") + '"></span><span>' + esc(p.label) + "</span>" + (p.ready ? "" : '<span class="id">pas connecté</span>');
        b.addEventListener("click", () => {
          state.choice.provider = p.id;
          const def = p.defaults || {};
          state.choice.model = def.model || (p.models[0] && p.models[0].id) || "";
          state.choice.effort = p.efforts.includes(def.effort) ? def.effort : p.efforts[0];
          state.choice.account = (p.accounts[0] || {}).id || "";
          const m = $("mascot"); m.classList.remove("hop"); void m.offsetWidth; m.classList.add("hop");
          emitChoice();
          closePopover();
        });
        root.appendChild(b);
        if (p.id === state.choice.provider && p.accounts.length > 1) {
          p.accounts.forEach((a) => {
            const sub = document.createElement("button");
            sub.className = "opt sub" + (a.id === state.choice.account ? " on" : "");
            sub.innerHTML = '<span class="pill-dot ' + (a.ready ? "ok" : "") + '"></span><span>' + esc(a.label) + "</span>";
            sub.addEventListener("click", () => { state.choice.account = a.id; emitChoice(); closePopover(); });
            root.appendChild(sub);
          });
        }
      });
    }, "provider");
  });

  $("sel-model").addEventListener("click", (e) => {
    const p = currentProvider();
    if (!p) return;
    openPopover(e.currentTarget, (root) => {
      root.insertAdjacentHTML("beforeend", "<h4>Modèle · " + esc(p.short) + (p.fresh ? " · liste à jour" : " · liste de secours") + "</h4>");
      p.models.forEach((m) => {
        const b = document.createElement("button");
        b.className = "opt" + (m.id === state.choice.model ? " on" : "");
        b.innerHTML = "<span>" + esc(m.label) + '</span><span class="id">' + esc(m.id) + "</span>";
        b.addEventListener("click", () => { state.choice.model = m.id; emitChoice(); closePopover(); });
        root.appendChild(b);
      });
      const free = document.createElement("div");
      free.className = "free";
      free.innerHTML = '<input placeholder="Autre modèle (identifiant)" spellcheck="false"><button class="go" type="button">OK</button>';
      const field = free.querySelector("input");
      const apply = () => { const v = field.value.trim(); if (!v) return; state.choice.model = v; emitChoice(); closePopover(); };
      free.querySelector("button").addEventListener("click", apply);
      field.addEventListener("keydown", (ev) => { if (ev.key === "Enter") { ev.preventDefault(); apply(); } });
      root.appendChild(free);
    }, "model");
  });

  $("sel-effort").addEventListener("click", (e) => {
    openPopover(e.currentTarget, (root) => {
      root.insertAdjacentHTML("beforeend", "<h4>Effort de réflexion</h4>");
      const allowed = allowedEfforts();
      EFFORTS.forEach(([value, label]) => {
        const b = document.createElement("button");
        b.className = "opt" + (value === state.choice.effort ? " on" : "");
        b.disabled = !allowed.includes(value);
        b.style.opacity = b.disabled ? ".4" : "1";
        b.innerHTML = "<span>" + esc(label) + "</span>";
        b.addEventListener("click", () => { state.choice.effort = value; emitChoice(); closePopover(); });
        root.appendChild(b);
      });
    }, "effort");
  });

  function openSubjects() {
    openPopover($("subject-btn"), (root) => {
      root.insertAdjacentHTML("beforeend", "<h4>Quel prof ?</h4>");
      const chips = document.createElement("div");
      chips.className = "chips";
      [""].concat(state.subjects).forEach((s) => {
        const b = document.createElement("button");
        b.className = "pill" + (s === state.choice.subject ? " on" : "");
        b.innerHTML = '<span class="sw" style="background:' + subjectColor(s) + '"></span>' + esc(s || "Auto");
        b.addEventListener("click", () => { state.choice.subject = s; emitChoice(); closePopover(); });
        chips.appendChild(b);
      });
      root.appendChild(chips);
    }, "subject");
  }
  $("subject-btn").addEventListener("click", openSubjects);

  // ------------------------------------------------------------------ Conversation

  const chat = $("chat");
  const nearBottom = () => chat.scrollHeight - chat.scrollTop - chat.clientHeight < 90;
  const toBottom = () => { chat.scrollTop = chat.scrollHeight; };

  function hideEmpty() { const e = $("empty"); if (e) e.remove(); }
  function clearQuick() { document.querySelectorAll(".quick").forEach((q) => q.remove()); }

  function addUser(text) {
    hideEmpty();
    clearQuick();
    const m = document.createElement("div");
    m.className = "msg user";
    const b = document.createElement("div");
    b.className = "bubble";
    b.textContent = text;
    m.appendChild(b);
    chat.appendChild(m);
    toBottom();
  }

  function beginBot() {
    hideEmpty();
    clearQuick();
    const m = document.createElement("div");
    m.className = "msg bot";
    const b = document.createElement("div");
    b.className = "bubble live";
    b.insertAdjacentHTML("beforeend", '<div class="who"><i></i>Phiby</div>');
    const body = document.createElement("div");
    body.className = "md";
    b.appendChild(body);
    m.appendChild(b);
    chat.appendChild(m);
    state.live = { root: m, bubble: b, body, text: "", raf: 0 };
    toBottom();
  }

  function paintLive(final) {
    const live = state.live;
    if (!live) return;
    const stick = nearBottom();
    live.body.innerHTML = renderMarkdown(live.text);
    if (final) {
      live.bubble.classList.remove("live");
      if (!live.text.trim()) { live.root.remove(); }
      else {
        const tools = document.createElement("div");
        tools.className = "tools";
        const copy = document.createElement("button");
        copy.className = "copy";
        copy.textContent = "Copier";
        copy.addEventListener("click", () => { post({ type: "copy", text: live.text }); copy.textContent = "Copié ✓"; setTimeout(() => (copy.textContent = "Copier"), 1400); });
        tools.appendChild(copy);
        live.root.appendChild(tools);
        renderQuick();
      }
    }
    if (stick) toBottom();
  }

  /** Sous la dernière réponse : trois boutons pour la suite (un indice, pas à pas, la solution). */
  function renderQuick() {
    clearQuick();
    if (!test.hidden && test.dataset.state === "run") return; // pendant un test, le prof n'offre pas la solution en un clic
    if (!state.quickOn) return;                                 // Phiby les a masqués (conversation hors exercice)
    const box = document.createElement("div");
    box.className = "quick";
    QUICK.forEach(([label, cmd]) => {
      const b = document.createElement("button");
      b.type = "button";
      b.textContent = label;
      b.addEventListener("click", () => runCommand(COMMANDS.find((c) => c.name === cmd), ""));
      box.appendChild(b);
    });
    chat.appendChild(box);
  }

  function appendDelta(text) {
    if (!state.live) beginBot();
    state.live.text += text;
    if (!state.live.raf) state.live.raf = requestAnimationFrame(() => { state.live.raf = 0; paintLive(false); });
  }

  function endBot() {
    if (!state.live) return;
    if (state.live.raf) cancelAnimationFrame(state.live.raf);
    paintLive(true);
    state.live = null;
  }

  chat.addEventListener("click", (e) => {
    const copy = e.target.closest("[data-copy-code]");
    if (copy) {
      const code = copy.closest(".code").querySelector("code").textContent;
      post({ type: "copy", text: code });
      copy.textContent = "Copié ✓";
      setTimeout(() => (copy.textContent = "Copier"), 1400);
      return;
    }
    const link = e.target.closest("a[href]");
    if (link) { e.preventDefault(); post({ type: "link", url: link.href }); }
  });

  // ------------------------------------------------------------------ Saisie et commandes

  const input = $("input");
  const slash = $("slash");
  let slashMatches = [];
  let slashAt = 0;

  function grow() { input.style.height = "auto"; input.style.height = Math.min(170, input.scrollHeight) + "px"; }

  function closeSlash() { slash.hidden = true; slashMatches = []; }

  /** La liste des commandes, tant que la saisie commence par « / » (filtrée par ce qu'on a tapé). */
  function updateSlash() {
    const m = /^\/([^\s]*)/.exec(input.value);
    if (!m || state.busy) { closeSlash(); return; }
    const typed = norm(m[1]);
    slashMatches = COMMANDS.filter((c) => c.name.startsWith(typed));
    slashAt = Math.min(slashAt, Math.max(0, slashMatches.length - 1));
    slash.textContent = "";
    if (!slashMatches.length) {
      slash.insertAdjacentHTML("beforeend", '<div class="none">Aucune commande « /' + esc(m[1]) + " »</div>");
    }
    slashMatches.forEach((c, i) => {
      const b = document.createElement("button");
      b.type = "button";
      b.className = i === slashAt ? "on" : "";
      b.setAttribute("role", "option");
      b.innerHTML = "<b>/" + esc(c.name) + "</b><span>" + esc(c.hint) + "</span>";
      b.addEventListener("mousedown", (ev) => { ev.preventDefault(); chooseSlash(i); });
      slash.appendChild(b);
    });
    slash.hidden = false;
    slash.style.bottom = Math.round(window.innerHeight - $("box").getBoundingClientRect().top + 8) + "px";
  }

  function chooseSlash(i) {
    const c = slashMatches[i];
    if (!c) return;
    const args = input.value.replace(/^\/[^\s]*\s*/, "").trim();
    closeSlash();
    runCommand(c, args);
  }

  /** Exécute une commande : le texte affiché est « /indice » (+ ce que l'élève a ajouté), la consigne envoyée au prof est la phrase complète. */
  function runCommand(c, args) {
    if (!c || state.busy) return;
    input.value = "";
    grow();
    if (c.action === "prof") { openSubjects(); return; }
    if (c.action === "new") { post({ type: "new" }); return; }
    if (c.action === "test") { openTestConfig(); return; }
    if (c.name === "indice" && T.run && T.run.questions && test.dataset.state === "run") { requestHint(); return; }
    if (c.needsContext) {
      // Sans rien à regarder, la commande n'a pas de sens : on allume le fichier ouvert s'il y en a un, sinon l'écran.
      const perms = state.choice.permissions;
      if (!perms.screen && !perms.openFile) { if (state.openDoc) perms.openFile = true; else perms.screen = true; emitChoice(); }
    }
    const shown = "/" + c.name + (args ? " " + args : "");
    if (c.force) { addUser(shown); post({ type: "force", choice: state.choice }); return; }
    send(c.text + (args ? " " + args : ""), shown);
  }

  input.addEventListener("input", () => { grow(); updateSlash(); });
  input.addEventListener("keydown", (e) => {
    if (!slash.hidden && slashMatches.length) {
      if (e.key === "ArrowDown") { e.preventDefault(); slashAt = (slashAt + 1) % slashMatches.length; updateSlash(); return; }
      if (e.key === "ArrowUp") { e.preventDefault(); slashAt = (slashAt - 1 + slashMatches.length) % slashMatches.length; updateSlash(); return; }
      if ((e.key === "Enter" && !e.shiftKey && !e.isComposing) || e.key === "Tab") { e.preventDefault(); chooseSlash(slashAt); return; }
    }
    if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); send(); }
  });

  function send(textOverride, shown) {
    const text = (textOverride != null ? textOverride : input.value).trim();
    if (!text || state.busy) return;
    addUser(shown || text);
    input.value = "";
    grow();
    closeSlash();
    post({ type: "send", text, choice: state.choice });
  }
  $("btn-send").addEventListener("click", () => send());
  $("btn-stop").addEventListener("click", () => post({ type: "stop" }));
  $("btn-new").addEventListener("click", () => post({ type: "new" }));
  $("btn-hide").addEventListener("click", () => post({ type: "hide" }));

  function renderSuggestions() {
    const box = $("suggestions");
    if (!box) return;
    box.textContent = "";
    SUGGESTIONS.forEach((s, i) => {
      const b = document.createElement("button");
      b.textContent = s;
      b.addEventListener("click", () => {
        if (i === 0 && !state.choice.permissions.screen) { state.choice.permissions.screen = true; emitChoice(); }
        send(s);
      });
      box.appendChild(b);
    });
  }

  /** Une modification de fichier proposée par Phiby : l'élève lit ce qui change, puis autorise ou refuse. Rien n'est écrit sans son clic. */
  function showApproval(m) {
    hideEmpty();
    const card = document.createElement("div");
    card.className = "approval";
    card.id = "ap-" + m.id;
    card.setAttribute("role", "alertdialog");
    card.setAttribute("aria-label", "Autoriser la modification d'un fichier ?");
    card.innerHTML = '<div class="ap-h"><b>Phiby veut modifier un fichier</b><span>' + esc(m.kind || "") + "</span></div>" +
      '<div class="ap-file">' + esc(m.path || "") + "</div><pre class=\"ap-pre\">" + esc(m.preview || "") + "</pre>" +
      '<div class="ap-btns"><button type="button" class="ap-no">Refuser</button><button type="button" class="ap-yes">Autoriser</button></div>';
    const answer = (ok) => { card.querySelectorAll("button").forEach((b) => { b.disabled = true; }); post({ type: "approval", id: m.id, ok }); };
    card.querySelector(".ap-yes").addEventListener("click", () => answer(true));
    card.querySelector(".ap-no").addEventListener("click", () => answer(false));
    chat.appendChild(card);
    toBottom();
    card.querySelector(".ap-no").focus();
  }

  // ------------------------------------------------------------------ l'historique d'actions (comme « Lit le fichier… », « Édite… » d'un agent de code)

  const STEP_ICONS = {
    read: '<path d="M6 3h8l4 4v14H6zM14 3v4h4M9 12h6M9 16h6"/>',
    edit: '<path d="M4 20h4L19 9l-4-4L4 16zM13 7l4 4"/>',
    control: '<path d="M5 3l5 15 2-6 6-2zM13 13l5 5"/>',
    web: '<circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3c3 3.2 3 14.8 0 18M12 3c-3 3.2-3 14.8 0 18"/>',
    screen: '<path d="M3 5h18v11H3zM8 20h8M12 16v4"/>',
    think: '<circle cx="12" cy="12" r="3"/><path d="M12 3v3M12 18v3M3 12h3M18 12h3"/>'
  };

  /** Une action qui commence : la réponse en cours est coupée pour que l'ordre reste lisible (texte, actions, texte…), et la ligne s'ajoute au groupe d'actions. */
  function addStep(m) {
    hideEmpty();
    clearQuick();
    if (state.live) {
      if (!state.live.text.trim()) { state.live.root.remove(); }
      else { if (state.live.raf) cancelAnimationFrame(state.live.raf); paintLive(false); state.live.bubble.classList.remove("live"); }
      state.live = null;
    }
    let group = chat.lastElementChild;
    if (!group || !group.classList.contains("steps")) {
      group = document.createElement("div");
      group.className = "steps";
      group.innerHTML = '<div class="steps-h">Ce que fait Phiby</div>';
      chat.appendChild(group);
    }
    const row = document.createElement("div");
    row.className = "step run " + (m.kind || "read");
    row.id = "st-" + m.id;
    row.innerHTML = '<svg viewBox="0 0 24 24" class="st-ic">' + (STEP_ICONS[m.kind] || STEP_ICONS.read) + '</svg><b>' + esc(m.label || "") + '</b><code>' + esc(m.detail || "") + '</code><span class="st-s" aria-hidden="true"></span>';
    group.appendChild(row);
    if (nearBottom()) toBottom();
  }
  function stepDetail(m) { const row = document.getElementById("st-" + m.id); if (row) row.querySelector("code").textContent = m.detail || ""; }
  function stepDone(m) {
    const row = document.getElementById("st-" + m.id);
    if (!row) return;
    row.classList.remove("run");
    row.classList.add(m.ok ? "ok" : "ko");
    row.querySelector(".st-s").textContent = m.ok ? "✓" : "✗";
    if (!m.ok && m.note) { const code = row.querySelector("code"); code.textContent = m.note; }
  }
  /** La bulle travaille : un anneau tourne autour d'elle pendant une modification de fichier ou un contrôle du PC. */
  function setWorking(kind) {
    const el = $("mascot");
    el.classList.remove("work", "w-edit", "w-control", "w-think");
    if (kind) el.classList.add("work", "w-" + kind);
  }
  /** Le panneau glisse du bord droit : la page garde sa largeur finale pendant que la fenêtre grandit. */
  function slideStart(width, side) {
    const root = document.documentElement;
    root.classList.toggle("side-left", side === "left");
    root.style.setProperty("--panel-w", width + "px");
    root.classList.add("slide");
  }
  function slideEnd() { document.documentElement.classList.remove("slide"); }

  /** Réglages de la fenêtre poussés par l'application : taille du texte, mode compact, côté, déplacement libre, animations coupées. */
  function applyAppearance(m) {
    const root = document.documentElement;
    root.style.setProperty("--fs", String((m.fontScale || 100) / 100));
    root.classList.toggle("compact", !!m.compact);
    root.classList.toggle("side-left", m.side === "left");
    root.classList.toggle("floating", !!m.floating);
    root.classList.toggle("focus-mode", !!m.focus);
    root.classList.toggle("calm", !!m.calm);
    root.classList.toggle("locked", !!m.locked);
    L.locked = !!m.locked; L.pinned = !!m.pinned; L.loupe = !!m.loupe; L.zoom = m.zoom || 100;
    L.focusOn = !!m.focusOn; L.focusAllowed = m.focusAllowed !== false;
    if (!layMenu.hidden) renderLayMenu();
  }

  /** Poignées : la page ne fait que capturer le pointeur ; l'application lit le curseur à l'écran et place la fenêtre (voir PhibyWindow.BeginDrag). */
  function dragHandle(el, kind) {
    el.addEventListener("pointerdown", (e) => {
      if (e.button !== 0) return;
      e.preventDefault();
      el.setPointerCapture(e.pointerId);
      el.classList.add("on");
      post({ type: "dragStart", kind });
    });
    const stop = () => { if (el.classList.contains("on")) { el.classList.remove("on"); post({ type: "dragEnd" }); } };
    el.addEventListener("pointerup", stop);
    el.addEventListener("pointercancel", stop);
    el.addEventListener("lostpointercapture", stop);
  }
  document.querySelectorAll(".eh").forEach((el) => {
    dragHandle(el, "resize:" + el.dataset.edge);
    // double-clic sur un bord latéral : retour à la taille par défaut
    if (el.dataset.edge === "e" || el.dataset.edge === "w") el.addEventListener("dblclick", () => post({ type: "resetWidth" }));
  });
  dragHandle($("titlebar"), "move");

  /** Menu de disposition (bouton du haut) : tailles prédéfinies, verrou, premier plan, focus, loupe, réinitialisation. */
  const layMenu = $("lay-menu");
  const L = { locked: false, pinned: true, loupe: false, zoom: 100, focusOn: false, focusAllowed: true };
  function layAct(action) { post({ type: "layout", action }); }
  function renderLayMenu() {
    layMenu.textContent = "";
    const title = document.createElement("div"); title.className = "lay-title"; title.textContent = "Taille de la fenêtre"; layMenu.appendChild(title);
    const sizes = document.createElement("div"); sizes.className = "lay-sizes";
    [["narrow", "Étroit"], ["medium", "Moyen"], ["wide", "Large"], ["full", "Plein écran"]].forEach(([id, label]) => {
      const b = document.createElement("button"); b.type = "button"; b.textContent = label; b.disabled = L.locked; b.title = L.locked ? "Disposition verrouillée" : "";
      b.addEventListener("click", () => { layAct("preset:" + id); closeLayMenu(); });
      sizes.appendChild(b);
    });
    layMenu.appendChild(sizes);
    const item = (label, hint, on, fn, disabled) => {
      const b = document.createElement("button"); b.type = "button"; b.className = "menu-item" + (on ? " on" : ""); b.disabled = !!disabled;
      b.innerHTML = '<span class="t"></span><span class="check"><svg viewBox="0 0 24 24"><path d="M5 12.5l4.5 4.5L19 7"/></svg></span>';
      b.querySelector(".t").textContent = label;
      if (hint) { const s = document.createElement("small"); s.textContent = hint; b.querySelector(".t").appendChild(s); }
      b.addEventListener("click", () => { fn(); closeLayMenu(); });
      layMenu.appendChild(b);
    };
    const sep = () => { const s = document.createElement("div"); s.className = "lay-sep"; layMenu.appendChild(s); };
    sep();
    item("Verrouiller la disposition", "Plus de déplacement ni de redimensionnement par erreur", L.locked, () => layAct("lock"));
    item("Rester au premier plan", "Décoché : Phiby passe derrière les autres fenêtres", L.pinned, () => layAct("pin"));
    item(L.focusOn ? "Quitter le mode focus" : "Mode focus", "Floute ou assombrit le reste de l’écran", L.focusOn, () => layAct("focus"), !L.focusAllowed && !L.focusOn);
    if (L.loupe) {
      sep();
      const z = document.createElement("div"); z.className = "lay-zoom";
      z.innerHTML = '<span>Loupe : <b></b></span><button type="button" data-z="out" aria-label="Réduire">−</button><button type="button" data-z="in" aria-label="Agrandir">+</button><button type="button" data-z="reset" aria-label="100 %">1:1</button>';
      z.querySelector("b").textContent = L.zoom + " %";
      z.addEventListener("click", (e) => { const t = e.target.closest("button"); if (t) post({ type: "zoom", direction: t.dataset.z }); });
      layMenu.appendChild(z);
    }
    sep();
    item("Réinitialiser la disposition", "Taille et place d’origine", false, () => layAct("reset"));
  }
  function closeLayMenu() { layMenu.hidden = true; }
  $("btn-layout").addEventListener("click", () => { if (layMenu.hidden) { renderLayMenu(); layMenu.hidden = false; } else closeLayMenu(); });
  document.addEventListener("mousedown", (e) => { if (!layMenu.hidden && !layMenu.contains(e.target) && !e.target.closest("#btn-layout")) closeLayMenu(); });
  // Loupe : Ctrl + molette, Ctrl + / − / 0 (ignorés par l’application tant que la loupe est coupée dans les réglages)
  document.addEventListener("wheel", (e) => { if (e.ctrlKey) { e.preventDefault(); if (L.loupe) post({ type: "zoom", direction: e.deltaY < 0 ? "in" : "out" }); } }, { passive: false });

  function setBusy(busy) {
    state.busy = busy;
    $("btn-send").hidden = busy;
    $("btn-stop").hidden = !busy;
    $("btn-plus").disabled = busy;
    input.disabled = busy;
    if (busy) closeSlash();
    if (!busy) { input.focus(); setActivity(""); }
  }

  function setActivity(text) {
    $("activity").hidden = !text;
    $("activity-text").textContent = text || "";
  }

  function showNotice(n) {
    const box = $("notice");
    box.className = "notice " + (n.kind === "error" ? "error" : "info");
    box.textContent = n.text;
    if (n.action) {
      const b = document.createElement("button");
      b.textContent = n.action.label;
      b.addEventListener("click", () => post({ type: "action", id: n.action.id }));
      box.appendChild(b);
    }
    box.hidden = false;
  }

  function clearAll() {
    state.live = null;
    chat.textContent = "";
    chat.insertAdjacentHTML("beforeend", '<div class="empty" id="empty"><div class="empty-mascot"><i></i></div><h2>Une question ?</h2><p>Pose-la comme tu veux, ou tape <b>/</b> pour une commande. Avec le <b>+</b>, je regarde ton écran, ton fichier ouvert ou ton dossier.</p><div class="suggestions" id="suggestions"></div></div>');
    renderSuggestions();
    $("notice").hidden = true;
    state.extraFolder = null;
    state.quickOn = true;
    renderCtx();
    setActivity("");
    if (!test.hidden) { stopTimer(); T.run = null; setTestState(null); }
  }

  // ------------------------------------------------------------------ /teste-moi : un test dans le panneau

  const MAX_QUESTIONS = 30;
  // T.all = toutes les questions reçues (indice d'ORIGINE = position) ; T.expected = combien le test en comptera (les lots de 8 arrivent pendant qu'on répond) ; T.moreDone = plus de lot à venir.
  const T = { spec: { minutes: 10, questions: 10, form: "mixed", level: "controle", hints: true, topic: "" }, run: null, timer: 0, all: [], expected: 0, moreDone: true, paused: null };
  const test = $("test");
  const fmt = (n) => (Number.isInteger(n) ? String(n) : n.toFixed(1).replace(".", ","));
  const store = {
    get(k) { try { return window.localStorage.getItem(k); } catch (e) { return null; } },
    set(k, v) { try { window.localStorage.setItem(k, v); } catch (e) { /* stockage indisponible */ } }
  };

  // Le test occupe le haut du panneau (50vh), la conversation et le composer restent dessous dans TOUS les états : réglage, génération, questions, bilan, historique.
  function setTestState(st) {
    ["t-config", "t-gen", "t-run", "t-report", "t-history"].forEach((c) => document.body.classList.remove(c));
    if (!st) test.hidden = true;
    else {
      test.hidden = false;
      test.dataset.state = st;
      document.body.classList.add("t-" + st);
    }
    renderResume();
  }

  function stopTimer() { if (T.timer) { clearInterval(T.timer); T.timer = 0; } }

  /** Ferme le test et remet le panneau comme avant (le brouillon du composer n'a jamais été touché). */
  function closeTest(paused) {
    stopTimer();
    T.run = null;
    T.all = [];
    T.expected = 0;
    T.moreDone = true;
    T.spec.topic = "";
    $("t-topic").value = "";
    setTestState(null);
    post({ type: "testEnd", paused: paused === true });
    input.focus();
  }

  function openTestConfig() {
    closeSlash();
    closePopover();
    setTestState("config");
  }

  // Le test en pause (ou laissé en route) : une carte en haut du panneau tant qu'aucun test n'est ouvert.
  function renderResume() {
    const card = $("resume");
    const p = T.paused;
    card.hidden = !p || !test.hidden;
    if (card.hidden) return;
    $("resume-text").textContent = (p.title || "Test") + (p.subject ? " · " + p.subject : "") + " — " + p.answered + " / " + p.total + " répondue" + (p.answered > 1 ? "s" : "");
  }
  $("resume-go").addEventListener("click", () => post({ type: "testResume" }));
  $("resume-drop").addEventListener("click", () => { T.paused = null; renderResume(); post({ type: "testDiscard" }); });

  // ---- réglage

  /** Le nombre de questions : un des boutons (5, 10, 20, 30) s'il correspond, sinon le champ libre (3 à 30). */
  function setQuestions(n) {
    n = Math.max(3, Math.min(MAX_QUESTIONS, Math.round(n)));
    if (!Number.isFinite(n)) return;
    T.spec.questions = n;
    const seg = document.querySelector('.tseg[data-key="questions"]');
    let hit = false;
    seg.querySelectorAll("button").forEach((b) => { const on = Number(b.dataset.v) === n; b.classList.toggle("on", on); hit = hit || on; });
    const free = $("t-questions-free");
    if (hit) free.value = "";
    else if (document.activeElement !== free) free.value = String(n);
  }

  document.querySelectorAll(".tseg").forEach((seg) => {
    seg.addEventListener("click", (e) => {
      const b = e.target.closest("button");
      if (!b) return;
      const key = seg.dataset.key;
      if (key === "questions") { setQuestions(Number(b.dataset.v)); return; }
      seg.querySelectorAll("button").forEach((x) => x.classList.toggle("on", x === b));
      T.spec[key] = key === "minutes" ? Number(b.dataset.v) : b.dataset.v;
    });
  });
  $("t-questions-free").addEventListener("input", (e) => {
    const n = Number(e.target.value);
    if (!e.target.value || !Number.isFinite(n)) return;
    T.spec.questions = Math.max(3, Math.min(MAX_QUESTIONS, Math.round(n)));
    document.querySelectorAll('.tseg[data-key="questions"] button').forEach((b) => b.classList.toggle("on", Number(b.dataset.v) === T.spec.questions));
  });
  $("t-questions-free").addEventListener("change", (e) => { setQuestions(Number(e.target.value) || T.spec.questions); });
  $("t-topic").addEventListener("input", (e) => { T.spec.topic = e.target.value; });

  // Phiby propose un test (outil « proposer_test ») : le réglage s'ouvre rempli, l'élève vérifie puis lance.
  function applyTestOffer(m) {
    const pick = (key, value, numeric) => {
      const seg = document.querySelector('.tseg[data-key="' + key + '"]');
      const buttons = [...seg.querySelectorAll("button")];
      let best = null;
      if (numeric) {
        if (!Number.isFinite(value)) return;
        best = buttons.reduce((a, b) => (Math.abs(Number(b.dataset.v) - value) < Math.abs(Number(a.dataset.v) - value) ? b : a));
      } else best = buttons.find((b) => b.dataset.v === value);
      if (!best) return;
      buttons.forEach((x) => x.classList.toggle("on", x === best));
      T.spec[key] = numeric ? Number(best.dataset.v) : best.dataset.v;
    };
    T.spec.topic = String(m.topic || "").slice(0, 400);
    $("t-topic").value = T.spec.topic;
    if (m.questions != null && Number.isFinite(Number(m.questions))) setQuestions(Number(m.questions)); // un bouton s'il tombe juste, sinon le champ libre : jamais de valeur arrondie en silence
    if (m.minutes != null) pick("minutes", Number(m.minutes), true);
    const form = { qcm: "qcm", libre: "free", mixte: "mixed" }[m.form];
    if (form) pick("form", form, false);
    if (m.level) pick("level", m.level, false);
    openTestConfig();
  }

  $("t-hints").addEventListener("click", (e) => {
    T.spec.hints = !T.spec.hints;
    e.currentTarget.classList.toggle("on", T.spec.hints);
    e.currentTarget.setAttribute("aria-checked", T.spec.hints ? "true" : "false");
  });
  $("t-cancel").addEventListener("click", () => closeTest());
  $("t-go").addEventListener("click", () => {
    $("t-gen-text").textContent = "Phiby prépare ton test…";
    $("t-gen-cancel").textContent = "Annuler";
    $("t-gen-cancel").dataset.back = "";
    $("t-gen").querySelector(".spin").hidden = false;
    T.all = [];
    T.expected = 0;
    T.moreDone = false;
    T.paused = null;
    setTestState("gen");
    post({ type: "testStart", spec: T.spec, choice: state.choice });
  });
  $("t-gen-cancel").addEventListener("click", (e) => {
    if (e.currentTarget.dataset.back) { setTestState("config"); return; }
    closeTest();
  });
  $("t-quit").addEventListener("click", () => { if (T.run && Object.keys(T.run.done).length > 0) finishTest(); else closeTest(); });
  $("t-pause").addEventListener("click", pauseTest);
  $("t-hint").addEventListener("click", requestHint);

  // ---- le test en cours

  /** `opts` : reprise d'un test en pause (avancement sauvegardé). `map[k]` = l'indice d'ORIGINE de la k-ième question de cette série. */
  function startRun(title, questions, map, opts) {
    opts = opts || {};
    const live = !!opts.live;
    T.run = {
      title, questions: questions.slice(), map: map.slice(), idx: 0, live,
      done: opts.done || {}, givens: opts.givens || {}, streak: opts.streak || 0, best: opts.best || 0, points: opts.points || 0, hints: opts.hints || 0, hintsByQ: opts.hintsByQ || {},
      sure: true, sel: -1, remaining: opts.remaining != null ? opts.remaining : T.spec.minutes * 60, t0: Date.now(), before: opts.elapsed || 0, reported: false, wait: null
    };
    $("t-title").textContent = title;
    $("t-streak").textContent = "×" + T.run.streak + " combo";
    stopTimer();
    $("t-timer").hidden = T.spec.minutes <= 0;
    if (T.spec.minutes > 0) {
      tick();
      T.timer = setInterval(() => { T.run.remaining -= 1; tick(); if (T.run.remaining <= 0) finishTest(true); }, 1000);
    }
    renderDots();
    setTestState("run");
    let first = 0;
    while (first < T.run.questions.length && T.run.done[first]) first += 1;
    if (first >= T.run.questions.length) { if (T.run.questions.length && !totalPending()) { finishTest(); return; } first = Math.max(0, T.run.questions.length - 1); }
    showQuestion(first);
  }

  /** Combien de questions la série comptera au bout (les lots en route comptent), ou seulement celles reçues. */
  const runTotal = () => (T.run.live ? Math.max(T.expected, T.run.questions.length) : T.run.questions.length);
  const totalPending = () => !!T.run && T.run.live && !T.moreDone && T.expected > T.run.questions.length;
  const elapsedSeconds = (run) => Math.round(run.before + (Date.now() - run.t0) / 1000);

  function tick() {
    const s = Math.max(0, T.run.remaining);
    $("t-timer").textContent = String(Math.floor(s / 60)).padStart(2, "0") + ":" + String(s % 60).padStart(2, "0");
  }

  function renderDots() {
    const box = $("t-dots");
    box.textContent = "";
    const total = runTotal();
    for (let i = 0; i < total; i++) {
      const d = document.createElement("span");
      const r = T.run.done[i];
      const loaded = i < T.run.questions.length;
      d.className = r ? (r.ok ? "ok" : "ko") : !loaded ? "todo wait" : i === T.run.idx ? "here" : "todo";
      d.textContent = r ? (r.ok ? "✓" : "✗") : i === T.run.idx ? String(i + 1) : "";
      box.appendChild(d);
    }
  }

  function updateHintButton() {
    const left = TEST_MAX_HINTS - T.run.hints;
    const b = $("t-hint");
    b.hidden = !T.spec.hints;
    $("t-hintnote").hidden = !T.spec.hints;
    b.textContent = "Indice · " + left + " restant" + (left > 1 ? "s" : "");
    b.disabled = left <= 0 || !!T.run.done[T.run.idx];
  }
  const TEST_MAX_HINTS = 3;

  function requestHint() {
    const run = T.run;
    if (!run || !T.spec.hints || run.hints >= TEST_MAX_HINTS || run.done[run.idx] || state.busy) return;
    run.hints += 1;
    const orig = run.map[run.idx];
    run.hintsByQ[run.idx] = (run.hintsByQ[run.idx] || 0) + 1;
    addUser("/indice");
    post({ type: "testHint", index: orig, number: run.hints });
    updateHintButton();
  }

  function sureRow() {
    const row = document.createElement("div");
    row.className = "tsure";
    row.innerHTML = '<button type="button" class="on">Je suis sûr·e</button><button type="button">Pas sûr·e</button>';
    const [yes, no] = row.querySelectorAll("button");
    const set = (v) => { T.run.sure = v; yes.classList.toggle("on", v); no.classList.toggle("on", !v); };
    yes.addEventListener("click", () => set(true));
    no.addEventListener("click", () => set(false));
    const note = document.createElement("div");
    note.className = "tmuted";
    note.textContent = "« Pas sûr·e » : une erreur coûte moins, une réussite rapporte moins.";
    const frag = document.createDocumentFragment();
    frag.append(row, note);
    return frag;
  }

  /**
   * Le schéma électrique d'une question (champ facultatif `circuit` : {nodes, edges, measure?}) est dessiné au-dessus de l'énoncé avec la copie navigateur de circuit.js du site.
   * Le dessin seulement : la valeur d'une question numérique est calculée côté application, jamais ici. Un schéma que le module refuse n'affiche rien.
   */
  function renderCircuit(q) {
    const box = $("t-circuit");
    box.hidden = true;
    box.textContent = "";
    const C = window.NemoCircuit;
    if (!q.circuit || !C) return;
    try {
      const measure = q.circuit.measure;
      // Le module valide aussi des « questions » : on lui en donne une de convenance (la mesure numérote le dipôle mesuré « 1 »).
      const items = measure ? [{ kind: "numeric", measure }] : [{ kind: "qcm", prompt: "-", choices: ["a", "b"], answerIndex: 0 }];
      const data = { nodes: q.circuit.nodes, edges: q.circuit.edges, items };
      if (C.circuitProblem(data) !== null) return;
      box.innerHTML = C.renderCircuitSvg(data) + C.renderCircuitLegend(data);
      box.hidden = false;
    } catch (e) { /* schéma illisible : l'énoncé reste affiché seul */ }
  }

  function showQuestion(i) {
    const run = T.run;
    run.idx = i;
    run.sure = true;
    run.sel = -1;
    run.wait = null;
    const q = run.questions[i];
    post({ type: "testFocus", index: run.map[i] });
    $("t-qcap").textContent = "Énoncé · question " + (i + 1) + " sur " + runTotal();
    renderCircuit(q);
    $("t-prompt").innerHTML = renderMarkdown(q.prompt);
    const data = $("t-data");
    data.hidden = !q.data || q.data.length === 0;
    $("t-data-b").textContent = "";
    (q.data || []).forEach((d) => { const s = document.createElement("span"); s.innerHTML = renderInline(d); $("t-data-b").appendChild(s); });
    const box = $("t-answer");
    box.textContent = "";
    const cap = document.createElement("div");
    cap.className = "tcap";
    cap.textContent = q.kind === "qcm" ? "Ta réponse · un choix (touches 1 à " + Math.min(q.choices.length, 6) + ", Entrée pour valider)" : q.kind === "numeric" ? "Ta réponse · valeur et unité" : "Ta réponse · rédige";
    box.appendChild(cap);
    const valid = document.createElement("button");
    valid.type = "button";
    valid.className = "tvalid";
    valid.textContent = "Valider";
    valid.disabled = true;
    let read = () => null;
    let given = () => "";
    if (q.kind === "qcm") {
      q.choices.forEach((c, k) => {
        const b = document.createElement("button");
        b.type = "button";
        b.className = "opt-q";
        b.innerHTML = "<b>" + String.fromCharCode(65 + k) + "</b><span>" + renderInline(c) + "</span>";
        b.setAttribute("role", "radio");
        b.setAttribute("aria-checked", "false");
        b.setAttribute("aria-keyshortcuts", String(k + 1));
        b.title = "Touche " + (k + 1);
        b.addEventListener("click", () => {
          run.sel = k;
          box.querySelectorAll(".opt-q").forEach((x, n) => { x.classList.toggle("on", n === k); x.setAttribute("aria-checked", n === k ? "true" : "false"); });
          valid.disabled = false;
        });
        box.appendChild(b);
      });
      read = () => ({ choice: run.sel });
      given = () => (run.sel >= 0 ? q.choices[run.sel] : "");
    } else if (q.kind === "numeric") {
      const row = document.createElement("div");
      row.className = "tfield";
      const field = document.createElement("input");
      field.type = "text";
      field.inputMode = "decimal";
      field.autocomplete = "off";
      field.setAttribute("aria-label", "Valeur");
      field.placeholder = "0";
      row.appendChild(field);
      let unit = null;
      if (q.unitChoices && q.unitChoices.length) {
        unit = document.createElement("select");
        unit.setAttribute("aria-label", "Unité");
        q.unitChoices.forEach((u) => { const o = document.createElement("option"); o.value = u; o.textContent = u; unit.appendChild(o); });
        unit.insertBefore(Object.assign(document.createElement("option"), { value: "", textContent: "unité…" }), unit.firstChild);
        unit.selectedIndex = 0;
        row.appendChild(unit);
      } else if (q.unit) {
        const u = document.createElement("span");
        u.className = "tmuted";
        u.style.alignSelf = "center";
        u.textContent = q.unit;
        row.appendChild(u);
      }
      box.appendChild(row);
      const ready = () => { valid.disabled = !field.value.trim() || (unit && !unit.value); };
      field.addEventListener("input", ready);
      if (unit) unit.addEventListener("change", ready);
      field.addEventListener("keydown", (e) => { if (e.key === "Enter" && !valid.disabled) { e.preventDefault(); valid.click(); } });
      read = () => ({ value: field.value, unit: unit ? unit.value : "" });
      given = () => (field.value.trim() + (unit && unit.value ? " " + unit.value : (q.unit ? " " + q.unit : ""))).trim();
      setTimeout(() => field.focus(), 60);
    } else {
      const area = document.createElement("textarea");
      area.setAttribute("aria-label", "Ta réponse");
      area.placeholder = "En une ou deux phrases…";
      area.addEventListener("input", () => { valid.disabled = !area.value.trim(); });
      box.appendChild(area);
      read = () => ({ text: area.value });
      given = () => area.value.trim();
      setTimeout(() => area.focus(), 60);
    }
    box.appendChild(sureRow());
    valid.addEventListener("click", () => {
      const answer = read();
      run.givens[i] = given();
      valid.disabled = true;
      valid.textContent = q.kind === "open" ? "Phiby corrige…" : "…";
      box.querySelectorAll("input, select, textarea, .opt-q, .tsure button").forEach((x) => { x.disabled = true; });
      post(Object.assign({ type: "testAnswer", index: run.map[i] }, answer));
    });
    box.appendChild(valid);
    renderDots();
    updateHintButton();
  }

  function onTestResult(m) {
    const run = T.run;
    if (!run) return;
    const k = run.map.indexOf(m.index);
    if (k < 0 || run.done[k]) return;
    const sure = run.sure;
    const penalty = (run.hintsByQ[k] || 0) * 0.5;
    const points = m.ok ? Math.max(0, (sure ? 1 : 0.5) - penalty) : sure ? -0.5 : 0;
    run.done[k] = { ok: m.ok, points, correct: m.correct, comment: m.comment, given: run.givens[k] || "" };
    run.points += points;
    run.streak = m.ok ? run.streak + 1 : 0;
    run.best = Math.max(run.best, run.streak);
    const pill = $("t-streak");
    pill.textContent = "×" + run.streak + " combo";
    pill.classList.remove("bump"); void pill.offsetWidth; if (m.ok) pill.classList.add("bump");
    if (m.ok) { const mascot = $("mascot"); mascot.classList.remove("hop"); void mascot.offsetWidth; mascot.classList.add("hop"); }
    renderDots();
    updateHintButton();
    const box = $("t-answer");
    const q = run.questions[k];
    if (q.kind === "qcm") {
      box.querySelectorAll(".opt-q").forEach((b, n) => {
        const good = q.choices[n] === m.correct;
        b.classList.toggle("good", good);
        b.classList.toggle("bad", !good && b.classList.contains("on"));
        b.classList.remove("on");
      });
    }
    box.querySelectorAll(".tvalid, .tsure, .tmuted").forEach((x) => x.remove());
    const fb = document.createElement("div");
    fb.className = "tfb " + (m.ok ? "ok" : "ko");
    fb.innerHTML = "<b>" + (m.ok ? "Bonne réponse" : "Pas tout à fait") + "</b>" + (m.ok ? "" : "Réponse attendue : " + renderInline(m.correct) + ". ") + renderInline(m.comment || "");
    if (!m.ok) {
      // « Revoir le cours » : le prof reprend la notion dans la conversation (la question est corrigée, il peut tout expliquer).
      const course = document.createElement("button");
      course.type = "button";
      course.className = "tlink tcourse";
      course.textContent = "Revoir le cours";
      course.addEventListener("click", () => send("Je me suis trompé à la question " + (k + 1) + " de mon test : « " + q.prompt + " ». Reprends le cours correspondant (cherche-le dans mes cours si tu peux) et explique-moi la notion en quelques lignes.", "/cours · question " + (k + 1)));
      fb.appendChild(course);
    }
    box.appendChild(fb);
    const next = document.createElement("button");
    next.type = "button";
    next.className = "tvalid";
    const advance = () => { if (k + 1 < run.questions.length) showQuestion(k + 1); else finishTest(); };
    if (k + 1 < run.questions.length) next.textContent = "Question suivante";
    else if (totalPending()) {
      // La suite du test est encore en fabrication (lots de 8) : le bouton s'allume dès qu'elle arrive.
      next.textContent = "Phiby prépare la suite…";
      next.disabled = true;
      run.wait = { k, next };
      post({ type: "testNeedMore" }); // l'élève attend : la suite est fabriquée tout de suite, sans attendre la moitié du lot
    } else next.textContent = "Voir le bilan";
    next.addEventListener("click", advance);
    box.appendChild(next);
    if (!next.disabled) setTimeout(() => next.focus(), 60);
    saveProgress();
  }

  // ---- pause / reprise : l'avancement part côté application (fichier), qui garde aussi les réponses attendues

  function progressOf(run) {
    const answered = Object.keys(run.done).length;
    return {
      answered,
      progress: {
        live: run.live, map: run.map, idx: run.idx, done: run.done, givens: run.givens, streak: run.streak, best: run.best, points: run.points, hints: run.hints, hintsByQ: run.hintsByQ,
        remaining: run.remaining, elapsed: elapsedSeconds(run), spec: T.spec
      }
    };
  }

  const subjectOfTest = () => state.choice.subject || (T.spec.topic || "").split(/[,;\n]/)[0].trim().slice(0, 60);

  function saveProgress() {
    const run = T.run;
    if (!run || run.reported) return;
    const p = progressOf(run);
    post({ type: "testSave", title: run.title, subject: subjectOfTest(), progress: p.progress, answered: p.answered });
  }

  function pauseTest() {
    if (!T.run) return;
    const run = T.run;
    // Une question non validée n'est pas perdue : on s'y arrêtera à la reprise.
    saveProgress();
    T.paused = { title: run.title, subject: subjectOfTest(), total: runTotal(), answered: Object.keys(run.done).length };
    closeTest(true);
  }

  function resumeRun(m) {
    const p = m.progress || {};
    const all = m.questions || [];
    Object.assign(T.spec, p.spec || {});
    T.all = all.slice();
    T.moreDone = true;
    T.expected = all.length;
    const live = p.live !== false;
    const map = live || !Array.isArray(p.map) ? all.map((_, i) => i) : p.map.filter((i) => i >= 0 && i < all.length);
    if (!map.length) return;
    T.paused = null;
    startRun(m.title || "Test", map.map((i) => all[i]), map, {
      live, done: p.done, givens: p.givens, streak: p.streak, best: p.best, points: p.points, hints: p.hints, hintsByQ: p.hintsByQ, remaining: p.remaining, elapsed: p.elapsed
    });
  }

  /** Un lot de questions de plus (génération par lots) : elles rejoignent le test en cours sans interrompre l'élève. */
  function onTestMore(m) {
    const qs = m.questions || [];
    qs.forEach((q) => T.all.push(q));
    if (m.done) T.moreDone = true;
    if (m.error && T.run) showNotice({ kind: "info", text: m.error });
    const run = T.run;
    if (!run || !run.live) return;
    qs.forEach((q) => { run.questions.push(q); run.map.push(run.map.length); });
    if (m.done) T.expected = T.all.length;
    renderDots();
    if (run.wait) {
      const { k, next } = run.wait;
      if (k + 1 < run.questions.length) { next.disabled = false; next.textContent = "Question suivante"; next.focus(); run.wait = null; }
      else if (T.moreDone) { next.disabled = false; next.textContent = "Voir le bilan"; run.wait = null; }
    }
    $("t-qcap").textContent = $("t-qcap").textContent.replace(/ sur \d+$/, " sur " + runTotal());
  }

  // ---- le bilan

  function finishTest(timeUp) {
    const run = T.run;
    if (!run) return;
    stopTimer();
    const okCount = run.questions.filter((_, k) => run.done[k] && run.done[k].ok).length;
    const record = Number(store.get("phiby-test-best") || 0);
    const newRecord = run.best > record;
    if (newRecord) store.set("phiby-test-best", String(run.best));
    if (!run.reported) {
      run.reported = true;
      run.final = elapsedSeconds(run);
      post({
        type: "testFinish", title: run.title, subject: subjectOfTest(), seconds: run.final, points: Math.max(0, run.points), hints: run.hints, best: run.best, timeUp: timeUp === true,
        items: run.questions.map((_, k) => { const r = run.done[k]; return { index: run.map[k], answered: !!r, ok: !!(r && r.ok), given: r ? r.given || "" : "", correct: r ? r.correct || "" : "", comment: r ? r.comment || "" : "" }; })
      });
    }
    const box = $("t-report");
    box.textContent = "";
    const scores = document.createElement("div");
    scores.className = "tscores";
    scores.innerHTML =
      '<div class="tscore main"><b>' + okCount + " / " + run.questions.length + "</b><span>bonnes réponses</span></div>" +
      '<div class="tscore' + (newRecord ? " record" : "") + '"><b>×' + run.best + "</b><span>" + (newRecord ? "nouveau record ★" : "meilleur combo · record " + record) + "</span></div>" +
      '<div class="tscore"><b>' + fmt(Math.max(0, run.points)) + "</b><span>points · " + run.hints + " indice" + (run.hints > 1 ? "s" : "") + "</span></div>";
    box.appendChild(scores);
    if (timeUp === true) {
      const note = document.createElement("div");
      note.className = "tmuted";
      note.textContent = "Temps écoulé : les questions sans réponse comptent comme fausses.";
      box.appendChild(note);
    }
    const cap = document.createElement("div");
    cap.className = "tlabel";
    cap.textContent = "Question par question";
    box.appendChild(cap);
    const missed = [];
    run.questions.forEach((q, k) => {
      const r = run.done[k];
      if (!r || !r.ok) missed.push(k);
      const row = document.createElement("div");
      row.className = "trow " + (r && r.ok ? "ok" : "ko");
      row.style.animationDelay = (k * 40) + "ms";
      const note = !r ? "pas répondu" : r.ok ? "" : "attendu : " + r.correct + (r.comment ? " — " + r.comment : "");
      row.innerHTML = "<i>" + (r && r.ok ? "✓" : "✗") + "</i><div><span>" + (k + 1) + " · " + renderInline(q.prompt) + "</span>" + (note ? "<small>" + renderInline(note) + "</small>" : "") + "</div>";
      box.appendChild(row);
    });
    const exportRow = document.createElement("div");
    exportRow.className = "texport";
    exportRow.hidden = true;
    [["json", "JSON"], ["csv", "CSV"], ["md", "Markdown"], ["pdf", "PDF"], ["errors", "Fiche d'erreurs"]].forEach(([format, label]) => {
      const b = document.createElement("button");
      b.type = "button";
      b.textContent = label;
      if (format === "errors" && !missed.length) b.disabled = true;
      b.addEventListener("click", () => { post({ type: "testExport", format }); exportRow.hidden = true; });
      exportRow.appendChild(b);
    });
    const foot = document.createElement("div");
    foot.className = "tfoot";
    if (missed.length) {
      const again = document.createElement("button");
      again.type = "button";
      again.className = "tgo alt";
      again.textContent = "Refaire les " + (missed.length > 1 ? missed.length + " ratées" : "ratée");
      again.addEventListener("click", () => startRun(run.title, missed.map((k) => run.questions[k]), missed.map((k) => run.map[k]), { live: false }));
      foot.appendChild(again);
    }
    const tools = document.createElement("div");
    tools.className = "ttools";
    const exp = document.createElement("button");
    exp.type = "button";
    exp.className = "tgo alt";
    exp.textContent = "Exporter";
    exp.addEventListener("click", () => { exportRow.hidden = !exportRow.hidden; });
    const hist = document.createElement("button");
    hist.type = "button";
    hist.className = "tgo alt";
    hist.textContent = "Historique";
    hist.addEventListener("click", openHistory);
    tools.append(exp, hist);
    const close = document.createElement("button");
    close.type = "button";
    close.className = "tgo";
    close.textContent = "Terminer";
    close.addEventListener("click", () => closeTest());
    box.append(exportRow, tools, foot);
    foot.appendChild(close);
    setTestState("report");
    test.scrollTop = 0;
  }

  // ---- l'historique : score par matière (mini-barres) puis les derniers tests

  function openHistory() {
    const box = $("t-history-body");
    box.textContent = "Chargement…";
    T.historyBack = test.dataset.state === "report" ? "report" : "config";
    setTestState("history");
    post({ type: "testHistory" });
  }
  $("t-history-btn").addEventListener("click", openHistory);
  $("t-history-back").addEventListener("click", () => setTestState(T.historyBack === "report" && T.run ? "report" : "config"));

  function renderHistory(m) {
    const box = $("t-history-body");
    box.textContent = "";
    const subjects = m.subjects || [];
    const records = m.records || [];
    if (!records.length) {
      const p = document.createElement("p");
      p.className = "tmuted";
      p.textContent = "Aucun test terminé pour l'instant : tes scores apparaîtront ici.";
      box.appendChild(p);
      return;
    }
    const cap = document.createElement("div");
    cap.className = "tlabel";
    cap.textContent = "Score moyen par matière";
    box.appendChild(cap);
    subjects.forEach((s) => {
      const row = document.createElement("div");
      row.className = "hrow";
      row.innerHTML = '<span class="hname">' + esc(s.subject) + '</span><span class="hbar"><i style="width:' + Math.max(3, s.percent) + '%;background:' + subjectColor(s.subject) + '"></i></span><span class="hval">' + s.percent + " %<small>" + s.tests + " test" + (s.tests > 1 ? "s" : "") + "</small></span>";
      row.title = "Meilleur : " + s.best + " % · dernier : " + s.last + " %";
      box.appendChild(row);
    });
    const cap2 = document.createElement("div");
    cap2.className = "tlabel";
    cap2.textContent = "Derniers tests";
    box.appendChild(cap2);
    records.forEach((r) => {
      const row = document.createElement("div");
      row.className = "trow " + (r.percent >= 50 ? "ok" : "ko");
      const when = new Date(r.date).toLocaleDateString("fr-FR", { day: "numeric", month: "short" });
      const mins = r.seconds > 0 ? Math.max(1, Math.round(r.seconds / 60)) + " min" : "";
      row.innerHTML = "<i>" + r.percent + "</i><div><span>" + esc(r.subject + " · " + r.title) + "</span><small>" + esc(when + " · " + r.correct + " / " + r.questions + (mins ? " · " + mins : "") + (r.errors ? " · " + r.errors + " erreur" + (r.errors > 1 ? "s" : "") : "")) + "</small></div>";
      box.appendChild(row);
    });
  }

  // ------------------------------------------------------------------ Messages de l'application

  function init(m) {
    document.documentElement.classList.toggle("dark", m.theme === "dark");
    document.documentElement.classList.toggle("calm", !!m.calm);
    // Accent de l'interface unique (envoyé par l'app) : seulement une couleur « #RRGGBB », jamais autre chose dans le style.
    if (/^#[0-9A-Fa-f]{6}$/.test(m.accent || "")) document.documentElement.style.setProperty("--accent", m.accent);
    if (/^#[0-9A-Fa-f]{6}$/.test(m.onAccent || "")) document.documentElement.style.setProperty("--on-accent", m.onAccent);
    state.subjects = m.subjects || [];
    state.hotkey = m.hotkey || "";
    $("hint").textContent = "Entrée : envoyer" + (state.hotkey ? " · " + state.hotkey + " : cacher" : "");
    applyProviders(m.providers, m.choice);
    renderSuggestions();
    post({ type: "choice", choice: state.choice });
  }

  function applyProviders(list, choice) {
    state.providers = list || [];
    if (choice) state.choice = Object.assign({}, state.choice, choice, { permissions: Object.assign({}, state.choice.permissions, choice.permissions || {}) });
    if (!state.providers.some((p) => p.id === state.choice.provider) && state.providers[0]) state.choice.provider = state.providers[0].id;
    const p = currentProvider();
    if (p && !p.accounts.some((a) => a.id === state.choice.account)) state.choice.account = (p.accounts[0] || {}).id || "";
    renderAll();
  }

  function handleMessage(m) {
      switch (m && m.type) {
        case "init": init(m); break;
        case "providers": applyProviders(m.providers, null); break;
        case "test": {
          if (m.state === "failed") {
            $("t-gen-text").textContent = m.message || "Le test n'a pas pu être fabriqué.";
            $("t-gen").querySelector(".spin").hidden = true;
            $("t-gen-cancel").textContent = "Retour au réglage";
            $("t-gen-cancel").dataset.back = "1";
            setTestState("gen");
          }
          break;
        }
        case "testQuestions": {
          const qs = m.questions || [];
          if (test.dataset.state === "gen" && qs.length) {
            T.all = qs.slice();
            T.expected = Math.max(Number(m.total) || 0, qs.length);
            T.moreDone = T.expected <= qs.length;
            startRun(m.title || "Test", qs, qs.map((_, i) => i), { live: true });
          }
          break;
        }
        case "testMore": onTestMore(m); break;
        case "testPaused": T.paused = m.paused || null; renderResume(); break;
        case "testResume": resumeRun(m); break;
        case "testHistory": renderHistory(m); break;
        case "testResult": onTestResult(m); break;
        case "openDoc": {
          state.openDoc = m.name ? { name: m.name, app: m.app || "" } : null;
          // Un fichier qui n'est plus ouvert ne reste pas autorisé.
          if (!state.openDoc && state.choice.permissions.openFile) { state.choice.permissions.openFile = false; emitChoice(); } else renderCtx();
          break;
        }
        case "prefill": {
          if (m.send) { if (!state.busy) send(m.text); }
          else { input.value = m.text || ""; grow(); input.focus(); }
          break;
        }
        case "testConfig": applyTestOffer(m); break;
        case "suggestions": {
          state.quickOn = !!m.visible;
          if (!state.quickOn) clearQuick();
          else if (!state.live && chat.lastElementChild && chat.lastElementChild.classList.contains("msg") && chat.lastElementChild.classList.contains("bot")) renderQuick();
          break;
        }
        case "step": addStep(m); break;
        case "stepDetail": stepDetail(m); break;
        case "stepDone": stepDone(m); break;
        case "working": setWorking(m.kind); break;
        case "slide": slideStart(m.width, m.side); break;
        case "appearance": applyAppearance(m); break;
        case "slideDone": slideEnd(); break;
        case "approve": showApproval(m); break;
        case "approveDone": { const card = document.getElementById("ap-" + m.id); if (card) card.remove(); break; }
        case "extraFolder": state.extraFolder = m.name || null; renderCtx(); break;
        case "assistantStart": beginBot(); break;
        case "delta": appendDelta(m.text || ""); break;
        case "assistantEnd": endBot(); break;
        case "activity": setActivity(m.text); break;
        case "busy": setBusy(!!m.value); break;
        case "notice": showNotice(m); break;
        case "hideNotice": $("notice").hidden = true; break;
        case "clear": clearAll(); break;
        case "focus": input.focus(); closePopover(); closeSlash(); break;
        case "mascot": { const el = $("mascot"); el.classList.remove("hop"); void el.offsetWidth; el.classList.add("hop"); break; }
      }
  }
  if (host) host.addEventListener("message", (e) => handleMessage(e.data));

  window.__phibyDebug = { addUser, state, handle: handleMessage, click: (id) => $(id).click(), setSubject: (s) => { state.choice.subject = s; renderChoice(); }, runCommand: (name, args) => runCommand(COMMANDS.find((c) => c.name === name), args || "") }; // aperçu de développement (UiPreview)
  renderSuggestions();
  post({ type: "ready" });
})();
