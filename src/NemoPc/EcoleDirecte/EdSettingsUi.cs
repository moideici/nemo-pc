using System.Windows;
using System.Windows.Controls;
using NemoPc.Core.EcoleDirecte;

namespace NemoPc.EcoleDirecte;

/// <summary>Réglages → Profil et connexion → EcoleDirecte : se connecter, répondre à la question de sécurité, relire, oublier.</summary>
internal static class EdSettingsUi
{
    private const string Explanation =
        "Depuis fin novembre, EcoleDirecte refuse le serveur Nemo. Ce PC peut lire ton compte à sa place, puis envoyer à ton serveur ton emploi du temps, tes devoirs et tes notes. " +
        "Ton identifiant et ton mot de passe restent sur ce PC, chiffrés par Windows : ils ne sont jamais envoyés au serveur Nemo. " +
        "Nemo se présente sous son nom, relit toutes les 6 h, et s'arrête si EcoleDirecte le refuse. Réservé au compte administrateur de Nemo.";

    public static UIElement Panel()
    {
        var body = new StackPanel();
        var host = Ui.Panel("EcoleDirecte, lu par ce PC", Explanation, body, Charte.Ciel);
        if (EdRuntime.Service is not { } service)
        {
            body.Children.Add(Ui.Hint("Disponible dans l'application lancée normalement.", 0));
            return host;
        }
        string? answer = null;
        void Refresh() => Build(body, service, answer, message => { answer = message; Refresh(); });
        void OnChanged() => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        body.Loaded += (_, _) => { service.Changed -= OnChanged; service.Changed += OnChanged; Refresh(); };
        body.Unloaded += (_, _) => service.Changed -= OnChanged;
        Refresh();
        return host;
    }

    private static void Build(StackPanel body, EdService service, string? answer, Action<string?> say)
    {
        var view = service.View();
        body.Children.Clear();
        if (view.Busy)
        {
            body.Children.Add(Ui.Hint("Lecture en cours chez EcoleDirecte, un appel à la fois… (moins d'une minute)", 0));
            return;
        }
        if (view.HasAccount)
        {
            var state = view.State;
            var last = state.LastSuccess is { } at ? "Dernière lecture réussie : " + EdSyncPolicy.Clock(at) + "." : "Pas encore de lecture réussie.";
            body.Children.Add(Text($"Compte : {view.Identifier}. {last}", 0));
            if (state.Message is { Length: > 0 } message) body.Children.Add(Status(state.Halt is not null || state.NextAllowed is not null ? StatusKind.Error : StatusKind.Info, message));
            if (view.PushProblem is { } problem) body.Children.Add(Status(StatusKind.Error, "Envoi au serveur en attente : " + problem));
            if (state.NextAllowed is { } next) body.Children.Add(Ui.Hint("Prochain essai automatique à partir du " + EdSyncPolicy.Clock(next) + ".", 6));
        }
        if (answer is { Length: > 0 }) body.Children.Add(Status(StatusKind.Info, answer));

        if (view.Question is { } question) Question(body, service, question, say);
        else if (!view.HasAccount || view.State.Halt is not null) Login(body, service, view.Identifier, say);

        if (!view.HasAccount) return;
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        if (view.State.Halt is null)
        {
            var read = Charte.MakeButton("Lire maintenant", ButtonKind.Primary);
            read.Margin = new Thickness(0, 0, 10, 0);
            read.Click += async (_, _) => say(await service.ReadNowAsync(CancellationToken.None));
            actions.Children.Add(read);
        }
        var forget = Charte.MakeButton("Oublier mes identifiants");
        forget.Click += async (_, _) =>
        {
            if (MessageBox.Show("Supprimer tes identifiants EcoleDirecte de ce PC et effacer du serveur les données que ce PC a envoyées ?", "Nemo", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            say(await service.ForgetAsync(CancellationToken.None));
        };
        actions.Children.Add(forget);
        body.Children.Add(actions);
    }

    private static void Login(StackPanel body, EdService service, string? knownIdentifier, Action<string?> say)
    {
        body.Children.Add(Spaced(Charte.Caption("Identifiant EcoleDirecte")));
        var identifier = new TextBox { Text = knownIdentifier ?? "", MinWidth = 280, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        Charte.StyleField(identifier);
        body.Children.Add(identifier);
        body.Children.Add(Spaced(Charte.Caption("Mot de passe EcoleDirecte")));
        var password = new PasswordBox { MinWidth = 280, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        Charte.StyleField(password);
        body.Children.Add(password);
        var connect = Charte.MakeButton("Se connecter", ButtonKind.Primary);
        connect.Margin = new Thickness(0, 12, 0, 0);
        connect.HorizontalAlignment = HorizontalAlignment.Left;
        connect.Click += async (_, _) =>
        {
            var secret = password.Password;
            password.Clear();
            say(await service.ConnectAsync(identifier.Text, secret, CancellationToken.None));
        };
        body.Children.Add(connect);
    }

    private static void Question(StackPanel body, EdService service, EdQuestion question, Action<string?> say)
    {
        body.Children.Add(Text("Question de sécurité d'EcoleDirecte : " + question.Question, 10));
        var chosen = -1;
        var answer = Charte.MakeButton("Répondre", ButtonKind.Primary);
        answer.IsEnabled = false; // rien n'est présélectionné : Nemo ne devine jamais
        for (var i = 0; i < question.Choices.Count; i++)
        {
            var index = i;
            var radio = new RadioButton { GroupName = "ed-question", Content = question.Choices[i], Foreground = Charte.InkBrush, FontFamily = Charte.Body, Margin = new Thickness(0, 6, 0, 0) };
            radio.Checked += (_, _) => { chosen = index; answer.IsEnabled = true; };
            body.Children.Add(radio);
        }
        answer.Margin = new Thickness(0, 12, 0, 0);
        answer.HorizontalAlignment = HorizontalAlignment.Left;
        answer.Click += async (_, _) => say(await service.AnswerAsync(chosen, CancellationToken.None));
        body.Children.Add(answer);
        body.Children.Add(Ui.Hint("Un seul essai : en cas de mauvaise réponse, il faudra te reconnecter.", 6));
    }

    private static TextBlock Text(string text, double top)
    {
        var block = Charte.Body14(text);
        block.TextWrapping = TextWrapping.Wrap;
        block.Margin = new Thickness(0, top, 0, 0);
        return block;
    }

    private static T Spaced<T>(T element) where T : FrameworkElement
    {
        element.Margin = new Thickness(0, 10, 0, 0);
        return element;
    }

    private static Border Status(StatusKind kind, string text)
    {
        var host = new Border { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        Charte.SetStatus(host, kind, text);
        return host;
    }
}
