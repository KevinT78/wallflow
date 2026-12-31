# Architecture technique — annexe

> **Niveau 2 / 2** — Annexe technique, pour le développeur qui reprend le code.
> Vue produit : [VUE-PRODUIT.md](./VUE-PRODUIT.md) · Glossaire : [../CONTEXT.md](../CONTEXT.md) ·
> Décisions produit : [../DESIGN.md](../DESIGN.md).
> Les diagrammes ci-dessous sont en **Mermaid** : ils s'affichent directement sur GitHub.
> _Généré au commit `699c035` (2026-12-28)._
<!-- doc-provenance: commit=699c035 generated=2026-12-28 -->

## En bref : qui fait quoi

Pour une animation, Wallflow glisse sa propre fenêtre entre le fond Windows et les icônes, une par
écran. Cette fenêtre, l'**hôte**, est l'enfant du **WorkerW**, une fenêtre du bureau que l'Explorateur
peut recréer à tout moment : c'est la source de la plupart des pièges décrits ici. Une image fixe, elle,
est posée comme fond Windows.

| Pour modifier… | Ouvre… |
|---|---|
| les règles : appliquer, retirer, pauses, moment où l'on rend le diaporama | `AppService` |
| les lecteurs par écran, la surveillance des hôtes, la décision de couper le diaporama | `PlayerManager` |
| la lecture vidéo (Media Foundation) | `VideoPlayer` |
| tout appel au bureau Windows, dont `IDesktopWallpaper` | `WallpaperHost` |
| la détection plein écran, verrou, batterie, économiseur d'énergie | `ActivityMonitor` |
| la conversion GIF / WebP | `WallpaperCache` |

