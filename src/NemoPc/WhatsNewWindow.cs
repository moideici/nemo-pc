using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using NemoPc.Core.Startup;

namespace NemoPc;

/// <summary>Préférences locales à ce PC (dernière note de version vue, « réduire les animations ») : <c>local-prefs.json</c>, lues au premier accès.</summary>
internal static class LocalPrefs
{
    private static readonly object Gate = new();
    private static LocalPrefsData? _current;
    public static event Action? Changed;

    public static LocalPrefsData Current
    {
        get
        {
            lock (Gate)
            {
                if (_current is null)
                {
                    var path = System.IO.Path.Combine(AppPaths.DataDir, "local-prefs.json");
                    try { _current = LocalPrefsData.Parse(File.Exists(path) ? File.ReadAllText(path) : null); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _current = new LocalPrefsData(); }
                }
                return _current;
            }
        }
    }

    public static void Update(Func<LocalPrefsData, LocalPrefsData> change)
    {
        lock (Gate)
        {
            _current = change(Current);
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                File.WriteAllText(System.IO.Path.Combine(AppPaths.DataDir, "local-prefs.json"), _current.Serialize());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn("Préférences locales non enregistrées : " + ex.Message);
            }
        }
        Changed?.Invoke();
    }
}

/// <summary>Les notes de version embarquées (<c>ReleaseNotes.json</c>) et l'affichage au lancement (voir <see cref="ReleaseNotes.Decide"/> pour les règles).</summary>
internal static class WhatsNew
{
    private static IReadOnlyList<ReleaseNote>? _notes;

    public static IReadOnlyList<ReleaseNote> Notes => _notes ??= Load();

    private static IReadOnlyList<ReleaseNote> Load()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ReleaseNotes.json");
            if (stream is null) return [];
            using var reader = new StreamReader(stream);
            return ReleaseNotes.Parse(reader.ReadToEnd());
        }
        catch (IOException ex)
        {
            Log.Warn("Notes de version illisibles : " + ex.Message);
            return [];
        }
    }

    /// <summary>Au lancement : retient l'id sans rien montrer (première installation), ou ouvre « Quoi de neuf ».</summary>
    public static void ShowIfNeeded(bool firstInstall)
    {
        var decision = ReleaseNotes.Decide(Notes, LocalPrefs.Current.LastSeenNotesId, firstInstall);
        if (decision.MarkSeen is { } id) LocalPrefs.Update(p => p with { LastSeenNotesId = id });
        if (decision.Show.Count > 0) new WhatsNewWindow(decision.Show).Show();
    }

    /// <summary>« Revoir les nouveautés » (réglages) : les dernières entrées, sans toucher à ce qui est marqué vu.</summary>
    public static void Review(Window? owner)
    {
        if (Notes.Count == 0) return;
        new WhatsNewWindow(Notes.Take(ReleaseNotes.MaxShown).ToList()) { Owner = owner is { IsLoaded: true } ? owner : null }.Show();
    }
}

/// <summary>
/// La fenêtre « Quoi de neuf » : les nouveautés arrivent en cartes colorées, une à une, avec un léger tombé de confettis (sans mouvement : tout est affiché tel quel).
/// « C'est parti » retient l'id le plus récent comme vu ; fermer la fenêtre sans cliquer ne le retient pas (elle reviendra au prochain lancement).
/// </summary>
internal sealed class WhatsNewWindow : Window
{
    private static readonly Color[] Palette = [Charte.Jaune, Charte.Rose, Charte.Ciel, Charte.Vert, Charte.Corail];
    private readonly Canvas _confetti = new() { IsHitTestVisible = false };

