using System.Drawing;
using System.Drawing.Drawing2D;
using NemoPc.Core.Models;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>L'icône de la barre des tâches : état, prochaine session, actions, notifications.</summary>
internal sealed class TrayController : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _next = new() { Enabled = false };
    private readonly Forms.ToolStripMenuItem _status = new() { Enabled = false };
    private readonly Forms.ToolStripMenuItem _focusStatus = new() { Enabled = false, Visible = false };
    private readonly Forms.ToolStripMenuItem _bypass = new() { Visible = false };
    private readonly Forms.ToolStripMenuItem _autostart = new("Démarrer avec Windows") { CheckOnClick = true };
    private readonly Forms.ToolStripMenuItem _quit = new("Quitter");
    private readonly Forms.ToolStripMenuItem _longPrompts = new("Prompts longs (si les commandes /nemo-prompt ne marchent pas)") { CheckOnClick = true };

    public Func<string> NextSessionText { get; set; } = () => "";
    public Func<string> StatusText { get; set; } = () => "";
    public Func<bool> IsLocked { get; set; } = () => false;
    /// <summary>Texte du mode concentration actif ("" = aucun, masque aussi le bypass — voir FocusRunner).</summary>
    public Func<string> FocusStatusText { get; set; } = () => "";
    /// <summary>Libellé du bypass ("Bypass 5 min (N restants)" / "Bypass épuisés — revient demain") et s'il est cliquable.</summary>
    public Func<(string Text, bool Enabled)> BypassState { get; set; } = () => ("", false);
    public Action<BuildReason>? OnStartFree { get; set; }
    public Action? OnOpenPlanning { get; set; }
    public Action? OnRefresh { get; set; }
    public Action? OnSettings { get; set; }
    public Action? OnConnectClaude { get; set; }
    public Action? OnLastExercise { get; set; }
    public Action? OnBypass { get; set; }
    public Action? OnQuit { get; set; }
    public Func<bool> LongPromptsState { get; set; } = () => false;
    public Action<bool>? OnLongPrompts { get; set; }

    public TrayController()
    {
        var menu = new Forms.ContextMenuStrip();
        var free = new Forms.ToolStripMenuItem("Réviser maintenant (sans verrou)");
        var freeNormal = new Forms.ToolStripMenuItem("Session complète");
        var freeReview = new Forms.ToolStripMenuItem("Revoir aujourd'hui");
        var freeDeepDive = new Forms.ToolStripMenuItem("Approfondir");
        freeNormal.Click += (_, _) => OnStartFree?.Invoke(BuildReason.FreeNormal);
        freeReview.Click += (_, _) => OnStartFree?.Invoke(BuildReason.ReviewToday);
        freeDeepDive.Click += (_, _) => OnStartFree?.Invoke(BuildReason.DeepDive);
        free.DropDownItems.AddRange(new Forms.ToolStripItem[] { freeNormal, freeReview, freeDeepDive });
        var planning = new Forms.ToolStripMenuItem("Ouvrir mon planning");
        planning.Click += (_, _) => OnOpenPlanning?.Invoke();
        var refresh = new Forms.ToolStripMenuItem("Actualiser le planning");
        refresh.Click += (_, _) => OnRefresh?.Invoke();
        var connectClaude = new Forms.ToolStripMenuItem("Se connecter à Claude…");
        connectClaude.Click += (_, _) => OnConnectClaude?.Invoke();
        var lastExercise = new Forms.ToolStripMenuItem("Dernier exercice");
        lastExercise.Click += (_, _) => OnLastExercise?.Invoke();
        var settings = new Forms.ToolStripMenuItem("Paramètres…");
        settings.Click += (_, _) => OnSettings?.Invoke();
        _autostart.Click += (_, _) =>
        {
            try
            {
                Autostart.Set(_autostart.Checked);
            }
            catch (Exception ex)
            {
                Log.Error("Démarrage automatique impossible", ex);
                _autostart.Checked = Autostart.IsEnabled();
            }
        };
        _quit.Click += (_, _) => OnQuit?.Invoke();
        _longPrompts.Click += (_, _) => OnLongPrompts?.Invoke(_longPrompts.Checked);
        _bypass.Click += (_, _) => OnBypass?.Invoke();

        menu.Items.AddRange(new Forms.ToolStripItem[]
        {
            _next, _status, _focusStatus, _bypass, new Forms.ToolStripSeparator(), free, lastExercise, planning, refresh, connectClaude, new Forms.ToolStripSeparator(), settings, _autostart, _longPrompts, _quit
        });
        menu.Opening += (_, _) =>
        {
            _next.Text = NextSessionText();
            _status.Text = StatusText();
            _autostart.Checked = Autostart.IsEnabled();
            _longPrompts.Checked = LongPromptsState();
            _quit.Enabled = !IsLocked(); // pas de sortie pendant un verrou
            free.Enabled = !IsLocked();
            lastExercise.Enabled = !IsLocked();

            var focusText = FocusStatusText();
            _focusStatus.Visible = focusText.Length > 0;
            _focusStatus.Text = focusText;
            var (bypassText, bypassEnabled) = BypassState();
            _bypass.Visible = _focusStatus.Visible;
            _bypass.Text = bypassText;
            _bypass.Enabled = bypassEnabled;
        };

        _icon = new Forms.NotifyIcon { Icon = MakeIcon(), Text = "Nemo — révision espacée", Visible = true, ContextMenuStrip = menu };
        _icon.DoubleClick += (_, _) => OnOpenPlanning?.Invoke();
        _icon.BalloonTipClicked += (_, _) =>
        {
            var handler = _onNextBalloonClicked;
            _onNextBalloonClicked = null; // one-shot : un clic plus tard sur une notif ordinaire ne redéclenche rien
            handler?.Invoke();
        };
    }

    private Action? _onNextBalloonClicked;

    public void Notify(string title, string text)
    {
        _onNextBalloonClicked = null;
        try
        {
            _icon.ShowBalloonTip(8000, title, text, Forms.ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            Log.Warn("Notification impossible : " + ex.Message);
        }
    }

    /// <summary>Notification qui, cliquée, déclenche <paramref name="onClick"/> — pour proposer de reprendre une
    /// session sans verrouiller tout de suite (voir <see cref="SessionRunner"/>).</summary>
    public void NotifyActionable(string title, string text, Action onClick)
    {
        _onNextBalloonClicked = onClick;
        try
        {
            _icon.ShowBalloonTip(0, title, text, Forms.ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            Log.Warn("Notification impossible : " + ex.Message);
        }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }

    /// <summary>Icône de l'exe (app.ico, embarquée à la compilation) pour que la barre des tâches et le
    /// raccourci du menu Démarrer montrent la même icône ; repli généré si l'exe n'en a pas.</summary>
    private static Icon MakeIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is not null)
            {
                var icon = Icon.ExtractAssociatedIcon(exe);
                if (icon is not null) return icon;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Icône de l'exe illisible, repli sur l'icône générée : " + ex.Message);
        }

        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var fill = new SolidBrush(Color.FromArgb(0x2F, 0x6F, 0xEB));
            g.FillEllipse(fill, 1, 1, 30, 30);
            using var font = new Font("Segoe UI", 15, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("N", font, Brushes.White, new RectangleF(0, 1, 32, 32), format);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
