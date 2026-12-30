# Wallflow

Wallflow est une application Windows qui applique un **wallpaper** animé (GIF, WebP animé, vidéo) ou
fixe derrière les icônes du bureau, sur tous les écrans, avec une pause automatique (débrayable)
quand une application passe en plein écran ou en fenêtre maximisée, que la session est verrouillée,
ou que le PC est sur batterie.
Ce fichier est un glossaire — le vocabulaire canonique du domaine, rien d'autre.

> **Vue produit** : [docs/VUE-PRODUIT.md](./docs/VUE-PRODUIT.md) · **Architecture technique** :
> [docs/ARCHITECTURE-TECHNIQUE.md](./docs/ARCHITECTURE-TECHNIQUE.md) · **Décisions produit** :
> [DESIGN.md](./DESIGN.md).
> _Généré au commit `699c035` (2026-12-28)._
<!-- doc-provenance: commit=699c035 generated=2026-12-28 -->

## Langage

### Acteurs (rôles)

**Utilisateur** :
La personne qui utilise le PC. Unique acteur du produit : il dépose un fichier, il obtient un
`Wallpaper`. Pas de compte, pas de rôle, pas de multi-utilisateur.
_Avoid_: user, client

### Objets métier

**Wallpaper** :
Le fichier média appliqué en fond d'écran : GIF, WebP animé, mp4/webm/mkv ou image fixe (jpg, png,
bmp). Un seul `Wallpaper` actif à la fois, affiché à l'identique sur tous les écrans, selon les
`Réglages de lecture` courants (par défaut : en boucle, muet, cadré « cover », vitesse normale ; une
image fixe ne suit que le cadrage). Un fichier que Windows ne sait pas lire est signalé dans la
fenêtre, si elle est ouverte, et le `Wallpaper` précédent revient. C'est le dernier appliqué qui est restauré au démarrage de Windows, si
« Démarrer avec Windows » est activé.
_Avoid_: fond d'écran animé vs statique (pas de distinction dans le produit : même objet), thème,
skin

