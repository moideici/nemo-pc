using System.Windows;
using System.Windows.Controls;
using NemoPc.Core.Api;
using NemoPc.Core.Assistants;
using NemoPc.Core.Scheduling;
using NemoPc.Core.Storage;

namespace NemoPc;

/// <summary>Adresse du serveur + jeton (celui d'un profil de nemo — voir « Profils et jetons » dans /admin/profils).</summary>
internal sealed class SettingsWindow : Window
{
    private readonly TextBox _code = new();
    private readonly Button _link = Charte.MakeButton("Relier ce PC", ButtonKind.Primary);
    private readonly TextBox _url = new();
    private readonly PasswordBox _token = new();
    private readonly CheckBox _chatGpt = new() { Content = "Construire les séances avec ChatGPT au lieu de Claude" };
    private readonly Border _status = new() { Margin = new Thickness(0, 12, 3, 0), Visibility = Visibility.Collapsed };
    private readonly Button _test = Charte.MakeButton("Tester la connexion");
    private readonly Button _save = Charte.MakeButton("Enregistrer", ButtonKind.Primary);

    public AppConfig? Result { get; private set; }

    private readonly bool _firstRun;

    public SettingsWindow(AppConfig? current)
    {
        // Premier lancement (revue du tour 2, M2) : une fenêtre de bienvenue « Relie ce PC » où le code de liaison est l'action principale ;
        // l'adresse et le jeton se replient sous « Avec un jeton », comme sur Android. Fermer sans relier demande confirmation (avant :
        // l'app quittait sans un mot).
        _firstRun = current is null;
        Title = _firstRun ? "Bienvenue dans Nemo" : "Nemo — réglages";
        Width = 540;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Charte.StyleWindow(this);
        Background = Charte.GridBrush();
        Topmost = true;
        if (_firstRun) _link.IsDefault = true; else _save.IsDefault = true;

        _url.Text = current?.ServerUrl ?? AppConfig.DefaultServerUrl;
        _token.Password = current?.Token ?? "";
        _chatGpt.IsChecked = AssistantSite.From(current?.Assistant) == AssistantSite.ChatGpt;
        _chatGpt.Foreground = Charte.InkBrush;
        _chatGpt.FontFamily = Charte.Body;
        Charte.StyleField(_url);
        Charte.StyleField(_token);
        Charte.StyleField(_code);

        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(Charte.Logo(40));
        var title = Charte.Title(_firstRun ? "Relie ce PC à ton compte Nemo" : "Réglages", 24);
        title.Margin = new Thickness(0, 14, 0, 14);
        panel.Children.Add(title);

        var form = new StackPanel();
        // Le plus simple : le code affiché sur le tableau de bord du site (« Relier un appareil ») remplace l'adresse et le jeton à recopier.
        var codeBox = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        codeBox.Children.Add(Charte.Caption("Code de liaison"));
        var codeHint = Charte.Body14("Sur le site Nemo : « Réglages et outils » puis « Relier un appareil ». Tape ici le code affiché (ex. ABCD-EFGH).", muted: true);
        codeHint.FontSize = 13;
        codeHint.Margin = new Thickness(0, 4, 0, 0);
        codeBox.Children.Add(codeHint);
        _code.Margin = new Thickness(0, 6, 0, 0);
        codeBox.Children.Add(_code);
        _link.Margin = new Thickness(0, 8, 0, 0);
        _link.HorizontalAlignment = HorizontalAlignment.Left;
        codeBox.Children.Add(_link);
        form.Children.Add(new Border { Background = Charte.CardBrush, BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(Charte.Stroke), CornerRadius = new CornerRadius(16), Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 14), Child = codeBox });
        var advanced = new StackPanel();
        var expander = new Expander
        {
            Header = new TextBlock { Text = "Avec un jeton (adresse du serveur et jeton, à la main)", FontFamily = Charte.Body, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Charte.InkBrush },
            IsExpanded = !_firstRun, Content = advanced, Margin = new Thickness(0, 0, 0, 4), Foreground = Charte.InkBrush
        };
        form.Children.Add(expander);
        form = advanced;
        form.Children.Add(Charte.Caption("Adresse du serveur"));
        _url.Margin = new Thickness(0, 4, 0, 0);
        form.Children.Add(_url);
        var tokenLabel = Charte.Caption("Jeton (ou lien « …/?key=nm_… »)");
        tokenLabel.Margin = new Thickness(0, 14, 0, 0);
        form.Children.Add(tokenLabel);
        _token.Margin = new Thickness(0, 4, 0, 0);
        form.Children.Add(_token);
        var hint = Charte.Body14("Le jeton est chiffré sur ce PC (compte Windows). Il donne accès à TON planning et à tes exercices.", muted: true);
        hint.FontSize = 13;
        hint.Margin = new Thickness(0, 8, 0, 0);
        form.Children.Add(hint);
        _chatGpt.Margin = new Thickness(0, 14, 0, 0);
        form.Children.Add(_chatGpt);
        var gptHint = Charte.Body14("Ajoute d'abord Nemo à ChatGPT (menu de l'icône Nemo). Pris en compte dès la prochaine séance.", muted: true);
        gptHint.FontSize = 13;
        gptHint.Margin = new Thickness(0, 4, 0, 0);
        form.Children.Add(gptHint);
        panel.Children.Add(Charte.Card3((UIElement)expander.Parent, Charte.Ink));

