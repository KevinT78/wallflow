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

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    // Layout Win32 complet : SystemInformation.PowerStatus (WinForms) n'expose pas SystemStatusFlag.
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingRegisterNotification(in Guid setting, uint flags,
        ref DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS recipient, out IntPtr registration);

    private delegate uint PowerSettingDelegate(IntPtr context, uint type, IntPtr setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS
    {
        public PowerSettingDelegate Callback;
        public IntPtr Context;
    }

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
    private const uint DeviceNotifyCallback = 2;

    // GUID_ENERGY_SAVER_STATUS (winnt.h) : remplace GUID_POWER_SAVING_STATUS depuis Windows 11 24H2.
    private static readonly Guid EnergySaverStatusSetting = new("550e8400-e29b-41d4-a716-446655440000");

    public event Action<bool>? ShouldPauseChanged;

    /// <summary>Coupe hook WinEvent + SystemEvents + timer. Isolation des tests uniquement :
    /// sans ça, chaque AppService de test pose un hook système global jamais décroché.</summary>
    public static bool Disabled { get; set; }

    private bool _lastShouldPause;
    private bool _sessionLocked;
    private volatile int _energySaverStatus; // écrit par un thread de Windows, lu par Poll
    private readonly PowerSettingDelegate _energySaverProc; // champ : Windows garde le pointeur, pas .NET
    private readonly WinEventDelegate _hookProc = (_, _, _, _, _, _, _) => { };

    public ActivityMonitor()
    {
        _energySaverProc = OnPowerSetting;
        if (Disabled) return;
        WatchEnergySaver();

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
        // laisser une détection best-effort tuer l'app (ex. une fonction absente de Windows 10, qui
        // levait EntryPointNotFoundException, cf. crash 2026-08-03).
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

    private bool EnergySaverActive() => IsEnergySaverOn(_energySaverStatus, ReadEnergySaverFlag());

    /// <summary>S'abonne à l'état de l'économiseur de Windows 11 24H2 et plus. Refusé ou muet sur un Windows
    /// plus ancien : ReadEnergySaverFlag suffit alors. Jamais désabonné (durée de vie du process, comme le
    /// hook WinEvent).</summary>
    private void WatchEnergySaver()
    {
        var recipient = new DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS { Callback = _energySaverProc };
        var error = PowerSettingRegisterNotification(EnergySaverStatusSetting, DeviceNotifyCallback, ref recipient, out _);
        if (error != 0) Log.Info($"Suivi de l'économiseur d'énergie absent de ce Windows (erreur {error}) — lecture périodique seule");
    }

    // Appelé par Windows sur un de ses threads : ne fait que retenir la valeur, le timer la verra (≤ 10 s).
    private uint OnPowerSetting(IntPtr context, uint type, IntPtr setting)
    {
        if (ReadPowerSetting(setting) is { } value)
        {
            _energySaverStatus = value;
            Log.Info($"Économiseur d'énergie : état {value}");
        }
        return 0;
    }

    /// <summary>Valeur entière d'un POWERBROADCAST_SETTING (GUID, longueur, données), null si absente ou trop
    /// courte. Une exception ici, dans un appel venu de Windows, tuerait l'app.</summary>
    public static int? ReadPowerSetting(IntPtr setting) =>
        setting != IntPtr.Zero && Marshal.ReadInt32(setting, 16) >= sizeof(int) ? Marshal.ReadInt32(setting, 20) : null;

    /// <summary>État de l'économiseur lu dans Windows (SystemStatusFlag), null si la lecture échoue.
    /// Public pour les tests : c'est la disposition du struct Win32 qui s'y vérifie.</summary>
    public static byte? ReadEnergySaverFlag() =>
        GetSystemPowerStatus(out var status) ? status.SystemStatusFlag : null;

    /// <summary>Vrai si l'économiseur de Windows est activé. Deux sources, car aucune ne couvre tout :
    /// l'état notifié depuis Windows 11 24H2 (0 désactivé ou jamais reçu, 1 standard, 2 économies élevées),
    /// et SystemStatusFlag avant, qui peut rester à 0 en 24H2 économiseur activé. À ne pas confondre avec le
    /// mode d'alimentation (« meilleure efficacité »…), une préférence qui peut rester en permanence : il ne
    /// met pas en pause. Rien de lisible → pas d'économie d'énergie.</summary>
    public static bool IsEnergySaverOn(int notifiedStatus, byte? systemStatusFlag) =>
        notifiedStatus is 1 or 2 || systemStatusFlag == 1;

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
