using System.Diagnostics;
using System.IO;
using System.Windows.Interop;
using System.Windows.Threading;
using Xunit;

namespace Wallflow.Tests;

// Intégration : vrai lecteur Windows sur les fichiers de tools/bench-media, dans une petite fenêtre.
// HEVC et VP9 demandent les extensions vidéo du Microsoft Store sur la machine.
public class VideoPlayerTests
{
    private static string Media(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "tools", "bench-media"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "tools", "bench-media", name);
    }

    // Le lecteur vit sur un thread STA qui pompe ses messages, comme le thread UI de l'app.
    private static void WithPlayer(Action<VideoPlayer> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                using var window = new HwndSource(new HwndSourceParameters("lecteur-test", 320, 180)
                { WindowStyle = unchecked((int)0x90000000), PositionX = 0, PositionY = 0 }); // popup visible
                using var player = new VideoPlayer(window.Handle);
                test(player);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    private static bool PumpUntil(Func<bool> done, double seconds)
    {
        var watch = Stopwatch.StartNew();
        while (!done() && watch.Elapsed.TotalSeconds < seconds)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
        return done();
    }

    private static void LoadAndWaitFirstFrame(VideoPlayer player, string file)
    {
        var ready = false;
        string? error = null;
        player.FirstFrame += () => ready = true;
        player.PlaybackError += message => error = message;
        player.Load(Media(file));
        Assert.True(PumpUntil(() => ready || error != null, 5), $"{file} : pas de première image en 5 s");
        Assert.Null(error);
    }

    [Theory]
    [InlineData("mp4-1080p-reference.mp4")]
    public void Load_ShowsAFirstFrame(string file) => WithPlayer(player => LoadAndWaitFirstFrame(player, file));

    [TheoryNeedsStoreCodecs]
    [InlineData("hevc-reference.mp4")]
    [InlineData("vp9-reference.webm")]
    public void Load_ShowsAFirstFrame_WithStoreCodecs(string file) => WithPlayer(player => LoadAndWaitFirstFrame(player, file));

    [Fact]
    public void Load_UnreadableFile_ReportsPlaybackError_AndTheSamePlayerStillPlays() => WithPlayer(player =>
    {
        string? error = null;
        player.PlaybackError += message => error = message;

        player.Load(Media("av1-illisible.mp4"));

        Assert.True(PumpUntil(() => error != null, 5), "aucune erreur signalée pour un fichier AV1");
        Assert.Contains("av1-illisible.mp4", error);
        error = null;
        LoadAndWaitFirstFrame(player, "court-3s.mp4");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Loop_DecidesWhetherTheVideoStartsOver(bool loop) => WithPlayer(player =>
    {
        player.ApplyLoop(loop);
        LoadAndWaitFirstFrame(player, "court-3s.mp4");

        PumpUntil(() => false, 5);

        Assert.Equal(!loop, player.IsEnded);
        if (!loop)
        {
            Assert.InRange(player.Position, 2.5, 3.2); // arrêtée sur la fin
            player.Pause();
            player.Resume(); // une levée de pause auto ne doit pas la relancer
            PumpUntil(() => false, 1);
            Assert.InRange(player.Position, 2.5, 3.2);
        }
    });

    // Mesurée dans le premier passage de la vidéo (10 s). Une demande à 4× joue à 2× : au-delà,
    // le moteur de Windows reboucle avant la fin puis peut rester figé.
    [TheoryNeedsStoreCodecs]   // charge un fichier VP9
    [InlineData(0.25, 0.25, 4)]
    [InlineData(2.0, 2.0, 4)]
    [InlineData(4.0, 2.0, 4)]
    public void Speed_ScalesThePlayedDuration(double speed, double played, double seconds) => WithPlayer(player =>
    {
        player.ApplySpeed(speed);
        LoadAndWaitFirstFrame(player, "vp9-reference.webm");
        var start = player.Position;
        var watch = Stopwatch.StartNew();

        PumpUntil(() => false, seconds);

        var expected = watch.Elapsed.TotalSeconds * played;
        Assert.InRange(player.Position - start, expected * 0.8, expected * 1.15);
    });

    [Fact]
    public void Pause_HoldsThePosition() => WithPlayer(player =>
    {
        LoadAndWaitFirstFrame(player, "court-3s.mp4");
        player.Pause();
        PumpUntil(() => false, 0.3);
        var held = player.Position;

        PumpUntil(() => false, 1);

        Assert.Equal(held, player.Position, 2);
    });

    // Explorer détruit parfois la fenêtre hôte en pleine lecture : libérer le lecteur plus tard ne
    // doit pas geler l'app.
    [Fact]
    public void Dispose_ReturnsAfterTheHostWindowWasDestroyed()
    {
        const double delay = 35; // le gel n'apparaît qu'après un long moment sans fenêtre
        var returned = new ManualResetEventSlim();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                var window = new HwndSource(new HwndSourceParameters("lecteur-test", 320, 180)
                { WindowStyle = unchecked((int)0x90000000), PositionX = 0, PositionY = 0 });
                var player = new VideoPlayer(window.Handle);
                LoadAndWaitFirstFrame(player, "mp4-1080p-reference.mp4");
                window.Dispose();
                PumpUntil(() => false, delay);
                var release = Stopwatch.StartNew();
                player.Dispose();
                Assert.True(release.Elapsed.TotalSeconds < 1, $"moteur coincé : arrêt en {release.Elapsed.TotalSeconds:F1} s");
                using var other = new HwndSource(new HwndSourceParameters("lecteur-test", 320, 180)
                { WindowStyle = unchecked((int)0x90000000), PositionX = 0, PositionY = 0 });
                using var next = new VideoPlayer(other.Handle);
                LoadAndWaitFirstFrame(next, "court-3s.mp4");
                PumpUntil(() => false, 5); // un moteur resté coincé casse aussi la boucle des suivants
                Assert.InRange(next.Position, 0, 3.2);
                returned.Set();
            }
            catch (Exception ex) { failure = ex; returned.Set(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(returned.Wait(TimeSpan.FromSeconds(delay + 15)), "Dispose n'est jamais revenu");
        Assert.Null(failure);
    }

    // Vidéo portrait 1080×1920 sur écran 1366×768 : les trois cadrages.
    [Fact]
    public void Frame_CoverCrops_FitLetterboxes_FillStretches()
    {
        var cover = VideoPlayer.Frame("cover", 1080, 1920, 1366, 768);
        Assert.Equal((0f, 1f, 768), (cover.Left, cover.Right, cover.Height));
        Assert.Equal(cover.Top, 1 - cover.Bottom, 5); // rogné à parts égales en haut et en bas
        Assert.Equal(0.342f, cover.Top, 3);

        // fit : image à la taille de l'écran, le moteur ajoute les bandes
        Assert.Equal((0f, 0f, 1f, 1f, 1366, 768), VideoPlayer.Frame("fit", 1080, 1920, 1366, 768));
        // fill : image aux proportions de la vidéo, Windows l'étire sur l'écran
        Assert.Equal((0f, 0f, 1f, 1f, 1080, 1920), VideoPlayer.Frame("fill", 1080, 1920, 1366, 768));
    }

    // Capture du 2026-12-12 : vidéo portrait en cover, une colonne noire à x=0 et x=1365. Le moteur
    // rogne sur des pixels entiers et garde les proportions de ce rognage dans l'image produite :
    // rogner 607,2 lignes donne une image un peu plus étroite que l'écran, qu'il borde de noir.
    // Rogné sur des pixels pairs et image aux proportions exactes du rognage, il n'a rien à border.
    [Theory]
    [InlineData(1080, 1920, 1366, 768)]  // portrait sur paysage (la capture)
    [InlineData(1920, 1080, 1366, 768)]  // 16:9 sur un écran presque 16:9
    [InlineData(3840, 1608, 1920, 1080)] // cinémascope : rogné sur les côtés
    [InlineData(720, 1280, 2560, 1080)]  // portrait sur ultra-large
    [InlineData(1920, 1080, 1920, 1080)] // mêmes proportions : rien à rogner
    public void Frame_Cover_CropsWholeEvenPixels_AndMatchesTheirProportions(int vw, int vh, int w, int h)
    {
        var f = VideoPlayer.Frame("cover", vw, vh, w, h);
        double cropX = f.Left * vw, cropY = f.Top * vh;
        Assert.Equal(Math.Round(cropX / 2) * 2, cropX, 2); // marge rognée : pixels entiers et pairs
        Assert.Equal(Math.Round(cropY / 2) * 2, cropY, 2);
        Assert.Equal(1 - f.Right, f.Left, 5);
        Assert.Equal(1 - f.Bottom, f.Top, 5);
        double keptW = vw - 2 * cropX, keptH = vh - 2 * cropY;
        var ratio = keptW / keptH;
        var border = Math.Max(f.Width - f.Height * ratio, f.Height - f.Width / ratio); // bandes, les deux côtés
        Assert.True(border < 1, $"bande noire de {border / 2:F2} px de chaque côté");
        Assert.InRange(f.Width, w * 0.99, w * 1.01); // à peine étiré par Windows sur l'écran
        Assert.InRange(f.Height, h * 0.99, h * 1.01);
    }
}
