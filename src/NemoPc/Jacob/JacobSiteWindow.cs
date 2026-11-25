using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using NemoPc.Core.Assistants;
using NemoPc.Core.Homework;
using NemoPc.Locking;

namespace NemoPc.Jacob;

/// <summary>
/// La fenêtre du site (Claude ou ChatGPT) où Jacob dépose ses demandes : la même que pour les séances (connectée au compte de l'élève), VISIBLE, jamais verrouillée.
/// Contrairement aux générations de séances, le dépôt ne clique AUCUNE autorisation à la place de l'élève et ne passe pas la conversation en mode automatique :
/// c'est lui qui dit oui aux outils du pont. La fenêtre est exclue des captures d'écran : quand le site demande à voir l'écran, il voit le devoir, pas lui-même.
/// </summary>
internal sealed class JacobSiteWindow : IJacobSiteWindow
{
    private const uint ExcludeFromCapture = 0x11;
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    private readonly Func<AssistantSite> _site;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LockWindow? _window;
    private AssistantSite? _windowSite;
    private volatile string? _key;

    public JacobSiteWindow(Func<AssistantSite> site) => _site = site;

    public bool HasConversation(string key) => _window is not null && _key == key && _windowSite == _site();

    public Task DepositAsync(string key, string prompt, CancellationToken ct) =>
        Application.Current.Dispatcher.InvokeAsync(() => DepositOnUiAsync(key, prompt, ct)).Task.Unwrap();

    private async Task DepositOnUiAsync(string key, string prompt, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var site = _site();
            if (_window is not null && _windowSite != site) Close();
            var window = _window ?? await CreateAsync(site);
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            if (_key != key)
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
                _key = key;
            }
            if (!ReferenceEquals(window, _window)) return; // fermée par l'élève pendant le chargement
            await window.RunScriptAsync(ClaudeBuildPrompt.FillComposerScript(prompt, pick: null, autoAllow: false));
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<LockWindow> CreateAsync(AssistantSite site)
    {
        var window = new LockWindow(locked: false, "Jacob · " + site.Label, assistant: site) { AllowClose = true };
        window.SourceInitialized += (_, _) => SetWindowDisplayAffinity(new WindowInteropHelper(window).Handle, ExcludeFromCapture);
        window.HomeRequested += window.Close;
        window.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_window, window)) return;
            _window = null;
            _windowSite = null;
            _key = null;
        };
        _window = window;
        _windowSite = site;
        _key = null;
        window.Show(); // WebView2 ne démarre que dans une fenêtre affichée
        try
        {
            await window.InitializeAsync(site.Host);
        }
        catch
        {
            Close();
            throw;
        }
        return window;
    }

    /// <summary>Ferme la fenêtre du site (verrou qui commence, Jacob désactivé, fermeture de l'app).</summary>
    public void Close()
    {
        var window = _window;
        _window = null;
        _windowSite = null;
        _key = null;
        if (window is null) return;
        window.AllowClose = true;
        try { window.Close(); }
        catch (InvalidOperationException) { }
    }
}
