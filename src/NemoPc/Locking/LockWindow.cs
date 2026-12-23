using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using NemoPc.Core.Ai;
using NemoPc.Core.Assistants;
using NemoPc.Core.Locking;
using Microsoft.Web.WebView2.Wpf;
using Forms = System.Windows.Forms;

namespace NemoPc.Locking;

/// <summary>
/// La fenêtre de révision. Verrouillée : plein écran sur son écran, toujours au premier plan, sans barre de titre ni
/// bouton de fermeture. Libre (« Réviser maintenant ») : une fenêtre ordinaire. Affiche les pages web de nemo dans
/// WebView2 — les exercices sont donc EXACTEMENT ceux du téléphone.
/// </summary>
internal sealed class LockWindow : Window
{
    private readonly bool _locked;
    private readonly WebView2 _web = new();
    private readonly TextBlock _title = new();
    private readonly TextBlock _countdown = new();
    private readonly TextBlock _notice = new();
    private readonly Border _waiting = new();
    private readonly TextBlock _waitingText = Charte.Body14("");
    private readonly Button _home = Charte.MakeButton("Accueil");
    private readonly Border _noticeHost = new();
    private Button _restart = new();
    private Button _finish = new();
    private readonly LogoMark _logo;
    private readonly Border _barFrame;
    private readonly DockPanel _barPanel;
    // « Sortie d'urgence » (libère le PC, consomme une sortie du jour) : jamais « Pause », réservé à la pause du lecteur web qui ne libère rien.
    private readonly Button _pause = Charte.MakeButton("Sortie d'urgence");
    // Double écran hors verrou : « 2 écrans » / « 1 écran », seulement quand un autre écran existe et qu'un exercice est affiché.
    private readonly Button _dualToggle = Charte.MakeButton("2 écrans");
    private bool _pageShowsLock, _pauseWired;
    private readonly Border _flash = new() { Opacity = 0, IsHitTestVisible = false };
    private readonly Border _countdownPill;
    private readonly TextBlock _stageText = new();
    private readonly Border _stagePill;
    private readonly TextBlock _streakText = new();
    private readonly Border _streakPill;
    private readonly TextBlock _scoreText = new();
    private readonly Border _scorePill;
    // Seules les bonnes réponses sont comptées dans le bandeau natif : une erreur ne s'affiche que dans la carte de la page (rapport de style, C1).
    private int _correct;
    private Forms.Screen? _screen;
    private string _allowedHost = "";
    private int _loadFailures;
    private bool _closed;
    private DispatcherTimer? _navigationRetry;
    private event Action<string>? ExerciseLinkRequested;

    /// <summary>Serveur Nemo dont les liens de révision restent utilisables, même après le débrief.</summary>
    public string? ExerciseServerUrl { get; set; }
    /// <summary>
    /// Jeton du profil : la PREMIÈRE page d'exercice du serveur Nemo s'ouvre avec <c>?key=</c> pour que la séance soit jouée connectée
    /// (le serveur pose le cookie et revient à l'adresse sans le jeton ; voir <see cref="ExerciseSignIn"/>). Null : pas de connexion.
    /// </summary>
    public string? ExerciseSignInToken { get; set; }
    private bool _signedIn;
    /// <summary>Lien de révision cliqué en dehors d'une génération surveillée.</summary>
    public event Action<string>? ExerciseOpenRequested;
    public event Action? HomeRequested;

    /// <summary>Le choix au moment de l'ouverture : une bascule du menu ne détourne pas une session déjà ouverte.</summary>
    public AssistantSite Assistant { get; private set; }

    /// <summary>Change le site de l'assistant de CETTE fenêtre : le repli d'une construction native passe par Claude (le site de ChatGPT sans connecteur Nemo ne peut rien publier).</summary>
    public void UseAssistant(AssistantSite assistant) => Assistant = assistant;

    public LockWindow(bool locked, string title, bool previewBar = false, AssistantSite? assistant = null)
    {
        _locked = locked;
        Assistant = assistant ?? AssistantSite.Current;
        Title = title;
        Charte.StyleWindow(this);
        _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(Charte.Bg.R, Charte.Bg.G, Charte.Bg.B);
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (locked)
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            ShowInTaskbar = false;
        }
        else
        {
            Width = 1100;
            Height = 820;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            // Écran à 150 % (1920×1080 = 1280×688 unités utiles) : 820 de haut ne tient pas, la fenêtre centrée partait au-dessus de
            // l'écran avec sa barre de titre et sa barre (Accueil, « 2 écrans »). Une fois posée, elle est ramenée dans la zone utile.
            // Seulement pour une fenêtre centrée : les fenêtres de travail cachées (hors écran, Manual) ne bougent pas.
            Loaded += (_, _) => FitIntoWorkArea();
        }

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bar = new DockPanel { LastChildFill = true, Margin = new Thickness(12, 8, 12, 8) };
        _barPanel = bar;
        _logo = Charte.Logo(24);
        _logo.VerticalAlignment = VerticalAlignment.Center;
        _logo.Margin = new Thickness(4, 0, 22, 0);
        DockPanel.SetDock(_logo, Dock.Left);

        // Pastilles du bandeau, texte à l'encre sur fond neutre : matière en cours, combo (bonnes réponses d'affilée), bonnes réponses.
        _stagePill = MakePill(_stageText, Charte.Ciel, mono: false);
        _stagePill.Margin = new Thickness(0, 0, 14, 0);
        DockPanel.SetDock(_stagePill, Dock.Left);
        _streakPill = MakePill(_streakText, Charte.Corail, mono: true);
        DockPanel.SetDock(_streakPill, Dock.Right);
        _scorePill = MakePill(_scoreText, Charte.Card, mono: true);
        _scoreText.Foreground = Charte.InkBrush; // sur carte : encre du thème (paire carte/encre)
        DockPanel.SetDock(_scorePill, Dock.Right);

        _title.Text = title;
        _title.Foreground = Charte.InkBrush;
        _title.FontFamily = Charte.Display;
        _title.FontSize = 18;
        _title.Margin = new Thickness(0, 0, 14, 0);
        _title.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(_title, Dock.Left);
        _home.Padding = new Thickness(12, 4, 12, 5);
        _home.Margin = new Thickness(0, 0, 12, 0);
        _home.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        _home.Click += (_, _) => HomeRequested?.Invoke();
        DockPanel.SetDock(_home, Dock.Left);

        // Chrono en DM Mono dans une pastille carte (texte encre/craie sur carte : paire définie ensemble).
        _countdown.Foreground = Charte.InkBrush;
        _countdown.FontFamily = Charte.Mono;
        _countdown.FontSize = 15;
        _countdown.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(_countdown, "Temps restant du verrou");
        AutomationProperties.SetLiveSetting(_countdown, AutomationLiveSetting.Off); // change chaque seconde : jamais annoncé tout seul
        _countdownPill = new Border
        {
            Background = Charte.CardBrush, BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(Charte.Stroke),
            CornerRadius = new CornerRadius(Charte.Radius), Padding = new Thickness(12, 3, 12, 4), Margin = new Thickness(8, 0, 4, 0),
            Child = _countdown
        };
        DockPanel.SetDock(_countdownPill, Dock.Right);

