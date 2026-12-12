using System.IO;
using Xunit;

namespace Wallflow.Tests;

// Aucun vrai bureau : hôtes, lecteurs et appels Windows sont remplacés par PlayerPlatform.
public sealed class PlayerManagerTests : IDisposable
{
    private readonly TestIsolation _iso = new();
    private readonly SynchronizationContext? _previous = SynchronizationContext.Current;
    private readonly QueueContext _ui = new();
    private readonly List<FakePlayer> _players = [];
    private readonly List<string> _posed = [];
    private readonly List<string> _errors = [];
    private readonly List<string> _hostLog = [];
    private bool _hostsAlive = true;
    private DateTime _now = new(2026, 1, 1);
    private (int Mode, int Status) _slideshow;
    private int _cuts;
    private int _stops;

    public PlayerManagerTests() => SynchronizationContext.SetSynchronizationContext(_ui);

    public void Dispose()
    {
        SynchronizationContext.SetSynchronizationContext(_previous);
        _iso.Dispose();
    }

    private PlayerManager Manager(int screens = 1)
    {
        var manager = new PlayerManager(new PlayerPlatform
        {
            Screens = () => Enumerable.Repeat(System.Windows.Forms.Screen.PrimaryScreen!, screens).ToArray(),
            Create = _ =>
            {
                var p = new FakePlayer();
                _players.Add(p);
                var id = _players.Count;
                p.OnDispose = () => _hostLog.Add($"arrête {id}");
                return (new IntPtr(id), p);
            },
            DestroyHost = h => _hostLog.Add($"détruit {h}"),
            ShowHost = (h, show) => _hostLog.Add($"{(show ? "montre" : "cache")} {h}"),
            HostsAlive = _ => _hostsAlive,
            ShowImage = (path, _) => { _posed.Add(path); return true; },
            SetImageFit = _ => { },
            RestoreDesktop = () => _hostLog.Add("repeint"),
            Now = () => _now,
            ReadSlideshow = () => _slideshow,
            CutSlideshow = () => { _cuts++; return new SlideshowSnapshot(@"C:\Diapo", 60000, false); },
            StopSlideshow = () => { _stops++; return true; },
        });
        manager.PlaybackError += _errors.Add;
        return manager;
    }

    private string Image(byte[] content, string ext = ".png")
    {
        var path = _iso.CreateTempMedia(ext);
        File.WriteAllBytes(path, content);
        return path;
    }

    // PNG 1×1 valide.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    // Statuts relevés le 2026-12-12 (BackgroundType reste 2 dans les trois cas) : 0x0 coupé par
    // Wallflow, 0x1 image fixe posée depuis par l'Utilisateur, 0x3 diaporama qui défile.
    [Theory]
    [InlineData(2, 0x0, true)]
    [InlineData(2, 0x1, false)]
    [InlineData(2, 0x3, false)]
    [InlineData(2, 0x2, true)] // réglé, arrêté : coupé lui aussi
    [InlineData(0, 0x0, false)]
    public void IsSlideshowCut_OnlyWhenSetToSlideshowAndStopped(int mode, int status, bool cut)
    {
        _slideshow = (mode, status);

        Assert.Equal(cut, Manager().IsSlideshowCut());
    }

    // Captures du 2026-12-12 : à chaque Retirer et Remettre, 75 à 164 ms d'écran gris clair
    // (240, 240, 240), la couleur d'un hôte vide. Remettre : l'hôte se montrait avant la première
    // image. Retirer : il restait affiché pendant l'arrêt du lecteur.
    [Fact]
    public void Load_Video_ShowsTheHostOnlyOnceItsFirstFrameIsReady()
    {
        var manager = Manager();
        manager.Load(_iso.CreateTempMedia(".mp4"));
        Assert.DoesNotContain("montre 1", _hostLog);

        _players[0].RaiseFirstFrame();

        Assert.Equal(["montre 1"], _hostLog);
    }

    [Fact]
    public void Clear_HidesTheHostBeforeStoppingItsPlayer()
    {
        var manager = Manager();
        manager.Load(_iso.CreateTempMedia(".mp4"));
        _players[0].RaiseFirstFrame();
        _hostLog.Clear();

        manager.Clear();

        Assert.Equal(["cache 1", "arrête 1", "détruit 1"], _hostLog.Where(l => l.EndsWith(" 1")));
    }

