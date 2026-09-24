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
    public ResumeChoiceWindow(string description, string freshLabel = "Nouvelle session de 0")
    {
        Title = "Nemo — session de révision interrompue";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        Topmost = true;

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = $"{description} a été interrompue (PC en veille, fenêtre fermée, ou l'app a planté) avant la fin.",
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.SemiBold
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Tu peux la reprendre là où tu t'es arrêté, en recommencer une nouvelle, ou fermer cette fenêtre pour plus tard.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = System.Windows.Media.Brushes.Gray,
            Margin = new Thickness(0, 4, 0, 16)
        });

        var resume = new Button { Content = "Reprendre la session en cours", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var fresh = new Button { Content = freshLabel, Padding = new Thickness(12, 6, 12, 6) };
        resume.Click += (_, _) => { Choice = ResumeChoice.Resume; Close(); };
        fresh.Click += (_, _) => { Choice = ResumeChoice.Fresh; Close(); };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(resume);
        buttons.Children.Add(fresh);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
