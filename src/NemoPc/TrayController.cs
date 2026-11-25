using System.Drawing;
using System.Drawing.Drawing2D;
using NemoPc.Core.Assistants;
using NemoPc.Core.Models;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>L'icône de la barre des tâches : état, prochaine session, actions, notifications.</summary>
internal sealed class TrayController : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _next = new() { Enabled = false };
    private readonly Forms.ToolStripMenuItem _status = new() { Enabled = false };
    private readonly Forms.ToolStripMenuItem _generation = new() { Visible = false };
    private readonly Forms.ToolStripMenuItem _focusStatus = new() { Enabled = false, Visible = false };
    private readonly Forms.ToolStripMenuItem _limitsStatus = new() { Enabled = false, Visible = false };
    private readonly Forms.ToolStripMenuItem _bypass = new() { Visible = false };
    private readonly Forms.ToolStripMenuItem _autostart = new("Démarrer avec Windows") { CheckOnClick = true };
    private readonly Forms.ToolStripMenuItem _quit = new("Quitter");
    private readonly Forms.ToolStripMenuItem _longPrompts = new("Prompts longs (si les commandes /nemo-prompt ne marchent pas)") { CheckOnClick = true };

    public Func<string> NextSessionText { get; set; } = () => "";
    public Func<string> StatusText { get; set; } = () => "";
    /// <summary>Où en est la génération de la séance (« Séance en préparation : lecture de tes cours… », « Ta séance est prête. », ou l'échec) ; "" = rien. Cliquer l'ouvre sur l'accueil.</summary>
    public Func<string> GenerationStatusText { get; set; } = () => "";
    public Func<bool> IsLocked { get; set; } = () => false;
    /// <summary>Texte du mode concentration actif ("" = aucun, masque aussi le bypass — voir FocusRunner).</summary>
    public Func<string> FocusStatusText { get; set; } = () => "";
    /// <summary>Temps restant aujourd'hui sur les sites/apps limités ("" = aucune limite configurée).</summary>
    public Func<string> LimitsStatusText { get; set; } = () => "";
    /// <summary>Libellé du bypass ("Bypass 5 min (N restants)" / "Bypass épuisés — revient demain") et s'il est cliquable.</summary>
    public Func<(string Text, bool Enabled)> BypassState { get; set; } = () => ("", false);
    public Action<BuildReason>? OnStartFree { get; set; }
    public Action? OnOpenPlanning { get; set; }
    public Action? OnOpenHome { get; set; }
    /// <summary>Ouvre Phiby, le compagnon de révision (même chose que son raccourci clavier).</summary>
    public Action? OnOpenPhiby { get; set; }
    /// <summary>Une question tapée sur l'accueil : Phiby s'ouvre et la reçoit.</summary>
    public Action<string>? OnAskPhiby { get; set; }
    /// <summary>Ouvre Jacob, le mode Devoirs de Phiby (même chose que son raccourci clavier).</summary>
    public Action? OnOpenJacob { get; set; }
    /// <summary>Le raccourci de Jacob en clair, pour le menu (« Ctrl+Alt+J »).</summary>
    public Func<string> JacobHotkeyText { get; set; } = () => "";
    /// <summary>Ouvre la fenêtre principale sur une section (« Réglages:ia », « Phiby »…).</summary>
    public Action<string>? OnOpenSection { get; set; }
    /// <summary>Le raccourci de Phiby en clair, pour le menu (« Ctrl+Alt+Space »).</summary>
    public Func<string> PhibyHotkeyText { get; set; } = () => "";
    /// <summary>Ouvre une page du site Nemo dans le navigateur (« /controles », « /bilan »…), déjà connectée au profil.</summary>
    public Action<string>? OnOpenSite { get; set; }
    public Action? OnOpenAssistant { get; set; }
    public Action? OnRefresh { get; set; }
    public Action? OnSettings { get; set; }
    public Action? OnConnectClaude { get; set; }
    public Action? OnAddToChatGpt { get; set; }
    public Action<AssistantSite>? OnAssistantChanged { get; set; }
    public Action? OnLastExercise { get; set; }
    public Action? OnBypass { get; set; }
    public Action? OnQuit { get; set; }
    /// <summary>« Installer » (carte de l'accueil, notification) : télécharge depuis le serveur Nemo, vérifie et installe la dernière version, puis quitte (voir SelfUpdater).</summary>
    public Action? OnUpdateNow { get; set; }
    public Func<bool> LongPromptsState { get; set; } = () => false;
    public Action<bool>? OnLongPrompts { get; set; }
    /// <summary>Case « Démarrer avec Windows » modifiée par l'élève (true = activé).</summary>
    public Action<bool>? OnAutostartChanged { get; set; }

    public TrayController()
    {
        var menu = new Forms.ContextMenuStrip { Font = TrayTheme.MenuFont(), Renderer = TrayTheme.Renderer(), ShowImageMargin = false, ShowCheckMargin = true };
        // « Ouvrir Nemo » en gras : c'est l'action par défaut (clic sur l'icône), comme dans les menus de Windows.
        var home = new Forms.ToolStripMenuItem("Ouvrir Nemo") { Font = new System.Drawing.Font(TrayTheme.MenuFont(), System.Drawing.FontStyle.Bold) };
        home.Click += (_, _) => OnOpenHome?.Invoke();
        var phiby = new Forms.ToolStripMenuItem("Ouvrir Phiby");
        phiby.Click += (_, _) => OnOpenPhiby?.Invoke();
        var jacob = new Forms.ToolStripMenuItem("Ouvrir Jacob (devoirs)");
        jacob.Click += (_, _) => OnOpenJacob?.Invoke();
        var openAssistant = new Forms.ToolStripMenuItem();
        openAssistant.Click += (_, _) => OnOpenAssistant?.Invoke();
        var free = new Forms.ToolStripMenuItem("Réviser");
        var freeNormal = new Forms.ToolStripMenuItem("Commencer ma séance");
        var freeReview = new Forms.ToolStripMenuItem("Revoir aujourd'hui");
        var freeDeepDive = new Forms.ToolStripMenuItem("Approfondir");
        freeNormal.Click += (_, _) => OnStartFree?.Invoke(BuildReason.FreeNormal);
        freeReview.Click += (_, _) => OnStartFree?.Invoke(BuildReason.ReviewToday);
        freeDeepDive.Click += (_, _) => OnStartFree?.Invoke(BuildReason.DeepDive);
        var planning = new Forms.ToolStripMenuItem("Ouvrir le planning");
        planning.Click += (_, _) => OnOpenPlanning?.Invoke();
        var refresh = new Forms.ToolStripMenuItem("Actualiser le planning");
        refresh.Click += (_, _) => OnRefresh?.Invoke();
        var assistantMenu = new Forms.ToolStripMenuItem();
        var claude = new Forms.ToolStripMenuItem("Claude");
        var chatGpt = new Forms.ToolStripMenuItem("ChatGPT");
        claude.Click += (_, _) => OnAssistantChanged?.Invoke(AssistantSite.Claude);
        chatGpt.Click += (_, _) => OnAssistantChanged?.Invoke(AssistantSite.ChatGpt);
        assistantMenu.DropDownItems.AddRange(new Forms.ToolStripItem[] { claude, chatGpt });
        void RefreshAssistant()
        {
            assistantMenu.Text = $"Assistant : {AssistantSite.Current.Label}";
            claude.Checked = AssistantSite.Current == AssistantSite.Claude;
            chatGpt.Checked = AssistantSite.Current == AssistantSite.ChatGpt;
        }
        RefreshAssistant();
        var connectClaude = new Forms.ToolStripMenuItem($"Se connecter à {AssistantSite.Current.Label}…");
        connectClaude.Click += (_, _) => OnConnectClaude?.Invoke();
        var addToChatGpt = new Forms.ToolStripMenuItem("Ajouter Nemo à ChatGPT…");
        addToChatGpt.Click += (_, _) => OnAddToChatGpt?.Invoke();
        var lastExercise = new Forms.ToolStripMenuItem("Reprendre le dernier exercice");
        lastExercise.Click += (_, _) => OnLastExercise?.Invoke();
        free.DropDownItems.AddRange(new Forms.ToolStripItem[] { freeNormal, freeReview, freeDeepDive, new Forms.ToolStripSeparator(), lastExercise });
        var planningMenu = new Forms.ToolStripMenuItem("Planning");
        planningMenu.DropDownItems.AddRange(new Forms.ToolStripItem[] { planning, refresh });
        var settings = new Forms.ToolStripMenuItem("Profil et connexion…");
        settings.Click += (_, _) => OnSettings?.Invoke();
        var accounts = new Forms.ToolStripMenuItem("Comptes d'IA…");
        accounts.Click += (_, _) => OnOpenSection?.Invoke("Réglages:ia");
        var settingsMenu = new Forms.ToolStripMenuItem("Réglages");
        _autostart.Click += (_, _) =>
        {
            try
            {
                Autostart.Set(_autostart.Checked);
                OnAutostartChanged?.Invoke(_autostart.Checked);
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
        _generation.Click += (_, _) => OnOpenHome?.Invoke();

        // Rangé par usage : ouvrir, l'état, puis Réviser / Planning / Assistant, puis les Réglages, puis Quitter.
        assistantMenu.DropDownItems.AddRange(new Forms.ToolStripItem[] { new Forms.ToolStripSeparator(), openAssistant, connectClaude, addToChatGpt });
        settingsMenu.DropDownItems.AddRange(new Forms.ToolStripItem[] { settings, accounts, new Forms.ToolStripSeparator(), _autostart, _longPrompts });
        menu.Items.AddRange(new Forms.ToolStripItem[]
        {
            home, phiby, jacob,
            new Forms.ToolStripSeparator(),
            _next, _status, _generation, _focusStatus, _limitsStatus, _bypass,
            new Forms.ToolStripSeparator(),
            free, planningMenu, assistantMenu,
            new Forms.ToolStripSeparator(),
            settingsMenu, _quit
        });
        menu.Opening += (_, _) =>
        {
            RefreshAssistant();
            phiby.Text = PhibyHotkeyText() is { Length: > 0 } hotkey ? $"Ouvrir Phiby   ({hotkey})" : "Ouvrir Phiby";
            jacob.Text = JacobHotkeyText() is { Length: > 0 } jacobKey ? $"Ouvrir Jacob (devoirs)   ({jacobKey})" : "Ouvrir Jacob (devoirs)";
            jacob.Enabled = !IsLocked(); // comme Phiby : pas de Jacob pendant un verrou de révision
            openAssistant.Text = $"Ouvrir {AssistantSite.Current.Label} sans modèle";
            accounts.Text = AiRuntimeStatusText().Length > 0 ? $"Comptes d'IA… ({AiRuntimeStatusText()})" : "Comptes d'IA…";
            openAssistant.Enabled = free.Enabled = !IsLocked();
            connectClaude.Text = $"Se connecter à {AssistantSite.Current.Label}…";
            _next.Text = NextSessionText();
            _status.Text = StatusText();
            var generationText = GenerationStatusText();
            _generation.Visible = generationText.Length > 0;
            _generation.Text = generationText.Length > 80 ? generationText[..79] + "…" : generationText;
            _generation.ToolTipText = generationText;
            _autostart.Checked = Autostart.IsEnabled();
            _longPrompts.Checked = LongPromptsState();
            _quit.Enabled = !IsLocked(); // pas de sortie pendant un verrou
            free.Enabled = !IsLocked();
            lastExercise.Enabled = !IsLocked();
            addToChatGpt.Enabled = !IsLocked();

            var focusText = FocusStatusText();
            _focusStatus.Visible = focusText.Length > 0;
            _focusStatus.Text = focusText;
            var limitsText = LimitsStatusText();
            _limitsStatus.Visible = limitsText.Length > 0;
            _limitsStatus.Text = limitsText;
            var (bypassText, bypassEnabled) = BypassState();
            _bypass.Visible = _focusStatus.Visible;
            _bypass.Text = bypassText;
            _bypass.Enabled = bypassEnabled;
        };

        _icon = new Forms.NotifyIcon { Icon = MakeIcon(), Text = "Nemo — révision espacée", Visible = true, ContextMenuStrip = menu };
        // Un simple clic gauche ouvre Nemo (comme les autres icônes de Windows) ; le double-clic aussi, et rouvrir une fenêtre ouverte ne fait que la ramener devant.
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) OnOpenHome?.Invoke(); };
        _icon.DoubleClick += (_, _) => OnOpenHome?.Invoke();
        _icon.BalloonTipClicked += (_, _) =>
        {
            var handler = _onNextBalloonClicked;
            _onNextBalloonClicked = null; // one-shot : un clic plus tard sur une notif ordinaire ne redéclenche rien
            handler?.Invoke();
        };
    }

    /// <summary>L'info-bulle de l'icône pendant qu'une séance se prépare (« Nemo — séance en préparation : lecture de tes cours… ») ; vide = l'info-bulle habituelle.</summary>
    public void RefreshGenerationTooltip(string generationText)
    {
        try
        {
            var text = generationText.Length == 0 ? "Nemo — révision espacée" : "Nemo — " + generationText;
            _icon.Text = text.Length > 63 ? text[..62] + "…" : text; // 63 caractères au plus (limite de Windows)
        }
        catch (Exception ex)
        {
            Log.Warn("Info-bulle de l'icône impossible : " + ex.Message);
        }
    }

    /// <summary>Qui construit les sessions, en quelques mots pour le menu (« OpenAI », « site Claude »).</summary>
    public Func<string> AiStatus { get; set; } = () => "";
    private string AiRuntimeStatusText() => AiStatus();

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

    /// <summary>La bulle Nemo (app.ico embarquée en ressource : cadre 16/24/32 px choisi selon l'écran, net à tous les
    /// DPI) ; repli : icône de l'exe, puis bulle dessinée.</summary>
    private static Icon MakeIcon()
    {
        try
        {
            var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"));
            return new Icon(info.Stream, Forms.SystemInformation.SmallIconSize);
        }
        catch (Exception ex)
        {
            Log.Warn("Icône embarquée illisible, repli : " + ex.Message);
        }
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is not null && Icon.ExtractAssociatedIcon(exe) is { } icon) return icon;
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
            using var fill = new SolidBrush(Color.FromArgb(0xFF, 0x8A, 0x6D));
            g.FillEllipse(fill, 2, 2, 28, 28);
            using var ring = new Pen(Color.FromArgb(0x11, 0x16, 0x1F), 3);
            g.DrawEllipse(ring, 2, 2, 28, 28);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
