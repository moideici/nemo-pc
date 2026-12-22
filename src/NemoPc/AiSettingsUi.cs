using System.Windows;
using System.Windows.Controls;
using NemoPc.Core.Ai;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>
/// Les écrans de réglages de l'IA native, à la charte : comptes de chaque fournisseur (plusieurs par fournisseur, test, compte par défaut), modèle et effort,
/// fournisseur qui construit les sessions, migration depuis l'ancien système, et page de Phiby. Les valeurs vivent dans <see cref="AiRuntime"/> (réglages) et
/// son coffre (clés, jetons) ; ici, seulement l'affichage.
/// </summary>
internal static class AiSettingsUi
{
    private static readonly (string Value, string Label)[] Efforts = [("auto", "Auto"), ("low", "Faible"), ("medium", "Moyen"), ("high", "Élevé")];

    private static string Short(string providerId) => providerId switch { AiProviders.OpenAi => "OpenAI", AiProviders.Gemini => "Gemini", AiProviders.Nvidia => "NVIDIA", _ => "Claude API" };

    // ------------------------------------------------------------------ migration depuis l'ancien système

    /// <summary>La carte « Passer au nouveau système » : proposée tant que les sessions passent par ChatGPT dans son site ; une fois faite, elle dit où l'on en est.</summary>
    /// <summary>
    /// « Connecter un autre compte » : ouvre la connexion par code d'appareil d'un NOUVEAU compte ChatGPT (quand les autres sont à court de crédit ou à reconnecter),
    /// puis relit la liste des modèles. Utilisable depuis l'accueil, les réglages et l'écran d'attente de génération.
    /// </summary>
    public static void ConnectAnotherAccount(Window? owner, Action? after = null)
    {
        var count = AiRuntime.Prefs.Ordered(AiProviders.OpenAi).Count;
        var dialog = new DeviceCodeWindow(null, $"Compte {count + 1}") { Owner = owner is { IsVisible: true } ? owner : null };
        dialog.ShowDialog();
        if (dialog.Account is not null) _ = AiRuntime.RefreshModelsAsync(AiProviders.OpenAi);
        after?.Invoke();
    }

    public static UIElement? MigrationCard(Window owner, Action refresh)
    {
        var migrated = AiRuntime.Prefs.SessionProvider == AiProviders.OpenAi;
        if (!migrated && !ChatGptMigration.ShouldOffer(AiRuntime.Prefs, Core.Assistants.AssistantSite.Current.Id)) return null;
        var content = new StackPanel();
        var button = Charte.MakeButton(migrated ? "Revoir ou annuler la migration" : "Passer au nouveau système", migrated ? ButtonKind.Secondary : ButtonKind.Primary);
        button.Margin = new Thickness(0, 14, 0, 0);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Click += (_, _) =>
        {
            new MigrationWindow { Owner = owner.IsVisible ? owner : null }.ShowDialog();
            refresh();
        };
        content.Children.Add(button);
        return Ui.Panel(
            migrated ? "Nouveau système actif" : "Passe au nouveau système",
            migrated
                ? "Tes séances et Phiby passent par OpenAI, sans page à l'écran. Si OpenAI échoue, Nemo retombe tout seul sur ton assistant du site."
                : "ChatGPT est encore piloté dans une page web. Un seul bouton connecte ton compte, teste vraiment le modèle avec les outils Nemo, puis bascule tout. Rien n'est changé si le test échoue.",
            content, migrated ? Charte.Vert : Charte.Rose);
    }

    // ------------------------------------------------------------------ « Qui construit mes sessions ? »