        var restart = Charte.MakeButton("Nouvelle série");
        restart.Padding = new Thickness(14, 4, 14, 5);
        restart.Margin = new Thickness(8, 0, 0, 0);
        restart.Visibility = Visibility.Collapsed;
        restart.Click += (_, _) => RestartRequested?.Invoke();
        _restart = restart;
        DockPanel.SetDock(_restart, Dock.Right);

        var finish = Charte.MakeButton("Terminer la révision", ButtonKind.Primary);
        finish.Padding = new Thickness(14, 4, 14, 5);
        finish.Margin = new Thickness(8, 0, 0, 0);
        finish.Visibility = Visibility.Collapsed;
        finish.Click += (_, _) => FinishRequested?.Invoke();
        _finish = finish;
        DockPanel.SetDock(_finish, Dock.Right);

        // Sortie d'urgence (la même qu'Android : sortie d'urgence du profil) : visible seulement pendant un verrou, voir EnablePause.
        // Au moins 32 px de haut, même en barre compacte (cible clavier et souris).
        _pause.Padding = new Thickness(14, 4, 14, 5);
        _pause.MinHeight = 32;
        _pause.ToolTip = "Libère le PC 5 minutes (2 sorties par jour, tous appareils confondus). Deux clics pour confirmer. F6 : passer de la page aux boutons.";
        AutomationProperties.SetHelpText(_pause, "Libère le PC 5 minutes et utilise une des 2 sorties d'urgence du jour. Deux clics pour confirmer.");
        _pause.Margin = new Thickness(8, 0, 0, 0);
        _pause.Visibility = Visibility.Collapsed;
        _pause.Click += (_, _) => PauseRequested?.Invoke();
        DockPanel.SetDock(_pause, Dock.Right);

        _dualToggle.Padding = new Thickness(14, 4, 14, 5);
        _dualToggle.Margin = new Thickness(8, 0, 0, 0);
        _dualToggle.Visibility = Visibility.Collapsed;
        _dualToggle.ToolTip = "Question sur cet écran, suivi et outils (brouillon, calculatrice) sur l'autre";
        _dualToggle.Click += (_, _) => DualToggleRequested?.Invoke();
        DockPanel.SetDock(_dualToggle, Dock.Right);

        // Avis = surlignage jaune, texte encre fixe.
        _notice.Foreground = Charte.FixedInkBrush;
        _notice.FontFamily = Charte.Body;
        _notice.FontSize = 14;
        _notice.FontWeight = FontWeights.Bold;
        AutomationProperties.SetName(_notice, "Avis");
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        _notice.TextWrapping = TextWrapping.Wrap; // un avis long passe sur deux lignes au lieu d'être coupé (le texte complet est aussi en infobulle)
        _noticeHost.Background = Charte.B(Charte.Jaune);
        _noticeHost.BorderBrush = Charte.LineBrush;
        _noticeHost.BorderThickness = new Thickness(Charte.Stroke);
        _noticeHost.CornerRadius = new CornerRadius(Charte.Radius);
        _noticeHost.Padding = new Thickness(12, 3, 12, 4);
        _noticeHost.MaxHeight = 56;
        _noticeHost.HorizontalAlignment = HorizontalAlignment.Left;
        _noticeHost.VerticalAlignment = VerticalAlignment.Center;
        _noticeHost.Visibility = Visibility.Collapsed;
        _noticeHost.Child = _notice;

        _home.MinHeight = 32;
        bar.Children.Add(_home);
        bar.Children.Add(_logo);
        bar.Children.Add(_title);
        bar.Children.Add(_stagePill);
        bar.Children.Add(_countdownPill);
        AutomationProperties.SetLiveSetting(_spoken, AutomationLiveSetting.Polite);
        DockPanel.SetDock(_spoken, Dock.Right);
        bar.Children.Add(_spoken);
        bar.Children.Add(_finish);
        bar.Children.Add(_pause);
        bar.Children.Add(_dualToggle);
        bar.Children.Add(_restart);
        bar.Children.Add(_streakPill);
        bar.Children.Add(_scorePill);
        bar.Children.Add(_noticeHost);
        // Flash vert/rose DERRIÈRE le contenu du bandeau à chaque réponse (la couleur derrière le texte, jamais dedans).
        var barLayers = new Grid();
        barLayers.Children.Add(_flash);
        barLayers.Children.Add(bar);
        _barFrame = new Border
        {
            Background = Charte.CardBrush, BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(0, 0, 0, Charte.Stroke), Child = barLayers
        };
        if (!locked && !previewBar) _barFrame.Visibility = Visibility.Collapsed;

        Grid.SetRow(_barFrame, 0);
        Grid.SetRow(_web, 1);
        AutomationProperties.SetName(_barFrame, "Barre du verrou");
        AutomationProperties.SetName(_web, "Page de révision");
        // Clavier : Tab passe de la fin de la page aux boutons de la barre (WebView2 relaie MoveFocusRequested à WPF, la fenêtre boucle) ;
        // F6 saute directement de la page à la barre et retour, comme entre les volets d'un navigateur.
        KeyboardNavigation.SetTabNavigation(root, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetTabNavigation(_barPanel, KeyboardNavigationMode.Continue);
        PreviewKeyDown += OnPaneKey;
        root.Children.Add(_barFrame);
        root.Children.Add(_web);
        _waiting.Child = null;
        _waiting.Background = Charte.BgBrush;
        _waiting.Visibility = Visibility.Collapsed;
        Grid.SetRow(_waiting, 1);
        root.Children.Add(_waiting);
        Content = root;

        Closing += (_, e) =>
        {
            if (_locked && !AllowClose) e.Cancel = true; // Alt+F4 n'ouvre aucune porte
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _navigationRetry?.Stop();
        };
    }

    /// <summary>Vrai une fois la session finie : seul moment où la fenêtre a le droit de se fermer.</summary>
    public bool AllowClose { get; set; }

    /// <summary>
    /// Faux UNIQUEMENT pour la fenêtre de connexion à Claude (hors verrou, une fois) : un login claude.ai passe
    /// souvent par un domaine tiers (Google, Microsoft…) que le filtre d'hôte bloquerait sinon. Vrai partout
    /// ailleurs, y compris pendant le verrou : la navigation y reste toujours limitée à un seul hôte à la fois.
    /// </summary>
    public bool RestrictNavigation { get; set; } = true;

