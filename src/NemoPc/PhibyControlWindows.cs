using System.Runtime.InteropServices;
using NemoPc.Core.Ai;

namespace NemoPc;

/// <summary>
/// Les mains de Phiby : déplace la souris, clique, tape et fait des raccourcis avec SendInput, une action après l'autre, avec une courte pause entre chacune.
/// Garde-fous : la touche Échap arrête tout, un déplacement de la souris par l'élève arrête tout (il reprend la main), au plus 20 actions (voir <see cref="ControlPlan"/>),
/// jamais la touche Windows ni Alt+F4 (voir <see cref="KeyCombo"/>), et un seul enchaînement à la fois.
/// </summary>
internal sealed class WindowsInputControl : IPhibyControl
{
    private const int PauseMs = 140;
    /// <summary>Après une touche ou un texte, une pause plus longue : le temps de LIRE ce que Phiby vient de taper (voir ControlOverlay).</summary>
    private const int KeyShownMs = 520;
    private const int UserMovedPixels = 12;
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    /// <summary>Juste avant chaque action (l'action, son numéro à partir de 1, le total) : l'interface montre en direct ce que Phiby fait (touches, clics).</summary>
    public event Action<ControlAction, int, int>? ActionStarting;
    /// <summary>L'enchaînement est fini (terminé, arrêté ou refusé).</summary>
    public event Action? Finished;

    [DllImport("user32.dll")] private static extern uint SendInput(uint count, [In] Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int Dx, Dy; public uint Data, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyInput Key; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputUnion U; }

    private const uint TypeMouse = 0, TypeKeyboard = 1;
    private const uint MouseLeftDown = 0x0002, MouseLeftUp = 0x0004, MouseRightDown = 0x0008, MouseRightUp = 0x0010, MouseWheel = 0x0800;
    private const uint KeyUp = 0x0002, KeyUnicode = 0x0004, KeyExtended = 0x0001;
    private const int VkEscape = 0x1B;

