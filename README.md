# Wallflow

Application Windows qui applique un wallpaper animé (GIF, WebP animé, vidéo mp4/webm/mkv) derrière
les icônes du bureau, sur tous les écrans, avec pause automatique (débrayable) en plein écran,
fenêtre maximisée, session verrouillée ou sur batterie. Une image fixe (jpg, png, bmp) devient
directement le fond d'écran Windows.

> Glossaire : [CONTEXT.md](./CONTEXT.md) · Doc : [docs/README.md](./docs/README.md) ·
> Décisions produit : [DESIGN.md](./DESIGN.md)

## Mettre son premier fond animé

Il faut Windows 10 ou 11 en x64 et le runtime .NET 8 Desktop. Aucune version n'est publiée en ligne pour
l'instant : il faut [compiler l'application](#compiler).

Lance `wallflow.exe`, puis dépose un GIF, une vidéo ou une image dans la fenêtre. Tu peux ensuite la
fermer : Wallflow reste dans la zone de notification. Il démarre avec Windows par défaut ; cela se
désactive dans les Réglages.

**Retirer le fond d'écran** rend ton fond Windows et garde l'application ouverte. **Quitter** rend le
fond et ferme l'application.

Pour aller plus loin : [ce que fait Wallflow au quotidien](./docs/VUE-PRODUIT.md).

## Formats

Les vidéos sont lues par le lecteur intégré à Windows (Media Foundation).

| Format | Condition |
|--------|-----------|
| mp4 H.264 | aucune |
| mp4 HEVC | « Extensions vidéo HEVC » (Microsoft Store) |
| webm VP8 / VP9 | extensions « Web Media » / « VP9 » (Microsoft Store) |
| mkv | selon les codecs présents dans Windows |
| GIF, WebP | convertis en vidéo au premier usage ([détails](./docs/VUE-PRODUIT.md#quels-fichiers-fonctionnent)) |
| jpg, jpeg, png, bmp | posés comme fond d'écran Windows ; le fond d'origine est rendu au Retirer / Quitter |

AV1 n'est pas lu. Un fichier illisible affiche un message d'erreur dans la fenêtre, si elle est ouverte, et le fond
précédent revient.

Sur une édition N de Windows, Media Foundation peut manquer : les vidéos, GIF et WebP ne s'affichent alors pas.

## Compiler

Il faut le SDK .NET 8. `ffmpeg.exe`, qui convertit les GIF et WebP, n'est pas dans le dépôt : installe-le
d'abord (environ 4 minutes, relançable sans risque) :

```bash
bash tools/setup-binaries.sh
```

> Le script conseille une version numérotée, comme la 8.1 : elle ne lit pas les WebP animés. Prends
> plutôt le zip `win64-gpl` de `master-latest`, que le script accepte aussi. À la fin, refuse le
> `dotnet build` qu'il propose : il le lance à la racine, où il n'y a aucun projet, et échoue.

Puis, depuis la racine du dépôt :

```bash
dotnet build src/Wallflow
dotnet test tests/Wallflow.Tests
```

L'application est dans `src/Wallflow/bin/Debug/net8.0-windows/wallflow.exe`.

> Sans `lib/ffmpeg.exe`, `dotnet build` réussit quand même, mais l'application ne peut pas afficher les
> GIF ni les WebP. Vérifie le contenu de `lib/`, pas le résultat du build.

**Fabriquer le zip portable.** Dans PowerShell, `.\tools\package.ps1` crée le zip dans `dist/`, avec
`ffmpeg.exe` ; il s'arrête si `lib/ffmpeg.exe` manque. Le runtime .NET 8 Desktop n'est pas dans le zip.

**Installer ffmpeg à la main.** Au choix, à copier dans `lib/` :

- le build minimal (5,6 Mo) : `tools/build-ffmpeg-min.sh`, puis `tools/verify-ffmpeg-min.sh` (mode
  d'emploi en tête des scripts) ;
- à défaut [BtbN](https://github.com/BtbN/FFmpeg-Builds/releases/latest), le zip `win64-gpl` de
  `master-latest` (145 Mo). Les versions 8.1 et antérieures ne lisent pas les WebP animés.
