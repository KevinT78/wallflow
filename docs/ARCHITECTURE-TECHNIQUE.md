# Architecture technique — annexe

> **Niveau 2 / 2** — Annexe technique, destinée à un lecteur semi-technique (revue, futur développeur).
> Vue produit : [VUE-PRODUIT.md](./VUE-PRODUIT.md) · Glossaire : [../CONTEXT.md](../CONTEXT.md) ·
> Décisions produit : [../DESIGN.md](../DESIGN.md).
> Les diagrammes ci-dessous sont en **Mermaid** : ils s'affichent directement sur GitHub.
> _Généré au commit `272af0d` (2026-12-27)._
<!-- doc-provenance: commit=272af0d generated=2026-12-27 -->

## Stack

| Couche | Technologie | Emplacement |
|--------|-------------|-------------|
| Application | C# / .NET 8 WPF, TFM `net8.0-windows` (sans SDK WinRT, aucune API WinRT appelée), x64 | `src/Wallflow/` |
| Lecture vidéo | Lecteur vidéo de Windows (Media Foundation, `IMFMediaEngine`) via `Vortice.MediaFoundation` 3.8.3, rendu dans le HWND hôte | `VideoPlayer.cs` |
| Images fixes | Fond d'écran Windows natif (`SystemParametersInfo` + `IDesktopWallpaper`), sans lecteur | `WallpaperHost.cs` |
| Intégration bureau | WinAPI via P/Invoke (WorkerW, foreground, power) | `WallpaperHost.cs`, `ActivityMonitor.cs` |
| UI tray | H.NotifyIcon.Wpf 2.3.0 : icône de marque + badge lecture/pause dessinés en mémoire (GDI+, palette Vermillon), tooltip = wallpaper actif, thème natif Fluent/Dark intouché, efficiency mode off | `App.xaml.cs` (`BuildTray`, `BuildBrandBitmap`, `BuildStateIcon`) |
| Fenêtre | WPF-UI 4.3.0 : `FluentWindow` backdrop `None`, habillage **Vermillon** (palette crème/encre/vermillon, ombres dures, coins carrés, titres en `Shippori Mincho` embarquée) scopé à `MainWindow.Resources` — le thème `ui:ThemesDictionary Theme="Dark"` reste global (App.xaml) pour que le tray natif ne soit pas affecté ; redimensionnable, grille des `Récents` en héros, barre du bas à 2 contrôles (Play/Pause, `Flyout` réglages), `SnackbarPresenter` pour les erreurs, icônes `SymbolIcon` (Segoe Fluent) | `MainWindow.xaml(.cs)`, `src/Wallflow/Resources/Vermillon.xaml` |
| Vignettes | API shell `IShellItemImageFactory`, décodage **asynchrone** (thread pool + Dispatcher) | `Thumbnail.cs`, `MainWindow.BuildThumb` |
| Conversion | ffmpeg.exe embarqué (webp animé : release ≥ 9.0, ou le commit épinglé par `tools/build-ffmpeg-min.sh`, qui s'annonce 8.0.git ; `lib/` hors git) : GIF/webp → mp4 H.264 en cache, le lecteur de Windows ne lisant pas ces formats | `WallpaperCache.cs` |
| Persistance | `System.Text.Json`, écriture atomique (tmp + `File.Move` overwrite) | `%LOCALAPPDATA%\Wallflow\settings.json` |
| Journalisation | `Log.cs` : fichier texte rotatif par jour (append verrouillé, ne jette jamais), purgé au-delà de 14 jours au démarrage (`PruneOldLogs`) | `%LOCALAPPDATA%\Wallflow\logs\wallflow-YYYYMMDD.log` |
| Tests | xunit, mock manuel de `IPlayerManager` ; **parallélisation désactivée** (statiques d'isolation globales au process) ; isolation du réel via `TestIsolation` : `Settings.DirOverride` (settings.json), `AppService.SkipRunKey` (clé registre `Run`), `AppService.Schtasks` (tâche de réveil), `WallpaperCache.Disabled` (pas de spawn ffmpeg), `WallpaperCache.DirOverride` (dossier de cache), `Log.Enabled`, `ActivityMonitor.Disabled` ; **garde structurelle** au chargement de l'assemblage de test (`TestAssemblyState` module initializer) — le vrai log, le cache, la clé Run et la tâche de réveil ne sont jamais touchés, même si un test oublie `TestIsolation` ; le vrai `settings.json`, lui, n'est protégé que par `TestIsolation` ; lancés par GitHub Actions à chaque PR et à chaque push sur `master` | `tests/Wallflow.Tests/`, `.github/workflows/tests.yml` |

Formats acceptés (`AppService.SupportedExtensions`) : `.gif .webp .mp4 .webm .mkv .png .jpg .jpeg .bmp`.
La lecture dépend de Windows :

- mp4 H.264 : sans rien installer ;
- mp4 HEVC : « Extensions vidéo HEVC » (Microsoft Store) ;
- webm VP8/VP9 : extensions Web Media / VP9 (Microsoft Store) ;
- mkv : selon les codecs présents dans Windows ; AV1 n'est pas lu ;
- GIF et WebP : convertis en mp4 par ffmpeg ;
- jpg, jpeg, png, bmp : posés comme fond d'écran Windows.

Cibles : Windows 10/11, x64 uniquement. Distribution : zip portable (pas d'installeur).
Vérification manuelle des comportements live-only (diaporama, veille, économie d'énergie, erreurs
lecture) : [TEST-MANUEL.md](./TEST-MANUEL.md).

## Habillage Vermillon de la fenêtre

`src/Wallflow/Resources/Vermillon.xaml` (nouveau `ResourceDictionary`) redéfinit les clés de
brush/couleur WPF-UI (`ApplicationBackgroundBrush`, `ButtonBackground*`, `ToggleSwitch*`,
`FlyoutBackground`, `ContextMenuBackground`…) avec la palette Vermillon (tokens extraits dans
[docs/design/vermillon-tokens.md](design/vermillon-tokens.md)). Il est mergé dans
`MainWindow.Resources`, **pas** `App.Resources` : la résolution `DynamicResource` remonte l'arbre
visuel et trouve ces overrides avant d'atteindre `Application`, donc seule `MainWindow` en hérite —
`App.xaml` garde `ui:ThemesDictionary Theme="Dark"` global, ce qui laisse le menu contextuel natif
du tray (construit dans `App.xaml.cs`, hors de l'arbre visuel de `MainWindow`) inchangé. Décision
délibérée : merger les overrides dans `App.Resources` aurait reskinné le tray aussi.

Corollaires visuels : `WindowBackdropType="None"` (remplace `Mica`, incompatible avec un fond
opaque crème), coins carrés forcés par un `Style` `CornerRadius="0"` sur `ui:Button` (scopé à
`MainWindow.Resources`), ombres portées dures via un `DropShadowEffect` `BlurRadius="0"`. Titres en
`Shippori Mincho` (police réelle embarquée en `Resource` MSBuild, `src/Wallflow/Fonts/`, référencée
par l'URI absolue `pack://application:,,,/wallflow;component/Fonts/#Shippori Mincho` — un chemin relatif
serait cherché depuis `Resources/`, où la police n'est pas).
Le fichier est réduit aux glyphes latins (8 Mo → 70 Ko). Un titre qui sort de Latin-1 se régénère
depuis la police d'origine (Google Fonts) :
`pyftsubset ShipporiMincho-Bold.ttf --unicodes="U+0020-007E,U+00A0-00FF,U+0152-0153,U+0178,U+2018-201E,U+2026,U+20AC" --layout-features='*'`.

## Modèle de domaine (non persisté, sauf `Settings`)

Pas de base de données. Le domaine est un graphe d'objets en mémoire ; seul `Settings` est
sérialisé sur disque.

```mermaid
classDiagram
    class IPlayerManager {
        <<interface>>
        +event Action<string>? PlaybackError
        Load(path)
        PauseAll()
        ResumeAll()
        ApplySettings(settings)
        Rebuild()
        Resync()
        ResyncLight()
        Clear()
        Dispose()
        CaptureDesktop() DesktopSnapshot?
        RestoreSnapshot(snapshot) bool
        PauseSlideshowIfActive() SlideshowSnapshot?
        ResumeSlideshow(snapshot) bool
        ShowFallbackWallpaper() string?
        EnsureSlideshowPaused() bool
        IsSlideshowCut() bool  // mode 2 sans le bit 0x1 : coupé, ni relancé ni remplacé par une image
    }
    class AppService {
        Settings settings
        bool manualPause
        bool autoPause
        bool wallpaperActive
        string? ActiveWallpaper
        +event Action<string>? PlaybackError
        +event Action? SettingsSaveFailed
        +event Action<string>? SlideshowRestoreFailed
        Apply(path)
        ApplyPlaybackSettings(bool save = true)
        RemoveWallpaper()
        RemoveFromRecents(path)
        SetAutoStart(bool)
        SetAutoPauseEnabled(bool)  // recalcule autoPause depuis l'état brut du monitor, pas juste le réglage
        ResumeCapturedSlideshow()
        EnsureSlideshowStillPaused()
        DispatcherTimer toutes les 10 s   // relit l'état du diaporama, en plus de UserPreferenceChanged
        static GridKey(recents, active)
    }
    class PlayerManager {
        Entry[] entries  // hôte + lecteur, un par écran
        Settings settings
        DispatcherTimer 1 s après le Load d'une vidéo, puis 30 s   // watchdog : hosts perdus (y compris _entries vidé) → recréation
    }
    class VideoPlayer {
        IntPtr hwnd
        +event Action~string~? PlaybackError
        +event Action? FirstFrame
        Load(path)  // source = MFByteStream
        Pause()
        Resume()
        ApplyVideoFit(fit)
        ApplyLoop(loop)
        ApplySpeed(speed)
        static Frame(fit, ...)  // cadrage, pur et testé
        Dispose()  // IMFMediaEngine.Shutdown()
    }
    class WallpaperHost {
        CreateHostFor(screen) IntPtr  // 3 essais au plus, puis exception
        HostsAlive(hosts) bool        // vivants ET enfants du WorkerW courant
        RestoreDesktop()
        CaptureDesktop() DesktopSnapshot?
        ShowImage(path, fit) bool
        SetImageFit(fit)
        RestoreSnapshot(snapshot) bool
        ReadSlideshow() (mode, statut)  // lu tel quel ; la décision de couper vit dans PlayerManager
        CutSlideshow() SlideshowSnapshot?
        StopSlideshow() bool
        ResumeSlideshow(snapshot) bool
        ApplyFallbackWallpaper() string?
    }
    class DesktopSnapshot {
        <<record>>
        string Image
        int Position
        Dictionary~string,string~? PerMonitor
        string? Backup  // copie de l'image faite à la capture
    }
    class SlideshowSnapshot {
        <<record>>
        string FolderPath
        uint IntervalMs
        bool Shuffle
    }
    class WallpaperCache {
        <<static>>
        bool Disabled
        TryGet(path) string?
        ConvertAsync(path, onConverted, onFailed)
        PruneOrphans(activePaths)
    }
    class ActivityMonitor {
        event ShouldPauseChanged
        SetWinEventHook(EVENT_SYSTEM_FOREGROUND)  // callback → Poll immédiat
        SystemEvents.PowerModeChanged → Poll      // veille / reprise
        SystemEvents.SessionSwitch → Poll         // verrou / déverrouillage de session
        DispatcherTimer toutes les 10 s           // filet de sécurité
        PowerSettingRegisterNotification          // économiseur, Windows 11 24H2 et plus
        GetSystemPowerStatus                      // économiseur, Windows plus anciens
        static IsEnergySaverOn(notifié, flag) bool  // décision pure, testée
        static IsDesktopObscured(window, bounds, showCmd, className) bool  // décision pure, testée
    }
    class Settings {
        string lastWallpaper
        string[] recents
        SlideshowSnapshot? slideshowSnapshot   // persisté (issue 008)
        DesktopSnapshot? desktopSnapshot       // fond d'origine avant une image fixe
        bool autoStart
        bool autoPauseEnabled
        string videoFit
        bool loop
        double speed
        static string? DirOverride
    }
    class Log {
        <<static>>
        bool Enabled
        Info(msg)
        Warn(msg)
        PruneOldLogs(keepDays = 14)  // appelé une fois au démarrage (AppService ctor)
    }
    IPlayerManager <|.. PlayerManager
    AppService "1" --> "1" IPlayerManager : pilote
    AppService "1" --> "1" Settings : lit / écrit
    AppService <.. ActivityMonitor : notifie
    AppService ..> WallpaperCache : résout / convertit
    PlayerManager "1" --> "*" VideoPlayer : un par écran
    VideoPlayer ..> WallpaperHost : HWND hôte
    AppService ..> SlideshowSnapshot : persiste (issue 008)
    AppService ..> DesktopSnapshot : persiste
    WallpaperHost ..> SlideshowSnapshot : produit / consomme
    WallpaperHost ..> DesktopSnapshot : produit / consomme
    PlayerManager ..> WallpaperHost : hôtes, images fixes, diaporama
    PlayerManager o-- VideoPlayer : agrège PlaybackError
    AppService --> PlayerManager : PlaybackError → Snackbar
    AppService ..> Log : journalise
```

Frontières (décision figée) : le WinAPI du bureau et de l'activité **et le COM `IDesktopWallpaper`**
(diaporama natif) sont confinés dans `WallpaperHost` + `ActivityMonitor`, tout Media Foundation dans
`VideoPlayer`. Trois appels ponctuels restent chez leur utilisateur : vignettes (`Thumbnail`), icône du tray
(`App`), taille et existence de l'hôte (`VideoPlayer`). `AppService` et `PlayerManager` n'ont aucun P/Invoke
et se testent sans écran — l'orchestration du diaporama vit dans `AppService` (transitions), pas dans le
code COM ; `PlayerManager` décide de la coupure sur l'état lu, des nouveaux essais et de la surveillance
des hôtes. Deux seams de DI : `AppService` reçoit un `IPlayerManager` (mock dans `tests/Wallflow.Tests/`),
`PlayerManager` un `PlayerPlatform` (la plupart de ses appels au vrai bureau ; capture et restauration du
fond, relance du diaporama et image de secours appellent `WallpaperHost` directement) ; le reste est instancié en concret.

## Cycle de vie de la lecture

L'état de lecture est le produit de **deux drapeaux indépendants** (`manualPause`, `autoPause`) —
la lecture ne tourne que si les deux sont levés. C'est le point de design le plus piégeux : la fin
d'un jeu plein écran lève `autoPause` mais ne doit jamais lever une pause manuelle posée avant.

`autoPause` se déclenche sur plein écran vrai, **fenêtre maximisée** (`ActivityMonitor.
IsDesktopObscured`, qui remplace l'ancien `FullscreenAppActive` — une fenêtre maximisée s'arrête à
la zone de travail, donc un test géométrique seul la ratait), **session verrouillée**
(`SystemEvents.SessionSwitch`), batterie ou économie d'énergie. Le tout est débrayable via
`Settings.AutoPauseEnabled` (`AppService.SetAutoPauseEnabled`) : le dernier état brut remonté par le
monitor est gardé (`_lastMonitorShouldPause`) pour que (dés)activer le réglage recalcule
immédiatement `autoPause`, sans attendre le prochain changement d'état du monitor.

```mermaid
stateDiagram-v2
    [*] --> Playing : Apply(path) ou restauration au boot
    Playing --> PausedAuto : ActivityMonitor détecte plein écran, fenêtre maximisée, session verrouillée, batterie ou économie d'énergie (et AutoPauseEnabled)
    PausedAuto --> Playing : la condition disparaît, ou AutoPauseEnabled désactivé pendant la pause
    Playing --> PausedManual : Utilisateur clique Pause
    PausedManual --> Playing : Utilisateur clique Reprendre, sans pause auto en cours
    PausedManual --> PausedAuto : Utilisateur clique Reprendre pendant une pause auto
    PausedAuto --> PausedManual : Utilisateur clique Pause pendant une pause auto
    note right of PausedManual
        manualPause et autoPause sont deux booléens distincts.
        État effectif = paused si (manualPause OU autoPause).
        Lever l'un ne lève jamais l'autre.
    end note
```

## Flux métier

### Appliquer un wallpaper

Déclencheurs : drop n'importe où sur `MainWindow` (voile plein cadre pendant le glisser), tuile
« + » ou dialogue Parcourir, clic sur un élément des `Récents`, ou restauration au boot.

```mermaid
flowchart TD
    A["Drop / tuile + / clic récent / boot"] --> B["AppService.Apply(path)"]
    B --> C{"Fichier existe et<br/>extension supportée ?"}
    C -->|non| D["Snackbar d'erreur, état inchangé"]
    C -->|oui| T{"Diaporama pas encore coupé et<br/>fichier affichable tout de suite ?"}
    T -->|oui| S["PauseSlideshowIfActive()<br/>s'il défile (statut 0x3) : capture puis coupe le diaporama Windows"]
    T -->|non| M
    S --> M{"Image fixe, aucun DesktopSnapshot et pas déjà<br/>une image de Wallflow à l'écran ?"}
    M -->|oui| N["CaptureDesktop()<br/>écrit dans settings.json AVANT de remplacer le fond"]
    M -->|non| K{"GIF / WebP pas encore en cache ?"}
    N --> K
    K -->|non| E["PlayerManager.Load<br/>vidéo → VideoPlayer, image → fond Windows<br/>(GIF/WebP : version cache)"]
    E --> F["Ajout en tête des recents (max 10, dédupliqué)"]
    F --> G["Écriture settings.json"]
    K -->|oui| H["WallpaperCache.ConvertAsync<br/>ffmpeg → mp4 H.264 en fond<br/>l'ancien fond reste affiché"]
    H --> F
    H -.->|si toujours le wallpaper actif| I["Coupe le diaporama (pas fait plus tôt :<br/>le bureau resterait noir) puis Load du mp4"]
```

La conversion (`WallpaperCache`, clé de cache = chemin + taille + date dans
`%LOCALAPPDATA%\Wallflow\cache`) existe parce que le lecteur de Windows ne lit ni les GIF ni les
WebP. Pendant la conversion, l'ancien fond reste affiché (le diaporama Windows continue de tourner, s'il n'était pas déjà coupé) ; les `recents` et `settings.json` gardent
toujours le **chemin d'origine**. Sans `ffmpeg.exe` ou sur échec ffmpeg, message d'erreur et retour
au fond précédent. Le test
« toujours actif » se fait dans le lambda dispatché sur le thread UI (un Apply intercalé ne doit
pas être écrasé par une conversion périmée). `WallpaperCache.PruneOrphans` supprime les `.mp4`
dont la clé ne correspond à aucun récent actuel ; appelé après chaque mutation qui peut faire
sortir un wallpaper des récents (éviction au-delà de la limite de 10, retrait manuel, purge des
sources supprimées au démarrage) — le dossier de cache ne grossit pas indéfiniment. Le process
ffmpeg est borné (`WaitForExit(120_000)` puis `Kill(entireProcessTree: true)` au dépassement — un
ffmpeg parti en boucle sur un fichier corrompu est donc tué au bout de 2 minutes, mais seulement tant que
Wallflow tourne : quitter avant ne l'arrête pas) et son
stderr (`-loglevel error`) est lu **avant** `WaitForExit` pour éviter un deadlock de pipe, puis
loggé sur échec. `WallpaperCache.PruneStaleTmp()` complète `PruneOrphans` : tout `.tmp.mp4` présent
**au démarrage** est traité comme un déchet d'un kill précédent (ce process n'a encore lancé aucune
conversion) — appelé une seule fois depuis le constructeur
d'`AppService`, comme `Log.PruneOldLogs()` pour les logs quotidiens (jamais purgés jusqu'ici malgré
la mention « rotatif »).

La validation d'entrée (existence du fichier, extension dans la liste supportée) est la seule
frontière de confiance du produit : tout le reste est local et mono-utilisateur.

Un fichier illisible (événement `Error` de `IMFMediaEngine`, image refusée par Windows, conversion
ratée) n'est connu qu'après le retour d'`Apply`. Pour une vidéo, `PlayerManager` recrée d'abord les
lecteurs une fois (erreur passagère). Une vidéo qui ne donne aucune image 10 s après son chargement
(`FirstFrameTimeout`) est traitée comme une erreur de lecture : même nouvel essai, puis même retour.
`AppService.OnPlaybackError` ré-applique alors le
wallpaper précédent (ou retire le fond s'il n'y en avait pas), puis remonte le message jusqu'à la
Snackbar, visible seulement si la fenêtre est ouverte. `LastWallpaper` revient à l'ancien ; le fichier
fautif reste dans les `Récents`. Exception : ré-appliquer le fichier déjà actif ne laisse aucun précédent où
revenir, il reste donc le wallpaper courant même en échec.

### Retirer le fond d'écran / Quitter (Restauration du bureau)

Détruire les fenêtres hôtes ne fait **pas** réapparaître le fond natif : le WorkerW reste gris clair
(240, 240, 240) tant que Windows ne l'a pas repeint. La primitive `WallpaperHost.RestoreDesktop()` —
`SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, null, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE)` demande
au shell de repeindre le fond enregistré. `PlayerManager.Clear()` (et `Dispose()` au Quitter) l'appelle
**avant** de cacher puis détruire les hôtes, vidéo encore affichée : dans l'ordre inverse, le gris se
voyait 80 à 100 ms à chaque Retirer ; ainsi, 0 à 40 ms sans diaporama (mesuré le 2026-12-12, environ 30
captures/s). Avec un diaporama à relancer, 1 à 3 captures grises dispersées restent, pendant les repeints
de Windows. Si une image fixe avait remplacé ce fond, `RestoreSnapshot` remet ensuite celui d'origine
(chemin, position, image par écran), noté dans `Settings.DesktopSnapshot` : l'image d'origine, puis la
copie faite à la capture si l'original a disparu **ou si Windows le refuse** (OneDrive hors connexion,
`DesktopSnapshot.Restore`). Si les écrans avaient des images différentes, chacune est d'abord reposée telle
que notée, sans contrôle ni copie ; la règle ci-dessus ne joue que si cette pose échoue. La note est oubliée après cet essai, rendue ou non : un refus veut dire que
Windows n'a repris ni l'image ni sa copie, et une note gardée empêchait de noter les fonds suivants.

```mermaid
flowchart TD
    A["Retirer le fond<br/>(flyout ⚙ / menu tray)"] --> B["AppService.RemoveWallpaper()"]
    B --> C["Settings.LastWallpaper = null"]
    C --> D["PlayerManager.Clear()<br/>RestoreDesktop() puis teardown players"]
    D --> O["RestoreOriginalDesktop()<br/>si DesktopSnapshot"]
    O --> R["ResumeCapturedSlideshow()<br/>si snapshot persisté → ResumeSlideshow + oubli"]
    R --> E["Settings.Save() + StateChanged"]
    F["Quitter<br/>(flyout ⚙ / menu tray)"] --> G["Shutdown()"]
    G --> H["PlayerManager.Dispose()<br/>RestoreDesktop() puis teardown players"]
    H --> O2["RestoreOriginalDesktop()"]
    O2 --> R2["ResumeCapturedSlideshow()"]
    R2 --> T["Suppression de la tâche de réveil<br/>(sauf fermeture de session)"]
```

État « retiré » = **absence de wallpaper courant**, exprimée par `LastWallpaper == null` (décision B :
aucun drapeau dédié). Le garde de démarrage existant (`si LastWallpaper existe & fichier présent →
Apply`) rend la persistance gratuite : après un retrait, rien n'est réappliqué au boot suivant.
`Rebuild()` (écran branché/débranché) ne restaure **pas** — il re-couvre immédiatement, éviter le
flicker.

### Retirer des récents / marquage du wallpaper actif

Deux ajouts au cœur, confinés à `AppService`, sans nouvel état :

- `ActiveWallpaper` est une **propriété dérivée** (`=> Settings.LastWallpaper`) : la grille marque
  d'un badge la vignette dont le chemin correspond (comparaison `OrdinalIgnoreCase`). Elle devient
  `null` après `RemoveWallpaper`.
- `RemoveFromRecents(path)` ôte l'entrée de `Settings.Recents`, sauvegarde, tente de supprimer sa copie
  convertie du cache (`PruneOrphans`, un échec est seulement loggé) et notifie `StateChanged`.
  Elle **ne touche ni les players ni le wallpaper courant** — retirer la vignette de l'actif ne
  déclenche donc jamais un `RemoveWallpaper` : le fond continue de jouer, il n'est plus dans la
  grille. C'est le comportement couvert par `AppServiceTests` (retrait + persistance + notification +
  non-interférence).

Le menu contextuel des vignettes (`MainWindow.BuildRecentMenu`) expose « Retirer des récents » et
« Ouvrir l'emplacement du fichier » (`explorer /select`) ; la tuile « + » n'a pas de menu.

### Démarrage (clé `Run` + tâche planifiée de réveil)

1. Windows lance `wallflow.exe` (clé `HKCU\...\Run`, écrite par l'app elle-même).
2. Mutex nommé single-instance : une deuxième instance active la fenêtre de la première et quitte —
   sauf si l'argument `--wake-relaunch` est présent (point 5), auquel cas elle quitte silencieusement
   sans réveiller la fenêtre.
3. L'app **réécrit sa clé `Run` avec son chemin courant à chaque lancement** (ou la supprime si
   le démarrage auto est désactivé) — c'est ce qui rend le zip portable déplaçable sans casser l'auto-start (décision DESIGN.md).
4. Avec `--tray` (clé `Run` et tâche de réveil), démarrage dans le tray, sans fenêtre ; lancée à la main,
   l'app ouvre sa fenêtre. Dans les deux cas, si `lastWallpaper` existe encore sur disque → `Apply`.
5. **Tâche planifiée de réveil** (`AppService.BuildWakeTaskArgs` / `WriteWakeTask`, appelée par
   `WriteRunKey` à chaque lancement) : la clé `Run` ne se rejoue qu'à l'ouverture de session — si
   Windows a tué le process pendant une veille prolongée, rien ne le relance avant le prochain
   login. Une tâche `schtasks` comble ce trou :

   | Tâche planifiée | Déclencheur | Action | Portée |
   |---|---|---|---|
   | `Wallflow_WakeRelaunch` | Event log `System`, `Microsoft-Windows-Power-Troubleshooter` EventID=1 (sortie de veille / veille prolongée) | `wallflow.exe --tray --wake-relaunch` | créée/retirée avec `Settings.AutoStart` (même toggle que la clé `Run`) ; utilisateur courant, sans élévation |

   Best-effort (même tolérance que `ActivityMonitor.Poll`) : un `schtasks` impossible à lancer
   est loggé (`Log.Warn`), jamais bloquant pour le démarrage. Sans démarrage auto, l'échec de la suppression est attendu
   (tâche absente) : il est tracé en information, pas en avertissement. Grâce au mutex
   single-instance, si l'app tournait déjà au réveil, ce lancement automatique se contente de
   sortir (`--wake-relaunch` court-circuite le réveil de fenêtre du point 2) — seul le cas où le
   process n'existe plus (disparu pendant la veille) aboutit à un vrai
   relancement.

   **Quitter** (menu tray ou bouton de la fenêtre) supprime la tâche : un Wallflow quitté exprès ne
   revient pas au réveil, et le lancement suivant la recrée. La fermeture de session la laisse en place
   (`Shutdown(sessionEnding: true)`). La suppression attend une création encore en cours ; chaque appel à
   `schtasks` est attendu 5 s au plus. Un délai dépassé ou un code de sortie en échec est journalisé.

### Appliquer un réglage de lecture

Déclencheurs : le flyout ⚙ de la barre du bas de `MainWindow` (radios cadrage, toggle boucle,
**4 radios de vitesse** `0.5× · 1× · 1.5× · 2×`). Les deux autres toggles du flyout, démarrage avec
Windows et pause auto, passent par `SetAutoStart` et `SetAutoPauseEnabled`. Le son est retiré du
produit (écart DESIGN.md du 2026-08-10) : aucun contrôle de volume, ni fenêtre ni tray —
le lecteur est codé en dur en muet (`VideoPlayer` constructeur, `_engine.Muted = true`). Boucle et
vitesse ne concernent que les vidéos ; le cadrage s'applique aussi aux images fixes (position du fond
Windows : cover → Remplir, fit → Ajuster, fill → Étirer).

La vitesse s'affiche par **paliers nommés** (helper pur `SpeedPaliers`, valeurs `[0.5, 1.0, 1.5,
2.0]`). Au refresh, la fenêtre met en évidence `SpeedPaliers.Nearest(Settings.Speed)` **sans**
réécrire `Settings.Speed` tant que l'Utilisateur ne clique pas (garde `_refreshing`) — une valeur
enregistrée hors palier (ex. `3.0`) n'est pas silencieusement écrasée. Le backend `Settings.Speed`
reste continu (clamp `0.25–4.0`) et le lecteur borne à `2.0` : une valeur au-delà joue à 2×.

```mermaid
flowchart TD
    A["Contrôle du flyout Réglages"] --> B["AppService.ApplyPlaybackSettings()"]
    B --> C["Settings.Save() — écriture settings.json"]
    B --> D["IPlayerManager.ApplySettings(settings)<br/>sur chaque VideoPlayer"]
    D --> E["ApplyVideoFit / ApplyLoop /<br/>ApplySpeed (à chaud)"]
    B --> F["StateChanged → fenêtre et tray se resynchronisent"]
