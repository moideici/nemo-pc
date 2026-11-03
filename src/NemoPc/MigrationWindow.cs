using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NemoPc.Core.Ai;

namespace NemoPc;

/// <summary>
/// « Passer au nouveau système » : de ChatGPT dans son site (piloté par Nemo) à OpenAI en natif (sans page). UN bouton, et tout se fait dans l'ordre —
/// connexion du compte, vrai test du modèle avec les vrais outils Nemo, puis bascule des réglages avec le modèle équivalent. Rien n'est basculé tant que le
/// test n'a pas réussi, et l'ancien système reste en secours : on peut annuler à la fin. Fini le pas à pas manuel où l'on peut se tromper.
/// </summary>
internal sealed class MigrationWindow : Window
{
    private enum StepState { Waiting, Running, Done, Failed }

    private sealed class Step
    {
        public required string Title { get; init; }
        public TextBlock Icon { get; } = new() { FontFamily = Charte.Display, FontSize = 18, Width = 30, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Foreground = Charte.InkBrush };
        public TextBlock Detail { get; } = Charte.Body14("", muted: true);
        public Border Row { get; } = new();
        public RotateTransform Spin { get; } = new();
    }

    private readonly List<Step> _steps = [];
    private readonly Border _status = new() { Margin = new Thickness(0, 16, 3, 0), Visibility = Visibility.Collapsed };
    private readonly Button _go = Charte.MakeButton("Commencer la migration", ButtonKind.Primary);
    private readonly Button _undo = Charte.MakeButton("Annuler la migration");
    private readonly Button _close = Charte.MakeButton("Fermer");
    private readonly CancellationTokenSource _cts = new();
    private AiPrefs? _before;
    private bool _running;

    /// <summary>Vrai quand la bascule a eu lieu (et n'a pas été annulée).</summary>
    public bool Migrated { get; private set; }

    public MigrationWindow()
    {
        Title = "Nemo — passer au nouveau système";
        Width = 580;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Charte.StyleWindow(this);
        Background = Charte.GridBrush();
        MaxHeight = SystemParameters.WorkArea.Height - 40;

        var panel = new StackPanel { Margin = new Thickness(26) };
        panel.Children.Add(Charte.Title("Passer au nouveau système", 24));
        var intro = Charte.Body14("Aujourd'hui, ChatGPT travaille dans une page web que Nemo pilote. Le nouveau système appelle OpenAI directement, avec ton abonnement ChatGPT : plus de page à l'écran, plus de clics automatiques qui cassent quand le site change. " +
                                  "Nemo fait tout dans l'ordre et ne bascule que si le test réussit.", muted: true);
        intro.Margin = new Thickness(0, 10, 0, 18);
        panel.Children.Add(intro);

        var list = new StackPanel();
        foreach (var title in new[] { "Ton compte ChatGPT", "Le modèle répond", "Les outils Nemo sont joignables", "Les réglages sont basculés" })
        {
            var step = new Step { Title = title };
            _steps.Add(step);
            var text = new StackPanel();
            text.Children.Add(Charte.Title(title, 16));
            step.Detail.FontSize = 13;
            step.Detail.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(step.Detail);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            step.Icon.RenderTransformOrigin = new Point(0.5, 0.5);
            step.Icon.RenderTransform = step.Spin;
            row.Children.Add(step.Icon);
            row.Children.Add(text);
            step.Row.Child = row;
            step.Row.Padding = new Thickness(10, 8, 10, 9);
            step.Row.Margin = new Thickness(0, 0, 0, 6);
            step.Row.CornerRadius = new CornerRadius(12);
            step.Row.BorderThickness = new Thickness(2);
            list.Children.Add(step.Row);
            Paint(step, StepState.Waiting, "");
        }
        panel.Children.Add(list);
        panel.Children.Add(_status);

        _go.Click += async (_, _) => await RunAsync();
        _undo.Visibility = Visibility.Collapsed;
        _undo.Click += (_, _) => Undo();
        _close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(_go);
        buttons.Children.Add(_undo);
        buttons.Children.Add(_close);
        panel.Children.Add(buttons);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Closed += (_, _) => _cts.Cancel();
        Loaded += (_, _) => Motion.Cascade(_steps.Select(s => (UIElement)s.Row), 70);
    }

