// Copie NAVIGATEUR de nemo-https/src/circuit.js (schémas électriques du type d'exercice « circuit »), sans `export` : mêmes algorithmes, exposés dans window.NemoCircuit.
// Ne pas modifier ici : recopier depuis le site (voir Assets/Phiby/vendor/LICENSES.txt). Phiby n'utilise que renderCircuitSvg et renderCircuitLegend pour DESSINER ;
// la valeur d'une question numérique est calculée côté application (Core/Ai/PhibyCircuit.cs, même analyse nodale, testée), jamais ici.
(function () {
"use strict";
// Exercice « schéma électrique » (type circuit) : un circuit décrit sur une grille (nœuds + dipôles entre nœuds voisins), dessiné en SVG côté serveur,
// et des questions dessus (reconnaître un composant, placer le sens d'une flèche U ou I, compléter une valeur, calculer, QCM).
// Module PUR (aucune E/S) : validation des données, résolution du circuit (analyse nodale, courant continu) pour que les valeurs numériques soient
// CALCULÉES par le code et jamais recopiées d'une IA, et dessin SVG. Partagé par templates/circuit.js, session/chain.js, gameNotions.js.
//
// data = {
//   nodes: [{ id:"A", x:0, y:0 }, …]                      // coordonnées entières de la grille (0-8)
//   edges: [{ id:"e1", from:"A", to:"B",                   // dipôle entre deux nœuds alignés ; sans comp = simple fil
//             comp?: { type, label?, value?, ohms?, volts?, closed? },
//             arrows?: [{ kind:"u"|"i", dir:"fwd"|"back", label?, hidden? }] }]
//   items: [ identify | arrow | fill | numeric | qcm ]
// }
// Conventions : « fwd » = de `from` vers `to`. Une pile/un générateur a son + côté `to`. Flèche de courant fwd = le courant va de from vers to ;
// flèche de tension fwd = pointe vers `to` (vers le potentiel haut) : u = V(to) − V(from).

const list = (value) => (Array.isArray(value) ? value : []);
const nonEmpty = (value) => typeof value === "string" && value.trim().length > 0;
const isObject = (value) => value !== null && typeof value === "object" && !Array.isArray(value);
const finite = (value) => typeof value === "number" && Number.isFinite(value);

const COMPONENT_TYPES = {
  resistor: "Résistance",
  battery: "Pile / générateur",
  lamp: "Lampe",
  switch: "Interrupteur",
  capacitor: "Condensateur",
  inductor: "Bobine",
  diode: "Diode",
  led: "LED",
  motor: "Moteur",
  ammeter: "Ampèremètre",
  voltmeter: "Voltmètre",
  gbf: "GBF (générateur de signaux)",
  wire: "Fil"
};

const MAX_COORD = 8;
const MAX_EDGES = 24;
const MAX_ITEMS = 12;

const compOf = (edge) => (isObject(edge?.comp) && edge.comp.type in COMPONENT_TYPES ? edge.comp : { type: "wire" });

// ------------------------------------------------------------------ validation

function circuitProblem(data) {
  const nodes = list(data?.nodes);
  const edges = list(data?.edges);
  if (nodes.length < 2) return "nodes[] requis (au moins 2 noeuds {id, x, y}, coordonnees entieres 0-8).";
  const byId = new Map();
  for (const n of nodes) {
    if (!isObject(n) || !nonEmpty(n.id) || !Number.isInteger(n.x) || !Number.isInteger(n.y) || n.x < 0 || n.y < 0 || n.x > MAX_COORD || n.y > MAX_COORD) {
      return "chaque noeud = {id (texte), x, y} avec x et y entiers entre 0 et 8.";
    }
    if (byId.has(n.id)) return `noeud en double : ${n.id}.`;
    byId.set(n.id, n);
  }
  if (edges.length < 2 || edges.length > MAX_EDGES) return `edges[] requis (2 a ${MAX_EDGES} dipoles {id, from, to, comp?, arrows?}).`;
  const ids = new Set();
  const seen = new Set();
  for (const e of edges) {
    if (!isObject(e) || !nonEmpty(e.id) || ids.has(e.id)) return "chaque dipole a un id unique.";
    ids.add(e.id);
    const a = byId.get(e.from);
    const b = byId.get(e.to);
    if (!a || !b || a === b) return `dipole ${e.id} : from et to doivent etre deux noeuds existants differents.`;
    if (a.x !== b.x && a.y !== b.y) return `dipole ${e.id} : les deux noeuds doivent etre alignes (meme x ou meme y).`;
    if (e.comp !== undefined) {
      if (!isObject(e.comp) || !(e.comp.type in COMPONENT_TYPES)) return `dipole ${e.id} : comp.type parmi ${Object.keys(COMPONENT_TYPES).join(", ")}.`;
      if (e.comp.ohms !== undefined && !(finite(e.comp.ohms) && e.comp.ohms > 0)) return `dipole ${e.id} : ohms = nombre > 0.`;
      if (e.comp.volts !== undefined && !finite(e.comp.volts)) return `dipole ${e.id} : volts = nombre.`;
    }
    for (const [i, ar] of list(e.arrows).entries()) {
      if (!isObject(ar) || (ar.kind !== "u" && ar.kind !== "i") || (ar.dir !== "fwd" && ar.dir !== "back")) return `dipole ${e.id}, fleche ${i + 1} : kind "u" ou "i", dir "fwd" ou "back".`;
    }
    const pair = [e.from, e.to].sort().join("|");
    if (seen.has(pair)) return `dipole ${e.id} : deux dipoles entre les memes noeuds (passe par un noeud intermediaire).`;
    seen.add(pair);
  }
  // un circuit d'un seul tenant
  const reach = new Set([nodes[0].id]);
  for (let grew = true; grew; ) {
    grew = false;
    for (const e of edges) {
      if (reach.has(e.from) !== reach.has(e.to)) { reach.add(e.from); reach.add(e.to); grew = true; }
    }
  }
  if (reach.size !== nodes.length) return "le circuit doit etre d'un seul tenant (tous les noeuds relies).";
  const items = list(data?.items);
  if (items.length === 0 || items.length > MAX_ITEMS) return `items[] requis (1 a ${MAX_ITEMS} questions).`;
  const edgeOf = (id) => edges.find((e) => e.id === id);
  const solution = items.some((it) => isObject(it) && isObject(it.measure)) ? solveCircuit(data) : null;
  for (const [i, it] of items.entries()) {
    const at = `question ${i + 1} : `;
    if (!isObject(it)) return at + "objet attendu.";
    switch (it.kind) {
      case "identify":
        if (!edgeOf(it.edge) || compOf(edgeOf(it.edge)).type === "wire") return at + "identify = edge existant portant un vrai composant (pas un fil).";
        break;
      case "arrow":
        if (!edgeOf(it.edge)) return at + "arrow = edge existant.";
        if (it.arrowKind !== "u" && it.arrowKind !== "i") return at + 'arrowKind "u" ou "i".';
        if (it.answer !== "fwd" && it.answer !== "back") return at + 'answer "fwd" ou "back".';
        break;
      case "fill":
        if (!edgeOf(it.edge)) return at + "fill = edge existant.";
        if (it.field !== "label" && it.field !== "value") return at + 'field "label" ou "value".';
        if (!(nonEmpty(it.answer) || finite(it.answer))) return at + "answer (texte ou nombre) requis.";
        break;
      case "numeric":
        if (isObject(it.measure)) {
          if (!edgeOf(it.measure.edge) || (it.measure.quantity !== "u" && it.measure.quantity !== "i")) return at + 'measure = {quantity:"u"|"i", edge, dir?}.';
          if (!solution) return at + "measure impossible : circuit non resolvable (composants non lineaires ou ohms/volts manquants).";
        } else if (!finite(it.answer)) return at + "answer (nombre) requis, ou measure.";
        break;
      case "qcm":
        if (!nonEmpty(it.prompt)) return at + "prompt requis.";
        if (list(it.choices).length < 2 || list(it.choices).length > 6 || !list(it.choices).every(nonEmpty)) return at + "choices = 2 a 6 textes.";
        if (!Number.isInteger(it.answerIndex) || it.answerIndex < 0 || it.answerIndex >= it.choices.length) return at + "answerIndex invalide.";
        break;
      default:
        return at + 'kind parmi "identify", "arrow", "fill", "numeric", "qcm".';
    }
  }
  return null;
}

// ------------------------------------------------------------------ résolution (courant continu)

const LINEAR_SOURCE_LIKE = new Set(["wire", "ammeter", "inductor"]);
const OPEN_CIRCUIT = new Set(["voltmeter", "capacitor"]);

/** Potentiels et courants (from → to) du circuit en continu, ou null si un dipôle n'est pas linéaire/renseigné. */
function solveCircuit(data) {
  const nodes = list(data?.nodes);
  const edges = list(data?.edges);
  if (nodes.length < 2) return null;
  const nodeIndex = new Map(nodes.map((n, k) => [n.id, k - 1])); // le premier noeud sert de masse (index −1)
  const sources = []; // dipôles imposant une tension
  const stamps = [];
  for (const e of edges) {
    const c = compOf(e);
    const a = nodeIndex.get(e.from);
    const b = nodeIndex.get(e.to);
    if (a === undefined || b === undefined) return null;
    if (c.type === "resistor" || c.type === "lamp") {
      if (!(finite(c.ohms) && c.ohms > 0)) return null;
      stamps.push({ e, a, b, g: 1 / c.ohms });
    } else if (c.type === "battery") {
      if (!finite(c.volts)) return null;
      sources.push({ e, a, b, v: c.volts });
    } else if (LINEAR_SOURCE_LIKE.has(c.type) || (c.type === "switch" && c.closed !== false)) {
      sources.push({ e, a, b, v: 0 });
    } else if (OPEN_CIRCUIT.has(c.type) || c.type === "switch") {
      // circuit ouvert : aucun courant
    } else return null; // diode, LED, moteur, GBF : hors du modèle linéaire continu
  }
  const nv = nodes.length - 1;
  const n = nv + sources.length;
  const A = Array.from({ length: n }, () => new Array(n + 1).fill(0));
  for (let k = 0; k < nv; k++) A[k][k] += 1e-15; // évite une matrice singulière si un morceau du circuit flotte
  for (const s of stamps) {
    if (s.a >= 0) A[s.a][s.a] += s.g;
    if (s.b >= 0) A[s.b][s.b] += s.g;
    if (s.a >= 0 && s.b >= 0) { A[s.a][s.b] -= s.g; A[s.b][s.a] -= s.g; }
  }
  sources.forEach((s, j) => {
    const col = nv + j;
    if (s.a >= 0) { A[s.a][col] += 1; A[col][s.a] -= 1; }
    if (s.b >= 0) { A[s.b][col] -= 1; A[col][s.b] += 1; }
    A[col][n] = s.v; // V(to) − V(from) = v
  });
  // élimination de Gauss avec pivot partiel
  for (let col = 0; col < n; col++) {
    let best = col;
    for (let r = col + 1; r < n; r++) if (Math.abs(A[r][col]) > Math.abs(A[best][col])) best = r;
    if (Math.abs(A[best][col]) < 1e-14) return null;
    [A[col], A[best]] = [A[best], A[col]];
    for (let r = 0; r < n; r++) {
      if (r === col) continue;
      const f = A[r][col] / A[col][col];
      if (f !== 0) for (let k = col; k <= n; k++) A[r][k] -= f * A[col][k];
    }
  }
  const x = A.map((row, k) => row[n] / row[k]);
  if (!x.every(Number.isFinite)) return null;
  const clean = (value) => (Math.abs(value) < 1e-9 ? 0 : value);
  const V = {};
  nodes.forEach((nd, k) => { V[nd.id] = k === 0 ? 0 : clean(x[k - 1]); });
  const I = {};
  for (const e of edges) I[e.id] = 0;
  for (const s of stamps) I[s.e.id] = clean(s.g * ((s.a >= 0 ? x[s.a] : 0) - (s.b >= 0 ? x[s.b] : 0)));
  sources.forEach((s, j) => { I[s.e.id] = clean(x[nv + j]); });
  return { V, I };
}

/** Valeur mesurée par une question `measure` : la grandeur signée dans le sens de la flèche affichée (dir, "fwd" par défaut). */
function measuredValue(data, measure) {
  const sol = solveCircuit(data);
  const edge = list(data?.edges).find((e) => e.id === measure?.edge);
  if (!sol || !edge) return null;
  const sign = measure.dir === "back" ? -1 : 1;
  const raw = measure.quantity === "i" ? sol.I[edge.id] : sol.V[edge.to] - sol.V[edge.from];
  const value = Math.round(sign * raw * 1e9) / 1e9;
  return Object.is(value, -0) ? 0 : value;
}

/** Les questions jouables, `answer` résolu (les valeurs `measure` sont calculées ici). */
function validCircuitItems(data) {
  if (circuitProblem(data) !== null) return [];
  return list(data.items).map((it) => {
    if (it.kind === "numeric" && isObject(it.measure)) {
      const unit = it.unit ?? (it.measure.quantity === "i" ? "A" : "V");
      return { ...it, answer: measuredValue(data, it.measure), unit, tolerancePct: it.tolerancePct ?? 2 };
    }
    if (it.kind === "identify") return { ...it, answer: compOf(list(data.edges).find((e) => e.id === it.edge)).type };
    return it;
  });
}

const DIR_WORDS = { right: "vers la droite →", left: "vers la gauche ←", down: "vers le bas ↓", up: "vers le haut ↑" };

/** Le sens (mot + flèche) d'une direction fwd/back sur un dipôle. */
function dirText(data, edgeId, dir) {
  const e = list(data?.edges).find((x) => x.id === edgeId);
  const a = list(data?.nodes).find((n) => n.id === e?.from);
  const b = list(data?.nodes).find((n) => n.id === e?.to);
  if (!a || !b) return "";
  const dx = Math.sign(b.x - a.x) * (dir === "back" ? -1 : 1);
  const dy = Math.sign(b.y - a.y) * (dir === "back" ? -1 : 1);
  return dx > 0 ? DIR_WORDS.right : dx < 0 ? DIR_WORDS.left : dy > 0 ? DIR_WORDS.down : DIR_WORDS.up;
}

/** L'énoncé d'une question (celui donné, sinon un énoncé par défaut), k = rang à partir de 0. */
function itemPrompt(item, k) {
  if (nonEmpty(item.prompt)) return item.prompt.trim();
  const n = k + 1;
  switch (item.kind) {
    case "identify": return `Quel est le composant repéré par le numéro ${n} ?`;
    case "arrow": return `Dans quel sens faut-il dessiner la flèche ${item.arrowKind === "u" ? "de tension U" : "d'intensité I"} repérée par le numéro ${n} ?`;
    case "fill": return item.field === "label" ? `Quel est le nom du dipôle repéré par le numéro ${n} ?` : `Quelle est la valeur du dipôle repéré par le numéro ${n} ?`;
    default: return `Question ${n}.`;
  }
}

// ------------------------------------------------------------------ dessin SVG

const GRID = 200;
const MARGIN = 110;
const SCALE = 1.5; // taille des symboles (dessinés sur ±28)
const HALF = 28 * SCALE; // demi-longueur d'un symbole

const esc = (text) => String(text ?? "").replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
const num = (value) => Math.round(value * 10) / 10;

function glyph(type, closed) {
  switch (type) {
    case "resistor": return '<path d="M-28 0H-22M22 0H28"/><rect x="-22" y="-9" width="44" height="18"/>';
    case "battery": return '<path d="M-28 0H-6M6 0H28M-6 -8V8M6 -15V15" stroke-width="2.4"/>';
    case "lamp": return '<path d="M-28 0H-14M14 0H28M-10 -10L10 10M-10 10L10 -10"/><circle r="14"/>';
    case "switch": return closed ? '<path d="M-28 0H28"/><circle cx="-12" r="2.5" fill="currentColor"/><circle cx="12" r="2.5" fill="currentColor"/>' : '<path d="M-28 0H-12M12 0H28M-12 0L10 -14"/><circle cx="-12" r="2.5" fill="currentColor"/><circle cx="12" r="2.5" fill="currentColor"/>';
    case "capacitor": return '<path d="M-28 0H-5M5 0H28M-5 -14V14M5 -14V14" stroke-width="2.4"/>';
    case "inductor": return '<path d="M-28 0H-24a6 6 0 0 1 12 0a6 6 0 0 1 12 0a6 6 0 0 1 12 0a6 6 0 0 1 12 0H28"/>';
    case "diode": return '<path d="M-28 0H-10M10 0H28M10 -12V12"/><path d="M-10 -12L10 0L-10 12Z"/>';
    case "led": return '<path d="M-28 0H-10M10 0H28M10 -12V12"/><path d="M-10 -12L10 0L-10 12Z"/><path d="M-2 -14L6 -24M4 -12L12 -22"/>';
    case "motor":
    case "ammeter":
    case "voltmeter":
    case "gbf": return '<path d="M-28 0H-14M14 0H28"/><circle r="14"/>';
    default: return "";
  }
}

const SYMBOL_LETTER = { motor: "M", ammeter: "A", voltmeter: "V", gbf: "∿" };

function valueText(comp) {
  if (nonEmpty(comp.value)) return comp.value.trim();
  if (finite(comp.ohms)) return `${String(comp.ohms).replace(".", ",")} Ω`;
  if (comp.type === "battery" && finite(comp.volts)) return `${String(comp.volts).replace(".", ",")} V`;
  return "";
}

function arrowHead(tipX, tipY, dx, dy) {
  const px = -dy;
  const py = dx;
  return `<polygon points="${num(tipX)},${num(tipY)} ${num(tipX - dx * 13 + px * 6)},${num(tipY - dy * 13 + py * 6)} ${num(tipX - dx * 13 - px * 6)},${num(tipY - dy * 13 - py * 6)}" fill="currentColor"/>`;
}

/** Le circuit en SVG (couleurs via currentColor/--accent : thème clair et sombre). Les dipôles visés par une question reçoivent un numéro ; la valeur ou le nom à compléter est remplacé par « ? ». */
function renderCircuitSvg(data) {
  const nodes = list(data.nodes);
  const edges = list(data.edges);
  const items = list(data.items);
  const pos = new Map(nodes.map((n) => [n.id, { x: MARGIN + n.x * GRID, y: MARGIN + n.y * GRID }]));
  const width = MARGIN * 2 + Math.max(...nodes.map((n) => n.x)) * GRID;
  const height = MARGIN * 2 + Math.max(...nodes.map((n) => n.y)) * GRID;
  const degree = new Map();
  const out = [];
  const badgeOf = (edgeId) => items.findIndex((it) => it.edge === edgeId || it.measure?.edge === edgeId);
  const blank = (edgeId, field) => items.some((it) => it.kind === "fill" && it.edge === edgeId && it.field === field);
  const hiddenArrow = (edgeId, kind) => items.some((it) => it.kind === "arrow" && it.edge === edgeId && it.arrowKind === kind);

  for (const e of edges) {
    degree.set(e.from, (degree.get(e.from) ?? 0) + 1);
    degree.set(e.to, (degree.get(e.to) ?? 0) + 1);
    const p1 = pos.get(e.from);
    const p2 = pos.get(e.to);
    const length = Math.hypot(p2.x - p1.x, p2.y - p1.y);
    const dx = (p2.x - p1.x) / length;
    const dy = (p2.y - p1.y) / length;
    const cx = (p1.x + p2.x) / 2;
    const cy = (p1.y + p2.y) / 2;
    const comp = compOf(e);
    const horizontal = dy === 0;
    // côté « textes » : sous un dipôle horizontal, à droite d'un dipôle vertical ; côté « flèches » : l'opposé
    const tx = horizontal ? 0 : 1;
    const ty = horizontal ? 1 : 0;
    if (comp.type === "wire") {
      out.push(`<path d="M${p1.x} ${p1.y}L${p2.x} ${p2.y}"/>`);
    } else {
      out.push(`<path d="M${num(p1.x)} ${num(p1.y)}L${num(cx - dx * HALF)} ${num(cy - dy * HALF)}M${num(cx + dx * HALF)} ${num(cy + dy * HALF)}L${num(p2.x)} ${num(p2.y)}"/>`);
      out.push(`<g transform="translate(${num(cx)} ${num(cy)}) rotate(${num((Math.atan2(dy, dx) * 180) / Math.PI)}) scale(${SCALE})">${glyph(comp.type, comp.closed !== false)}</g>`);
      if (SYMBOL_LETTER[comp.type]) out.push(`<text x="${num(cx)}" y="${num(cy + 7)}" text-anchor="middle" font-size="20" font-weight="700" stroke="none" fill="currentColor">${SYMBOL_LETTER[comp.type]}</text>`);
      const label = blank(e.id, "label") ? "?" : comp.label ?? "";
      const value = blank(e.id, "value") ? "?" : valueText(comp);
      const anchor = horizontal ? "middle" : "start";
      const lx = cx + tx * 36;
      const ly = cy + ty * 46 + (horizontal ? 0 : -2);
      const textAt = (x, y, content, extra = "") => (content ? `<text x="${num(x)}" y="${num(y)}" text-anchor="${anchor}" font-size="18" stroke="none" fill="${content === "?" ? "var(--accent, #c2410c)" : "currentColor"}"${extra}>${esc(content)}</text>` : "");
      out.push(textAt(lx, ly, label, ' font-weight="700"'));
      out.push(textAt(lx, ly + 22, value));
    }
    const n = badgeOf(e.id);
    if (n >= 0) {
      const bx = cx - dx * 64 + tx * 22;
      const by = cy - dy * 64 + ty * 22;
      out.push(`<circle cx="${num(bx)}" cy="${num(by)}" r="13" fill="var(--accent, #c2410c)" stroke="none"/><text x="${num(bx)}" y="${num(by + 5)}" text-anchor="middle" font-size="15" font-weight="700" stroke="none" fill="#fff">${n + 1}</text>`);
    }
    for (const ar of list(e.arrows)) {
      const sign = ar.dir === "back" ? -1 : 1;
      const hidden = ar.hidden === true || hiddenArrow(e.id, ar.kind);
      const ax = horizontal ? 0 : -1;
      const ay = horizontal ? -1 : 0;
      if (ar.kind === "u") {
        const ox = cx + ax * 52;
        const oy = cy + ay * 52;
        if (hidden) {
          out.push(`<text x="${num(ox)}" y="${num(oy + 5)}" text-anchor="middle" font-size="22" font-weight="700" stroke="none" fill="var(--accent, #c2410c)">?</text>`);
        } else {
          const tipX = ox + dx * sign * HALF;
          const tipY = oy + dy * sign * HALF;
          out.push(`<path d="M${num(ox - dx * sign * HALF)} ${num(oy - dy * sign * HALF)}L${num(tipX)} ${num(tipY)}"/>${arrowHead(tipX, tipY, dx * sign, dy * sign)}`);
          if (ar.label) out.push(`<text x="${num(ox + ax * 18)}" y="${num(oy + ay * 12 + 5)}" text-anchor="${horizontal ? "middle" : "end"}" font-size="18" font-style="italic" stroke="none" fill="currentColor">${esc(ar.label)}</text>`);
        }
      } else {
        const off = Math.max(18, (length / 2 - HALF) / 2);
        const bx = p1.x + dx * off;
        const by = p1.y + dy * off;
        if (hidden) {
          out.push(`<text x="${num(bx + ax * 12)}" y="${num(by + ay * 12 + 5)}" text-anchor="middle" font-size="22" font-weight="700" stroke="none" fill="var(--accent, #c2410c)">?</text>`);
        } else {
          out.push(`<path d="M${num(bx - dx * sign * 12)} ${num(by - dy * sign * 12)}L${num(bx + dx * sign * 12)} ${num(by + dy * sign * 12)}"/>`, arrowHead(bx + dx * sign * 14, by + dy * sign * 14, dx * sign, dy * sign));
          if (ar.label) out.push(`<text x="${num(bx + ax * 18)}" y="${num(by + ay * 14 + 5)}" text-anchor="${horizontal ? "middle" : "end"}" font-size="18" font-style="italic" stroke="none" fill="currentColor">${esc(ar.label)}</text>`);
        }
      }
    }
  }
  for (const [id, d] of degree) {
    if (d >= 3) out.push(`<circle cx="${pos.get(id).x}" cy="${pos.get(id).y}" r="4" fill="currentColor" stroke="none"/>`);
  }
  return `<svg class="nemo-circuit" viewBox="0 0 ${width} ${height}" role="img" aria-label="Schéma électrique" style="max-width:${Math.min(width, 760)}px;width:100%;height:auto;color:var(--text, #222)" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${out.join("")}</svg>`;
}

// ------------------------------------------------------------------ légende

/**
 * La légende du schéma : les symboles qui y figurent (sauf ceux que l'élève doit reconnaître : les montrer donnerait la réponse), le sens des flèches et les numéros.
 * HTML autonome (un <details> ouvert), prêt à placer sous le schéma.
 */
function renderCircuitLegend(data) {
  const hidden = new Set(list(data.items).filter((it) => it.kind === "identify").map((it) => compOf(list(data.edges).find((e) => e.id === it.edge)).type));
  const types = [];
  for (const e of list(data.edges)) {
    const type = compOf(e).type;
    if (type !== "wire" && !hidden.has(type) && !types.includes(type)) types.push(type);
  }
  const rows = types.map((type) => {
    const letter = SYMBOL_LETTER[type] ? `<text y="6" text-anchor="middle" font-size="16" font-weight="700" stroke="none" fill="currentColor">${SYMBOL_LETTER[type]}</text>` : "";
    return `<li><svg viewBox="-34 -20 68 40" width="68" height="40" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${glyph(type, type === "switch" ? false : true)}${letter}</svg><span>${esc(COMPONENT_TYPES[type])}</span></li>`;
  });
  const arrows = list(data.edges).flatMap((e) => list(e.arrows).map((a) => a.kind));
  const arrowRow = (kind, label) => `<li><svg viewBox="-34 -20 68 40" width="68" height="40" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true"><path d="M-26 0H22"/>${arrowHead(26, 0, 1, 0)}</svg><span>${label}</span></li>`;
  if (arrows.includes("u")) rows.push(arrowRow("u", "Flèche de tension (pointe vers le potentiel haut)"));
  if (arrows.includes("i")) rows.push(arrowRow("i", "Flèche d'intensité (sens du courant)"));
  rows.push('<li><svg viewBox="-34 -20 68 40" width="68" height="40" aria-hidden="true"><circle r="13" fill="var(--accent, #c2410c)"/><text y="5" text-anchor="middle" font-size="15" font-weight="700" fill="#fff">1</text></svg><span>Numéro de la question liée à ce dipôle (« ? » = à trouver)</span></li>');
  return `<details class="nemo-circuit-legend" open><summary>Légende</summary><ul style="list-style:none;margin:.5rem 0 0;padding:0;display:grid;grid-template-columns:repeat(auto-fill,minmax(240px,1fr));gap:.4rem .9rem;color:var(--text, #222)">${rows.map((r) => r.replace("<li>", '<li style="display:flex;align-items:center;gap:.6rem">')).join("")}</ul></details>`;
}

window.NemoCircuit = { COMPONENT_TYPES, circuitProblem, solveCircuit, measuredValue, validCircuitItems, dirText, itemPrompt, renderCircuitSvg, renderCircuitLegend };
})();