    // Mesuré le 2026-12-12 : caché, l'hôte laisse voir le bureau gris clair tant que Windows n'a pas
    // repeint le fond (80 à 100 ms). Repeint pendant que la vidéo est encore affichée : 0 à 40 ms.
    [Theory]
    [InlineData("Clear")]
    [InlineData("Dispose")]
    public void Teardown_RepaintsTheDesktopBeforeHidingTheVideo(string action)
    {
        var manager = Manager();
        manager.Load(_iso.CreateTempMedia(".mp4"));
        _players[0].RaiseFirstFrame();
        _hostLog.Clear();

        if (action == "Clear") manager.Clear(); else manager.Dispose();

        Assert.Equal(["repeint", "cache 1"], _hostLog.Take(2));
    }

    // Mémoire projet (2026-12-12) : 1 recoupure du diaporama sur 8 est suivie d'une réémission du WorkerW
    // 0,85 s plus tard, qui détruit l'hôte tout neuf ; seul le passage suivant de la surveillance
    // (30 s) le recréait, d'où jusqu'à 30 s d'écran noir.
    [Fact]
    public void NewHosts_AreWatchedEverySecond_ThenEvery30Seconds()
    {
        var manager = Manager();
        manager.Load(_iso.CreateTempMedia(".mp4"));
        Assert.Equal(TimeSpan.FromSeconds(1), manager.WatchdogInterval);

        _hostsAlive = false;
        manager.EnsureHostsAlive(); // hôte détruit juste après sa création : recréé au passage suivant
        Assert.Equal(2, _players.Count);
        _hostsAlive = true;

        _players[1].RaiseFirstFrame();
        for (var i = 0; i < 5; i++) manager.EnsureHostsAlive();
        Assert.Equal(TimeSpan.FromSeconds(30), manager.WatchdogInterval);
    }

    // Revue du 2026-12-12 : l'hôte reste caché jusqu'à la première image. Un lecteur bloqué sans
    // erreur laissait donc le bureau, noir après la coupure du diaporama, sans retour en arrière.
    [Fact]
    public void Video_WithoutFirstFrameWithin10s_IsRetriedOnce_ThenReported()
    {
        var manager = Manager();
        var video = _iso.CreateTempMedia(".mp4");
        manager.Load(video);

        _now += TimeSpan.FromSeconds(9); manager.EnsureHostsAlive(); _ui.Drain();
        Assert.Single(_players);
        _now += TimeSpan.FromSeconds(1); manager.EnsureHostsAlive(); _ui.Drain();
        Assert.Equal(2, _players.Count); // nouvel essai : lecteurs recréés
        Assert.Empty(_errors);
        _now += TimeSpan.FromSeconds(10); manager.EnsureHostsAlive(); _ui.Drain();

        Assert.Contains(Path.GetFileName(video), Assert.Single(_errors));
    }

    // Revue du 2026-12-12 : le délai était commun aux écrans ; la première image du premier écran
    // le levait, et un second écran bloqué restait caché sans être jamais rattrapé.
    [Fact]
    public void TwoScreens_OneWithoutFirstFrame_IsStillRetried()
    {
        var manager = Manager(screens: 2);
        manager.Load(_iso.CreateTempMedia(".mp4"));
        _players[0].RaiseFirstFrame();

        _now += TimeSpan.FromSeconds(10); manager.EnsureHostsAlive(); _ui.Drain();

        Assert.Equal(4, _players.Count); // nouvel essai : lecteurs recréés
    }

