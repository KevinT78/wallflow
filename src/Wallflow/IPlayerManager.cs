namespace Wallflow;

public interface IPlayerManager
{
    void Load(string path);
    void PauseAll();
    void ResumeAll();
    void ApplySettings(Settings settings);
    void Rebuild();
    void Resync();
    void ResyncLight();
    void Clear();
    void Dispose();

    /// <summary>Émis quand la lecture d'un fichier échoue (format sans codec, fichier corrompu),
    /// après le retour du Load fautif.</summary>
    event Action<string>? PlaybackError;

    /// <summary>Note le fond Windows actuel, avant qu'une image fixe ne le remplace.</summary>
    DesktopSnapshot? CaptureDesktop();

    /// <summary>Rend le fond Windows noté par CaptureDesktop. Faux si Windows ne l'a pas repris.</summary>
    bool RestoreSnapshot(DesktopSnapshot snapshot);

    /// <summary>Coupe le diaporama Windows s'il défile et retourne sa config capturée, sinon null.</summary>
    SlideshowSnapshot? PauseSlideshowIfActive();

    /// <summary>Relance le diaporama Windows à partir d'une config capturée. Faux s'il n'a pas pu
    /// repartir (dossier déplacé ou supprimé depuis la capture…).</summary>
    bool ResumeSlideshow(SlideshowSnapshot snapshot);

    /// <summary>Vrai si le diaporama Windows est encore réglé mais coupé (comme Wallflow le laisse),
    /// faux s'il défile, si une image fixe a été posée depuis ou si le fond n'est plus un diaporama.</summary>
    bool IsSlideshowCut();

    /// <summary>Pose une image fixe comme fond Windows, pour ne pas laisser un bureau vide quand le
    /// diaporama n'a pas pu repartir. Renvoie le chemin de l'image posée, null si aucune.</summary>
    string? ShowFallbackWallpaper();

    /// <summary>Recoupe le diaporama Windows s'il a été ré-armé depuis la coupure initiale.
    /// Vrai s'il a fallu recouper (donc si quelqu'un l'avait relancé), faux si déjà coupé.</summary>
    bool EnsureSlideshowPaused();
}
