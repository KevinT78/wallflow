# Architecture — audit du 2026-11-15

Les numéros de ligne cités sont ceux du code au moment de l'audit (2026-11-15) ; les statuts
datés du 2026-11-28 ont été ajoutés après coup.

Mise à jour du 2026-12-12 : libmpv est remplacé par le lecteur vidéo de Windows (Media Foundation,
`VideoPlayer.cs`). Le schéma, les tableaux et les dépendances ci-dessous le reflètent ; les mesures
et les pistes écartées qui citent mpv sont gardées comme historique.

Audit mené avec le skill `architecte` (mode AUDITER). Le détail des flux reste dans
[ARCHITECTURE-TECHNIQUE.md](./ARCHITECTURE-TECHNIQUE.md) ; ce fichier ne garde que l'audit.

**Conclusion : ne rien changer à la structure.** Aucune douleur constatée (Kevin, 2026-11-15 :
« pas de problème particulier »), et la seule zone qui a fait mal — le cycle de vie des hôtes
WorkerW — est déjà couverte par les correctifs `806bb29`, `f425552` et `afdfd3e`. Aucun ADR écrit.

## Chiffres

Pas de trafic : `capacite.py` ne s'applique pas. Ce qui compte, déjà mesuré dans le dépôt :

| Grandeur | Valeur | Source |
|---|---|---|
| Taille du code applicatif | ~2 200 lignes C#, 15 fichiers | `src/Wallflow/` |
| GPU moyen, mp4 1080p, HD 520 | libmpv (jusqu'au 2026-12-12) : 29,5 % (51,6 % avant `cscale=bilinear`) | `tools/baseline-results.csv`, #27 |
| GPU / mémoire privée, mp4 H.264 1080×1920 | ~30 % → ~10 % ; 177-255 → 107-154 Mo (prototype Media Foundation) | `specs/lecteur-media-foundation/prd.md` |
| CPU décodage GIF/WebP natif vs mp4 converti | ~27 % vs ~7 % | `WallpaperCache.cs:7-15` |
| Recompilation shaders sur `Resync()` (libmpv, sans objet depuis le 2026-12-12) | ~400 ms | `docs/research/mpv-persistent-context-feasibility.md` |
| Gel du thread UI à la création d'un hôte | 120 ms par écran, 360 ms par écran au pire | `WallpaperHost.cs:105-131` (calcul sur le code, non mesuré) |
| Pire cas de bureau noir après perte des hôtes | 30 s (watchdog) | `PlayerManager.cs:33` |
| Données persistées | 1 `settings.json`, 10 récents max, ≤ 10 mp4 en cache | `AppService.cs:163`, `WallpaperCache.cs:107` |

## Existant

```mermaid
flowchart LR
  Tray[App.xaml.cs<br/>tray, mutex, signal Show] --> Svc[AppService<br/>seul état mutable]
  Win[MainWindow] --> Svc
  Svc -->|Load / Pause / Settings| PM[PlayerManager<br/>1 player par écran, watchdog 30 s]
  PM --> Video[VideoPlayer ×N<br/>Media Foundation, IMFMediaEngine]
  PM --> Host[WallpaperHost<br/>WorkerW Win32 + COM IDesktopWallpaper]
  Svc -->|ConvertAsync, thread pool| Cache[WallpaperCache<br/>ffmpeg.exe]
  Svc --> Set[(settings.json<br/>écriture atomique)]
  Mon[ActivityMonitor<br/>hook WinEvent + timer 10 s] -->|ShouldPauseChanged| Svc
  Sys[SystemEvents<br/>écrans, veille, réglages bureau] -->|OnUiThread| Svc
  Svc -->|clé Run + schtasks| Win32[(Registre, Planificateur)]
```

| Flèche | Code |
|---|---|
| Tray / fenêtre → AppService | `App.xaml.cs:71-87`, `MainWindow.xaml.cs:23-43` |
| AppService → PlayerManager | `AppService.cs:150`, `:267-268`, `:261` |
| PlayerManager → VideoPlayer / WallpaperHost | `PlayerManager.cs:136-142` |
| AppService → WallpaperCache | `AppService.cs:149-159` |
| AppService → settings.json | `Settings.cs:50-76` |
| ActivityMonitor → AppService | `AppService.cs:66-67` |
| SystemEvents → AppService (marshal UI) | `AppService.cs:71-93`, `:276-284` |
| Démarrage auto | `AppService.cs:292-337` |

Points de passage obligés de l'audit :

- **Versionnement et sauvegarde des données** : `settings.json` n'a ni numéro de schéma ni copie
  de secours. Perte possible : 10 récents et 6 réglages, recréés en une minute. Acceptable.
- **Dépendances hors dépôt** : `lib/ffmpeg.exe` (sans hash, voir
  `securite-a-implementer.md` §1), Media Foundation et les extensions de codecs de Windows, message non documenté `0x052C` à Progman
  (`WallpaperHost.cs:58`), COM `IDesktopWallpaper`, `schtasks.exe`.
- **Erreurs des appels externes** : tous en best-effort et journalisés (ffmpeg avec timeout
  120 s, COM, lecteur vidéo via l'événement `Error` de `IMFMediaEngine`). L'échec d'écriture de `settings.json`
  n'était visible que dans le log ; depuis le 2026-11-28, la fenêtre l'affiche aussi (douleur n°3).
- **État écrit et jamais relu** : aucun. Les 8 propriétés de `Settings` et les champs d'état
  d'`AppService` et de `PlayerManager` sont tous relus.

## Douleurs

| # | Constat | Preuve | Statut |
|---|---|---|---|
| 1 | Cycle de vie des hôtes WorkerW fragile (bureau noir ou blanc) | 5 `fix:` sur `PlayerManager.cs`, 3 sur `WallpaperHost.cs` ; 4 chemins de reconstruction qui convergent dans `EnsurePlayers` (`PlayerManager.cs:122-143`) | Résolue, plus d'incident signalé depuis `afdfd3e` |
| 2 | Le thread UI dort pendant la création des hôtes | `Thread.Sleep(120)` par écran et par tentative (`WallpaperHost.cs:131`) | Latente : aucun gel ressenti |
| 3 | Un échec d'écriture des réglages est muet pour l'utilisateur | `Settings.cs:75` | Résolue le 2026-11-28 : bandeau « Réglage non enregistré » dans la fenêtre (`AppService.SettingsSaveFailed`) |
| 4 | ffmpeg cherché dans le `PATH` | `WallpaperCache.cs:148-156` | Résolue le 2026-11-28 : ffmpeg et libmpv seulement à côté de l'exe (`securite-a-implementer.md`, « Fait ») |

## Correctifs locaux (sans ADR)

Aucun n'est urgent. À faire seulement si la douleur devient réelle :

- n°2 : si un gel est ressenti sur 3 écrans ou plus, créer les hôtes de tous les écrans puis
  attendre une seule fois (`ShellSettleMs` une fois au total au lieu d'une fois par écran).
- n°3 et n°4 : faits le 2026-11-28 (voir le tableau ci-dessus).

## Examiné et écarté

- **Contexte mpv persistant sur `Resync()`** pour gagner ~400 ms : déjà étudié
  (`docs/research/mpv-persistent-context-feasibility.md`). `ResyncLight` couvre le cas fréquent
  (sortie de veille). Écarté : pas de douleur.
- **Process séparé pour le rendu** (isoler un crash libmpv du tray) : aucun crash libmpv constaté.
  Écarté.
- **Remplacer les statiques de test (`Disabled`, `DirOverride`, `SkipRunKey`) par de
  l'injection** : 61 tests (`[Fact]`/`[Theory]`) reposent sur ce modèle et aucune fuite de test n'est signalée. Écarté.
- **Fusionner les 4 chemins de reconstruction des hôtes** : chacun a une raison mesurée
  (signature d'écrans contre la boucle infinie de `Rebuild`, ~400 ms évitées par `ResyncLight`,
  watchdog pour la réémission silencieuse du WorkerW). Écarté.
- **Base de données à la place de `settings.json`** : quelques Ko, un seul écrivain. Écarté.

## Questions ouvertes

- Nombre d'écrans sur les machines utilisatrices et diffusion du zip : non confirmés (hypothèse :
  1 à 2 écrans, usage personnel). Ça conditionne seulement le correctif n°2.

## ADR

Aucun.
