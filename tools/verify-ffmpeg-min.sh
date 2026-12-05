#!/usr/bin/env bash
# Compare un ffmpeg candidat (build minimal) au ffmpeg complet de référence, avec les arguments
# exacts de WallpaperCache.ConvertAsync (à garder alignés). Pour chaque média : la conversion
# réussit, le nombre d'images est identique, la qualité (PSNR contre la source) ne baisse pas de
# plus de 0,5 dB. Affiche aussi la durée et la taille du mp4. Sort en erreur au premier écart.
#
# Usage : bash tools/verify-ffmpeg-min.sh <ffmpeg candidat> [ffmpeg de référence, défaut lib/ffmpeg.exe]
set -euo pipefail
CAND=$(realpath "${1:?ffmpeg candidat requis}")
REF=$(realpath "${2:-lib/ffmpeg.exe}")
cd "$(dirname "$0")/.." # chemins des médias relatifs à la racine du dépôt
[[ -x "$CAND" ]] || { echo "Candidat introuvable : $CAND" >&2; exit 2; }
[[ -x "$REF" ]] || { echo "Référence introuvable : $REF" >&2; exit 2; }
[[ "$("$CAND" -version | head -1)" != "$("$REF" -version | head -1)" || "$(stat -c %s "$CAND")" != "$(stat -c %s "$REF")" ]] \
  || { echo "Le candidat est la référence elle-même : comparaison sans valeur" >&2; exit 2; }

T=$(mktemp -d)
trap 'rm -rf "$T"' EXIT

# Médias : le WebP animé du banc, un GIF et un WebP fixe fabriqués par la référence.
cp tools/bench-media/webp-reference.webp "$T/anim.webp"
"$REF" -v error -i "$T/anim.webp" -t 3 "$T/anim.gif"
"$REF" -v error -i tools/bench-media/image-fixe-reference.jpg -c:v libwebp "$T/fixe.webp"

convert() { # ffmpeg source sortie
  "$1" -y -loglevel error -i "$2" -pix_fmt yuv420p -vf "scale=trunc(iw/2)*2:trunc(ih/2)*2" \
    -c:v libx264 -preset veryfast -crf 20 -movflags +faststart -an "$3"
}
frames() { "$REF" -v error -i "$1" -map 0:v -c copy -f null - -stats 2>&1 | grep -o 'frame= *[0-9]*' | tail -1 | tr -dc 0-9; }
psnr() { # mp4 source
  "$REF" -i "$1" -i "$2" -lavfi "[1:v]scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p[s];[0:v][s]psnr" -f null - 2>&1 \
    | grep -o 'average:[0-9.inf]*' | tail -1 | cut -d: -f2
}

fail=0
printf '%-10s %-6s %8s %8s %10s %10s %8s %8s\n' média ok images_r images_c psnr_r psnr_c taille_c durée_c
for m in anim.webp anim.gif fixe.webp; do
  convert "$REF" "$T/$m" "$T/$m.ref.mp4"
  s=$(date +%s.%N); if ! convert "$CAND" "$T/$m" "$T/$m.cand.mp4"; then echo "$m : échec de conversion du candidat"; fail=1; continue; fi
  d=$(awk -v a="$s" -v b="$(date +%s.%N)" 'BEGIN{printf "%.1f", b-a}')
  fr=$(frames "$T/$m.ref.mp4"); fc=$(frames "$T/$m.cand.mp4")
  pr=$(psnr "$T/$m.ref.mp4" "$T/$m"); pc=$(psnr "$T/$m.cand.mp4" "$T/$m")
  ok=oui
  [[ -n "$fr" && "$fr" == "$fc" ]] || ok=non
  [[ "$pr" == inf && "$pc" == inf ]] || awk -v r="$pr" -v c="$pc" 'BEGIN{exit !(c != "" && c+0.5 >= r)}' || ok=non
  [[ $ok == oui ]] || fail=1
  printf '%-10s %-6s %8s %8s %10s %10s %8s %8ss\n' "$m" $ok "$fr" "$fc" "$pr" "$pc" "$(stat -c %s "$T/$m.cand.mp4")" "$d"
done
echo "Taille : candidat $(stat -c %s "$CAND") o, référence $(stat -c %s "$REF") o"
exit $fail