Pour compiler : [README](../README.md#compiler). Avant de lancer les tests :
[Lancer les tests sans toucher au vrai bureau](#lancer-les-tests-sans-toucher-au-vrai-bureau).

**Frontières** (décision figée) :

- Le WinAPI du bureau et de l'activité **et le COM `IDesktopWallpaper`** (diaporama natif) restent dans
  `WallpaperHost` et `ActivityMonitor`, tout Media Foundation dans `VideoPlayer`. Trois appels ponctuels
  restent chez leur utilisateur : vignettes (`Thumbnail`), icône du tray (`App`), taille et existence de
  l'hôte (`VideoPlayer`).
- `AppService` et `PlayerManager` n'ont aucun P/Invoke et se testent sans écran. L'orchestration du
  diaporama vit dans `AppService` (transitions), pas dans le code COM ; `PlayerManager` décide de la
  coupure sur l'état lu, des nouveaux essais et de la surveillance des hôtes.
- Deux points d'injection : `AppService` reçoit un `IPlayerManager` (mock dans `tests/Wallflow.Tests/`),
  `PlayerManager` un `PlayerPlatform` (la plupart de ses appels au vrai bureau). Capture et restauration
  du fond, relance du diaporama et image de secours appellent `WallpaperHost` directement. Le reste est
  instancié en concret.

## Intégration bureau (WorkerW)

Le point non standard du projet. `WallpaperHost` envoie `SendMessage(Progman, 0x052C)` pour que le
shell crée la fenêtre WorkerW entre le fond d'écran natif et les icônes, puis y insère une fenêtre
enfant par écran, dimensionnée aux bounds du monitor. Chaque `VideoPlayer` reçoit ce HWND comme
`PlaybackHwnd` du moteur Media Foundation, qui rend directement dedans.

> ⚠️ Technique non documentée par Microsoft : peut casser sur une mise à jour de Windows.
> Référence d'implémentation : le code source de Lively Wallpaper.

Si aucun WorkerW n'est trouvé (cas de Windows 11 24H2 selon le code, non vérifié ici), l'hôte est créé
directement sous `Progman`.

### Un hôte créé peut déjà être mort

Le shell peut recréer le WorkerW en cours de session : à la coupure ou à la reprise du diaporama
(`IDesktopWallpaper`), ou après `RestoreDesktop()`, dont le `SPI_SETDESKWALLPAPER` le fait réémettre par
l'Explorateur. Le HWND capturé par `Init()` est alors périmé, mais reste souvent *valide* :
`CreateWindowEx` y réussit, sans erreur Win32, dans une fenêtre qui n'est plus composée à l'écran. Le
lecteur ne peint rien, écran noir permanent.

Le succès de `CreateWindowEx` ne prouve donc rien. `CreateHostFor` :

1. relocalise le WorkerW (`Init()`) et crée l'hôte ;
2. attend `ShellSettleMs` (120 ms), le temps qu'une réémission asynchrone finisse ;
3. vérifie que l'hôte **et** son WorkerW parent sont vivants (`SurvivesShellSettle` : `IsWindow` +
   `GetParent`) ;
4. sinon détruit l'hôte mort-né et reprend à l'étape 1, `HostCreationAttempts` = 3 tentatives au plus. Le
   pire cas observé, trois réémissions enchaînées lors d'un Retirer → Remettre, s'est résolu en une reprise.

L'hôte est créé **caché** (sans `WS_VISIBLE`) : vide, une fenêtre `Static` se peint en gris clair, et
c'était l'éclair vu à chaque Remettre. `PlayerManager` le montre (`PlayerPlatform.ShowHost`,
`SW_SHOWNA`) à l'événement `FirstFrame` de son lecteur, et le cache avant d'arrêter le lecteur.

### Ce que `VideoPlayer` doit respecter

- **Réglages** : muet et boucle au constructeur, le reste par `ApplySettings`. Une nouvelle source
  (`MFByteStream` passé à `SetSourceFromByteStream`) remet la vitesse par défaut : `Load` la réapplique.
- **Cadrage**, posé par `UpdateVideoStream` dès que la première image est prête. Calcul dans
  `VideoPlayer.Frame` :
  - `cover` rogne la source au centre, sur des pixels pairs, et l'image produite prend les proportions
    exactes de ce rognage. Sinon le moteur arrondit le rognage : une colonne noire d'1 px apparaît au bord.
  - `fit` garde la source entière ; le moteur ajoute les bandes.
  - `fill` garde la source entière, dans une image aux proportions de la vidéo ; Windows l'étire à la
    taille de l'hôte.
- **Threads** : les événements du moteur arrivent sur des threads Media Foundation et sont renvoyés au
  thread propriétaire par `SynchronizationContext`, sans verrou.
- **Pause** : posée avant la première image, elle la laisse affichée. Sans boucle, lever une pause ne
  relance pas une vidéo finie.
- **Vitesse** : 2× au plus. Au-delà, le moteur reboucle avant la fin, puis peut se figer.
- **Arrêt** : `Dispose` appelle `Shutdown` hors du thread UI et l'attend 2 s au plus, car il ne revient
  jamais si l'Explorateur a détruit l'hôte en pleine lecture. Pour l'éviter, un contrôle toutes les
  250 ms met en pause un lecteur dont la fenêtre a disparu.
- **Erreur** : `PlayerManager` recrée les lecteurs une fois avant de déclarer le fichier illisible (un
  seul nouvel essai par fichier et par fenêtre de 10 minutes).

Le journal trace `Première image en N ms` et `Lecture impossible (…)`. Mesures du prototype (HD 520,
mp4 H.264 1080×1920, cover) : GPU ~30 % → ~10 % et mémoire privée 177-255 → 107-154 Mo par rapport à
libmpv (voir DESIGN.md).

## Cycle de vie de la lecture

La lecture dépend de **deux booléens indépendants**, `manualPause` et `autoPause` : elle ne tourne que
si les deux sont à `false`. C'est le point de design le plus piégeux : la fin d'un jeu plein écran
remet `autoPause` à `false`, mais ne doit jamais toucher à une pause manuelle posée avant.

`autoPause` se déclenche sur plein écran, fenêtre maximisée, session verrouillée, batterie ou économiseur
d'énergie (détection : [Surveillance d'activité](#surveillance-dactivité)). Le tout est débrayable via
`Settings.AutoPauseEnabled` (`AppService.SetAutoPauseEnabled`) : le dernier état brut remonté par le
monitor est gardé (`_lastMonitorShouldPause`) pour que (dés)activer le réglage recalcule immédiatement
`autoPause`, sans attendre le prochain changement d'état du monitor.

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

La validation d'entrée (existence du fichier, extension dans la liste supportée) est la seule
frontière de confiance du produit : tout le reste est local et mono-utilisateur.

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

### Démarrage (clé `Run`)

1. Windows lance `wallflow.exe` (clé `HKCU\...\Run`, écrite par l'app elle-même).
2. Mutex nommé single-instance : une deuxième instance active la fenêtre de la première et quitte —
   sauf si l'argument `--wake-relaunch` est présent (« Relance au réveil » ci-dessous), auquel cas elle quitte silencieusement
   sans réveiller la fenêtre.
3. L'app **réécrit sa clé `Run` avec son chemin courant à chaque lancement** (ou la supprime si
   le démarrage auto est désactivé) — c'est ce qui rend le zip portable déplaçable sans casser l'auto-start (décision DESIGN.md).
4. Avec `--tray` (clé `Run` et tâche de réveil), démarrage dans le tray, sans fenêtre ; lancée à la main,
   l'app ouvre sa fenêtre. Dans les deux cas, si `lastWallpaper` existe encore sur disque → `Apply`.

### Relance au réveil (tâche planifiée)

La clé `Run` ne se rejoue qu'à l'ouverture de session. Si Windows a tué le process pendant une veille
prolongée, une tâche `schtasks` le relance (`AppService.BuildWakeTaskArgs` / `WriteWakeTask`, appelée par
`WriteRunKey` à chaque lancement) :

| Tâche planifiée | Déclencheur | Action | Portée |
|---|---|---|---|
| `Wallflow_WakeRelaunch` | Event log `System`, `Microsoft-Windows-Power-Troubleshooter` EventID=1 (sortie de veille / veille prolongée) | `wallflow.exe --tray --wake-relaunch` | créée/retirée avec `Settings.AutoStart` (même toggle que la clé `Run`) ; utilisateur courant, sans élévation |

Si l'app tournait déjà au réveil, le mutex fait sortir ce lancement, et `--wake-relaunch` évite d'ouvrir la
fenêtre. Seul un process disparu pendant la veille est vraiment relancé.

Un `schtasks` impossible à lancer est journalisé (`Log.Warn`), jamais bloquant pour le démarrage. Sans
démarrage auto, l'échec de la suppression est attendu (tâche absente) : il est tracé en information, pas en
avertissement.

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

## Conversion des GIF et WebP

Le lecteur de Windows ne lit ni les GIF ni les WebP : `WallpaperCache` les convertit en mp4 dans
`%LOCALAPPDATA%\Wallflow\cache` (clé = chemin + taille + date). Les `recents` et `settings.json` gardent
le **chemin d'origine**.

- **Pendant la conversion**, l'ancien fond reste affiché, et le diaporama Windows continue s'il n'était
  pas déjà coupé.
- **En cas d'échec** ou sans `ffmpeg.exe` : message d'erreur et retour au fond précédent.
- **À la fin**, le test « toujours actif » se fait dans le lambda dispatché sur le thread UI, pour qu'une
  conversion périmée n'écrase pas un `Apply` plus récent.
- **Durée** : ffmpeg est tué au bout de 2 minutes (`WaitForExit(120_000)`, puis
  `Kill(entireProcessTree: true)`), mais seulement tant que Wallflow tourne : quitter avant ne
  l'arrête pas.
- **Ordre à garder** : lire stderr (`-loglevel error`) **avant** `WaitForExit`, sinon deadlock de pipe.
  Il est journalisé quand ffmpeg sort en erreur.
- **Ménage** : `PruneOrphans` supprime les mp4 sans récent correspondant, après chaque changement qui
  peut faire sortir un fichier des récents (éviction au-delà de 10, retrait manuel, source supprimée
  constatée au démarrage). `PruneStaleTmp` supprime les `.tmp.mp4` d'une conversion interrompue, au
  démarrage seulement : aucune conversion ne peut alors être en cours.

## Changement d'écrans et retour de veille

### Écran branché, débranché ou redimensionné

`SystemEvents.DisplaySettingsChanged` → `PlayerManager.Rebuild()` : supprime tous les `VideoPlayer`,
ré-énumère les écrans, recrée un lecteur par écran, ré-applique le wallpaper courant et les réglages de
lecture. Brutal mais simple ; un changement d'écran est un événement rare.

> ⚠️ **Garde anti-boucle obligatoire** : recréer un lecteur (contexte D3D11 dans le WorkerW)
> émet lui-même un `DisplaySettingsChanged` — sans garde, Rebuild s'auto-alimentait à ~33 Hz
> (mp4 mesuré à 43 % CPU, retombé à ~7 % après correction). `Rebuild` compare donc une signature
> de la config réelle (`ScreenSig()` : bounds de `Screen.AllScreens`) et ne reconstruit que si
> elle a changé.

### Retour de veille et bureau noir

À la reprise (`SystemEvents.PowerModeChanged` = `Resume`), `ResyncLight()` recharge le wallpaper dans
les lecteurs existants, sans la garde `ScreenSig` ni la destruction complète de `Resync()`. Une image
fixe est tenue par Windows : rien à refaire. Un vrai changement d'écrans (nombre, taille ou position)
passe par `Rebuild()` → `Resync()`.

> ⚠️ **Les hôtes peuvent être morts au réveil.** Après une veille prolongée, l'Explorateur peut avoir
> recréé le WorkerW et détruit les hôtes : process vivant, bureau noir, et aucun événement Windows ne
> le signale. Deux protections :
>
> - `EnsurePlayers` détruit puis recrée tout si `WallpaperHost.HostsAlive()` est faux. Cela couvre
>   `Load`, `Resync`, `ResyncLight` et la surveillance périodique ; pas `Rebuild`, qui sort avant si les
>   écrans n'ont pas changé.
> - Un timer de `PlayerManager` contrôle les hôtes toutes les 30 s. Après le `Load` d'une vidéo, il
>   passe à 1 s jusqu'à la première image, puis pour 5 passages : une recoupure du diaporama sur 8
>   est suivie, 0,85 s plus tard, d'une recréation du WorkerW qui détruit l'hôte tout neuf (mesuré le
>   2026-12-12).

À ne pas casser :

- `HostsAlive` teste `IsWindow` **et** le rattachement au WorkerW courant : un handle périmé reste
  souvent valide.
- `EnsureHostsAlive` teste `_entries.Count == 0 || !HostsAlive()`. Quand `CreateHostFor` échoue après
  3 tentatives (`InvalidOperationException`), `_entries` est vide : sans le premier test, la surveillance
  ne repartirait jamais.
- Les événements `SystemEvents` arrivent sur un thread de pool ; `OnUiThread` les renvoie au
  `Dispatcher` avant de toucher aux lecteurs. Il ne fait rien sans `Application` (tests), dès le début
  de `Shutdown()`, ou si le `Dispatcher` s'arrête. Toute autre exception est journalisée : ne pas la
  filtrer par type, un bureau noir définitif était passé inaperçu ainsi.

## Diaporama Windows : quand et comment le couper

Quand le fond natif de Windows est réglé en **`Diaporama Windows`**, chaque changement d'image repeint
l'écran par-dessus le `Wallpaper` de Wallflow, d'où un flicker au rythme de l'intervalle configuré. Aucune
notification système n'annonce ce repaint (4 pistes testées et écartées, cf.
[PRD](./PRD-anti-flicker-diaporama.md)) : Wallflow **supprime la cause**, il coupe le diaporama tant qu'un
`Wallpaper` est actif et le restaure ensuite.

