# Test manuel — Wallflow

Protocole de vérification manuelle sur machine réelle, feature par feature. Pour chaque test :
objectif, prérequis, étapes **exactes** (chemins de menu, libellés de l'UI), résultat attendu,
vérification technique (commande PowerShell à coller).

> Référence UI : barre du bas de la fenêtre = 2 boutons — « Lecture / Pause », « Réglages »
> (infobulles). Le menu du tray = icône « Wallflow » dans la zone de notification.
> Invariants purs couverts par `dotnet test` ; ce document couvre le live-only.

## Préparation

1. Build et lancement :
   ```powershell
   dotnet build src\Wallflow\Wallflow.csproj
   .\src\Wallflow\bin\Debug\net8.0-windows\wallflow.exe
   ```
   Prérequis : `lib\ffmpeg.exe` existe (copié par le csproj à côté de l'exe). Pour les fichiers HEVC et
   webm : extensions de codecs du Microsoft Store installées, sauf « AV1 Video Extension » (cas de l'AV1, §1).
   Fenêtre visible = la fenêtre Wallflow. Wallpaper jouant = vérifiable à l'œil sur le bureau.
2. Journal des traces silencieuses (à garder ouvert pendant tous les tests) :
   ```powershell
   Get-ChildItem "$env:LOCALAPPDATA\Wallflow\logs" -Filter *.log | Select-Object -Last 1 | Get-Content -Tail 50
   ```
   Chemins de référence :
   - Réglages : `%LOCALAPPDATA%\Wallflow\settings.json`
   - Journal : `%LOCALAPPDATA%\Wallflow\logs\wallflow-YYYYMMDD.log`

---

## 1. Erreur de lecture → Snackbar (nouveau)

**Objectif** : un fichier illisible est signalé à l'Utilisateur et le fond précédent revient, au lieu
d'un écran noir ou figé.

**Étapes** :
1. Créer un fichier corrompu (texte renommé en `.mp4`) :
   ```powershell
   Set-Content -Path "$env:TEMP\corrompu.mp4" -Value "ceci n'est pas une video"
   ```
2. Glisser-déposer `%TEMP%\corrompu.mp4` dans la fenêtre Wallflow (le voile « Dépose pour appliquer »
   apparaît pendant le drag).

**Résultat attendu** :
- Une Snackbar rouge apparaît **en bas de la fenêtre**, titre « Impossible d'appliquer », pendant 4 s
  (« Windows ne sait pas lire « corrompu.mp4 »… »).
- Le wallpaper précédent revient (sans précédent : le bureau natif).
- Même résultat avec `tools\bench-media\av1-illisible.mp4` (AV1 non lu sans « AV1 Video Extension » du Microsoft Store).

**Vérification technique** :
- `settings.json` : `LastWallpaper` est revenu au wallpaper précédent. Le fichier illisible reste
  dans `Recents`.
- Journal : une ligne `WARN … Lecture impossible` est apparue.

---

## 2. Économiseur d'énergie

**Objectif** : pause auto quand l'économiseur de Windows est activé, **même si le PC est branché**, et
aucune pause due au seul mode d'alimentation.

**Prérequis** : Windows 11 24H2 ou plus récent, PC branché. Avant cette version, l'économiseur n'existe que
sur batterie, où le wallpaper est déjà en pause : seule la commande de la vérification technique a un sens.

**Étapes** :
1. Appliquer un wallpaper (drop d'une vidéo).
2. Fenêtre Paramètres **non maximisée** (sinon elle met elle-même en pause), Système → Alimentation : choisir le mode d'alimentation le plus économe, économiseur désactivé.
3. Activer l'économiseur d'énergie (Paramètres rapides), attendre 10 s, puis le désactiver.

**Résultat attendu** :
- Étape 2 : le wallpaper **continue de jouer**.
- Étape 3 : pause en 10 s au plus après l'activation, reprise en 10 s au plus après la désactivation.
- Le menu du tray « Pause » **reste décoché** (c'est une pause auto, pas manuelle).

**Vérification technique** :
- À partir de Windows 11 24H2 : le journal contient une ligne `Économiseur d'énergie : état …` à chaque
  changement (`0` désactivé, `1` ou `2` activé).
- Avant, PC débranché : la commande suivante affiche `1` économiseur activé, `0` désactivé. En 24H2, elle peut
  rester à `0` même activé.
```powershell
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class Eco {
  [StructLayout(LayoutKind.Sequential)] public struct S { public byte Ac, Flag, Pct, Eco; public int Life, Full; }
  [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out S s);
  public static int Lire() { S s; return GetSystemPowerStatus(out s) ? s.Eco : -1; } }
'@
[Eco]::Lire()
```

---

## 3. Plein écran — réactivité du hook (nouveau)

**Objectif** : la détection est événementielle (hook `EVENT_SYSTEM_FOREGROUND`), plus de latence de poll.

**Étapes** :
1. Appliquer une vidéo animée (avec mouvement visible).
2. Lancer une vidéo en **plein écran** (ex. VLC : `Alt`+`Entrée`, ou un jeu fenêtré en plein écran).
3. Quitter le plein écran.

**Résultat attendu** :
- Pause quasi instantanée (< 100 ms) au passage en plein écran.
- Reprise immédiate au retour.

**Précisions** :
- **Écart depuis la passe pause-auto (2026-09-13)** : une fenêtre **maximisée** déclenche
  désormais aussi la pause (avant : seul le vrai plein écran, bounds == moniteur entier, faisait foi
  — une maximisée s'arrête à la zone de travail et était donc ratée). Voir test 3bis ci-dessous.
- Ce test valide aussi la marche du hook : en cas d'échec du hook (log `WARN … SetWinEventHook`),
  le comportement revient au poll 10 s (pause en ≤ 10 s, 2 s à l'origine) — à distinguer du résultat
  ci-dessus.

---

## 3bis. Fenêtre maximisée / verrou de session / toggle pause auto (nouveau, 2026-09-13)

**Objectif** : la pause auto couvre désormais aussi la fenêtre maximisée et le verrou de session, et
se désactive entièrement depuis un toggle Réglages.

**Étapes** :
1. Appliquer une vidéo animée (mouvement visible).
2. Maximiser une fenêtre quelconque (navigateur, Explorateur) sur l'écran où joue le wallpaper.
3. La restaurer en fenêtré (pas maximisée).
4. Réduire toutes les fenêtres (bureau nu).
5. `Win+L` pour verrouiller la session ; attendre quelques secondes ; déverrouiller.
6. Clic **Réglages** → décocher « Pause auto (plein écran / fenêtre maximisée / verrou) ».
7. Répéter les étapes 2 et 5 avec le toggle décoché.

**Résultat attendu** :
- Étape 2 : le wallpaper se met en pause.
- Étape 3 : il reprend.
- Étape 4 (bureau nu, aucune fenêtre au premier plan hors `Progman`/`WorkerW`/`Shell_TrayWnd`) :
  **pas** de pause déclenchée par lui-même.
- Étape 5 : pause pendant le verrou, reprise immédiate au déverrouillage.
- Étape 7 : ni la fenêtre maximisée ni le verrou de session ne mettent en pause, toggle décoché.

**Vérification technique** : `%LOCALAPPDATA%\Wallflow\settings.json` → `"AutoPauseEnabled"` reflète
l'état du toggle après l'étape 6.

---

## 4. Sortie de veille → rechargement (nouveau)

**Objectif** : le lecteur peut rester figé après une veille ; le wallpaper doit reprendre à la reprise
(`PowerModeChanged` = `Resume` → `ResyncLight`).

**Étapes** :
1. Appliquer une vidéo avec mouvement visible, s'assurer qu'elle joue.
2. Mettre le PC en veille : Démarrer → ⏻ → **Mettre en veille**.
3. Réveiller (touche/clic), observer le bureau.

**Résultat attendu** :
- À la reprise, la vidéo **avance à nouveau** (le compteur de mouvement repart), sans écran figé.
- Pas de clignotement noir ni de fond blanc prolongé (les lecteurs et les hôtes restent en place, seul
  le fichier est rechargé). Si les hôtes ont été perdus, ils sont recréés (au plus tard 30 s après).

**Vérification technique** :
- Journal : une ligne `INFO … Restauration du dernier wallpaper au démarrage` ne doit **pas** apparaître
  (la reprise ne relance pas l'app : le rechargement se fait dans le processus). Une ligne
  `Première image en … ms` apparaît, aucune ligne `Lecture impossible`.

---

## 5. Volume (supprimé)

Sans objet : le son est retiré du produit (DESIGN.md, 2026-08-10), le wallpaper est toujours muet et
aucun contrôle de volume n'existe. Numéro conservé.

---

## 6. Purge des récents morts (nouveau)

**Objectif** : un fichier supprimé du disque disparaît de la grille **et** du JSON (avant : le JSON
gardait le chemin mort).

**Étapes** :
1. Appliquer 3 fichiers (A, B, C) — chacun passe en tête des `Récents`.
2. Supprimer B du disque (Explorer : clic droit → Supprimer).
3. Déclencher une sauvegarde : bouton **Réglages** → basculer « Boucle infinie » (n'importe
   quelle action qui écrit), ou `Quitter` proprement.

**Résultat attendu** :
- Fenêtre ouverte : B n'apparaît plus dans la grille.

**Vérification technique** :
```powershell
Get-Content "$env:LOCALAPPDATA\Wallflow\settings.json" | Select-String "Recents"
```
- Le chemin de B a disparu du tableau `Recents` ; A et C restent.

---

## 7. Diaporama résilient au crash (issue 008)

**Objectif** : le snapshot du diaporama Windows est persisté ; un crash ne perd plus la config.

**Étapes** :
1. Configurer le fond natif en **diaporama** : Paramètres → Personnalisation → Arrière-plan →
   **Diaporama**, choisir un dossier d'images, intervalle **1 minute**.
2. Appliquer un wallpaper Wallflow.
3. Vérifier la coupure : attendre > 1 min sans action — l'image du diaporama ne doit **pas** changer
   (anti-flicker).
4. Tuer brutalement l'app (crash simulé) :
   ```powershell
   taskkill /F /IM wallflow.exe
   ```
5. Relancer `wallflow.exe` ; attendre que le wallpaper revienne.
6. Depuis la fenêtre : bouton **Réglages** → « **Retirer le fond d'écran** ».

**Résultat attendu** :
- Étape 3 : défilement stoppé tant que le wallpaper est actif.
- Étape 5 : le wallpaper revient au démarrage.
- Étape 6 : le bureau natif revient **et** le diaporama **défile à nouveau** (image change après ~1 min),
  avec les mêmes images et le même intervalle qu'à l'étape 1.

**Vérification technique** :
- Après l'étape 2 **et après le crash**, avant l'étape 6 :
  ```powershell
  Get-Content "$env:LOCALAPPDATA\Wallflow\settings.json" | Select-String "SlideshowSnapshot" -Context 0,6
  ```
  → bloc présent avec `FolderPath`, `IntervalMs`, `Shuffle`.
- Après l'étape 6 : le bloc `SlideshowSnapshot` a **disparu** du JSON.

---

## 7bis. Diaporama ré-armé en cours de session

**Objectif** : si un tiers relance le diaporama pendant qu'un wallpaper est actif, Wallflow le
recoupe — sans quoi le flicker périodique revient et ne repart plus jusqu'au redémarrage de l'app.
C'est le bug diagnostiqué le 2026-08-13 (la coupure tient, mais rien ne la reposait une fois défaite).

**Étapes** :
1. Fond natif en **diaporama**, intervalle **1 minute** (comme au test 7).
2. Appliquer un wallpaper Wallflow ; vérifier que le défilement est coupé (statut `0x0` ci-dessous).
3. Ré-armer le diaporama depuis l'extérieur de Wallflow — le plus simple : Paramètres →
   Personnalisation → Arrière-plan, repasser sur **Diaporama**.
4. Attendre ~2 s, puis relire le statut.

**Résultat attendu** :
- Étape 4 : statut revenu à `0x0` **tout seul**, et la ligne
  `Diaporama Windows ré-armé pendant la session — recoupé` présente dans
  `%LOCALAPPDATA%\Wallflow\logs\wallflow-<date>.log`.
- Attendre ensuite > 1 min : aucune image du diaporama n'apparaît par-dessus le wallpaper.

**Vérification technique** — lecture du statut réel (`DSS_ENABLED` = bit 0) :
```powershell
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IDW {
  void S1(string a, string b); void S2(string a, out string b); void S3(uint a, out string b);
  void S4(out uint a); void S5(string a, out long b); void S6(uint a); void S7(out uint a);
  void S8(int a); void S9(out int a); void SA(IntPtr a); void SB(out IntPtr a);
  void SC(int a, uint b); void SD(out int a, out uint b); void SE(string a, int b);
  void GetStatus(out int s); void Enable([MarshalAs(UnmanagedType.Bool)] bool e); }
public static class Q { public static int St() { int s;
  ((IDW)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")))).GetStatus(out s);
  return s; } }
'@
'0x{0:X}' -f [Q]::St()
```
> Le cast COM doit se faire **en C#** : rendu à PowerShell, l'objet retombe en liaison tardive
> (`System.__ComObject`), `GetStatus` devient introuvable et la lecture renvoie silencieusement `0` —
> soit exactement l'apparence d'un diaporama coupé. Piège vécu pendant le diagnostic.

---

## 8. Empaquetage

**Objectif** : le script produit le zip portable avec les binaires natifs.

**Étapes** :
```powershell
.\tools\package.ps1
Expand-Archive -Path .\dist\wallflow-dev-win-x64.zip -DestinationPath "$env:TEMP\wallflow-pkg"
.\"$env:TEMP\wallflow-pkg\wallflow.exe"
```

**Résultat attendu** :
- Zip créé dans `dist\` (nom = dernier tag git, sinon `dev`).
- L'exe dézippé se lance : la fenêtre Wallflow s'ouvre, un drop applique un wallpaper.

**Vérification technique** :
```powershell
[System.IO.Compression.ZipFile]::OpenRead(".\dist\wallflow-dev-win-x64.zip").Entries.FullName
```
→ contient `wallflow.exe` et `ffmpeg.exe`, aucun `libmpv-2.dll`.
- Portable : déplacer le dossier extrait, relancer → l'app marche (elle réécrit sa clé `Run` à son chemin).

---

## 9. Régression générale

| # | Étape exacte | Résultat attendu |
|---|---|---|
| 9.1 | Drop un **GIF**, un **WebP animé**, un **.mp4**, un **.webm**, une **image .png** | Chaque fichier s'applique : animation (**muette**, en **boucle**) ou image fixe, cadrage **cover** (les bords sont rognés, pas de bandes noires) ; GIF/WebP jamais convertis : l'ancien fond reste jusqu'à la fin de la conversion |
| 9.2 | Clic **Réglages** → radios Cadrage | Cover/Fit/Fill changent le cadrage **immédiatement** |
| 9.3 | Clic **Réglages** → radios Vitesse (0.5×/1×/1.5×/2×) | La vitesse de lecture change immédiatement |
| 9.4 | Clic **Réglages** → « Boucle infinie » off | La vidéo s'arrête sur sa dernière image |
| 9.5 | Ouvrir la fenêtre après plusieurs Apply | La vignette du wallpaper actif porte **bordure + badge** ; les 10 derniers s'affichent |
| 9.6 | Clic droit sur une vignette | Menu « Retirer des récents » et « Ouvrir l'emplacement du fichier » (Explorer ouvre le fichier sélectionné) |
| 9.7 | Clic droit → « Retirer des récents » sur la vignette **de l'actif** | La vignette quitte la grille mais la **lecture continue** (jamais de retrait du fond d'écran) |
| 9.8 | Bouton **Réglages** → « Retirer le fond d'écran » | Le bureau natif revient (pas de blanc), l'app reste dans le tray ; re-cliquer un `Récents` ré-applique |
| 9.9 | Tray → « Retirer le fond d'écran » | Même comportement que 9.8 |
| 9.10 | Tray → « Quitter » | L'app se ferme, le bureau natif revient (pas de blanc) |
| 9.11 | Tray → « Pause » / fenêtre → « Lecture / Pause » | Pause manuelle : l'animation se fige, ne se lève que par l'Utilisateur |
| 9.12 | Noter le fond Windows, drop une **image .jpg**, puis une vidéo, puis « Retirer le fond d'écran » | L'image devient le fond Windows ; au Retirer, c'est le fond **d'origine** qui revient, pas l'image |
| 9.13 | Appliquer une image .jpg, puis « Quitter » | Le fond Windows d'origine revient |
| 9.14 | Drop un **.mp4 HEVC** (`tools\bench-media\hevc-reference.mp4`) | Lu si « Extensions vidéo HEVC » est installée ; sinon message d'erreur et retour au fond précédent |

## 10. Démarrage avec Windows (clé `Run`)

**Étapes** :
1. Clic **Réglages** → activer « **Démarrer avec Windows** ».
2. Vérifier la clé :
   ```powershell
   reg query "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v Wallflow
   ```
   → `REG_SZ` pointant vers le chemin **courant** de `wallflow.exe`.
3. Déplacer le dossier de l'exe, relancer l'app une fois, re-vérifier la clé → chemin **mis à jour**.
4. Redémarrer Windows (ou se déconnecter/reconnecter) → le wallpaper revient sans rien lancer.

## Nettoyage après tests

```powershell
Remove-Item "$env:TEMP\corrompu.mp4" -ErrorAction SilentlyContinue
Remove-Item "$env:TEMP\wallflow-pkg" -Recurse -Force -ErrorAction SilentlyContinue
```
- Remettre le fond natif Windows sur **image fixe** si le test 7 l'a laissé en diaporama.
- Si « Démarrer avec Windows » a été activé pour le test 10 et qu'on ne veut pas le garder :
  Paramètres → Réglages de Wallflow → désactiver.
