using System.IO;
using System.Windows.Forms;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Wallflow;

/// <summary>Un VideoPlayer par écran, même wallpaper partout. Reconstruit tout au changement d'écrans.
/// Une image fixe n'a ni hôte ni lecteur : elle devient le fond Windows.</summary>
public sealed class PlayerManager : IPlayerManager, IDisposable
{
    private sealed record Entry(IntPtr Host, IScreenPlayer Player);

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp"];

    public static bool IsImage(string path) =>
        ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private readonly List<Entry> _entries = [];
    private readonly DispatcherTimer _hostWatchdog;
    private string? _current;
    private bool _paused;
    private Settings? _settings;
    private string _screenSig = "";
    private string? _retried; // fichier dont la lecture a déjà été relancée après une erreur
    private DateTime _retriedAt;
    private static readonly TimeSpan RetryWindow = TimeSpan.FromMinutes(10);
    private bool _retryPending;

    /// <summary>Agrège les PlaybackError des lecteurs (émis sur le thread UI, après le Load fautif).</summary>
    public event Action<string>? PlaybackError;

    private readonly PlayerPlatform _platform;

    public PlayerManager(PlayerPlatform? platform = null)
    {
        _platform = platform ?? new PlayerPlatform();
        // Filet de sécurité, sur le modèle du timer 2 s d'ActivityMonitor. Explorer peut réémettre
        // le WorkerW sans qu'aucun événement exploitable ne nous parvienne — constaté au réveil
        // d'une veille prolongée le 2026-08-20 : hosts détruits, process vivant, journal muet,
        // bureau noir jusqu'au prochain Apply manuel. Les deux chemins événementiels ne rattrapent
        // PAS ce cas : PowerModes.Resume → ResyncLight recharge dans les hosts morts, et
        // DisplaySettingsChanged → Rebuild sort tôt puisque la config d'écrans n'a pas bougé.
        // 30s et pas 5s : un EnumWindows complet (via HostsAlive/FindWorkerW) toutes les 5s coûte
        // pour un événement qui survient quelques fois par jour. Le pire cas "bureau noir" passe de
        // 5s à 30s — acceptable seulement parce qu'EnsureHostsAlive rattrape désormais aussi le cas
        // _entries vidé (avant : jamais rattrapé du tout, cf. la garde ci-dessous).
        _hostWatchdog = new DispatcherTimer { Interval = SlowWatch };
        _hostWatchdog.Tick += (_, _) => EnsureHostsAlive();
        _hostWatchdog.Start();
    }

    // La recréation d'un lecteur (contexte D3D11 dans le WorkerW) émet elle-même un
    // DisplaySettingsChanged → boucle infinie de Rebuild si on ne compare pas la config réelle.
    private static string ScreenSig() =>
        string.Join(";", Screen.AllScreens.Select(s => s.Bounds));

    /// <summary>Intervalle actuel de la surveillance des hôtes.</summary>
    public TimeSpan WatchdogInterval => _hostWatchdog.Interval;

    // Hôtes tout neufs : surveillés chaque seconde pendant 5 s. Une recoupure du diaporama sur 8 est
    // suivie d'une réémission du WorkerW 0,85 s plus tard qui détruit l'hôte (mesuré le 2026-12-12) :
    // à 30 s, l'écran restait noir jusque-là.
    private static readonly TimeSpan SlowWatch = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CloseWatch = TimeSpan.FromSeconds(1);
    private const int CloseChecks = 5;
    private int _closeChecksLeft;

    // Hôtes cachés jusqu'à la première image : un lecteur bloqué sans erreur laisserait le bureau,
    // noir après la coupure du diaporama. Passé ce délai, traité comme une erreur de lecture
    // (un nouvel essai, puis retour au fond précédent). Plus lente mesurée : 1,5 s.
    private static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromSeconds(10);
    private DateTime _loadedAt;
    private readonly HashSet<IScreenPlayer> _awaitingFirstFrame = []; // un écran bloqué ne doit pas passer inaperçu

    private bool HostsAlive() => _platform.HostsAlive(_entries.Select(e => e.Host).ToList());

