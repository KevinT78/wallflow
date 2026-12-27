# Wallflow

Application Windows qui applique un wallpaper animé (GIF, WebP animé, vidéo mp4/webm/mkv) derrière
les icônes du bureau, sur tous les écrans, avec pause automatique (débrayable) en plein écran,
fenêtre maximisée, session verrouillée ou sur batterie. Une image fixe (jpg, png, bmp) devient
directement le fond d'écran Windows.

> Glossaire : [CONTEXT.md](./CONTEXT.md) · Doc : [docs/README.md](./docs/README.md) ·
> Décisions produit : [DESIGN.md](./DESIGN.md)

## Formats

Les vidéos sont lues par le lecteur intégré à Windows (Media Foundation).

| Format | Condition |
|--------|-----------|
| mp4 H.264 | aucune |
| mp4 HEVC | « Extensions vidéo HEVC » (Microsoft Store) |
| webm VP8 / VP9 | extensions « Web Media » / « VP9 » (Microsoft Store) |
| mkv | selon les codecs présents dans Windows |
| GIF, WebP | convertis en mp4 par ffmpeg, copie gardée tant que le fichier ne change pas et reste dans les récents ; l'ancien fond reste affiché pendant la conversion |
| jpg, jpeg, png, bmp | posés comme fond d'écran Windows ; le fond d'origine est rendu au Retirer / Quitter |

AV1 n'est pas lu. Un fichier illisible affiche un message d'erreur dans la fenêtre, si elle est ouverte, et le fond
précédent revient.

## Mise en place

Un binaire natif est **exclu du dépôt** (trop lourd pour git) et doit être posé dans `lib/` avant
de builder :

| Fichier | Rôle | Où le prendre |
|---------|------|---------------|
| `lib/ffmpeg.exe` | conversion GIF/WebP animé → mp4 du cache | build minimal (5,6 Mo) : `tools/build-ffmpeg-min.sh` puis `tools/verify-ffmpeg-min.sh` (en-têtes des scripts) ; à défaut [BtbN](https://github.com/BtbN/FFmpeg-Builds/releases/latest) — asset `ffmpeg-n*-win64-gpl-*.zip` (145 Mo), version de master récente (WebP animé absent des releases ≤ 8.1) |

Un wizard interactif fait la procédure avec toi — il ouvre les pages de téléchargement, dit quel
fichier prendre, copie le binaire dans `lib/` et contrôle la version de ffmpeg :

```bash
bash tools/setup-binaries.sh
```

Environ 4 minutes. Le script est idempotent : relance-le sans risque, il saute ce qui est déjà en
place.

> Le `.csproj` copie ce binaire **sous condition d'existence** : sans lui, `dotnet build` reste
> vert mais l'app ne peut pas afficher les GIF ni les WebP. C'est l'état de `lib/` qui fait foi, pas
> le build.

## Build

```bash
dotnet build
dotnet test
```
