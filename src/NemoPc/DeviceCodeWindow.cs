using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using NemoPc.Core.Ai;

namespace NemoPc;

/// <summary>
/// « Connecter mon compte ChatGPT » : par défaut dans le navigateur (comme « Sign in with ChatGPT » du CLI Codex : écoute locale 127.0.0.1:1455, PKCE),
/// sinon par code à saisir sur la page d'OpenAI (jusqu'à 15 minutes). Dans les deux cas les jetons vont dans le coffre chiffré et aucun mot de passe ne passe par Nemo.
/// Après une erreur, « Réessayer » repart d'une demande neuve (port libéré, nouvel état) ; fermer la fenêtre arrête tout.
/// </summary>
internal sealed class DeviceCodeWindow : Window
{
    private readonly TextBlock _code = new() { FontFamily = Charte.Mono, FontSize = 34, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Charte.FixedInkBrush };
    private readonly Border _codeBox;
    private readonly TextBlock _hint = Charte.Body14("", muted: true);
    private readonly Border _status = new() { Margin = new Thickness(0, 14, 3, 0), Visibility = Visibility.Collapsed };
    private readonly Button _open = Charte.MakeButton("Ouvrir le navigateur", ButtonKind.Primary);
    private readonly Button _copy = Charte.MakeButton("Copier le lien");
    private readonly Button _retry = Charte.MakeButton("Réessayer", ButtonKind.Primary);
    private readonly Button _switch = Charte.MakeButton("Utiliser un code");
    private readonly Button _cancel = Charte.MakeButton("Annuler");
    private readonly CancellationTokenSource _cts = new();
    private CancellationTokenSource _attempt = new();
    private readonly string? _accountId;
    private readonly string _label;
    private bool _byCode;
    private string _url = "";

    /// <summary>Le compte connecté (nouveau, ou celui qu'on vient de reconnecter) ; null tant que la connexion n'a pas abouti.</summary>
    public AiAccount? Account { get; private set; }

    /// <param name="accountId">Reconnecter CE compte (jetons expirés) ; null = ajouter un nouveau compte.</param>
    /// <param name="label">Le nom du nouveau compte (« Perso », « Famille »…).</param>
    public DeviceCodeWindow(string? accountId = null, string label = "Compte ChatGPT")
    {
        _accountId = accountId;
        _label = label;
        Title = "Nemo — connecter ChatGPT";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Charte.StyleWindow(this);
        Background = Charte.GridBrush();
        Topmost = true;

        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(Charte.Title("Connecter ton compte ChatGPT", 22));
        var how = Charte.Body14("Nemo utilisera ton abonnement ChatGPT. Tu te connectes sur le site d'OpenAI : ton mot de passe ne passe jamais par Nemo. Pour un AUTRE compte que celui déjà ouvert dans ton navigateur, déconnecte-toi d'abord de ChatGPT (ou copie le lien dans une fenêtre privée).", muted: true);
        how.Margin = new Thickness(0, 10, 0, 16);
        panel.Children.Add(how);

        _codeBox = new Border
        {
            Background = Charte.B(Charte.Jaune), BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 16, 14, 16),
            Child = _code, Visibility = Visibility.Collapsed
        };
        panel.Children.Add(_codeBox);
        _hint.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(_hint);
        panel.Children.Add(_status);

        var row = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        _open.Click += (_, _) => OpenPage();
        _copy.Click += (_, _) => { try { Clipboard.SetText(_byCode ? _code.Text : _url); } catch (System.Runtime.InteropServices.COMException) { } };
        _retry.Click += async (_, _) => await RunAsync();
        _switch.Click += async (_, _) => { _byCode = !_byCode; await RunAsync(); };
        _cancel.Click += (_, _) => Close();
        row.Children.Add(_open);
        row.Children.Add(_copy);
        row.Children.Add(_retry);
        row.Children.Add(_switch);
        row.Children.Add(_cancel);
        foreach (var button in row.Children.OfType<Button>()) button.Margin = new Thickness(0, 0, 8, 8);
        panel.Children.Add(row);
        Ui.FitDialog(this, panel);