### Quand couper le diaporama

On coupe seulement si `BackgroundType == 2` (registre, `…\Explorer\Wallpapers`) **et** si `GetStatus` a les
bits `DSS_ENABLED` et `DSS_SLIDESHOW` (`0x3`). Le mode seul ne suffit pas : poser une image
(`SystemParametersInfo`) le laisse à `2`.

| `GetStatus` | État en mode 2 | Couper ? |
|---|---|---|
| `0x3` (`DSS_ENABLED` + `DSS_SLIDESHOW`) | le diaporama défile | oui |
| `0x1` (`DSS_ENABLED` seul) | une image fixe est posée, rien ne défile | non : le fond affiché serait effacé avant d'être noté, donc perdu au Retirer ; recouper ici donne un bureau noir, puis une boucle sans fin si on repose l'image |
| `0x0`, ou `0x2` (relevé le 2026-12-12) : sans le bit `DSS_ENABLED` | déjà coupé (`IsSlideshowCut()`) | rien à faire |

La décision est dans `PlayerManager` (`PauseSlideshowIfActive()`, `EnsureSlideshowPaused()`), testable via
`PlayerPlatform`. Un état illisible vaut `0x0` : rien n'est coupé.

Mesuré sur Windows 10 19045 (dernière mesure du statut : 2026-12-12) :

