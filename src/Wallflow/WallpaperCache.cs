using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Wallflow;

/// <summary>
/// Conversion unique GIF/webp → mp4 H.264 en cache (%LOCALAPPDATA%\Wallflow\cache) : le lecteur de
/// Windows ne lit pas ces formats. Les récents et settings gardent le chemin d'origine ;
/// seul le player reçoit le chemin converti. Sans ffmpeg.exe à côté de l'exe (jamais cherché dans le PATH),
/// ou si la conversion échoue : erreur à l'écran et le fond précédent reste. Réconciliation (<see cref="PruneOrphans"/>) après chaque mutation des
/// récents : le dossier de cache ne grossit pas indéfiniment.
/// </summary>
public static class WallpaperCache
{
    /// <summary>Coupe toute conversion. Isolation des tests uniquement (même pattern que
    /// Settings.DirOverride) : sans ça, chaque Apply(.gif) des tests spawnerait un ffmpeg.</summary>
    public static bool Disabled { get; set; }

    /// <summary>Remplace CacheDir. Isolation des tests uniquement (même pattern que Settings.DirOverride).</summary>
    public static string? DirOverride { get; set; }

    private static readonly string[] Convertible = [".gif", ".webp"];

    private static string CacheDir => DirOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wallflow", "cache");

