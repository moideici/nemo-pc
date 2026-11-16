using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using NemoPc.Core.Locking;

namespace NemoPc.Locking;

/// <summary>
/// Petite fenêtre qui reste à l'écran pendant une sortie d'urgence du verrou (les fenêtres du verrou sont alors masquées, le PC
/// est libre) : le temps de pause restant, l'heure à laquelle le verrou reprend (celle du créneau ne bouge pas) et « Reprendre
/// maintenant ». Coin bas-droit de la zone de travail de l'écran principal ; au premier plan mais sans voler le focus.
/// </summary>
internal sealed class PauseWindow : Window
{
    private readonly TextBlock _clock = Charte.Title("5:00", 34);
    private readonly string _screenName;
    private bool _placed;

    public PauseWindow(string screenName, DateTimeOffset slotEnd)
    {
        _screenName = screenName;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Charte.StyleWindow(this);
        Title = "Nemo — sortie d'urgence";
        AutomationProperties.SetName(this, "Sortie d'urgence en cours");

        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18), MinWidth = 280 };
        panel.Children.Add(Charte.Caption("Sortie d'urgence"));
        _clock.Margin = new Thickness(0, 4, 0, 4);
        AutomationProperties.SetName(_clock, "Temps restant de la sortie d'urgence");
        panel.Children.Add(_clock);
        panel.Children.Add(Charte.Body14($"Le PC est libre. Le verrou reprend ensuite ; le créneau, lui, finit toujours à {slotEnd.ToLocalTime():HH:mm}.", muted: true));
        var resume = Charte.MakeButton("Reprendre maintenant", ButtonKind.Primary);
        resume.Margin = new Thickness(0, 14, 0, 0);
        AutomationProperties.SetHelpText(resume, "Reprend le verrou tout de suite. La sortie d'urgence déjà utilisée ne se rend pas.");
        resume.Click += (_, _) => ResumeRequested?.Invoke();
        panel.Children.Add(resume);
        Content = new Border { BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(Charte.Stroke * 2), Child = panel };
        Closing += (_, e) => { if (!AllowClose) e.Cancel = true; };
        ContentRendered += (_, _) => Place();
    }

    public bool AllowClose { get; set; }
    public event Action? ResumeRequested;

    public void Update(TimeSpan remaining) => _clock.Text = LockPause.Clock(remaining);

    /// <summary>Coin bas-droit de la zone de travail de l'écran (pixels réels : la fenêtre est mesurée une fois affichée).</summary>
    private void Place()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == _screenName) ?? System.Windows.Forms.Screen.PrimaryScreen;
        if (hwnd == IntPtr.Zero || screen is null || !NativeMethods.GetWindowRect(hwnd, out var r)) return;
        var w = r.Right - r.Left;
        var h = r.Bottom - r.Top;
        var wa = screen.WorkingArea;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, wa.Right - w - 24, wa.Bottom - h - 24, w, h, NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOACTIVATE);
        _placed = true;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_placed) Dispatcher.BeginInvoke(Place);
    }
}