```

`PlayerManager` mémorise les derniers `Settings` reçus et les **réapplique à chaque `Load`** :
les players fraîchement créés (démarrage, `Rebuild`) partent des défauts figés du constructeur
`VideoPlayer`, pas de `settings.json`. `AppService` pousse les settings au manager dès sa
construction. Les valeurs hors limites sont clampées dans les setters de `Settings`
(vitesse 0.25-4.0, cadrage restreint à cover/fit/fill).

### Icône et info-bulle du tray

Point d'accroche unique : le `Sync()` local de `App.BuildTray()`, déjà appelé sur chaque
`_service.StateChanged`. Deux diffs gardés en mémoire (`_lastTrayPaused`, `_lastTrayTooltip`)
évitent de reconstruire l'icône/tooltip sur un `StateChanged` qui ne change ni l'un ni l'autre
(ex. changement de vitesse).

- **Icône de marque** : `BuildBrandBitmap` dessine en mémoire un pictogramme (soleil + montagne,
  blanc sur fond vermillon `#FF3B21`, coins carrés) — pas l'icône générique .NET extraite de
  l'exe, pas d'asset `.ico` à maintenir. `Graphics.DrawIcon` a été essayé puis abandonné : il
  passe par un HDC GDI legacy qui ne préserve pas l'alpha une fois recomposé via `GetHicon()`
  (fond transparent ressorti opaque) — `Graphics.DrawImage` (bitmap → bitmap) est alpha-aware de
  bout en bout.
