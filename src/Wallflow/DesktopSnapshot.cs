using System.IO;

namespace Wallflow;

/// <summary>
/// Fond Windows de l'Utilisateur avant que Wallflow ne pose une image fixe par-dessus : chemin
/// enregistré (vide = couleur unie), position (centré, ajusté…), seulement si les écrans
/// diffèrent l'image de chaque écran, et la copie de l'image faite à la capture.
/// </summary>
public sealed record DesktopSnapshot(string Image, int Position, Dictionary<string, string>? PerMonitor = null, string? Backup = null)
{
    /// <summary>Repose le fond noté via <paramref name="setWallpaper"/> : l'original, puis la copie faite à
    /// la capture s'il a disparu ou si Windows le refuse (OneDrive hors connexion). Faux si rien n'est repris.</summary>
    /// Renvoie le chemin posé, null si rien n'a été repris.
    public string? Restore(Func<string, bool> setWallpaper)
    {
        if (Image.Length == 0) return setWallpaper(Image) ? Image : null; // couleur unie
        // Windows répond « oui » même pour un fichier absent : on le vérifie nous-mêmes.
        if (File.Exists(Image) && setWallpaper(Image)) return Image;
        if (Backup is not null && Backup != Image && File.Exists(Backup) && setWallpaper(Backup)) return Backup;
        return null;
    }

    /// <summary>La copie de secours à supprimer une fois le fond rendu : aucune si Windows affiche
    /// le fond depuis elle (<paramref name="shown"/> : les chemins posés).</summary>
    /// Seulement dans <paramref name="keepDir"/> : le chemin vient de settings.json, un autre fichier ne se supprime jamais.
    /// Et seulement ses copies (fond-origine*.jpg) ; une valeur vide ou invalide ne lève pas.
    public string? BackupToDelete(IEnumerable<string> shown, string keepDir)
    {
        if (Backup is not { Length: > 0 } copy || shown.Contains(copy, StringComparer.OrdinalIgnoreCase)) return null;
        try
        {
            var name = Path.GetFileName(copy);
            return name.StartsWith("fond-origine", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetDirectoryName(Path.GetFullPath(copy)),
                    Path.GetFullPath(keepDir).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                ? copy : null;
        }
        catch (Exception) { return null; } // chemin invalide lu dans settings.json : rien à supprimer
    }
}
