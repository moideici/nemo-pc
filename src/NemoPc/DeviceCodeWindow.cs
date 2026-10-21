using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using NemoPc.Core.Ai;

namespace NemoPc;

/// <summary>
/// « Connecter mon compte ChatGPT » : affiche le code à saisir sur la page d'OpenAI, attend que l'élève l'ait saisi (jusqu'à 15 minutes), puis range les
/// jetons dans le coffre chiffré. Aucun mot de passe ne passe par Nemo : la connexion se fait sur le site d'OpenAI.
/// </summary>
internal sealed class DeviceCodeWindow : Window
{
    private readonly TextBlock _code = new() { FontFamily = Charte.Mono, FontSize = 34, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Charte.FixedInkBrush };
    private readonly TextBlock _hint = Charte.Body14("", muted: true);
    private readonly Border _status = new() { Margin = new Thickness(0, 14, 3, 0), Visibility = Visibility.Collapsed };
    private readonly Button _open = Charte.MakeButton("Ouvrir la page d'OpenAI", ButtonKind.Primary);
    private readonly Button _copy = Charte.MakeButton("Copier le code");
    private readonly Button _cancel = Charte.MakeButton("Annuler");
    private readonly CancellationTokenSource _cts = new();
    private string _url = "";

    public DeviceCodeWindow()
    {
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
        var how = Charte.Body14("Nemo utilisera ton abonnement ChatGPT. Tu te connectes sur le site d'OpenAI avec un code : ton mot de passe ne passe jamais par Nemo.", muted: true);
        how.Margin = new Thickness(0, 10, 0, 16);
        panel.Children.Add(how);

        panel.Children.Add(new Border
        {
            Background = Charte.B(Charte.Jaune), BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 16, 14, 16),
            Child = _code
        });
        _code.Text = "…";
        _hint.Margin = new Thickness(0, 12, 0, 0);
        _hint.Text = "Je demande un code à OpenAI…";
        panel.Children.Add(_hint);
        panel.Children.Add(_status);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        _open.IsEnabled = _copy.IsEnabled = false;
        _open.Click += (_, _) => OpenPage();
        _copy.Click += (_, _) => { try { Clipboard.SetText(_code.Text); } catch (System.Runtime.InteropServices.COMException) { } };
        _cancel.Click += (_, _) => Close();
        row.Children.Add(_open);
        row.Children.Add(_copy);
        row.Children.Add(_cancel);
        panel.Children.Add(row);
        Content = panel;

        Loaded += async (_, _) => await RunAsync();
        Closed += (_, _) => _cts.Cancel();
    }

    private void OpenPage()
    {
        try { Process.Start(new ProcessStartInfo(_url) { UseShellExecute = true }); }
        catch (Exception ex) { Charte.SetStatus(_status, StatusKind.Error, "Impossible d'ouvrir le navigateur : " + ex.Message); }
    }

    private async Task RunAsync()
    {
        try
        {
            var auth = AiRuntime.NewDeviceAuth();
            var code = await auth.RequestCodeAsync(DateTimeOffset.Now, _cts.Token);
            _code.Text = code.UserCode;
            _url = code.VerificationUrl;
            _hint.Text = "1. Ouvre la page d'OpenAI.  2. Connecte-toi si besoin et tape ce code.  3. Reviens ici : Nemo attend (15 minutes au plus).";
            _open.IsEnabled = _copy.IsEnabled = true;
            OpenPage();

            var tokens = await auth.WaitForTokensAsync(code, () => DateTimeOffset.Now, ct: _cts.Token);
            AiRuntime.Vault.Set(SecretVault.OpenAiTokens, tokens.Serialize());
            Log.Info("OpenAI : compte ChatGPT connecté.");
            AiRuntime.Update(p => p); // prévient les écrans ouverts
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            // fenêtre fermée : rien à dire
        }
        catch (AiAuthException ex)
        {
            Log.Warn("OpenAI : connexion impossible : " + ex.Message);
            _code.Text = "—";
            _hint.Text = "";
            Charte.SetStatus(_status, StatusKind.Error, ex.Message);
            _open.IsEnabled = _copy.IsEnabled = false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _code.Text = "—";
            Charte.SetStatus(_status, StatusKind.Error, "OpenAI est injoignable : " + ex.Message);
        }
    }
}