**Récents** :
Liste des 10 derniers `Wallpaper` appliqués, affichée en grille (le « héros » de la fenêtre) avec
leurs vignettes. Cliquer un récent le ré-applique ; la vignette du `Wallpaper` actif y porte un
marquage (bordure + badge). Clic droit sur une vignette : `Retirer des récents` ou ouvrir
l'emplacement du fichier. C'est la seule « bibliothèque » du produit.
_Avoid_: bibliothèque, collection, favoris (rien n'est épinglable)

**Retirer des récents** :
Action de l'`Utilisateur` (clic droit sur une vignette) qui ôte une entrée de la liste des
`Récents`. N'affecte **pas** la lecture : retirer la vignette du `Wallpaper` actif ne l'arrête pas
(il continue de jouer, il n'est simplement plus dans la grille). Distinct de `Retirer le fond
d'écran`.
_Avoid_: supprimer (aucun fichier n'est effacé du disque)

**Pause manuelle** :
Arrêt de la lecture décidé par l'`Utilisateur` (bouton de la fenêtre ou menu de l'icône de la zone de
notification). Ne se lève que par l'`Utilisateur`.
_Avoid_: stop (la lecture reprend où elle en était, rien n'est déchargé)

**Pause auto** :
Arrêt de la lecture décidé par l'application quand la fenêtre active est en plein écran ou
maximisée, que la session est verrouillée, que le PC est sur batterie, ou que l'économiseur d'énergie de
Windows est activé (sur secteur, il n'existe qu'à partir de Windows 11 24H2). Elle
touche tous les écrans à la fois et se lève seule quand la condition disparaît. Débrayable (toggle Réglages, `AutoPauseEnabled`) —
désactivée, aucune de ces conditions ne met en pause.

**Retirer le fond d'écran** :
Action de l'`Utilisateur` (bouton de la fenêtre ou menu de l'icône de la zone de notification) qui arrête
d'afficher le `Wallpaper` actif, sans toucher au fichier : il n'y a plus de wallpaper courant, le bureau
Windows natif est rendu (`Restauration du bureau`), mais l'app reste ouverte dans la zone de
notification. Réversible en cliquant un `Récents`. Persistant : au démarrage suivant, sans wallpaper courant, le bureau reste normal. Distinct de `Pause manuelle` (qui fige
l'image sans rendre le bureau) et de `Quitter` (qui ferme l'app).
_Avoid_: stop, arrêter (ambigus avec la pause)

**Restauration du bureau** :
Rendre à l'`Utilisateur` son fond Windows, au `Retirer le fond d'écran` et au `Quitter`. Wallflow
demande à Windows de repeindre le fond enregistré et, si une image fixe l'avait remplacé, remet celui
d'origine. Sans cette demande, le bureau reste blanc.

**Réglages** :
Ce que le produit persiste et restaure : démarrage avec Windows, pause auto, les `Réglages de
lecture`, le `Wallpaper` courant et les `Récents`.
_Avoid_: préférences, options, settings (dans la prose)

**Réglages de lecture** :
Trois réglages, communs à tous les wallpapers, appliqués et enregistrés immédiatement :

- **cadrage** : cover (« Remplir » dans Windows), fit (« Ajuster ») ou fill (« Étirer ») ;
- **boucle** : oui ou non ;
- **vitesse** : 0,5x, 1x, 1,5x ou 2x.

Une image fixe ne suit que le cadrage. Il n'y a pas de réglage du son : un `Wallpaper` est toujours
muet (DESIGN.md, écart du 2026-08-10).

_Avoid_: options de lecture, paramètres vidéo, volume, muet (ce ne sont plus des réglages)

**Diaporama Windows** :
Le réglage natif de Windows qui fait défiler périodiquement un dossier d'images en fond d'écran
(intervalle et mélange réglés dans les paramètres Windows). Distinct du `Wallpaper` de Wallflow, qui
n'a aucune notion de diaporama (un seul `Wallpaper` actif à la fois). Tant qu'un `Wallpaper` Wallflow
est actif, Wallflow coupe ce diaporama pour supprimer son tick périodique — qui repeignait l'écran
par-dessus le `Wallpaper` (flicker) — puis le restaure à l'identique au `Retirer le fond d'écran` ou
au `Quitter`. Si son dossier d'images est alors introuvable, Wallflow pose une image fixe de secours
s'il en trouve une, et un message l'explique (sauf à la fermeture de la session Windows).
_Avoid_: slideshow, diaporama (sans « Windows » — ce n'est pas une fonction de Wallflow)

### Faux-amis à ne pas confondre

- **Pause manuelle** vs **Pause auto** : la fin d'un jeu plein écran lève la pause auto, jamais une pause
  manuelle posée avant.
- **`Wallpaper`** (l'objet du produit) vs **fond d'écran Windows** (le réglage natif de l'OS) : un
  `Wallpaper` animé s'affiche dans une fenêtre de Wallflow, derrière les icônes, sans toucher au
  réglage natif. Une image fixe, elle, remplace ce réglage ; Wallflow note le fond d'origine pour le
  rendre (`Restauration du bureau`).
- **`Wallpaper`** (l'objet de Wallflow) vs **`Diaporama Windows`** (le réglage natif de l'OS qui fait
  défiler des images) : Wallflow ne propose pas de diaporama ; il coupe celui de Windows pendant qu'un
  `Wallpaper` est actif, puis le restaure. Ne pas confondre non plus avec les `Récents`, qui ne
  défilent pas tout seuls.
- **`Récents`** (historique re-cliquable) vs bibliothèque (n'existe pas : Wallflow pointe vers les fichiers
  de l'`Utilisateur` là où ils sont, sans les déplacer ni les modifier. Il ne garde de son côté qu'une copie
  convertie des GIF et WebP, et une copie du fond d'origine tant qu'une image fixe le remplace).
- **`Retirer des récents`** vs `Retirer le fond d'écran` : le premier n'ôte qu'une vignette, le second rend
  le bureau. Voir leurs définitions.