    public static bool IsConvertible(string path) =>
        Convertible.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Chemin du mp4 déjà converti pour ce fichier, ou null (pas convertible, pas encore
    /// converti, ou source modifiée depuis — la clé couvre chemin + taille + date).</summary>
    public static string? TryGet(string path)
    {
        if (Disabled || !IsConvertible(path) || !File.Exists(path)) return null;
        var cached = CachePathFor(path);
        return File.Exists(cached) ? cached : null;
    }

    /// <summary>Convertit en arrière-plan puis appelle onConverted (thread pool) avec le chemin
    /// du mp4, ou onFailed : le lecteur ne sait pas lire l'original.</summary>
    public static Task ConvertAsync(string path, Action<string> onConverted, Action? onFailed = null)
    {
        if (Disabled || !IsConvertible(path) || !File.Exists(path)) return Task.CompletedTask;
        return Task.Run(() =>
        {
            try
            {
                var final = CachePathFor(path);
                Directory.CreateDirectory(CacheDir);
                var tmp = Path.Combine(CacheDir, Guid.NewGuid() + ".tmp.mp4");

                // yuv420p + dimensions paires : exigences de compatibilité des décodeurs matériels.
                var psi = new ProcessStartInfo
                {
                    FileName = FindFfmpegIn(AppContext.BaseDirectory) ?? throw new FileNotFoundException("ffmpeg introuvable"),
                    // ArgumentList, pas une chaîne : chaque argument est échappé par .NET, aucun
                    // chemin ne peut casser la ligne de commande (docs/securite-a-implementer.md §3).
                    ArgumentList =
                    {
                        "-y", "-loglevel", "error", "-i", path, "-pix_fmt", "yuv420p",
                        "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2",
                        "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-movflags", "+faststart", "-an", tmp,
                    },
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                };
                using var proc = Process.Start(psi)!;
                // Lu AVANT WaitForExit : -loglevel error peut remplir le pipe stderr et bloquer
                // ffmpeg s'il n'est consommé qu'après (deadlock classique Process/redirection).
                var stderrTask = proc.StandardError.ReadToEndAsync();
                var exited = proc.WaitForExit(120_000);
                if (!exited)
                {
                    // Un ffmpeg parti en boucle (fichier corrompu, flux infini) survivait sinon à la
                    // fermeture de Wallflow — sans borne, WaitForExit() ne rendait jamais la main.
                    proc.Kill(entireProcessTree: true);
                    Log.Warn($"Conversion tuée après 120s (timeout) : {path}");
                    if (File.Exists(tmp)) File.Delete(tmp);
                    onFailed?.Invoke();
                    return;
                }
                if (proc.ExitCode != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
                {
                    if (proc.ExitCode != 0)
                        Log.Warn($"Conversion échouée ({proc.ExitCode}) : {path} — {stderrTask.Result.Trim()}");
                    if (File.Exists(tmp)) File.Delete(tmp);
                    onFailed?.Invoke();
                    return;
                }

                // Deux conversions simultanées du même fichier : la première gagne, l'autre se jette.
                if (!File.Exists(final)) File.Move(tmp, final);
                else File.Delete(tmp);
                try { onConverted(final); }
                catch (Exception ex) { Log.Warn($"Affichage de {path} converti échoué ({ex.GetType().Name} : {ex.Message})"); }
            }
            catch (Exception ex)
            {
                // Pas de cache : on réessaiera au prochain Apply.
                Log.Warn($"Conversion en cache échouée pour {path} ({ex.Message})");
                onFailed?.Invoke();
            }
        });
    }

    /// <summary>Supprime tout .mp4 du cache qui ne correspond à la clé (chemin+taille+date) d'aucun
    /// wallpaper actif fourni. À appeler après toute mutation qui peut faire sortir un wallpaper des
    /// récents : éviction au-delà de la limite, retrait manuel, purge des sources supprimées au
    /// démarrage. Best-effort par fichier : un verrou (lecture en cours) ne doit pas interrompre la
    /// purge des autres orphelins.</summary>
    public static void PruneOrphans(IEnumerable<string> activePaths)
    {
        if (Disabled || !Directory.Exists(CacheDir)) return;

        var active = activePaths.Where(File.Exists).Select(CachePathFor)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(CacheDir, "*.mp4"))
        {
            // Exclut les conversions en cours (Guid.tmp.mp4) : pas des orphelins, juste pas encore promues.
            if (file.EndsWith(".tmp.mp4", StringComparison.OrdinalIgnoreCase)) continue;
            if (active.Contains(file)) continue;
            try { File.Delete(file); }
            catch (Exception ex) { Log.Warn($"Purge cache orpheline échouée pour {file} ({ex.Message})"); }
        }
    }

    /// <summary>Supprime les .tmp.mp4 restés dans le cache : tout .tmp.mp4 présent AU DÉMARRAGE est
    /// forcément un déchet d'un kill précédent (aucune conversion ne peut être en cours à l'instant
    /// où le process vient de naître) — donc appelé une seule fois, depuis le ctor d'AppService, pas
    /// à chaque écriture comme PruneOrphans (qui, lui, doit épargner les conversions en cours).</summary>
    public static void PruneStaleTmp()
    {
        if (Disabled || !Directory.Exists(CacheDir)) return;
        foreach (var file in Directory.EnumerateFiles(CacheDir, "*.tmp.mp4"))
        {
            try { File.Delete(file); }
            catch (Exception ex) { Log.Warn($"Purge tmp orpheline échouée pour {file} ({ex.Message})"); }
        }
    }

    /// <summary>Chemin de cache attendu pour ce fichier source (clé = chemin+taille+date). Public
    /// pour que <see cref="PruneOrphans"/> et les tests puissent le calculer.</summary>
    public static string CachePathFor(string path)
    {
        var info = new FileInfo(path);
        var key = $"{info.FullName.ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(CacheDir, hash + ".mp4");
    }

    /// <summary>ffmpeg.exe du dossier donné (celui de l'exe en production), ou null. Public pour les tests.</summary>
    public static string? FindFfmpegIn(string appDir)
    {
        var local = Path.Combine(appDir, "ffmpeg.exe");
        // Jamais le PATH : un ffmpeg.exe déposé dans un de ses dossiers serait lancé à chaque
        // conversion (docs/securite-a-implementer.md §2). Sans ffmpeg livré, la conversion échoue avec un message.
        return File.Exists(local) ? local : null;
    }
}