    /// <summary>La page a posté un résultat final. <see cref="PageResult.Completed"/> : false = arrêt avant la fin ; null/true = à
    /// faire confirmer par le serveur (voir WebShim, LockSession.OnPageFinished) ; <see cref="PageResult.ExerciseId"/> : l'exercice du
    /// résultat (une entrée rejouée depuis la file peut être celle d'un AUTRE exercice).</summary>
    public event Action<PageResult>? ResultPosted;
    /// <summary>La phrase de sortie calculée par la page (événement « exit »), relayée telle quelle dans le bandeau.</summary>
    public event Action<string>? ExitLabelReceived;
    public event Action? RestartRequested;
    public event Action? FinishRequested;
    /// <summary>La page reste inaccessible après plusieurs essais (serveur en panne, hors ligne).</summary>
    public event Action? LoadFailed;
    /// <summary>Une navigation vient de charger avec succès (après les éventuels essais internes).</summary>
    public event Action? PageLoaded;
    /// <summary>La page annonce la fin de la session EN LOCAL (résultat enregistré dans sa file d'envoi, peut-être pas
    /// encore reçu par le serveur). Paramètre : false = arrêt volontaire, sinon fini (voir WebShim, LockSession).</summary>
    public event Action<PageResult>? LocalResult;
    /// <summary>Le service worker a (ou n'a PAS pu) pré-charger tout le parcours affiché pour l'usage hors ligne.</summary>
    public event Action<bool>? OfflineReadyChanged;
    /// <summary>Nombre de résultats que la page n'a pas encore pu envoyer au serveur.</summary>
    public event Action<int>? PendingResultsChanged;
    /// <summary>Une réponse vient d'être donnée (juste ou non, série de bonnes réponses en cours) — logofx.js.</summary>
    public event Action<bool, int>? AnswerReceived;
    /// <summary>La page passe à la question suivante (transition courte).</summary>
    public event Action? TransitionReceived;
    /// <summary>Une page d'exercice / étape s'ouvre : matière, ce qu'on va voir (vide si rien), et si la page l'annonce.</summary>
    public event Action<string, string, bool>? StageReceived;
    /// <summary>L'exercice ou le parcours est terminé côté page (avant même l'envoi du résultat).</summary>
    public event Action? SessionEndReceived;
    /// <summary>« Retour à Claude » cliqué (bouton de la page de résultats ou du bandeau).</summary>
    public event Action? BackToClaudeRequested;
    /// <summary>La page dit ce qu'elle est : tâche simple ou tâche complexe sur documents (événement « workspace »), avec l'adresse
    /// du document qui l'a dit (<c>WebMessageReceived.Source</c> : une ancienne page qui se ferme ne parle pas pour la nouvelle).</summary>
    public event Action<WorkspaceKind, string?>? WorkspaceReceived;
    /// <summary>Un nouveau document naît dans la fenêtre principale (ContentLoading, avant tout script de la page). Levé SANS
    /// différé : il passe toujours avant les messages de la nouvelle page (bug du 15/11 : la remise à zéro différée arrivait après).</summary>
    public event Action<string?>? DocumentStarted;
    /// <summary>Même document, autre adresse (ancre, history.pushState).</summary>
    public event Action<string?>? SameDocumentNavigated;
    /// <summary>La page de travail a changé quelque chose que la page des documents doit suivre (JSON déjà borné).</summary>
    public event Action<string>? DualSyncReceived;
    /// <summary>« Tout regrouper sur un écran » cliqué dans la page de travail.</summary>
    public event Action? DualMergeRequested;
    /// <summary>Bouton natif « 2 écrans » / « 1 écran » du bandeau (fenêtre hors verrou).</summary>
    public event Action? DualToggleRequested;
    /// <summary>Message du script « Ajouter Nemo à ChatGPT » (JSON brut, lu par ChatGptConnector.ParseReport).</summary>
    public event Action<string>? GptSetupReported;

