using System.Windows.Input;
using Microsoft.Web.WebView2.Wpf;
using NemoPc.Core.Locking;

namespace NemoPc;

/// <summary>
/// Zoom au clavier dans une fenêtre WebView2, même verrouillée (audit WCAG 2.2, N-1) : les touches du navigateur restent coupées
/// (AreBrowserAcceleratorKeysEnabled = false : ni Ctrl+N, ni F12, ni Ctrl+P), mais WebView2 remonte les raccourcis au contrôle WPF :
/// Ctrl + / Ctrl − / Ctrl 0 changent ici le zoom (paliers de <see cref="WebZoomPolicy"/>). Ctrl + molette passe par
/// IsZoomControlEnabled, laissé actif par chaque fenêtre.
/// </summary>
internal static class WebZoom
{
    /// <param name="reset">Le zoom de départ et de Ctrl 0 (1,0 pour les pages Nemo, la taille du profil pour Phiby).</param>
    public static void Attach(WebView2 web, Func<double> reset)
    {
        web.ZoomFactor = reset();
        web.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Keyboard.Modifiers;
            var command = WebZoomPolicy.Command(mods.HasFlag(ModifierKeys.Control), mods.HasFlag(ModifierKeys.Alt), key.ToString());
            if (command is null) return;
            web.ZoomFactor = WebZoomPolicy.Apply(web.ZoomFactor, command.Value, reset());
            e.Handled = true;
        };
    }
}
