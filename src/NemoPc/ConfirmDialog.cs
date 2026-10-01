using System.Windows;
using System.Windows.Controls;

namespace NemoPc;

/// <summary>Boîte de confirmation à la charte (remplace MessageBox) : oui = bouton principal, non = secondaire.</summary>
internal sealed class ConfirmDialog : Window
{
    private bool _yes;

    private ConfirmDialog(string title, string message, string yes, string no)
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

        var ok = Charte.MakeButton(yes, ButtonKind.Primary);
        var cancel = Charte.MakeButton(no);
        cancel.IsDefault = true;
        cancel.IsCancel = true;
        ok.Click += (_, _) => { _yes = true; Close(); };
        cancel.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
    }

    /// <summary>Vrai si l'utilisateur a choisi <paramref name="yes"/>. Le choix par défaut (Entrée/Échap) est « non ».</summary>
    public static bool Ask(Window? owner, string title, string message, string yes, string no)
    {
        var dialog = new ConfirmDialog(title, message, yes, no);
        if (owner is { IsLoaded: true }) dialog.Owner = owner;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.ShowDialog();
        return dialog._yes;
    }
}
