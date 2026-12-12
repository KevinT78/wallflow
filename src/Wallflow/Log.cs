using System.IO;

namespace Wallflow;

/// <summary>
/// Journalisation minimale, sans dépendance : un fichier texte rotatif par jour dans
/// %LOCALAPPDATA%\Wallflow\logs. Tous les chemins best-effort du produit (COM diaporama,
/// ffmpeg, lecteur vidéo) y tracent leurs échecs — seuls endroits où l'app n'a pas d'autre voix.
/// Thread-safe (lock), ne jette jamais : un échec d'écriture ne doit pas casser l'appelant.
/// Isolation des tests : Enabled coupe toute écriture (aucun DirOverride ici — inutile puisque
/// Enabled=false empêche déjà tout accès disque, y compris pour PruneOldLogs).
/// </summary>
public static class Log
{
    /// <summary>Coupe toute écriture. Isolation des tests uniquement.</summary>
    public static bool Enabled { get; set; } = true;

    private static readonly object Gate = new();

    private static string Dir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wallflow", "logs");

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warn(string message) => Write("WARN", message, null);

    /// <summary>Supprime les logs quotidiens plus vieux que <paramref name="keepDays"/> — jamais fait
    /// jusqu'ici malgré la mention "rotatif" en doc. Appelé une fois au démarrage (AppService ctor),
    /// pas à chaque écriture.</summary>
    public static void PruneOldLogs(int keepDays = 14)
    {
        if (!Enabled || !Directory.Exists(Dir)) return;
        try
        {
            var cutoff = DateTime.Now.AddDays(-keepDays);
            foreach (var file in Directory.EnumerateFiles(Dir, "wallflow-*.log"))
                if (File.GetLastWriteTime(file) < cutoff)
                    File.Delete(file);
        }
        catch (Exception) { /* best-effort, comme le reste de Log */ }
    }

    private static void Write(string level, string message, Exception? ex)
    {
        if (!Enabled) return;
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}";
        if (ex != null) line += Environment.NewLine + ex;

        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(Path.Combine(Dir, $"wallflow-{DateTime.Now:yyyyMMdd}.log"), line + Environment.NewLine);
            }
        }
        catch (Exception)
        {
            // Un log qui échoue ne doit jamais casser l'appelant (best-effort, comme le reste).
        }
    }
}
