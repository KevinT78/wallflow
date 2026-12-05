using Xunit;

namespace Wallflow.Tests;

public class WallpaperHostTests
{
    // Seul maillon du watchdog testable hors machine réelle : la recréation des players, elle,
    // demande un vrai WorkerW et un vrai mpv (vérifiée en live). Ce que ce test verrouille, c'est
    // qu'un host perdu est bien signalé comme mort — si HostsAlive renvoyait vrai par défaut, le
    // watchdog ne se déclencherait jamais et le bureau resterait noir sans un mot dans le journal.
    [Fact]
    public void HostsAlive_IsFalse_WhenAnyHostIsNotAWindow()
    {
        Assert.True(WallpaperHost.HostsAlive([]));                       // rien à surveiller ≠ cassé
        Assert.False(WallpaperHost.HostsAlive([IntPtr.Zero]));           // host jamais créé
        Assert.False(WallpaperHost.HostsAlive([new IntPtr(0xDEAD)]));    // handle détruit/invalide
    }

    // Historique réel du 2026-12-05 : images dans un dossier déplacé, plus un fond uni jetable
    // posé par un outil dans le dossier temporaire — à ne jamais reprendre comme fond de secours.
    [Fact]
    public void PickFallbackImage_SkipsMissingAndTempImages_ThenFallsBackToWindowsDefault()
    {
        const string temp = @"C:\Users\Me\AppData\Local\Temp\";
        const string def = @"C:\Windows\Web\Wallpaper\Windows\img0.jpg";
        var onDisk = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { @"C:\Users\Me\AppData\Local\Temp\red.bmp", @"C:\Images\b.png", def };

        Assert.Equal(@"C:\Images\b.png", WallpaperHost.PickFallbackImage(
            [@"C:\Bureau\Fond\a.png", @"C:\Users\Me\AppData\Local\Temp\red.bmp", @"C:\Images\b.png"], onDisk.Contains, temp, def));
        Assert.Equal(def, WallpaperHost.PickFallbackImage([@"C:\Bureau\Fond\a.png"], onDisk.Contains, temp, def));
        Assert.Null(WallpaperHost.PickFallbackImage([], _ => false, temp, def));
    }
}
