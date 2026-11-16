namespace NemoPc.Core.Locking;

/// <summary>Une commande de zoom demandée au clavier dans une fenêtre WebView2.</summary>
public enum ZoomCommand { In, Out, Reset }

/// <summary>
/// Zoom des pages dans les fenêtres WebView2 (verrou, documents, Phiby) — audit d'accessibilité WCAG 2.2 du 15/11, N-1 (1.4.4).
/// Sous verrou, les touches du navigateur restent coupées (Ctrl+N, F12, Ctrl+P…) : seules Ctrl + / Ctrl − / Ctrl 0 (et Ctrl + molette)
/// changent la taille, gérées par l'app. Point de départ :
/// - pages Nemo (verrou, documents) : 100 %, car la page applique déjà « Taille du texte » du profil (data-nemo-text) — un zoom en
///   plus doublerait l'agrandissement ;
/// - Phiby (pages locales, sans le confort du site) : la taille du profil (grand 110 %, très grand 125 %).
/// </summary>
public static class WebZoomPolicy
{
    public const double Min = 0.5;
    public const double Max = 3.0;
    private static readonly double[] Steps = { 0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0 };

    /// <summary>Le zoom de départ d'une page qui n'applique pas elle-même le confort du profil (« normal », « large », « xlarge »).</summary>
    public static double ForComfort(string? text) => text switch { "large" => 1.1, "xlarge" => 1.25, _ => 1.0 };

    /// <summary>Le palier suivant (comme Edge/Chrome : 90, 100, 110, 125, 150 %…), borné de 50 à 300 %.</summary>
    public static double Apply(double current, ZoomCommand command, double reset = 1.0)
    {
        if (command == ZoomCommand.Reset) return reset;
        if (command == ZoomCommand.In) { foreach (var s in Steps) if (s > current + 0.001) return s; return Max; }
        for (var i = Steps.Length - 1; i >= 0; i--) if (Steps[i] < current - 0.001) return Steps[i];
        return Min;
    }

    /// <summary>
    /// La commande de zoom d'une touche, ou null. <paramref name="key"/> = nom de la touche WPF (« OemPlus », « Add », « OemMinus »,
    /// « Subtract », « D0 », « NumPad0 »). Ctrl seul (pas Alt : AltGr = Ctrl+Alt sur un clavier français, pour taper « } »).
    /// </summary>
    public static ZoomCommand? Command(bool ctrl, bool alt, string key)
    {
        if (!ctrl || alt) return null;
        return key switch
        {
            "OemPlus" or "Add" => ZoomCommand.In,
            "OemMinus" or "Subtract" => ZoomCommand.Out,
            "D0" or "NumPad0" => ZoomCommand.Reset,
            _ => null
        };
    }

    /// <summary>Annonce au lecteur d'écran (« Zoom 125 % »).</summary>
    public static string Spoken(double factor) => $"Zoom {Math.Round(factor * 100)} %";
}
