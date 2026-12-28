using System.IO;
using System.Windows.Threading;
using Xunit;

namespace Wallflow.Tests;

public class AppServiceTests
{
    [Fact]
    public void ActiveWallpaper_ReflectsCurrentWallpaper_AndClearsOnRemove()
    {
        using var iso = new TestIsolation();
        var svc = new AppService(new FakePlayerManager());
        var file =iso.CreateTempMedia(".mp4");

        svc.Apply(file);
        Assert.Equal(file, svc.ActiveWallpaper);

        svc.RemoveWallpaper();
        Assert.Null(svc.ActiveWallpaper);
    }

    [Fact]
    public void Constructor_PushesSettingsToPlayerManager()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager();
        _ = new AppService(pm);

        Assert.NotNull(pm.LastApplied);
    }

    [Fact]
    public void ApplyPlaybackSettings_PropagatesToPlayerManager()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager();
        var svc = new AppService(pm);
        svc.Settings.Speed = 1.5;
        svc.ApplyPlaybackSettings();

        Assert.Equal(1.5, pm.LastApplied?.Speed);
    }

    [Fact]
    public void ApplyPlaybackSettings_WithoutSave_PropagatesButDoesNotPersist()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager();
        var svc = new AppService(pm);
        svc.Settings.Speed = 1.5;
        svc.ApplyPlaybackSettings(save: false);

        Assert.Equal(1.5, pm.LastApplied?.Speed); // appliqué aux players à chaud
        Assert.Equal(1.0, Settings.Load().Speed); // mais rien d'écrit sur le disque (défauts)
    }

    [Fact]
    public void RemoveWallpaper_ClearsPlayersAndForgetsLastWallpaper()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager();
        var svc = new AppService(pm);
        svc.Settings.LastWallpaper = @"C:\fake\wallpaper.gif";

        svc.RemoveWallpaper();

        Assert.Null(svc.Settings.LastWallpaper);
        Assert.True(pm.Cleared);
    }

    [Fact]
    public void Constructor_WithNoLastWallpaper_NeverCallsLoad()
    {
        // Décision B : "retiré" = LastWallpaper absent. Dossier temp tout neuf → pas de
        // settings.json → LastWallpaper == null au démarrage → aucun Load ne doit partir.
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager();
        _ = new AppService(pm);

        Assert.False(pm.LoadCalled);
    }

    [Fact]
    public void RemoveFromRecents_RemovesEntry_Persists_AndNotifies()
    {
        using var iso = new TestIsolation();
        var svc = new AppService(new FakePlayerManager());
        var a =iso.CreateTempMedia(".mp4");
        var b =iso.CreateTempMedia(".mp4");
        svc.Apply(a);
        svc.Apply(b);
        var notified = false;
        svc.StateChanged += () => notified = true;

        svc.RemoveFromRecents(a);

        Assert.DoesNotContain(a, svc.Recents);
        Assert.True(notified);
        Assert.DoesNotContain(a, Settings.Load().Recents); // persisté
    }

    [Fact]
    public void RemoveFromRecents_MatchesPathCaseInsensitively()
    {
        using var iso = new TestIsolation();
        var svc = new AppService(new FakePlayerManager());
        var a =iso.CreateTempMedia(".mp4");
        svc.Apply(a);

        svc.RemoveFromRecents(a.ToUpperInvariant()); // chemins Windows insensibles à la casse

        Assert.Empty(svc.Recents);
    }

    [Fact]
    public void RemoveFromRecents_ActiveEntry_LeavesPlayersAndCurrentWallpaperUntouched()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager();
        var svc = new AppService(pm);
        var a =iso.CreateTempMedia(".mp4");
        svc.Apply(a); // a devient le wallpaper actif

        svc.RemoveFromRecents(a);

        Assert.DoesNotContain(a, svc.Recents); // retiré de la grille
        Assert.Equal(a, svc.ActiveWallpaper);  // mais continue de jouer
        Assert.False(pm.Cleared);              // players intouchés
    }

    [Fact]
    public void Constructor_UnderTestIsolation_NeverTouchesRunRegistryKey()
    {
        using var iso = new TestIsolation();
        const string runPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runPath);
        var before = key?.GetValue("Wallflow");

        _ = new AppService(new FakePlayerManager()); // AutoStart=true par défaut → écrirait testhost.exe

        using var after = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runPath);
        Assert.Equal(before, after?.GetValue("Wallflow"));
    }

    // Diaporama + GIF en premier fond : le couper avant la fin de la conversion laisse le bureau noir.
    [Fact]
    public void Gif_AsFirstWallpaper_LeavesTheSlideshowRunningWhileConverting()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap };
        var svc = new AppService(pm);

        svc.Apply(iso.CreateTempMedia(".gif"));

        Assert.Equal(0, pm.PauseSlideshowCalls);
    }

    [Fact]
    public void Image_OverAnImage_NeverRecordsOursAsTheOriginal()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager(); // première capture illisible
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".png"));
        pm.DesktopToReturn = new DesktopSnapshot("notre-image.png", 4);

        svc.Apply(iso.CreateTempMedia(".jpg"));

        Assert.Null(svc.Settings.DesktopSnapshot);
    }

    // Windows réécrit son dossier Themes : un fond rangé là doit être copié à part.
    [Theory]
    [InlineData("TranscodedWallpaper")]
    [InlineData(null)] // fichier d'origine disparu du disque
    public void KeepAside_CopiesWhatWindowsWouldOverwrite(string? themesFile)
    {
        using var iso = new TestIsolation();
        var root = Path.GetDirectoryName(iso.CreateTempMedia(".mp4"))!;
        var themes = Directory.CreateDirectory(Path.Combine(root, "Themes")).FullName;
        File.WriteAllText(Path.Combine(themes, "TranscodedWallpaper"), "fond d'avant");
        var image = themesFile is null ? Path.Combine(root, "disparu.jpg") : Path.Combine(themes, themesFile);

        var (kept, _) = WallpaperHost.KeepAside(image, themes, Path.Combine(root, "garde"), "fond-origine");

        Assert.Equal(Path.Combine(root, "garde", "fond-origine.jpg"), kept);
        Assert.Equal("fond d'avant", File.ReadAllText(kept));
    }

    [Fact]
    public void KeepAside_LeavesAnOrdinaryImageWhereItIs()
    {
        using var iso = new TestIsolation();
        var image = iso.CreateTempMedia(".png");
        var root = Path.GetDirectoryName(image)!;

        Assert.Equal(image, WallpaperHost.KeepAside(image, Path.Combine(root, "Themes"), Path.Combine(root, "garde"), "x").Image);
    }

    // Reproduit le 2026-12-12 : fond d'origine supprimé du disque après la pose d'une image par Wallflow.
    // Windows l'affichait encore avant Wallflow ; le Retirer doit le rendre, depuis la copie faite à la capture.
    [Fact]
    public void OriginalDeletedAfterCapture_ItsCopyIsWhatGetsRestored()
    {
        using var iso = new TestIsolation();
        var image = iso.CreateTempMedia(".png");
        File.WriteAllText(image, "mon fond");
        var root = Path.GetDirectoryName(image)!;
        var (noted, backup) = WallpaperHost.KeepAside(image, Path.Combine(root, "Themes"), Path.Combine(root, "garde"), "fond-origine");
        var snapshot = new DesktopSnapshot(noted, 4, null, backup);

        File.Delete(image);

        var restored = snapshot.Restore(_ => true);
        Assert.NotNull(restored);
        Assert.Equal("mon fond", File.ReadAllText(restored));
    }

    // Lu le 2026-12-12 : l'original existe encore mais Windows le refuse (OneDrive hors connexion,
    // fichier en ligne seulement). La copie faite à la capture doit être essayée avant d'abandonner.
    [Fact]
    public void OriginalRefusedByWindows_ItsCopyIsTriedNext()
    {
        using var iso = new TestIsolation();
        var image = iso.CreateTempMedia(".png");
        var backup = iso.CreateTempMedia(".jpg");
        var tried = new List<string>();

        var restored = new DesktopSnapshot(image, 4, null, backup).Restore(p => { tried.Add(p); return p == backup; });

        Assert.Equal([image, backup], tried);
        Assert.Equal(backup, restored);
    }

    // Revue du 2026-12-12 : la copie de l'image de l'Utilisateur restait dans le dossier de Wallflow
    // après le Retirer. Supprimée une fois le fond rendu, sauf si Windows l'affiche depuis elle.
    [Fact]
    public void BackupIsDeletedOnceRestored_UnlessItIsWhatWindowsShows()
    {
        var snapshot = new DesktopSnapshot(@"C:\Images\fond.jpg", 4, null, @"C:\Wallflow\fond-origine.jpg");

        Assert.Equal(@"C:\Wallflow\fond-origine.jpg", snapshot.BackupToDelete([@"C:\Images\fond.jpg"], @"C:\Wallflow"));
        Assert.Null(snapshot.BackupToDelete([@"C:\Wallflow\fond-origine.jpg"], @"C:\Wallflow"));
        Assert.Null(new DesktopSnapshot(@"C:\Images\fond.jpg", 4).BackupToDelete([@"C:\Images\fond.jpg"], @"C:\Wallflow"));
        // Revue du 2026-12-12 : la copie est lue dans settings.json ; un chemin hors du dossier de
        // Wallflow (fichier modifié à la main ou par un tiers) ne doit jamais être supprimé.
        Assert.Null(new DesktopSnapshot("", 0, null, @"C:\Users\Me\Documents\cv.docx").BackupToDelete([""], @"C:\Wallflow"));
        // Relecture : même dans le dossier de Wallflow, seules ses copies (fond-origine*.jpg) partent,
        // et une valeur vide ou invalide ne fait pas planter le Retirer.
        Assert.Null(new DesktopSnapshot("", 0, null, @"C:\Wallflow\settings.json").BackupToDelete([""], @"C:\Wallflow"));
        Assert.Null(new DesktopSnapshot(@"C:\Images\fond.jpg", 4, null, "").BackupToDelete([@"C:\Images\fond.jpg"], @"C:\Wallflow"));
        Assert.Null(new DesktopSnapshot(@"C:\Images\fond.jpg", 4, null, "\0").BackupToDelete([@"C:\Images\fond.jpg"], @"C:\Wallflow"));
    }

    private static readonly DesktopSnapshot Original = new(@"C:\Users\Me\Pictures\mon-fond.jpg", 4);

    [Fact]
    public void Image_ThenVideo_ThenRemove_GivesTheOriginalDesktopBack()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { DesktopToReturn = Original };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".png"));
        Assert.Equal(Original, Settings.Load().DesktopSnapshot); // noté et écrit (survit à un crash)
        pm.DesktopToReturn = new DesktopSnapshot("notre-image.png", 4);
        svc.Apply(iso.CreateTempMedia(".jpg")); // ne doit pas devenir « le fond d'origine »
        svc.Apply(iso.CreateTempMedia(".mp4"));

        svc.RemoveWallpaper();

        Assert.Equal(Original, pm.Restored);
        Assert.Null(Settings.Load().DesktopSnapshot);
        Assert.True(pm.Calls.IndexOf("Clear") < pm.Calls.IndexOf("RestoreDesktop"));
    }

    [Fact]
    public void Image_ThenQuit_GivesTheOriginalDesktopBack()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { DesktopToReturn = Original };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".bmp"));

        svc.Shutdown();

        Assert.Equal(Original, pm.Restored);
    }

    [Fact]
    public void Video_NeverTouchesTheNativeDesktop()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { DesktopToReturn = Original };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));

        svc.RemoveWallpaper();

        Assert.Null(pm.Restored);
        Assert.DoesNotContain("Capture", pm.Calls);
    }

    [Fact]
    public void Slideshow_ThenImage_ThenRemove_RestartsTheSlideshowAfterTheImage()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { DesktopToReturn = Original, SlideshowToReturn = Snap };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".png"));

        svc.RemoveWallpaper();

        Assert.Equal(Snap, pm.LastResumed);
        Assert.Equal(Original, pm.Restored);
    }

    [Fact]
    public void UnreadableFile_GoesBackToThePreviousWallpaper()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager();
        var svc = new AppService(pm);
        var good = iso.CreateTempMedia(".mp4");
        var bad = iso.CreateTempMedia(".mkv");
        svc.Apply(good);
        svc.Apply(bad);
        string? message = null;
        svc.PlaybackError += m => message = m;

        pm.RaisePlaybackError("illisible");
        pm.RaisePlaybackError("illisible"); // second écran : ne doit rien défaire de plus

        Assert.Equal(good, svc.ActiveWallpaper);
        Assert.Equal(good, pm.Loaded[^1]);
        Assert.Equal(3, pm.Loaded.Count);
        Assert.False(pm.Cleared);
        Assert.Equal("illisible", message);
    }

    [Fact]
    public void UnreadableFirstWallpaper_IsRemoved()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager();
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mkv"));

        pm.RaisePlaybackError("illisible");

        Assert.Null(svc.ActiveWallpaper);
        Assert.True(pm.Cleared);
    }

    [Theory]
    [InlineData(".gif")]
    [InlineData(".webp")]
    public void Animation_NotYetConverted_KeepsThePreviousWallpaper(string extension)
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager();
        var svc = new AppService(pm);
        var video = iso.CreateTempMedia(".mp4");
        svc.Apply(video);
        var animation = iso.CreateTempMedia(extension);

        svc.Apply(animation);

        Assert.Equal([video], pm.Loaded);
        Assert.Equal(animation, svc.ActiveWallpaper);
    }

    private static readonly SlideshowSnapshot Snap = new(@"C:\Users\Me\Pictures\Slides", 600000, true);

    [Fact]
    public void Apply_FirstWallpaper_CapturesSlideshowOnce()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap };
        var svc = new AppService(pm); // dossier temp neuf → LastWallpaper null → pas d'Apply au ctor

        svc.Apply(iso.CreateTempMedia(".mp4")); // transition aucun Wallpaper actif → actif

        Assert.Equal(1, pm.PauseSlideshowCalls);
    }

    [Fact]
    public void Constructor_RestoringLastWallpaper_CapturesSlideshow()
    {
        // Bug de restauration : au démarrage, Settings.LastWallpaper est déjà non-null (persisté)
        // alors qu'aucun Wallpaper n'est encore affiché. La transition aucun→actif doit quand même
        // couper le diaporama — sinon le Shutdown précédent l'a relancé et il repique le wallpaper.
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap };
        var file = iso.CreateTempMedia(".mp4");
        new Settings { LastWallpaper = file }.Save(); // settings.json persisté simulant une session passée

        _ = new AppService(pm); // le ctor restaure file → transition aucun→actif

        Assert.Equal(1, pm.PauseSlideshowCalls);
        Assert.Equal(Snap, Settings.Load().SlideshowSnapshot); // capture persistée, restauration possible
    }

    [Fact]
    public void Constructor_RestoringLastWallpaper_ThenRemove_RestoresSlideshow()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap };
        var file = iso.CreateTempMedia(".mp4");
        new Settings { LastWallpaper = file }.Save();

        var svc = new AppService(pm);
        Assert.Equal(1, pm.PauseSlideshowCalls); // capture à la restauration

        svc.RemoveWallpaper();

        Assert.Equal(1, pm.ResumeSlideshowCalls); // et restauration symétrique au retrait
        Assert.Equal(Snap, pm.LastResumed);
    }

    [Fact]
    public void Apply_ImageChangeWhileActive_DoesNotRecapture()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap };
        var svc = new AppService(pm);

        svc.Apply(iso.CreateTempMedia(".mp4")); // transition → capture
        svc.Apply(iso.CreateTempMedia(".mp4")); // Wallpaper déjà actif → pas de recapture

        Assert.Equal(1, pm.PauseSlideshowCalls);
    }

    [Fact]
    public void SlideshowRearmedDuringSession_IsCutAgain()
    {
        // La coupure est posée une seule fois, à la transition aucun→actif. Elle tient (vérifié
        // live : Enable(false) a tenu 4 ticks), mais rien n'empêche un tiers de la défaire —
        // panneau Personnalisation, autre app. Sans re-coupure, le flash périodique revient et
        // ne repart plus jusqu'au prochain redémarrage de l'app.
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));

        svc.EnsureSlideshowStillPaused(); // un réglage du bureau a changé

        Assert.Equal(1, pm.EnsureSlideshowPausedCalls);
    }

    [Fact]
    public void SlideshowRecut_RebuildsTheHosts()
    {
        // Enable() fait réémettre le WorkerW par Explorer : sans Resync derrière, les fenêtres hôtes
        // sont orphelines et le bureau vire au noir — le garde-fou tuerait le wallpaper qu'il protège.
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap, RecutReturns = true };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));

        svc.EnsureSlideshowStillPaused();

        Assert.Equal(1, pm.ResyncCalls);
    }

    [Fact]
    public void SlideshowAlreadyCut_DoesNotRebuildTheHosts()
    {
        // Cas nominal : rien à recouper, donc aucun WorkerW recréé — pas de Resync gratuit,
        // qui coûterait un teardown complet des players à chaque réglage du bureau modifié.
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap, RecutReturns = false };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));

        svc.EnsureSlideshowStillPaused();

        Assert.Equal(0, pm.ResyncCalls);
    }

    [Fact]
    public void SlideshowRearmed_AfterRemoveWallpaper_IsLeftAlone()
    {
        // Plus de Wallpaper affiché : le diaporama appartient de nouveau à l'Utilisateur.
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));
        svc.RemoveWallpaper();

        svc.EnsureSlideshowStillPaused();

        Assert.Equal(0, pm.EnsureSlideshowPausedCalls);
    }

    [Fact]
    public void SlideshowNotRunning_NothingIsCutNorRebuilt()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = null };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));

        svc.EnsureSlideshowStillPaused();

        Assert.Equal(0, pm.ResyncCalls);
        Assert.Null(svc.Settings.SlideshowSnapshot);
    }

    // Diaporama à l'arrêt à l'Apply (rien à couper), relancé ensuite : il défilait sous la vidéo
    // jusqu'à la fermeture (mesuré 3 fois sur 3 le 2026-12-12).
    [Fact]
    public void SlideshowStartedAfterApply_IsCapturedCut_AndResumedOnRemove()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = null };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));
        pm.SlideshowToReturn = Snap; // il se met à défiler

        svc.EnsureSlideshowStillPaused();

        Assert.Equal(1, pm.ResyncCalls);
        Assert.Equal(Snap, Settings.Load().SlideshowSnapshot);
        svc.RemoveWallpaper();
        Assert.Equal(Snap, pm.LastResumed);
    }

    [Fact]
    public void Apply_NothingToCut_KeepsThePersistedSnapshot()
    {
        // PauseSlideshowIfActive renvoie null quand il n'y a rien à couper : ça ne doit pas effacer
        // le snapshot persisté d'une session crashée — issue 008 défaite en silence sinon.
        using var iso = new TestIsolation();
        var file = iso.CreateTempMedia(".mp4");
        new Settings { LastWallpaper = file, SlideshowSnapshot = Snap }.Save(); // session précédente crashée
        var pm = new FakePlayerManager { SlideshowToReturn = null };            // capture ratée

        var svc = new AppService(pm); // le ctor restaure file → transition aucun→actif

        Assert.Equal(Snap, svc.Settings.SlideshowSnapshot);
        Assert.Equal(Snap, Settings.Load().SlideshowSnapshot); // et toujours persisté

        svc.RemoveWallpaper();
        Assert.Equal(1, pm.ResumeSlideshowCalls); // le diaporama de l'Utilisateur repart quand même
        Assert.Equal(Snap, pm.LastResumed);
    }

    [Fact]
    public void Apply_WithFreshCapture_ReplacesThePersistedSnapshot()
    {
        // L'inverse : une capture réelle doit bien remplacer l'ancienne, sinon un snapshot périmé
        // survivrait indéfiniment.
        var newer = new SlideshowSnapshot(@"C:\Users\Me\Pictures\Autres", 900000, false);
        using var iso = new TestIsolation();
        var file = iso.CreateTempMedia(".mp4");
        new Settings { LastWallpaper = file, SlideshowSnapshot = Snap }.Save();
        var pm = new FakePlayerManager { SlideshowToReturn = newer };

        var svc = new AppService(pm);

        Assert.Equal(newer, svc.Settings.SlideshowSnapshot);
    }

    [Fact]
    public void RemoveWallpaper_RestoresCapturedSlideshow()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));

        svc.RemoveWallpaper();

        Assert.Equal(1, pm.ResumeSlideshowCalls);
        Assert.Equal(Snap, pm.LastResumed);
    }

    [Fact]
    public void RemoveWallpaper_WithNoSlideshowActive_RestoresNothing()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = null }; // diaporama inactif à l'Apply
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));

        svc.RemoveWallpaper();

        Assert.Equal(0, pm.ResumeSlideshowCalls);
    }

    [Fact]
    public void RemoveWallpaper_ForgetsSnapshot_NoDoubleRestore()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));

        svc.RemoveWallpaper();
        svc.RemoveWallpaper(); // plus de capture en mémoire → pas de seconde restauration

        Assert.Equal(1, pm.ResumeSlideshowCalls);
    }

    [Fact]
    public void RemoveWallpaper_WithStaleSnapshot_RestoresAndClears()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager();
        var svc = new AppService(pm);

        svc.Settings.SlideshowSnapshot = Snap; // simule un crash : snapshot persisté mais perdu en mémoire

        svc.RemoveWallpaper();

        Assert.Equal(1, pm.ResumeSlideshowCalls);
        Assert.Equal(Snap, pm.LastResumed);
        Assert.Null(svc.Settings.SlideshowSnapshot);
    }

    [Fact]
    public void Shutdown_RestoresCapturedSlideshow()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));

        svc.Shutdown();

        Assert.Equal(1, pm.ResumeSlideshowCalls);
        Assert.Equal(Snap, pm.LastResumed);
    }

    // Bug réel (2026-12-05) : dossier du diaporama déplacé depuis la capture → la relance échoue
    // en silence et l'Utilisateur se retrouve avec un bureau vide après Quitter ou Retirer.
    [Theory]
    [InlineData("Shutdown")]
    [InlineData("RemoveWallpaper")]
    public void SlideshowFolderGone_FallsBackToStillImage_AndTellsTheUser(string action)
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager
        {
            SlideshowToReturn = Snap, ResumeSucceeds = false,
            FallbackToReturn = @"C:\Windows\Web\Wallpaper\Windows\img0.jpg",
        };
        var svc = new AppService(pm);
        string? warning = null;
        svc.SlideshowRestoreFailed += m => warning = m;
        svc.Apply(iso.CreateTempMedia(".mp4"));

        if (action == "Shutdown") svc.Shutdown(); else svc.RemoveWallpaper();

        Assert.Equal(1, pm.FallbackCalls);
        Assert.NotNull(warning);
        Assert.Contains(Snap.FolderPath, warning);
        Assert.Contains("img0.jpg", warning);
    }

    // Vérif live du 2026-12-05 : l'image de secours était posée PUIS effacée par la restauration
    // du bureau qui suit la destruction des players (repeint du fond enregistré → fond vidé → noir).
    // Et le message, modal, laissait tourner le recoupage du diaporama pendant que l'app se croyait
    // encore active. Le secours doit venir après le démontage, le message tout à la fin.
    [Theory]
    [InlineData("Shutdown", "Dispose")]
    [InlineData("RemoveWallpaper", "Clear")]
    public void SlideshowFolderGone_FallbackComesAfterTeardown_AndMessageLast(string action, string teardown)
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap, ResumeSucceeds = false, RecutReturns = true };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));
        pm.Calls.Clear();
        // Ce qu'une boîte de message modale laisse passer : un changement de réglage du bureau.
        svc.SlideshowRestoreFailed += _ => svc.EnsureSlideshowStillPaused();

        if (action == "Shutdown") svc.Shutdown(); else svc.RemoveWallpaper();

        Assert.Equal([teardown, "Fallback"], pm.Calls);
        Assert.Equal(0, pm.EnsureSlideshowPausedCalls); // le diaporama n'est plus recoupé
    }

    // Vérif live du 2026-12-05 (2e essai) : diaporama déjà cassé au lancement → coupé mais dossier
    // non capturé → au Quitter, aucune trace pour le relancer ni poser de secours → bureau noir.
    [Fact]
    public void SlideshowCutWithoutKnownFolder_AtQuit_FallsBackAndWarns()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager
        {
            SlideshowToReturn = SlideshowSnapshot.FolderNotCaptured, ResumeSucceeds = false,
            FallbackToReturn = @"C:\Windows\Web\Wallpaper\Windows\img0.jpg",
        };
        var svc = new AppService(pm);
        string? warning = null;
        svc.SlideshowRestoreFailed += m => warning = m;
        svc.Apply(iso.CreateTempMedia(".mp4"));

        svc.Shutdown();

        Assert.Equal(1, pm.FallbackCalls);
        Assert.NotNull(warning);
        Assert.DoesNotContain("«  »", warning); // pas de chemin vide dans le message
        Assert.Contains("img0.jpg", warning);
    }

    [Fact]
    public void Apply_CutWithoutKnownFolder_KeepsTheGoodPersistedSnapshot()
    {
        using var iso = new TestIsolation();
        var file = iso.CreateTempMedia(".mp4");
        new Settings { LastWallpaper = file, SlideshowSnapshot = Snap }.Save(); // session précédente crashée
        var pm = new FakePlayerManager { SlideshowToReturn = SlideshowSnapshot.FolderNotCaptured };

        var svc = new AppService(pm);

        Assert.Equal(Snap, svc.Settings.SlideshowSnapshot);
    }

    // Plantage live du 2026-12-05 (journal .NET) : pendant l'arrêt des lecteurs, l'attente du fil
    // mpv laisse passer les événements Windows ; la fermeture de la fenêtre déclenche la pause auto,
    // qui écrit dans un lecteur à moitié détruit → AccessViolation, l'app meurt avant de rendre le fond.
    [Fact]
    public void Shutdown_MonitorEventDuringTeardown_DoesNotTouchPlayers()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap, ResumeSucceeds = false };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));
        pm.OnDispose = () => svc.SimulateMonitorShouldPauseChanged(true);
        var pausesBefore = pm.PauseAllCalls;

        svc.Shutdown();

        Assert.Equal(pausesBefore, pm.PauseAllCalls);
        Assert.Equal(1, pm.FallbackCalls);
    }

    // Revue 2026-12-05 : le secours passe désormais après le démontage ; un démontage qui lève ne
    // doit pas l'empêcher, sinon le bureau reste vide (invariant « jamais noir » de REVIEW.md).
    [Theory]
    [InlineData("Shutdown")]
    [InlineData("RemoveWallpaper")]
    public void TeardownThrows_SlideshowStillRestored(string action)
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".mp4"));
        pm.TeardownThrows = true;

        if (action == "Shutdown") svc.Shutdown(); else svc.RemoveWallpaper();

        Assert.Equal(1, pm.ResumeSlideshowCalls);
    }

    // Revue 2026-12-05 : une trace « coupé sans dossier » laissée par une session plantée ne doit pas
    // survivre à une session où plus aucun diaporama n'est coupé — sinon le Quitter suivant
    // écraserait le fond fixe choisi entre-temps par l'Utilisateur.
    [Fact]
    public void Apply_NothingToCut_DropsAStaleFolderNotCapturedMarker()
    {
        using var iso = new TestIsolation();
        var file = iso.CreateTempMedia(".mp4");
        new Settings { LastWallpaper = file, SlideshowSnapshot = SlideshowSnapshot.FolderNotCaptured }.Save();
        var pm = new FakePlayerManager { SlideshowToReturn = null };

        var svc = new AppService(pm);

        Assert.Null(svc.Settings.SlideshowSnapshot);
    }

    // Relance après un plantage : le diaporama est encore réglé mais coupé, il reste à rendre.
    [Fact]
    public void Apply_SlideshowStillSetButStopped_KeepsTheFolderNotCapturedMarker()
    {
        using var iso = new TestIsolation();
        var file = iso.CreateTempMedia(".mp4");
        new Settings { LastWallpaper = file, SlideshowSnapshot = SlideshowSnapshot.FolderNotCaptured }.Save();

        var svc = new AppService(new FakePlayerManager { SlideshowToReturn = null, SlideshowCut = true });

        Assert.Equal(SlideshowSnapshot.FolderNotCaptured, svc.Settings.SlideshowSnapshot);
    }

    [Fact]
    public void SlideshowResumes_NoFallback_NoWarning()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap };
        var svc = new AppService(pm);
        var warned = false;
        svc.SlideshowRestoreFailed += _ => warned = true;
        svc.Apply(iso.CreateTempMedia(".mp4"));

        svc.Shutdown();

        Assert.Equal(0, pm.FallbackCalls);
        Assert.False(warned);
    }

    [Fact]
    public void RemoveFromRecents_LeavesSlideshowUntouched()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { SlideshowToReturn = Snap };
        var svc = new AppService(pm);
        var a =iso.CreateTempMedia(".mp4");
        svc.Apply(a);

        Assert.Equal(1, pm.PauseSlideshowCalls); // aucune capture en plus
        Assert.Equal(0, pm.ResumeSlideshowCalls); // aucune restauration
    }

    [Fact]
    public void PlaybackError_ForwardedFromPlayerManager()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager();
        var svc = new AppService(pm);
        string? received = null;
        svc.PlaybackError += message => received = message;

        pm.RaisePlaybackError("Format non décodable");

        Assert.Equal("Format non décodable", received);
    }

    [Fact]
    public void GridKey_ChangesWithOrdering()
    {
        Assert.NotEqual(AppService.GridKey(["a", "b"], null), AppService.GridKey(["b", "a"], null));
    }

    [Fact]
    public void GridKey_ChangesWithActiveWallpaper()
    {
        Assert.NotEqual(AppService.GridKey(["a"], null), AppService.GridKey(["a"], "a"));
    }

    [Fact]
    public void GridKey_ChangesWithMembership()
    {
        Assert.NotEqual(AppService.GridKey(["a"], null), AppService.GridKey(["a", "b"], null));
    }

    [Fact]
    public void GridKey_IsStableForIdenticalState()
    {
        Assert.Equal(AppService.GridKey(["a", "b"], "a"), AppService.GridKey(["a", "b"], "a"));
    }

    [Fact]
    public void Apply_EvictingBeyondTenRecents_PrunesEvictedWallpaperCache()
    {
        using var iso = new TestIsolation();
        WallpaperCache.Disabled = false;
        var svc = new AppService(new FakePlayerManager());
        var evicted = iso.CreateTempMedia(".mp4");
        svc.Apply(evicted);
        Directory.CreateDirectory(WallpaperCache.DirOverride!);
        var evictedCache = WallpaperCache.CachePathFor(evicted);
        File.WriteAllBytes(evictedCache, []);

        for (var i = 0; i < 10; i++)
            svc.Apply(iso.CreateTempMedia(".mp4")); // pousse "evicted" hors des 10 récents

        Assert.False(File.Exists(evictedCache));
    }

    [Fact]
    public void RemoveFromRecents_PrunesItsCache()
    {
        using var iso = new TestIsolation();
        WallpaperCache.Disabled = false;
        var svc = new AppService(new FakePlayerManager());
        var a = iso.CreateTempMedia(".mp4");
        svc.Apply(a);
        Directory.CreateDirectory(WallpaperCache.DirOverride!);
        var cache = WallpaperCache.CachePathFor(a);
        File.WriteAllBytes(cache, []);

        svc.RemoveFromRecents(a);

        Assert.False(File.Exists(cache));
    }

    [Fact]
    public void Apply_StillRecentWallpaperCache_NeverPruned()
    {
        using var iso = new TestIsolation();
        WallpaperCache.Disabled = false;
        var svc = new AppService(new FakePlayerManager());
        var a = iso.CreateTempMedia(".mp4");
        svc.Apply(a);
        Directory.CreateDirectory(WallpaperCache.DirOverride!);
        var cache = WallpaperCache.CachePathFor(a);
        File.WriteAllBytes(cache, []);

        svc.Apply(iso.CreateTempMedia(".mp4")); // second Apply : re-déclenche PruneOrphans

        Assert.True(File.Exists(cache)); // "a" toujours dans les récents → jamais purgé
    }

    [Fact]
    public void BuildWakeTaskArgs_Enabled_CreatesTaskOnResumeFromHibernation()
    {
        var args = string.Join(" ", AppService.BuildWakeTaskArgs(@"C:\Wallflow\wallflow.exe", enabled: true));

        Assert.Contains("/create", args);
        Assert.Contains("Wallflow_WakeRelaunch", args);
        Assert.Contains(@"C:\Wallflow\wallflow.exe", args);
        Assert.Contains("--tray", args);
        // --wake-relaunch : App.OnStartup ne réveille pas la fenêtre d'une instance déjà active
        // pour ce lancement précis (sinon chaque sortie de veille rouvrirait l'UI sans raison).
        Assert.Contains("--wake-relaunch", args);
        // Power-Troubleshooter EventID 1 = système sorti de veille/veille prolongée (System log).
        Assert.Contains("Microsoft-Windows-Power-Troubleshooter", args);
        Assert.Contains("EventID=1", args);
    }

    [Fact]
    public void BuildWakeTaskArgs_Enabled_QuotesExeInsideTaskCommand()
    {
        // Un chemin avec espaces doit rester un seul programme dans la commande enregistrée.
        var args = AppService.BuildWakeTaskArgs(@"C:\Program Files\Wallflow\wallflow.exe", enabled: true);

        var tr = args[Array.IndexOf(args, "/tr") + 1];
        Assert.Equal("\"C:\\Program Files\\Wallflow\\wallflow.exe\" --tray --wake-relaunch", tr);
    }

    [Fact]
    public void SettingsSaveFailed_RaisedWhenSettingsCannotBeWritten()
    {
        using var iso = new TestIsolation();
        var svc = new AppService(new FakePlayerManager());
        var raised = 0;
        svc.SettingsSaveFailed += () => raised++;
        // Un fichier à la place du dossier : Directory.CreateDirectory échoue, comme un disque inaccessible.
        Directory.CreateDirectory(Path.GetDirectoryName(Settings.DirOverride!)!);
        File.WriteAllBytes(Settings.DirOverride!, []);
        try
        {
            svc.SetAutoStart(false);

            Assert.Equal(1, raised);
        }
        finally { File.Delete(Settings.DirOverride!); }
    }

    [Theory]
    [InlineData("Apply")]
    [InlineData("RemoveWallpaper")]
    [InlineData("RemoveFromRecents")]
    [InlineData("SetAutoPauseEnabled")]
    [InlineData("ApplyPlaybackSettings")]
    public void SettingsSaveFailed_RaisedByEveryUserActionThatSaves(string action)
    {
        using var iso = new TestIsolation();
        var media = iso.CreateTempMedia(".mp4");
        var svc = new AppService(new FakePlayerManager());
        var raised = 0;
        svc.SettingsSaveFailed += () => raised++;
        // Un dossier à la place de settings.json : le remplacement final de l'écriture atomique échoue.
        Directory.CreateDirectory(Path.Combine(Settings.DirOverride!, "settings.json"));

        switch (action)
        {
            case "Apply": svc.Apply(media); break;
            case "RemoveWallpaper": svc.RemoveWallpaper(); break;
            case "RemoveFromRecents": svc.RemoveFromRecents(media); break;
            case "SetAutoPauseEnabled": svc.SetAutoPauseEnabled(false); break;
            case "ApplyPlaybackSettings": svc.ApplyPlaybackSettings(); break;
        }

        Assert.Equal(1, raised);
    }

    [Fact]
    public void SettingsSaveFailed_NotRaisedWhenSaveSucceeds()
    {
        using var iso = new TestIsolation();
        var svc = new AppService(new FakePlayerManager());
        var raised = 0;
        svc.SettingsSaveFailed += () => raised++;

        svc.SetAutoStart(false);

        Assert.Equal(0, raised);
        Assert.False(Settings.Load().AutoStart);
    }

    [Fact]
    public void BuildWakeTaskArgs_Disabled_DeletesTask()
    {
        var args = string.Join(" ", AppService.BuildWakeTaskArgs(@"C:\Wallflow\wallflow.exe", enabled: false));

        Assert.Contains("/delete", args);
        Assert.Contains("Wallflow_WakeRelaunch", args);
    }

    // Sans ça, la tâche de réveil relançait à la sortie de veille un Wallflow quitté exprès.
    [Theory]
    [InlineData(false, "/create,/delete")]
    [InlineData(true, "/create")] // fermeture de session : la tâche reste, et schtasks ne la retarde pas
    public void Shutdown_DeletesWakeTaskOnlyWhenUserQuits(bool sessionEnding, string expected)
    {
        using var iso = new TestIsolation();
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var created = new ManualResetEventSlim();
        AppService.Schtasks = args =>
        {
            // Création encore en cours au moment de Quitter : la suppression doit passer après.
            if (args[0] == "/create") Thread.Sleep(200);
            calls.Enqueue(args[0]);
            if (args[0] == "/create") created.Set();
        };
        var svc = new AppService(new FakePlayerManager());

        svc.Shutdown(sessionEnding);
        Assert.True(created.Wait(5000));

        Assert.Equal(expected, string.Join(",", calls));
    }

    // Une première création lente ne doit pas finir après la suppression et remettre la tâche.
    [Fact]
    public void Shutdown_DeletesWakeTaskAfterEveryPendingWrite()
    {
        using var iso = new TestIsolation();
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var started = 0;
        AppService.Schtasks = args =>
        {
            if (Interlocked.Increment(ref started) == 1) Thread.Sleep(400);
            calls.Enqueue(args[0]);
        };
        var svc = new AppService(new FakePlayerManager());
        SpinWait.SpinUntil(() => Volatile.Read(ref started) == 1, 5000);
        svc.SetAutoStart(true); // seconde écriture pendant la première

        svc.Shutdown();
        Thread.Sleep(600);

        Assert.Equal("/create,/create,/delete", string.Join(",", calls));
    }

    // Décocher puis Quitter aussitôt : la suppression lancée par la case doit finir avant la sortie.
    [Fact]
    public void Shutdown_WaitsForPendingWakeTaskWriteWhenAutoStartWasJustDisabled()
    {
        using var iso = new TestIsolation();
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var started = new ManualResetEventSlim();
        AppService.Schtasks = args =>
        {
            started.Set();
            Thread.Sleep(200);
            calls.Enqueue(args[0]);
        };
        var svc = new AppService(new FakePlayerManager());
        Assert.True(started.Wait(5000)); // la création du lancement est partie
        svc.SetAutoStart(false);

        svc.Shutdown();

        Assert.Equal("/create,/delete,/delete", string.Join(",", calls));
    }

    [Fact]
    public void Constructor_RestorationThrows_DoesNotCrash()
    {
        // Contrôle négatif : avant le fix (pas de try/catch autour de la restauration en ctor),
        // ce test lève l'InvalidOperationException hors du constructeur et échoue — la même classe
        // d'échec que WallpaperHost.CreateHostFor après 3 tentatives (bureau noir définitif).
        using var iso = new TestIsolation();
        var file = iso.CreateTempMedia(".mp4");
        new Settings { LastWallpaper = file }.Save();
        var pm = new FakePlayerManager { LoadThrows = true };

        var ex = Record.Exception(() => new AppService(pm));

        Assert.Null(ex);
    }

    [Fact]
    public void SetAutoPauseEnabled_False_LiftsAnActiveAutoPause()
    {
        // Le piège documenté en Phase 3.1 : _autoPause n'est recalculé que sur transition de
        // ShouldPauseChanged. Décocher pendant une pause auto active doit quand même la lever
        // immédiatement, pas seulement au prochain changement d'état du monitor.
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager();
        var svc = new AppService(pm);
        svc.SimulateMonitorShouldPauseChanged(true); // ex. plein écran détecté
        Assert.Equal(1, pm.PauseAllCalls);

        svc.SetAutoPauseEnabled(false);

        Assert.Equal(1, pm.ResumeAllCalls);
    }

    [Fact]
    public void SetAutoPauseEnabled_True_AppliesPauseIfMonitorAlreadyShouldPause()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager();
        var svc = new AppService(pm);
        svc.Settings.AutoPauseEnabled = false;
        svc.SimulateMonitorShouldPauseChanged(true); // état brut déjà "devrait pauser", mais désactivé
        Assert.Equal(0, pm.PauseAllCalls);

        svc.SetAutoPauseEnabled(true);

        Assert.Equal(1, pm.PauseAllCalls);
    }

    // Reproduit le 2026-12-12 : fond d'origine refusé (fichier et copie disparus). La note gardée ne
    // revenait jamais et bloquait les suivantes : le fond choisi ensuite par l'Utilisateur n'était plus noté.
    [Fact]
    public void RemoveWallpaper_WhenTheOriginalDesktopIsRefused_ForgetsIt_AndNotesTheNextOne()
    {
        using var iso = new TestIsolation();
        var pm = new FakePlayerManager { DesktopToReturn = Original, RestoreSucceeds = false };
        var svc = new AppService(pm);
        svc.Apply(iso.CreateTempMedia(".jpg"));

        svc.RemoveWallpaper();

        Assert.Null(Settings.Load().DesktopSnapshot);
        var chosenSince = new DesktopSnapshot(@"C:\Users\Me\Pictures\nouveau-fond.jpg", 4);
        pm.DesktopToReturn = chosenSince;
        svc.Apply(iso.CreateTempMedia(".png"));
        Assert.Equal(chosenSince, Settings.Load().DesktopSnapshot);
    }

    // Mesuré le 2026-12-12 : un diaporama relancé par programme n'émet pas toujours l'événement de réglage
    // du bureau — aucun si le statut était déjà 0x1 (image fixe posée avant la vidéo), et parfois un
    // événement lu à 0x1, 170 ms avant que le diaporama ne défile. Il doit être recoupé quand même.
    [Fact]
    public void SlideshowRearmedWithoutAnyEvent_IsCutAgainByThePeriodicCheck()
    {
        using var iso = new TestIsolation();
        var previous = AppService.SlideshowCheckInterval;
        AppService.SlideshowCheckInterval = TimeSpan.FromMilliseconds(20);
        try
        {
            var pm = new FakePlayerManager { SlideshowToReturn = Snap, RecutReturns = true };
            var svc = new AppService(pm);
            svc.Apply(iso.CreateTempMedia(".mp4"));

            PumpUntil(() => pm.ResyncCalls > 0, TimeSpan.FromSeconds(2)); // aucun événement : seul le temps passe

            Assert.True(pm.EnsureSlideshowPausedCalls > 0);
            Assert.True(pm.ResyncCalls > 0);
        }
        finally { AppService.SlideshowCheckInterval = previous; }
    }

    /// <summary>Fait tourner la file du thread (minuteries comprises) jusqu'à la condition, plafonnée.</summary>
    private static void PumpUntil(Func<bool> done, TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (!done() && DateTime.UtcNow < end)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
    }

    private sealed class FakePlayerManager : IPlayerManager
    {
        public Settings? LastApplied { get; private set; }
        public bool Cleared { get; private set; }
        public bool LoadCalled { get; private set; }
        public List<string> Loaded { get; } = [];
        public bool LoadThrows { get; set; }
        public int PauseAllCalls { get; private set; }
        public int ResumeAllCalls { get; private set; }
        public event Action<string>? PlaybackError;
        public void RaisePlaybackError(string message) => PlaybackError?.Invoke(message);

        // Diaporama Windows (issue 007) : la config renvoyée à la capture, et les compteurs
        // d'appels qui laissent les tests vérifier l'orchestration via le seam IPlayerManager.
        public SlideshowSnapshot? SlideshowToReturn { get; set; }
        public bool SlideshowCut { get; set; }
        public bool IsSlideshowCut() => SlideshowCut;
        public int PauseSlideshowCalls { get; private set; }
        public int ResumeSlideshowCalls { get; private set; }
        public int EnsureSlideshowPausedCalls { get; private set; }
        public int ResyncCalls { get; private set; }
        public bool RecutReturns { get; set; }
        public SlideshowSnapshot? LastResumed { get; private set; }
        public bool ResumeSucceeds { get; set; } = true;
        public string? FallbackToReturn { get; set; }
        public int FallbackCalls { get; private set; }

        public void ApplySettings(Settings settings) => LastApplied = settings;
        public void Load(string path)
        {
            LoadCalled = true;
            Loaded.Add(path);
            if (LoadThrows) throw new InvalidOperationException("host introuvable (simulé)");
        }
        public void PauseAll() => PauseAllCalls++;
        public void ResumeAll() => ResumeAllCalls++;
        public void Rebuild() { }
        public void Resync() => ResyncCalls++;
        public void ResyncLight() { }
        public List<string> Calls { get; } = [];
        public void Clear()
        {
            Cleared = true; Calls.Add("Clear");
            if (TeardownThrows) throw new InvalidOperationException("démontage mpv (simulé)");
        }
        public Action? OnDispose { get; set; }
        public bool TeardownThrows { get; set; }
        public void Dispose()
        {
            Calls.Add("Dispose"); OnDispose?.Invoke();
            if (TeardownThrows) throw new InvalidOperationException("démontage mpv (simulé)");
        }
        public DesktopSnapshot? DesktopToReturn { get; set; }
        public DesktopSnapshot? Restored { get; private set; }
        public DesktopSnapshot? CaptureDesktop() { Calls.Add("Capture"); return DesktopToReturn; }
        public bool RestoreSucceeds { get; set; } = true;
        public bool RestoreSnapshot(DesktopSnapshot snapshot) { Restored = snapshot; Calls.Add("RestoreDesktop"); return RestoreSucceeds; }
        public SlideshowSnapshot? PauseSlideshowIfActive() { PauseSlideshowCalls++; return SlideshowToReturn; }
        public bool ResumeSlideshow(SlideshowSnapshot snapshot) { ResumeSlideshowCalls++; LastResumed = snapshot; return ResumeSucceeds; }
        public string? ShowFallbackWallpaper() { FallbackCalls++; Calls.Add("Fallback"); return FallbackToReturn; }
        public bool EnsureSlideshowPaused() { EnsureSlideshowPausedCalls++; return RecutReturns; }
    }
}
