using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Wallflow;

/// <summary>
/// Tout le WinAPI WorkerW vit ici : fait apparaître la fenêtre du shell située derrière
/// les icônes du bureau, et y crée un HWND hôte par écran (dans lequel le lecteur vidéo rend).
/// Technique non documentée par Microsoft — référence : Lively Wallpaper.
/// </summary>
public static class WallpaperHost
{
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string? windowName);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string? windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, string? vparam, uint winIni);

    private const int WS_CHILD = 0x40000000;

    private const uint SPI_SETDESKWALLPAPER = 0x0014;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;

    private static IntPtr _workerW;

    /// <summary>Provoque la création du WorkerW par le shell et le localise. Appelé au démarrage et
    /// avant chaque (re)création de host — le shell peut recréer le WorkerW en cours de vie de l'app.</summary>
    public static void Init()
    {
        // Message non documenté 0x052C : demande à Progman de créer le WorkerW derrière les icônes.
        SendMessageTimeout(FindWindow("Progman", null), 0x052C, 0xD, 0x1, 0, 1000, out _);
        _workerW = FindWorkerW();
    }

    /// <summary>Localise le WorkerW courant SANS demander sa création au shell. Séparé d'Init()
    /// parce que HostsAlive l'appelle en boucle : envoyer 0x052C à Progman à chaque tick de
    /// surveillance reviendrait à secouer le shell en permanence.</summary>
    private static IntPtr FindWorkerW()
    {
        var found = IntPtr.Zero;
        EnumWindows((top, _) =>
        {
            // Le WorkerW cible est le frère qui SUIT la fenêtre contenant SHELLDLL_DefView (les icônes).
            if (FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                found = FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
            return true;
        }, IntPtr.Zero);

        // Win11 24H2 : plus de WorkerW séparé, Progman héberge directement le fond.
        return found != IntPtr.Zero ? found : FindWindow("Progman", null);
    }

    /// <summary>Vrai si tous les hosts sont encore vivants ET enfants du WorkerW COURANT. Le second
    /// test est le seul qui détecte une réémission : Explorer détruit l'ancien WorkerW avec ses
    /// enfants (IsWindow devient faux), mais un handle simplement périmé reste souvent valide tout
    /// en n'étant plus composé à l'écran — même critère que SurvivesShellSettle, sans l'attente.</summary>
    public static bool HostsAlive(IReadOnlyList<IntPtr> hosts)
    {
        if (hosts.Count == 0) return true; // rien à surveiller : pas un état cassé
        var workerW = FindWorkerW();
        return hosts.All(h => h != IntPtr.Zero && IsWindow(h) && GetParent(h) == workerW);
    }

    /// <summary>Crée une fenêtre enfant du WorkerW couvrant l'écran donné. Coordonnées relatives à l'écran virtuel.
    /// Re-localise le WorkerW à chaque appel : le shell peut le recréer (coupe du diaporama, ou
    /// RestoreDesktop() après un Retirer le fond d'écran — SPI_SETDESKWALLPAPER fait réémettre le
    /// WorkerW par Explorer), et un handle périmé reste souvent un HWND valide sur lequel
    /// CreateWindowEx réussit quand même (la fenêtre existe encore, juste plus composée à l'écran) —
    /// d'où un host "créé" dans lequel le lecteur ne peint jamais (ancien lecteur libmpv : « unable to
    /// create window »). Se fier au seul code retour de CreateWindowEx ne détecte donc pas ce cas.</summary>
    public static IntPtr CreateHostFor(Screen screen)
    {
        // Explorer réémet le WorkerW de façon ASYNCHRONE après Enable() ou SPI_SETDESKWALLPAPER.
        // Un host créé dans le WorkerW sortant est donc détruit avec lui quelques ms plus tard :
        // CreateWindowEx réussit, aucune exception, et le lecteur hérite d'une fenêtre morte — d'où
        // un bureau noir. Le succès de
        // CreateWindowEx ne prouve rien ; seule la survie du host après stabilisation le prouve.
        // Coût : ShellSettleMs par tentative sur le thread appelant (UI), donc ~120 ms au cas
        // nominal et ~360 ms au pire. Attente assumée : la réémission est asynchrone et sans
        // signal exploitable, et l'alternative au pire cas est un bureau noir définitif.
        for (var attempt = 1; attempt <= HostCreationAttempts; attempt++)
        {
            Init();
            var hwnd = TryCreateHost(screen);
            if (hwnd != IntPtr.Zero && SurvivesShellSettle(hwnd))
                return hwnd;

            if (hwnd != IntPtr.Zero) DestroyWindow(hwnd); // host mort-né : ne pas le laisser fuir
            Log.Warn($"Host détruit par une réémission du WorkerW — nouvelle tentative ({attempt}/{HostCreationAttempts})");
        }
        throw new InvalidOperationException(
            $"Host introuvable après {HostCreationAttempts} tentatives (Win32 {Marshal.GetLastWin32Error()})");
    }

    // 3 et pas 5 : chaque tentative gèle le thread UI de ShellSettleMs, et le pire cas observé en
    // réel (Retirer → Remettre, trois réémissions enchaînées) s'est résolu en UNE seule reprise.
    private const int HostCreationAttempts = 3;
    private const int ShellSettleMs = 120;

    /// <summary>Laisse Explorer finir sa réémission, puis vérifie que le host ET son WorkerW parent
    /// sont toujours vivants. Coût : une seule attente courte par écran à l'Apply.</summary>
    private static bool SurvivesShellSettle(IntPtr hwnd)
    {
        Thread.Sleep(ShellSettleMs);
        return IsWindow(hwnd) && IsWindow(_workerW) && GetParent(hwnd) == _workerW;
    }

    private static IntPtr TryCreateHost(Screen screen)
    {
        var vs = SystemInformation.VirtualScreen;
        var b = screen.Bounds;
        // Caché : montré par PlayerManager à la première image de sa vidéo (voir ShowHost).
        return CreateWindowEx(0, "Static", null, WS_CHILD,
            b.X - vs.X, b.Y - vs.Y, b.Width, b.Height, _workerW, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Montre ou cache un hôte. Vide, il se peint en gris clair (240, 240, 240) : il reste
    /// caché tant que sa vidéo n'a pas d'image (captures du 2026-12-12, éclair à chaque Retirer et Remettre).</summary>
    public static void ShowHost(IntPtr hwnd, bool show)
    {
        if (hwnd != IntPtr.Zero) ShowWindow(hwnd, show ? SW_SHOWNA : SW_HIDE);
    }

    private const int SW_HIDE = 0;
    private const int SW_SHOWNA = 8;

    public static void DestroyHost(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
    }

    /// <summary>
    /// Repeint le fond natif Windows enregistré. Sans ça, détruire les fenêtres hôtes laisse
    /// le bureau blanc : le fond natif ne réapparaît pas tout seul.
    /// </summary>
    public static void RestoreDesktop() =>
        SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, null, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);

    // ----- Image fixe : posée comme fond Windows natif, sans lecteur -----

    private const string DesktopKey = @"HKEY_CURRENT_USER\Control Panel\Desktop";

    /// <summary>Note le fond actuel avant d'en poser un autre, null si illisible. Si le fichier
    /// d'origine a disparu du disque (Windows l'affiche encore depuis sa copie), c'est cette copie
    /// qu'on garde pour pouvoir le rendre.</summary>
    public static DesktopSnapshot? CaptureDesktop()
    {
        try
        {
            var (image, backup) = Keep(Registry.GetValue(DesktopKey, "WallPaper", "") as string ?? "", "fond-origine");
            var dw = CreateDesktopWallpaper();
            dw.GetPosition(out var position);
            return new DesktopSnapshot(image, (int)position, PerMonitorImages(dw), backup);
        }
        catch (Exception ex) { Log.Warn($"Fond d'origine illisible ({ex.Message})"); return null; }
    }

    private static (string Image, string? Backup) Keep(string image, string name) => KeepAside(image,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Themes"),
        Settings.Dir, name);

    /// <summary>Copie l'image affichée dans <paramref name="keepDir"/> (Backup), pour la rendre même si
    /// l'originale disparaît d'ici le Retirer. Image : le chemin à noter — l'original pour une image
    /// ordinaire, la copie si l'original vit dans le dossier Themes (que Windows réécrit dès qu'un autre
    /// fond est posé) ou a déjà disparu (Windows l'affiche encore depuis TranscodedWallpaper).</summary>
    public static (string Image, string? Backup) KeepAside(string image, string themesDir, string keepDir, string name)
    {
        if (image.Length == 0) return (image, null);
        var exists = File.Exists(image);
        var source = exists ? image : Path.Combine(themesDir, "TranscodedWallpaper");
        if (!File.Exists(source)) return (image, null);
        var copy = Path.Combine(keepDir, name + ".jpg");
        try
        {
            if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(keepDir);
                File.Copy(source, copy, overwrite: true); // une copie rendue au Retirer précédent est déjà en place
            }
        }
        // La copie n'est qu'un secours (OneDrive hors connexion, disque plein) : le chemin reste à noter.
        catch (Exception ex) { Log.Warn($"Copie de secours du fond impossible ({ex.Message})"); return (image, null); }
        var ordinary = exists && !image.StartsWith(themesDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        return (ordinary ? image : copy, copy);
    }

    private static Dictionary<string, string>? PerMonitorImages(IDesktopWallpaper dw)
    {
        dw.GetMonitorDevicePathCount(out var count);
        var images = new Dictionary<string, string>();
        for (uint i = 0; i < count; i++)
        {
            dw.GetMonitorDevicePathAt(i, out var monitor);
            try { dw.GetWallpaper(monitor, out var path); images[monitor] = path; }
            catch (Exception ex) { Log.Warn($"Fond d'un écran illisible ({ex.Message})"); } // écran débranché
        }
        if (images.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2) return null;
        var screen = 0;
        // simplification volontaire : la copie de secours d'un écran n'est pas rendue si son original
        // disparaît (seule l'image commune l'est), à revoir si un cas multi-écran le montre.
        foreach (var monitor in images.Keys.ToList()) images[monitor] = Keep(images[monitor], $"fond-origine-{++screen}").Image;
        return images;
    }

    /// <summary>Pose l'image comme fond Windows. Faux si Windows la refuse.</summary>
    public static bool ShowImage(string path, string fit)
    {
        SetImageFit(fit);
        if (SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, path, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE)) return true;
        Log.Warn($"Image refusée par Windows : {path} (Win32 {Marshal.GetLastWin32Error()})");
        return false;
    }

    /// <summary>Traduit le cadrage de Wallflow en position du fond Windows.</summary>
    public static void SetImageFit(string fit) => SetPosition(fit switch
    {
        "fit" => DESKTOP_WALLPAPER_POSITION.Fit,
        "fill" => DESKTOP_WALLPAPER_POSITION.Stretch,
        _ => DESKTOP_WALLPAPER_POSITION.Fill,
    });

    private static void SetPosition(DESKTOP_WALLPAPER_POSITION position)
    {
        try { CreateDesktopWallpaper().SetPosition(position); }
        catch (Exception ex) { Log.Warn($"Position du fond non appliquée ({ex.Message})"); }
    }

    public static bool RestoreSnapshot(DesktopSnapshot snapshot)
    {
        SetPosition((DESKTOP_WALLPAPER_POSITION)snapshot.Position);
        if (snapshot.PerMonitor is { } monitors)
        {
            try
            {
                var dw = CreateDesktopWallpaper();
                foreach (var (monitor, path) in monitors) dw.SetWallpaper(monitor, path);
                DeleteCopies(snapshot, monitors.Values);
                return true;
            }
            catch (Exception ex) { Log.Warn($"Fond par écran non rendu ({ex.Message})"); }
        }
        if (snapshot.Restore(image => SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, image, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE)) is { } shown)
        {
            DeleteCopies(snapshot, [shown]);
            return true;
        }
        Log.Warn($"Fond d'origine refusé par Windows : {snapshot.Image}, copie {snapshot.Backup ?? "aucune"} (Win32 {Marshal.GetLastWin32Error()})");
        return false;
    }

    /// <summary>Fond rendu : les copies de l'image de l'Utilisateur faites à la capture n'ont plus lieu
    /// de rester dans le dossier de Wallflow, sauf celle que Windows affiche (revue du 2026-12-12).
    /// Gardées si le fond est refusé : ce sont alors les seules traces de son image.</summary>
    private static void DeleteCopies(DesktopSnapshot snapshot, IReadOnlyCollection<string> shown)
    {
        var copies = Directory.Exists(Settings.Dir)
            ? Directory.GetFiles(Settings.Dir, "fond-origine-*.jpg").Where(c => !shown.Contains(c, StringComparer.OrdinalIgnoreCase))
            : [];
        foreach (var copy in snapshot.BackupToDelete(shown, Settings.Dir) is { } backup ? copies.Append(backup) : copies)
        {
            try { File.Delete(copy); }
            catch (Exception ex) { Log.Warn($"Copie du fond d'origine non supprimée ({ex.Message})"); }
        }
    }

    // ----- Diaporama Windows natif via IDesktopWallpaper (COM, dispo depuis Windows 8) -----
    // Couche distincte du WorkerW/RestoreDesktop ci-dessus : ici on touche au RÉGLAGE natif du
    // fond (diaporama on/off), pas au repaint. Non testable unitairement (COM système) — vérifié
    // en live. Best-effort : toute erreur COM est avalée pour ne jamais casser l'Apply du wallpaper.

    // NOTE (mesuré le 2026-12-12, Win10 19045, sonde qui relit GetStatus toutes les 50 ms) : le statut
    // suit l'état réel, y compris pour un diaporama relancé par programme (SetSlideshow + Enable(true)) :
    // 0x3 quand il défile, 0x0 après Enable(false), 0x1 après la pose d'une image fixe — BackgroundType
    // reste alors à 2 alors que rien ne défile. Enable(false) efface Control Panel\Desktop\WallPaper
    // dans tous les cas : couper un diaporama qui ne défile pas efface le fond affiché. La NOTE du
    // 2026-07-19 (« GetStatus reste DSS_ENABLED en programmatique ») ne se reproduit plus.

    /// <summary>Mode du fond (BackgroundType : 0 image, 1 couleur, 2 diaporama) et état du diaporama
    /// (GetStatus), lus tels quels. Statut 0 si illisible ou hors mode diaporama : rien ne sera coupé.</summary>
    public static (int Mode, int Status) ReadSlideshow()
    {
        var mode = Registry.GetValue(WallpapersKey, "BackgroundType", 0) is int t ? t : 0;
        if (mode != 2) return (mode, 0);
        try
        {
            CreateDesktopWallpaper().GetStatus(out var status);
            return (mode, (int)status);
        }
        catch (Exception ex) { Log.Warn($"État du diaporama illisible ({ex.Message})"); return (mode, 0); }
    }

    /// <summary>
    /// Capture la config du diaporama (dossier + intervalle + mélange) puis coupe le défilement via
    /// Enable(false). La décision de couper est prise avant, sur l'état lu (PlayerManager). Retourne la
    /// config, FolderNotCaptured si coupé sans config lisible, null si rien n'a pu être coupé.
    /// </summary>
    public static SlideshowSnapshot? CutSlideshow()
    {
        IDesktopWallpaper dw;
        try { dw = CreateDesktopWallpaper(); }
        catch (Exception ex) { Log.Warn($"CutSlideshow : impossible de créer IDesktopWallpaper ({ex.Message})"); return null; }

        // Capture best-effort : dossier/intervalle servent à restaurer plus tard. Son échec ne doit
        // PAS empêcher de couper le défilement — le vrai but est de stopper le flicker, pas de capturer.
        SlideshowSnapshot? snapshot = null;
        try
        {
            dw.GetSlideshow(out var items);
            items.GetItemAt(0, out var item);
            item.GetDisplayName(SIGDN_FILESYSPATH, out var folder);
            dw.GetSlideshowOptions(out var options, out var tick);
            snapshot = new SlideshowSnapshot(folder, tick, (options & DESKTOP_SLIDESHOW_OPTIONS.DSO_SHUFFLEIMAGES) != 0);
        }
        catch (Exception ex) { Log.Warn($"CutSlideshow : capture ratée ({ex.Message})"); /* capture ratée : on coupe quand même le défilement ci-dessous */ }

        var cut = false;
        try { dw.Enable(false); cut = true; } // coupe le défilement (status → 0, plus de tick) — toujours tenté
        catch (Exception ex) { Log.Warn($"CutSlideshow : coupure du défilement échouée ({ex.Message})"); /* best-effort : ni capture ni coupure plutôt qu'un Apply cassé */ }

        // Coupé sans config lisible : on le dit à l'appelant, qui devra rendre un fond au Quitter.
        // Pas coupé du tout : rien à rendre, le diaporama de l'Utilisateur tourne encore.
        return snapshot ?? (cut ? SlideshowSnapshot.FolderNotCaptured : null);
    }

    /// <summary>Vrai si l'état du diaporama dit qu'il défile : bits DSS_ENABLED ET DSS_SLIDESHOW (0x3).
    /// 0x2 seul (réglé, arrêté, relevé le 2026-12-12) ne défile pas.</summary>
    public static bool IsSlideshowRunning(int status) =>
        (status & (int)(DESKTOP_SLIDESHOW_STATE.DSS_ENABLED | DESKTOP_SLIDESHOW_STATE.DSS_SLIDESHOW))
        == (int)(DESKTOP_SLIDESHOW_STATE.DSS_ENABLED | DESKTOP_SLIDESHOW_STATE.DSS_SLIDESHOW);

    /// <summary>Recoupe le défilement (Enable(false)), sans capture. Faux si la coupure a échoué.</summary>
    public static bool StopSlideshow()
    {
        try { CreateDesktopWallpaper().Enable(false); return true; }
        catch (Exception ex) { Log.Warn($"Recoupure du diaporama échouée ({ex.Message})"); return false; }
    }

    /// <summary>Relance le diaporama Windows à l'identique depuis une config capturée. Faux si le
    /// diaporama n'a pas pu repartir — l'appelant pose alors une image de secours.</summary>
    public static bool ResumeSlideshow(SlideshowSnapshot snapshot)
    {
        // Contrôle explicite : un chemin vide serait interprété par le shell comme le Bureau.
        // File.Exists : un diaporama d'images choisies une à une capture un fichier, pas un dossier.
        if (!Directory.Exists(snapshot.FolderPath) && !File.Exists(snapshot.FolderPath))
        {
            Log.Warn($"ResumeSlideshow : dossier introuvable « {snapshot.FolderPath} »");
            return false;
        }
        try
        {
            var dw = CreateDesktopWallpaper();
            var iidItem = typeof(IShellItem).GUID;
            SHCreateItemFromParsingName(snapshot.FolderPath, IntPtr.Zero, ref iidItem, out var shellItem);
            var iidArray = typeof(IShellItemArray).GUID;
            SHCreateShellItemArrayFromShellItem(shellItem, ref iidArray, out var array);
            dw.SetSlideshow(array);
            var options = snapshot.Shuffle ? DESKTOP_SLIDESHOW_OPTIONS.DSO_SHUFFLEIMAGES : 0;
            dw.SetSlideshowOptions(options, snapshot.IntervalMs);
            dw.Enable(true); // réactive le défilement coupé par CutSlideshow
            return true;
        }
        catch (Exception ex)
        {
            // Cas réel (2026-12-05) : dossier du diaporama déplacé depuis la capture → 0x80070002.
            // Enable(true) n'est alors jamais atteint, le diaporama reste coupé et le bureau vide.
            Log.Warn($"ResumeSlideshow échoué pour {snapshot.FolderPath} ({ex.Message})");
            return false;
        }
    }

    private const string WallpapersKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers";

    /// <summary>Pose comme fond Windows une image fixe qui existe encore (voir PickFallbackImage).
    /// Renvoie son chemin, null si aucune n'a pu être posée (le bureau reste alors de couleur unie).</summary>
    public static string? ApplyFallbackWallpaper()
    {
        try { return TryApplyFallbackWallpaper(); }
        catch (Exception ex) { Log.Warn($"Image de secours impossible ({ex.Message})"); return null; }
    }

    private static string? TryApplyFallbackWallpaper()
    {
        var history = Enumerable.Range(0, 5)
            .Select(i => Registry.GetValue(WallpapersKey, $"BackgroundHistoryPath{i}", null) as string)
            .OfType<string>();
        var windowsDefault = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "Web", "Wallpaper", "Windows", "img0.jpg");
        var image = PickFallbackImage(history, File.Exists, Path.GetTempPath(), windowsDefault);
        if (image is null) return null;
        if (SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, image, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE)) return image;
        Log.Warn($"Image de secours refusée par Windows : {image} (Win32 {Marshal.GetLastWin32Error()})");
        return null;
    }

    /// <summary>Choisit l'image de secours : la plus récente de l'historique des fonds Windows qui
    /// existe encore, hors dossier temporaire (des outils y posent des fonds unis jetables), sinon
    /// le fond par défaut de Windows. Null si rien n'existe.</summary>
    public static string? PickFallbackImage(IEnumerable<string> history, Func<string, bool> exists,
        string tempDir, string windowsDefault) =>
        history.FirstOrDefault(p => !p.StartsWith(tempDir, StringComparison.OrdinalIgnoreCase) && exists(p))
        ?? (exists(windowsDefault) ? windowsDefault : null);

    private static IDesktopWallpaper CreateDesktopWallpaper()
    {
        var type = Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD"))
            ?? throw new InvalidOperationException("CLSID_DesktopWallpaper introuvable");
        return (IDesktopWallpaper)Activator.CreateInstance(type)!;
    }

    private const uint SIGDN_FILESYSPATH = 0x80058000;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHCreateShellItemArrayFromShellItem(
        IShellItem psi, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemArray ppv);

    [Flags]
    private enum DESKTOP_SLIDESHOW_STATE { DSS_ENABLED = 0x1, DSS_SLIDESHOW = 0x2, DSS_DISABLED_BY_REMOTE_SESSION = 0x4 }

    [Flags]
    private enum DESKTOP_SLIDESHOW_OPTIONS { DSO_SHUFFLEIMAGES = 0x1 }

    private enum DESKTOP_SLIDESHOW_DIRECTION { DSD_FORWARD = 0, DSD_BACKWARD = 1 }

    private enum DESKTOP_WALLPAPER_POSITION { Center = 0, Tile = 1, Stretch = 2, Fit = 3, Fill = 4, Span = 5 }

    // Vtable IDesktopWallpaper au complet et DANS L'ORDRE : les slots non utilisés doivent
    // exister pour que ceux qu'on appelle tombent au bon offset. Params simplifiés en IntPtr
    // pour les méthodes jamais appelées.
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorID, [MarshalAs(UnmanagedType.LPWStr)] out string wallpaper);
        void GetMonitorDevicePathAt(uint monitorIndex, [MarshalAs(UnmanagedType.LPWStr)] out string monitorID);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID, out RECT displayRect);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(DESKTOP_WALLPAPER_POSITION position);
        void GetPosition(out DESKTOP_WALLPAPER_POSITION position);
        void SetSlideshow(IShellItemArray items);
        void GetSlideshow(out IShellItemArray items);
        void SetSlideshowOptions(DESKTOP_SLIDESHOW_OPTIONS options, uint slideshowTick);
        void GetSlideshowOptions(out DESKTOP_SLIDESHOW_OPTIONS options, out uint slideshowTick);
        void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string monitorID, DESKTOP_SLIDESHOW_DIRECTION direction);
        void GetStatus(out DESKTOP_SLIDESHOW_STATE state);
        void Enable([MarshalAs(UnmanagedType.Bool)] bool enable);
    }

    // Public : réutilisée par ActivityMonitor (GetWindowRect/GetWindowPlacement partagent ce layout)
    // pour éviter une seconde déclaration du même struct P/Invoke.
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppvOut);
        void GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
        void GetPropertyDescriptionList(IntPtr keyType, ref Guid riid, out IntPtr ppv);
        void GetAttributes(int dwAttribFlags, uint sfgaoMask, out uint psfgaoAttribs);
        void GetCount(out uint pdwNumItems);
        void GetItemAt(uint dwIndex, out IShellItem ppsi);
        void EnumItems(out IntPtr ppenumShellItems);
    }
}