    public static UIElement SessionProviderCard()
    {
        var readyProviders = AiProviders.Natives.Where(p => AiRuntime.IsReady(p.Id)).ToList();
        // Automatique (défaut, recommandé) : l'IA connectée construit TOUT, le site ne sert qu'en dernier recours. « Site seulement » : le choix de ne jamais utiliser l'IA connectée.
        var labels = new List<string> { "Automatique" };
        labels.AddRange(readyProviders.Select(p => Short(p.Id)));
        labels.Add("Site seulement");
        var prefs = AiRuntime.Prefs;
        var selected = prefs.SiteOnly ? labels.Count - 1 : Math.Max(0, readyProviders.FindIndex(p => p.Id == prefs.SessionProvider) + 1);

        var box = new StackPanel();
        box.Children.Add(Ui.Segmented(labels, selected, index =>
        {
            if (index == labels.Count - 1) AiRuntime.Update(p => p with { SiteOnly = true });
            else AiRuntime.Update(p => p with { SiteOnly = false, SessionProvider = index == 0 ? "" : readyProviders[index - 1].Id });
        }, Charte.Jaune));
        var current = AiRuntime.SessionProviderIfNative();
        box.Children.Add(Ui.Hint(prefs.SiteOnly
            ? $"Tes séances passent toujours par la page de {Core.Assistants.AssistantSite.Current.Label} : c'est plus fragile (commande absente, outils refusés par les réglages de Claude, séance écrite mais jamais publiée). Choisis « Automatique » pour qu'elles se fassent toutes seules."
            : readyProviders.Count == 0
                ? "Aucune IA n'est connectée : tes séances passent par le site de l'assistant, qui peut échouer sans prévenir. Connecte un fournisseur ci-dessous : la séance se prépare alors toute seule, sans page à l'écran."
                : $"{(current is null ? "" : Short(current.Id) + " construit tes séances. ")}Séance programmée, préparation à l'avance, « revoir aujourd'hui » : tout se fait en arrière-plan, sans page à l'écran. Si ton IA échoue, Nemo essaie les autres, puis le site de l'assistant en dernier recours.", 0));
        var sound = new CheckBox { Content = "Son quand la séance est prête", IsChecked = prefs.ReadySound, Foreground = Charte.InkBrush, FontFamily = Charte.Body, Margin = new Thickness(0, 12, 0, 0) };
        sound.Click += (_, _) => AiRuntime.Update(p => p with { ReadySound = sound.IsChecked == true });
        box.Children.Add(sound);
        box.Children.Add(Ui.Hint("Coupé pendant le mode Concentration et les heures calmes.", 0));
        return Ui.Panel("Qui construit mes séances ?", null, box);
    }

    // ------------------------------------------------------------------ comptes

    public static UIElement ProvidersSection(Window owner, Action refresh)
    {
        var all = new StackPanel();
        all.Children.Add(Ui.GroupTitle("Fournisseurs et comptes", Charte.Vert));
        all.Children.Add(Ui.Hint("Connecte un ou plusieurs comptes par fournisseur : quand l'un atteint sa limite, le suivant prend le relais tout seul. Claude Pro/Max ne peut pas servir ici (interdit hors des outils d'Anthropic) : pour Claude, une clé d'API, ou le site.", 0));
        ((TextBlock)all.Children[1]).Margin = new Thickness(0, 0, 0, 14);
        var colors = new[] { Charte.Vert, Charte.Ciel, Charte.Rose };
        for (var i = 0; i < AiProviders.Natives.Count; i++)
            all.Children.Add(ProviderCard(owner, AiProviders.Natives[i], colors[i % colors.Length], refresh));
        return all;
    }