    private static readonly Dictionary<string, ushort> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = 0x0D, ["tab"] = 0x09, ["escape"] = 0x1B, ["backspace"] = 0x08, ["delete"] = 0x2E, ["space"] = 0x20, ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22, ["insert"] = 0x2D, ["ctrl"] = 0x11, ["alt"] = 0x12, ["shift"] = 0x10,
        [","] = 0xBC, ["."] = 0xBE, [";"] = 0xBA, ["-"] = 0xBD, ["="] = 0xBB, ["/"] = 0xBF
    };

    public async Task<ControlOutcome> RunAsync(IReadOnlyList<ControlAction> actions, CancellationToken ct)
    {
        if (!await OneAtATime.WaitAsync(0, ct).ConfigureAwait(false)) return new ControlOutcome(false, "Un autre enchaînement est déjà en cours : attends qu'il finisse.", 0);
        try
        {
            var done = 0;
            Point? expected = null;
            foreach (var action in actions)
            {
                ct.ThrowIfCancellationRequested();
                if (action.Type != "key" && (GetAsyncKeyState(VkEscape) & 0x8000) != 0)
                    return new ControlOutcome(false, $"Arrêté : l'élève a appuyé sur Échap après {done} action(s). Ne continue pas : demande-lui ce qu'il veut.", done);
                if (expected is { } e && GetCursorPos(out var now) && (Math.Abs(now.X - e.X) > UserMovedPixels || Math.Abs(now.Y - e.Y) > UserMovedPixels))
                    return new ControlOutcome(false, $"Arrêté : l'élève a bougé la souris après {done} action(s) — il reprend la main. Ne continue pas.", done);
                ActionStarting?.Invoke(action, done + 1, actions.Count);
                Perform(action);
                done++;
                if (action.Type is "move" or "click" or "double_click" or "right_click") expected = new Point { X = action.X, Y = action.Y };
                else if (action.Type == "drag") expected = new Point { X = action.ToX, Y = action.ToY };
                await Task.Delay(action.Type == "wait" ? Math.Max(50, action.Ms) : action.Type is "key" or "type" ? KeyShownMs : PauseMs, ct).ConfigureAwait(false);
            }
            return new ControlOutcome(true, $"{done} action(s) exécutée(s). Regarde la capture jointe pour vérifier le résultat.", done);
        }
        finally
        {
            OneAtATime.Release();
            Finished?.Invoke();
        }
    }

    private static void Perform(ControlAction a)
    {
        switch (a.Type)
        {
            case "move": SetCursorPos(a.X, a.Y); break;
            case "click": SetCursorPos(a.X, a.Y); Mouse(MouseLeftDown); Mouse(MouseLeftUp); break;
            case "double_click": SetCursorPos(a.X, a.Y); for (var i = 0; i < 2; i++) { Mouse(MouseLeftDown); Mouse(MouseLeftUp); Thread.Sleep(60); } break;
            case "right_click": SetCursorPos(a.X, a.Y); Mouse(MouseRightDown); Mouse(MouseRightUp); break;
            case "drag":
                SetCursorPos(a.X, a.Y); Mouse(MouseLeftDown); Thread.Sleep(80);
                for (var i = 1; i <= 8; i++) { SetCursorPos(a.X + (a.ToX - a.X) * i / 8, a.Y + (a.ToY - a.Y) * i / 8); Thread.Sleep(25); }
                Mouse(MouseLeftUp); break;
            case "scroll": SetCursorPos(a.X, a.Y); Mouse(MouseWheel, (uint)(Math.Clamp(a.Amount, -20, 20) * 120)); break;
            case "type": TypeText(a.Text ?? ""); break;
            case "key": Press(a.Keys ?? ""); break;
        }
    }

    private static void Mouse(uint flags, uint data = 0)
    {
        var input = new Input { Type = TypeMouse, U = new InputUnion { Mouse = new MouseInput { Flags = flags, Data = data } } };
        SendInput(1, [input], Marshal.SizeOf<Input>());
    }

    private static void Key(ushort vk, bool up, bool extended = false)
    {
        var input = new Input { Type = TypeKeyboard, U = new InputUnion { Key = new KeyInput { Vk = vk, Flags = (up ? KeyUp : 0) | (extended ? KeyExtended : 0) } } };
        SendInput(1, [input], Marshal.SizeOf<Input>());
    }

    /// <summary>Tape le texte caractère par caractère (Unicode : accents et symboles passent), avec une petite cadence pour que l'application suive.</summary>
    private static void TypeText(string text)
    {
        foreach (var c in text)
        {
            if (c == '\r') continue;
            if (c == '\n') { Key(0x0D, false); Key(0x0D, true); Thread.Sleep(12); continue; }
            var down = new Input { Type = TypeKeyboard, U = new InputUnion { Key = new KeyInput { Scan = c, Flags = KeyUnicode } } };
            var up = new Input { Type = TypeKeyboard, U = new InputUnion { Key = new KeyInput { Scan = c, Flags = KeyUnicode | KeyUp } } };
            SendInput(2, [down, up], Marshal.SizeOf<Input>());
            Thread.Sleep(8);
        }
    }

    private static void Press(string keys)
    {
        if (KeyCombo.Parse(keys, out _) is not var (modifiers, key)) return;
        var vk = Keys.TryGetValue(key, out var named) ? named
            : key.Length == 1 && char.IsAsciiLetter(key[0]) ? (ushort)char.ToUpperInvariant(key[0])
            : key.Length == 1 && char.IsAsciiDigit(key[0]) ? (ushort)key[0]
            : key.StartsWith('f') && int.TryParse(key[1..], out var f) && f is >= 1 and <= 12 ? (ushort)(0x6F + f)
            : (ushort)0;
        if (vk == 0) return;
        var mods = modifiers.Select(m => Keys[m]).ToList();
        foreach (var m in mods) Key(m, false);
        var extended = key is "up" or "down" or "left" or "right" or "home" or "end" or "pageup" or "pagedown" or "insert" or "delete";
        Key(vk, false, extended);
        Key(vk, true, extended);
        foreach (var m in Enumerable.Reverse(mods)) Key(m, true);
    }
}
