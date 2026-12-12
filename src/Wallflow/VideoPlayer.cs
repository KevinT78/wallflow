using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Vortice.MediaFoundation;

namespace Wallflow;

/// <summary>
/// Lecteur vidéo de Windows (Media Foundation, IMFMediaEngine) rendu directement dans le HWND hôte
/// fourni par WallpaperHost : boucle, muet, décodage matériel. Un player par écran.
/// Tous les appels au moteur se font sur le thread qui a créé le player : les événements du moteur
/// (threads Media Foundation) y sont renvoyés par SynchronizationContext, donc aucun verrou.
/// </summary>
public sealed class VideoPlayer : IScreenPlayer
{
    private static readonly Lazy<IMFMediaEngineClassFactory> Factory = new(() =>
    {
        MediaFactory.MFStartup(true);
        return new IMFMediaEngineClassFactory();
    });

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out WallpaperHost.RECT rect);

    // Au-delà, le moteur de Windows reboucle avant la fin puis peut rester figé au début.
    private const double MaxSpeed = 2.0;

    private readonly IntPtr _hwnd;
    private readonly SynchronizationContext? _owner = SynchronizationContext.Current;
    private readonly IMFMediaEngine _engine;
    private readonly IMFMediaEngineEx _engineEx;
    private readonly Stopwatch _sinceLoad = new();
    private readonly DispatcherTimer _windowGuard;
    private MFByteStream? _stream;
    private string _path = "";
    private string _fit = "cover";
    private double _speed = 1.0;
    private bool _loop = true;
    private bool _paused;
    private bool _ready; // première image reçue : avant, le moteur refuse tout cadrage (E_FAIL)
    private bool _disposed;

    /// <summary>La lecture d'un fichier a échoué (format sans codec, fichier illisible). Émis sur le
    /// thread propriétaire, jamais pendant l'appel à Load.</summary>
    public event Action<string>? PlaybackError;

    /// <summary>La première image du fichier chargé est prête.</summary>
    public event Action? FirstFrame;

    public double Position => _disposed ? 0 : _engine.CurrentTime;
    public bool IsEnded => !_disposed && _engine.IsEnded;

    public VideoPlayer(IntPtr hwnd)
    {
        _hwnd = hwnd;
        using var attributes = MediaFactory.MFCreateAttributes(1);
        attributes.Set(MediaEngineAttributeKeys.PlaybackHwnd.Guid, (ulong)hwnd);
        _engine = Factory.Value.CreateInstance(MediaEngineCreateFlags.None, attributes,
            (ev, p1, p2) => Post(() => OnEngineEvent(ev, p1, p2)));
        _engineEx = _engine.QueryInterface<IMFMediaEngineEx>();
        _engine.Muted = true;
        _engine.Loop = _loop;
        _windowGuard = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal,
            (_, _) => PauseIfWindowGone(), Dispatcher.CurrentDispatcher);
    }

    /// <summary>Explorer peut détruire l'hôte en pleine lecture. Mis en pause dans la seconde, le
    /// moteur s'arrête normalement ; laissé en lecture 3 s, Shutdown ne revient plus et les lecteurs
    /// suivants ne bouclent plus (mesuré le 2026-12-12).</summary>
    private void PauseIfWindowGone()
    {
        if (_disposed || IsWindow(_hwnd)) return;
        _windowGuard.Stop();
        Log.Warn("Fenêtre du lecteur détruite : lecture mise en pause");
        _engine.Pause();
    }

    private void Post(Action action)
    {
        void Run()
        {
            if (_disposed) return;
            // Une exception dans un message posté tuerait l'app : appel externe, best-effort.
            try { action(); }
            catch (Exception ex) { Log.Warn($"Lecteur vidéo : {ex.GetType().Name} : {ex.Message}"); }
        }
        if (_owner is null) Run();
        else _owner.Post(_ => Run(), null);
    }

    private void OnEngineEvent(MediaEngineEvent ev, nuint p1, int p2)
    {
        switch (ev)
        {
            case MediaEngineEvent.FormatChange:
                ApplyFrame();
                break;
            case MediaEngineEvent.FirstFrameReady:
                Log.Info($"Première image en {_sinceLoad.ElapsedMilliseconds} ms : {_path}");
                _ready = true;
                ApplyFrame();
                if (_paused) _engine.Pause(); // chargé pendant une pause : la première image reste affichée
                FirstFrame?.Invoke();
                break;
            case MediaEngineEvent.Error:
                Fail($"erreur {(ulong)p1}, 0x{p2:X8}");
                break;
        }
    }

    private void Fail(string detail)
    {
        Log.Warn($"Lecture impossible ({detail}) : {_path}");
        PlaybackError?.Invoke($"Windows ne sait pas lire « {Path.GetFileName(_path)} ». Pour une vidéo HEVC " +
            "ou AV1, installe l'extension vidéo correspondante depuis le Microsoft Store.");
    }

    public void Load(string path)
    {
        if (_disposed) return;
        _path = path;
        _ready = false;
        _sinceLoad.Restart();
        var previous = _stream;
        try
        {
            _stream = new MFByteStream(path);
            _engineEx.SetSourceFromByteStream(_stream, path);
            // Une nouvelle source remet la vitesse à sa valeur par défaut.
            ApplySpeed(_speed);
            _engine.Play();
        }
        catch (Exception ex)
        {
            Post(() => Fail($"{ex.GetType().Name} : {ex.Message}"));
        }
        if (!ReferenceEquals(previous, _stream)) previous?.Dispose();
    }

    public void Pause()
    {
        _paused = true;
        if (!_disposed) _engine.Pause();
    }

    public void Resume()
    {
        _paused = false;
        // Sans boucle, Play() sur une vidéo finie la relancerait à chaque levée de pause auto.
        if (_disposed || !IsWindow(_hwnd) || (!_loop && _engine.IsEnded)) return;
        _engine.Play();
    }

    public void ApplyLoop(bool loop)
    {
        _loop = loop;
        if (_disposed) return;
        var restart = loop && !_paused && _engine.IsEnded;
        _engine.Loop = loop;
        if (restart) _engine.Play();
    }

    public void ApplySpeed(double speed)
    {
        _speed = Math.Clamp(speed, 0.25, MaxSpeed);
        if (_disposed) return;
        _engine.DefaultPlaybackRate = _speed;
        _engine.PlaybackRate = _speed;
    }

    public void ApplyVideoFit(string fit)
    {
        _fit = fit;
        ApplyFrame();
    }

    /// <summary>Cadrage : part de la vidéo montrée (normalisée) et taille de l'image produite. Le
    /// moteur garde les proportions DANS cette image, puis Windows l'étire sur tout l'hôte (vérifié
    /// à l'écran) : fit la prend à la taille de l'hôte, le moteur ajoute les bandes ; fill la prend
    /// aux proportions de la vidéo, l'étirement déforme ; cover rogne la source au centre, sur des
    /// pixels pairs, et l'image prend les proportions exactes de ce rognage : sinon le moteur, qui
    /// arrondit le rognage, la borde d'une colonne noire (capture du 2026-12-12). Windows l'étire
    /// ensuite d'un ou deux pixels sur l'écran.</summary>
    public static (float Left, float Top, float Right, float Bottom, int Width, int Height) Frame(
        string fit, int videoWidth, int videoHeight, int width, int height)
    {
        if (fit == "fill") return (0, 0, 1, 1, videoWidth, videoHeight);
        if (fit == "fit") return (0, 0, 1, 1, width, height);
        double screen = (double)width / height;
        if ((double)videoWidth / videoHeight > screen)
        {
            var keptWidth = Kept(videoHeight * screen, videoWidth);
            var x = (float)((videoWidth - keptWidth) / 2.0 / videoWidth);
            return (x, 0, 1 - x, 1, width, (int)Math.Round((double)width * videoHeight / keptWidth));
        }
        var keptHeight = Kept(videoWidth / screen, videoHeight);
        var y = (float)((videoHeight - keptHeight) / 2.0 / videoHeight);
        return (0, y, 1, 1 - y, (int)Math.Round((double)height * videoWidth / keptHeight), height);
    }

    /// <summary>Pixels source gardés au plus près de <paramref name="exact"/>, la marge rognée de chaque
    /// côté restant un nombre pair de pixels (le format des vidéos ne se coupe pas sur un pixel impair).</summary>
    private static int Kept(double exact, int total) => total - 4 * (int)Math.Round((total - exact) / 4);

    private void ApplyFrame()
    {
        if (_disposed || !_ready || !GetClientRect(_hwnd, out var client) || client.Right == 0 || client.Bottom == 0) return;
        try
        {
            _engine.GetNativeVideoSize(out var videoWidth, out var videoHeight);
            if (videoWidth == 0 || videoHeight == 0) return; // métadonnées pas encore lues
            var f = Frame(_fit, (int)videoWidth, (int)videoHeight, client.Right, client.Bottom);
            _engineEx.UpdateVideoStream(
                new VideoNormalizedRect { Left = f.Left, Top = f.Top, Right = f.Right, Bottom = f.Bottom },
                new Vortice.RawRect(0, 0, f.Width, f.Height), null);
        }
        catch (Exception ex) { Log.Warn($"Cadrage impossible ({ex.Message})"); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _windowGuard.Stop();
        // Filet de PauseIfWindowGone (thread UI occupé à la destruction) : Shutdown peut ne jamais
        // revenir, donc hors du thread UI et attendu un temps borné.
        var release = Task.Run(Release);
        if (!release.Wait(ShutdownTimeoutMs)) Log.Warn("Lecteur vidéo sans réponse à l'arrêt : abandonné en arrière-plan");
    }

    private const int ShutdownTimeoutMs = 2000;

    private void Release()
    {
        try { _engine.Shutdown(); }
        catch (Exception ex) { Log.Warn($"Arrêt du lecteur vidéo échoué ({ex.Message})"); }
        _engineEx.Dispose();
        _engine.Dispose();
        _stream?.Dispose();
    }
}
