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

    /// <summary>Émis quand la lecture d'un fichier échoue (fichier corrompu/illisible) — mpv ne
    /// le signale que via playback-error, jamais par le code retour de loadfile.</summary>
    event Action<string>? PlaybackError;

    /// <summary>Coupe le diaporama Windows s'il est actif et retourne sa config capturée, sinon null.</summary>
    SlideshowSnapshot? PauseSlideshowIfActive();

    /// <summary>Relance le diaporama Windows à partir d'une config capturée. Faux s'il n'a pas pu
    /// repartir (dossier déplacé ou supprimé depuis la capture…).</summary>
    bool ResumeSlideshow(SlideshowSnapshot snapshot);

    /// <summary>Pose une image fixe comme fond Windows, pour ne pas laisser un bureau vide quand le
    /// diaporama n'a pas pu repartir. Renvoie le chemin de l'image posée, null si aucune.</summary>
    string? ShowFallbackWallpaper();

    /// <summary>Recoupe le diaporama Windows s'il a été ré-armé depuis la coupure initiale.
    /// Vrai s'il a fallu recouper (donc si quelqu'un l'avait relancé), faux si déjà coupé.</summary>
    bool EnsureSlideshowPaused();
}