- **Icône lecture/pause** (pause manuelle seulement : une pause auto seule la laisse sur « lecture ») : badge crème/encre dessiné à l'exécution par-dessus l'icône de marque
  (`BuildStateIcon`, `Bitmap.GetHicon` + `Icon.FromHandle`) — `Icon.FromHandle` ne prend pas
  possession du HICON source (doc MS) : `DestroyIcon` (P/Invoke `user32.dll`) est appelé
  explicitement juste après l'assignation à `tray.Icon`, sinon chaque toggle fuit un handle GDI
  (recherche complète : [docs/research/tray-icon-state-tooltip.md](research/tray-icon-state-tooltip.md)).
  > ⚠️ **Piège d'ordonnancement (bug réel, corrigé)** : `tray.ForceCreate()` doit s'exécuter
  > **avant** le premier appel à `Sync()`. Tant que `TaskbarIcon.IsCreated` est faux, H.NotifyIcon
  > se contente de mémoriser le HICON assigné pour l'utiliser plus tard au `NIM_ADD`, sans appeler
  > `Shell_NotifyIcon` tout de suite — un `DestroyIcon` immédiat après ce `Sync()` prématuré détruit
  > donc le handle avant cet usage différé : le slot du tray se crée, mais reste vide (icône
  > invisible, constaté en usage réel).
