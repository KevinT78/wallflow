#!/usr/bin/env bash
# Compile un ffmpeg.exe minimal pour Wallflow : seulement ce que WallpaperCache.ConvertAsync utilise
# (lecture GIF / WebP fixe ou animé, encodeur libx264, mp4, filtre scale). Même commit ffmpeg que
# le build BtbN complet qu'il remplace (le WebP animé n'est arrivé dans une release taguée qu'en 9.0).
#
# Prérequis : MSYS2 (winget install --id MSYS2.MSYS2 -e). Lancer depuis la racine du dépôt :
#   C:/msys64/usr/bin/env MSYSTEM=MINGW64 CHERE_INVOKING=1 /usr/bin/bash -lc tools/build-ffmpeg-min.sh
# Sortie : $WORK/prefix/bin/ffmpeg.exe, à valider avec tools/verify-ffmpeg-min.sh avant de le copier dans lib/.
set -euo pipefail

FFMPEG_SHA=0869e710e6876792fbcebccb536ad620d8e65b97
X264_SHA=b35605ace3ddf7c1a5d67a2eb553f034aef41d55   # branche stable
# SHA256 des archives téléchargées : un écart = archive altérée ou régénérée par la forge, à revérifier.
X264_TGZ_SHA256=cd71a7515b0e9a012e1ac9b1f8415bebcaf6fc97d4db32286642ac4c0fbe24f9
FFMPEG_TGZ_SHA256=3d0f2e666661c23bf523583d4fec1f7465bd5434d2ad16d06581d8250124ac36
WORK=${WORK:-$HOME/wallflow-ffmpeg-min}
PREFIX=$WORK/prefix
JOBS=$(nproc)

[[ "${MSYSTEM:-}" == MINGW64 ]] || { echo "À lancer dans l'environnement MINGW64 de MSYS2 (voir l'en-tête)" >&2; exit 1; }

pacman -S --needed --noconfirm mingw-w64-x86_64-gcc mingw-w64-x86_64-pkgconf make nasm diffutils tar

mkdir -p "$WORK" "$PREFIX"
cd "$WORK"

fetch() { # url dossier sha256
  [[ -d "$2" ]] && return
  curl -fsSL "$1" -o "$2.tar.gz"
  echo "$3  $2.tar.gz" | sha256sum -c - || { echo "SHA256 inattendu pour $2.tar.gz" >&2; exit 1; }
  mkdir "$2" && tar -xzf "$2.tar.gz" -C "$2" --strip-components=1
}
fetch "https://code.videolan.org/videolan/x264/-/archive/$X264_SHA/x264-$X264_SHA.tar.gz" x264 "$X264_TGZ_SHA256"
fetch "https://github.com/FFmpeg/FFmpeg/archive/$FFMPEG_SHA.tar.gz" ffmpeg "$FFMPEG_TGZ_SHA256"

if [[ ! -f "$PREFIX/lib/libx264.a" ]]; then
  (cd x264 && ./configure --prefix="$PREFIX" --enable-static --disable-cli --disable-opencl --bit-depth=8 \
     && make -j"$JOBS" && make install)
fi

cd ffmpeg
PKG_CONFIG_PATH="$PREFIX/lib/pkgconfig" ./configure \
  --prefix="$PREFIX" --pkg-config-flags=--static \
  --extra-cflags="-I$PREFIX/include" --extra-ldflags="-L$PREFIX/lib -static" \
  --disable-everything --disable-autodetect --disable-doc --disable-debug --disable-network \
  --disable-ffplay --disable-ffprobe --disable-avdevice \
  --enable-w32threads --enable-gpl --enable-libx264 \
  --enable-protocol=file,pipe \
  --enable-demuxer=gif,webp_anim,image_webp_pipe \
  --enable-decoder=gif,webp,webp_anim,vp8 \
  --enable-parser=gif,webp,vp8 \
  --enable-encoder=libx264 \
  --enable-muxer=mp4 \
  --enable-filter=scale,format,null
make -j"$JOBS"
make install

ls -la "$PREFIX/bin/ffmpeg.exe"
sha256sum "$PREFIX/bin/ffmpeg.exe"
echo "Suivant : bash tools/verify-ffmpeg-min.sh $(cygpath -m "$PREFIX/bin/ffmpeg.exe")"