        // Déjà relié : Enregistrer (principal), puis tester. Premier lancement : le code relie et enregistre d'un coup ; Enregistrer (jeton) est secondaire.
        if (_firstRun) { _save.Background = Charte.CardBrush; _save.Foreground = Charte.InkBrush; }
        var buttons = Ui.Buttons(_save, _test);
        buttons.Margin = new Thickness(0, 0, 0, 0);
        var footer = new StackPanel { Margin = new Thickness(24, 10, 24, 18) };
        footer.Children.Add(buttons);
        footer.Children.Add(_status);
        panel.Margin = new Thickness(24, 24, 24, 4);
        Ui.FitDialog(this, panel, footer: footer);

        _link.Click += async (_, _) => await LinkAsync();
        _test.Click += async (_, _) => await TestAsync();
        _save.Click += (_, _) => Save();
        Closing += (_, e) =>
        {
            if (!_firstRun || Result is not null) return;
            if (!ConfirmDialog.Ask(this, "Quitter Nemo ?", "Ce PC n'est pas encore relié à ton compte : sans ça, Nemo ne peut rien faire. Tu pourras le relier en relançant Nemo.",
                    "Quitter Nemo", "Relier ce PC", destructive: true))
                e.Cancel = true;
        };
    }

    /// <summary>Build livré : https:// seulement (revue sécurité tour 3, C3).</summary>
    private const string InvalidServerMessage = "Adresse du serveur invalide (https:// obligatoire).";

    private void Fail(string text) => Charte.SetStatus(_status, StatusKind.Error, text);

    /// <summary>Échange le code de liaison contre le jeton, remplit les champs ; l'élève n'a plus qu'à enregistrer.</summary>
    private async Task LinkAsync()
    {
        if (LinkCode.Normalize(_code.Text) is not { } code)
        {
            Fail("Ce code n'est pas valide (8 caractères, ex. ABCD-EFGH).");
            return;
        }
        var server = AppConfig.NormalizeServerUrl(_url.Text, BuildFlags.DevToolsAllowed);
        if (server is null)
        {
            Fail(InvalidServerMessage);
            return;
        }
        _link.IsEnabled = false;
        Charte.SetStatus(_status, StatusKind.Info, "Liaison…");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var (linkedServer, token) = await LinkCode.RedeemAsync(http, server, code);
            _url.Text = linkedServer;
            _token.Password = token;
            _code.Text = "";
            Charte.SetStatus(_status, StatusKind.Ok, "Relié.");
            if (_firstRun) Save(); // premier lancement : relier suffit, pas de second bouton à trouver
            else Charte.SetStatus(_status, StatusKind.Ok, "Relié — clique sur « Enregistrer » pour l'appliquer.");
        }
        catch (NemoApiException ex)
        {
            Fail(UserMessage.From(ex));
        }
        finally
        {
            _link.IsEnabled = true;
        }
    }

    private AppConfig? Read()
    {
        var url = AppConfig.NormalizeServerUrl(_url.Text, BuildFlags.DevToolsAllowed);
        var token = AppConfig.ExtractToken(_token.Password);
        if (url is null)
        {
            Fail(InvalidServerMessage);
            return null;
        }
        if (token.Length == 0)
        {
            Fail("Colle ton jeton.");
            return null;
        }
        return new AppConfig(url, token, _chatGpt.IsChecked == true ? AssistantSite.ChatGpt.Id : null);
    }

    private async Task TestAsync()
    {
        if (Read() is not { } config) return;
        _test.IsEnabled = false;
        Charte.SetStatus(_status, StatusKind.Info, "Connexion…");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var plan = await new NemoApiClient(http, config).GetPlanAsync(3);
            var count = plan.AllSessions.Count();
            if (plan.Reliable) Charte.SetStatus(_status, StatusKind.Ok, $"Connexion OK — {count} séance(s) prévue(s) sur 3 jours. Planning fiable.");
            else Charte.SetStatus(_status, StatusKind.Highlight, $"Connexion OK — {count} séance(s) prévue(s) sur 3 jours. Planning NON fiable, le PC ne se verrouillera pas. " + PlanReliability.Message(plan));
        }
        catch (NemoApiException ex)
        {
            Log.Warn($"Vérification de la connexion impossible ({ex.Status}) : {ex.Message}");
            Fail(ex.Status == 401 ? "Ce jeton n'est pas (ou plus) valable. Relie plutôt ce PC avec le code du site." : UserMessage.From(ex));
        }
        finally
        {
            _test.IsEnabled = true;
        }
    }

    private void Save()
    {
        if (Read() is not { } config) return;
        Result = config;
        DialogResult = true;
    }
}
