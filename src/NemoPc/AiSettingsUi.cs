using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using NemoPc.Core.Ai;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>
/// Les écrans de réglages de l'IA native, bâtis à la charte : connexion de chaque fournisseur, modèle et effort par fournisseur, fournisseur qui construit
/// les sessions, et page de Phiby. Les valeurs vivent dans <see cref="AiRuntime"/> (réglages) et son coffre (clés, jetons) ; ici, seulement l'affichage.
/// </summary>
internal static class AiSettingsUi
{
    private static readonly (string Value, string Label)[] Efforts = [("auto", "Auto"), ("low", "Faible"), ("medium", "Moyen"), ("high", "Élevé")];

    // ------------------------------------------------------------------ « Qui construit mes sessions ? »

    public static UIElement SessionProviderCard(Action refresh)
    {
        var box = new StackPanel();
        var intro = Charte.Body14("Par défaut, ton assistant (Claude ou ChatGPT) travaille dans sa page web, comme avant. Avec un fournisseur connecté ci-dessous, la session se construit en arrière-plan : tu ne vois plus aucune page. " +
                                  "S'il échoue, Nemo retombe tout seul sur l'assistant du site.", muted: true);
        intro.Margin = new Thickness(0, 0, 0, 8);
        box.Children.Add(intro);

        var combo = new ComboBox { FontFamily = Charte.Body, FontSize = 15, MinWidth = 300, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        combo.Items.Add(new ComboBoxItem { Content = "Le site de l'assistant (comme avant)", Tag = "" });
        foreach (var info in AiProviders.Natives)
            combo.Items.Add(new ComboBoxItem { Content = AiRuntime.IsReady(info.Id) ? info.Label : info.Label + " — pas connecté", Tag = info.Id, IsEnabled = AiRuntime.IsReady(info.Id) });
        var selected = AiRuntime.Prefs.SessionProvider;
        combo.SelectedIndex = Math.Max(0, combo.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (string)i.Tag == selected));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: string id }) AiRuntime.Update(p => p with { SessionProvider = id });
        };
        box.Children.Add(Charte.Caption("Qui construit mes sessions"));
        box.Children.Add(combo);
        return Wrap("Construction des sessions", box, Charte.Jaune, fixedInk: false);
    }

    // ------------------------------------------------------------------ fournisseurs

    public static UIElement ProvidersSection(Window owner, Action refresh)
    {
        var all = new StackPanel();
        all.Children.Add(Charte.Title("Fournisseurs d'IA", 21));
        var intro = Charte.Body14("Connecte un ou plusieurs fournisseurs. Ils servent à construire les sessions sans le site de l'assistant, et à Phiby. Claude Pro/Max ne peut pas servir ici (interdit hors des outils d'Anthropic) : pour Claude, passe par une clé d'API, ou garde le site.", muted: true);
        intro.Margin = new Thickness(0, 8, 0, 14);
        all.Children.Add(intro);
        var colors = new[] { Charte.Vert, Charte.Ciel, Charte.Rose };
        for (var i = 0; i < AiProviders.Natives.Count; i++)
            all.Children.Add(ProviderCard(owner, AiProviders.Natives[i], colors[i % colors.Length], refresh));
        return all;
    }

    private static UIElement ProviderCard(Window owner, ProviderInfo info, System.Windows.Media.Color color, Action refresh)
    {
        var box = new StackPanel();
        var ready = AiRuntime.IsReady(info.Id);
        var status = new Border { Margin = new Thickness(0, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Left };
        var why = AiRuntime.NotReadyReason(info.Id) ?? "";
        Charte.SetStatus(status, ready ? StatusKind.Ok : StatusKind.Info, ready ? "Connecté" : why.Length > 0 ? char.ToUpperInvariant(why[0]) + why[1..] : "Pas connecté");
        box.Children.Add(status);

        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        if (info.Auth == AuthKind.DeviceCode)
        {
            var connect = Charte.MakeButton(ready ? "Reconnecter mon compte ChatGPT" : "Connecter mon compte ChatGPT", ready ? ButtonKind.Secondary : ButtonKind.Primary);
            connect.Click += (_, _) =>
            {
                new DeviceCodeWindow { Owner = owner.IsVisible ? owner : null }.ShowDialog();
                refresh();
            };
            actions.Children.Add(connect);
            if (ready)
            {
                var forget = Charte.MakeButton("Déconnecter");
                forget.Click += (_, _) => { AiRuntime.Vault.Remove(SecretVault.OpenAiTokens); AiRuntime.Update(p => p); refresh(); };
                actions.Children.Add(forget);
            }
            box.Children.Add(actions);
            var note = Charte.Body14("Utilise ton abonnement ChatGPT. La connexion par code doit être activée dans ChatGPT (Réglages → Sécurité → authentification par code d'appareil pour Codex).", muted: true);
            note.FontSize = 13;
            note.Margin = new Thickness(0, 8, 0, 0);
            box.Children.Add(note);
        }
        else
        {
            var key = new PasswordBox { MinWidth = 280, Margin = new Thickness(0, 4, 8, 0) };
            Charte.StyleField(key);
            var save = Charte.MakeButton(ready ? "Remplacer la clé" : "Enregistrer la clé", ready ? ButtonKind.Secondary : ButtonKind.Primary);
            save.Margin = new Thickness(0, 4, 8, 0);
            save.Click += (_, _) =>
            {
                var value = key.Password.Trim();
                if (value.Length < 10) { Charte.SetStatus(status, StatusKind.Error, "Cette clé semble trop courte."); return; }
                AiRuntime.Vault.Set(SecretVault.ApiKey(info.Id), value);
                AiRuntime.Update(p => p);
                refresh();
            };
            var row = new DockPanel();
            DockPanel.SetDock(save, Dock.Right);
            row.Children.Add(save);
            row.Children.Add(key);
            box.Children.Add(Charte.Caption("Clé d'API"));
            box.Children.Add(row);
            var link = info.Id == AiProviders.Gemini
                ? "Gratuite sur aistudio.google.com/apikey (palier gratuit limité)."
                : "À créer sur console.anthropic.com (facturée au token, séparée de ton abonnement Claude).";
            var note = Charte.Body14(link + " Elle est chiffrée sur ce PC et n'est jamais envoyée ailleurs que chez le fournisseur.", muted: true);
            note.FontSize = 13;
            note.Margin = new Thickness(0, 6, 0, 0);
            box.Children.Add(note);
            if (ready)
            {
                var forget = Charte.MakeButton("Oublier la clé");
                forget.Margin = new Thickness(0, 8, 0, 0);
                forget.HorizontalAlignment = HorizontalAlignment.Left;
                forget.Click += (_, _) => { AiRuntime.Vault.Remove(SecretVault.ApiKey(info.Id)); AiRuntime.Update(p => p); refresh(); };
                box.Children.Add(forget);
            }
        }

        // Modèle (champ libre : un nouveau modèle se tape sans attendre une mise à jour de Nemo) et effort.
        var choice = AiRuntime.Prefs.ChoiceFor(info.Id);
        var model = new ComboBox { IsEditable = true, FontFamily = Charte.Body, FontSize = 14, MinWidth = 230, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 12, 0) };
        foreach (var m in info.Models) model.Items.Add(m.Id);
        model.Text = choice.Model;
        var effort = new ComboBox { FontFamily = Charte.Body, FontSize = 14, MinWidth = 110, Margin = new Thickness(0, 2, 0, 0) };
        foreach (var (value, label) in Efforts.Where(e => info.HasEffort(e.Value))) effort.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        effort.SelectedIndex = Math.Max(0, Efforts.Where(e => info.HasEffort(e.Value)).ToList().FindIndex(e => e.Value == choice.Effort));
        void Save()
        {
            var text = model.Text.Trim();
            if (text.Length == 0 || effort.SelectedItem is not ComboBoxItem { Tag: string value }) return;
            AiRuntime.Update(p => p.WithChoice(info.Id, new ModelEffort(text, value)));
        }
        model.LostFocus += (_, _) => Save();
        model.SelectionChanged += (_, _) => { if (model.SelectedItem is string chosen) { model.Text = chosen; Save(); } };
        effort.SelectionChanged += (_, _) => Save();
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        var modelBox = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        modelBox.Children.Add(Charte.Caption("Modèle"));
        modelBox.Children.Add(model);
        var effortBox = new StackPanel();
        effortBox.Children.Add(Charte.Caption("Effort"));
        effortBox.Children.Add(effort);
        line.Children.Add(modelBox);
        line.Children.Add(effortBox);
        box.Children.Add(line);

        return Wrap(info.Label, box, color, fixedInk: false);
    }

    // ------------------------------------------------------------------ page de Phiby

    public static UIElement PhibyPage(Action openPhiby, Action manageConnections)
    {
        var prefs = AiRuntime.Prefs.Phiby;
        var page = new StackPanel();

        var intro = new StackPanel();
        var text = Charte.Body14("Phiby est ton compagnon de révision : un raccourci clavier, et un petit panneau s'ouvre sur le côté de l'écran, par-dessus ce que tu fais. Pose ta question, il regarde ton écran, ton dossier de cours ou ce que tu as copié " +
                                 "(seulement ce que tu autorises), et te répond avec la posture du prof de la matière. Il ne fait que lire : il ne clique, ne tape et ne modifie rien.", muted: false);
        text.Foreground = Charte.FixedInkBrush;
        intro.Children.Add(text);
        var open = Charte.MakeButton("Ouvrir Phiby maintenant", ButtonKind.Primary);
        open.Margin = new Thickness(0, 14, 0, 0);
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Click += (_, _) => openPhiby();
        intro.Children.Add(open);
        page.Children.Add(Wrap("Phiby", intro, Charte.Vert, fixedInk: true));

        // Raccourci
        var shortcut = new TextBox { Text = prefs.Shortcut, MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        Charte.StyleField(shortcut);
        var shortcutStatus = new Border { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        shortcut.LostFocus += (_, _) =>
        {
            if (!Hotkey.TryParse(shortcut.Text, out var hotkey))
            {
                Charte.SetStatus(shortcutStatus, StatusKind.Error, "Raccourci invalide. Exemple : Ctrl+Alt+P (au moins Ctrl, Alt, Maj ou Win + une touche).");
                return;
            }
            shortcut.Text = hotkey.Display();
            AiRuntime.Update(p => p with { Phiby = p.Phiby with { Shortcut = hotkey.Display() } });
            Charte.SetStatus(shortcutStatus, StatusKind.Ok, $"Raccourci enregistré : {hotkey.Display()}");
        };
        var enabled = new CheckBox { Content = "Activer Phiby (raccourci global)", IsChecked = prefs.Enabled, Foreground = Charte.InkBrush, FontFamily = Charte.Body, Margin = new Thickness(0, 0, 0, 10) };
        enabled.Click += (_, _) => AiRuntime.Update(p => p with { Phiby = p.Phiby with { Enabled = enabled.IsChecked == true } });
        var hotkeyBox = new StackPanel();
        hotkeyBox.Children.Add(enabled);
        hotkeyBox.Children.Add(Charte.Caption("Raccourci clavier"));
        hotkeyBox.Children.Add(shortcut);
        hotkeyBox.Children.Add(shortcutStatus);
        page.Children.Add(Wrap("Raccourci", hotkeyBox, Charte.Jaune, fixedInk: false));

        // Fournisseur par défaut
        var info = AiProviders.Find(prefs.Provider) ?? AiProviders.OpenAiInfo;
        var provider = new ComboBox { FontFamily = Charte.Body, FontSize = 14, MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0) };
        foreach (var p in AiProviders.Natives) provider.Items.Add(new ComboBoxItem { Content = AiRuntime.IsReady(p.Id) ? p.Label : p.Label + " — pas connecté", Tag = p.Id });
        provider.SelectedIndex = Math.Max(0, AiProviders.Natives.ToList().FindIndex(p => p.Id == info.Id));
        var model = new ComboBox { IsEditable = true, FontFamily = Charte.Body, FontSize = 14, MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0) };
        var effort = new ComboBox { FontFamily = Charte.Body, FontSize = 14, MinWidth = 140, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0) };
        foreach (var (value, label) in Efforts) effort.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        var loading = true;
        void FillModels(ProviderInfo current, string? chosen)
        {
            model.Items.Clear();
            foreach (var m in current.Models) model.Items.Add(m.Id);
            model.Text = chosen is { Length: > 0 } ? chosen : current.DefaultModel;
        }
        FillModels(info, prefs.Model);
        effort.SelectedIndex = Math.Max(0, Array.FindIndex(Efforts, e => e.Value == prefs.Effort));
        loading = false;
        void SaveDefaults()
        {
            if (loading || provider.SelectedItem is not ComboBoxItem { Tag: string id } || effort.SelectedItem is not ComboBoxItem { Tag: string level }) return;
            AiRuntime.Update(p => p with { Phiby = p.Phiby with { Provider = id, Model = model.Text.Trim(), Effort = level } });
        }
        provider.SelectionChanged += (_, _) =>
        {
            if (loading || provider.SelectedItem is not ComboBoxItem { Tag: string id }) return;
            var picked = AiProviders.Find(id) ?? AiProviders.OpenAiInfo;
            loading = true;
            FillModels(picked, null);
            effort.SelectedIndex = Math.Max(0, Array.FindIndex(Efforts, e => e.Value == picked.DefaultEffort));
            loading = false;
            SaveDefaults();
        };
        model.LostFocus += (_, _) => SaveDefaults();
        model.SelectionChanged += (_, _) => { if (model.SelectedItem is string chosen) { model.Text = chosen; SaveDefaults(); } };
        effort.SelectionChanged += (_, _) => SaveDefaults();
        var defaults = new StackPanel();
        var hint = Charte.Body14("Ce que Phiby utilise à chaque ouverture. Tu peux le changer à la volée dans le panneau, pendant que tu tapes ta question.", muted: true);
        hint.Margin = new Thickness(0, 0, 0, 8);
        defaults.Children.Add(hint);
        defaults.Children.Add(Charte.Caption("Fournisseur"));
        defaults.Children.Add(provider);
        var modelLabel = Charte.Caption("Modèle");
        modelLabel.Margin = new Thickness(0, 10, 0, 0);
        defaults.Children.Add(modelLabel);
        defaults.Children.Add(model);
        var effortLabel = Charte.Caption("Effort");
        effortLabel.Margin = new Thickness(0, 10, 0, 0);
        defaults.Children.Add(effortLabel);
        defaults.Children.Add(effort);
        page.Children.Add(Wrap("Fournisseur, modèle et effort par défaut", defaults, Charte.Ciel, fixedInk: false));

        // Méthode du prof
        var styleBox = new StackPanel();
        var style = new ComboBox { FontFamily = Charte.Body, FontSize = 14, MinWidth = 330, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        style.Items.Add(new ComboBoxItem { Content = "Entre-deux : étape par étape, sauf si je force", Tag = TeachingStyle.Balanced });
        style.Items.Add(new ComboBoxItem { Content = "Toujours étape par étape", Tag = TeachingStyle.Guide });
        style.Items.Add(new ComboBoxItem { Content = "Réponse directe, puis explication", Tag = TeachingStyle.Direct });
        style.SelectedIndex = Math.Max(0, style.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (TeachingStyle)i.Tag == prefs.Style));
        style.SelectionChanged += (_, _) => { if (style.SelectedItem is ComboBoxItem { Tag: TeachingStyle s }) AiRuntime.Update(p => p with { Phiby = p.Phiby with { Style = s } }); };
        var styleHint = Charte.Body14("« Je force » : le bouton « Donne la réponse » du panneau, ou tes mots (« donne-moi la réponse »).", muted: true);
        styleHint.FontSize = 13;
        styleHint.Margin = new Thickness(0, 8, 0, 0);
        styleBox.Children.Add(Charte.Caption("Comment le prof t'aide"));
        styleBox.Children.Add(style);
        styleBox.Children.Add(styleHint);
        page.Children.Add(Wrap("Méthode du prof", styleBox, Charte.Rose, fixedInk: false));

        // Autorisations par défaut + dossier
        var permissionsBox = new StackPanel();
        var permissionHint = Charte.Body14("Cochées par défaut à chaque ouverture ; tu les changes d'un clic en haut du panneau. Phiby ne voit rien de plus que ce qui est coché.", muted: true);
        permissionHint.Margin = new Thickness(0, 0, 0, 8);
        permissionsBox.Children.Add(permissionHint);
        CheckBox Permission(string label, bool on, Func<PhibyPermissions, bool, PhibyPermissions> set)
        {
            var box = new CheckBox { Content = label, IsChecked = on, Foreground = Charte.InkBrush, FontFamily = Charte.Body, Margin = new Thickness(0, 4, 0, 0) };
            box.Click += (_, _) => AiRuntime.Update(p => p with { Phiby = p.Phiby with { Permissions = set(p.Phiby.Permissions, box.IsChecked == true) } });
            return box;
        }
        permissionsBox.Children.Add(Permission("Voir mon écran (capture quand Phiby en a besoin)", prefs.Permissions.Screen, (p, v) => p with { Screen = v }));
        permissionsBox.Children.Add(Permission("Lire mon dossier de cours", prefs.Permissions.Folder, (p, v) => p with { Folder = v }));
        permissionsBox.Children.Add(Permission("Lire mon presse-papiers", prefs.Permissions.Clipboard, (p, v) => p with { Clipboard = v }));
        permissionsBox.Children.Add(Permission("Consulter mes cours, notes, devoirs et agenda Nemo", prefs.Permissions.Courses, (p, v) => p with { Courses = v }));

        var folder = new TextBox { Text = prefs.CoursesFolder, IsReadOnly = true, MinWidth = 300, Margin = new Thickness(0, 4, 8, 0) };
        Charte.StyleField(folder);
        var pick = Charte.MakeButton("Choisir…");
        pick.Margin = new Thickness(0, 4, 8, 0);
        pick.Click += (_, _) =>
        {
            using var dialog = new Forms.FolderBrowserDialog { Description = "Le dossier où se trouvent tes cours. Phiby ne verra que ce dossier.", UseDescriptionForTitle = true, SelectedPath = folder.Text };
            if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
            folder.Text = dialog.SelectedPath;
            AiRuntime.Update(p => p with { Phiby = p.Phiby with { CoursesFolder = dialog.SelectedPath } });
        };
        var clear = Charte.MakeButton("Retirer");
        clear.Margin = new Thickness(0, 4, 0, 0);
        clear.Click += (_, _) => { folder.Text = ""; AiRuntime.Update(p => p with { Phiby = p.Phiby with { CoursesFolder = "" } }); };
        var folderRow = new DockPanel();
        DockPanel.SetDock(clear, Dock.Right);
        DockPanel.SetDock(pick, Dock.Right);
        folderRow.Children.Add(clear);
        folderRow.Children.Add(pick);
        folderRow.Children.Add(folder);
        var folderLabel = Charte.Caption("Dossier de cours (Phiby ne voit que celui-là, rien au-dessus)");
        folderLabel.Margin = new Thickness(0, 14, 0, 0);
        permissionsBox.Children.Add(folderLabel);
        permissionsBox.Children.Add(folderRow);
        var folderNote = Charte.Body14("Texte (.txt, .md, .html, .csv, .json…) images (.png, .jpg) et PDF. Les cours mal rangés ne posent pas de problème : Phiby cherche dans les noms ET dans le contenu des fichiers texte.", muted: true);
        folderNote.FontSize = 13;
        folderNote.Margin = new Thickness(0, 6, 0, 0);
        permissionsBox.Children.Add(folderNote);
        page.Children.Add(Wrap("Ce que Phiby a le droit de faire", permissionsBox, Charte.Corail, fixedInk: false));

        // Connexions : résumé, la gestion est dans Réglages
        var connections = new StackPanel();
        foreach (var p in AiProviders.Natives)
        {
            var line = new Border { Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Left };
            var ready = AiRuntime.IsReady(p.Id);
            Charte.SetStatus(line, ready ? StatusKind.Ok : StatusKind.Info, ready ? $"{p.Label} — connecté" : $"{p.Label} — pas connecté");
            connections.Children.Add(line);
        }
        var manage = Charte.MakeButton("Gérer les connexions");
        manage.Margin = new Thickness(0, 8, 0, 0);
        manage.HorizontalAlignment = HorizontalAlignment.Left;
        manage.Click += (_, _) => manageConnections();
        connections.Children.Add(manage);
        page.Children.Add(Wrap("Connexions", connections, Charte.Vert, fixedInk: false));
        return page;
    }

    // ------------------------------------------------------------------ mise en page

    private static UIElement Wrap(string title, UIElement content, System.Windows.Media.Color color, bool fixedInk)
    {
        var inner = new StackPanel();
        var heading = Charte.Title(title, 19);
        heading.Margin = new Thickness(0, 0, 0, 10);
        if (fixedInk) heading.Foreground = Charte.FixedInkBrush;
        inner.Children.Add(heading);
        inner.Children.Add(content);
        var card = Charte.Card3(inner, padding: 20, fill: fixedInk ? color : null);
        card.Margin = new Thickness(0, 0, 0, 18);
        if (!fixedInk)
        {
            // Carte neutre : un trait de couleur à gauche rappelle la section sans colorer le fond (les champs restent lisibles).
            var accent = Charte.AccentBar(color, 48);
            accent.Margin = new Thickness(0, 0, 0, 10);
            inner.Children.Insert(0, accent);
        }
        return card;
    }
}
