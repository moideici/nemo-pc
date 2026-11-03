using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using NemoPc.Core.Ai;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>
/// La calculatrice de Phiby (Ctrl+K ou Alt+K dans le panneau) : une petite fenêtre au premier plan, posée à GAUCHE du panneau, dans l'espace que Phiby laisse libre.
/// Elle se cache dès qu'elle perd le focus (clic ailleurs, y compris dans le panneau) ou sur Échap ; mémoire et historique survivent aux ouvertures. Le calcul
/// est celui de <see cref="PhibyCalculator"/> (analyseur sûr, jamais d'eval) ; la saisie au clavier marche comme les boutons.
/// </summary>
internal sealed class CalculatorWindow : Window
{
    private const int HistoryMax = 4;

    private readonly TextBox _input = new();
    private readonly TextBlock _result = new();
    private readonly TextBlock _memoryBadge = new();
    private readonly Button _angle;
    private readonly StackPanel _history = new();
    private readonly List<(string Expression, double Value)> _entries = [];
    private bool _degrees = true;
    private bool _justEvaluated;
    private bool _armed;
    private double _memory;
    private double _ans;
    private double? _current;

    public CalculatorWindow()
    {
        Title = "Calculatrice";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.Height;
        Width = 312;
        Charte.StyleWindow(this);
        _angle = Btn("DEG", () => { _degrees = !_degrees; _angle!.Content = _degrees ? "DEG" : "RAD"; Update(); });

        var root = new StackPanel { Margin = new Thickness(12, 10, 12, 12) };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        _memoryBadge.FontFamily = Charte.Mono;
        _memoryBadge.FontSize = 13;
        _memoryBadge.Foreground = Charte.MutedBrush;
        DockPanel.SetDock(_memoryBadge, Dock.Right);
        head.Children.Add(_memoryBadge);
        head.Children.Add(Charte.Caption("Calculatrice"));
        root.Children.Add(head);

        Charte.StyleField(_input);
        _input.FontFamily = Charte.Mono;
        _input.FontSize = 20;
        _input.TextAlignment = TextAlignment.Right;
        _input.TextChanged += (_, _) => Update();
        _input.PreviewTextInput += OnTextInput;
        _input.PreviewKeyDown += OnKeyDown;
        root.Children.Add(_input);

        _result.FontFamily = Charte.Mono;
        _result.FontSize = 26;
        _result.FontWeight = FontWeights.Bold;
        _result.Foreground = Charte.InkBrush;
        _result.TextAlignment = TextAlignment.Right;
        _result.TextTrimming = TextTrimming.CharacterEllipsis;
        _result.Margin = new Thickness(0, 6, 0, 8);
        var copy = Btn("Copier", Copy);
        copy.FontSize = 12;
        var resultRow = new DockPanel();
        DockPanel.SetDock(copy, Dock.Left);
        resultRow.Children.Add(copy);
        resultRow.Children.Add(_result);
        root.Children.Add(resultRow);

        root.Children.Add(Grid(5,
            Btn("MC", () => { _memory = 0; Memory(); }), Btn("MR", () => Insert(PhibyCalculator.Format(_memory))), Btn("M+", () => { if (Now() is { } v) { _memory += v; Memory(); } }), Btn("M−", () => { if (Now() is { } v) { _memory -= v; Memory(); } }), _angle,
            Btn("sin", () => Insert("sin(")), Btn("cos", () => Insert("cos(")), Btn("tan", () => Insert("tan(")), Btn("ln", () => Insert("ln(")), Btn("log", () => Insert("log(")),
            Btn("π", () => Insert("π")), Btn("e", () => Insert("e")), Btn("√", () => Insert("√(")), Btn("xʸ", () => Insert("^")), Btn("%", () => Insert("%")),
            Btn("(", () => Insert("(")), Btn(")", () => Insert(")")), Btn("n!", () => Insert("!")), Btn("⌫", Backspace), Btn("C", Clear)));
        root.Children.Add(Grid(4,
            Btn("7", () => Insert("7")), Btn("8", () => Insert("8")), Btn("9", () => Insert("9")), Btn("÷", () => Insert("÷")),
            Btn("4", () => Insert("4")), Btn("5", () => Insert("5")), Btn("6", () => Insert("6")), Btn("×", () => Insert("×")),
            Btn("1", () => Insert("1")), Btn("2", () => Insert("2")), Btn("3", () => Insert("3")), Btn("−", () => Insert("−")),
            Btn("0", () => Insert("0")), Btn(",", () => Insert(",")), Btn("=", Evaluate, primary: true), Btn("+", () => Insert("+"))));

        var historyBox = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        historyBox.Children.Add(Charte.Caption("Historique"));
        historyBox.Children.Add(_history);
        root.Children.Add(historyBox);

        Content = new Border { BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(3), Background = Charte.BgBrush, Child = root };
        SourceInitialized += (_, _) => SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, 0x11); // comme Phiby : jamais sur les captures qu'il envoie au modèle
        Activated += (_, _) => _armed = true;
        Deactivated += (_, _) => { if (_armed) Hide(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Hide(); } };
        Update();
        RenderHistory();
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    /// <summary>Un bouton sans focus : le clavier reste dans le champ de saisie pendant qu'on clique.</summary>
    private static Button Btn(string text, Action click, bool primary = false)
    {
        var button = Charte.MakeButton(text, primary ? ButtonKind.Reward : ButtonKind.Secondary);
        button.Focusable = false;
        button.FontSize = 15;
        button.Padding = new Thickness(0, 5, 0, 6);
        button.Margin = new Thickness(0);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.Click += (_, _) => click();
        return button;
    }