- `Enable(false)` coupe (`0x0`) et `Enable(true)` relance (`0x3`). `Enable(false)` efface `WallPaper`
  dans tous les états.
- `SetWallpaper(image courante)` ne coupe pas le diaporama, contrairement à ce que prévoyait le PRD.
  `GetWallpaper(null)` renvoie vide pendant un diaporama.
- `RestoreDesktop()` ne défait pas un diaporama relancé.
- `UserPreferenceChanged` (`Category=Desktop`) signale un changement de réglage, jamais le passage
  d'une image à la suivante, qui reste indétectable.

### Les appels à Windows

Dans `WallpaperHost` (même frontière que le WorkerW, non testable unitairement), via `IDesktopWallpaper`
(`CLSID_DesktopWallpaper`, Windows 8+) :

- `ReadSlideshow()` : lit le mode, puis le statut en mode 2 seulement.
- `CutSlideshow()` : note le dossier (`GetSlideshow`, `IShellItem::GetDisplayName`), l'intervalle et le
  mélange (`GetSlideshowOptions`) dans un `SlideshowSnapshot`, puis coupe. **La coupure est tentée même si
  la capture échoue** : l'objectif premier est de stopper le flicker, pas de capturer.
- `StopSlideshow()` : `Enable(false)` seul, pour la recoupure.
- `ResumeSlideshow(snapshot)` : `SHCreateItemFromParsingName` + `SHCreateShellItemArrayFromShellItem` →
  `SetSlideshow` + `SetSlideshowOptions` + `Enable(true)`. Renvoie `false` si le chemin noté (dossier ou
  fichier) n'existe plus ou si un appel COM échoue.
- `ApplyFallbackWallpaper()` : pose l'image de secours, soit la plus récente de l'historique des fonds
  Windows (`BackgroundHistoryPath0` à `4`) encore sur le disque et hors dossier temporaire, sinon
  `%WINDIR%\Web\Wallpaper\Windows\img0.jpg`.

### De la première coupure au Retirer

`AppService` décide du moment (testable via `IPlayerManager`).

- **Une seule capture par affichage**, retenue par le drapeau `_slideshowCut`, remis à zéro au Retirer et au
  Quitter. Changer d'image ou `Rebuild` ne recapture pas. Pour un GIF ou un WebP pas encore converti,
  capture et coupure attendent la fin de la conversion.