    public WhatsNewWindow(IReadOnlyList<ReleaseNote> notes)
    {
        Title = "Nemo — quoi de neuf";
        Width = 560;
        Height = 680;
        MinHeight = 420;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Charte.StyleWindow(this);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var list = new StackPanel { Margin = new Thickness(28, 24, 28, 12) };
        var reveal = new List<UIElement>();

        var heading = Charte.Title("Quoi de neuf ?", 30);
        heading.Margin = new Thickness(0, 0, 0, 4);
        list.Children.Add(heading);
        reveal.Add(heading);
        var color = 0;
        foreach (var note in notes)
        {
            var title = Charte.Title(note.Title, 19);
            title.TextWrapping = TextWrapping.Wrap;
            title.Margin = new Thickness(0, 14, 0, 2);
            list.Children.Add(title);
            reveal.Add(title);
            if (DateTime.TryParse(note.Date, out var when))
            {
                var date = Charte.Body14(when.ToString("d MMMM yyyy"), muted: true);
                date.Margin = new Thickness(0, 0, 0, 8);
                list.Children.Add(date);
            }
            foreach (var h in note.Highlights)
            {
                var card = Card(h, Palette[color++ % Palette.Length]);
                list.Children.Add(card);
                reveal.Add(card);
            }
        }
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list };
        Grid.SetRow(scroll, 0);
        root.Children.Add(scroll);

        var go = Charte.MakeButton("C'est parti", ButtonKind.Primary);
        go.IsDefault = true;
        go.HorizontalAlignment = HorizontalAlignment.Right;
        go.Margin = new Thickness(28, 8, 28, 20);
        go.Click += (_, _) =>
        {
            LocalPrefs.Update(p => p with { LastSeenNotesId = WhatsNew.Notes.Count > 0 ? WhatsNew.Notes[0].Id : p.LastSeenNotesId });
            Close();
        };
        Grid.SetRow(go, 1);
        root.Children.Add(go);
        Grid.SetRowSpan(_confetti, 2);
        root.Children.Add(_confetti);
        Content = root;

        // Les cartes arrivent une à une (fondu + glissement) ; sans mouvement, tout est déjà là.
        Motion.Cascade(reveal, stepMs: 110, startMs: 120);
        Loaded += (_, _) => { Motion.Breathe(go); Confetti(); };
    }

    private static UIElement Card(ReleaseHighlight h, Color fill)
    {
        var row = new DockPanel();
        if (h.Icon is { Length: > 0 } icon)
        {
            var glyph = new TextBlock { Text = icon, FontSize = 28, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top, Foreground = Charte.FixedInkBrush };
            DockPanel.SetDock(glyph, Dock.Left);
            row.Children.Add(glyph);
        }
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = h.Title, FontFamily = Charte.Display, FontSize = 16, Foreground = Charte.FixedInkBrush, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock { Text = h.Text, FontFamily = Charte.Body, FontSize = 14, Foreground = Charte.FixedInkBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        row.Children.Add(text);
        var card = Charte.Card3(row, fill: fill);
        card.Margin = new Thickness(0, 6, 0, 6);
        return card;
    }

    /// <summary>Une trentaine de confettis qui tombent une fois, légers (aucun si les animations sont coupées).</summary>
    private void Confetti()
    {
        if (!Motion.Enabled) return;
        var random = new Random();
        var width = ActualWidth;
        var height = ActualHeight;
        for (var i = 0; i < 28; i++)
        {
            var piece = new Rectangle { Width = 7 + random.Next(5), Height = 10 + random.Next(6), Fill = Charte.B(Palette[random.Next(Palette.Length)]), RadiusX = 1.5, RadiusY = 1.5, RenderTransformOrigin = new Point(0.5, 0.5) };
            var rotate = new RotateTransform(random.Next(360));
            piece.RenderTransform = rotate;
            Canvas.SetLeft(piece, random.NextDouble() * width);
            Canvas.SetTop(piece, -20);
            _confetti.Children.Add(piece);
            var begin = TimeSpan.FromMilliseconds(random.Next(0, 700));
            var fall = TimeSpan.FromMilliseconds(1500 + random.Next(1200));
            piece.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(-20, height * 0.8, fall) { BeginTime = begin, EasingFunction = Motion.OutEase });
            piece.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, fall) { BeginTime = begin });
            rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(rotate.Angle, rotate.Angle + 240 + random.Next(240), fall) { BeginTime = begin });
        }
        var cleanup = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        cleanup.Tick += (_, _) => { cleanup.Stop(); _confetti.Children.Clear(); };
        cleanup.Start();
    }
}
