using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NemoPc.Core.Ai;

namespace NemoPc;

/// <summary>
/// Ce que Phiby fait sur le PC, EN DIRECT : une bande en bas de l'écran montre l'action en cours (les touches du raccourci comme sur un clavier, le texte tapé, le clic), un
/// anneau part de l'endroit cliqué, et la mention « Échap pour arrêter » reste affichée. Laisse passer les clics et ne prend jamais le focus ; s'efface un instant après la
/// dernière action. Couvre l'écran de la capture (celui sur lequel Phiby agit).
/// </summary>
internal sealed class ControlOverlay : Window
{
    private readonly Canvas _canvas = new();
    private readonly Border _hud = new();
    private readonly StackPanel _line = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _title = new();
    private readonly CaptureGeometry _geometry;
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromMilliseconds(1600) };
    private double _scale = 1;

    public ControlOverlay(CaptureGeometry geometry)
    {
        _geometry = geometry;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000; Top = -32000; Width = 100; Height = 100; // placé en pixels une fois le handle créé (voir Open)
        Content = _canvas;

        _title.FontFamily = Charte.Body; _title.FontSize = 13; _title.FontWeight = FontWeights.Bold; _title.Foreground = Charte.FixedInkBrush;
        var panel = new StackPanel { Margin = new Thickness(18, 10, 18, 12) };
        panel.Children.Add(_title);
        _line.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(_line);
        _hud.Background = Charte.B(Charte.Jaune);
        _hud.BorderBrush = Charte.FixedInkBrush;
        _hud.BorderThickness = new Thickness(3);
        _hud.CornerRadius = new CornerRadius(16);
        _hud.Child = panel;
        _hud.Opacity = 0;
        _hud.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, Opacity = 0.35, BlurRadius = 0, ShadowDepth = 5, Direction = 300 };
        _canvas.Children.Add(_hud);
        _hide.Tick += (_, _) => { _hide.Stop(); Fade(); };
    }

    /// <summary>Affiche l'overlay sur l'écran de la capture (pixels d'écran : la fenêtre est placée par Windows, pas par WPF).</summary>
    public void Open()
    {
        Show();
        var handle = new WindowInteropHelper(this).Handle;
        WindowBlur.ClickThrough(handle);
        NativeMethods.SetWindowPos(handle, NativeMethods.HWND_TOPMOST, _geometry.Left, _geometry.Top, _geometry.Width, _geometry.Height, NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        _scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (_scale <= 0) _scale = 1;
    }

    /// <summary>L'action qui commence : la bande se met à jour (et se montre), un anneau part du point cliqué.</summary>
    public void Show(ControlAction action, int index, int total)
    {
        _hide.Stop();
        _title.Text = $"Phiby contrôle ton PC · {index}/{total} · Échap pour arrêter";
        _line.Children.Clear();
        switch (action.Type)
        {
            case "key":
                foreach (var key in ToolStepDescriber.KeyLabel(action.Keys ?? "").Split('+')) _line.Children.Add(Cap(key));
                break;
            case "type":
                _line.Children.Add(new TextBlock { Text = "« " + (action.Text!.Length > 60 ? action.Text[..60] + "…" : action.Text) + " »", FontFamily = Charte.Mono, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Charte.FixedInkBrush });
                break;
            case "wait":
                _line.Children.Add(Plain("pause"));
                break;
            default:
                _line.Children.Add(Plain(ToolStepDescriber.Describe(JsonActionOf(action))));
                Ripple(action.X, action.Y, action.Type == "right_click" ? Charte.Corail : Charte.Rose);
                if (action.Type == "drag") Ripple(action.ToX, action.ToY, Charte.Ciel);
                break;
        }
        PositionHud();
        _hud.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        _hide.Start();
    }

    /// <summary>L'enchaînement est fini : la bande reste un instant puis s'efface, et la fenêtre se ferme.</summary>
    public void Done()
    {
        _hide.Stop();
        _hide.Start();
    }

    private void Fade()
    {
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(350));
        fade.Completed += (_, _) => Close();
        _hud.BeginAnimation(OpacityProperty, fade);
    }

    private void PositionHud()
    {
        _hud.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = _geometry.Width / _scale;
        var height = _geometry.Height / _scale;
        Canvas.SetLeft(_hud, Math.Max(0, (width - _hud.DesiredSize.Width) / 2));
        Canvas.SetTop(_hud, Math.Max(0, height - _hud.DesiredSize.Height - 56));
    }

    private void Ripple(int screenX, int screenY, Color color)
    {
        var point = new Point((screenX - _geometry.Left) / _scale, (screenY - _geometry.Top) / _scale);
        Fx.Ripple(_canvas, point, color, 120, 700);
    }

    // Touche : fond carte et texte encre du MÊME thème (avant : fond blanc fixe + encre du thème = blanc sur blanc en sombre).
    private static Border Cap(string text) => new()
    {
        Background = Charte.CardBrush, BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(2.5), CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 8, 0),
        Padding = new Thickness(14, 4, 14, 7), MinWidth = 46,
        Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, Opacity = 0.9, BlurRadius = 0, ShadowDepth = 3, Direction = 300 },
        Child = new TextBlock { Text = text, FontFamily = Charte.Mono, FontSize = 24, FontWeight = FontWeights.Bold, Foreground = Charte.InkBrush, HorizontalAlignment = HorizontalAlignment.Center }
    };

    private static TextBlock Plain(string text) => new() { Text = text, FontFamily = Charte.Body, FontSize = 22, FontWeight = FontWeights.ExtraBold, Foreground = Charte.FixedInkBrush };

    private static System.Text.Json.JsonElement JsonActionOf(ControlAction a) =>
        System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new { type = a.Type, x = a.X, y = a.Y })).RootElement.Clone();
}
