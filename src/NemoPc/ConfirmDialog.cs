using System.Windows;
using System.Windows.Controls;

namespace NemoPc;

/// <summary>
/// Boîte de confirmation à la charte (remplace MessageBox) : oui = bouton principal, non = secondaire. Pour une action destructive
/// (supprimer, abandonner), c'est l'inverse : le choix sûr est le bouton principal, l'action destructive est secondaire et en rouge.
/// </summary>
internal sealed class ConfirmDialog : Window
{
    private bool _yes;

    private ConfirmDialog(string title, string message, string yes, string no, bool destructive)
    {
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Charte.StyleWindow(this);

        var panel = new StackPanel { Margin = new Thickness(24) };
        var heading = Charte.Title(title, 22);
        heading.Margin = new Thickness(0, 0, 0, 12);
        panel.Children.Add(heading);
        panel.Children.Add(Charte.Card3(Charte.Body14(message)));

        var ok = Charte.MakeButton(yes, destructive ? ButtonKind.Secondary : ButtonKind.Primary);
        var cancel = Charte.MakeButton(no, destructive ? ButtonKind.Primary : ButtonKind.Secondary);
        if (destructive)
        {
            ok.Foreground = Charte.B(Charte.KoColor);
            ok.BorderBrush = Charte.B(Charte.KoColor);
        }
        cancel.IsDefault = true;
        cancel.IsCancel = true;
        ok.Click += (_, _) => { _yes = true; Close(); };
        cancel.Click += (_, _) => Close();
        var buttons = destructive ? Ui.Buttons(cancel, ok) : Ui.Buttons(ok, cancel);
        buttons.Margin = new Thickness(0, 18, 0, 0);
        panel.Children.Add(buttons);
        Ui.FitDialog(this, panel, escapeCloses: false); // Échap = bouton « non » (IsCancel)
    }

    /// <summary>Vrai si l'utilisateur a choisi <paramref name="yes"/>. Le choix par défaut (Entrée/Échap) est « non ».</summary>
    /// <param name="destructive">Vrai si « oui » détruit ou abandonne quelque chose : « non » devient le bouton principal.</param>
    public static bool Ask(Window? owner, string title, string message, string yes, string no, bool destructive = false)
    {
        var dialog = new ConfirmDialog(title, message, yes, no, destructive);
        if (owner is { IsLoaded: true }) dialog.Owner = owner;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.ShowDialog();
        return dialog._yes;
    }
}