    private static UIElement ProviderCard(Window owner, ProviderInfo info, System.Windows.Media.Color color, Action refresh)
    {
        var box = new StackPanel();
        var accounts = AiRuntime.Prefs.Ordered(info.Id);

        // En-tête : l'état et le bouton d'ajout.
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var addPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 8) };
        var add = Ui.Small(accounts.Count == 0 ? "Connecter un compte" : "Ajouter un compte", accounts.Count == 0 ? ButtonKind.Primary : ButtonKind.Secondary);
        add.Click += (_, _) =>
        {
            addPanel.Visibility = addPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (addPanel.Visibility == Visibility.Visible) Motion.Reveal(addPanel, 0, 8, 240);
        };
        DockPanel.SetDock(add, Dock.Right);
        head.Children.Add(add);
        var ready = accounts.Count(AiRuntime.AccountReady);
        var summary = Charte.Body14(accounts.Count == 0 ? "Aucun compte" : ready == accounts.Count ? $"{ready} compte{(ready > 1 ? "s" : "")} connecté{(ready > 1 ? "s" : "")}" : $"{ready} sur {accounts.Count} connecté{(ready > 1 ? "s" : "")}", muted: true);
        summary.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(summary);
        box.Children.Add(head);

        // Ajout d'un compte : un nom, puis la connexion (code d'appareil) ou la clé.
        var label = new TextBox { Text = $"Compte {accounts.Count + 1}", MinWidth = 220, MaxLength = 40 };
        Charte.StyleField(label);
        addPanel.Children.Add(Charte.Caption("Nom du compte (pour t'y retrouver)"));
        label.Margin = new Thickness(0, 4, 0, 8);
        addPanel.Children.Add(label);
        if (info.Auth == AuthKind.DeviceCode)
        {
            var connect = Ui.Small("Connecter ce compte ChatGPT", ButtonKind.Primary);
            connect.HorizontalAlignment = HorizontalAlignment.Left;
            connect.Click += (_, _) =>
            {
                new DeviceCodeWindow(null, label.Text) { Owner = owner.IsVisible ? owner : null }.ShowDialog();
                refresh();
            };
            addPanel.Children.Add(connect);
            addPanel.Children.Add(Ui.Hint("Tu te connectes sur le site d'OpenAI avec un code. À activer d'abord dans ChatGPT : Réglages → Sécurité → authentification par code d'appareil pour Codex.", 8));
        }
        else
        {
            var key = new PasswordBox { MinWidth = 280 };
            Charte.StyleField(key);
            var save = Ui.Small("Enregistrer la clé", ButtonKind.Primary);
            var status = new Border { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
            save.Margin = new Thickness(8, 0, 0, 0);
            save.Click += (_, _) =>
            {
                var value = key.Password.Trim();
                if (value.Length < 10) { Charte.SetStatus(status, StatusKind.Error, "Cette clé semble trop courte."); return; }
                var account = AiAccount.New(info.Id, label.Text);
                AiRuntime.Vault.Set(account.SecretName, value);
                AiRuntime.Update(p => p.WithAccount(account));
                _ = AiRuntime.RefreshModelsAsync(info.Id);
                refresh();
            };
            var row = new DockPanel();
            DockPanel.SetDock(save, Dock.Right);
            row.Children.Add(save);
            row.Children.Add(key);
            addPanel.Children.Add(Charte.Caption("Clé d'API"));
            row.Margin = new Thickness(0, 4, 0, 0);
            addPanel.Children.Add(row);
            addPanel.Children.Add(status);
            addPanel.Children.Add(Ui.Hint((info.Id == AiProviders.Gemini
                ? "Gratuite sur aistudio.google.com/apikey (palier gratuit limité)."
                : info.Id == AiProviders.Nvidia
                    ? "À créer sur build.nvidia.com. Éteint tant qu'aucune clé n'est donnée ; le modèle se règle plus bas."
                    : "À créer sur console.anthropic.com (facturée au token, séparée de ton abonnement Claude).") + " Elle est chiffrée sur ce PC et n'est jamais envoyée ailleurs que chez le fournisseur.", 8));
        }
        box.Children.Add(addPanel);

        foreach (var account in accounts)
        {
            if (box.Children.Count > 0) box.Children.Add(Ui.Divider(4, 4));
            box.Children.Add(AccountRow(owner, info, account, accounts.Count > 1, refresh));
        }

        // Modèle par défaut et effort du fournisseur (champ libre : un nouveau modèle se tape sans attendre une mise à jour de Nemo).
        box.Children.Add(Ui.Divider(12, 10));
        var choice = AiRuntime.ChoiceFor(info.Id);
        var model = new ComboBox { IsEditable = true, FontFamily = Charte.Body, FontSize = 14, MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 12, 0) };
        foreach (var m in AiRuntime.ModelsFor(info.Id)) model.Items.Add(m.Id);
        model.Text = choice.Model;
        var allowed = Efforts.Where(e => info.HasEffort(e.Value)).ToList();
        string currentEffort = choice.Effort;
        void Save()
        {
            var text = model.Text.Trim();
            if (text.Length == 0) return;
            AiRuntime.Update(p => p.WithChoice(info.Id, new ModelEffort(text, currentEffort)));
        }
        model.LostFocus += (_, _) => Save();
        model.SelectionChanged += (_, _) => { if (model.SelectedItem is string chosen) { model.Text = chosen; Save(); } };
        var effort = Ui.Segmented(allowed.Select(e => e.Label).ToList(), Math.Max(0, allowed.FindIndex(e => e.Value == choice.Effort)), i => { currentEffort = allowed[i].Value; Save(); }, color, 13);
        ((FrameworkElement)effort).Margin = new Thickness(0, 2, 0, 0);
        var line = new WrapPanel();
        var modelBox = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        modelBox.Children.Add(Charte.Caption("Modèle par défaut"));
        modelBox.Children.Add(model);
        var effortBox = new StackPanel();
        effortBox.Children.Add(Charte.Caption("Effort"));
        effortBox.Children.Add(effort);
        line.Children.Add(modelBox);
        line.Children.Add(effortBox);
        box.Children.Add(line);

        // La liste vient du fournisseur lui-même (celle d'un compte Plus n'est pas celle d'un compte Pro, et des modèles disparaissent) : on dit d'où elle vient et on la relit à la demande.
        var refreshRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var age = Ui.Hint(accounts.Any(AiRuntime.AccountReady) ? $"Modèles proposés par {Short(info.Id)} : {AiRuntime.CatalogAge(info.Id)}." : "Liste de secours : connecte un compte pour voir les modèles qui existent vraiment.", 0);
        age.VerticalAlignment = VerticalAlignment.Center;
        age.Margin = new Thickness(0, 0, 12, 0);
        if (accounts.Any(AiRuntime.AccountReady))
        {
            var reload = Ui.Small("Actualiser les modèles");
            reload.Margin = new Thickness(0, 0, 12, 0);
            reload.Click += async (_, _) =>
            {
                reload.IsEnabled = false;
                age.Text = "Lecture de la liste…";
                var result = await AiRuntime.TryRefreshModelsAsync(info.Id);
                if (!result.Ok) age.Text = $"Liste non lue ({result.Why}). {(AiRuntime.Catalog.FetchedAt(info.Id) is null ? "La liste de secours reste." : "La précédente reste.")}";
                else refresh();
                reload.IsEnabled = true;
            };
            refreshRow.Children.Add(reload);
        }
        refreshRow.Children.Add(age);
        box.Children.Add(refreshRow);

        var card = Ui.Panel(info.Label, null, box);
        // Une barre de couleur à la place du fond : les champs restent lisibles.
        if (card.Children.OfType<Border>().LastOrDefault()?.Child is StackPanel inner)
        {
            var accent = Charte.AccentBar(color, 48);
            accent.Margin = new Thickness(0, 0, 0, 10);
            inner.Children.Insert(0, accent);
        }
        return card;
    }

    private static UIElement AccountRow(Window owner, ProviderInfo info, AiAccount account, bool several, Action refresh)
    {
        var ready = AiRuntime.AccountReady(account);
        var isDefault = AiRuntime.Prefs.DefaultAccount.TryGetValue(info.Id, out var def) && def == account.Id;
        var rows = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };

        var top = new WrapPanel();
        top.Children.Add(Ui.Dot(ready));
        var name = new TextBox { Text = account.Label, MinWidth = 150, MaxLength = 40, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Charte.StyleField(name);
        name.FontSize = 14;
        name.LostFocus += (_, _) =>
        {
            if (name.Text.Trim().Length > 0 && name.Text.Trim() != account.Label) AiRuntime.Update(p => p.Renamed(account.Id, name.Text));
        };
        top.Children.Add(name);
        if (isDefault && several) top.Children.Add(Ui.Tag("répond en premier", Charte.Jaune));
        if (!ready) top.Children.Add(Ui.Tag("à reconnecter", Charte.Rose));
        else if (AiRuntime.Cooldowns.CoolingUntil(account.Id) is { } until) top.Children.Add(Ui.Tag($"en pause jusqu'à {until:HH:mm}", Charte.Corail));
        rows.Children.Add(top);

        var result = new StackPanel { Margin = new Thickness(20, 4, 0, 0) };
        var test = Ui.Small("Tester");
        test.Click += async (_, _) =>
        {
            test.IsEnabled = false;
            result.Children.Clear();
            result.Children.Add(Ui.Hint("Test en cours…", 0));
            try
            {
                var mcp = AiRuntime.CreateNemoMcp();
                var steps = await AiHealthCheck.RunAsync(AiRuntime.CreateSingleClient(account), AiRuntime.Prefs.ChoiceFor(info.Id), async ct =>
                {
                    await mcp.ConnectAsync(ct);
                    return mcp.Tools.Select(t => t.Name).ToList();
                }, null, CancellationToken.None);
                result.Children.Clear();
                foreach (var step in steps)
                {
                    var line = new Border { Margin = new Thickness(0, 0, 0, 4), HorizontalAlignment = HorizontalAlignment.Left };
                    Charte.SetStatus(line, step.Ok ? StatusKind.Ok : StatusKind.Error, $"{step.Name} — {step.Detail}");
                    result.Children.Add(line);
                }
                if (steps.Count > 0 && steps[0].Ok) { AiRuntime.Cooldowns.Clear(account.Id); }
            }
            catch (Exception ex)
            {
                result.Children.Clear();
                var line = new Border { HorizontalAlignment = HorizontalAlignment.Left };
                Charte.SetStatus(line, StatusKind.Error, ex.Message);
                result.Children.Add(line);
            }
            finally
            {
                test.IsEnabled = true;
            }
        };
        // « Vérifier le forfait » : le forfait et la consommation lus chez le fournisseur (OpenAI), ou la validité de la clé (Claude, Gemini).
        var plan = Ui.Small("Vérifier le forfait");
        plan.Click += async (_, _) =>
        {
            plan.IsEnabled = false;
            result.Children.Clear();
            result.Children.Add(Ui.Hint("Lecture du forfait…", 0));
            var line = new Border { HorizontalAlignment = HorizontalAlignment.Left };
            try
            {
                var summary = await AiRuntime.CheckAccountAsync(account);
                Charte.SetStatus(line, summary.Contains("limite atteinte", StringComparison.OrdinalIgnoreCase) ? StatusKind.Error : StatusKind.Ok, summary);
            }
            catch (Exception ex)
            {
                Charte.SetStatus(line, StatusKind.Error, ex.Message);
            }
            result.Children.Clear();
            result.Children.Add(line);
            plan.IsEnabled = true;
        };
        var buttons = new List<Button> { test, plan };
        if (several && !isDefault)
        {
            var first = Ui.Small("Répondre en premier");
            first.Click += (_, _) => { AiRuntime.Update(p => p.WithDefaultAccount(account.Id)); refresh(); };
            buttons.Add(first);
        }
        if (info.Auth == AuthKind.DeviceCode)
        {
            var reconnect = Ui.Small(ready ? "Reconnecter" : "Reconnecter ce compte", ready ? ButtonKind.Secondary : ButtonKind.Primary);
            reconnect.Click += (_, _) => { new DeviceCodeWindow(account.Id, account.Label) { Owner = owner.IsVisible ? owner : null }.ShowDialog(); refresh(); };
            buttons.Add(reconnect);
        }
        var remove = Ui.Small("Supprimer");
        remove.Click += (_, _) =>
        {
            if (!ConfirmDialog.Ask(owner, "Supprimer ce compte ?", $"« {account.Label} » sera déconnecté de Nemo (ses jetons ou sa clé sont effacés de ce PC). Ton compte chez {Short(info.Id)} n'est pas touché.", "Supprimer", "Garder", destructive: true)) return;
            AiRuntime.Vault.Remove(account.SecretName);
            AiRuntime.Cooldowns.Clear(account.Id);
            AiRuntime.Update(p => p.WithoutAccount(account.Id));
            refresh();
        };
        buttons.Add(remove);
        var buttonRow = Ui.Buttons([.. buttons]);
        buttonRow.Margin = new Thickness(20, 4, 0, 0);
        rows.Children.Add(buttonRow);
        rows.Children.Add(result);
        return rows;
    }

    // ------------------------------------------------------------------ page de Phiby

    public static UIElement PhibyPage(Action openPhiby, Action manageConnections)
    {
        var prefs = AiRuntime.Prefs.Phiby;
        var page = new StackPanel();

        var intro = new StackPanel();
        var text = Charte.Body14("Un raccourci clavier, et un petit panneau s'ouvre sur le côté de l'écran, par-dessus ce que tu fais. Pose ta question : Phiby regarde ton écran, ton dossier de cours ou ce que tu as copié " +
                                 "(seulement ce que tu autorises) et te répond avec la posture du prof de la matière. Par défaut il ne fait que lire. Tu peux l'autoriser à modifier un fichier de ton dossier " +
                                 "(tu acceptes chaque modification) ou à piloter la souris et le clavier (Échap ou un coup de souris l'arrête). Avec « Internet », il cherche et lit des pages " +
                                 "dans une visionneuse à côté du panneau, sous tes yeux, et peut y cliquer si tu coches « Piloter des pages » (jamais pendant une séance verrouillée).", muted: false);
        text.Foreground = Charte.InkOn(Charte.PhibyRose);
        intro.Children.Add(text);
        var open = Charte.MakeButton("Ouvrir Phiby maintenant", ButtonKind.Primary);
        open.Margin = new Thickness(0, 14, 0, 0);
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Click += (_, _) => openPhiby();
        intro.Children.Add(open);
        page.Children.Add(Ui.Panel("Phiby, ton compagnon", null, intro, Charte.PhibyRose));

        // Raccourci (capture de la combinaison, conflits vérifiés) puis réglages de la fenêtre
        page.Children.Add(Ui.Panel("Raccourci", null, PhibyWindowSettingsUi.ShortcutPanel(prefs)));
        page.Children.Add(PhibyWindowSettingsUi.Build(openPhiby));

        // Fournisseur, modèle et effort par défaut
        var natives = AiProviders.Natives.ToList();
        var info = AiProviders.Find(prefs.Provider) ?? AiProviders.OpenAiInfo;
        var model = new ComboBox { IsEditable = true, FontFamily = Charte.Body, FontSize = 14, MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0) };
        var currentProvider = info.Id;
        var currentEffort = prefs.Effort;
        var effortHost = new ContentControl();
        void FillModels(ProviderInfo current, string? chosen)
        {
            model.Items.Clear();
            foreach (var m in AiRuntime.ModelsFor(current.Id)) model.Items.Add(m.Id);
            model.Text = chosen is { Length: > 0 } ? chosen : AiRuntime.ChoiceFor(current.Id).Model;
        }
        void SaveDefaults() => AiRuntime.Update(p => p with { Phiby = p.Phiby with { Provider = currentProvider, Model = model.Text.Trim(), Effort = currentEffort } });
        void BuildEffort(ProviderInfo current)
        {
            var allowed = Efforts.Where(e => current.HasEffort(e.Value)).ToList();
            if (!allowed.Any(e => e.Value == currentEffort)) currentEffort = current.DefaultEffort;
            effortHost.Content = Ui.Segmented(allowed.Select(e => e.Label).ToList(), Math.Max(0, allowed.FindIndex(e => e.Value == currentEffort)), i => { currentEffort = allowed[i].Value; SaveDefaults(); }, Charte.Ciel, 13);
        }
        FillModels(info, prefs.Model);
        BuildEffort(info);
        model.LostFocus += (_, _) => SaveDefaults();
        model.SelectionChanged += (_, _) => { if (model.SelectedItem is string chosen) { model.Text = chosen; SaveDefaults(); } };
        var providerPick = Ui.Segmented(natives.Select(p => Short(p.Id) + (AiRuntime.IsReady(p.Id) ? "" : " ✕")).ToList(), Math.Max(0, natives.FindIndex(p => p.Id == info.Id)), i =>
        {
            var picked = natives[i];
            currentProvider = picked.Id;
            currentEffort = picked.DefaultEffort;
            FillModels(picked, null);
            BuildEffort(picked);
            SaveDefaults();
        }, Charte.PhibyRose);
        var defaults = new StackPanel();
        defaults.Children.Add(Ui.Hint("Ce que Phiby utilise à chaque ouverture. Tu peux le changer à la volée dans le panneau, pendant que tu tapes ta question. ✕ = pas de compte connecté.", 0));
        ((TextBlock)defaults.Children[0]).Margin = new Thickness(0, 0, 0, 10);
        defaults.Children.Add(Charte.Caption("Fournisseur"));
        ((FrameworkElement)providerPick).Margin = new Thickness(0, 4, 0, 14);
        defaults.Children.Add(providerPick);
        defaults.Children.Add(Charte.Caption("Modèle"));
        defaults.Children.Add(model);
        var effortLabel = Charte.Caption("Effort");
        effortLabel.Margin = new Thickness(0, 14, 0, 4);
        defaults.Children.Add(effortLabel);
        defaults.Children.Add(effortHost);
        page.Children.Add(Ui.Panel("Fournisseur, modèle et effort par défaut", null, defaults));

        // Méthode du prof
        var styleBox = new StackPanel();
        var styles = new[] { TeachingStyle.Balanced, TeachingStyle.Guide, TeachingStyle.Direct };
        styleBox.Children.Add(Ui.Segmented(["Entre-deux", "Étape par étape", "Direct"], Math.Max(0, Array.IndexOf(styles, prefs.Style)),
            i => AiRuntime.Update(p => p with { Phiby = p.Phiby with { Style = styles[i] } }), Charte.PhibyRose));
        styleBox.Children.Add(Ui.Hint("Entre-deux : étape par étape, sauf si tu forces. « Je force » : le bouton « Donne la réponse » du panneau, ou tes mots (« donne-moi la réponse »).", 0));
        page.Children.Add(Ui.Panel("Comment le prof t'aide", null, styleBox));

        // Autorisations par défaut + dossier
        var permissionsBox = new StackPanel();
        permissionsBox.Children.Add(Ui.Hint("Cochées par défaut à chaque ouverture ; tu les changes d'un clic en haut du panneau. Phiby ne voit rien de plus que ce qui est coché.", 0));
        CheckBox Permission(string label, bool on, Func<PhibyPermissions, bool, PhibyPermissions> set)
        {
            var box = new CheckBox { Content = label, IsChecked = on, Foreground = Charte.InkBrush, FontFamily = Charte.Body, Margin = new Thickness(0, 8, 0, 0) };
            box.Click += (_, _) => AiRuntime.Update(p => p with { Phiby = p.Phiby with { Permissions = set(p.Phiby.Permissions, box.IsChecked == true) } });
            return box;
        }
        permissionsBox.Children.Add(Permission("Voir mon écran (capture quand Phiby en a besoin)", prefs.Permissions.Screen, (p, v) => p with { Screen = v }));
        permissionsBox.Children.Add(Permission("Lire mon dossier de cours", prefs.Permissions.Folder, (p, v) => p with { Folder = v }));
        permissionsBox.Children.Add(Permission("Lire mon presse-papiers", prefs.Permissions.Clipboard, (p, v) => p with { Clipboard = v }));
        permissionsBox.Children.Add(Permission("Lire le fichier ouvert (Word, Excel, PowerPoint, PDF) dans la fenêtre que j'utilise", prefs.Permissions.OpenFile, (p, v) => p with { OpenFile = v }));
        permissionsBox.Children.Add(Permission("Consulter mes cours, notes, devoirs et agenda Nemo", prefs.Permissions.Courses, (p, v) => p with { Courses = v }));
        // Internet : décoché par défaut ; tout s'affiche dans la visionneuse, à côté du panneau, et jamais pendant une séance verrouillée.
        permissionsBox.Children.Add(Permission("Internet : chercher et lire des pages web dans la visionneuse de Phiby (tu vois tout ce qu'il ouvre ; jamais pendant une séance verrouillée)", prefs.Permissions.Web, (p, v) => p with { Web = v, WebControl = v && p.WebControl }));
        // Les deux droits d'agir (décochés par défaut), mêmes libellés que dans le panneau : un parent voit ici TOUT ce que Phiby peut faire.
        permissionsBox.Children.Add(Ui.Hint("Laisser Phiby agir (désactivé par défaut) :", 0));
        permissionsBox.Children.Add(Permission("Modifier mes fichiers (fichiers texte du dossier ; tu autorises chaque modification, une sauvegarde est gardée)", prefs.Permissions.Edit, (p, v) => p with { Edit = v }));
        permissionsBox.Children.Add(Permission("Contrôler mon PC (souris et clavier ; Échap ou un coup de souris l'arrête)", prefs.Permissions.Control, (p, v) => p with { Control = v, Screen = v || p.Screen }));
        permissionsBox.Children.Add(Permission("Piloter des pages (cliquer, écrire, faire défiler dans la visionneuse ; jamais de mot de passe, d'achat ni de téléchargement ; Échap l'arrête)", prefs.Permissions.WebControl, (p, v) => p with { WebControl = v, Web = v || p.Web }));

        var folder = new TextBox { Text = prefs.CoursesFolder, IsReadOnly = true, MinWidth = 300, Margin = new Thickness(0, 4, 8, 0) };
        Charte.StyleField(folder);
        var pick = Ui.Small("Choisir…");
        pick.Margin = new Thickness(0, 4, 8, 0);
        pick.Click += (_, _) =>
        {
            using var dialog = new Forms.FolderBrowserDialog { Description = "Le dossier où se trouvent tes cours. Phiby ne verra que ce dossier.", UseDescriptionForTitle = true, SelectedPath = folder.Text };
            if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
            folder.Text = dialog.SelectedPath;
            AiRuntime.Update(p => p with { Phiby = p.Phiby with { CoursesFolder = dialog.SelectedPath } });
        };
        var clear = Ui.Small("Retirer");
        clear.Margin = new Thickness(0, 4, 0, 0);
        clear.Click += (_, _) => { folder.Text = ""; AiRuntime.Update(p => p with { Phiby = p.Phiby with { CoursesFolder = "" } }); };
        var folderRow = new DockPanel();
        DockPanel.SetDock(clear, Dock.Right);
        DockPanel.SetDock(pick, Dock.Right);
        folderRow.Children.Add(clear);
        folderRow.Children.Add(pick);
        folderRow.Children.Add(folder);
        var folderLabel = Charte.Caption("Dossier de cours (Phiby ne voit que celui-là, rien au-dessus)");
        folderLabel.Margin = new Thickness(0, 16, 0, 0);
        permissionsBox.Children.Add(folderLabel);
        permissionsBox.Children.Add(folderRow);
        permissionsBox.Children.Add(Ui.Hint("Texte (.txt, .md, .csv, .json…), Word, Excel, PowerPoint, LibreOffice (.odt, .ods, .odp), livres .epub, pages web enregistrées (.html, .mhtml), .rtf, carnets .ipynb, images et PDF (même scannés). Les cours mal rangés ne posent pas de problème : Phiby cherche dans les noms ET dans le contenu des fichiers texte."));

        // Le moteur de la recherche web : aucune clé, la page de résultats s'ouvre dans la visionneuse.
        var searchLabel = Charte.Caption("Moteur de recherche (droit « Internet »)");
        searchLabel.Margin = new Thickness(0, 16, 0, 0);
        permissionsBox.Children.Add(searchLabel);
        var search = new TextBox { Text = prefs.SearchUrl, MinWidth = 300, Margin = new Thickness(0, 4, 0, 0) };
        Charte.StyleField(search);
        System.Windows.Automation.AutomationProperties.SetName(search, "Adresse du moteur de recherche");
        var searchHint = Ui.Hint("");
        void ShowSearch() => searchHint.Text = string.IsNullOrWhiteSpace(search.Text)
            ? "Vide = DuckDuckGo, filtre strict des contenus. Tu peux mettre l'adresse https du moteur de ton lycée, avec {q} à la place des mots cherchés."
            : WebSearch.Template(search.Text) == WebSearch.DefaultTemplate ? "Adresse refusée (https, avec {q}, hors réseau local) : DuckDuckGo est utilisé." : "Phiby cherchera avec ce moteur.";
        search.LostKeyboardFocus += (_, _) =>
        {
            AiRuntime.Update(p => p with { Phiby = p.Phiby with { SearchUrl = search.Text.Trim() } });
            ShowSearch();
        };
        ShowSearch();
        permissionsBox.Children.Add(search);
        permissionsBox.Children.Add(searchHint);
        page.Children.Add(Ui.Panel("Ce que Phiby a le droit de faire", null, permissionsBox));

        // Connexions : résumé, la gestion est dans Réglages
        var connections = new StackPanel();
        foreach (var p in AiProviders.Natives)
        {
            var line = new Border { Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Left };
            var count = AiRuntime.Prefs.Ordered(p.Id).Count(AiRuntime.AccountReady);
            Charte.SetStatus(line, count > 0 ? StatusKind.Ok : StatusKind.Info, count > 0 ? $"{Short(p.Id)} — {count} compte{(count > 1 ? "s" : "")}" : $"{Short(p.Id)} — pas connecté");
            connections.Children.Add(line);
        }
        var manage = Charte.MakeButton("Gérer les comptes");
        manage.Margin = new Thickness(0, 8, 0, 0);
        manage.HorizontalAlignment = HorizontalAlignment.Left;
        manage.Click += (_, _) => manageConnections();
        connections.Children.Add(manage);
        page.Children.Add(Ui.Panel("Comptes connectés", null, connections));
        return page;
    }
}