    // Revue du 2026-12-12 : Retirer pendant l'attente laissait la surveillance à 1 s pour toujours.
    [Fact]
    public void Clear_WhileWaitingForFirstFrame_StopsWaiting()
    {
        var manager = Manager();
        manager.Load(_iso.CreateTempMedia(".mp4"));
        manager.Clear();

        for (var i = 0; i < 5; i++) manager.EnsureHostsAlive();
        _now += TimeSpan.FromSeconds(10); manager.EnsureHostsAlive(); _ui.Drain();

        Assert.Equal(TimeSpan.FromSeconds(30), manager.WatchdogInterval);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Video_WithFirstFrame_IsNeverReportedLate()
    {
        var manager = Manager();
        manager.Load(_iso.CreateTempMedia(".mp4"));
        _players[0].RaiseFirstFrame();

        _now += TimeSpan.FromMinutes(5); manager.EnsureHostsAlive(); _ui.Drain();

        Assert.Empty(_errors);
        Assert.Single(_players);
    }

    [Fact]
    public void Load_Image_PosesIt_WithoutAnyPlayer()
    {
        var image = Image(Png);

        Manager().Load(image);

        Assert.Equal([image], _posed);
        Assert.Empty(_players);
    }

    [Fact]
    public void Load_FileThatIsNotAnImage_ReportsAnError_AndPosesNothing()
    {
        var fake = Image("pas une image"u8.ToArray(), ".jpg");

        Manager().Load(fake);
        _ui.Drain();

        Assert.Empty(_posed);
        Assert.Contains(Path.GetFileName(fake), Assert.Single(_errors));
    }

    // Après la recoupure d'un diaporama relancé, l'image de Wallflow doit revenir.
    [Fact]
    public void Resync_Image_IsPosedAgain()
    {
        var image = Image(Png);
        var manager = Manager();
        manager.Load(image);

        manager.Resync();

        Assert.Equal([image, image], _posed);
    }

    [Fact]
    public void PlayerError_RecreatesThePlayersOnce_ThenReportsIt()
    {
        Manager().Load("video.mp4");
        var screens = _players.Count;

        _players[^1].Fail();
        _ui.Drain();
        Assert.Empty(_errors);
        Assert.Equal(2 * screens, _players.Count);

        _players[^1].Fail();
        _ui.Drain();
        Assert.Single(_errors);
    }

    // Fichier qui démarre puis échoue à chaque essai : sans borne, les essais ne s'arrêtaient pas.
    [Fact]
    public void PlayerError_AfterAFirstFrame_DoesNotRetryForever()
    {
        Manager().Load("video.mp4");

        for (var i = 0; i < 2; i++)
        {
            _players[^1].Fail();
            _ui.Drain();
        }

        Assert.Single(_errors);
    }

    [Fact]
    public void PlayerError_LongAfterTheLastRetry_IsRetriedAgain()
    {
        Manager().Load("video.mp4");
        _players[^1].Fail();
        _ui.Drain();

        _now += TimeSpan.FromHours(1);
        _players[^1].Fail();
        _ui.Drain();

        Assert.Empty(_errors);
    }

    [Fact]
    public void Watchdog_RecreatesThePlayers_WhenTheHostsAreLost()
    {
        var manager = Manager();
        manager.Load("video.mp4");
        var screens = _players.Count;
        _hostsAlive = false;

        manager.EnsureHostsAlive();

        Assert.Equal(2 * screens, _players.Count);
        Assert.All(_players.Take(screens), p => Assert.True(p.Disposed));
        Assert.Equal("video.mp4", _players[^1].Loaded);
    }

    // Mesuré le 2026-12-12 : diaporama réglé (BackgroundType 2) mais à l'arrêt, image posée (statut 0x1).
    // Le couper effaçait le fond affiché avant que Wallflow ne le note : fond d'origine perdu au Retirer.
    // Seul un diaporama qui défile (0x3) est coupé, à l'Apply comme à la recoupure.
    [Theory]
    [InlineData(2, 0x0, false)]
    [InlineData(2, 0x1, false)]
    [InlineData(2, 0x3, true)]
    [InlineData(0, 0x0, false)]
    public void Slideshow_IsCutOnlyWhileItScrolls(int mode, int status, bool scrolls)
    {
        _slideshow = (mode, status);
        var manager = Manager();

        var captured = manager.PauseSlideshowIfActive();
        var recut = manager.EnsureSlideshowPaused();

        Assert.Equal(scrolls ? 1 : 0, _cuts);
        Assert.Equal(scrolls, captured is not null);
        Assert.Equal(scrolls, recut);
        Assert.Equal(scrolls ? 1 : 0, _stops);
    }

    private sealed class QueueContext : SynchronizationContext
    {
        private readonly Queue<Action> _queue = new();
        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue(() => d(state));
        public void Drain() { while (_queue.Count > 0) _queue.Dequeue()(); }
    }

    private sealed class FakePlayer : IScreenPlayer
    {
        public event Action<string>? PlaybackError;
        public event Action? FirstFrame;
        public void RaiseFirstFrame() => FirstFrame?.Invoke();
        public Action? OnDispose { get; set; }
        public string? Loaded { get; private set; }
        public bool Disposed { get; private set; }
        public void Fail() => PlaybackError?.Invoke("illisible");
        public void Load(string path) => Loaded = path;
        public void Pause() { }
        public void Resume() { }
        public void ApplyVideoFit(string fit) { }
        public void ApplyLoop(bool loop) { }
        public void ApplySpeed(double speed) { }
        public void Dispose() { Disposed = true; OnDispose?.Invoke(); }
    }
}