- **Ce drapeau vit en mémoire, jamais persisté.** Se fier à `Settings.LastWallpaper == null` raterait le
  démarrage : la restauration retrouve un `LastWallpaper` déjà renseigné alors que rien n'est encore
  affiché, et le diaporama relancé par le `Shutdown` précédent ne serait pas recoupé.
- **Le snapshot, lui, est persisté** (`Settings.SlideshowSnapshot`, issue 008, commit `3dbc384`) : après un
  crash, le diaporama est restauré au prochain `Retirer le fond d'écran` ou `Quitter`, par
  `ResumeCapturedSlideshow()`, qui restaure puis oublie. Une capture ne remplace le snapshot persisté que
  si elle a abouti.
- **Coupé sans dossier lisible** (`GetSlideshow` en échec) : noté `SlideshowSnapshot.FolderNotCaptured`. Il
  ne remplace pas un snapshot encore bon, et sert seul à poser une image de secours au Retirer/Quitter.
  Cette trace est oubliée à l'`Apply` suivant si rien n'est à couper et que le diaporama n'est plus coupé
  (image posée depuis à la main, autre type de fond) : sinon Retirer annonçait à tort « diaporama pas
  reparti ».

**Compromis assumé, à connaître.** Un snapshot **avec dossier** hérité d'une session crashée survit à un
`Apply` fait alors que l'Utilisateur est entre-temps passé à un **fond fixe**, et sera restauré au prochain
`Retirer le fond d'écran` : un réglage qu'il avait délibérément abandonné. « Ne jamais couper sans pouvoir
restaurer » (US6) passe avant « ne jamais ressusciter un réglage abandonné » (US3/US4) ; pas changé tant que
le cas ne s'observe pas.

### Le diaporama ne peut pas repartir

Si `ResumeSlideshow` renvoie `false`, `ResumeCapturedSlideshow()` pose l'image de secours, oublie le snapshot
et rend un message, que l'appelant émet en dernier par `SlideshowRestoreFailed`. `App` l'affiche dans un
`MessageBox`, sauf à la fermeture de session, où une boîte modale bloquerait la déconnexion : seul le journal
garde alors la trace.

### Relancé en cours de session

Le panneau Personnalisation ou une autre app peut relancer le diaporama. `EnsureSlideshowStillPaused()` le
recoupe s'il défile, tant que Wallflow affiche un `Wallpaper` et que la première coupure a été tentée
(`_slideshowCut`). Sans snapshot (diaporama à l'arrêt à l'`Apply`), il le capture d'abord, pour le rendre au
Retirer. Deux déclencheurs :

- **`SystemEvents.UserPreferenceChanged`**, catégorie `Desktop` : `Enable()` écrit dans
  `Control Panel\Desktop`, et cet événement le signale. Notre propre `Enable(false)` le relève aussi, mais le
  second passage voit le diaporama déjà coupé et s'arrête : pas de boucle.
- **Une relecture toutes les 10 s** (`DispatcherTimer`, même garde, arrêté au Quitter), car l'événement ne
  suffit pas : relancé par programme depuis `0x1` (image fixe posée avant la vidéo), le diaporama passe à
  `0x3` **sans aucun événement** ; depuis `0x0`, l'événement arrive parfois quand le statut vaut encore
  `0x1`, ~170 ms avant `0x3`. Coût : une lecture de registre et un `GetStatus` COM, seulement tant que
  Wallflow affiche un `Wallpaper`.

Mesuré le 2026-12-12 : recoupé 5 fois sur 5 (vidéo seule) et 3 sur 3 (vidéo après une image), entre 2 et 12 s
après la relance.

> ⚠️ **Le `Resync()` qui suit la recoupure n'est pas optionnel.** `Enable()` fait réémettre le WorkerW par
> l'Explorateur : les hôtes en place deviennent orphelins et le bureau vire au **noir** (vérifié en réel :
> l'hôte est recréé sous un WorkerW d'un autre handle). Il faut un `Resync()` complet, pas un
> `ResyncLight()` : c'est l'hôte Win32 qui est détruit, pas seulement le lecteur. À l'`Apply` le problème ne
> se pose pas, la coupure y précède la création des hôtes.

## Surveillance d'activité

