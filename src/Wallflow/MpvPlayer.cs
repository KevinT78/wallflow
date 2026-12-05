using System.IO;
using System.Runtime.InteropServices;

namespace Wallflow;

/// <summary>
/// Enveloppe minimale de libmpv en mode embedding (option wid) : mpv rend directement
/// dans le HWND hôte fourni par WallpaperHost. Défauts figés par DESIGN.md :
/// boucle infinie, muet, cadrage cover, hwdec auto, cscale bilinear (#27). Un player par écran.
/// </summary>
public sealed class MpvPlayer : IDisposable
{
    private const string Lib = "libmpv";

    static MpvPlayer()
    {
        // Le nom de la DLL varie selon les builds : libmpv-2.dll (shinchiro récents) ou mpv-2.dll.
        NativeLibrary.SetDllImportResolver(typeof(MpvPlayer).Assembly, (name, _, _) =>
            name == Lib ? LoadLibmpvFrom(AppContext.BaseDirectory) : IntPtr.Zero);
    }

    /// <summary>Charge libmpv depuis ce dossier seulement (celui de l'exe en production) ; lève
    /// DllNotFoundException sinon. Lever plutôt que renvoyer IntPtr.Zero : un Zero relance la recherche
    /// par défaut de .NET (dossier courant, PATH), où un tiers peut déposer une DLL piégée
    /// (docs/securite-a-implementer.md §2). Public pour les tests.</summary>
    public static IntPtr LoadLibmpvFrom(string appDir)
    {
        foreach (var candidate in new[] { "libmpv-2.dll", "mpv-2.dll" })
            if (NativeLibrary.TryLoad(Path.Combine(appDir, candidate), out var handle))
                return handle;
        throw new DllNotFoundException($"libmpv introuvable dans {appDir} (libmpv-2.dll ou mpv-2.dll)");
    }

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_create();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_initialize(IntPtr ctx);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_option_string(IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_property_string(IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_command(IntPtr ctx, IntPtr[] args);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_observe_property(IntPtr ctx, ulong replyUserdata,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_terminate_destroy(IntPtr ctx);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_request_log_messages(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string level);

    // Constantes stables de client.h (cf. mpv/mpv.def) — seuls les slots utilisés sont déclarés.
    private const int MpvEventShutdown = 1;
    private const int MpvEventLogMessage = 2;
    private const int MpvEventPropertyChange = 22;
    private const int MpvFormatString = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventLogMessageData
    {
        public IntPtr Prefix;
        public IntPtr Level;
        public IntPtr Text;
        public int LogLevel;
    }

    private const ulong PlaybackErrorUdata = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEvent
    {
        public int EventId;
        public int Error;
        public ulong ReplyUserdata;
        public IntPtr Data;
        public ulong Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventProperty
    {
        public IntPtr Name;
        public int Format;
        public IntPtr Data;
    }

    private IntPtr _ctx;
    private Thread? _eventThread;

    /// <summary>Émis (thread des événements mpv) quand la lecture d'un fichier échoue — mpv ne signale
    /// jamais ça via le code retour de loadfile (le chargement est asynchrone). Consommé par
    /// PlayerManager → AppService → Snackbar.</summary>
    public event Action<string>? PlaybackError;

    public MpvPlayer(IntPtr parentHwnd)
    {
        _ctx = mpv_create();
        if (_ctx == IntPtr.Zero)
            throw new InvalidOperationException("mpv_create a échoué — libmpv-2.dll est-elle à côté de wallflow.exe ?");

        SetOption("wid", parentHwnd.ToInt64().ToString());
        SetOption("loop-file", "inf");
        SetOption("mute", "yes");
        SetOption("panscan", "1.0");                 // cover : remplit l'écran, rogne les bords
        SetOption("hwdec", "auto");
        // Chroma 4:2:0 -> 4:4:4 est reconstruite CHAQUE frame quelle que soit la résolution
        // (vidéo 1:1 avec l'écran y compris) ; le filtre par défaut de gpu-next y est cher sur un
        // iGPU faible (moteur 3D, pas le décodage matériel : hwdec=auto était déjà inchangé).
        // Mesure officielle #27 (protocole #25, HD 520, mp4 1080p, tools/baseline-results.csv) :
        // 51,61% -> 29,47% GPU moyen. vo=gpu (57,7%) et hwdec explicite (auto) écartés par mesure.
        SetOption("cscale", "bilinear");
        SetOption("image-display-duration", "inf");  // les images fixes restent affichées
        SetOption("osc", "no");
        SetOption("input-default-bindings", "no");
        SetOption("input-vo-keyboard", "no");

        if (mpv_initialize(_ctx) < 0)
            throw new InvalidOperationException("mpv_initialize a échoué");

        // Best-effort : si le build mpv ignore la propriété playback-error (mpv < 0.35),
        // aucun événement n'arrivera et on retombe sur le comportement silencieux d'avant.
        mpv_observe_property(_ctx, PlaybackErrorUdata, "playback-error", MpvFormatString);
        mpv_request_log_messages(_ctx, "warn");
        _eventThread = new Thread(RunEventLoop) { IsBackground = true, Name = "mpv-events" };
        _eventThread.Start();
    }

    /// <summary>Boucle d'événements : seule thread qui appelle mpv_wait_event (règle client.h).
    /// Repère l'échec de chargement via la propriété playback-error — le seul signal fiable
    /// (loadfile retourne 0 même quand le décodage échoue ensuite).</summary>
    private void RunEventLoop()
    {
        var ctx = _ctx;
        while (true)
        {
            var evPtr = mpv_wait_event(ctx, -1.0);
            if (evPtr == IntPtr.Zero) continue;

            var ev = Marshal.PtrToStructure<MpvEvent>(evPtr);
            if (ev.EventId == MpvEventShutdown) return;
            if (ev.EventId == MpvEventLogMessage) ReadLogMessage(ev.Data);
            if (ev.EventId == MpvEventPropertyChange && ev.ReplyUserdata == PlaybackErrorUdata)
                ReadPlaybackError(ev.Data);
            // MpvEventFileLoaded : la propriété playback-error est remise à vide par mpv lui-même,
            // aucun nettoyage à faire de notre côté.
        }
    }

    /// <summary>Relaie les erreurs internes mpv (ex. échec vo/gpu à s'attacher au wid) dans nos logs —
    /// sinon totalement silencieuses côté mpv_wait_event (voir mpv_request_log_messages ci-dessus).</summary>
    private static void ReadLogMessage(IntPtr dataPtr)
    {
        var data = Marshal.PtrToStructure<MpvEventLogMessageData>(dataPtr);
        var level = Marshal.PtrToStringUTF8(data.Level);
        if (level != "error" && level != "fatal") return;
        var prefix = Marshal.PtrToStringUTF8(data.Prefix);
        var text = Marshal.PtrToStringUTF8(data.Text)?.TrimEnd('\n');
        Log.Warn($"mpv [{prefix}] {text}");
    }

    private void ReadPlaybackError(IntPtr propertyPtr)
    {
        var prop = Marshal.PtrToStructure<MpvEventProperty>(propertyPtr);
        if (prop.Format != MpvFormatString || prop.Data == IntPtr.Zero) return;
        var message = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(prop.Data));
        if (!string.IsNullOrEmpty(message))
            PlaybackError?.Invoke(message);
    }

    private void SetOption(string name, string value) => mpv_set_option_string(_ctx, name, value);

    public void Load(string path)
    {
        var code = Command("loadfile", path);
        if (code < 0)
            PlaybackError?.Invoke($"mpv refuse de charger {path} (erreur {code})");
    }

    public void Pause() => SetProperty("pause", "yes");

    public void Resume() => SetProperty("pause", "no");

    // _ctx est remis à zéro dès le début de Dispose, qui attend ensuite le fil mpv en laissant passer
    // les messages Windows : un appel arrivé là passerait un contexte nul à libmpv (AccessViolation,
    // crash au Quitter du 2026-12-05). Un lecteur en cours de destruction ignore donc tout ordre.
    private void SetProperty(string name, string value)
    {
        if (_ctx != IntPtr.Zero) mpv_set_property_string(_ctx, name, value);
    }

    // mpv n'a pas de propriété « video-fit » : le cadrage se pilote via panscan + keepaspect.
    public void ApplyVideoFit(string fit)
    {
        switch (fit)
        {
            case "cover": // remplit l'écran, rogne les bords
                SetProperty("panscan", "1.0");
                SetProperty("keepaspect", "yes");
                break;
            case "fit": // letterbox, tout visible
                SetProperty("panscan", "0");
                SetProperty("keepaspect", "yes");
                break;
            case "fill": // étire sans respecter le ratio
                SetProperty("panscan", "0");
                SetProperty("keepaspect", "no");
                break;
        }
    }

    public void ApplyLoop(bool loop) =>
        SetProperty("loop-file", loop ? "inf" : "no");

    // InvariantCulture obligatoire : en fr-FR, "F2" seul donne "1,50" et mpv rejette la valeur.
    public void ApplySpeed(double speed) =>
        SetProperty("speed",
            Math.Clamp(speed, 0.25, 4.0).ToString("F2", System.Globalization.CultureInfo.InvariantCulture));

    private int Command(params string[] args)
    {
        if (_ctx == IntPtr.Zero) return -1; // lecteur en cours de destruction (voir SetProperty)
        // mpv_command attend un char*[] UTF-8 terminé par NULL.
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (var i = 0; i < args.Length; i++)
                ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            return mpv_command(_ctx, ptrs);
        }
        finally
        {
            foreach (var p in ptrs)
                if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
        }
    }

    public void Dispose()
    {
        if (_ctx != IntPtr.Zero)
        {
            var ctx = _ctx;
            _ctx = IntPtr.Zero;
            // mpv_terminate_destroy libère ctx en interne (bloquant) ; l'appeler pendant que
            // RunEventLoop lit encore ce même ctx via mpv_wait_event est une race UB documentée
            // côté mpv (SHUTDOWN jamais vu proprement, thread orphelin, Join timeout à chaque
            // fois). Pattern correct (doc mpv, client.h) : "quit" d'abord, laisser RunEventLoop
            // recevoir SHUTDOWN et sortir naturellement, PUIS seulement terminate_destroy.
            var quitPtr = Marshal.StringToCoTaskMemUTF8("quit");
            mpv_command(ctx, [quitPtr, IntPtr.Zero]);
            Marshal.FreeCoTaskMem(quitPtr);
            _eventThread?.Join(TimeSpan.FromSeconds(2));
            mpv_terminate_destroy(ctx);
        }
    }
}
