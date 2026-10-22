/* Phiby — la page du panneau. Elle ne connaît rien du réseau ni du disque : tout passe par des messages JSON avec l'application (WebView2).
 *
 * App -> page : init, providers, user?, assistantStart, delta, assistantEnd, activity, busy, notice, clear, focus, mascot
 * Page -> app : ready, send, force, stop, new, hide, choice, action, copy, link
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
    choice: { provider: "", account: "", model: "", effort: "auto", subject: "", permissions: { screen: false, folder: false, clipboard: false, courses: true } },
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

  // ------------------------------------------------------------------ Choix

  function currentProvider() { return state.providers.find((p) => p.id === state.choice.provider) || state.providers[0]; }

  function emitChoice() {
    updateSubtitle();
    renderSummary();
    post({ type: "choice", choice: state.choice });
  }

  function updateSubtitle() {
    const p = currentProvider();
    if (!p) return;
    const effort = (EFFORTS.find((e) => e[0] === state.choice.effort) || EFFORTS[0])[1].toLowerCase();
    const acc = p.accounts.length > 1 ? " · " + ((p.accounts.find((a) => a.id === state.choice.account) || p.accounts[0] || {}).label || "") : "";
    $("subtitle").textContent = p.short + acc + " · " + (state.choice.model || "—") + " · " + effort;
  }

  function renderProviders() {
    const box = $("providers");
    box.textContent = "";
    state.providers.forEach((p) => {
      const b = document.createElement("button");
      b.className = "pill" + (p.id === state.choice.provider ? " on" : "") + (p.ready ? "" : " off");
      b.title = p.ready ? p.label : p.label + " — pas connecté";
      b.innerHTML = '<span class="dot ' + (p.ready ? "ok" : "") + '"></span>' + esc(p.short);
      b.addEventListener("click", () => {
        state.choice.provider = p.id;
        const def = p.defaults || {};
        state.choice.model = def.model || (p.models[0] && p.models[0].id) || "";
        state.choice.effort = p.efforts.includes(def.effort) ? def.effort : p.efforts[0];
        state.choice.account = (p.accounts[0] || {}).id || "";
        renderAll();
        b.classList.add("pop");
        $("mascot").classList.remove("hop"); void $("mascot").offsetWidth; $("mascot").classList.add("hop");
        emitChoice();
      });
      box.appendChild(b);
    });
  }

  function renderAccounts() {
    const p = currentProvider();
    const row = $("row-accounts");
    const list = p ? p.accounts : [];
    row.hidden = list.length < 2;
    const box = $("accounts");
    box.textContent = "";
    list.forEach((a) => {
      const b = document.createElement("button");
      b.className = "pill" + (a.id === state.choice.account ? " on" : "") + (a.ready ? "" : " off");
      b.innerHTML = '<span class="dot ' + (a.ready ? "ok" : "") + '"></span>' + esc(a.label);
      b.addEventListener("click", () => { state.choice.account = a.id; renderAccounts(); emitChoice(); });
      box.appendChild(b);
    });
  }

  /** Les niveaux d'effort que le modèle choisi accepte (la liste du fournisseur les donne) ; tous les niveaux du fournisseur si on ne sait pas. */
  function allowedEfforts() {
    const p = currentProvider();
    const base = p ? p.efforts : ["auto"];
    const model = p && p.models.find((m) => m.id === state.choice.model);
    if (!model || !model.efforts || !model.efforts.length) return base;
    return base.filter((e) => e === "auto" || model.efforts.includes(e));
  }

  function renderEffort() {
    const p = currentProvider();
    const allowed = allowedEfforts();
    if (!allowed.includes(state.choice.effort)) state.choice.effort = allowed.includes("medium") ? "medium" : allowed[0];
    const box = $("effort");
    box.textContent = "";
    const at = Math.max(0, EFFORTS.findIndex((e) => e[0] === state.choice.effort));
    EFFORTS.forEach(([value, label], i) => {
      const b = document.createElement("button");
      b.textContent = label;
      b.disabled = !allowed.includes(value);
      b.style.opacity = b.disabled ? ".35" : "1";
      b.className = (value === state.choice.effort ? "on" : i < at ? "fill" : "");
      b.setAttribute("role", "radio");
      b.setAttribute("aria-checked", value === state.choice.effort ? "true" : "false");
      b.addEventListener("click", () => { if (b.disabled) return; state.choice.effort = value; renderEffort(); emitChoice(); });
      box.appendChild(b);
    });
  }

  function renderPerms() {
    const box = $("perms");
    box.textContent = "";
    PERMS.forEach(([key, label, hint, icon]) => {
      const on = !!state.choice.permissions[key];
      const b = document.createElement("button");
      b.className = "perm" + (on ? " on" : "");
      b.setAttribute("aria-pressed", on ? "true" : "false");
      b.innerHTML = '<svg viewBox="0 0 24 24">' + icon + '</svg><span class="t">' + esc(label) + "<small>" + esc(hint) + '</small></span><span class="check"><svg viewBox="0 0 24 24"><path d="M5 12l5 5 9-10"/></svg></span>';
      b.addEventListener("click", () => { state.choice.permissions[key] = !on; renderPerms(); emitChoice(); });
      box.appendChild(b);
    });
  }

  function renderMenuLabels() {
    $("model-label").textContent = state.choice.model || "—";
    $("subject-label").textContent = state.choice.subject || "Auto";
  }

  function setOpen(open) {
    $("pickers").classList.toggle("open", open);
    $("summary").setAttribute("aria-expanded", open ? "true" : "false");
  }

  /** La ligne repliée : fournisseur, modèle, effort et les quatre autorisations en petit (allumées = actives). */
  function renderSummary() {
    const p = currentProvider();
    if (!p) return;
    const effort = (EFFORTS.find((e) => e[0] === state.choice.effort) || EFFORTS[0])[1];
    const icons = PERMS.map(([key, label, , icon]) => '<span class="ico' + (state.choice.permissions[key] ? " on" : "") + '" title="' + esc(label) + '"><svg viewBox="0 0 24 24">' + icon + "</svg></span>").join("");
    $("summary").innerHTML = '<span class="chip rose">' + esc(p.short) + '</span><span class="chip mono">' + esc(state.choice.model || "—") + '</span><span class="chip">' + esc(effort) + "</span>" + icons +
      '<span class="more"><svg viewBox="0 0 24 24"><path d="M6 9l6 6 6-6"/></svg></span>';
  }

  function renderAll() {
    renderProviders(); renderAccounts(); renderEffort(); renderPerms(); renderMenuLabels(); updateSubtitle(); renderSummary();
  }

  // ------------------------------------------------------------------ Popovers

  const pop = $("popover");
  function closePopover() { pop.hidden = true; pop.textContent = ""; }
  function openPopover(anchor, build) {
    pop.textContent = "";
    build(pop);
    pop.hidden = false;
    const r = anchor.getBoundingClientRect();
    pop.style.minWidth = Math.max(220, r.width) + "px";
    const w = pop.offsetWidth;
    pop.style.left = Math.max(8, Math.min(window.innerWidth - w - 8, r.left)) + "px";
    const below = r.bottom + 6;
    pop.style.top = below + "px";
    if (below + pop.offsetHeight > window.innerHeight - 8) pop.style.top = Math.max(8, r.top - pop.offsetHeight - 6) + "px";
  }
  document.addEventListener("mousedown", (e) => { if (!pop.hidden && !pop.contains(e.target) && !e.target.closest(".menu-btn")) closePopover(); });
  document.addEventListener("keydown", (e) => {
    if (e.key === "Escape") { if (!pop.hidden) closePopover(); else post({ type: "hide" }); }
  });

  $("model-btn").addEventListener("click", (e) => {
    if (!pop.hidden) { closePopover(); return; }
    const p = currentProvider();
    openPopover(e.currentTarget, (root) => {
      root.insertAdjacentHTML("beforeend", "<h4>Modèle · " + esc(p.short) + (p.fresh ? " · liste à jour" : " · liste de secours") + "</h4>");
      p.models.forEach((m) => {
        const b = document.createElement("button");
        b.className = "opt" + (m.id === state.choice.model ? " on" : "");
        b.innerHTML = "<span>" + esc(m.label) + '</span><span class="id">' + esc(m.id) + "</span>";
        b.addEventListener("click", () => { state.choice.model = m.id; renderMenuLabels(); renderEffort(); emitChoice(); closePopover(); });
        root.appendChild(b);
      });
      const free = document.createElement("div");
      free.className = "free";
      free.innerHTML = '<input placeholder="Autre modèle (identifiant)" spellcheck="false"><button class="go" type="button">OK</button>';
      const input = free.querySelector("input");
      const apply = () => { const v = input.value.trim(); if (!v) return; state.choice.model = v; renderMenuLabels(); renderEffort(); emitChoice(); closePopover(); };
      free.querySelector("button").addEventListener("click", apply);
      input.addEventListener("keydown", (ev) => { if (ev.key === "Enter") { ev.preventDefault(); apply(); } });
      root.appendChild(free);
    });
  });

  $("subject-btn").addEventListener("click", (e) => {
    if (!pop.hidden) { closePopover(); return; }
    openPopover(e.currentTarget, (root) => {
      root.insertAdjacentHTML("beforeend", "<h4>Quel prof ?</h4>");
      const chips = document.createElement("div");
      chips.className = "chips";
      [""].concat(state.subjects).forEach((s) => {
        const b = document.createElement("button");
        b.className = "pill" + (s === state.choice.subject ? " on" : "");
        b.textContent = s || "Auto";
        b.addEventListener("click", () => { state.choice.subject = s; renderMenuLabels(); emitChoice(); closePopover(); });
        chips.appendChild(b);
      });
      root.appendChild(chips);
    });
  });

  // ------------------------------------------------------------------ Conversation

  const chat = $("chat");
  const nearBottom = () => chat.scrollHeight - chat.scrollTop - chat.clientHeight < 90;
  const toBottom = () => { chat.scrollTop = chat.scrollHeight; };

  function hideEmpty() { const e = $("empty"); if (e) e.remove(); }

  function addUser(text) {
    hideEmpty();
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
    const m = document.createElement("div");
    m.className = "msg bot";
    const b = document.createElement("div");
    b.className = "bubble live";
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
      }
    }
    if (stick) toBottom();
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

  // ------------------------------------------------------------------ Saisie

  const input = $("input");
  function grow() { input.style.height = "auto"; input.style.height = Math.min(150, input.scrollHeight) + "px"; }
  input.addEventListener("input", grow);
  input.addEventListener("keydown", (e) => {
    if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); send(); }
  });
  function send(textOverride) {
    const text = (textOverride != null ? textOverride : input.value).trim();
    if (!text || state.busy) return;
    addUser(text);
    input.value = "";
    grow();
    setOpen(false); // la conversation prend la place : les choix se replient en une ligne
    post({ type: "send", text, choice: state.choice });
  }
  $("btn-send").addEventListener("click", () => send());
  $("btn-force").addEventListener("click", () => {
    if (state.busy) return;
    addUser("Je force : donne-moi la réponse.");
    post({ type: "force", choice: state.choice });
  });
  $("btn-stop").addEventListener("click", () => post({ type: "stop" }));
  $("btn-new").addEventListener("click", () => { post({ type: "new" }); setOpen(true); });
  $("summary").addEventListener("click", () => setOpen(true));
  $("fold").addEventListener("click", () => setOpen(false));
  $("btn-hide").addEventListener("click", () => post({ type: "hide" }));

  function renderSuggestions() {
    const box = $("suggestions");
    if (!box) return;
    box.textContent = "";
    SUGGESTIONS.forEach((s, i) => {
      const b = document.createElement("button");
      b.textContent = s;
      b.addEventListener("click", () => {
        if (i === 0 && !state.choice.permissions.screen) { state.choice.permissions.screen = true; renderPerms(); emitChoice(); }
        send(s);
      });
      box.appendChild(b);
    });
  }

  function setBusy(busy) {
    state.busy = busy;
    $("btn-send").hidden = busy;
    $("btn-stop").hidden = !busy;
    $("btn-force").disabled = busy;
    input.disabled = busy;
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
    chat.insertAdjacentHTML("beforeend", '<div class="empty" id="empty"><div class="empty-mascot"><i></i></div><h2>Une question ?</h2><p>Pose-la comme tu veux. Si tu m\'y autorises, je regarde ton écran, ton cours ou ce que tu as copié.</p><div class="suggestions" id="suggestions"></div></div>');
    renderSuggestions();
    $("notice").hidden = true;
    setActivity("");
  }

  // ------------------------------------------------------------------ Messages de l'application

  function init(m) {
    document.documentElement.classList.toggle("dark", m.theme === "dark");
    document.documentElement.classList.toggle("calm", !!m.calm);
    state.subjects = m.subjects || [];
    state.hotkey = m.hotkey || "";
    $("hint").textContent = "Entrée : envoyer · Maj+Entrée : ligne" + (state.hotkey ? " · " + state.hotkey + " : cacher" : "");
    applyProviders(m.providers, m.choice);
    setOpen(true);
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

  if (host) {
    host.addEventListener("message", (e) => {
      const m = e.data;
      switch (m && m.type) {
        case "init": init(m); break;
        case "providers": applyProviders(m.providers, null); break;
        case "assistantStart": beginBot(); break;
        case "delta": appendDelta(m.text || ""); break;
        case "assistantEnd": endBot(); break;
        case "activity": setActivity(m.text); break;
        case "busy": setBusy(!!m.value); break;
        case "notice": showNotice(m); break;
        case "hideNotice": $("notice").hidden = true; break;
        case "clear": clearAll(); break;
        case "focus": input.focus(); closePopover(); break;
        case "mascot": { const el = $("mascot"); el.classList.remove("hop"); void el.offsetWidth; el.classList.add("hop"); break; }
      }
    });
  }

  window.__phibyDebug = { addUser }; // aperçu de développement (UiPreview)
  renderSuggestions();
  post({ type: "ready" });
})();