        Loaded += async (_, _) => await RunAsync();
        Closed += (_, _) => { _cts.Cancel(); _attempt.Cancel(); };
    }

    private bool OpenPage()
    {
        if (_url.Length == 0) return false;
        try
        {
            Process.Start(new ProcessStartInfo(_url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Charte.SetStatus(_status, StatusKind.Error, "Le navigateur ne s'ouvre pas. Clique sur « Copier le lien » et colle-le dans ton navigateur : Nemo attend.");
            return false;
        }
    }

    /// <summary>État de l'écran avant chaque tentative : tout ce qui a servi à la précédente est annulé et libéré.</summary>
    private CancellationToken Begin()
    {
        _attempt.Cancel();
        _attempt = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        _url = "";
        _status.Visibility = Visibility.Collapsed;
        _codeBox.Visibility = _byCode ? Visibility.Visible : Visibility.Collapsed;
        _code.Text = "…";
        _hint.Text = _byCode ? "Je demande un code à OpenAI…" : "Je prépare la connexion…";
        _open.Content = _byCode ? "Ouvrir la page d'OpenAI" : "Ouvrir le navigateur";
        _copy.Content = _byCode ? "Copier le code" : "Copier le lien";
        _switch.Content = _byCode ? "Utiliser le navigateur" : "Utiliser un code";
        _open.IsEnabled = _copy.IsEnabled = _retry.IsEnabled = false;
        _retry.Visibility = Visibility.Collapsed;
        return _attempt.Token;
    }

    private async Task RunAsync()
    {
        var ct = Begin();
        OpenAiBrowserLogin? login = null;
        try
        {
            var auth = AiRuntime.NewDeviceAuth();
            OpenAiTokens tokens;
            if (_byCode)
            {
                var code = await auth.RequestCodeAsync(DateTimeOffset.Now, ct);
                _code.Text = code.UserCode;
                _url = code.VerificationUrl;
                _hint.Text = "1. Ouvre la page d'OpenAI.  2. Connecte-toi si besoin et tape ce code.  3. Reviens ici : Nemo attend (15 minutes au plus).";
                _open.IsEnabled = _copy.IsEnabled = true;
                OpenPage();
                tokens = await auth.WaitForTokensAsync(code, () => DateTimeOffset.Now, ct: ct);
            }
            else
            {
                login = OpenAiBrowserLogin.Start(auth);
                _url = login.AuthorizeUrl;
                _hint.Text = "Connecte-toi sur la page d'OpenAI qui s'ouvre, puis reviens ici : Nemo attend (10 minutes au plus). Rien ne s'ouvre ? Copie le lien.";
                _open.IsEnabled = _copy.IsEnabled = true;
                OpenPage();
                tokens = await login.WaitAsync(ct: ct);
            }
            var account = _accountId is not null && AiRuntime.Prefs.Accounts.FirstOrDefault(a => a.Id == _accountId) is { } existing ? existing : AiAccount.New(AiProviders.OpenAi, _label);
            AiRuntime.Vault.Set(account.SecretName, tokens.Serialize());
            AiRuntime.Cooldowns.Clear(account.Id);
            Account = account;
            Log.Info($"OpenAI : compte « {account.Label} » connecté ({(_byCode ? "code" : "navigateur")}).");
            AiRuntime.Update(p => p.WithAccount(account)); // prévient les écrans ouverts
            _ = AiRuntime.RefreshModelsAsync(AiProviders.OpenAi);
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            // fenêtre fermée ou nouvelle tentative : rien à dire
        }
        catch (AiAuthException ex)
        {
            Log.Warn($"OpenAI : connexion impossible ({ex.Kind}) : " + ex.Message);
            Fail(ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Log.Warn("OpenAI : connexion impossible (réseau) : " + ex.Message);
            Fail("OpenAI est injoignable : vérifie ta connexion Internet, puis réessaie.");
        }
        finally
        {
            login?.Dispose();
        }
    }

    private void Fail(string message)
    {
        _code.Text = "—";
        _hint.Text = "";
        Charte.SetStatus(_status, StatusKind.Error, message);
        _open.IsEnabled = _copy.IsEnabled = false;
        _retry.IsEnabled = true;
        _retry.Visibility = Visibility.Visible;
    }
}
