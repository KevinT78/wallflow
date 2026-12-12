# Evals : lecteur-media-foundation

statut: building
risque: medium — si ça casse, le fond reste noir, blanc ou figé, ou le fond d'origine de l'Utilisateur n'est pas rendu (réglage perdu, rattrapable à la main) ; aucune donnée ni argent perdu
maquette: aucune

Exigences : `prd.md` (même dossier)

Outils de preuve à verser dans `tools/` par la construction (repris du prototype) :
`tools/mesure-ressources.ps1` (GPU, CPU, mémoire d'un processus), `tools/mesure-fluidite.py`
(images distinctes par seconde de l'hôte via PrintWindow, échantillons blancs, plus long figement).

## Evals

- [x] E1 — La vidéo de référence appliquée s'affiche derrière les icônes, en cover, sur l'écran 1366×768 (R1). Preuve : capture écran après réduction de toutes les fenêtres, vidéo visible sous les icônes, cadrage plein écran
- [x] E2 — Un mp4 H.264, un mp4 HEVC et un webm VP9 se lisent tous (R1). Preuve : test d'intégration qui applique chaque fichier de `tools/bench-media/` et attend la première image (événement FirstFrameReady) en moins de 5 s
- [x] E3 — Cadrages cover, fit et fill donnent trois rendus distincts et conformes (R1). Preuve : trois captures de l'hôte, cover sans bande noire, fit avec bandes, fill étiré
- [x] E4 [bord] — Vidéo portrait sur écran paysage : cover rogne haut et bas, centré (C2, R1). Preuve : capture de l'hôte avec « Rue sous la pluie.mp4 », aucune bande noire
- [ ] E5 [bord] — Deux écrans de tailles différentes : chacun son lecteur, cadrage propre à chaque écran (C3, R1). Preuve : TEST-MANUEL §multi-écran rejoué avec un second écran, captures des deux
- [x] E6 — Boucle off : la vidéo s'arrête sur sa dernière image ; boucle on : elle repart (R2). Preuve : test d'intégration sur une vidéo de 3 s, position lue après 5 s
- [x] E7 [bord] — Vitesse 0,25× et 2× appliquées sans erreur, durée de lecture mesurée cohérente ; 4× enregistré joue à 2× (C7, R2 ; borne abaissée de 4× à 2× sur décision de Kevin du 2026-12-12 : au-delà, le moteur de Windows se fige). Preuve : test d'intégration, position après 4 s ≈ 1 s à 0,25× et ≈ 8 s à 2× et à 4×
- [x] E8 — Pause auto (fenêtre maximisée) fige l'image, sa levée relance la lecture (R2). Preuve : `tools/mesure-fluidite.py` : 0 image/s pendant la pause, ≥ 27/s après
- [x] E9 — Un WebP animé appliqué est converti puis lu par le nouveau lecteur (R3). Preuve : `tools/bench-media/webp-reference.webp` appliqué, mp4 présent dans le cache, première image ≤ 5 s après la fin de conversion
- [x] E10 [bord] — Pendant la conversion d'un GIF/WebP, le fond affiché avant reste en place, puis bascule seul sur l'animation (C4, R3). Preuve : capture pendant la conversion (ancien fond), puis `tools/mesure-fluidite.py` > 0 image/s après
- [x] E11 — Une image jpg appliquée devient le fond Windows natif, et aucun lecteur vidéo ne tourne (R4). Preuve : registre `HKCU\Control Panel\Desktop\WallPaper` = l'image, aucun hôte Wallflow enfant du WorkerW, GPU du processus Wallflow ≈ 0
- [x] E12 [bord] — Image fixe, puis vidéo, puis Retirer : le fond d'origine revient, pas l'image posée par Wallflow (C5, R5). Preuve : test AppService avec faux lecteur : chemin du fond d'origine restauré ; puis vérification réelle du registre `WallPaper`
- [x] E13 [bord] — Diaporama Windows actif, image fixe appliquée puis Retirer : le diaporama repart à l'identique (C6, R5). Preuve : test AppService (snapshot restauré) + TEST-MANUEL §7 rejoué
- [x] E14 — Quitter après une vidéo rend le fond d'origine, comme aujourd'hui (R5). Preuve : TEST-MANUEL §Quitter rejoué, capture du bureau
- [x] E15 [bord] — Un mkv ou un AV1 appliqué affiche le message d'erreur, le fond précédent reste, l'app tourne encore (C9, R6). Preuve : test d'intégration (événement Error → PlaybackError), processus vivant après 5 s
- [x] E16 — Performance de référence : GPU moyen ≤ 15 %, mémoire privée ≤ 180 Mo, ≥ 27 images chaque seconde sur 30 s avec la boucle (R7, C1). Preuve : `tools/mesure-ressources.ps1` et compteurs d'images rendues et perdues du moteur (`IMFMediaEngineEx.GetStatistics`, commande `stats` du banc), sorties collées dans la PR. Changé le 2026-12-12 sur décision de Kevin : `tools/mesure-fluidite.py` ne capture que 26 à 30 fois par seconde sous charge et ne peut pas compter 30 images/s
- [x] E17 — Première image ≤ 1 s après Appliquer, 0 échantillon blanc (R8). Preuve : journal (délai Appliquer → FirstFrameReady) et `tools/mesure-fluidite.py` lancé avant Appliquer
- [ ] E18 [bord] — Veille courte : la lecture reprend seule, ≥ 27 images/s au réveil, 0 blanc (R9). Preuve : veille de 2 min avec réveil programmé (méthode du prototype), `tools/mesure-fluidite.py` avant et après
- [ ] E19 [bord] — Perte des hôtes (réémission du WorkerW) : le watchdog recrée les hôtes et la vidéo reprend (R9). Preuve : test existant de PlayerManager adapté + TEST-MANUEL §4 rejoué
- [x] E20 [bord] — Retirer → Remettre ne laisse ni bureau noir ni fond blanc (C8, R9). Preuve : TEST-MANUEL 9.8-9.9 rejoué, captures
- [x] E21 — Plus de libmpv : aucun `libmpv*.dll` dans le build et le zip, aucune mention dans setup-binaries et le README (R10). Preuve : `ls src/Wallflow/bin/Release/**/libmpv*` vide ; `unzip -l` du zip sans libmpv ; `rg -i libmpv tools/setup-binaries.sh README.md` vide
- [x] E22 — Zip ≤ 15 Mo (R10). Preuve : `tools/package.ps1` puis taille du zip
- [x] E23 — La doc dérivée décrit le nouveau lecteur et les formats (R11). Preuve : skill doc-verite sur DESIGN.md, docs/ARCHITECTURE-TECHNIQUE.md, CONTEXT.md, README.md : 0 écart
- [x] E24 — Suite de tests existante verte, tests MpvPlayer remplacés par ceux du nouveau lecteur (R1, R2). Preuve : `sh .claude/checks.sh`

## Décisions prises sans Kevin

- **Fichier non lisible (AV1, mkv) : message d'erreur, pas de conversion.** Convertir demanderait un ffmpeg capable de décoder ces formats, donc un zip plus lourd. À valider : refuser, ou convertir comme les GIF.
- **Pendant la conversion d'un GIF/WebP, l'ancien fond reste affiché.** Aujourd'hui, libmpv lit le GIF original en attendant ; le lecteur de Windows ne lit pas les GIF.
- **Images fixes : fond Windows natif.** Plus de lecteur actif pour une image, donc 0 % GPU ; en contrepartie, Wallflow modifie le fond enregistré de Windows et doit le rendre au Retirer/Quitter (E12, E13).
- **Risque noté medium.** Aucune donnée perdue ; le pire est un fond d'origine à reposer à la main. Le palier de revue reste 2 (fichiers de palier 2 touchés).
- **Fichiers de test HEVC et webm** (E2) : absents de `tools/bench-media/`, et le ffmpeg minimal ne sait pas en produire. La construction en téléchargera deux courts, sous licence libre, et les versera dans `tools/bench-media/`.
- **Deux écrans** (E5) : preuve seulement si un second écran est branché ; sinon l'eval reste ouverte et le rapport le dit.
- **Seuils de performance** (GPU ≤ 15 %, mémoire ≤ 180 Mo, ≥ 27 images/s, première image ≤ 1 s) : marges prises au-dessus des mesures du prototype, pour une seule machine (HD 520).
