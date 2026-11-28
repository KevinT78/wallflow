# Durcissements sécurité à implémenter

Issu d'un audit en lecture seule du 2026-10-24 (Gitleaks sur 52 commits : aucun secret ; relecture du code par un sous-agent avec le prompt « review the code base for security vulnerabilities, name the file, and what an attacker gets », méthode tirée de la vidéo robshocks `O9N6D4iTYpM`).

Wallflow est une app de bureau WPF/.NET locale, sans serveur, base de données ni authentification : aucune faille exploitable trouvée, uniquement des durcissements. Les constats viennent du sous-agent, les lignes citées sont à revérifier avant de coder.

## À faire

### 1. Vérifier les binaires natifs avant de zipper (faible)
- Où : `tools/setup-binaries.sh:332` et `:348` (renvoient vers `releases/latest` de GitHub), `tools/package.ps1:25-26`.
- Risque : `libmpv-2.dll` et `ffmpeg.exe` sont téléchargés à la main puis embarqués dans le zip sans hash ni signature. Une source compromise = exécution de code chez les utilisateurs du zip.
- Correctif : épingler une version et comparer un SHA256 attendu dans `package.ps1` avant de zipper.

### 2. Épingler `npx @nanonets/graft` dans `.mcp.json` (poste de dev)
- `npx -y` sans version exécute le dernier paquet publié. `.mcp.json` n'est pas suivi par git, mais non confirmé comme ignoré : décider s'il doit être versionné.

## Fait (2026-11-28)
- **Binaires par chemin absolu** : libmpv chargée depuis `AppContext.BaseDirectory` (`MpvPlayer.cs`, résolveur DllImport) ; ffmpeg cherché seulement à côté de l'exe, plus jamais dans le `PATH` (`WallpaperCache.FindFfmpegIn`, test `FindFfmpegIn_IgnoresFfmpegFromPath`) ; `explorer.exe` et `schtasks.exe` lancés par leur chemin système complet.
- **Arguments sans concaténation** : ffmpeg et `schtasks` passent par `ProcessStartInfo.ArgumentList` (`BuildWakeTaskArgs` renvoie désormais un tableau). Exception : `explorer /select` garde sa chaîne `/select,"chemin"`, car avec `ArgumentList` un chemin à espaces ouvre Documents au lieu du dossier (vérifié le 2026-11-28). Sans risque : `"` est interdit dans un nom de fichier.

## À confirmer (non examiné)
- `src/Wallflow/App.xaml.cs` : `ListenForShowSignal` (pipe ou socket accessible à d'autres utilisateurs ?).
- `PlayerManager.cs`, `WallpaperHost.cs`, `ActivityMonitor.cs`, `Thumbnail.cs` (P/Invoke, COM), `MainWindow.xaml.cs` en entier.
- Options passées à mpv (`mpv_set_option` : scripts, `input-ipc-server`, `config`).
- `tools/*.py`, `tools/measure-baseline.ps1`, `tools/agent-proxy/`, reste de `setup-binaries.sh`.
- Dépendances `H.NotifyIcon.Wpf` 2.3.0 et `WPF-UI` 4.3.0 : lancer `dotnet list package --vulnerable` (réseau requis).

## Sans action
- SHA1 pour la clé de cache (`WallpaperCache.cs:149`) : nommage seulement.
- Désérialisation de `settings.json` (`Settings.cs:44`) : type fixe, erreur capturée.
- Auto-start par clé Run et `schtasks` (`AppService.cs:301-349`) : comportement attendu.
- `.env` ignoré par git et jamais commité.
