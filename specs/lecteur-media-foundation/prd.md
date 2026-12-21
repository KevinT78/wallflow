# PRD — Lecteur vidéo Media Foundation

Remplacer libmpv (lecteur embarqué, 117 Mo) par le lecteur vidéo intégré à Windows (Media Foundation,
`IMFMediaEngine` rendu dans l'hôte enfant du WorkerW). Les images fixes deviennent le fond d'écran
Windows natif. Origine et mesures : prototype `.scratch/mf-proto` (2026-12-12), mémoire projet
« Lecteur Media Foundation vs libmpv » et « Prototype Media Foundation — 6 points vérifiés ».

Mesures de référence (HD 520, écran 1366×768, « Rue sous la pluie.mp4 » H.264 1080×1920, cover) :

| | libmpv (actuel) | Media Foundation (prototype) |
|---|---|---|
| GPU | 29,5 % | 8,6 à 10,2 % |
| Mémoire privée | 177 à 255 Mo | 107 à 154 Mo |
| Images affichées | ~30/s | 29,9/s, min 28 sur la boucle |

## Exigences

- **R1** Une vidéo mp4 (H.264, HEVC) ou webm (VP8, VP9) appliquée se lit en boucle derrière les icônes, sur chaque écran, avec le cadrage choisi (cover, fit, fill).
- **R2** Les réglages existants s'appliquent au nouveau lecteur : boucle on/off, vitesse 0,25× à 2× (4× abandonné, décision de Kevin du 2026-12-12), pause et reprise (manuelle et pause auto).
- **R3** Un GIF ou un WebP animé est converti en mp4 H.264 comme aujourd'hui, puis lu par le nouveau lecteur.
- **R4** Une image fixe (jpg, jpeg, png, bmp) est posée comme fond d'écran Windows natif, sans lecteur vidéo actif.
- **R5** Retirer le fond et Quitter rendent le fond de l'Utilisateur tel qu'avant Wallflow (image, couleur ou diaporama Windows), y compris après une image fixe posée par Wallflow.
- **R6** Un fichier que Windows ne sait pas lire (AV1, mkv, fichier corrompu) affiche le message d'erreur existant ; le fond affiché avant reste en place et l'app ne plante pas.
- **R7** Performance sur la vidéo de référence, en lecture continue : GPU moyen ≤ 15 %, mémoire privée moyenne ≤ 180 Mo, au moins 27 images affichées chaque seconde sur 30 s, boucle comprise.
- **R8** Après Appliquer, la première image s'affiche en moins de 1 s ; aucun fond blanc visible pendant ce délai.
- **R9** La lecture reprend seule après une veille courte et après la perte des hôtes (réémission du WorkerW), sans fond blanc ni bureau noir.
- **R10** libmpv disparaît du produit : plus de `libmpv-2.dll` dans le build ni dans le zip, plus d'étape libmpv dans `tools/setup-binaries.sh` ni dans le README ; le zip pèse ≤ 15 Mo.
- **R11** La documentation dérivée (DESIGN.md, docs/ARCHITECTURE-TECHNIQUE.md, CONTEXT.md, README) décrit le nouveau lecteur et la liste des formats.

## Cas limites

- **C1** Point de boucle de la vidéo (fin → début).
- **C2** Vidéo portrait sur écran paysage (cover rogne le haut et le bas).
- **C3** Deux écrans de tailles différentes.
- **C4** GIF/WebP dont la conversion n'est pas finie au moment d'Appliquer.
- **C5** Image fixe, puis vidéo, puis Retirer : le fond d'origine revient (pas l'image posée par Wallflow).
- **C6** Diaporama Windows actif avant une image fixe : coupé puis relancé à l'identique au Retirer.
- **C7** Vitesse aux bornes (0,25× et 2× ; une valeur enregistrée au-delà joue à 2×).
- **C8** Retirer → Remettre (TEST-MANUEL 9.8-9.9).
- **C9** Fichier mkv ou AV1 appliqué.