    /// <summary>Tick du watchdog : recharge le wallpaper si les hosts ont été perdus. Le rechargement
    /// passe par EnsurePlayers, qui voit les hosts morts et recrée tout. No-op au cas nominal.</summary>
    public void EnsureHostsAlive()
    {
        // Une exception ici est fatale (Tick → Dispatcher → processus), comme dans
        // ActivityMonitor.Poll : une surveillance best-effort ne doit jamais tuer l'app.
        try
        {
            // _entries.Count == 0 doit AUSSI redéclencher : c'est l'état que laisse un
            // EnsurePlayers ayant vidé _entries après un CreateHostFor en échec (3 tentatives) —
            // avec l'ancienne garde (_entries.Count > 0), le watchdog ne retentait alors plus jamais.
            if (_current is { } path && !IsImage(path) && (_entries.Count == 0 || !HostsAlive()))
            {
                Load(path); // recrée les hôtes, donc relance la surveillance rapprochée
                return;
            }
            if (_awaitingFirstFrame.Count > 0 && _platform.Now() - _loadedAt >= FirstFrameTimeout)
            {
                _awaitingFirstFrame.Clear();
                Log.Warn($"Aucune image en {FirstFrameTimeout.TotalSeconds:F0} s : {_current}");
                OnPlayerError($"Windows ne parvient pas à lire « {Path.GetFileName(_current)} » (aucune image après {FirstFrameTimeout.TotalSeconds:F0} s).");
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Watchdog des hosts échoué ({ex.GetType().Name} : {ex.Message})");
        }
        // Surveillance rapprochée tant que la première image n'est pas là, puis 5 passages.
        if (_awaitingFirstFrame.Count == 0 && _closeChecksLeft > 0 && --_closeChecksLeft == 0) _hostWatchdog.Interval = SlowWatch;
    }

    public void Load(string path)
    {
        _current = path;
        if (IsImage(path))
        {
            ShowImage(path); // ses DisposePlayers vident aussi l'attente de première image
            return;
        }
        EnsurePlayers();
        _loadedAt = _platform.Now();
        _awaitingFirstFrame.UnionWith(_entries.Select(e => e.Player));
        _closeChecksLeft = CloseChecks;
        _hostWatchdog.Interval = CloseWatch;
        // Réapplique les settings : les players fraîchement créés (démarrage, Rebuild)
        // partent sur les défauts du constructeur VideoPlayer, pas sur settings.json.
        if (_settings is { } s) ApplySettings(s);
        foreach (var e in _entries)
        {
            e.Player.Load(path);
            if (_paused) e.Player.Pause();
        }
    }

    private void ShowImage(string path)
    {
        DisposePlayers();
        _screenSig = ScreenSig();
        if (CanDecode(path) && _platform.ShowImage(path, _settings?.VideoFit ?? "cover")) return;
        var message = $"Windows ne sait pas afficher « {Path.GetFileName(path)} ».";
        // Posté comme les erreurs vidéo : l'appelant de Load doit avoir fini avant de réagir.
        if (SynchronizationContext.Current is { } context) context.Post(_ => PlaybackError?.Invoke(message), null);
        else PlaybackError?.Invoke(message);
    }

    // Windows accepte n'importe quel fichier comme fond et laisse alors un bureau noir.
    private static bool CanDecode(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return decoder.Frames[0].PixelWidth > 0;
        }
        catch (Exception ex) { Log.Warn($"Image illisible : {path} ({ex.Message})"); return false; }
    }

    public DesktopSnapshot? CaptureDesktop() => WallpaperHost.CaptureDesktop();
    public bool RestoreSnapshot(DesktopSnapshot snapshot) => WallpaperHost.RestoreSnapshot(snapshot);

    public void PauseAll()
    {
        _paused = true;
        foreach (var e in _entries) e.Player.Pause();
    }

    public void ResumeAll()
    {
        _paused = false;
        foreach (var e in _entries) e.Player.Resume();
    }

    /// <summary>Écran branché/débranché : on jette tout et on recrée. Brutal mais rare.</summary>
    public void Rebuild()
    {
        if (ScreenSig() == _screenSig) return; // écrans inchangés : événement parasite
        Resync();
    }

    /// <summary>Reload forcé (veille/reprise, etc.) : même teardown qu'un Rebuild mais sans la
    /// garde de signature — on veut rejouer le wallpaper même si la config d'écrans n'a pas bougé.</summary>
    public void Resync()
    {
        DisposePlayers();
        if (_current != null) Load(_current);
    }

    /// <summary>Reload léger (résume après veille courte) : garde les lecteurs et les hosts Win32
    /// vivants, recharge juste le fichier. Une image fixe est tenue par Windows : rien à refaire.
    /// Réservé au résume système — un vrai changement d'écrans reste un `Resync()` classique.</summary>
    public void ResyncLight()
    {
        if (_current != null && !IsImage(_current)) Load(_current);
    }

    /// <summary>Retirer le fond d'écran : teardown des players + retour au bureau natif. L'app reste vivante.</summary>
    public void Clear()
    {
        // Repeint d'abord, vidéo encore affichée : cachée, elle laisse voir le bureau gris clair tant que
        // Windows n'a pas repeint le fond (mesuré le 2026-12-12 : 80 à 100 ms, contre 0 à 40 ms ainsi).
        if (_current != null) _platform.RestoreDesktop(); // rien affiché : rien à repeindre
        DisposePlayers();
        _current = null;
    }

