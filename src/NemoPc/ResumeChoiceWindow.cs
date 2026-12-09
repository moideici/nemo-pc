using System.Windows;
using System.Windows.Controls;

namespace NemoPc;

internal enum ResumeChoice { None, Resume, Fresh }

/// <summary>
/// Fenêtre NORMALE (pas de verrou) proposée quand une session interrompue est en attente : soit un verrou réveillé
/// en heure neutre (mise en veille pendant un créneau), soit une session « Réviser maintenant » interrompue
/// (fenêtre fermée par erreur, crash pendant la construction avec Claude). Fermer la fenêtre = ne rien faire
/// (<see cref="Choice"/> reste <see cref="ResumeChoice.None"/>) : ce n'est jamais bloquant.
/// </summary>
internal sealed class ResumeChoiceWindow : Window
{
    public ResumeChoice Choice { get; private set; } = ResumeChoice.None;

    /// <param name="description">Ce qui a été interrompu, ex. « Ta session de révision (17:25) » ou
    /// « Ta session libre en cours ».</param>
    /// <param name="freshLabel">Texte du bouton « repartir de 0 » — le sens diffère selon l'appelant (nouvelle
    /// session programmée vs. nouvelle session libre).</param>
    public ResumeChoiceWindow(string description, string freshLabel = "Recommencer à zéro", bool canResume = true)
    {
        Title = "Nemo — séance de révision interrompue";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Charte.StyleWindow(this);
        Background = Charte.GridBrush();
        Topmost = true;

        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(Charte.Logo(36));
        var title = Charte.Title("Séance interrompue", 22);
        title.Margin = new Thickness(0, 14, 0, 12);
        panel.Children.Add(title);

        var card = new StackPanel();
        card.Children.Add(Charte.Body14($"{description} s'est arrêtée avant la fin.", bold: true));
        var more = Charte.Body14(canResume
            ? "PC en veille, fenêtre fermée ou plantage. Reprends là où tu en étais, ou recommence. Échap : décider plus tard."
            : "Le temps de cette séance est écoulé. Tu peux commencer une nouvelle séance. Échap : décider plus tard.", muted: true);
        more.Margin = new Thickness(0, 6, 0, 0);
        card.Children.Add(more);
        panel.Children.Add(Charte.Card3(card));

        var resume = Charte.MakeButton("Reprendre", ButtonKind.Primary);
        resume.IsEnabled = canResume;
        resume.IsDefault = canResume;
        var fresh = Charte.MakeButton(freshLabel);
        fresh.IsDefault = !canResume;
        resume.Click += (_, _) => { Choice = ResumeChoice.Resume; Close(); };
        fresh.Click += (_, _) => { Choice = ResumeChoice.Fresh; Close(); };

        // Retour à la ligne si la place manque : le second bouton était coupé (« Nouvelle session de… ») à 125 % et plus.
        var buttons = Ui.Buttons(resume, fresh);
        buttons.Margin = new Thickness(0, 18, 0, 0);
        panel.Children.Add(buttons);
        Ui.FitDialog(this, panel);
        Loaded += (_, _) => { if (canResume) resume.Focus(); else fresh.Focus(); };
    }
}
