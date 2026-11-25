using System.Runtime.InteropServices;
using System.Windows.Interop;
using NemoPc.Core.Ai;
using NemoPc.Core.Layout;

namespace NemoPc.Jacob;

/// <summary>
/// La RÉSERVATION du bord de l'écran (barre d'application Windows, <c>SHAppBarMessage</c>, comme la barre des tâches) : tant que Jacob est affiché, les fenêtres maximisées
/// de l'élève s'arrêtent à ses trois quarts (ou à l'autre moitié du 2e écran) et rien ne passe dessous. <c>ABM_NEW</c> à l'affichage, <c>ABM_QUERYPOS</c> puis <c>ABM_SETPOS</c> à chaque
/// placement, <c>ABM_REMOVE</c> au masquage (le bord est rendu). Les calculs de rectangle sont dans <see cref="PanelLayout"/> (testés) ; ici, seulement les appels Windows.
/// <para>NON VÉRIFIÉ en conditions réelles (aucune exécution possible dans l'environnement de développement) : à valider sur Windows 10 et 11, DPI mélangés. Un échec ne fait jamais perdre
/// la fenêtre : <see cref="Register"/> rend faux et Jacob s'affiche comme une fenêtre ordinaire collée au bord, sans réserver (la page le dit à l'élève).</para>
/// </summary>
internal sealed class AppBar : IDisposable
{
    private const uint AbmNew = 0, AbmRemove = 1, AbmQueryPos = 2, AbmSetPos = 3, AbmWindowPosChanged = 9;
    private const uint AbeRight = 2;
    private const int AbnPosChanged = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public NativeMethods.RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")]
    private static extern UIntPtr SHAppBarMessage(uint message, ref AppBarData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    private readonly uint _callback = RegisterWindowMessage("NemoJacobAppBar");
    private HwndSource? _source;
    private IntPtr _hwnd;

    public bool Registered { get; private set; }

    /// <summary>Windows a changé la place disponible (une autre barre, la barre des tâches déplacée, une résolution) : l'appelant replace Jacob.</summary>
    public event Action? PositionChanged;

    private AppBarData Data(PixelRect? rect = null) => new()
    {
        cbSize = (uint)Marshal.SizeOf<AppBarData>(),
        hWnd = _hwnd,
        uCallbackMessage = _callback,
        uEdge = AbeRight,
        rc = rect is { } r ? new NativeMethods.RECT { Left = r.X, Top = r.Y, Right = r.Right, Bottom = r.Bottom } : default
    };

    /// <summary>Enregistre la fenêtre comme barre d'application. Faux si Windows refuse (la fenêtre reste ordinaire).</summary>
    public bool Register(IntPtr hwnd)
    {
        if (Registered) return true;
        _hwnd = hwnd;
        try
        {
            var data = Data();
            if (SHAppBarMessage(AbmNew, ref data) == UIntPtr.Zero) return false;
            _source = HwndSource.FromHwnd(hwnd);
            _source?.AddHook(Hook);
            Registered = true;
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            Log.Warn("Jacob : barre d'application indisponible : " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Demande le bord (<c>QUERYPOS</c> : Windows le rétrécit pour éviter les autres barres), garde NOTRE largeur contre le bord rendu (<see cref="PanelLayout.SettleAppBar"/>),
    /// le réserve (<c>SETPOS</c>) et rend le rectangle à occuper, en pixels physiques. Sans enregistrement : le rectangle demandé, tel quel.
    /// </summary>
    public PixelRect Reserve(PixelRect desired)
    {
        if (!Registered) return desired;
        var data = Data(desired);
        SHAppBarMessage(AbmQueryPos, ref data);
        var queried = new PixelRect(data.rc.Left, data.rc.Top, data.rc.Right - data.rc.Left, data.rc.Bottom - data.rc.Top);
        var settled = PanelLayout.SettleAppBar(queried, desired.Width);
        data = Data(settled);
        SHAppBarMessage(AbmSetPos, ref data);
        return settled;
    }

    /// <summary>Rend le bord : les fenêtres maximisées reprennent toute la largeur.</summary>
    public void Release()
    {
        if (!Registered) return;
        try
        {
            var data = Data();
            SHAppBarMessage(AbmRemove, ref data);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            Log.Warn("Jacob : barre d'application non libérée : " + ex.Message);
        }
        _source?.RemoveHook(Hook);
        _source = null;
        Registered = false;
    }

    /// <summary>La fenêtre a été déplacée : Windows doit le savoir (<c>ABM_WINDOWPOSCHANGED</c>).</summary>
    public void WindowMoved()
    {
        if (!Registered) return;
        var data = Data();
        SHAppBarMessage(AbmWindowPosChanged, ref data);
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == _callback && wParam.ToInt32() == AbnPosChanged) PositionChanged?.Invoke();
        return IntPtr.Zero;
    }

    public void Dispose() => Release();
}
