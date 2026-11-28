using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NemoPc.Core.Ai;
using NemoPc.Core.Homework;
using NemoPc.Core.Layout;

namespace NemoPc.Jacob;

/// <summary>
/// Réglages → Jacob (section « Jacob » de la fenêtre principale) : le mode Devoirs de Phiby. Raccourci, assistant (le fournisseur natif aujourd'hui ; les sites de Claude et de ChatGPT arrivent
/// avec le pont MCP), droits par défaut (décochés sauf la lecture des cours Nemo), relecture automatique, disposition par défaut. Chaque changement s'enregistre tout de suite (JacobSettings).
/// </summary>
internal static class JacobSettingsUi
{
    private static JacobPrefs Prefs => JacobSettings.Current;

    private static CheckBox Check(string text, bool on, Action<bool> onChange, bool enabled = true)
    {
        var box = new CheckBox { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, IsChecked = on, IsEnabled = enabled, Foreground = Charte.InkBrush, FontFamily = Charte.Body, Margin = new Thickness(0, 10, 0, 0) };
        box.Click += (_, _) => onChange(box.IsChecked == true);
        return box;
    }

    public static UIElement Page(Action openJacob)
    {
        var page = new StackPanel();

        var intro = new StackPanel();
        var text = Charte.Body14("Jacob est le mode Devoirs de Phiby : il se pose au bord droit de ton écran, lit ta liste de devoirs EcoleDirecte, te propose un plan, t'aide par paliers (indice, méthode, vérification, correction après un essai) " +
                                 "et, quand tu dis « J'ai fini », fait relire ton devoir par l'IA puis te prévient de ce qu'il faudrait changer. Il ne fait jamais le devoir à ta place et ne modifie aucun de tes fichiers. " +
                                 "Marquer « fait » reste local à Nemo : EcoleDirecte n'est pas modifié.", muted: false);
        text.Foreground = Charte.FixedInkBrush;
        intro.Children.Add(text);
        var open = Charte.MakeButton("Ouvrir Jacob maintenant", ButtonKind.Primary);
        open.Margin = new Thickness(0, 14, 0, 0);
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Click += (_, _) => openJacob();
        intro.Children.Add(open);
        page.Children.Add(Ui.Panel("Jacob, tes devoirs", null, intro, Charte.Ciel));

        page.Children.Add(Ui.Panel("Raccourci", null, ShortcutPanel()));

        // Assistant
        var assistants = new List<(string Id, string Label)> { ("auto", "Automatique") };
        assistants.AddRange(AiProviders.Natives.Select(p => (p.Id, p.Label.Split(' ')[0] + (AiRuntime.IsReady(p.Id) ? "" : " ✕"))));
        assistants.AddRange(JacobSites.All.Select(s => (s.Id, s.Label)));
        var assistantBox = new StackPanel();
        assistantBox.Children.Add(Ui.Segmented(assistants.Select(a => a.Label).ToList(), Math.Max(0, assistants.FindIndex(a => a.Id == Prefs.Assistant)),
            i => JacobSettings.Update(p => p with { Assistant = assistants[i].Id }), Charte.Ciel));
        assistantBox.Children.Add(Ui.Hint("Automatique : le fournisseur de Phiby, puis les autres comptes déjà connectés si le premier est épuisé. Un fournisseur choisi ici est le SEUL qui reçoit ton devoir. ✕ = pas de compte connecté (Réglages → IA et comptes).", 8));
        assistantBox.Children.Add(Ui.Hint("Site de Claude ou de ChatGPT : Jacob envoie ta demande à ton compte (avec le connecteur Nemo) dans une fenêtre cachée, et la réponse s'affiche dans Jacob. La fenêtre ne s'ouvre que si tu dois autoriser un outil ou te connecter, ou si la réponse est illisible. " +
                                          "Un pont permet au site de lire sur ton PC SEULEMENT ce que tu as coché plus bas ; il se ferme pendant un verrou, après deux heures sans usage, ou quand tu reviens sur un fournisseur ci-dessus. Aucun outil ne modifie tes fichiers.", 4));
        page.Children.Add(Ui.Panel("Assistant", "Qui répond dans Jacob : toujours un compte que tu as connecté toi-même, jamais un autre.", assistantBox));

        // Droits par défaut
        var rights = new StackPanel();
        rights.Children.Add(Ui.Hint("Chaque droit est décoché tant que tu ne l'as pas coché (sauf la lecture de tes cours Nemo, comme dans Phiby). Tu les changes aussi d'un clic en haut de Jacob. Pour chaque écriture autorisée, Jacob te montre l'aperçu et demande ton accord ; une sauvegarde est conservée. Il ne contrôle pas ton PC.", 0));
        rights.Children.Add(Check("Voir mon écran (capture de la fenêtre que j'utilisais ; jamais un champ de mot de passe ou de paiement)", Prefs.Rights.Screen, v => JacobSettings.Update(p => p with { Rights = p.Rights with { Screen = v } })));
        rights.Children.Add(Check("Lire le fichier ouvert (Word, Excel, PowerPoint, PDF) : c'est ce que Jacob relit quand tu as fini", Prefs.Rights.OpenFile, v => JacobSettings.Update(p => p with { Rights = p.Rights with { OpenFile = v } })));
        rights.Children.Add(Check("Lire mon dossier de cours (celui des réglages de Phiby)", Prefs.Rights.Folder, v => JacobSettings.Update(p => p with { Rights = p.Rights with { Folder = v } })));
        rights.Children.Add(Check("Lire mon presse-papiers", Prefs.Rights.Clipboard, v => JacobSettings.Update(p => p with { Rights = p.Rights with { Clipboard = v } })));
        rights.Children.Add(Check("Consulter mes cours, notes, devoirs et agenda Nemo", Prefs.Rights.Courses, v => JacobSettings.Update(p => p with { Rights = p.Rights with { Courses = v } })));
        rights.Children.Add(Check("Créer ou modifier mes fichiers texte (Markdown, notes, code) après confirmation à chaque fois", Prefs.Rights.Edit, v => JacobSettings.Update(p => p with { Rights = p.Rights with { Edit = v } })));
        rights.Children.Add(Ui.Hint("Tu peux refuser une proposition. Jacob reçoit le refus et peut proposer un correctif plus ciblé ; aucune écriture ne se fait sans un nouvel accord.", 2));
        rights.Children.Add(Check("Poser les remarques en commentaires dans la marge de mon document Word (jamais mon texte) : pas encore disponible", false, _ => { }, enabled: false));
        page.Children.Add(Ui.Panel("Ce que Jacob peut utiliser", null, rights));

        // Relecture
        var review = new StackPanel();
        review.Children.Add(Check("Faire relire mon devoir par l'IA quand je coche « J'ai fini »", Prefs.AutoReview, v => JacobSettings.Update(p => p with { AutoReview = v })));
        review.Children.Add(Ui.Hint("La relecture tourne en arrière-plan, sans fenêtre, avec ce que tu as autorisé. Elle te dit où, pourquoi et par quelle piste corriger, jamais le texte corrigé. Une notification Windows te prévient quand elle est prête (jamais pendant une séance verrouillée). Ton devoir part au seul modèle choisi plus haut ; le serveur Nemo n'en garde pas le contenu.", 6));
        page.Children.Add(Ui.Panel("Relecture", null, review));

        // Disposition
        var layouts = new[] { ("auto", "Automatique"), ("quart", "Quart de l'écran"), ("moitie", "Moitié du 2e écran"), ("atelier", "Atelier") };
        var layout = new StackPanel();
        layout.Children.Add(Ui.Segmented(layouts.Select(l => l.Item2).ToList(), Math.Max(0, Array.FindIndex(layouts, l => l.Item1 == Prefs.DefaultLayout)),
            i => JacobSettings.Update(p => p with { DefaultLayout = layouts[i].Item1 }), Charte.Ciel));
        layout.Children.Add(Ui.Hint("Automatique : un seul écran = le quart droit de l'écran (25 %, entre 420 et 620 px) ; plusieurs écrans = la moitié du plus grand écran secondaire. L'atelier (trois colonnes) demande un écran d'au moins 1 600 px de large. " +
                                     "Jacob réserve son bord : tes fenêtres maximisées s'arrêtent à côté de lui. Le choix fait dans l'en-tête de Jacob est retenu pour chaque configuration d'écrans.", 8));
        var forget = Ui.Small("Oublier les dispositions retenues");
        forget.Margin = new Thickness(0, 10, 0, 0);
        forget.HorizontalAlignment = HorizontalAlignment.Left;
        forget.Click += (_, _) => JacobSettings.Update(p => p with { Memory = new Dictionary<string, PanelMemoryEntry>() });
        layout.Children.Add(forget);
        page.Children.Add(Ui.Panel("Disposition par défaut", null, layout));

        // Minuteur
        var focus = new StackPanel();
        var minutes = new[] { 15, 25, 45 };
        focus.Children.Add(Ui.Segmented(minutes.Select(m => m + " min").ToList(), Math.Max(0, Array.IndexOf(minutes, Prefs.FocusMinutes)), i => JacobSettings.Update(p => p with { FocusMinutes = minutes[i] }), Charte.Ciel));
        focus.Children.Add(Ui.Hint("Le minuteur de concentration est facultatif : tu le lances toi-même sur un devoir. Le temps passé améliore les durées estimées des prochains devoirs de la matière.", 8));
        page.Children.Add(Ui.Panel("Minuteur de concentration", null, focus));

        var enabled = Check("Activer Jacob (raccourci global, bouton Devoirs, menu de la barre des tâches)", Prefs.Enabled, v => JacobSettings.Update(p => p with { Enabled = v }));
        enabled.Margin = new Thickness(0, 0, 0, 24);
        page.Children.Add(enabled);
        return page;
    }

