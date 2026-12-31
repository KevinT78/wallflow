# Vue produit — Wallflow

> **Niveau 1 / 2** — Présentation du produit, sans connaissance technique.
> Pour le détail d'implémentation, voir [ARCHITECTURE-TECHNIQUE.md](./ARCHITECTURE-TECHNIQUE.md).
> Le vocabulaire employé ici est défini dans [../CONTEXT.md](../CONTEXT.md).
> _Généré au commit `699c035` (2026-12-28)._
<!-- doc-provenance: commit=699c035 generated=2026-12-28 -->

## Ce que fait Wallflow

Wallflow met un GIF, une vidéo ou une image en fond d'écran Windows, d'un simple glisser-déposer.

L'animation se met en pause toute seule quand elle ne sert à rien : fenêtre en plein écran ou maximisée,
session verrouillée, PC sur batterie. Le fond revient à chaque démarrage de Windows. Ces deux
automatismes sont actifs par défaut et se désactivent dans les Réglages.

## Le parcours type

Le produit se vit en deux temps : une première utilisation de dix secondes, puis plus rien — il
travaille seul en arrière-plan.

1. Au premier lancement, la grille des récents ne contient qu'une tuile « + » avec l'invite « Dépose un
   fichier ou clique ».
2. L'utilisateur glisse un fichier n'importe où sur la fenêtre (un voile « Dépose pour appliquer » apparaît
   le temps du glisser) ou clique la tuile « + » pour le choisir. Il est appliqué immédiatement, sur tous
   les écrans, en boucle et sans son par défaut.
3. L'utilisateur ferme la fenêtre : Wallflow continue dans la zone de notification, il n'y repense plus. Un
   clic sur son icône rouvre la fenêtre.
4. À tout moment, **Retirer le fond d'écran** (depuis la fenêtre ou la zone de notification) rend le
   bureau Windows d'origine tout en gardant l'application prête à ré-appliquer ; **Quitter** ferme
   l'application en restaurant lui aussi le fond — jamais de bureau blanc.

## Ce qu'on peut faire depuis la fenêtre

- **Reprendre un fond récent** : la grille garde les 10 derniers, un clic suffit. Un clic droit permet
  de retirer un fond de la grille ou d'ouvrir l'emplacement du fichier. Le fond actif porte un badge.
- **Mettre en pause** à la main. Cette pause ne se lève que si on la lève soi-même.
- **Régler la lecture**, derrière le bouton Réglages :
  - cadrage : « Cover » remplit l'écran en rognant les bords, « Fit » montre tout avec des bandes, « Fill »
    étire l'image ;
  - boucle, et vitesse (0,5x, 1x, 1,5x ou 2x), pour les animations seulement.

  Il n'y a jamais de son.
- **Choisir les automatismes** : démarrage avec Windows et pause automatique.
- **Retirer le fond** ou **quitter**.

Sans ouvrir la fenêtre, l'info-bulle de l'icône de la zone de notification donne le nom du fond actif.
L'icône montre aussi la pause manuelle ; une pause automatique seule ne la change pas, elle reste sur
« lecture ».

## Pourquoi l'animation s'est arrêtée

La pause automatique se déclenche sur tous les écrans à la fois, et se lève seule, dans quatre cas :

- la fenêtre active est en plein écran (jeu, vidéo) ou maximisée ;
- la session Windows est verrouillée ;
- le portable est sur batterie ;
- l'économiseur d'énergie de Windows est activé (sur secteur, il n'existe qu'à partir de Windows 11 24H2).

Elle se désactive entièrement dans les Réglages, pour qui préfère que le fond joue en toutes circonstances.

## Après un redémarrage ou une veille

**Au démarrage de Windows**, le fond revient sans aucune action, tant que « Démarrer avec Windows » est
activé dans les Réglages.

**Au réveil**, avec ce même réglage, Wallflow se relance tout seul s'il avait disparu pendant une
veille prolongée. Une application fermée avec **Quitter**, elle, ne revient pas. Et si c'est Windows qui a
repris la main sur le bureau, l'application s'en aperçoit en 30 secondes au plus et se réinstalle
d'elle-même : plus de bureau noir au réveil.

## Quels fichiers fonctionnent

- **Sans rien installer** : GIF, WebP animés, images jpg, png et bmp, et les mp4 H.264.
- **Avec une extension du Microsoft Store** : les mp4 HEVC (« Extensions vidéo HEVC »), les mp4 AV1
  (« AV1 Video Extension ») et les webm VP8 ou VP9 (« Web Media » / « VP9 »).
- **Selon les codecs présents dans Windows** : les mkv.

Un GIF ou un WebP est d'abord converti en vidéo : l'ancien fond reste affiché pendant ce temps, et le
fichier d'origine n'est pas modifié. Les fois suivantes, l'animation démarre directement : la copie est
gardée tant que le fichier ne change pas et reste dans les récents.

## Le fond n'a pas changé

Windows n'a pas su lire le fichier : le fond précédent revient. Le message d'erreur ne dure que
4 secondes et ne s'affiche que si la fenêtre de Wallflow est ouverte. Une vidéo qui ne montre rien
au bout de 10 secondes est relancée une fois, puis abandonnée de la même façon. S'il n'y avait pas de
fond précédent, ou si son fichier a disparu, le fond est retiré.

## Si Windows affichait déjà un diaporama

Si le fond natif de Windows est réglé en **diaporama** (un dossier d'images qui
défilent), Wallflow le met en pause tant qu'un wallpaper est actif — sinon l'image du diaporama
réapparaîtrait brièvement à chaque changement, par-dessus l'animation (un clignotement gênant).
La pause **tient dans la durée** : si quelque chose relance le diaporama en cours de route (le
panneau Personnalisation de Windows, une autre application), Wallflow s'en aperçoit et le remet en
pause — le clignotement ne revient pas sans qu'on ait à redémarrer l'application.
Le diaporama est remis exactement comme il était — mêmes images, même intervalle — dès qu'on retire
le fond ou qu'on quitte. Si son dossier d'images a été déplacé ou supprimé entre-temps, il ne peut pas
repartir : Wallflow pose à la place une image fixe (un fond Windows récent encore présent sur le PC,
sinon l'image par défaut de Windows ; si aucune n'existe, le bureau reste de couleur unie). Un message
explique comment retrouver le diaporama, sauf quand c'est la session Windows qui se ferme.

## Comment ça marche

Wallflow est une application de bureau autonome : pas de serveur, pas de compte, pas de connexion
internet. Pour une animation, elle glisse sa propre fenêtre d'affichage *derrière* les icônes du
bureau — le fond d'écran natif de Windows n'est pas remplacé, seulement recouvert — et confie la
lecture au lecteur vidéo intégré à Windows. Une image fixe est posée directement comme fond d'écran
Windows, sans lecteur. Quand on retire le fond ou qu'on quitte, l'application rend le fond
d'origine et demande à Windows de le repeindre, pour qu'il réapparaisse intact.

Un petit fichier sur le PC garde le wallpaper courant, les récents, les réglages et le fond d'origine à
rendre. Rien ne quitte la machine.