    private static System.Windows.Controls.Primitives.UniformGrid Grid(int columns, params Button[] keys)
    {
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = columns, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var key in keys) grid.Children.Add(key);
        return grid;
    }

    private void Memory() => _memoryBadge.Text = _memory == 0 ? "" : "M = " + PhibyCalculator.Format(_memory);

    /// <summary>La valeur courante : le résultat du champ s'il se calcule, sinon rien (les touches mémoire ne font alors rien).</summary>
    private double? Now() => _current;

    private void Update()
    {
        if (_input.Text.Trim().Length == 0) { _current = null; _result.Text = "0"; return; }
        var r = PhibyCalculator.Evaluate(_input.Text, _degrees, _ans);
        _current = r.Ok ? r.Value : null;
        _result.Text = r.Ok ? PhibyCalculator.Format(r.Value) : "…";
        _result.ToolTip = r.Ok ? null : r.Error;
    }

    private void Insert(string text)
    {
        if (_justEvaluated && text.Length > 0 && !"+−×÷^%!".Contains(text[0])) _input.Clear(); // un chiffre après « = » repart à zéro ; un opérateur continue le calcul
        _justEvaluated = false;
        var at = _input.SelectionStart;
        _input.Text = _input.Text.Remove(at, _input.SelectionLength).Insert(at, text);
        _input.SelectionStart = at + text.Length;
        _input.Focus();
    }

    private void Backspace()
    {
        _justEvaluated = false;
        var at = _input.SelectionStart;
        if (_input.SelectionLength > 0) { _input.SelectedText = ""; }
        else if (at > 0) { _input.Text = _input.Text.Remove(at - 1, 1); _input.SelectionStart = at - 1; }
        _input.Focus();
    }

    private void Clear()
    {
        _justEvaluated = false;
        _input.Clear();
        _input.Focus();
    }

    private void Evaluate()
    {
        var expression = _input.Text.Trim();
        if (expression.Length == 0) return;
        var r = PhibyCalculator.Evaluate(expression, _degrees, _ans);
        if (!r.Ok) { _result.Text = r.Error; return; }
        _ans = r.Value;
        _entries.Insert(0, (expression, r.Value));
        if (_entries.Count > HistoryMax) _entries.RemoveAt(_entries.Count - 1);
        RenderHistory();
        _input.Text = PhibyCalculator.Format(r.Value).Replace("E+", "e").Replace("E-", "e-");
        _input.CaretIndex = _input.Text.Length;
        _justEvaluated = true;
        _input.Focus();
    }

    private void RenderHistory()
    {
        _history.Children.Clear();
        if (_entries.Count == 0) _history.Children.Add(new TextBlock { Text = "Rien pour l'instant.", FontFamily = Charte.Body, FontSize = 12, Foreground = Charte.MutedBrush });
        foreach (var (expression, value) in _entries)
        {
            var line = new Button
            {
                Content = new TextBlock { Text = expression + " = " + PhibyCalculator.Format(value), FontFamily = Charte.Mono, FontSize = 12, Foreground = Charte.InkBrush, TextTrimming = TextTrimming.CharacterEllipsis },
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Right, Padding = new Thickness(2, 1, 2, 1),
                Cursor = Cursors.Hand, Focusable = false, ToolTip = "Reprendre ce calcul"
            };
            var recalled = expression;
            line.Click += (_, _) => { _justEvaluated = false; _input.Text = recalled; _input.CaretIndex = recalled.Length; _input.Focus(); };
            _history.Children.Add(line);
        }
    }

    private void Copy()
    {
        if (_current is not { } value) return;
        try { Clipboard.SetText(PhibyCalculator.Format(value)); }
        catch (COMException) { /* presse-papiers tenu par une autre application */ }
        _input.Focus();
    }

    private void OnTextInput(object sender, TextCompositionEventArgs e)
    {
        // Un chiffre tapé juste après « = » repart à zéro ; un opérateur tapé continue avec le résultat.
        if (_justEvaluated && e.Text.Length > 0 && !"+-−*×/÷^%!".Contains(e.Text[0])) _input.Clear();
        _justEvaluated = false;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Return) { e.Handled = true; Evaluate(); }
    }

    /// <summary>Se pose à côté du panneau Phiby (son rectangle en pixels ; côté: réglage « calculatrice »), centrée en hauteur sur l'écran de celui-ci, puis prend le focus pour la saisie.</summary>
    public async Task ShowLeftOfAsync(PhibyWindow.RectPx panel, Forms.Screen screen)
    {
        _armed = false;
        var work = screen.WorkingArea;
        var scale = PhibyWindow.ScaleOf(screen);
        var handle = new WindowInteropHelper(this).EnsureHandle();
        var width = (int)(Width * scale);
        // Côté choisi dans les réglages de la fenêtre de Phiby (« auto » = à l'opposé du bord du panneau), l'autre côté s'il n'y a pas la place.
        var panelRect = new PixelRect(panel.Left, panel.Top, panel.Right - panel.Left, panel.Bottom - panel.Top);
        var side = PhibyLayout.CalculatorSide(PhibyWindowSettings.Current, panelRect, new PixelRect(work.X, work.Y, work.Width, work.Height), width);
        var x = side == "left" ? Math.Max(work.Left + 8, panel.Left - width - 12) : Math.Min(work.Right - width - 8, panel.Right + 12);
        const uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW;
        Show();
        NativeMethods.SetWindowPos(handle, NativeMethods.HWND_TOPMOST, x, work.Top + 8, 260, 260, flags);   // arrive sur le bon écran (son échelle est alors prise en compte)
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        UpdateLayout();
        var height = Math.Min((int)(ActualHeight * scale), work.Height - 16);
        var y = work.Top + Math.Max(8, (work.Height - height) / 2);
        NativeMethods.SetWindowPos(handle, NativeMethods.HWND_TOPMOST, x, y, width, height, flags);
        Activate();
        NativeMethods.ForceForeground(handle);
        _input.Focus();
        _input.SelectAll();
    }
}
