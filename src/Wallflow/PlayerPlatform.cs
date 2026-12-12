using System.Windows.Forms;

namespace Wallflow;

/// <summary>Ce que PlayerManager demande à un lecteur d'écran.</summary>
public interface IScreenPlayer : IDisposable
{
    event Action<string>? PlaybackError;
    void Load(string path);
    void Pause();
    void Resume();
    void ApplyVideoFit(string fit);
    void ApplyLoop(bool loop);
    void ApplySpeed(double speed);

    /// <summary>La première image du fichier chargé est prête.</summary>
    event Action? FirstFrame;
}

/// <summary>Les appels de PlayerManager qui touchent au vrai bureau : remplacés dans les tests.</summary>
public sealed class PlayerPlatform
{
    public Func<Screen, (IntPtr Host, IScreenPlayer Player)> Create { get; init; } = screen =>
    {
        var host = WallpaperHost.CreateHostFor(screen);
        try { return (host, new VideoPlayer(host)); }
        catch { WallpaperHost.DestroyHost(host); throw; } // pas de lecteur : ne pas laisser l'hôte
    };
    public Func<IReadOnlyList<Screen>> Screens { get; init; } = () => Screen.AllScreens;
    public Action<IntPtr> DestroyHost { get; init; } = WallpaperHost.DestroyHost;
    public Action<IntPtr, bool> ShowHost { get; init; } = WallpaperHost.ShowHost;
    public Func<IReadOnlyList<IntPtr>, bool> HostsAlive { get; init; } = WallpaperHost.HostsAlive;
    public Func<string, string, bool> ShowImage { get; init; } = WallpaperHost.ShowImage;
    public Action<string> SetImageFit { get; init; } = WallpaperHost.SetImageFit;
    public Func<DateTime> Now { get; init; } = () => DateTime.UtcNow;
    public Action RestoreDesktop { get; init; } = WallpaperHost.RestoreDesktop;
    public Func<(int Mode, int Status)> ReadSlideshow { get; init; } = WallpaperHost.ReadSlideshow;
    public Func<SlideshowSnapshot?> CutSlideshow { get; init; } = WallpaperHost.CutSlideshow;
    public Func<bool> StopSlideshow { get; init; } = WallpaperHost.StopSlideshow;
}
