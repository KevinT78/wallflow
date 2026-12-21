using System.IO;
using Xunit;

namespace Wallflow.Tests;

public class WallpaperCacheTests
{
    [Fact]
    public void PruneOrphans_DeletesMp4NotMatchingAnyActivePath()
    {
        using var iso = new TestIsolation();
        WallpaperCache.Disabled = false;
        var active = iso.CreateTempMedia(".gif");
        var evicted = iso.CreateTempMedia(".gif");
        Directory.CreateDirectory(WallpaperCache.DirOverride!);
        var activeCache = WallpaperCache.CachePathFor(active);
        var orphanCache = WallpaperCache.CachePathFor(evicted);
        File.WriteAllBytes(activeCache, []);
        File.WriteAllBytes(orphanCache, []);

        WallpaperCache.PruneOrphans([active]);

        Assert.True(File.Exists(activeCache));
        Assert.False(File.Exists(orphanCache));
    }

    [Fact]
    public void PruneOrphans_IgnoresInFlightConversions()
    {
        using var iso = new TestIsolation();
        WallpaperCache.Disabled = false;
        Directory.CreateDirectory(WallpaperCache.DirOverride!);
        var tmp = Path.Combine(WallpaperCache.DirOverride!, Guid.NewGuid() + ".tmp.mp4");
        File.WriteAllBytes(tmp, []);

        WallpaperCache.PruneOrphans([]);

        Assert.True(File.Exists(tmp)); // pas encore promue en .mp4 final : pas un orphelin
    }

    [Fact]
    public void PruneOrphans_WhenDisabled_DoesNothing()
    {
        using var iso = new TestIsolation(); // Disabled = true par défaut
        Directory.CreateDirectory(WallpaperCache.DirOverride!);
        var orphan = Path.Combine(WallpaperCache.DirOverride!, "orphan.mp4");
        File.WriteAllBytes(orphan, []);

        WallpaperCache.PruneOrphans([]);

        Assert.True(File.Exists(orphan));
    }

    [Fact]
    public void PruneOrphans_StaleSourceKey_DeletesOldCacheForStillRecentPath()
    {
        // Fichier source modifié depuis la conversion (issue #22) : l'ancienne clé (chemin+taille+date)
        // ne correspond plus à celle recalculée pour le même chemin, donc l'ancien .mp4 est orphelin.
        using var iso = new TestIsolation();
        WallpaperCache.Disabled = false;
        var path = iso.CreateTempMedia(".gif");
        Directory.CreateDirectory(WallpaperCache.DirOverride!);
        var staleCache = Path.Combine(WallpaperCache.DirOverride!, "stale-key.mp4");
        File.WriteAllBytes(staleCache, []); // simule une conversion pour une version antérieure du fichier

        WallpaperCache.PruneOrphans([path]); // même chemin, mais la clé actuelle ne matche pas "stale-key"

        Assert.False(File.Exists(staleCache));
    }

    [Fact]
    public void FindFfmpegIn_IgnoresFfmpegFromPath()
    {
        // Un ffmpeg.exe déposé dans un dossier du PATH serait lancé à chaque conversion de GIF :
        // seul celui livré à côté de l'exe compte (docs/securite-a-implementer.md §2).
        var appDir = Path.Combine(Path.GetTempPath(), "WallflowTests_App_" + Guid.NewGuid());
        var planted = Path.Combine(Path.GetTempPath(), "WallflowTests_Path_" + Guid.NewGuid());
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(planted);
        File.WriteAllBytes(Path.Combine(planted, "ffmpeg.exe"), []);
        var prevPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", planted + ";" + prevPath);

            Assert.Null(WallpaperCache.FindFfmpegIn(appDir));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", prevPath);
            Directory.Delete(appDir, true);
            Directory.Delete(planted, true);
        }
    }

    [Fact]
    public void ConvertAsync_ConvertsGifInFolderWithSpaces()
    {
        // Vraie conversion : prouve que les arguments passés un par un à ffmpeg restent valides
        // avec un chemin à espaces et apostrophe.
        // simplification volontaire : sans lib/ffmpeg.exe (binaire hors dépôt), le test ne vérifie
        // rien, à revoir si les tests tournent un jour en CI sans les binaires.
        if (WallpaperCache.FindFfmpegIn(AppContext.BaseDirectory) is null) return;
        using var iso = new TestIsolation();
        WallpaperCache.Disabled = false;
        var dir = Path.Combine(Settings.DirOverride!, "dossier avec espaces");
        Directory.CreateDirectory(dir);
        var gif = Path.Combine(dir, "mon fond d'écran.gif");
        using (var bmp = new System.Drawing.Bitmap(4, 4))
            bmp.Save(gif, System.Drawing.Imaging.ImageFormat.Gif);
        string? converted = null;
        using var done = new ManualResetEventSlim();

        WallpaperCache.ConvertAsync(gif, p => { converted = p; done.Set(); });

        Assert.True(done.Wait(TimeSpan.FromSeconds(60)), "conversion non terminée en 60 s");
        Assert.Equal(WallpaperCache.CachePathFor(gif), converted);
        Assert.True(new FileInfo(converted!).Length > 0);
    }

    [Fact]
    public async Task ConvertAsync_FailureWhileShowingTheResult_IsNotAConversionFailure()
    {
        if (WallpaperCache.FindFfmpegIn(AppContext.BaseDirectory) is null) return; // cf. test précédent
        using var iso = new TestIsolation();
        WallpaperCache.Disabled = false;
        var gif = iso.CreateTempMedia(".gif");
        using (var bmp = new System.Drawing.Bitmap(4, 4))
            bmp.Save(gif, System.Drawing.Imaging.ImageFormat.Gif);
        var failed = false;

        await WallpaperCache.ConvertAsync(gif, _ => throw new InvalidOperationException("hôte introuvable"), () => failed = true);

        Assert.False(failed);
    }

    [Fact]
    public void FindFfmpegIn_ReturnsFfmpegNextToExe()
    {
        var appDir = Path.Combine(Path.GetTempPath(), "WallflowTests_App_" + Guid.NewGuid());
        Directory.CreateDirectory(appDir);
        var local = Path.Combine(appDir, "ffmpeg.exe");
        File.WriteAllBytes(local, []);
        try { Assert.Equal(local, WallpaperCache.FindFfmpegIn(appDir)); }
        finally { Directory.Delete(appDir, true); }
    }
}
