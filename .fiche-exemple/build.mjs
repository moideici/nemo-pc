// Genere fiche-1789.html (apercu local) a partir du cours d'histoire ; les assets viennent du serveur d'apercu (port 8799).
import fs from "node:fs";
import { pathToFileURL } from "node:url";
const { renderFiche } = await import(pathToFileURL("C:/Users/G/Dev/projet/nemo-https/src/templates/fiche.js").href);

const components = {
  date: {
    props: ["date", "fait"],
    body: { type: "box", title: "{{date}}", tint: "bleu", children: [{ type: "text", text: "{{fait}}" }] }
  },
  perso: {
    props: ["nom", "role"],
    body: { type: "box", title: "{{nom}}", tint: "gris", children: [{ type: "text", text: "{{role}}" }] }
  }
};
const use = (component, props) => ({ type: "use", component, props });

export const data = {
  layout: "cours",
  style: "cahier",
  intro: "En 1789, la monarchie absolue s'effondre : les députés du **tiers état** deviennent l'**Assemblée nationale**, abolissent les privilèges (4 août) et proclament l'égalité en droits (26 août).",
  keyfacts: [
    { label: "États généraux", value: "5 mai" },
    { label: "Prise de la Bastille", value: "14 juillet" },
    { label: "Abolition des privilèges", value: "4 août" },
    { label: "Déclaration des droits", value: "26 août" }
  ],
  components,
  sections: [
    {
      title: "Pourquoi la crise ?", icon: "🔥", tint: "orange", blocks: [
        { type: "definition", term: "Ancien Régime", text: "Régime politique et social de la France **avant** la Révolution : monarchie absolue de droit divin, société d'ordres." },
        { type: "table", headers: ["Ordre", "Part de la population"], rows: [["Clergé", "1 %"], ["Noblesse", "2 %"], ["Tiers état", "97 %"]] },
        { type: "list", style: "arrow", items: ["Finances : un royaume très endetté", "Récoltes : mauvaises, le pain manque", "Politique : on réclame la séparation des pouvoirs"] }
      ]
    },
    {
      title: "De la crise aux États généraux", icon: "🏛", tint: "bleu", blocks: [
        { type: "timeline", events: [{ label: "Appel à des ministres des Finances", date: "1786" }, { label: "Necker, banquier suisse, dresse le bilan", date: "1788" }, { label: "Cahiers de doléances, élection des députés", date: "1789" }] },
        { type: "emphasis", text: "Le débat bloque sur le vote : par **ordre** ou par **tête** ?" }
      ]
    },
    {
      title: "Les grandes dates de 1789", icon: "🗓", tint: "violet", width: "full", blocks: [
        { type: "row", children: [
          use("date", { date: "17 juin", fait: "Le tiers état se proclame **Assemblée nationale** : fin de la monarchie absolue." }),
          use("date", { date: "20 juin", fait: "**Serment du Jeu de paume** : ne pas se séparer sans Constitution." }),
          use("date", { date: "14 juillet", fait: "**Prise de la Bastille**, symbole de l'arbitraire royal." })
        ] },
        { type: "row", children: [
          use("date", { date: "Été", fait: "**Grande Peur** : les paysans réclament leurs titres de propriété aux châteaux." }),
          use("date", { date: "4 août", fait: "**Abolition des privilèges** : fin de la société d'ordres." }),
          use("date", { date: "26 août", fait: "**DDHC** : les Français deviennent des citoyens égaux en droits." })
        ] },
        use("date", { date: "5-6 octobre", fait: "Les femmes marchent sur Versailles pour réclamer du pain ; le roi est ramené aux Tuileries." })
      ]
    },
    {
      title: "Qui est qui ?", icon: "👤", tint: "vert", blocks: [
        { type: "row", children: [use("perso", { nom: "Necker", role: "Ministre des Finances, banquier suisse protestant." }), use("perso", { nom: "Mirabeau", role: "Comte élu du tiers état, grand orateur." })] },
        { type: "row", children: [use("perso", { nom: "Lafayette", role: "Marquis, héros de la guerre d'indépendance américaine." }), use("perso", { nom: "Bailly", role: "Astronome, 1er maire de Paris." })] },
        { type: "row", children: [use("perso", { nom: "Robespierre", role: "Avocat d'Arras, « l'Incorruptible »." }), use("perso", { nom: "Desmoulins", role: "Journaliste, appelle aux armes le 12 juillet." })] }
      ]
    },
    {
      title: "Ce qui change", icon: "⚖", tint: "rose", blocks: [
        { type: "comparison", left: { label: "Avant le 4 août", text: "Privilèges, corvées, droit de chasse réservé, postes selon le sang." }, right: { label: "Après", text: "Égalité en droits, postes accessibles par le **talent**." } },
        { type: "warning", text: "Ne pas confondre **Assemblée nationale** (17 juin) et **DDHC** (26 août) : la seconde vient après l'abolition des privilèges." },
        { type: "mnemonic", text: "17-20-14 : proclamation, serment, Bastille" }
      ]
    },
    {
      title: "À retenir", icon: "⭐", tint: "jaune", width: "full", blocks: [
        { type: "emphasis", text: "En 1789, la **souveraineté passe du roi à la nation** : fin de la monarchie absolue (17 juin) et de la société d'ordres (4 août), égalité en droits (26 août)." }
      ]
    }
  ],
  quiz: [
    { question: "Que se passe-t-il le 17 juin 1789 ?", answer: "Le tiers état se proclame **Assemblée nationale**." },
    { question: "Que promettent les députés au Jeu de paume (20 juin) ?", answer: "De ne pas se séparer avant d'avoir donné une **Constitution** à la France." },
    { question: "Pourquoi la Bastille est-elle un symbole ?", answer: "Prison royale, symbole de l'**arbitraire** du pouvoir." },
    { question: "Qu'abolit la nuit du 4 août ?", answer: "Les **privilèges** : fin de la société d'ordres." },
    { question: "Que proclame la DDHC (26 août) ?", answer: "Les Français sont des **citoyens égaux en droits**." },
    { question: "Qui est Necker ?", answer: "Ministre des Finances, banquier suisse protestant." },
    { question: "Pourquoi les femmes marchent-elles sur Versailles ?", answer: "Elles réclament du **pain** (5-6 octobre 1789)." }
  ]
};

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  let html = renderFiche({ title: "1789 : la Révolution commence", subject: "Histoire", data });
  html = html.replace("<head>", '<head>\n<base href="http://127.0.0.1:8799/">');
  fs.writeFileSync("C:/Users/G/Dev/projet/nemo-pc/.fiche-exemple/fiche-1789.html", html);
  console.log("ok", html.length);
}
