using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Wallflow;

/// <summary>
/// Pause auto : app au premier plan en plein écran ou en fenêtre maximisée, session verrouillée,
/// PC sur batterie, ou économie d'énergie. Détection immédiate par hook WinEvent (changement de
/// premier plan) + SystemEvents (puissance, verrou de session), avec le timer 10 s en filet de
/// sécurité si un événement était raté. Émet ShouldPauseChanged uniquement quand l'état bascule
/// (le Poll est idempotent).
/// </summary>
public sealed class ActivityMonitor
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out WallpaperHost.RECT rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder buffer, int maxCount);

    [DllImport("powrprof.dll")]
    private static extern int PowerGetActiveOverlayScheme(out Guid activeOverlayScheme);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmod,
        WinEventDelegate proc, uint idProcess, uint idThread, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    // Layout Win32 complet requis pour que ShowCmd tombe au bon offset (cf. WallpaperHost.RECT).
    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int Length, Flags, ShowCmd;
        public POINT MinPosition, MaxPosition;
        public WallpaperHost.RECT NormalPosition;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT placement);

    private const int SW_SHOWMAXIMIZED = 3;

    private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    private const uint EventSystemForeground = 0x0003;
    private const uint WineventOutOfContext = 0x0000;

    /// <summary>GUID_BATTERY_SAVER_OVERLAY_SCHEME : « économiseur de batterie » (Win10) / « efficacité
    /// énergétique » (Win11) — actif aussi bien sur batterie que sur secteur pour l'Energy Saver.</summary>
    private static readonly Guid BatterySaverOverlay = new("961cc777-2547-4f9d-8174-7d86181b8a7a");

    public event Action<bool>? ShouldPauseChanged;

    /// <summary>Coupe hook WinEvent + SystemEvents + timer. Isolation des tests uniquement :
    /// sans ça, chaque AppService de test pose un hook système global jamais décroché.</summary>
    public static bool Disabled { get; set; }

    private bool _lastShouldPause;
    private bool _sessionLocked;
    private readonly WinEventDelegate _hookProc = (_, _, _, _, _, _, _) => { };

    public ActivityMonitor()
    {
        if (Disabled) return;

        // Filet de sécurité : rattrape tout état que les événements ci-dessous auraient raté.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timer.Tick += (_, _) => Poll();
        timer.Start();

        // Détection immédiate du plein écran : le hook est livré sur la thread qui l'a posé
        // (celle du Dispatcher, qui pompe les messages) — le callback tourne donc sur le thread UI.
        // Le handle retourné n'est jamais décroché (process lifetime, cf. suppression de Dispose/
        // UnhookWinEvent — aucun appelant) : seul _hookProc doit rester vivant, ce que garantit
        // désormais AppService en gardant ActivityMonitor dans un champ (pas une variable locale).
        _hookProc = (_, _, _, _, _, _, _) => Poll();
        var hook = SetWinEventHook(EventSystemForeground, EventSystemForeground,
            IntPtr.Zero, _hookProc, 0, 0, WineventOutOfContext);
        if (hook == IntPtr.Zero)
            Log.Warn("SetWinEventHook(EVENT_SYSTEM_FOREGROUND) a échoué — détection plein écran réduite au polling");

        // Changement de source d'alimentation / sortie de veille → réévaluer immédiatement.
        SystemEvents.PowerModeChanged += (_, _) => Poll();

        // Win+L laissait le lecteur décoder pour un écran verrouillé que personne ne voit.
        SystemEvents.SessionSwitch += (_, e) =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock) _sessionLocked = true;
            else if (e.Reason == SessionSwitchReason.SessionUnlock) _sessionLocked = false;
            else return;
            Poll();
        };
    }

    private void Poll()
    {
        // Garde-fou : Poll est appelé depuis un callback WinEvent, le timer et SystemEvents — une
        // exception ici est fatale (thread système → Dispatcher → processus). On ne doit jamais
        // laisser une détection best-effort tuer l'app (ex. EntryPointNotFoundException de
        // PowerGetActiveOverlayScheme sous Windows 10, cf. crash 2026-08-03).
        try
        {
            var shouldPause = _sessionLocked || OnBattery() || EnergySaverActive() || DesktopObscured();
            if (shouldPause == _lastShouldPause) return;
            _lastShouldPause = shouldPause;
            ShouldPauseChanged?.Invoke(shouldPause);
        }
        catch (Exception ex)
        {
            Log.Warn($"ActivityMonitor.Poll a échoué ({ex.GetType().Name} : {ex.Message})");
        }
    }

    private static bool OnBattery() =>
        SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline;

    private static bool EnergySaverActive()
    {
        // PowerGetActiveOverlayScheme n'existe qu'à partir de Windows 11 (build ≥ 22000). Sous
        // Windows 10 l'appel lève EntryPointNotFoundException à la première notification d'alimentation
        // — détecté une fois, puis court-circuité. Dégradation assumée : sur Win10, seule la pause
        // batterie (PowerLineStatus) reste active ; l'économie d'énergie est détectée sur Win11.
        if (_energySaverUnsupported) return false;
        try
        {
            return PowerGetActiveOverlayScheme(out var scheme) == 0 && scheme == BatterySaverOverlay;
        }
        catch (EntryPointNotFoundException)
        {
            _energySaverUnsupported = true;
            return false;
        }
        catch (Exception)
        {
            return false; // best-effort : échec de la requête → pas d'économie d'énergie détectée
        }
    }

    private static bool _energySaverUnsupported;

    // Renommée (ex-FullscreenAppActive) : couvre désormais aussi la fenêtre maximisée, pas
    // seulement le vrai plein écran (jeu, vidéo F11) — son ancien nom serait devenu un mensonge.
    private static bool DesktopObscured()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;

        var sb = new StringBuilder(64);
        GetClassName(fg, sb, sb.Capacity);

        if (!GetWindowRect(fg, out var r)) return false;
        var bounds = Screen.FromHandle(fg).Bounds;
        var b = new WallpaperHost.RECT { Left = bounds.Left, Top = bounds.Top, Right = bounds.Right, Bottom = bounds.Bottom };

        var placement = new WINDOWPLACEMENT { Length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        var showCmd = GetWindowPlacement(fg, ref placement) ? placement.ShowCmd : 0;

        return IsDesktopObscured(r, b, showCmd, sb.ToString());
    }

    /// <summary>Décision pure, testable unitairement (le reste — GetForegroundWindow, GetWindowRect,
    /// GetWindowPlacement — est du Win32 pur, non mockable). Vrai si la fenêtre au premier plan
    /// masque tout l'écran : vrai plein écran (rect == bounds) OU fenêtre maximisée (showCmd ==
    /// SW_SHOWMAXIMIZED — une maximisée s'arrête à la zone de travail, donc rect.Bottom &lt; bounds.Bottom,
    /// ce que le seul test de rect ratait). Le garde-fou shell (Progman/WorkerW/Shell_TrayWnd) reste
    /// nécessaire : c'est nous-mêmes ou le bureau, jamais une "app" à mettre en pause pour.</summary>
    public static bool IsDesktopObscured(WallpaperHost.RECT window, WallpaperHost.RECT bounds, int showCmd, string className)
    {
        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        if (showCmd == SW_SHOWMAXIMIZED) return true;
        return window.Left <= bounds.Left && window.Top <= bounds.Top &&
               window.Right >= bounds.Right && window.Bottom >= bounds.Bottom;
    }
}
