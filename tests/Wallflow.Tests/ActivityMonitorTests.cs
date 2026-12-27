using System.Runtime.InteropServices;
using Xunit;

namespace Wallflow.Tests;

public class ActivityMonitorTests
{
    private static readonly WallpaperHost.RECT Screen = new() { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };

    // Matrice attendu/vu : couvre les cinq cas Win32 réels de DesktopObscured. La colonne
    // "fenêtrée ne met PAS en pause" (WindowedDoesNotObscure) est celle qui attrape une détection
    // trop permissive — contrôle négatif implicite de la fenêtre maximisée.
    private const int SW_SHOWNORMAL = 1;
    private const int SW_SHOWMAXIMIZED = 3;

    [Fact]
    public void TrueFullscreen_Obscures()
    {
        var window = Screen; // rect == bounds
        Assert.True(ActivityMonitor.IsDesktopObscured(window, Screen, SW_SHOWNORMAL, "Chrome_WidgetWin_1"));
    }

    [Fact]
    public void MaximizedWindow_Obscures_EvenThoughItStopsAtTheWorkArea()
    {
        // Une fenêtre maximisée s'arrête à la zone de travail (barre des tâches visible) :
        // Bottom < écran, donc le seul test géométrique la ratait avant ce fix.
        var window = new WallpaperHost.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
        Assert.True(ActivityMonitor.IsDesktopObscured(window, Screen, SW_SHOWMAXIMIZED, "Chrome_WidgetWin_1"));
    }

    [Fact]
    public void WindowedWindow_DoesNotObscure()
    {
        var window = new WallpaperHost.RECT { Left = 100, Top = 100, Right = 900, Bottom = 700 };
        Assert.False(ActivityMonitor.IsDesktopObscured(window, Screen, SW_SHOWNORMAL, "Chrome_WidgetWin_1"));
    }

    [Fact]
    public void Progman_NeverObscures_EvenIfGeometricallyFullscreen()
    {
        Assert.False(ActivityMonitor.IsDesktopObscured(Screen, Screen, SW_SHOWNORMAL, "Progman"));
    }

    [Fact]
    public void WorkerW_NeverObscures_EvenIfMaximized()
    {
        // WorkerW est la classe du host Win32 de Wallflow lui-même (WallpaperHost.CreateHostFor) :
        // sans ce garde-fou, l'app se mettrait en pause à cause de sa propre fenêtre hôte.
        Assert.False(ActivityMonitor.IsDesktopObscured(Screen, Screen, SW_SHOWMAXIMIZED, "WorkerW"));
    }

    [Fact]
    public void ShellTrayWnd_NeverObscures_EvenIfMaximized()
    {
        Assert.False(ActivityMonitor.IsDesktopObscured(Screen, Screen, SW_SHOWMAXIMIZED, "Shell_TrayWnd"));
    }

    [Theory]
    [InlineData(1, (byte)0, true)]   // Windows 11 24H2, standard : SystemStatusFlag peut y rester à 0
    [InlineData(2, (byte)0, true)]   // Windows 11 24H2, économies élevées
    [InlineData(0, (byte)1, true)]   // Windows plus ancien, sur batterie : aucun état notifié
    [InlineData(0, (byte)0, false)]  // désactivé, quel que soit le mode d'alimentation choisi
    [InlineData(0, null, false)]     // lecture impossible : ne jamais figer le fond pour ça
    public void EnergySaver_PausesOnlyWhenWindowsSaysItIsOn(int notified, byte? flag, bool expected)
    {
        Assert.Equal(expected, ActivityMonitor.IsEnergySaverOn(notified, flag));
    }

    [Theory]
    [InlineData(4, 2, 2)]
    [InlineData(0, 2, null)]  // aucune donnée annoncée : ne pas lire au-delà
    public void PowerSetting_IsReadOnlyWhenWindowsSentAValue(int length, int value, int? expected)
    {
        // POWERBROADCAST_SETTING : GUID sur 16 octets, longueur, puis les données.
        var setting = Marshal.AllocHGlobal(24);
        try
        {
            Marshal.Copy(new byte[24], 0, setting, 24);
            Marshal.WriteInt32(setting, 16, length);
            Marshal.WriteInt32(setting, 20, value);
            Assert.Equal(expected, ActivityMonitor.ReadPowerSetting(setting));
        }
        finally { Marshal.FreeHGlobal(setting); }
        Assert.Null(ActivityMonitor.ReadPowerSetting(IntPtr.Zero));
    }

    [Fact]
    public void EnergySaverFlag_IsReadFromTheRealWindows()
    {
        // Un champ décalé dans le struct Win32 renverrait par exemple le pourcentage de batterie, sans
        // aucune erreur : seules les valeurs 0 et 1 sont documentées.
        Assert.True(ActivityMonitor.ReadEnergySaverFlag() is 0 or 1);
    }
}
