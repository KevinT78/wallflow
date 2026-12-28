# Vue produit — Wallflow

> **Niveau 1 / 2** — Document de présentation, destiné à un lecteur non technique.
> Pour le détail d'implémentation, voir [ARCHITECTURE-TECHNIQUE.md](./ARCHITECTURE-TECHNIQUE.md).
> Le vocabulaire employé ici est défini dans [../CONTEXT.md](../CONTEXT.md).
> _Généré au commit `272af0d` (2026-12-27)._
<!-- doc-provenance: commit=272af0d generated=2026-12-27 -->

## En une phrase

Wallflow permet à un **Utilisateur** Windows de transformer n'importe quel GIF, WebP animé, vidéo ou
image en **wallpaper** (fond d'écran), animé ou fixe, d'un simple glisser-déposer — l'application vit dans la
zone de notification, se met en **pause auto** (débrayable) dès que la fenêtre active est en
plein écran ou maximisée, que la session est verrouillée ou que le PC est sur batterie, et restaure le
wallpaper à chaque démarrage de Windows (réglage « Démarrer avec Windows », activé par défaut).

## Le rôle unique

| Rôle | Ce qu'il fait |
|------|---------------|
| **Utilisateur** | Dépose un fichier, obtient un fond d'écran animé. C'est tout. |

```mermaid
mindmap
  root((🖼️ Wallflow))
    🎬 Appliquer
      Glisser-déposer un fichier n'importe où sur la fenêtre
      Tuile + pour parcourir ses fichiers
      GIF, WebP animé, vidéo, image
      Même wallpaper sur tous les écrans
      Coupe le diaporama Windows le temps de l'affichage, contre le clignotement
      Une image fixe devient le fond Windows
      Un fichier illisible → message si la fenêtre est ouverte, retour au fond précédent
    🕘 Récents
      Grille des 10 derniers, en héros de la fenêtre
      Un clic pour ré-appliquer
      Le wallpaper actif est marqué d'un badge
      Clic droit : retirer des récents
      Clic droit : ouvrir l'emplacement du fichier
    ⏸️ Pause
      Bouton pause manuelle
      Pause auto quand la fenêtre active est en plein écran ou maximisée
      Pause sur tous les écrans à la fois
      Pause auto à la session verrouillée
      Pause auto sur batterie
      Pause auto quand l'économiseur d'énergie de Windows est activé
      Débrayable depuis les Réglages
      Icône de la zone de notification : montre la pause manuelle, pas la pause auto
      Info-bulle de la zone de notification : nom du wallpaper actif
    🎛️ Lecture
      Cadrage cover, fit ou fill
      Boucle on/off
      Vitesse par paliers 0.5x à 2x
      Toujours sans son, aucun contrôle de volume
    🧹 Retirer / Quitter
      Retirer le fond, le bureau natif revient
      Le diaporama Windows éventuel est remis comme avant
      Dossier du diaporama introuvable → message et image de secours
      L'app reste dans la zone de notification
      Quitter rend aussi le fond, sans bureau blanc
      Les deux accessibles depuis la fenêtre
    ⚙️ Réglages
      Démarrage avec Windows, qui ramène le dernier wallpaper
      Pause auto activable/désactivable
      Se relance tout seul si l'app a disparu pendant une veille prolongée
```

## Le parcours type

Le produit se vit en deux temps : une première utilisation de dix secondes, puis plus rien — il
travaille seul en arrière-plan.

```mermaid
flowchart TD
    A[L'utilisateur ouvre Wallflow] --> B[Il dépose un GIF, une vidéo ou une image dans la fenêtre]
    B --> C[Le fichier devient le fond d'écran, sur tous les écrans]
    C --> D[L'utilisateur ferme la fenêtre, Wallflow reste dans la zone de notification]
    D --> E{"Fenêtre active en plein écran ou maximisée,<br/>session verrouillée ou PC sur batterie ?"}
    E -->|oui| F[Pause auto : l'animation s'arrête]
    F -->|la condition disparaît| C
    E -->|non| C
    D -.->|redémarrage de Windows| G[Wallflow se relance et restaure le wallpaper]
    D -.->|sortie de veille prolongée, si l'app avait disparu| G
    G --> C
```

1. Premier lancement : une fenêtre au style éditorial (fond crème, encre, accent vermillon,
   titres en serif), presque vide — la grille des récents ne contient qu'une tuile « + » avec
   l'invite « dépose un fichier ou clique ».
2. L'utilisateur glisse un fichier (n'importe où sur la fenêtre, un voile « Dépose pour appliquer »
   apparaît le temps du glisser) ou clique la tuile « + » pour le choisir — il est appliqué
   immédiatement (par défaut : en boucle et sans son, le produit n'a aucun contrôle de volume).
   Cadrage, boucle et vitesse se règlent derrière le bouton Réglages de la fenêtre ; le wallpaper qui
   joue est repérable d'un coup d'œil à son badge dans la grille et, sans même ouvrir la fenêtre, à
   l'info-bulle de l'icône de la zone de notification. Cette icône montre aussi la pause manuelle ;
   une pause auto seule ne la change pas, elle reste sur « lecture ».
3. L'utilisateur ferme la fenêtre : Wallflow continue dans la zone de notification, il n'y repense plus.
4. Quand la fenêtre active passe en plein écran (jeu, vidéo) ou est maximisée, que la session
   Windows est verrouillée, que le portable passe sur batterie, ou que l'économiseur d'énergie de
   Windows est activé (sur secteur, il n'existe qu'à partir de Windows 11 24H2), l'animation se met en
   pause toute seule, sur tous les écrans à la fois — zéro impact sur les performances ou l'autonomie.
   Ce comportement se désactive entièrement depuis les Réglages pour qui préfère que le wallpaper
   continue de jouer en toutes circonstances.
5. Au redémarrage de Windows, le wallpaper revient sans aucune action, tant que « Démarrer avec
   Windows » est activé dans les Réglages (il l'est par défaut) ; même chose si l'application
   avait disparu pendant une longue mise en veille prolongée — elle se relance toute seule au réveil.
   Une application fermée avec **Quitter**, elle, ne revient pas au réveil.
   Et si c'est Windows qui a repris la main sur le bureau pendant la veille, l'application s'en
   aperçoit en 30 secondes au plus et se réinstalle d'elle-même : plus de bureau noir au réveil.
6. À tout moment, **Retirer le fond d'écran** (depuis la fenêtre ou la zone de notification) rend le
   bureau Windows d'origine tout en gardant l'application prête à ré-appliquer ; **Quitter** ferme
   l'application en restaurant lui aussi le fond — jamais de bureau blanc.

## Les concepts en relation

```mermaid
graph LR
    U[Utilisateur] -->|dépose un fichier| W[Wallpaper]
    U -->|re-clique dans| R[Récents]
    R -->|ré-applique| W
    W -->|affiché sur| E[Chaque écran]
    S[Système Windows] -->|plein écran / maximisée / verrou / batterie| P[Pause auto]
    P -->|suspend| W
```

## L'architecture, en bref

Wallflow est une application de bureau autonome : pas de serveur, pas de compte, pas de connexion
internet. Pour une animation, elle glisse sa propre fenêtre d'affichage *derrière* les icônes du
bureau — le fond d'écran natif de Windows n'est pas remplacé, seulement recouvert — et confie la
lecture au lecteur vidéo intégré à Windows. Une image fixe est posée directement comme fond d'écran
Windows, sans lecteur. Quand on retire le fond ou qu'on quitte, l'application rend le fond
d'origine et demande à Windows de le repeindre, pour qu'il réapparaisse intact.

Formats lus : vidéos mp4 (H.264 ; HEVC avec « Extensions vidéo HEVC » du Microsoft Store), webm
(VP8/VP9, avec les extensions Web Media / VP9 du Store), mkv selon les codecs présents dans
Windows, GIF et WebP animés, images jpg, png et bmp. AV1 n'est pas lu. Un fichier que Windows ne
sait pas lire affiche un message d'erreur de 4 secondes dans la fenêtre de Wallflow (rien n'est visible
si elle est fermée) et le fond précédent revient. Même issue pour une vidéo qui ne
montre aucune image au bout de 10 secondes : Wallflow la relance une fois, puis revient au fond
précédent, ou retire le fond s'il n'y en avait pas ou si son fichier a disparu.

Cas particulier : si le fond natif de Windows est réglé en **diaporama** (un dossier d'images qui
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

Le lecteur de Windows ne lit pas les GIF ni les WebP animés : ils sont convertis en vidéo, en
arrière-plan. La copie est gardée tant que le fichier ne change pas et reste dans les récents ; sinon, il
sera converti de nouveau. L'ancien fond reste affiché pendant la conversion, l'animation prend le
relais dès qu'elle est prête, et les fois suivantes elle démarre directement. Rien ne change pour l'utilisateur : ses fichiers d'origine restent intacts et ce sont
eux qu'il voit dans les récents.

```mermaid
flowchart LR
    A["Fenêtre + icône<br/>de notification"] --> B["Cœur de l'application"]
    B --> C["Lecteur vidéo de Windows<br/>(un par écran)"]
    C --> D["Bureau Windows<br/>(derrière les icônes)"]
    B -.->|sauvegarde locale| E["Réglages + récents<br/>(fichier sur le PC)"]
```

| Brique | Rôle |
|--------|------|
| Fenêtre + icône de notification | Le seul point de contact : déposer un fichier, revoir les récents, mettre en pause. |
| Cœur de l'application | Décide quoi jouer et quand se mettre en pause ; surveille plein écran, fenêtre maximisée, verrou de session et batterie (débrayable). |
| Lecteur vidéo de Windows | Décode et affiche les vidéos (et les GIF/WebP convertis), toujours sans son, selon les réglages de lecture (cadrage, boucle, vitesse). Les images fixes passent par le fond d'écran Windows. |
| Convertisseur | Transforme les GIF/WebP animés en vidéo, en arrière-plan, et garde la copie tant qu'ils restent dans les récents, pour que le lecteur de Windows puisse les lire. |
| Sauvegarde locale | Un petit fichier sur le PC : wallpaper courant, récents, réglages, fond d'origine à rendre. Rien ne quitte la machine. |