| Tâche | Déclencheur | Planning | Effet |
|-------|-------------|----------|-------|
| Détection plein écran / fenêtre maximisée | `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` (callback → `Poll()` immédiat) | immédiat | `GetForegroundWindow` + `GetWindowRect`/`GetWindowPlacement` → `ActivityMonitor.IsDesktopObscured` (décision pure, testée) → `autoPause` |
| Détection verrou de session | `SystemEvents.SessionSwitch` (`SessionLock`/`SessionUnlock`) | immédiat | `_sessionLocked` → `autoPause` |
| Détection batterie | `SystemEvents.PowerModeChanged` | immédiat | `PowerLineStatus` → `autoPause` |
| Économiseur d'énergie | `Poll()` périodique, ou tout autre déclencheur | 10 s au plus | état notifié à 1 ou 2, ou `SystemStatusFlag` à 1 → `autoPause` |
| Filet de sécurité | `DispatcherTimer` dans `ActivityMonitor` | toutes les 10 s | re-`Poll()` (le hook signale un changement de fenêtre active, pas une fenêtre déjà active qu'on maximise) |

Seule la fenêtre active est examinée, et la pause touche tous les écrans à la fois. L'état remonté n'agit
que si `Settings.AutoPauseEnabled` est vrai. Aucun `Poll` n'est fait au démarrage : le premier vient du
hook, d'un événement ou du timer.

- **Hook** : posé via `SetWinEventHook(WINEVENT_OUTOFCONTEXT)`, callback sur le thread UI du Dispatcher,
  donc pas de race sur `GetForegroundWindow`. S'il échoue, simple avertissement au journal : le timer prend
  le relais.
- **Garder `_monitor` en champ** d'`AppService`, pas en variable locale du constructeur : il est ce qui
  garde référencé le délégué WinEvent passé à `SetWinEventHook`. Le hook n'est jamais décroché, il vit
  autant que le process.
- **`Poll` est blindé** (try/catch) : il est appelé depuis des callbacks système où une exception est
  fatale. Un échec de détection ne doit jamais tuer l'app.
- **`IsDesktopObscured(window, bounds, showCmd, className)`** est une fonction **pure**, testée dans
  `ActivityMonitorTests` (plein écran, maximisée, fenêtrée, `WorkerW`, `Shell_TrayWnd`). Vraie si la fenêtre
  couvre tout `bounds` **ou** si `showCmd == SW_SHOWMAXIMIZED` (`GetWindowPlacement`) : une fenêtre maximisée
  s'arrête à la zone de travail, le test géométrique seul la raterait. Test préalable : jamais de pause à
  cause du shell (`Progman`, `WorkerW`, `Shell_TrayWnd`), c'est-à-dire de soi-même ou du bureau.
- **L'économiseur** (`IsEnergySaverOn`) est distinct du `PowerLineStatus` : sur un PC **branché** dont
  l'économiseur est activé, le wallpaper doit aussi se mettre en pause. L'état notifié est seulement retenu
  à son arrivée : le timer le voit en 10 s au plus.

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

## Fichiers illisibles et autres échecs

### Windows ne lit pas le fichier

L'échec n'est connu qu'après le retour d'`Apply` : événement `Error` de `IMFMediaEngine`, image refusée par
Windows ou conversion ratée. Pour une vidéo, `PlayerManager` recrée d'abord les lecteurs une fois (erreur
passagère). Une vidéo qui ne donne aucune image 10 s après son chargement (`FirstFrameTimeout`) suit le même
chemin.

`AppService.OnPlaybackError` ré-applique ensuite le wallpaper précédent, ou retire le fond s'il n'y en avait
pas ou si son fichier a disparu, puis remonte le message jusqu'à la Snackbar, visible seulement si la fenêtre
est ouverte. `LastWallpaper` revient à l'ancien ; le fichier fautif reste dans les `Récents`. Exception :
ré-appliquer le fichier déjà actif ne laisse aucun précédent où revenir, il reste donc le wallpaper courant
même en échec.

### Le lecteur ne peut pas être créé

> ⚠️ Si Media Foundation est absent (édition N de Windows), la création du lecteur lève une exception. Lors
> d'un clic dans la grille, elle remonte (`MainWindow.TryApply` ne gère que le retour `false` d'`Apply`) et
> tuerait le process sans le filet `App.OnDispatcherUnhandledException` : `Log.Warn` + `MessageBox` +
> `e.Handled = true`, l'app continue de tourner.