    private void Paint(Step step, StepState state, string detail)
    {
        step.Detail.Text = detail;
        step.Detail.Visibility = detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        step.Spin.BeginAnimation(RotateTransform.AngleProperty, null);
        step.Spin.Angle = 0;
        switch (state)
        {
            case StepState.Waiting:
                step.Icon.Text = "○";
                step.Icon.Foreground = Charte.MutedBrush;
                step.Row.Background = Brushes.Transparent;
                step.Row.BorderBrush = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128));
                break;
            case StepState.Running:
                step.Icon.Text = "◐";
                step.Icon.Foreground = Charte.ActionBrush;
                step.Row.Background = Charte.B(Charte.Ciel);
                step.Row.BorderBrush = Charte.LineBrush;
                if (Motion.Enabled) step.Spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { RepeatBehavior = RepeatBehavior.Forever });
                break;
            case StepState.Done:
                step.Icon.Text = "✓";
                step.Icon.Foreground = Charte.FixedInkBrush;
                step.Row.Background = Charte.B(Charte.Vert);
                step.Row.BorderBrush = Charte.LineBrush;
                Motion.Pop(step.Row, 1.025, 300);
                break;
            default:
                step.Icon.Text = "✕";
                step.Icon.Foreground = Charte.FixedInkBrush;
                step.Row.Background = Charte.B(Charte.Rose);
                step.Row.BorderBrush = Charte.LineBrush;
                break;
        }
        if (state is StepState.Done or StepState.Failed or StepState.Running)
        {
            step.Detail.Foreground = Charte.FixedInkBrush;
            foreach (var title in ((StackPanel)((StackPanel)step.Row.Child).Children[1]).Children.OfType<TextBlock>().Take(1)) title.Foreground = Charte.FixedInkBrush;
        }
    }

    private void Fail(Step step, string detail, string summary)
    {
        Paint(step, StepState.Failed, detail);
        Charte.SetStatus(_status, StatusKind.Error, summary + " Rien n'a été changé : ton ancien système fonctionne toujours.");
        _go.Content = "Réessayer";
        _go.IsEnabled = true;
        _running = false;
    }

    private async Task RunAsync()
    {
        if (_running) return;
        _running = true;
        _go.IsEnabled = false;
        _status.Visibility = Visibility.Collapsed;
        foreach (var step in _steps) Paint(step, StepState.Waiting, "");
        var ct = _cts.Token;
        try
        {
            // 1. Le compte
            Paint(_steps[0], StepState.Running, "Je cherche un compte ChatGPT connecté…");
            var account = AiRuntime.Prefs.Ordered(AiProviders.OpenAi).FirstOrDefault(AiRuntime.AccountReady);
            if (account is null)
            {
                Paint(_steps[0], StepState.Running, "Connecte ton compte sur la page d'OpenAI (code affiché dans la fenêtre qui s'ouvre).");
                var window = new DeviceCodeWindow(null, "Mon ChatGPT") { Owner = this };
                if (window.ShowDialog() != true || window.Account is null)
                {
                    Fail(_steps[0], "La connexion n'a pas abouti.", "Connexion annulée ou refusée.");
                    return;
                }
                account = window.Account;
            }
            Paint(_steps[0], StepState.Done, $"« {account.Label} » est connecté.");

            // 2. La liste des modèles que CET abonnement propose maintenant, puis le vrai test : une question au modèle et les outils du serveur Nemo.
            Paint(_steps[1], StepState.Running, "Je lis les modèles proposés par ton abonnement…");
            await AiRuntime.RefreshModelsAsync(AiProviders.OpenAi, ct);
            var catalog = AiRuntime.Catalog.Get(AiProviders.OpenAi);
            var choice = ChatGptMigration.MapModel(ModelSettings.Current.ChatGptModel, catalog);
            Paint(_steps[1], StepState.Running, $"Question de test à {choice.Model}…");
            Paint(_steps[2], StepState.Waiting, "");
            var mcp = AiRuntime.CreateNemoMcp();
            var steps = await AiHealthCheck.RunAsync(AiRuntime.CreateSingleClient(account), choice, async token =>
            {
                Dispatcher.Invoke(() => Paint(_steps[2], StepState.Running, "Connexion au serveur Nemo…"));
                await mcp.ConnectAsync(token);
                return mcp.Tools.Select(t => t.Name).ToList();
            }, step => Dispatcher.Invoke(() =>
            {
                var target = _steps[step.Name == AiHealthCheck.ModelStep ? 1 : 2];
                Paint(target, step.Ok ? StepState.Done : StepState.Failed, step.Detail);
            }), ct);
            if (!AiHealthCheck.AllOk(steps))
            {
                var failed = steps.First(s => !s.Ok);
                Charte.SetStatus(_status, StatusKind.Error, failed.Detail + " Rien n'a été changé : ton ancien système fonctionne toujours.");
                _go.Content = "Réessayer";
                _go.IsEnabled = true;
                _running = false;
                return;
            }

            // 3. La bascule
            Paint(_steps[3], StepState.Running, "J'applique les réglages…");
            _before = AiRuntime.Prefs;
            var chatGptModel = ModelSettings.Current.ChatGptModel;
            AiRuntime.Update(p => ChatGptMigration.Apply(p, chatGptModel, account, catalog));
            Migrated = true;
            Log.Info($"Migration vers OpenAI natif : terminée (compte « {account.Label} », modèle {choice.Model}, effort {choice.Effort}).");
            Paint(_steps[3], StepState.Done, $"Sessions et Phiby passent par OpenAI ({choice.Model}, effort {choice.Effort}).");
            Charte.SetStatus(_status, StatusKind.Ok, "C'est fait. L'ancien système reste en secours : si OpenAI échoue, Nemo retombe sur la page de ton assistant.");
            _go.Visibility = Visibility.Collapsed;
            _undo.Visibility = Visibility.Visible;
            _close.Content = "Terminer";
            _close.Background = Charte.B(Charte.Action);
            _close.Foreground = Charte.B(Charte.OnAction);
            _running = false;
        }
        catch (OperationCanceledException)
        {
            _running = false;
        }
        catch (Exception ex)
        {
            Log.Error("Migration : échec", ex);
            var current = _steps.FirstOrDefault(s => s.Icon.Text == "◐") ?? _steps[0];
            Fail(current, ex.Message, "La migration s'est arrêtée.");
        }
    }

    private void Undo()
    {
        if (_before is not null) AiRuntime.Update(_ => _before);
        else AiRuntime.Update(ChatGptMigration.Revert);
        Migrated = false;
        Log.Info("Migration vers OpenAI natif : annulée.");
        foreach (var step in _steps) Paint(step, StepState.Waiting, "");
        Charte.SetStatus(_status, StatusKind.Info, "Migration annulée : tes sessions repassent par la page de ton assistant, comme avant. Ton compte ChatGPT reste connecté.");
        _undo.Visibility = Visibility.Collapsed;
        _go.Visibility = Visibility.Visible;
        _go.Content = "Recommencer";
        _go.IsEnabled = true;
        _close.Content = "Fermer";
        _close.Background = Charte.CardBrush;
        _close.Foreground = Charte.InkBrush;
    }
}