- **Tooltip** : `Path.GetFileName(ActiveWallpaper)`, tronqué à 127 caractères (limite dure
  `NOTIFYICONDATAW.szTip`), ou `"Wallflow"` si aucun wallpaper actif.
- Le menu contextuel du tray (natif, non affecté par l'habillage Vermillon ci-dessus) gagne un
  séparateur avant `Quitter`.

### Reconstruction multi-écran

`SystemEvents.DisplaySettingsChanged` → `PlayerManager.Rebuild()` : dispose tous les
`VideoPlayer`, ré-énumère les écrans, recrée un player par écran, ré-applique le wallpaper courant
et les réglages de lecture. Brutal mais simple ; un changement d'écran est un événement rare.

> ⚠️ **Garde anti-boucle obligatoire** : recréer un lecteur (contexte D3D11 dans le WorkerW)
> émet lui-même un `DisplaySettingsChanged` — sans garde, Rebuild s'auto-alimentait à ~33 Hz
> (mp4 mesuré à 43 % CPU, retombé à ~7 % après correction). `Rebuild` compare donc une signature
> de la config réelle (`ScreenSig()` : bounds de `Screen.AllScreens`) et ne reconstruit que si
> elle a changé.

Tant que les hosts ont survécu, la **reprise de veille** (`SystemEvents.PowerModeChanged` = `Resume`) ne
ré-énumère pas les écrans et ne détruit pas les lecteurs : `IPlayerManager.ResyncLight()` recharge le wallpaper courant sur
place en gardant les lecteurs et les hosts Win32 vivants (simple `Load()`), sans passer par la
garde `ScreenSig` ni par le teardown complet de `Resync()`. Une image fixe est tenue par Windows :
rien à refaire. Un vrai changement d'écrans (nombre, taille ou
position, comparés par `ScreenSig()`) continue de passer par `Rebuild()` → `Resync()`. Les événements
`SystemEvents` arrivent sur un thread de pool : `AppService` les marshale vers le `Dispatcher`
(`OnUiThread`) avant de toucher aux players — pas de race sur le WorkerW entre un hook système et
la boucle UI. `OnUiThread` est un no-op si aucune `Application` (tests), dès le début de `Shutdown()`, ou si le `Dispatcher` a
réellement commencé son shutdown ; toute autre exception levée par l'action marshalée est **loggée**
(`Log.Warn`), plus jamais avalée par un `catch (InvalidOperationException)` par type — c'était la
cause racine n°1 du bureau noir définitif ci-dessous (`WallpaperHost.CreateHostFor` échoue avec
cette exception après 3 tentatives, et elle disparaissait silencieusement avant ce fix).