Au démarrage, la restauration du dernier wallpaper (constructeur d'`AppService`) a son propre `try/catch`,
qui journalise sans message à l'écran : un lecteur impossible à créer ou un hôte introuvable
(`InvalidOperationException`) n'empêche ni le tray ni la fenêtre d'apparaître.

### `settings.json` ne s'écrit pas

Disque plein, dossier en lecture seule ou antivirus verrouillant le `.tmp` : `Settings.Save()` attrape
l'erreur, comme `Load()`, pour qu'aucune `IOException` ne remonte jusqu'à un Click handler. Il renvoie
`false` ; `AppService` lève alors `SettingsSaveFailed`, que `MainWindow` affiche en Snackbar « Réglage non
enregistré ». Un échec pendant le démarrage, avant l'ouverture de la fenêtre, reste dans le seul journal.

## Persistance

Tout vit dans `%LOCALAPPDATA%\Wallflow\`, pas à côté de l'exe : le dossier portable peut être déplacé
ou en lecture seule.

| Fichier | Contenu | Supprimé |
|---|---|---|
| `settings.json` | réglages, récents, fond et diaporama à rendre | aucun code ne le supprime ; réécrit en entier à chaque changement |
| `fond-origine.jpg` | copie du fond affiché avant une image fixe (`Backup`) | une fois le fond rendu |
| `fond-origine-N.jpg` | même copie, par écran, si les écrans ont des images différentes | une fois le fond rendu |
| `cache\` | mp4 convertis par `WallpaperCache`, nommés par hash | dès qu'ils ne correspondent plus à un récent |
| `logs\` | un journal par jour, `wallflow-YYYYMMDD.log` (`Log`) | après 14 jours, au démarrage (`PruneOldLogs`) |

Contenu de `settings.json` :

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

**Fond d'origine.** `DesktopSnapshot` (`Image`, `Position`, `PerMonitor`, `Backup`) est écrit avant de
poser une image fixe.

- La copie n'est pas faite pour une couleur unie, et peut échouer.
- Elle est rendue si l'original a disparu d'ici le Retirer, ou si Windows le refuse.
- Si l'original a déjà disparu à la capture, ou vit dans le dossier `Themes` (que Windows réécrit),
  c'est la copie qui est notée comme `Image`.
- Les copies par écran ne servent que dans ce dernier cas : si l'original d'un écran disparaît plus
  tard, sa copie n'est pas rendue.
- Après restauration, toutes les copies sont supprimées sauf celle que Windows affiche. Si Windows
  refuse le fond, elles restent.

**Écriture atomique** : `settings.json.tmp`, `Flush(true)`, puis `File.Move(..., overwrite: true)`. Une
coupure de courant ne laisse jamais un JSON tronqué à la place du dernier bon.

**Récents** : ce sont des chemins, pas des copies. `Settings.Save()` retire ceux dont le fichier
n'existe plus, de la grille comme du JSON.

## Lancer les tests sans toucher au vrai bureau

`dotnet test tests/Wallflow.Tests` (xunit), aussi lancé par GitHub Actions à chaque PR et à chaque push sur
`master` (`.github/workflows/tests.yml`).

> ⚠️ Tout test qui touche aux réglages doit utiliser `TestIsolation` : c'est la seule protection du vrai
> `settings.json`.

Le journal, le cache, la clé `Run` et la tâche de réveil sont protégés même si un test l'oublie, par
`TestAssemblyState` au chargement de l'assemblage.

`TestIsolation` règle `Settings.DirOverride`, `AppService.SkipRunKey`, `AppService.Schtasks`,
`WallpaperCache.Disabled` (pas de ffmpeg), `WallpaperCache.DirOverride`, `Log.Enabled` et
`ActivityMonitor.Disabled`. Ces réglages sont statiques, donc communs à tout le process : la
parallélisation est désactivée. `IPlayerManager` est remplacé par un mock écrit à la main.

Ce qui demande un vrai bureau (diaporama, veille, économie d'énergie, erreurs de lecture) se vérifie à la
main : [TEST-MANUEL.md](./TEST-MANUEL.md).

## Fenêtre, tray et vignettes

La fenêtre (`MainWindow`, une `FluentWindow` WPF-UI) est redimensionnable : grille des `Récents` en héros, barre du bas à 2 contrôles
(Play/Pause, `Flyout` réglages), `SnackbarPresenter` pour les erreurs, icônes `SymbolIcon` (Segoe Fluent). Le **tray** est
l'icône de la zone de notification et son menu.

### Icône et info-bulle du tray

> ⚠️ **`tray.ForceCreate()` doit s'exécuter avant le premier appel à `Sync()`.** Tant que
> `TaskbarIcon.IsCreated` est faux, H.NotifyIcon mémorise le HICON assigné pour l'utiliser plus tard au
> `NIM_ADD`, sans appeler `Shell_NotifyIcon` tout de suite. Le `DestroyIcon` de `Sync()` détruirait donc le
> handle avant cet usage : le slot du tray se crée, mais reste vide (icône invisible, constaté en usage
> réel).

Point d'accroche unique : le `Sync()` local de `App.BuildTray()`, appelé sur chaque
`_service.StateChanged`. Deux valeurs gardées en mémoire (`_lastTrayPaused`, `_lastTrayTooltip`) évitent de
reconstruire l'icône ou l'info-bulle quand ni l'une ni l'autre ne change (ex. changement de vitesse).
`ForceCreate` désactive aussi l'efficiency mode.

- **Icône de marque** : `BuildBrandBitmap` dessine en mémoire un pictogramme (soleil + montagne,
  blanc sur fond vermillon `#FF3B21`, coins carrés) — pas l'icône générique .NET extraite de
  l'exe, pas d'asset `.ico` à maintenir. `Graphics.DrawIcon` a été essayé puis abandonné : il
  passe par un HDC GDI legacy qui ne préserve pas l'alpha une fois recomposé via `GetHicon()`
  (fond transparent ressorti opaque) — `Graphics.DrawImage` (bitmap → bitmap) est alpha-aware de
  bout en bout.
- **Icône lecture/pause** (pause manuelle seulement : une pause auto seule la laisse sur « lecture ») :
  badge crème/encre dessiné par-dessus l'icône de marque (`BuildStateIcon`, `Bitmap.GetHicon` +
  `Icon.FromHandle`). `Icon.FromHandle` ne prend pas possession du HICON source (doc MS) : `DestroyIcon`
  (P/Invoke `user32.dll`) est appelé juste après l'assignation à `tray.Icon`, sinon chaque toggle fuit un
  handle GDI.