    private void EnsurePlayers()
    {
        if (_entries.Count > 0)
        {
            if (HostsAlive()) return;
            // Explorer a réémis le WorkerW : nos hosts sont détruits ou orphelins. Recharger le
            // fichier dans ces players ne peint plus rien — bureau noir, et aucune erreur du lecteur
            // pour le signaler. Guard placé ici parce que tout ce qui (re)crée des players y passe :
            // Load, Resync, ResyncLight et le watchdog. Rebuild, lui, sort avant sur une ScreenSig()
            // inchangée — c'est justement pourquoi il ne rattrapait pas le bureau noir au réveil.
            Log.Warn("Hosts perdus (réémission du WorkerW) — recréation des players");
            DisposePlayers();
        }
        _screenSig = ScreenSig();
        foreach (var screen in _platform.Screens())
        {
            var (host, player) = _platform.Create(screen);
            player.PlaybackError += OnPlayerError;
            player.FirstFrame += () =>
            {
                _awaitingFirstFrame.Remove(player);
                _platform.ShowHost(host, true); // créé caché : vide, il est gris clair
            };
            _entries.Add(new Entry(host, player));
        }
    }

    /// <summary>Une erreur peut être passagère (hôte détruit par Explorer au moment du chargement) :
    /// les lecteurs sont recréés avant de déclarer le fichier illisible — une seule fois par fenêtre de
    /// 10 minutes, sinon un fichier qui montre une image puis échoue serait rejoué sans fin.</summary>
    private void OnPlayerError(string message)
    {
        if (_retryPending) return;
        var recent = _retried == _current && _platform.Now() - _retriedAt < RetryWindow;
        if (!recent && SynchronizationContext.Current is { } context)
        {
            _retried = _current;
            _retriedAt = _platform.Now();
            _retryPending = true;
            context.Post(_ => Retry(), null); // pas pendant l'événement du lecteur qu'on va détruire
            return;
        }
        PlaybackError?.Invoke(message);
    }

    private void Retry()
    {
        _retryPending = false;
        Log.Warn($"Nouvel essai de lecture : {_current}");
        // Exception dans un message posté = app tuée : best-effort, le watchdog reprendra.
        try { Resync(); }
        catch (Exception ex) { Log.Warn($"Nouvel essai échoué ({ex.GetType().Name} : {ex.Message})"); }
    }

    private void DisposePlayers()
    {
        foreach (var e in _entries)
        {
            e.Player.PlaybackError -= OnPlayerError;
            _platform.ShowHost(e.Host, false); // sans image pendant l'arrêt du lecteur : gris clair sinon
            e.Player.Dispose();
            _platform.DestroyHost(e.Host);
        }
        _entries.Clear();
        _awaitingFirstFrame.Clear();
    }

    public void ApplySettings(Settings settings)
    {
        _settings = settings;
        if (_current is { } current && IsImage(current)) _platform.SetImageFit(settings.VideoFit);
        foreach (var e in _entries)
        {
            e.Player.ApplyVideoFit(settings.VideoFit);
            e.Player.ApplyLoop(settings.Loop);
            e.Player.ApplySpeed(settings.Speed);
        }
    }

    // Décision lue sur l'état réel du diaporama, primitives COM (live-only) derrière _platform ;
    // l'orchestration (quand couper, quand relancer) vit dans AppService.
    // Un diaporama réglé mais à l'arrêt (image posée : statut 0x1) n'est pas coupé : rien ne défile, et
    // Enable(false) effacerait le fond affiché avant que Wallflow ne le note (fond d'origine perdu).
    public SlideshowSnapshot? PauseSlideshowIfActive() => SlideshowRunning() ? _platform.CutSlideshow() : null;
    public bool EnsureSlideshowPaused() => SlideshowRunning() && _platform.StopSlideshow();
    public bool ResumeSlideshow(SlideshowSnapshot snapshot) => WallpaperHost.ResumeSlideshow(snapshot);
    // Coupé = réglé sur diaporama sans le bit DSS_ENABLED (0x0, ou 0x2 relevé le 2026-12-12) ; 0x1 =
    // image posée depuis. Statut 0 aussi quand il est illisible : la trace est alors gardée.
    public bool IsSlideshowCut() => _platform.ReadSlideshow() is (2, var status) && (status & 1) == 0;
    public string? ShowFallbackWallpaper() => WallpaperHost.ApplyFallbackWallpaper();

    private bool SlideshowRunning()
    {
        var (mode, status) = _platform.ReadSlideshow();
        return mode == 2 && WallpaperHost.IsSlideshowRunning(status);
    }

    // Quitter : mêmes symptômes qu'un Clear (bureau blanc sinon), mais l'app se termine derrière.
    public void Dispose()
    {
        _hostWatchdog.Stop();
        if (_current != null) _platform.RestoreDesktop(); // avant, comme Clear
        DisposePlayers();
    }
}