> ⚠️ **« Garder le host vivant » est une hypothèse, pas un fait** : après une veille prolongée,
> Explorer peut avoir réémis le WorkerW, détruisant avec lui les fenêtres hôtes — process vivant,
> journal muet, bureau noir jusqu'au prochain Apply manuel (constaté le 2026-08-20). Ni
> `ResyncLight` (qui rechargeait dans des hosts morts) ni `Rebuild` (qui sort tôt, la config
> d'écrans n'ayant pas bougé) ne rattrapaient ce cas. Deux protections depuis : un **guard** dans
> `EnsurePlayers` — si `WallpaperHost.HostsAlive()` est faux, teardown puis recréation, ce qui
> couvre d'un coup `Load`, `Resync`, `ResyncLight` et le watchdog — et un **`DispatcherTimer` 30 s**
> dans `PlayerManager` (5 s à l'origine, allongé une fois le rattrapage rendu fiable, voir ci-dessous),
> puisque aucun événement Windows ne signale une réémission du WorkerW (même rôle que le filet 10 s
> d'`ActivityMonitor`). Après chaque `Load` d'une vidéo, ce timer passe à 1 s jusqu'à la première image, puis pour
> 5 passages encore : une recoupure du diaporama sur 8 est suivie, 0,85 s plus tard, d'une réémission du
> WorkerW qui détruit l'hôte tout neuf (mesuré le 2026-12-12). `HostsAlive` teste `IsWindow` **et** la filiation au WorkerW *courant* : un
> handle simplement périmé reste souvent valide tout en n'étant plus composé.
>
> **Le rattrapage lui-même avait un trou** (corrigé) : `CreateHostFor` peut lever
> `InvalidOperationException` après ses 3 tentatives ; `EnsurePlayers` appelle alors `DisposePlayers()`
> **avant** de propager, ce qui vide `_entries` — et l'ancienne garde du watchdog
> (`_entries.Count > 0 && !HostsAlive()`) ne redéclenchait alors plus jamais, puisqu'un `_entries`
> vide la court-circuitait. `EnsureHostsAlive` teste désormais `_entries.Count == 0 || !HostsAlive()`.
> Combiné au fix `OnUiThread` ci-dessus (l'exception n'est plus avalée en silence), le bureau noir de
> ce scénario n'est plus définitif.

## Intégration bureau (WorkerW)

Le point non standard du projet. `WallpaperHost` envoie `SendMessage(Progman, 0x052C)` pour que le
shell crée la fenêtre WorkerW entre le fond d'écran natif et les icônes, puis y insère une fenêtre
enfant par écran, dimensionnée aux bounds du monitor. Chaque `VideoPlayer` reçoit ce HWND comme
`PlaybackHwnd` du moteur Media Foundation, qui rend directement dedans.

> ⚠️ Technique non documentée par Microsoft : peut casser sur une mise à jour de Windows.
> Référence d'implémentation : le code source de Lively Wallpaper.

Si aucun WorkerW n'est trouvé (cas de Windows 11 24H2 selon le code, non vérifié ici), l'hôte est créé
directement sous `Progman`.

Le shell peut recréer le WorkerW en cours de session (coupe/reprise du diaporama via
`IDesktopWallpaper`, ou `RestoreDesktop()` après un `Retirer le fond d'écran` — `SPI_SETDESKWALLPAPER`
fait réémettre le WorkerW par Explorer) : le HWND capturé par `Init()` devient alors périmé. Piège
constaté en usage réel : un handle périmé reste souvent un HWND *valide* auquel `CreateWindowEx`
réussit quand même (la fenêtre existe encore, juste plus composée à l'écran) — pas d'erreur Win32 à
détecter, donc le lecteur ne peint rien, écran noir permanent. Le succès de `CreateWindowEx` ne prouve donc rien à lui seul :
`CreateHostFor` relocalise le WorkerW (`Init()`) puis, après un court délai (`ShellSettleMs` =
120 ms, le temps qu'Explorer finisse une réémission asynchrone), vérifie que le host **et** son
WorkerW parent sont toujours vivants (`SurvivesShellSettle` : `IsWindow` + `GetParent`). En cas
d'échec, le host mort-né est détruit et une nouvelle tentative repart depuis `Init()` (jusqu'à
`HostCreationAttempts` = 3 — le pire cas observé en réel, trois réémissions enchaînées lors d'un
Retirer → Remettre, s'est résolu en une seule reprise).

L'hôte est créé **caché** (sans `WS_VISIBLE`) : vide, une fenêtre `Static` se peint en gris clair, et
c'était l'éclair vu à chaque Remettre. `PlayerManager` le montre (`PlayerPlatform.ShowHost`,
`SW_SHOWNA`) à l'événement `FirstFrame` de son lecteur, et le cache avant d'arrêter le lecteur.

`VideoPlayer` règle le moteur au constructeur (muet, boucle), puis `ApplySettings` pousse les réglages.
La source est un `MFByteStream` passé à `SetSourceFromByteStream` ; une nouvelle source remettant la
vitesse par défaut, `Load` la réapplique. Le cadrage passe par `UpdateVideoStream` (`VideoPlayer.Frame` :
cover rogne la source au centre, sur des pixels pairs, l'image produite prenant les proportions exactes
de ce rognage — sinon le moteur arrondit le rognage et borde l'image d'une colonne noire d'1 px ; fit et
fill gardent la source entière — la destination couvre
toujours tout l'hôte, `fit` la laisse à sa taille (bandes ajoutées par le moteur), `fill` la prend aux
proportions de la vidéo (Windows l'étire)) dès que la première image est prête. Les événements du moteur arrivent sur des threads Media Foundation et sont renvoyés au thread
propriétaire par `SynchronizationContext` : aucun verrou. Une pause posée avant la première image la
laisse affichée ; sans boucle, lever une pause ne relance pas une vidéo finie. La vitesse est bornée
à 2× : au-delà, le moteur reboucle avant la fin puis peut se figer. `Dispose` appelle `Shutdown` hors
du thread UI et l'attend 2 s au plus : il ne revient jamais si Explorer a détruit l'hôte en pleine
lecture. Pour l'éviter, un contrôle toutes les 250 ms met le lecteur en pause dès que sa fenêtre a disparu. Après une erreur de lecture, `PlayerManager` recrée les lecteurs avant de déclarer
le fichier illisible (un seul nouvel essai par fichier et par fenêtre de 10 minutes).

Le journal trace `Première image en N ms` et `Lecture impossible (…)`. Mesures du prototype (HD 520,
mp4 H.264 1080×1920, cover) : GPU ~30 % → ~10 % et mémoire privée 177-255 → 107-154 Mo par rapport à
libmpv (voir DESIGN.md).

> ⚠️ **Filet de dernier recours (`App.OnDispatcherUnhandledException`)** : si Media Foundation est
> absent (édition N de Windows), la création du lecteur lève une exception. Lors d'un clic dans la grille, elle
> remonte (`MainWindow.TryApply` ne gère que le retour `false` d'`Apply`) et tuerait le
> process sans ce filet : `App.xaml` câble `DispatcherUnhandledException` → `Log.Warn` + `MessageBox` +
> `e.Handled = true`, l'app continue de tourner. La restauration du dernier wallpaper au
> démarrage (`AppService` ctor) a son propre `try/catch`, qui journalise sans message à l'écran : un lecteur impossible à créer ou un host introuvable
> (`InvalidOperationException`, voir la note sur `EnsureHostsAlive` plus haut) n'y empêche pas le
> reste du démarrage (tray, fenêtre). `Settings.Save()` a le même traitement (`try/catch` +
> `Log.Warn`) que `Load()` : disque plein, dossier en lecture seule ou antivirus verrouillant le
> `.tmp` ne doivent pas faire remonter une `IOException` jusqu'à un Click handler. `Save()` renvoie
> `false` dans ce cas ; `AppService` lève alors `SettingsSaveFailed`, que `MainWindow` affiche en
> Snackbar « Réglage non enregistré » (un échec pendant le démarrage, avant l'ouverture de la
> fenêtre, reste dans le seul journal).

## Anti-flicker : coupure du diaporama Windows natif

Quand le fond natif de Windows est réglé en **`Diaporama Windows`**, son tick périodique repeint
l'écran en plein cadre à chaque changement d'image — par-dessus le `Wallpaper` de Wallflow, d'où un
flicker au rythme de l'intervalle configuré. Aucune notification système n'annonce ce repaint
(4 pistes testées et écartées, cf. PRD) : la stratégie est donc de **supprimer la cause** — couper le
diaporama tant qu'un `Wallpaper` est actif, le restaurer ensuite.

Deux couches, séparation nette :

- **Primitives COM** dans `WallpaperHost` (même frontière que le WorkerW, live-only, non testable
  unitairement) via `IDesktopWallpaper` (`CLSID_DesktopWallpaper`, dispo Windows 8+) :
  - `ReadSlideshow()` : lit le mode (`BackgroundType`), puis en mode 2 seulement l'état (`GetStatus()`) ; un état
    illisible vaut 0.
  - `CutSlideshow()` : capture best-effort (`GetSlideshow` → dossier via
    `IShellItem::GetDisplayName`, `GetSlideshowOptions` → intervalle + mélange) dans un
    `SlideshowSnapshot`, puis coupe le défilement — **la coupure (`Enable(false)`) est tentée même si
    la capture échoue** : l'objectif premier est de stopper le flicker, pas de capturer.
  - `StopSlideshow()` : `Enable(false)` seul, pour la recoupure.
  - `ResumeSlideshow(snapshot)` : `SHCreateItemFromParsingName` + `SHCreateShellItemArrayFromShellItem`
    → `SetSlideshow` + `SetSlideshowOptions` + `Enable(true)`. Renvoie `false` si le chemin noté
    (dossier ou fichier) n'existe plus ou si un appel COM échoue.
  - `ApplyFallbackWallpaper()` : pose l'image de secours, soit la plus récente de l'historique des fonds
    Windows (`BackgroundHistoryPath0` à `4`) encore sur le disque et hors dossier temporaire, sinon
    `%WINDIR%\Web\Wallpaper\Windows\img0.jpg`.
- **Décision** dans `PlayerManager`, testable via le seam `PlayerPlatform` : `PauseSlideshowIfActive()` et
  `EnsureSlideshowPaused()` ne coupent que si le diaporama **défile** (mode 2 **et** bits
  `DSS_ENABLED` et `DSS_SLIDESHOW` posés ensemble, soit `0x3`).
  Un diaporama réglé mais à l'arrêt (image posée, statut `0x1`) n'est pas coupé : `Enable(false)`
  effacerait le fond affiché avant que Wallflow ne le note, et le fond d'origine était perdu au
  Retirer (2026-12-12). No-op si déjà coupé, donc sans effet dans le cas nominal.
- **Orchestration** dans `AppService` (testable via le seam `IPlayerManager`) : capture au
  **premier affichage, retenu par un drapeau runtime `_slideshowCut`** remis à zéro au Retirer et au Quitter
  (un changement d'image d'un `Wallpaper` déjà actif ne recapture pas ; `Rebuild` non plus). Pour un GIF ou un
  WebP pas encore converti, capture et coupure attendent la fin de la conversion. Le drapeau vit en mémoire, jamais
  persisté — contrairement à `Settings.LastWallpaper`, qui reste non-null après un crash/relance :
  détecter la transition sur `LastWallpaper == null` aurait manqué la recapture au démarrage (la
  restauration retrouve un `LastWallpaper` déjà renseigné alors qu'aucun `Wallpaper` n'est encore
  affiché dans ce process — sinon le diaporama, relancé par le `Shutdown` précédent, n'était jamais
  recoupé). `RemoveWallpaper()` et `Shutdown()` appellent `ResumeCapturedSlideshow()` (restaure puis
  oublie). Le snapshot vit dans `Settings.SlideshowSnapshot`, **persisté dans settings.json**
  (issue 008, commit `3dbc384`) : après un crash, il survit et le diaporama est restauré au prochain
  `Retirer le fond d'écran` ou `Quitter` — plus de config de diaporama perdue. La capture ne
  **remplace** le snapshot persisté que si elle a réellement abouti (`?? l'existant`).
  Un diaporama coupé sans dossier lisible (`GetSlideshow` en échec) est noté
  `SlideshowSnapshot.FolderNotCaptured` : il ne remplace pas un snapshot persisté encore bon, et sert
  seul à poser une image de secours au Retirer/Quitter. Cette trace est oubliée à l'`Apply` suivant si
  rien n'est à couper et que le diaporama n'est plus **coupé** (`IsSlideshowCut()` : mode 2
  **sans** le bit `DSS_ENABLED`) — une image posée depuis à la main (statut `0x1`) ou un autre type de fond la rend
  périmée, sinon Retirer annonçait à tort « diaporama pas reparti » (2026-12-12).
  **Compromis assumé, à connaître** : un snapshot **avec dossier** hérité d'une session crashée survit
  à un `Apply` fait alors que l'Utilisateur est entre-temps passé à un **fond fixe**, et sera restauré
  au prochain `Retirer le fond d'écran` — un réglage qu'il avait délibérément abandonné. Priorité
  donnée à « ne jamais couper sans pouvoir restaurer » (US6) plutôt qu'à « ne jamais ressusciter un
  réglage abandonné » (US3/US4) ; pas changé tant que le cas ne s'observe pas.
- **Diaporama impossible à relancer** : si `ResumeSlideshow` renvoie `false`, `ResumeCapturedSlideshow()`
  pose l'image de secours, oublie le snapshot et rend un message, que l'appelant émet en dernier par
  `SlideshowRestoreFailed`. `App` l'affiche dans un `MessageBox`, sauf à la fermeture de session, où une
  boîte modale bloquerait la déconnexion : seul le journal garde alors la trace.
- **Garde-fou de re-coupure** (2026-08-13) : la coupure initiale tient dans le temps, mais rien
  n'empêchait un tiers de la défaire en cours de session — panneau Personnalisation, autre app.
  Une fois défaite, plus rien ne la reposait et le flicker revenait jusqu'au prochain redémarrage de
  l'app. `AppService` s'abonne donc à `SystemEvents.UserPreferenceChanged` et, sur
  `UserPreferenceCategory.Desktop`, appelle `EnsureSlideshowStillPaused()` — qui coupe un diaporama qui
  défile tant que Wallflow affiche un `Wallpaper` et que la première coupure a été tentée
  (`_slideshowCut`). Sans snapshot (diaporama réglé mais à l'arrêt à
  l'`Apply`), il le capture avant de le couper, pour le rendre au Retirer. `Enable()` écrit dans `Control Panel\Desktop`, et cet événement le signale. Notre propre
  `Enable(false)` le relève aussi — le second passage voit le diaporama déjà coupé et s'arrête, pas de
  boucle. **L'événement ne suffit pas** (mesuré le 2026-12-12) : relancé par programme depuis le
  statut `0x1` (image fixe posée avant la vidéo), le diaporama passe à `0x3` **sans aucun événement** ;
  depuis `0x0`, l'événement arrive parfois quand le statut vaut encore `0x1`, ~170 ms avant `0x3`.
  `AppService` relit donc aussi l'état toutes les 10 s (`DispatcherTimer`, même garde que l'événement,
  arrêté au Quitter). Coût : une lecture de registre et un `GetStatus` COM, seulement tant que Wallflow
  affiche un `Wallpaper`. Mesuré en réel : recoupé 5 fois sur 5 (vidéo seule) et 3 sur 3 (vidéo après une
  image), entre 2 et 12 s après la relance.
  **Le `Resync()` qui suit la re-coupure n'est pas optionnel** : `Enable()` fait réémettre le WorkerW
  par Explorer, donc les fenêtres hôtes en place deviennent orphelines et le bureau vire au **noir**.
  À l'`Apply` le problème ne se pose pas (la coupure y précède la création des hôtes) ; ici elle la
  suit. Vérifié en réel : après déclenchement, le host est recréé sous un WorkerW d'un **handle
  différent** (`10095736` → `12387960`). C'est un `Resync()` complet et pas un `ResyncLight()` —
  c'est le host Win32 qu'Explorer a détruit, pas seulement le lecteur.

> ⚠️ **Écarts réel vs intention (vérifiés live, Win10 19045)** — le PRD prévoyait de couper via
> l'effet de bord de `SetWallpaper(image courante)` et de détecter via `GetStatus() == DSS_ENABLED`.
> Les deux se sont révélés faux en programmatique : `SetWallpaper` **ne coupe pas** le diaporama
> (et `GetWallpaper(null)` renvoie vide pendant un diaporama), et `GetStatus` ne reporte
> `DSS_SLIDESHOW` que lorsqu'il est posé par l'app Réglages (reste `DSS_ENABLED` après tout appel COM).
> Signaux fiables retenus : détection par le registre `BackgroundType == 2`
> (`…\Explorer\Wallpapers`), coupure/reprise par `Enable(false)`/`Enable(true)` — round-trip vérifié
> `0x3 → 0x0 → 0x3`, `RestoreDesktop()` (SPI_SETDESKWALLPAPER) sur le chemin de sortie **ne clobbe
> pas** le diaporama relancé (les deux couches sont bien indépendantes).
>
> **Nuance ajoutée le 2026-08-13, corrigée le 2026-12-12** : relancer le diaporama (`Enable(true)`)
> donne `0x3` (`DSS_ENABLED | DSS_SLIDESHOW`) et `Enable(false)` donne `0x0`, tenu 4 min / 4 ticks.
> Poser une image fixe donne `0x1` seul : rien ne défile. Recouper dans cet état efface l'image
> (bureau noir) et la reposer réarme `0x1`, d'où une boucle sans fin. `EnsureSlideshowPaused()` ne
> recoupe donc que si `DSS_ENABLED` et `DSS_SLIDESHOW` sont posés.
>
> **Remesuré le 2026-12-12** (sonde qui relit `GetStatus` toutes les 50 ms) : le statut suit l'état
> réel, y compris en programmatique (`SetSlideshow` + `Enable(true)` → `0x3`) — la mesure du
> 2026-07-19 ci-dessus ne se reproduit plus. Poser une image (`SystemParametersInfo`) laisse
> `BackgroundType` à `2` mais passe le statut à `0x1` : le mode seul ne dit pas si le diaporama
> défile. La coupure à l'`Apply` suit donc le même critère que la recoupure : mode `2` **et**
> `DSS_ENABLED` + `DSS_SLIDESHOW`. `Enable(false)` efface `WallPaper` dans tous les états (`0x3` comme `0x1`).
>
> Également vérifié ce jour-là : `SystemEvents.UserPreferenceChanged` **se déclenche**
> (`Category=Desktop`) sur `Enable(true)`/`Enable(false)`. Cela ne contredit pas le PRD, qui avait
> écarté cet événement pour détecter le **tick** du diaporama — le tick reste indétectable ; c'est
> le **changement de réglage** qui est signalé.

## Surveillance d'activité

| Tâche | Déclencheur | Planning | Effet |
|-------|-------------|----------|-------|
| Détection plein écran / fenêtre maximisée | `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` (callback → `Poll()` immédiat) | immédiat | `GetForegroundWindow` + `GetWindowRect`/`GetWindowPlacement` → `ActivityMonitor.IsDesktopObscured` (décision pure, testée) → `autoPause` |
| Détection verrou de session | `SystemEvents.SessionSwitch` (`SessionLock`/`SessionUnlock`) | immédiat | `_sessionLocked` → `autoPause` |
| Détection batterie | `SystemEvents.PowerModeChanged` | immédiat | `PowerLineStatus` → `autoPause` |
| Économiseur d'énergie | `Poll()` périodique, ou tout autre déclencheur | 10 s au plus | état notifié à 1 ou 2, ou `SystemStatusFlag` à 1 → `autoPause` |
| Filet de sécurité | `DispatcherTimer` dans `ActivityMonitor` | toutes les 10 s (2 s à l'origine) | re-`Poll()` (le hook signale un changement de fenêtre active, pas une fenêtre déjà active qu'on maximise) |

Seule la fenêtre active est examinée, et la pause touche tous les écrans à la fois. L'état remonté n'agit
que si `Settings.AutoPauseEnabled` est vrai.

Déclenchement **événementiel** (hook WinEvent + notifications de power/session), le timer 10 s ne
sert plus que de filet. Aucun `Poll` n'est fait au démarrage : le premier vient du hook, d'un événement ou du
timer. Hook posé
via `SetWinEventHook(WINEVENT_OUTOFCONTEXT)` (callback sur le thread UI du Dispatcher, pas de race
sur `GetForegroundWindow`) ; échec du hook → simple warn (best-effort, le timer prend le relais).
Le contrôle de l'économiseur (`IsEnergySaverOn`) est distinct du
`PowerLineStatus` : sur un PC **branché** dont l'économiseur est activé, le wallpaper doit aussi se
mettre en pause. L'état notifié est seulement retenu à son arrivée : le timer le voit en 10 s au plus. `Poll` est **blindé** (try/catch) : il est appelé depuis des callbacks système où
une exception est fatale — un échec de détection ne doit jamais tuer l'app.

`IsDesktopObscured(window, bounds, showCmd, className)` est extraite en fonction **pure**
(testée par une matrice plein écran vrai / fenêtre maximisée / fenêtrée / `WorkerW` / `Shell_TrayWnd`
dans `ActivityMonitorTests`) : vraie sur plein écran géométrique (la fenêtre couvre tout `bounds`) **ou**
`showCmd == SW_SHOWMAXIMIZED` (`GetWindowPlacement`) — une fenêtre maximisée s'arrête à la zone de
travail (barre des tâches visible), donc le seul test géométrique la ratait avant ce fix. Le
garde-fou shell (`Progman`/`WorkerW`/`Shell_TrayWnd`, ne jamais se mettre en pause à cause de
soi-même ou du bureau) reste un test préalable inchangé. `ActivityMonitor` n'a plus de `Dispose()` :
`UnhookWinEvent` n'avait aucun appelant (process lifetime), et le champ a été retiré avec —
`AppService` garde désormais `ActivityMonitor` dans un champ (`_monitor`, pas une variable locale de
constructeur) pour que rien d'autre ne racine le délégué WinEvent passé à `SetWinEventHook`.

> ⚠️ **Économiseur ≠ mode d'alimentation.** Jusqu'au 2026-12-27, Wallflow comparait le mode d'alimentation
> (`PowerGetActiveOverlayScheme`) au GUID `961cc777-…`, qui est selon Microsoft Learn le mode « Better
> Battery » : une préférence qui peut rester en permanence, pas l'économiseur.
>
> **Deux sources, aucune ne couvre tout.** `SystemStatusFlag` (`GetSystemPowerStatus`) suit l'économiseur de
> batterie depuis Windows 10 (vérifié sur 22H2 le 2026-12-27). Depuis Windows 11 24H2, l'économiseur d'énergie
> le remplace, aussi sur secteur, et ce flag peut rester à 0 alors qu'il est activé ([mesuré par un
> autre projet](https://github.com/MF-DEEV/vorssaint-utils/pull/68)) : `winnt.h` renvoie à la notification `GUID_ENERGY_SAVER_STATUS` (0 désactivé, 1 standard,
> 2 économies élevées), reçue par `PowerSettingRegisterNotification`. Windows 10 accepte cet abonnement mais
> n'envoie rien. Le cas 24H2 n'a pas été essayé en réel.

## Persistance

Un seul fichier, `%LOCALAPPDATA%\Wallflow\settings.json`, réécrit en entier à chaque changement :

```json
{
  "LastWallpaper": "C:\\Users\\...\\ocean.mp4",
  "Recents": ["...max 10 chemins, plus récent en tête..."],
  "AutoStart": true,
  "AutoPauseEnabled": true,
  "VideoFit": "cover",
  "Loop": true,
  "Speed": 1.0,
  "SlideshowSnapshot": null,
  "DesktopSnapshot": null
}
```

Pas à côté de l'exe : le dossier portable peut être déplacé ou en lecture seule — LOCALAPPDATA
survit aux deux. `DesktopSnapshot` (`Image`, `Position`, `PerMonitor`, `Backup`) est écrit avant de poser une
image fixe ; une copie de l'image affichée est gardée si possible (pas pour une couleur unie, ni
si la copie échoue) jusqu'au Retirer ou au Quitter dans
`%LOCALAPPDATA%\Wallflow\fond-origine.jpg` (`Backup`), rendue si l'original a disparu d'ici le Retirer
ou si Windows le refuse.
Si le fond d'origine a déjà disparu du disque ou vit dans le dossier `Themes` de Windows (que Windows
réécrit), c'est cette copie qui est notée comme `Image`. Les copies par écran (`fond-origine-N.jpg`)
ne servent que dans ces deux derniers cas : si l'original d'un écran disparaît plus tard, sa copie n'est pas
rendue. Une fois le fond rendu, toutes ces copies (`fond-origine.jpg` comprise) sont
supprimées, sauf celle que Windows affiche ; si Windows refuse le fond, elles restent. À côté du fichier vit `%LOCALAPPDATA%\Wallflow\cache\` (mp4 convertis par
`WallpaperCache`, nommés par hash, purgés par `PruneOrphans` dès qu'ils ne correspondent plus à
un récent) et `%LOCALAPPDATA%\Wallflow\logs\` (journaux
rotatifs de `Log`). Écriture **atomique** : `settings.json.tmp` + `StreamWriter.Flush(true)` +
`File.Move(..., overwrite: true)` — une coupure de courant ne laisse jamais un JSON tronqué à la
place du dernier bon. Les `recents` stockent des **chemins**, pas des copies ; `Settings.Save()`
**purge** ceux qui ne pointent plus vers un fichier existant (`File.Exists`) — un fichier supprimé
par l'utilisateur disparaît de la grille *et* du JSON.

## Vignettes des récents

Aucun code de génération : l'API shell Windows (`IShellItemImageFactory`) fournit des miniatures
pour tous les formats supportés (c'est elle que l'Explorateur utilise). Appel par chemin, cache
disque géré par l'OS ; `Thumbnail` garde en plus les vignettes en mémoire tant que l'app tourne.

Deux protections de réactivité dans `MainWindow` :

- **Grille reconstruite seulement si nécessaire** (`RefreshGrid`) : clé = liste des récents +
  wallpaper actif ; un `StateChanged` de réglage (ex. changement de vitesse) ne redéclenche pas le
  décodage des vignettes.
- **Décodage asynchrone** (`BuildThumb`) : placeholder immédiat (nom du fichier), extraction
  shell sur le thread pool, remplacement via le `Dispatcher` à l'arrivée — l'ouverture de la
  fenêtre ne bloque plus sur les fichiers jamais miniaturisés par l'Explorateur (plusieurs
  centaines de ms chacun). Si la grille a été reconstruite entre-temps, le conteneur capturé est
  détaché : écrire dedans est un no-op. Échec de décodage : le placeholder reste.

## Intégrations externes

| Dépendance | Usage | Nature |
|-----------|-------|--------|
| Media Foundation (Windows) | décodage + rendu des vidéos | composant du système ; codecs HEVC / VP9 via le Microsoft Store |
| Vortice.MediaFoundation | accès à Media Foundation depuis .NET | package NuGet |
| ffmpeg (`ffmpeg.exe`) | conversion GIF/webp → mp4, gardée en cache tant que le fichier ne change pas et reste dans les récents (décodage webp animé : présent à partir de la version 9.0, absent de la 8.1 ; le commit épinglé du script l'a déjà) | binaire natif embarqué, build minimal GPL de 5,6 Mo (`tools/build-ffmpeg-min.sh`, contrôlé contre le build BtbN complet de 145 Mo par `tools/verify-ffmpeg-min.sh`) |
| H.NotifyIcon | icône et menu de la zone de notification | package NuGet |
| WPF-UI | contrôles de la fenêtre (habillage Vermillon) et thème sombre du menu du tray | package NuGet |
| Runtime .NET 8 Desktop | exécution de l'app (`tools/package.ps1` ne l'embarque pas dans le zip) | à installer sur le PC |
| Planificateur de tâches, registre `Run` | relance au réveil et démarrage avec Windows | composants du système (`schtasks.exe`) |

Aucun service réseau : pas de télémétrie, pas de mise à jour automatique, rien ne sort de la machine.