- **Info-bulle** : `Path.GetFileName(ActiveWallpaper)`, tronqué à 127 caractères (limite dure
  `NOTIFYICONDATAW.szTip`), ou `"Wallflow"` si aucun wallpaper actif.
- **Menu** : natif, non affecté par l'habillage Vermillon, avec un séparateur avant `Quitter`.

### Habillage Vermillon

`src/Wallflow/Resources/Vermillon.xaml` (un `ResourceDictionary`) redéfinit les clés de
brush/couleur WPF-UI (`ApplicationBackgroundBrush`, `ButtonBackground*`, `ToggleSwitch*`,
`FlyoutBackground`, `ContextMenuBackground`…) avec la palette Vermillon (crème `#F4F2F0`, encre
`#0E0D12`, accent vermillon `#FF3B21`). Il est mergé dans `MainWindow.Resources`, **pas** `App.Resources` : la résolution `DynamicResource` remonte l'arbre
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

### Vignettes des récents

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

## Stack et dépendances

Cibles : Windows 10/11, x64 uniquement. Distribution : zip portable (pas d'installeur), fabriqué par
`tools/package.ps1`.

| Quoi | Avec quoi | Où |
|---|---|---|
| Application | C# / .NET 8 WPF, TFM `net8.0-windows` (sans SDK WinRT, aucune API WinRT appelée), x64. Runtime .NET 8 Desktop à installer sur le PC : le zip ne l'embarque pas | `src/Wallflow/` |
| Lecture vidéo | Media Foundation (`IMFMediaEngine`, composant de Windows) via `Vortice.MediaFoundation` 3.8.3 (NuGet) | `VideoPlayer.cs` |
| Images fixes | fond d'écran Windows natif (`SystemParametersInfo` + `IDesktopWallpaper`), sans lecteur | `WallpaperHost.cs` |
| Bureau et activité | WinAPI via P/Invoke (WorkerW, foreground, power) | `WallpaperHost.cs`, `ActivityMonitor.cs` |
| Conversion GIF / WebP | `ffmpeg.exe` embarqué, `lib/` hors git : mp4 H.264 en cache | `WallpaperCache.cs` |
| Fenêtre | WPF-UI 4.3.0 (NuGet), voir [Habillage Vermillon](#habillage-vermillon) | `MainWindow.xaml(.cs)`, `src/Wallflow/Resources/Vermillon.xaml` |
| Tray | H.NotifyIcon.Wpf 2.3.0 (NuGet), icône dessinée en GDI+ | `App.xaml.cs` (`BuildTray`, `BuildBrandBitmap`, `BuildStateIcon`) |
| Vignettes | API shell `IShellItemImageFactory` | `Thumbnail.cs`, `MainWindow.BuildThumb` |
| Réglages | `System.Text.Json` | `Settings.cs` |
| Journal | fichier texte par jour, écriture verrouillée, ne jette jamais | `Log.cs` |
| Démarrage et réveil | registre `Run`, planificateur de tâches (`schtasks.exe`) | `AppService.cs` |
| Tests | xunit, voir [Lancer les tests](#lancer-les-tests-sans-toucher-au-vrai-bureau) | `tests/Wallflow.Tests/` |

**Quel ffmpeg.** Le WebP animé se décode à partir de la version 9.0 ; la 8.1 ne le lit pas. Le commit épinglé
par `tools/build-ffmpeg-min.sh` l'a déjà, bien qu'il s'annonce 8.0.git. Ce build minimal GPL fait 5,6 Mo,
contrôlé contre le build BtbN complet de 145 Mo par `tools/verify-ffmpeg-min.sh`.

Formats acceptés (`AppService.SupportedExtensions`) : `.gif .webp .mp4 .webm .mkv .png .jpg .jpeg .bmp`.
La lecture dépend de Windows :

- mp4 H.264 : sans rien installer ;
- mp4 HEVC : « Extensions vidéo HEVC » (Microsoft Store) ;
- webm VP8/VP9 : extensions Web Media / VP9 (Microsoft Store) ;
- mp4 AV1 : « AV1 Video Extension » (Microsoft Store) ;
- mkv : selon les codecs présents dans Windows ;
- GIF et WebP : convertis en mp4 par ffmpeg ;
- jpg, jpeg, png, bmp : posés comme fond d'écran Windows.

Aucun service réseau : pas de télémétrie, pas de mise à jour automatique, rien ne sort de la machine.

## Diagramme de classes (référence)

Pas de base de données. Le domaine est un graphe d'objets en mémoire ; seul `Settings` est sérialisé sur
disque.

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
