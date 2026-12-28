using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Wallflow;

/// <summary>
/// Chef d'orchestre et seul état mutable : wallpaper courant, récents, les deux drapeaux
/// de pause (manuelle / auto — indépendants : lever l'un ne lève jamais l'autre).
/// </summary>
public sealed class AppService
{
    public static readonly string[] SupportedExtensions =
        [".gif", ".webp", ".mp4", ".webm", ".mkv", ".png", ".jpg", ".jpeg", ".bmp"];

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string WakeTaskName = "Wallflow_WakeRelaunch";

    /// <summary>Clé de déduplication de la grille des Récents : changée si et seulement si la liste
    /// des récents ou le wallpaper actif bouge. Les chemins NTFS ne peuvent pas contenir \n ni \0,
    /// donc aucune collision entre états différents.</summary>
    public static string GridKey(IReadOnlyList<string> recents, string? activeWallpaper) =>
        string.Join("\n", recents) + "\0" + activeWallpaper;

    public Settings Settings { get; }
    public event Action? StateChanged;

    /// <summary>Forwardé depuis les players (échec de lecture), après le retour au fond précédent.</summary>
    public event Action<string>? PlaybackError;

    /// <summary>L'écriture de settings.json a échoué : le dernier réglage sera perdu au prochain
    /// démarrage. Émis sur le thread de l'appelant (le thread UI pour toutes les actions actuelles).</summary>
    public event Action? SettingsSaveFailed;

    /// <summary>Le diaporama Windows coupé par Wallflow n'a pas pu repartir (dossier déplacé…) :
    /// message prêt à montrer à l'Utilisateur, avec l'image de secours posée à la place.</summary>
    public event Action<string>? SlideshowRestoreFailed;

    private readonly IPlayerManager _players;
    private readonly ActivityMonitor _monitor;
    private bool _manualPause;
    private bool _autoPause;

    /// <summary>Dernier état brut remonté par le monitor (plein écran/maximisé/verrou/énergie), avant
    /// application du réglage AutoPauseEnabled — recalculé quand ce réglage change en cours de
    /// session (voir SetAutoPauseEnabled), sinon cocher/décocher le toggle pendant une pause auto
    /// ne la lèverait/poserait pas avant le prochain changement d'état du monitor.</summary>
    private bool _lastMonitorShouldPause;

    /// <summary>Vrai dès que les players affichent un Wallpaper dans ce process. Détection runtime de
    /// la transition « aucun Wallpaper actif → actif » — le persisté Settings.LastWallpaper ne l'est
    /// pas : au démarrage, la restauration retrouve un LastWallpaper déjà non-null alors qu'aucun
    /// Wallpaper n'est encore affiché (sinon le diaporama, relancé par le Shutdown précédent, ne
    /// serait jamais recoupé).</summary>
    private bool _wallpaperActive;

    /// <summary>Le diaporama a été coupé (ou il n'y en avait pas) pour l'affichage en cours.</summary>
    private bool _slideshowCut;

    /// <summary>Dernier Apply : le fichier demandé et celui affiché avant lui, pour y revenir si
    /// le nouveau s'avère illisible (l'échec n'arrive qu'après le retour d'Apply).</summary>
    private (string Path, string? Previous)? _lastApply;

    /// <summary>Vrai dès le début de Shutdown : plus aucune réaction aux événements Windows. L'arrêt
    /// des lecteurs peut laisser passer les messages (fermeture de fenêtre → pause
    /// auto) ; toucher alors un lecteur à moitié détruit tuait l'app (AccessViolation, 2026-12-05)
    /// avant qu'elle ait rendu le fond d'écran.</summary>
    private bool _shuttingDown;

    /// <summary>Relit l'état du diaporama Windows à intervalle fixe, en plus de l'événement
    /// UserPreferenceChanged qui ne suffit pas (mesuré le 2026-12-12) : relancé par programme depuis
    /// le statut 0x1 (image fixe posée avant la vidéo), le diaporama n'émet aucun événement ; depuis
    /// 0x0, l'événement arrive parfois avant qu'il ne défile (lu 0x1, puis 0x3 170 ms plus tard).</summary>
    private readonly System.Windows.Threading.DispatcherTimer _slideshowCheck;