    private static Border MakePill(TextBlock text, Color fill, bool mono)
    {
        text.Foreground = Charte.FixedInkBrush;
        text.FontFamily = mono ? Charte.Mono : Charte.Body;
        text.FontSize = 14;
        text.FontWeight = mono ? FontWeights.Normal : FontWeights.Bold;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        return new Border
        {
            Background = Charte.B(fill), BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(Charte.Stroke),
            CornerRadius = new CornerRadius(Charte.Radius), Padding = new Thickness(12, 3, 12, 4), Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420, Child = text, Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1)
        };
    }

    private static void Bump(Border pill)
    {
        if (!Motion.Enabled || pill.RenderTransform is not ScaleTransform s) return;
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(360) };
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1.18, KeyTime.FromPercent(0.4), new QuadraticEase()));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), new QuadraticEase()));
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    /// <summary>Bandeau : bref voile neutre derrière le contenu (bonne réponse, fin). Jamais pour une erreur, et rien du tout avec « Réduire les animations ».</summary>
    private void Flash(Color color)
    {
        if (!Motion.Enabled) return;
        _flash.Background = Charte.B(color);
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(750) };
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.55, KeyTime.FromPercent(0)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        _flash.BeginAnimation(OpacityProperty, a);
    }

    /// <summary>Le logo et le bandeau réagissent à la page (réponse, transition, matière, fin) — voir WebShim.</summary>
    public void OnAnswer(bool correct, int streak)
    {
        if (_pageGameBar) return; // la page a son propre bandeau de jeu (série, score, effets) : pas de doublon natif
        // Une erreur ne se signale que dans la carte de la page : ni voile rouge, ni logo qui secoue, ni compteur d'erreurs ici.
        if (correct)
        {
            _correct++;
            _logo.React(LogoReaction.Correct);
            Flash(Charte.Vert);
        }
        // Le logo reste intact : le combo est dans sa pastille « Combo ×n » (revue du tour 2).
        _scoreText.Text = $"✓ {_correct} juste{(_correct > 1 ? "s" : "")}";
        AutomationProperties.SetName(_scoreText, $"{_correct} bonne{(_correct > 1 ? "s" : "")} réponse{(_correct > 1 ? "s" : "")}");
        _scorePill.Visibility = _correct > 0 ? Visibility.Visible : Visibility.Collapsed;
        // « Série » = le jeu de questions ; les bonnes réponses d'affilée s'appellent « combo », comme dans le bandeau du lecteur web.
        _streakText.Text = $"Combo ×{streak}";
        AutomationProperties.SetName(_streakText, $"Combo : {streak} bonnes réponses d'affilée");
        _streakPill.Visibility = streak >= 3 ? Visibility.Visible : Visibility.Collapsed;
        _lastStreak = streak;
        if (streak >= 3) Bump(_streakPill);
        if (_barMode != LockBarMode.Full) RefreshDecor();
    }

    public void OnTransition() => _logo.React(LogoReaction.Hop);

    /// <summary>
    /// Vrai quand la page affichée est un exercice nemo : elle porte son propre bandeau de jeu (logo, matière, série,
    /// niveau, score, effets — src/templates/play.js de nemo-https). Le bandeau natif se réduit alors à ce que la page
    /// ne sait pas (compte à rebours, avis, boutons du verrou) ; l'écran secondaire, lui, garde son grand logo vivant.
    /// </summary>
    private bool _pageGameBar;
    private void SetPageGameBar(bool on)
    {
        _pageGameBar = on;
        var v = on ? Visibility.Collapsed : Visibility.Visible;
        _logo.Visibility = v;
        _title.Visibility = v;
        if (on)
        {
            _stagePill.Visibility = Visibility.Collapsed;
            _scorePill.Visibility = Visibility.Collapsed;
            _streakPill.Visibility = Visibility.Collapsed;
        }
        if (_barMode != LockBarMode.Full) RefreshDecor();
    }

    /// <param name="gameBar">La page a son propre bandeau de jeu (exercice) ; faux pour une fiche imprimable, qui n'en a pas :
    /// le bandeau natif garde alors son logo et affiche la matière.</param>
    public void OnStage(string subject, string spec, bool announce, bool gameBar)
    {
        SetPageGameBar(gameBar);
        if (gameBar) return;
        var label = string.IsNullOrWhiteSpace(spec) ? subject : $"{subject} · {spec}";
        _stageText.Text = label;
        AutomationProperties.SetName(_stageText, "Matière en cours : " + label);
        _stagePill.Visibility = string.IsNullOrWhiteSpace(label) ? Visibility.Collapsed : Visibility.Visible;
        // La matière dit déjà où on en est : le titre générique (« Session de révision ») laisse la place au score et à la série.
        _title.Visibility = string.IsNullOrWhiteSpace(label) ? Visibility.Visible : Visibility.Collapsed;
        _logo.React(LogoReaction.Hop);
        if (announce) Bump(_stagePill);
        if (_barMode != LockBarMode.Full) RefreshDecor();
    }

    public void OnSessionEnd()
    {
        if (_pageGameBar) return;
        _logo.React(LogoReaction.Done);
        Flash(Charte.Jaune);
    }

    /// <summary>L'adresse actuellement affichée (null avant l'initialisation) — sert à retenir la conversation Claude.</summary>
    public string? CurrentUrl => _web.CoreWebView2?.Source;

    /// <summary>Recharge la page après une coupure : repart de zéro sur le compteur d'essais internes.</summary>
    public void Retry()
    {
        if (_closed || _web.CoreWebView2 is null) return;
        _navigationRetry?.Stop();
        _loadFailures = 0;
        _web.Reload();
    }

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public async Task InitializeAsync(string allowedHost)
    {
        _allowedHost = allowedHost;
        Directory.CreateDirectory(AppPaths.WebViewData);
        var env = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewData);
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        // Zoom permis même verrouillé (WCAG 1.4.4) : Ctrl + molette, et Ctrl + / − / 0 gérés par l'app (WebZoom) ; les autres touches
        // du navigateur restent coupées. 100 % au départ : la page applique déjà la taille de texte du profil.
        core.Settings.IsZoomControlEnabled = true;
        if (_locked) core.Settings.AreBrowserAcceleratorKeysEnabled = false; // pas de Ctrl+N, F12, Ctrl+P...
        WebZoom.Attach(_web, () => 1.0);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(WebShim.Script);
        if (_lockEndsAt is not null) await ApplyLockEndAsync(); // SetLockEnd appelé avant que WebView2 soit prêt

        core.WebMessageReceived += OnWebMessage;
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true; // jamais de nouvelle fenêtre libre, même pendant un verrou
            TryOpenExerciseLink(e.Uri);
        };
        core.NavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) &&
                !string.Equals(target.Host, _allowedHost, StringComparison.OrdinalIgnoreCase) && TryOpenExerciseLink(e.Uri))
            {
                e.Cancel = true; // la construction basculera dans CETTE fenêtre, avec le bon hôte autorisé
                return;
            }
            // La fenêtre n'affiche QU'UN SEUL hôte à la fois (nemo, ou claude.ai pendant la construction) : un lien
            // externe (ou une redirection) en ferait sinon un navigateur ordinaire. Pendant une génération ChatGPT,
            // seuls les domaines d'authentification connus sont aussi autorisés pour que la connexion puisse revenir au site.
            if (RestrictNavigation && Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme != "about" &&
                !string.Equals(uri.Host, _allowedHost, StringComparison.OrdinalIgnoreCase) &&
                !(uri.Scheme == Uri.UriSchemeHttps && string.Equals(_allowedHost, Assistant.Host, StringComparison.OrdinalIgnoreCase) && Assistant.IsAuthenticationHost(uri.Host)))
            {
                Log.Warn($"Navigation bloquée vers {uri.Host}");
                e.Cancel = true;
                return;
            }
            // Chaque nouvelle page redit si elle a son bandeau de jeu (événement « stage ») : d'ici là, bandeau natif complet.
            if (_pageGameBar) Dispatcher.BeginInvoke(() => SetPageGameBar(false));
            if (_pageShowsLock) Dispatcher.BeginInvoke(() => SetPageShowsLock(false));
        };
        // Et redit si elle est une tâche complexe (événement « workspace ») : d'ici là, page ordinaire. Remise à zéro à la NAISSANCE du
        // document (une navigation commencée peut encore être annulée : la page affichée resterait alors un problème), sur le fil des
        // fenêtres, sans différé : WebView2 lève ContentLoading avant d'exécuter le moindre script de la nouvelle page.
        core.ContentLoading += (_, _) => { if (!_closed) DocumentStarted?.Invoke(core.Source); };
        core.SourceChanged += (_, e) => { if (!_closed && !e.IsNewDocument) SameDocumentNavigated?.Invoke(core.Source); };
        core.NavigationCompleted += OnNavigationCompleted;
        core.ProcessFailed += (_, e) =>
        {
            Log.Warn($"Processus WebView2 en échec : {e.ProcessFailedKind}");
            Dispatcher.BeginInvoke(Retry);
        };
    }

    /// <summary>Change l'hôte autorisé (bascule entre la phase Claude et la phase exercice, par ex.) : à appeler
    /// AVANT <see cref="Navigate"/> vers ce nouvel hôte.</summary>
    public void SetAllowedHost(string host) => _allowedHost = host;

    private bool TryOpenExerciseLink(string url)
    {
        if (_closed || !ExerciseLink.IsTrusted(url, ExerciseServerUrl)) return false;
        // Pendant la génération, le lien choisit son résultat. Après, il ouvre une révision libre.
        // Un verrou en cours ne peut jamais devenir une nouvelle fenêtre libre par ce chemin.
        var open = ExerciseLinkRequested ?? (!_locked || AllowClose ? ExerciseOpenRequested : null);
        if (open is null) return false;
        Dispatcher.BeginInvoke(() => { if (!_closed) open(url); });
        return true;
    }

    /// <summary>La publication détectée sur le serveur et le bouton de l'assistant aboutissent au même parcours.
    /// Une fois un lien choisi, l'autre attente est annulée : elle ne doit pas remplacer la session après coup.</summary>
    public async Task<string?> WaitForExerciseAsync(string? serverUrl, DateTimeOffset since, Action<string?> onStatus,
        Func<DateTimeOffset, Action<string?>, CancellationToken, Task<string?>> poll, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var clicked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Open(string url) => clicked.TrySetResult(url);
        ExerciseServerUrl = serverUrl ?? ExerciseServerUrl;
        ExerciseLinkRequested += Open;
        using var cancellation = ct.Register(() => clicked.TrySetCanceled(ct));
        Task<string?>? polling = null;
        try
        {
            polling = poll(since, onStatus, pending.Token);
            var completed = await Task.WhenAny((Task)polling, clicked.Task);
            var url = completed == polling ? await polling : await clicked.Task;
            if (url is not null) HideGenerationWaiting(); // génération réussie
            return url;
        }
        finally
        {
            ExerciseLinkRequested -= Open;
            pending.Cancel();
            if (polling is not null)
            {
                try { await polling; }
                catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
                catch (Exception ex) when (clicked.Task.IsCompletedSuccessfully)
                {
                    Log.Warn("Vérification interrompue après le bouton d'ouverture : " + ex.Message);
                }
            }
        }
    }

    /// <summary>Fenêtre ordinaire centrée : ramenée entière dans la zone utile de son écran (voir <see cref="ScreenLayout.FitInside"/>).</summary>
    private void FitIntoWorkArea()
    {
        if (_locked || WindowStartupLocation != WindowStartupLocation.CenterScreen || WindowState != WindowState.Normal) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !NativeMethods.GetWindowRect(handle, out var r)) return;
        var work = Forms.Screen.FromHandle(handle).WorkingArea;
        var current = new NemoPc.Core.Ai.PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        var fitted = ScreenLayout.FitInside(current, new NemoPc.Core.Ai.PixelRect(work.X, work.Y, work.Width, work.Height));
        if (fitted == current) return;
        NativeMethods.SetWindowPos(handle, IntPtr.Zero, fitted.X, fitted.Y, fitted.Width, fitted.Height, NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        Log.Info($"Fenêtre « {Title} » ramenée dans l'écran : {current.Width}×{current.Height} en ({current.X},{current.Y}) -> {fitted.Width}×{fitted.Height} en ({fitted.X},{fitted.Y}).");
    }

    public void PlaceOn(Forms.Screen screen)
    {
        _screen = screen;
        ApplyBounds();
    }

    /// <summary>Recouvre exactement l'écran (barre des tâches comprise), au pixel près.</summary>
    public void ApplyBounds()
    {
        if (_screen is null || !IsVisible) return; // masquée (pause) : un recalage ne doit jamais la réafficher
        ScreenFit.Apply(Handle, _screen.DeviceName);
    }
    // Fenêtre passée sur un écran à autre échelle (125 % / 150 %…) : Windows la redimensionne APRÈS notre SetWindowPos
    // (WM_DPICHANGED) ; sans ce rappel elle dépassait de l'écran — bas de page invisible et défilement hors d'atteinte.
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(ApplyBounds);
    }

    public void Navigate(string url)
    {
        _navigationRetry?.Stop();
        _loadFailures = 0;
        if (NemoPc.Core.Ai.WaitingGate.IsExercisePage(url)) HideGenerationWaiting();
        if (!_signedIn && ExerciseSignInToken is { } token)
        {
            var signed = ExerciseSignIn.WithKey(url, ExerciseServerUrl, token);
            if (!ReferenceEquals(signed, url)) _signedIn = true;
            url = signed;
        }
        _web.CoreWebView2.Navigate(url);
    }

    public void SetCountdown(TimeSpan remaining, DateTimeOffset endsAt)
    {
        _countdown.Text = LockBarPolicy.CountdownText(remaining, endsAt);
        // Lu à la demande avec sa valeur (le nom seul « Temps restant » cachait l'heure) ; annoncé seulement aux paliers 10 / 5 / 1 min.
        AutomationProperties.SetName(_countdown, "Temps restant du verrou : " + _countdown.Text);
        if (_lastRemaining is { } previous && LockBarPolicy.CountdownAnnouncement(previous, remaining) is { } said && _countdownPill.IsVisible) Say(said);
        _lastRemaining = remaining;
    }

    private TimeSpan? _lastRemaining;
    // Région « live » discrète (1 px, transparente : présente dans l'arbre d'automatisation, invisible) pour les annonces ponctuelles.
    private readonly TextBlock _spoken = new() { Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false, Focusable = false };

    private void Say(string text)
    {
        _spoken.Text = text;
        AutomationProperties.SetName(_spoken, text);
        (UIElementAutomationPeer.FromElement(_spoken) ?? UIElementAutomationPeer.CreatePeerForElement(_spoken))?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// <param name="restartLabel">Texte du bouton restart, ou null pour le cacher (« Nouvelle série » pendant la
    /// construction/un arrêt anticipé, « Réitérer » après une session finie).</param>
    /// <param name="offerFinish">Affiche « Terminer la révision » — uniquement après une vraie fin de session.</param>
    /// <param name="finishLabel">Texte du bouton principal (« Terminer la révision » par défaut, « Retour à Claude » sur la
    /// page de résultats).</param>
    public void ShowNotice(string text, string? restartLabel, bool offerFinish, string? finishLabel = null)
    {
        _waitingText.Text = text;
        _notice.Text = text;
        _noticeHost.ToolTip = string.IsNullOrWhiteSpace(text) ? null : text;
        _noticeHost.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        // Lecteur d'écran : l'avis (série finie, PC libéré…) est annoncé quand il change (région « live » polie).
        if (!string.IsNullOrWhiteSpace(text)) UIElementAutomationPeer.CreatePeerForElement(_notice)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        _restart.Content = restartLabel ?? "Nouvelle série";
        _restart.Visibility = restartLabel is null ? Visibility.Collapsed : Visibility.Visible;
        _finish.Content = finishLabel ?? "Terminer la révision";
        _finish.Visibility = offerFinish ? Visibility.Visible : Visibility.Collapsed;
        RefreshBarMode(); // un avis à lire ramène toujours la barre complète
    }

    // Barre native pendant un verrou : complète, compacte (pause seule, en petit) ou masquée — voir LockBarPolicy.Mode.
    private LockBarMode _barMode = LockBarMode.Full;
    private int _lastStreak;
    /// <summary>Hauteur actuelle de la barre native (journal et tests visuels).</summary>
    public LockBarMode BarMode => _barMode;
    private void RefreshBarMode()
    {
        if (!_locked) return; // fenêtres ordinaires : barre gérée par ShowBar, inchangée
        var notice = _noticeHost.Visibility == Visibility.Visible || _finish.Visibility == Visibility.Visible || _restart.Visibility == Visibility.Visible;
        var mode = LockBarPolicy.Mode(_locked, AllowClose, _pageShowsLock, notice, _pause.Visibility == Visibility.Visible);
        if (mode == _barMode) return;
        _barMode = mode;
        Log.Info($"Barre du verrou : {mode switch { LockBarMode.Hidden => "masquée (la page montre le temps et la sortie)", LockBarMode.Compact => "compacte (pause seule)", _ => "complète" }}.");
        _barFrame.Visibility = mode == LockBarMode.Hidden ? Visibility.Collapsed : Visibility.Visible;
        var compact = mode == LockBarMode.Compact;
        _barPanel.Margin = compact ? new Thickness(8, 2, 8, 2) : _pageShowsLock ? new Thickness(12, 4, 12, 4) : new Thickness(12, 8, 12, 8);
        _pause.Padding = compact ? new Thickness(12, 4, 12, 5) : new Thickness(14, 4, 14, 5);
        _pause.FontSize = compact ? 13 : 14; // compacte : texte plus petit, mais le bouton garde ses 32 px de haut (MinHeight)
        RefreshDecor();
    }

    /// <summary>Logo, titre, matière, série, score : seulement en barre complète, et si la page n'a pas son propre bandeau de jeu.</summary>
    private void RefreshDecor()
    {
        var shown = _barMode == LockBarMode.Full && !_pageGameBar;
        _logo.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        var stage = shown && !string.IsNullOrWhiteSpace(_stageText.Text);
        _stagePill.Visibility = stage ? Visibility.Visible : Visibility.Collapsed;
        _title.Visibility = shown && !stage ? Visibility.Visible : Visibility.Collapsed;
        _scorePill.Visibility = shown && _correct > 0 ? Visibility.Visible : Visibility.Collapsed;
        _streakPill.Visibility = shown && _lastStreak >= 3 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Session menée au bout : le PC est LIBÉRÉ mais la page de résultats RESTE affichée (avant, la fenêtre se fermait
    /// aussitôt et Claude s'ouvrait par-dessus : le bilan n'était jamais lu). Fenêtre ordinaire (bordure, barre des
    /// tâches, plus au premier plan forcé), bandeau visible avec « Retour à Claude ».
    /// </summary>
    public void EnterResultsMode(string text)
    {
        HideGenerationWaiting();
        AllowClose = true;
        _home.Visibility = Visibility.Visible;
        Topmost = false;
        ShowInTaskbar = true;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.CanResize;
        WindowState = WindowState.Maximized;
        Title = "Nemo — résultats";
        RefreshCountdown();
        RefreshPause();
        RefreshBarMode();
        _barFrame.Visibility = Visibility.Visible;
        ShowNotice(text, null, offerFinish: true, finishLabel: $"Retour à {Assistant.Label}");
    }

    /// <summary>Fenêtre libre (« Réviser maintenant ») : le bandeau s'affiche aussi — logo vivant, matière, série, score,
    /// avis de construction et « Retour à Claude » à la fin — sans le compte à rebours d'un verrou.</summary>
    /// <summary>
    /// Premier plan ET clavier dans la page de la question (pas seulement la fenêtre WPF) : après que la 2e fenêtre a pris le clavier, ou
    /// après une étape choisie sur le 2e écran, les touches de l'élève (réponses, A–D, Alt+K) doivent aller à la page.
    /// </summary>
    public void FocusPage()
    {
        if (_closed) return;
        Activate();
        NativeMethods.ForceForeground(Handle);
        _web.Focus();
    }

    public void ShowBar()
    {
        RefreshCountdown();
        RefreshPause();
        _barFrame.Visibility = Visibility.Visible;
    }

    /// <summary>Compte à rebours natif : sous verrou, et seulement si la page n'affiche pas déjà le temps restant (voir <see cref="LockBarPolicy"/>).</summary>
    private void RefreshCountdown() =>
        _countdownPill.Visibility = LockBarPolicy.ShowCountdown(_locked && !AllowClose, _pageShowsLock) ? Visibility.Visible : Visibility.Collapsed;

    private void RefreshPause()
    {
        _pause.Visibility = LockBarPolicy.ShowPause(_locked, AllowClose, _pauseWired) ? Visibility.Visible : Visibility.Collapsed;
        RefreshBarMode();
    }

    /// <summary>La pause est demandée (bouton de la barre).</summary>
    public event Action? PauseRequested;

    /// <summary>Active le bouton de pause de la barre (verrou seulement) avec son libellé.</summary>
    public void EnablePause(string label)
    {
        _pauseWired = true;
        SetPauseLabel(label, true);
        RefreshPause();
    }

    public void SetPauseLabel(string label, bool enabled = true)
    {
        _pause.Content = label;
        AutomationProperties.SetName(_pause, label);
        _pause.IsEnabled = enabled;
    }

    /// <summary>La page (lecteur de séance) dit qu'elle affiche elle-même le temps restant et le verrou : la pastille native s'efface
    /// et la barre se resserre. Remis à faux à chaque nouvelle navigation, la page le redit en se chargeant.</summary>
    public void SetPageShowsLock(bool on)
    {
        if (_pageShowsLock == on) return;
        _pageShowsLock = on;
        _barPanel.Margin = on ? new Thickness(12, 4, 12, 4) : new Thickness(12, 8, 12, 8);
        RefreshCountdown();
        RefreshBarMode();
    }

    /// <summary>Une nouvelle révision après le débrief repart avec son propre bandeau et son propre score.</summary>
    public void PrepareExercise(string url)
    {
        HideGenerationWaiting();
        _correct = 0;
        _scoreText.Text = _streakText.Text = _stageText.Text = "";
        _stagePill.Visibility = _scorePill.Visibility = _streakPill.Visibility = Visibility.Collapsed;
        _logo.SetStreak(0);
        SetPageGameBar(false);
        Title = "Nemo — révision";
        _title.Text = "Nemo — révision";
        ShowBar();
        ShowNotice("", null, false);
        RestrictNavigation = true;
        SetAllowedHost(new Uri(url).Host);
        Navigate(url);
    }

    private GenerationView? _generation;

    /// <summary>L'élève a choisi un autre fournisseur sur l'écran d'attente (identifiant de <see cref="AiProviders"/>, natif ou site) : l'appelant arrête la construction et relance avec lui.</summary>
    public event Action<string>? ProviderSwitchRequested;

    /// <summary>L'élève a cliqué « Connecter un autre compte » dans le choix du fournisseur (hors verrou).</summary>
    public event Action? ConnectAccountRequested;

    /// <summary>Le texte que le modèle écrit en direct, montré derrière l'écran d'attente (construction native seulement).</summary>
    public void PreviewGeneration(int ticket, string text)
    {
        if (!_waitingGate.Accepts(ticket)) return; // génération réussie, abandonnée ou remplacée : rien ne rouvre l'écran
        RevealWaiting();
        _generation?.SetPreview(text);
    }

    private readonly NemoPc.Core.Ai.WaitingGate _waitingGate = new();

    /// <summary>Une génération commence sans rien montrer encore : l'écran d'attente apparaîtra à sa première ligne (<see cref="PreviewGeneration"/>).</summary>
    public int ExpectGeneration() => _waitingGate.Begin();

    private Func<(string? Id, string Label)>? _generationSource;

    /// <summary>Aperçu et tests : les lignes du choix de fournisseur, à la place de celles des vrais comptes.</summary>
    internal Func<IReadOnlyList<ProviderOption>>? GenerationOptionsOverride { get; set; }

    /// <summary>Déplie le choix de fournisseur (aperçu).</summary>
    internal void OpenGenerationChoice() => _generation?.OpenChoice();

    /// <summary>Qui construit en ce moment (identifiant du fournisseur, nom court) : marque la ligne en cours et nomme le fournisseur dans l'état. Sans appel : le site de l'assistant.</summary>
    public void SetGenerationSource(Func<(string? Id, string Label)> source)
    {
        _generationSource = source;
        _generation?.EndSwitch();
    }

    public int ShowGenerationWaiting()
    {
        var ticket = _waitingGate.Begin();
        RevealWaiting();
        return ticket;
    }

    private void RevealWaiting()
    {
        if (_generation is null)
        {
            // Pas de conversation à « voir » pendant une construction native : un seul bouton propose un autre fournisseur (ou un site).
            // Sous verrou : pas de ChatGPT (site) ni de connexion de compte, le navigateur y est bloqué.
            _generation = new GenerationView(() => _generationSource?.Invoke() ?? (null, Assistant.Label),
                () => GenerationOptionsOverride?.Invoke() ?? AiRuntime.ProviderOptions(_generationSource?.Invoke().Id, chatGptSite: !_locked), canConnectAccount: !_locked);
            _generation.ProviderChosen += (option, always) =>
            {
                if (always) AiRuntime.Update(p => ProviderChoices.Remember(p, option.Id));
                ProviderSwitchRequested?.Invoke(option.Id);
            };
            _generation.ConnectAccountRequested += () => ConnectAccountRequested?.Invoke();
            _waiting.Child = _generation;
        }
        _waiting.Visibility = Visibility.Visible;
        _web.Visibility = Visibility.Hidden; // le WebView natif ne doit pas recouvrir l'écran WPF d'attente
    }
    /// <summary>
    /// Ferme l'écran d'attente pour de bon. La réussite passe par ici d'elle-même : lien obtenu (<see cref="WaitForExerciseAsync"/>), page de séance
    /// affichée (<see cref="Navigate"/>), fin du verrou (<see cref="EnterResultsMode"/>).
    /// </summary>
    public void HideGenerationWaiting()
    {
        _waitingGate.Close();
        _waiting.Visibility = Visibility.Collapsed;
        _web.Visibility = Visibility.Visible;
    }

    /// <summary>Bascule CETTE fenêtre sur la conversation de l'assistant, avec l'accès à l'accueil Nemo.</summary>
    public void GoToClaude(string url)
    {
        RestrictNavigation = false; // connexion/SSO éventuels, comme la fenêtre Claude d'après session
        HideGenerationWaiting();
        SetAllowedHost(Assistant.Host);
        _title.Text = Assistant.Label;
        SetPageGameBar(false);
        _stagePill.Visibility = _streakPill.Visibility = _scorePill.Visibility = Visibility.Collapsed;
        ShowBar();
        ShowNotice("", null, false);
        Title = $"Nemo — {Assistant.Label}";
        Navigate(url);
    }

    // Double écran : dit à la page comment se ranger. « all » = tout dans la page (un écran, ou regroupé), « work » = les
    // documents sont sur l'autre écran. `available` : un autre écran existe (la page propose alors « Séparer » / « Regrouper »).
    private string _dualRole = "all";
    private bool _dualAvailable;
    /// <summary>Rôle donné en dernier à la page (« work » ou « all ») : c'est ce qu'elle montre.</summary>
    public string DualRole => _dualRole;
    public void SetDual(string role, bool available)
    {
        if (_dualRole == role && _dualAvailable == available && _dualInitScript is not null) return; // rien de neuf : pas de script en plus
        _dualRole = role;
        _dualAvailable = available;
        ApplyDual();
    }
    private string? _dualInitScript;

    /// <summary>Bouton « 2 écrans » / « 1 écran » du bandeau : hors verrou seulement (pendant un verrou, la page a ses propres boutons).</summary>
    public void SetDualToggle(bool visible, bool split)
    {
        _dualToggle.Visibility = visible && !_locked ? Visibility.Visible : Visibility.Collapsed;
        _dualToggle.Content = split ? "1 écran" : "2 écrans";
        _dualToggle.ToolTip = split ? "Tout remettre sur cet écran" : "Question sur cet écran, suivi et outils (brouillon, calculatrice) sur l'autre";
    }

    // Contrat de verrou du lecteur de séance (PageLockContract) : heure de fin envoyée à chaque page.
    private DateTimeOffset? _lockEndsAt;
    private DateTimeOffset? _lockReleaseAt;
    private PageLockContract.Refusal? _lockRefused;
    private string? _lockInitScript;
    /// <summary>Donne à la page l'heure de fin du verrou (null : contrat retiré, p. ex. à la libération) et, une fois la fin confirmée par
    /// le serveur, l'heure de sortie (<paramref name="releaseAt"/>, délai de 5 min compris).</summary>
    private bool _lockApplied;
    public void SetLockEnd(DateTimeOffset? endsAt, DateTimeOffset? releaseAt = null, PageLockContract.Refusal? refused = null)
    {
        var effective = endsAt is null || releaseAt is not null ? null : refused; // une fin confirmée l'emporte sur un refus
        if (_lockApplied && _lockEndsAt == endsAt && _lockReleaseAt == releaseAt && _lockRefused == effective) return;
        _lockEndsAt = endsAt;
        _lockReleaseAt = endsAt is null ? null : releaseAt;
        _lockRefused = effective;
        _ = ApplyLockEndAsync();
    }
    private async Task ApplyLockEndAsync()
    {
        if (_closed || _web.CoreWebView2 is null) return; // rappelé par InitializeAsync une fois WebView2 prêt
        _lockApplied = true;
        var core = _web.CoreWebView2;
        var endsAt = _lockEndsAt;
        var releaseAt = _lockReleaseAt;
        var refused = _lockRefused;
        _ = core.ExecuteScriptAsync(PageLockContract.UpdateScript(endsAt, releaseAt, refused));
        if (_lockInitScript is { } previous) { _lockInitScript = null; core.RemoveScriptToExecuteOnDocumentCreated(previous); }
        var id = await core.AddScriptToExecuteOnDocumentCreatedAsync(PageLockContract.InitScript(endsAt, releaseAt, refused));
        if (_closed) return;
        if (_lockEndsAt != endsAt || _lockReleaseAt != releaseAt || _lockRefused != refused) { core.RemoveScriptToExecuteOnDocumentCreated(id); return; } // un appel plus récent a pris la main
        _lockInitScript = id;
    }

    private void ApplyDual()
    {
        if (_closed || _web.CoreWebView2 is null) return;
        var role = _dualRole is "work" ? "work" : "all";
        var state = $"{{role:'{role}',available:{(_dualAvailable ? "true" : "false")},contract:{DualScreen.Contract}}}";
        // Les pages qui s'ouvrent ensuite naissent déjà rangées (pas de saut de mise en page) ; la page ouverte est prévenue tout de suite.
        var core = _web.CoreWebView2;
        var previous = _dualInitScript;
        Dispatcher.BeginInvoke(async () =>
        {
            if (_closed) return;
            if (previous is not null) core.RemoveScriptToExecuteOnDocumentCreated(previous);
            _dualInitScript = await core.AddScriptToExecuteOnDocumentCreatedAsync($"window.__nemoDualInit={state};");
        });
        _ = core.ExecuteScriptAsync($"window.nemoDual&&window.nemoDual.set&&window.nemoDual.set({state})");
    }
    /// <summary>Relaie à la page de travail un changement venu de la page des documents (déjà nettoyé).</summary>
    public void SendDualSync(string cleanJson)
    {
        if (_closed || _web.CoreWebView2 is null) return;
        _ = _web.CoreWebView2.ExecuteScriptAsync($"window.nemoDual&&window.nemoDual.receive&&window.nemoDual.receive({cleanJson})");
    }

    public Task<string> RunScriptAsync(string script) => _web.CoreWebView2.ExecuteScriptAsync(script);

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(e.TryGetWebMessageAsString());
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var type)) return;
            bool? completed = root.TryGetProperty("completed", out var c) && c.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False
                ? c.GetBoolean()
                : null;
            var exerciseId = root.TryGetProperty("exerciseId", out var ex) && ex.ValueKind == System.Text.Json.JsonValueKind.String
                && ex.GetString() is { Length: 16 } id && id.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f') ? id : null;
            switch (type.GetString())
            {
                case "resultPosted":
                    Log.Info($"Résultat posté par la page (completed={(completed?.ToString() ?? "null")}, exercice {exerciseId ?? "?"}).");
                    ResultPosted?.Invoke(new PageResult(completed, exerciseId));
                    break;
                case "localResult":
                    Log.Info($"Fin de session enregistrée localement par la page (completed={(completed?.ToString() ?? "null")}, exercice {exerciseId ?? "?"}) — confirmation du serveur attendue.");
                    LocalResult?.Invoke(new PageResult(completed, exerciseId));
                    break;
                case "exit":
                    if (root.TryGetProperty("label", out var label) && label.ValueKind == System.Text.Json.JsonValueKind.String
                        && label.GetString() is { Length: > 0 and <= 160 } text) ExitLabelReceived?.Invoke(text);
                    break;
                case "offlineReady":
                    var ready = root.TryGetProperty("ready", out var r) && r.ValueKind == System.Text.Json.JsonValueKind.True;
                    Log.Info(ready
                        ? "Parcours pré-chargé pour le hors ligne."
                        : "Pré-chargement du parcours INCOMPLET : une coupure réseau pourrait l'interrompre.");
                    OfflineReadyChanged?.Invoke(ready);
                    break;
                case "outbox":
                    if (root.TryGetProperty("pending", out var p) && p.TryGetInt32(out var pending)) PendingResultsChanged?.Invoke(pending);
                    break;
                case "answer":
                    var correct = root.TryGetProperty("correct", out var ok) && ok.ValueKind == System.Text.Json.JsonValueKind.True;
                    var streak = root.TryGetProperty("streak", out var st) && st.TryGetInt32(out var n) ? Math.Clamp(n, 0, 999) : 0;
                    OnAnswer(correct, streak);
                    AnswerReceived?.Invoke(correct, streak);
                    break;
                case "transition":
                    OnTransition();
                    TransitionReceived?.Invoke();
                    break;
                case "stage":
                    // Texte de la page (donc d'un exercice) : borné, jamais interprété — affiché tel quel dans des TextBlock.
                    var subject = TextField(root, "subject");
                    var spec = TextField(root, "spec");
                    var announce = root.TryGetProperty("announce", out var an) && an.ValueKind == System.Text.Json.JsonValueKind.True;
                    var gameBar = root.TryGetProperty("gameBar", out var gb) && gb.ValueKind == System.Text.Json.JsonValueKind.True;
                    OnStage(subject, spec, announce, gameBar);
                    StageReceived?.Invoke(subject, spec, announce);
                    break;
                case "sessionEnd":
                    OnSessionEnd();
                    SessionEndReceived?.Invoke();
                    break;
                case "gptSetup":
                    GptSetupReported?.Invoke(root.GetRawText());
                    break;
                case "pageLock":
                    // La page a monté le bandeau de verrou du lecteur de séance : elle affiche le temps restant elle-même.
                    SetPageShowsLock(root.TryGetProperty("handled", out var handled) && handled.ValueKind == System.Text.Json.JsonValueKind.True);
                    break;
                case "workspace":
                    WorkspaceReceived?.Invoke(DualScreen.ParseKind(root), e.Source);
                    break;
                case "dualSync":
                    if (root.TryGetProperty("data", out var dualData) && DualScreen.SanitizeSync(dualData.GetRawText()) is { } cleanSync) DualSyncReceived?.Invoke(cleanSync);
                    break;
                case "dualMerge":
                    DualMergeRequested?.Invoke();
                    break;
                case "backToClaude":
                    Log.Info("« Retour à Claude » cliqué sur la page de résultats.");
                    BackToClaudeRequested?.Invoke();
                    break;
            }
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
        {
            Log.Warn("Message de la page illisible : " + ex.Message);
        }
    }

    private static string TextField(System.Text.Json.JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var v) || v.ValueKind != System.Text.Json.JsonValueKind.String) return "";
        var s = (v.GetString() ?? "").Trim();
        return s.Length > 80 ? s[..80] + "…" : s;
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_closed || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
        if (e.IsSuccess)
        {
            _navigationRetry?.Stop();
            _loadFailures = 0;
            ApplyDual();
            PageLoaded?.Invoke();
            return;
        }
        _loadFailures++;
        // L'adresse dans le journal : sans elle, impossible de savoir QUELLE étape a échoué (les coupures du 28/09
        // s'y lisaient « Chargement de la page échoué » sans autre indice).
        Log.Warn($"Chargement de la page échoué ({e.WebErrorStatus}) sur {NemoPc.Core.Startup.DiagnosticReport.Redact(_web.CoreWebView2?.Source)}, essai {_loadFailures}/3.");
        if (_loadFailures >= 3)
        {
            LoadFailed?.Invoke();
            return;
        }
        _navigationRetry?.Stop();
        var retry = _navigationRetry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        retry.Tick += (_, _) =>
        {
            retry.Stop();
            if (!_closed && _web.CoreWebView2 is not null) _web.Reload();
        };
        retry.Start();
    }

    /// <summary>F6 : de la page aux boutons de la barre (le premier visible et actif), et retour à la page. Les autres touches vont à la page.</summary>
    private void OnPaneKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F6 || Keyboard.Modifiers != ModifierKeys.None || _barFrame.Visibility != Visibility.Visible) return;
        if (_barFrame.IsKeyboardFocusWithin)
        {
            _web.Focus();
            e.Handled = true;
            return;
        }
        var first = _barPanel.Children.OfType<Button>().FirstOrDefault(b => b.IsVisible && b.IsEnabled);
        if (first is null) return;
        first.Focus();
        e.Handled = true;
    }

    /// <summary>Esc trois fois de suite : porte de sortie RÉSERVÉE au mode développement (--dev), jamais dans l'app livrée.</summary>
    public void EnableDevEscape(Action escape)
    {
        var presses = new List<DateTime>();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            var now = DateTime.UtcNow;
            presses.RemoveAll(t => now - t > TimeSpan.FromSeconds(2));
            presses.Add(now);
            if (presses.Count >= 3) escape();
        };
    }
}

/// <summary>Une fin annoncée par la page : <c>Completed</c> false = arrêt volontaire ; <c>ExerciseId</c> = l'exercice concerné (null : vieille page).</summary>
internal sealed record PageResult(bool? Completed, string? ExerciseId);