    /// <summary>Le raccourci global : le champ « écoute » la combinaison tapée ; refusée si Windows la réserve, si Nemo l'utilise déjà (Phiby, calculatrice, focus) ou si une autre application la tient.</summary>
    private static UIElement ShortcutPanel()
    {
        var box = new StackPanel();
        box.Children.Add(Charte.Caption("Raccourci clavier pour ouvrir / cacher Jacob"));
        var field = new TextBox { Text = Prefs.Shortcut, IsReadOnly = true, MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0), Cursor = Cursors.Arrow };
        Charte.StyleField(field);
        var status = new Border { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        field.GotKeyboardFocus += (_, _) => Charte.SetStatus(status, StatusKind.Info, "Tape la combinaison voulue (Ctrl, Alt, Maj ou Win + une touche). Échap : annuler.");
        field.LostKeyboardFocus += (_, _) => { field.Text = Prefs.Shortcut; };
        field.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None) return;
            if (key == Key.Escape) { Keyboard.ClearFocus(); status.Visibility = Visibility.Collapsed; return; }
            var m = Keyboard.Modifiers;
            var modifiers = (m.HasFlag(ModifierKeys.Alt) ? Hotkey.Alt : 0) | (m.HasFlag(ModifierKeys.Control) ? Hotkey.Ctrl : 0) | (m.HasFlag(ModifierKeys.Shift) ? Hotkey.Shift : 0) | (m.HasFlag(ModifierKeys.Windows) ? Hotkey.Win : 0);
            if (!HotkeyRules.TryFromCapture(modifiers, KeyInterop.VirtualKeyFromKey(key), out var hotkey))
            {
                Charte.SetStatus(status, StatusKind.Error, "Cette combinaison ne convient pas : il faut Ctrl, Alt, Maj ou Win, plus une lettre, un chiffre, F1 à F12, Espace, Tab ou Entrée.");
                return;
            }
            var current = Hotkey.TryParse(Prefs.Shortcut, out var now) ? now : default;
            var others = new Dictionary<string, Hotkey>
            {
                ["la calculatrice du panneau de Phiby (Ctrl+K)"] = new(Hotkey.Ctrl, 'K'),
                ["la calculatrice du panneau de Phiby (Alt+K)"] = new(Hotkey.Alt, 'K')
            };
            if (Hotkey.TryParse(AiRuntime.Prefs.Phiby.Shortcut, out var phiby)) others["Phiby"] = phiby;
            if (Hotkey.TryParse(PhibyWindowSettings.Current.FocusShortcut, out var focus)) others["le mode focus de Phiby"] = focus;
            if (HotkeyRules.Problem(hotkey, others) is { } problem) { Charte.SetStatus(status, StatusKind.Error, problem); return; }
            if (hotkey != current && !GlobalHotkey.Probe(hotkey))
            {
                Charte.SetStatus(status, StatusKind.Error, $"{hotkey.Display()} est déjà pris par une autre application : choisis-en une autre.");
                return;
            }
            JacobSettings.Update(p => p with { Shortcut = hotkey.Display() });
            field.Text = hotkey.Display();
            Charte.SetStatus(status, StatusKind.Ok, $"Raccourci enregistré : {hotkey.Display()}");
            Keyboard.ClearFocus();
        };
        box.Children.Add(field);
        box.Children.Add(status);
        box.Children.Add(Ui.Hint("Clique dans le champ puis tape la combinaison : elle est vérifiée (réservée par Windows, déjà utilisée par Nemo ou par une autre application) avant d'être enregistrée. Par défaut : Ctrl+Alt+J.", 6));
        return box;
    }
}
