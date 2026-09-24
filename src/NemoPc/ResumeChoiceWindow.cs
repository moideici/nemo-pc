using System.Windows;
using System.Windows.Controls;
using NemoPc.Core.Storage;

namespace NemoPc;

internal enum ResumeChoice { None, Resume, Fresh }

/// <summary>
/// Fenêtre NORMALE (pas de verrou) proposée quand le PC se réveille en heure neutre (ni cours, ni créneau de
/// révision en cours) avec une session interrompue en attente (mise en veille/fermeture pendant un verrou).
/// Fermer la fenêtre = ne rien faire (<see cref="Choice"/> reste <see cref="ResumeChoice.None"/>) : ce n'est jamais
/// bloquant, contrairement au verrou lui-même.
/// </summary>
internal sealed class ResumeChoiceWindow : Window
{
    public ResumeChoice Choice { get; private set; } = ResumeChoice.None;

    public ResumeChoiceWindow(ResumableSession resumable)
    {
        Title = "Nemo — session de révision interrompue";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        Topmost = true;

        var subject = string.IsNullOrEmpty(resumable.Session.Start) ? "" : $" ({resumable.Session.Start})";
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = $"Ta session de révision{subject} a été interrompue (PC en veille, ou l'app a été fermée) avant la fin.",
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
        var fresh = new Button { Content = "Nouvelle session de 0", Padding = new Thickness(12, 6, 12, 6) };
        resume.Click += (_, _) => { Choice = ResumeChoice.Resume; Close(); };
        fresh.Click += (_, _) => { Choice = ResumeChoice.Fresh; Close(); };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(resume);
        buttons.Children.Add(fresh);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
