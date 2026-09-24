using System.Windows;
using System.Windows.Controls;
using NemoPc.Core.Api;
using NemoPc.Core.Storage;

namespace NemoPc;

/// <summary>Adresse du serveur + jeton (celui d'un profil de nemo — voir « Profils et jetons » dans /admin/profils).</summary>
internal sealed class SettingsWindow : Window
{
    private readonly TextBox _url = new();
    private readonly PasswordBox _token = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _test = new() { Content = "Tester la connexion", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _save = new() { Content = "Enregistrer", Padding = new Thickness(12, 4, 12, 4), IsDefault = true };

    public AppConfig? Result { get; private set; }

    public SettingsWindow(AppConfig? current)
    {
        Title = "Nemo — paramètres";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        Topmost = true;

        _url.Text = current?.ServerUrl ?? AppConfig.DefaultServerUrl;
        _token.Password = current?.Token ?? "";

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Adresse du serveur", FontWeight = FontWeights.SemiBold });
        panel.Children.Add(_url);
        panel.Children.Add(new TextBlock { Text = "Jeton (ou lien « …/?key=nm_… »)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 0) });
        panel.Children.Add(_token);
        panel.Children.Add(new TextBlock
        {
            Text = "Le jeton est chiffré sur ce PC (compte Windows). Il donne accès à TON planning et à tes exercices.",
            Foreground = System.Windows.Media.Brushes.Gray,
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(_test);
        buttons.Children.Add(_save);
        panel.Children.Add(buttons);
        panel.Children.Add(_status);
        Content = panel;

        _test.Click += async (_, _) => await TestAsync();
        _save.Click += (_, _) => Save();
    }

    private AppConfig? Read()
    {
        var url = AppConfig.NormalizeServerUrl(_url.Text);
        var token = AppConfig.ExtractToken(_token.Password);
        if (url is null)
        {
            _status.Text = "Adresse du serveur invalide.";
            return null;
        }
        if (token.Length == 0)
        {
            _status.Text = "Colle ton jeton.";
            return null;
        }
        return new AppConfig(url, token);
    }

    private async Task TestAsync()
    {
        if (Read() is not { } config) return;
        _test.IsEnabled = false;
        _status.Text = "Connexion…";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var plan = await new NemoApiClient(http, config).GetPlanAsync(3);
            var count = plan.AllSessions.Count();
            _status.Text = $"Connexion OK — {count} session(s) prévue(s) sur 3 jours. " +
                (plan.Reliable ? "Planning fiable." : "⚠ Planning NON fiable (emploi du temps EcoleDirecte indisponible) : le PC ne se verrouillera pas.");
        }
        catch (NemoApiException ex)
        {
            _status.Text = ex.Status == 401 ? "Jeton refusé (401)." : "Échec : " + ex.Message;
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
