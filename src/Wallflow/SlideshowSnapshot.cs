namespace Wallflow;

/// <summary>
/// Config capturée d'un diaporama Windows natif — juste ce qu'il faut pour le relancer à
/// l'identique (dossier d'images, intervalle, mélange). Record = égalité par valeur (tests).
/// </summary>
public sealed record SlideshowSnapshot(string FolderPath, uint IntervalMs, bool Shuffle)
{
    /// <summary>Diaporama coupé mais config non lue (dossier déjà introuvable au lancement…) :
    /// garde la trace qu'il faudra rendre un fond au Quitter, faute de pouvoir le relancer.</summary>
    public static SlideshowSnapshot FolderNotCaptured { get; } = new("", 0, false);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsFolderKnown => FolderPath.Length > 0;
}
