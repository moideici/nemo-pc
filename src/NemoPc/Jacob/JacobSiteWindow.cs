using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using NemoPc.Core.Assistants;
using NemoPc.Core.Homework;
using NemoPc.Locking;

namespace NemoPc.Jacob;

/// <summary>
/// Les pages du site (Claude ou ChatGPT) où Jacob dépose ses demandes, connectées au compte de l'élève. Elles restent CACHÉES (hors de l'écran, comme les
/// générations en arrière-plan) : la réponse est lue dans la page et affichée dans Jacob. Une fenêtre ne se montre que si l'élève doit agir (autoriser un outil,
/// se connecter), si la réponse est illisible, ou s'il le demande. Le dépôt ne clique AUCUNE autorisation à sa place et ne passe pas la conversation en mode
/// automatique. Fenêtres exclues des captures d'écran. Deux pages séparées : la conversation, et le travail de fond (plan, relecture), pour que l'une
/// n'interrompe jamais l'autre.
/// </summary>
internal sealed class JacobSiteWindow : IJacobSiteWindow
{
    private const uint ExcludeFromCapture = 0x11;
    private const double Offscreen = -32000;
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    private sealed class Page(string lane) : ISiteStage
    {
        public readonly string Lane = lane;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public LockWindow? Window;
        public AssistantSite? Site;
        public volatile string? Key;
        public SitePageState Before = new(false, 0, 0, "", false, false, false);
        /// <summary>L'élève l'a ouverte lui-même : on ne la recache pas à sa place.</summary>
        public bool OpenedByStudent;
        public required JacobSiteWindow Owner;

        public void Reveal(SiteNeed why) => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            Owner.Show(this);
            Owner.NeedsStudent?.Invoke(why, (Site ?? Owner._site()).Label);
        });

        public void Conceal() => Application.Current.Dispatcher.BeginInvoke(() => { if (!OpenedByStudent) Owner.Hide(this); });
    }

    private readonly Func<AssistantSite> _site;
    private readonly Page _chat;
    private readonly Page _work;
    private Page _latest;

    public JacobSiteWindow(Func<AssistantSite> site)
    {
        _site = site;
        _chat = new Page("chat") { Owner = this };
        _work = new Page("travail") { Owner = this };
        _latest = _chat;
    }

    /// <summary>La fenêtre vient de se montrer parce que l'élève doit agir : (pourquoi, nom du site).</summary>
    public event Action<SiteNeed, string>? NeedsStudent;

    /// <summary>« plan:… » et « relecture:… » travaillent à part de la conversation.</summary>
    private Page PageFor(string key) => key.Contains(':') && (key.StartsWith("plan:", StringComparison.Ordinal) || key.StartsWith("relecture:", StringComparison.Ordinal)) ? _work : _chat;

    public bool HasConversation(string key)
    {
        var page = PageFor(key);
        return page.Window is not null && page.Key == key && page.Site == _site();
    }

    public Task DepositAsync(string key, string prompt, CancellationToken ct) =>
        Application.Current.Dispatcher.InvokeAsync(() => DepositOnUiAsync(PageFor(key), key, prompt, ct)).Task.Unwrap();

    private async Task DepositOnUiAsync(Page page, string key, string prompt, CancellationToken ct)
    {
        await page.Gate.WaitAsync(ct);
        try
        {
            var site = _site();
            if (page.Window is not null && page.Site != site) Close(page);
            var window = page.Window ?? await CreateAsync(page, site);
            if (page.Key != key)
            {
                var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnLoaded() => loaded.TrySetResult();
                window.PageLoaded += OnLoaded;
                try
                {
                    window.GoToClaude(site.NewChatUrl); // « Claude » dans le nom : va sur le site choisi (Claude ou ChatGPT), connexion comprise
                    await Task.WhenAny(loaded.Task, Task.Delay(LoadTimeout, ct));
                }
                finally
                {
                    window.PageLoaded -= OnLoaded;
                }
                ct.ThrowIfCancellationRequested();
                page.Key = key;
            }
            if (!ReferenceEquals(window, page.Window)) return;
            _latest = page;
            // Ce qui est déjà là AVANT la demande : la sonde ne lira que la suite.
            page.Before = await ProbeOnUiAsync(page, 0) is { } now ? now with { Reply = "" } : new SitePageState(false, 0, 0, "", false, false, false);
            await window.RunScriptAsync(ClaudeBuildPrompt.FillComposerScript(prompt, pick: null, autoAllow: false));
        }
        finally
        {
            page.Gate.Release();
        }
    }

    public Task<SiteAnswer> FollowAsync(string key, bool wantReply, CancellationToken ct)
    {
        var page = PageFor(key);
        var clock = Stopwatch.StartNew();
        var before = page.Before;
        return SiteFollower.RunAsync(
            token => Application.Current.Dispatcher.InvokeAsync(() => page.Key == key ? ProbeOnUiAsync(page, before.Assistants) : Task.FromResult<SitePageState?>(null)).Task.Unwrap(),
            before, wantReply, page, () => clock.Elapsed, (span, token) => Task.Delay(span, token), ct);
    }

    private static async Task<SitePageState?> ProbeOnUiAsync(Page page, int skip)
    {
        if (page.Window is not { } window) return null;
        try
        {
            return SitePageState.Parse(await window.RunScriptAsync(SiteProbe.Script(skip)));
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            return null; // page en cours de chargement, ou fenêtre en train de se fermer
        }
    }

    private async Task<LockWindow> CreateAsync(Page page, AssistantSite site)
    {
        var window = new LockWindow(locked: false, "Jacob · " + site.Label, assistant: site)
        {
            AllowClose = true,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = Offscreen,
            Top = Offscreen,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        window.SourceInitialized += (_, _) => SetWindowDisplayAffinity(new WindowInteropHelper(window).Handle, ExcludeFromCapture);
        window.HomeRequested += () => Hide(page);
        // La croix recache la page (la conversation continue) ; seule l'application la ferme vraiment.
        window.Closing += (_, e) =>
        {
            if (!ReferenceEquals(page.Window, window)) return;
            e.Cancel = true;
            Hide(page);
        };
        page.Window = window;
        page.Site = site;
        page.Key = null;
        window.Show(); // WebView2 ne démarre que dans une fenêtre affichée (ici hors de l'écran)
        try
        {
            await window.InitializeAsync(site.Host);
        }
        catch
        {
            Close(page);
            throw;
        }
        return window;
    }

    private void Show(Page page)
    {
        if (page.Window is not { } window) return;
        var area = SystemParameters.WorkArea;
        window.ShowInTaskbar = true;
        window.Width = Math.Min(1100, area.Width);
        window.Height = Math.Min(820, area.Height);
        window.Left = area.Left + Math.Max(0, (area.Width - window.Width) / 2);
        window.Top = area.Top + Math.Max(0, (area.Height - window.Height) / 2);
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        SetWindowDisplayAffinity(new WindowInteropHelper(window).Handle, ExcludeFromCapture);
        window.Activate();
    }

    private void Hide(Page page)
    {
        page.OpenedByStudent = false;
        if (page.Window is not { } window) return;
        if (window.WindowState != WindowState.Normal) window.WindowState = WindowState.Normal;
        window.Left = Offscreen;
        window.Top = Offscreen;
        window.ShowInTaskbar = false;
    }

    /// <summary>« Voir ChatGPT » : montre la page de la dernière demande, à la demande de l'élève.</summary>
    public void RevealForStudent()
    {
        var page = _latest.Window is not null ? _latest : _chat.Window is not null ? _chat : _work;
        if (page.Window is null) return;
        page.OpenedByStudent = true;
        Show(page);
    }

    /// <summary>Ferme les pages du site (verrou qui commence, retour à la voie native, Jacob désactivé, fermeture de l'app).</summary>
    public void Close()
    {
        Close(_chat);
        Close(_work);
    }

    private static void Close(Page page)
    {
        var window = page.Window;
        page.Window = null; // d'abord : la fermeture ci-dessous n'est alors plus retenue par Closing
        page.Site = null;
        page.Key = null;
        page.OpenedByStudent = false;
        if (window is null) return;
        window.AllowClose = true;
        try { window.Close(); }
        catch (InvalidOperationException) { }
    }
}