    public AppService() : this(new PlayerManager()) { }

    public AppService(IPlayerManager playerManager)
    {
        _players = playerManager;
        _players.PlaybackError += OnPlaybackError;
        Settings = Settings.Load();
        WallpaperCache.PruneOrphans(Settings.Recents); // purge le cache des sources supprimées pendant l'arrêt
        WallpaperCache.PruneStaleTmp(); // .tmp.mp4 présent au démarrage = déchet d'un kill précédent
        Log.PruneOldLogs();
        WriteRunKey();
        WallpaperHost.Init();

        // Champ (pas variable locale) : sinon rien ne racine le délégué WinEvent passé à
        // SetWinEventHook au-delà du DispatcherTimer qui capture indirectement `monitor` — un futur
        // changement de timer le rendrait collectable et le prochain callback système crasherait.
        _monitor = new ActivityMonitor();
        _monitor.ShouldPauseChanged += shouldPause => OnUiThread(() => ApplyMonitorState(shouldPause));

        // Ces événements système arrivent sur des threads système ; PlayerManager n'est pas
        // thread-safe → tout est marshallé vers le thread UI avant de toucher aux players.
        SystemEvents.DisplaySettingsChanged += (_, _) => OnUiThread(_players.Rebuild);
        SystemEvents.PowerModeChanged += (_, e) =>
        {
            // Après une veille, le lecteur peut rester figé : on force un reload du wallpaper courant
            // (replay + réapplication des réglages/pause). ResyncLight garde lecteurs et hosts
            // vivants — un vrai changement d'écrans passe par Rebuild/Resync.
            if (e.Mode == PowerModes.Resume)
                OnUiThread(_players.ResyncLight);
        };

        // Le diaporama coupé à l'Apply peut être ré-armé en cours de session (panneau
        // Personnalisation, app tierce). La coupure elle-même tient — mesuré 4 min / 4 ticks —
        // mais rien ne la repose une fois défaite, et le flash périodique revient alors jusqu'au
        // prochain redémarrage de l'app. Enable() écrit dans Control Panel\Desktop, ce que cet
        // événement signale (vérifié live 2026-08-13 : category=Desktop à chaque Enable) — mais pas
        // toujours à temps ni du tout, d'où aussi la relecture périodique (_slideshowCheck). Le tick du
        // diaporama, lui, reste indétectable (cf. PRD) : on ne détecte pas le repaint, on maintient sa
        // cause coupée.
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.Desktop)
                OnUiThread(EnsureSlideshowStillPaused);
        };
        _slideshowCheck = new System.Windows.Threading.DispatcherTimer { Interval = SlideshowCheckInterval };
        _slideshowCheck.Tick += (_, _) =>
        {
            // Une exception ici serait fatale (Tick → Dispatcher → processus) : Resync peut lever.
            try { EnsureSlideshowStillPaused(); }
            catch (Exception ex) { Log.Warn($"Relecture du diaporama échouée ({ex.GetType().Name} : {ex.Message})"); }
        };
        _slideshowCheck.Start();

        // Mémorise les settings dans le manager avant le premier Load, pour qu'il
        // les applique aux players qu'il créera (sinon défauts du lecteur : muet, 1x, cover).
        _players.ApplySettings(Settings);
        if (Settings.LastWallpaper is { } last && File.Exists(last))
        {
            try
            {
                Log.Info($"Restauration du dernier wallpaper au démarrage : {last}");
                Apply(last);
            }
            // Un host introuvable (InvalidOperationException) ou tout autre échec de restauration
            // ne doit pas empêcher l'app de démarrer (tray, fenêtre) — voir App.OnStartup pour le
            // filet équivalent côté crash non géré.
            catch (Exception ex) { Log.Warn($"Restauration du dernier wallpaper échouée ({ex.GetType().Name} : {ex.Message})"); }
        }
    }

    public bool ManualPause
    {
        get => _manualPause;
        set
        {
            _manualPause = value;
            ApplyPauseState();
            StateChanged?.Invoke();
        }
    }

    /// <summary>Récents dont le fichier existe encore (les supprimés sont purgés à la lecture).</summary>
    public IReadOnlyList<string> Recents => Settings.Recents.Where(File.Exists).ToList();

    /// <summary>Wallpaper actif = wallpaper courant persisté (nul après « Retirer le fond d'écran »). Pas de nouvel état.</summary>
    public string? ActiveWallpaper => Settings.LastWallpaper;

    public bool Apply(string path)
    {
        if (!File.Exists(path) || !SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            return false;
        Log.Info($"Apply : {path}");

        // GIF/WebP encore à convertir : le diaporama ne sera coupé qu'une fois l'animation prête,
        // sinon le bureau reste noir pendant toute la conversion.
        if (!(WallpaperCache.IsConvertible(path) && WallpaperCache.TryGet(path) is null)) PauseSlideshow();

        // Image fixe : noter le fond de l'Utilisateur et l'écrire AVANT de le remplacer (crash).
        // ??= : une image posée par-dessus une autre ne doit pas devenir « le fond d'origine ».
        var oursIsShowing = _wallpaperActive && PlayerManager.IsImage(Settings.LastWallpaper!);
        if (PlayerManager.IsImage(path) && Settings.DesktopSnapshot is null && !oursIsShowing)
        {
            Settings.DesktopSnapshot = _players.CaptureDesktop();
            SaveSettings();
        }

        _lastApply = (path, _wallpaperActive ? Settings.LastWallpaper : null);
        Show(path);
        Settings.LastWallpaper = path;
        Settings.Recents.Remove(path);
        Settings.Recents.Insert(0, path);
        if (Settings.Recents.Count > 10)
            Settings.Recents.RemoveRange(10, Settings.Recents.Count - 10);
        SaveSettings();
        WallpaperCache.PruneOrphans(Settings.Recents);
        _wallpaperActive = true;
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>Coupe le diaporama Windows une fois par affichage, et garde sa config.</summary>
    private void PauseSlideshow()
    {
        // Transition « aucun Wallpaper actif → actif » : coupe le diaporama Windows et garde sa
        // config. Un simple changement d'image (Wallpaper déjà actif) ne redéclenche pas de capture.
        // Détection par état runtime, pas par Settings.LastWallpaper persisté (voir _wallpaperActive).
        // Pas d'affectation sèche : quand PauseSlideshowIfActive a COUPÉ le diaporama mais raté sa
        // capture (GetSlideshow en échec, cf. son try/catch), elle renvoie FolderNotCaptured.
        // Écraser détruirait alors un snapshot persisté encore bon, et le diaporama
        // serait coupé sans plus aucune trace pour le relancer — la résilience au crash de
        // l'issue 008 défaite en silence. Contrepartie assumée : si l'Utilisateur est passé à un
        // fond fixe entre-temps, l'ancien snapshot survit et sera restauré au prochain Retirer.
        // Une coupure sans dossier connu (FolderNotCaptured) ne remplace pas non plus un snapshot
        // persisté encore bon ; seule, elle est gardée pour rendre un fond au Quitter.
        if (_slideshowCut) return;
        _slideshowCut = true;
        var captured = _players.PauseSlideshowIfActive();
        if (captured is { IsFolderKnown: true })
            Settings.SlideshowSnapshot = captured;
        else if (captured is null && !_players.IsSlideshowCut() && Settings.SlideshowSnapshot is { IsFolderKnown: false })
            Settings.SlideshowSnapshot = null; // trace périmée : le fond n'est plus réglé sur Diaporama
        else
            Settings.SlideshowSnapshot ??= captured;
    }

    /// <summary>Charge le fichier, ou sa version convertie. Le lecteur de Windows ne lit pas les
    /// GIF/WebP : tant que la conversion n'est pas finie, le fond précédent reste affiché.</summary>
    private void Show(string path)
    {
        if (!WallpaperCache.IsConvertible(path))
        {
            _players.Load(path);
            return;
        }
        if (WallpaperCache.TryGet(path) is { } cached)
        {
            _players.Load(cached);
            return;
        }
        // Le test « toujours actif » doit vivre dans le lambda dispatché : vérifié sur le
        // thread pool, un Apply intercalé serait écrasé par le mp4 converti périmé.
        WallpaperCache.ConvertAsync(path,
            converted => System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                if (!string.Equals(Settings.LastWallpaper, path, StringComparison.OrdinalIgnoreCase)) return;
                PauseSlideshow();
                SaveSettings();
                _players.Load(converted);
            }),
            () => System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                if (string.Equals(Settings.LastWallpaper, path, StringComparison.OrdinalIgnoreCase))
                    OnPlaybackError($"La conversion de « {Path.GetFileName(path)} » a échoué.");
            }));
    }

    /// <summary>Un fichier illisible ne doit ni rester « actif » ni laisser un bureau noir : retour
    /// au fond précédent, ou retrait s'il n'y en avait pas. Le message n'est émis qu'ensuite.</summary>
    private void OnPlaybackError(string message)
    {
        if (_lastApply is { } last && last.Path == Settings.LastWallpaper && last.Previous != last.Path)
        {
            _lastApply = null;
            if (last.Previous is { } previous && File.Exists(previous))
            {
                Apply(previous);
                _lastApply = null; // le retour en arrière ne se re-annule pas
            }
            else RemoveWallpaper();
        }
        PlaybackError?.Invoke(message);
    }

    /// <summary>Rend le fond noté avant la première image fixe, puis l'oublie, rendu ou non. No-op sinon.
    /// Un refus veut dire que Windows n'a repris ni l'image ni sa copie : retenter plus tard ne la rendrait pas, et
    /// la note gardée empêchait de noter les fonds suivants (2026-12-12).</summary>
    private void RestoreOriginalDesktop()
    {
        if (Settings.DesktopSnapshot is not { } snapshot) return;
        try { _players.RestoreSnapshot(snapshot); } // refus déjà journalisé par WallpaperHost
        catch (Exception ex) { Log.Warn($"Fond d'origine non rendu ({ex.Message})"); }
        Settings.DesktopSnapshot = null;
        SaveSettings();
    }

    /// <summary>« Retirer le fond d'écran » : rend le bureau natif, app vivante dans le tray. Ré-applicable via Récents.</summary>
    public void RemoveWallpaper()
    {
        // Journalisé au même titre qu'Apply : sans ça un cycle Retirer→Remettre est invisible dans
        // le log (seul l'Apply apparaît), alors que c'est le chemin qui enchaîne trois réémissions
        // du WorkerW et sur lequel les écrans noirs se produisent.
        Log.Info("Retirer le fond d'écran");
        Settings.LastWallpaper = null;
        _wallpaperActive = false;
        try { _players.Clear(); }
        catch (Exception ex) { Log.Warn($"Retirer : démontage des players échoué ({ex.Message})"); } // le fond doit être rendu quand même
        RestoreOriginalDesktop(); // après Clear (son repeint), avant le diaporama qui reprend la main
        var warning = ResumeCapturedSlideshow(); // après Clear : son repeint du bureau effacerait le secours
        SaveSettings();
        StateChanged?.Invoke();
        if (warning != null) SlideshowRestoreFailed?.Invoke(warning); // en dernier : le message est modal
    }

    /// <summary>Un réglage du bureau a changé (ou relecture périodique) : tant que Wallflow affiche un
    /// Wallpaper, coupe le diaporama Windows s'il défile — relancé, ou à l'arrêt à l'Apply et parti
    /// depuis. Sans Wallpaper affiché, le diaporama appartient à l'Utilisateur et on n'y touche pas.
    /// Notre propre Enable(false) relève l'événement : le second passage le voit coupé, pas de boucle.</summary>
    public void EnsureSlideshowStillPaused()
    {
        if (!_wallpaperActive || !_slideshowCut) return;
        if (Settings.SlideshowSnapshot is null)
        {
            // À l'arrêt au départ, donc rien de noté : s'il défile maintenant, noté puis coupé.
            if (_players.PauseSlideshowIfActive() is not { } captured) return;
            Settings.SlideshowSnapshot = captured;
            SaveSettings();
        }
        else if (!_players.EnsureSlideshowPaused()) return;

        Log.Info("Diaporama Windows ré-armé pendant la session — recoupé");
        // Enable() fait réémettre le WorkerW par Explorer (cf. CreateHostFor) : les fenêtres hôtes
        // en place deviennent orphelines et plus rien n'est peint — écran noir. À l'Apply le
        // problème ne se pose pas, la coupure y précède la création des hôtes ; ici elle la suit,
        // donc il faut recréer. Resync (pas ResyncLight) : c'est le HOST Win32 qu'Explorer a
        // détruit, pas seulement le lecteur.
        _players.Resync();
    }

    /// <summary>Restaure le diaporama Windows capturé (issu du Settings persisté, donc résilient au crash), puis l'oublie. No-op sinon.
    /// À appeler APRÈS le démontage des players : leur restauration du bureau repeint le fond enregistré,
    /// ce qui efface l'image de secours (vérifié live 2026-12-05 : fond noir). Renvoie le message à montrer
    /// si le diaporama n'a pas pu repartir — à émettre en dernier par l'appelant, la boîte de message étant
    /// modale : tant qu'elle est ouverte, les changements de réglage du bureau sont traités.</summary>
    private string? ResumeCapturedSlideshow()
    {
        _slideshowCut = false;
        if (Settings.SlideshowSnapshot is not { } snap) return null;
        string? warning = null;
        if (!_players.ResumeSlideshow(snap))
        {
            // Sans secours, le diaporama reste coupé et le bureau vide : on pose une image fixe
            // et on dit pourquoi, plutôt que de laisser l'Utilisateur devant un écran uni.
            var fallback = _players.ShowFallbackWallpaper();
            Log.Warn($"Diaporama non relancé ({snap.FolderPath}) — image de secours : {fallback ?? "aucune"}");
            var instead = fallback is null
                ? "Aucune image de secours n'a été trouvée : le bureau reste de couleur unie."
                : $"Wallflow a remis l'image « {Path.GetFileName(fallback)} » pour ne pas laisser le bureau vide.";
            warning =
                $"Ton diaporama Windows n'a pas pu repartir : " +
                (snap.IsFolderKnown ? $"le dossier « {snap.FolderPath} » est introuvable" : "son dossier est introuvable") +
                $" (déplacé ou renommé ?).\n\n{instead}\n\nPour retrouver ton diaporama : Paramètres › " +
                "Personnalisation › Arrière-plan › Diaporama › Parcourir, puis choisis le dossier à son nouvel emplacement.";
        }
        Settings.SlideshowSnapshot = null;
        SaveSettings();
        return warning;
    }

    /// <summary>« Retirer des récents » : ôte l'entrée persistée et notifie ; ne touche ni les players ni le wallpaper courant (même si c'est l'actif).</summary>
    public void RemoveFromRecents(string path)
    {
        Settings.Recents.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        SaveSettings();
        WallpaperCache.PruneOrphans(Settings.Recents);
        StateChanged?.Invoke();
    }

    public void SetAutoStart(bool enabled)
    {
        Settings.AutoStart = enabled;
        SaveSettings();
        WriteRunKey();
        StateChanged?.Invoke();
    }

    /// <summary>Recalcule _autoPause depuis le dernier état brut du monitor, pas seulement écrit le
    /// réglage : sans ça, décocher pendant une pause auto active ne la lèverait qu'au prochain
    /// changement d'état du monitor (transition-only, voir _lastMonitorShouldPause).</summary>
    public void SetAutoPauseEnabled(bool enabled)
    {
        Settings.AutoPauseEnabled = enabled;
        SaveSettings();
        _autoPause = _lastMonitorShouldPause && enabled;
        ApplyPauseState();
        StateChanged?.Invoke();
    }

    private void ApplyMonitorState(bool shouldPause)
    {
        if (_shuttingDown) return;
        _lastMonitorShouldPause = shouldPause;
        _autoPause = shouldPause && Settings.AutoPauseEnabled;
        ApplyPauseState();
    }

    /// <summary>Isolation des tests uniquement (même famille que SkipRunKey/DirOverride) : simule
    /// une transition remontée par le monitor d'activité, sans hook système réel
    /// (ActivityMonitor.Disabled les coupe en test) ni Dispatcher WPF (OnUiThread est un no-op sans
    /// Application.Current, toujours vrai sous xunit).</summary>
    public void SimulateMonitorShouldPauseChanged(bool shouldPause) => ApplyMonitorState(shouldPause);

    public void ApplyPlaybackSettings(bool save = true)
    {
        if (save) SaveSettings();
        _players.ApplySettings(Settings);
        StateChanged?.Invoke();
    }

    private void SaveSettings()
    {
        if (!Settings.Save()) SettingsSaveFailed?.Invoke();
    }

    private void ApplyPauseState()
    {
        if (_manualPause || _autoPause) _players.PauseAll();
        else _players.ResumeAll();
    }

    /// <summary>Marshale vers le thread UI (les événements SystemEvents arrivent sur des threads
    /// système). Sans Application (tests, shutdown) : no-op sûr. Ne catche plus par TYPE
    /// d'exception : seul un Dispatcher réellement arrêté est un no-op légitime — toute autre
    /// exception (ex. InvalidOperationException de WallpaperHost.CreateHostFor après 3 tentatives)
    /// doit être loggée plutôt qu'avalée silencieusement (voir docs/issues, bureau noir définitif).</summary>
    private void OnUiThread(Action action)
    {
        var app = System.Windows.Application.Current;
        if (app == null || _shuttingDown) return;
        var dispatcher = app.Dispatcher;
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
        try { dispatcher.Invoke(action); }
        catch (Exception ex) { Log.Warn($"Action UI échouée ({ex.GetType().Name} : {ex.Message})"); }
    }

    /// <summary>Coupe l'écriture de la clé Run. Isolation des tests uniquement — sans ça,
    /// chaque dotnet test enregistre testhost.exe au démarrage de Windows (même pattern
    /// que Settings.DirOverride pour le settings.json).</summary>
    public static bool SkipRunKey { get; set; }

    /// <summary>Lance schtasks. Remplacé par les tests uniquement : la vraie tâche de l'Utilisateur
    /// n'est jamais touchée.</summary>
    public static Action<string[]> Schtasks { get; set; } = RunSchtasks;

    private Task _wakeTaskWrite = Task.CompletedTask;

    /// <summary>Intervalle de relecture de l'état du diaporama Windows. Réduit par les tests uniquement.</summary>
    public static TimeSpan SlideshowCheckInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Réécrite à chaque lancement : le zip portable peut être déplacé, la clé suit l'exe.</summary>
    private void WriteRunKey()
    {
        var exe = Environment.ProcessPath;
        if (!SkipRunKey)
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (Settings.AutoStart && exe is { } path)
                key.SetValue("Wallflow", $"\"{path}\" --tray");
            else
                key.DeleteValue("Wallflow", throwOnMissingValue: false);
        }
        // Hors du chemin de démarrage : spawn + WaitForExit d'un process schtasks.exe (mesuré
        // ~100ms à ~1s selon l'état du système) ne doit pas retarder le premier rendu. Best-effort
        // déjà tolérant à l'échec (try/catch interne) — rien n'exige que ce soit synchrone.
        // À la suite : une écriture lente ne doit pas finir après une plus récente.
        _wakeTaskWrite = _wakeTaskWrite.ContinueWith(_ => WriteWakeTask(exe), TaskScheduler.Default);
    }

    /// <summary>Construit la commande schtasks (create/delete) pour la tâche de relance au réveil.
    /// La clé Run ne se rejoue qu'à l'ouverture de session : si Windows a tué le process pendant une
    /// veille prolongée, rien ne le relance sans ce déclencheur — d'où l'event Power-Troubleshooter
    /// EventID 1 (sortie de veille/veille prolongée), au lieu du seul /sc onlogon.</summary>
    public static string[] BuildWakeTaskArgs(string exePath, bool enabled) =>
        enabled
            // --wake-relaunch (voir App.OnStartup) : si une instance tourne déjà, sortir sans
            // réveiller la fenêtre — sinon chaque sortie de veille rouvrirait l'UI sans raison.
            // Les guillemets autour de l'exe font partie de la commande enregistrée (chemin avec espaces).
            ? ["/create", "/tn", WakeTaskName, "/tr", $"\"{exePath}\" --tray --wake-relaunch", "/sc", "onevent", "/ec", "System",
               "/mo", "*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1]]", "/f"]
            : ["/delete", "/tn", WakeTaskName, "/f"];

    /// <summary>Enregistre/retire la tâche planifiée. Best-effort : schtasks absent ou en échec ne
    /// doit pas empêcher le démarrage de l'app (même logique de tolérance que ActivityMonitor.Poll).</summary>
    private void WriteWakeTask(string? exe)
    {
        var enabled = Settings.AutoStart && exe is not null;
        try { Schtasks(BuildWakeTaskArgs(exe ?? "", enabled)); }
        catch (Exception ex) { LogWakeTaskFailure(ex, enabled); }
    }

    // Sans démarrage auto, la suppression échoue normalement (tâche absente) : simple trace.
    private static void LogWakeTaskFailure(Exception ex, bool taskExpected)
    {
        var message = $"schtasks (tâche de réveil) a échoué : {ex.Message}";
        if (taskExpected) Log.Warn(message);
        else Log.Info(message + " (normal si la tâche n'existe pas)");
    }

    /// <summary>Quitter veut dire quitter : sans ça, la sortie de veille relance Wallflow. Le prochain
    /// lancement recrée la tâche (WriteRunKey).</summary>
    private void DeleteWakeTask()
    {
        _wakeTaskWrite.Wait(2 * SchtasksTimeoutMs); // une création encore en cours la remettrait après coup
        try { Schtasks(BuildWakeTaskArgs("", enabled: false)); }
        catch (Exception ex) { LogWakeTaskFailure(ex, Settings.AutoStart); }
    }

    private static void RunSchtasks(string[] args)
    {
        if (SkipRunKey) return; // harnais jetables : ne touchent ni la clé Run ni la tâche
        // Chemin absolu : « schtasks » seul serait d'abord cherché dans le dossier de l'exe.
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi);
        if (proc is null) return;
        if (!proc.WaitForExit(SchtasksTimeoutMs)) // borné : Quitter l'attend
        {
            proc.Kill();
            throw new TimeoutException($"schtasks sans réponse après {SchtasksTimeoutMs} ms");
        }
        if (proc.ExitCode != 0) throw new InvalidOperationException($"schtasks a rendu le code {proc.ExitCode}");
    }

    private const int SchtasksTimeoutMs = 5000;

    public void Shutdown(bool sessionEnding = false)
    {
        Log.Info("Quitter");
        _shuttingDown = true;
        _slideshowCheck.Stop();
        _wallpaperActive = false;
        try { _players.Dispose(); }
        catch (Exception ex) { Log.Warn($"Quitter : démontage des players échoué ({ex.Message})"); } // le fond doit être rendu quand même
        RestoreOriginalDesktop();
        var warning = ResumeCapturedSlideshow(); // après Dispose : son repeint du bureau effacerait le secours
        if (!sessionEnding) DeleteWakeTask(); // même sans démarrage auto : une écriture peut être en cours
        if (warning != null) SlideshowRestoreFailed?.Invoke(warning);
    }
}
