# Évolutions possibles

Pistes notées le 2026-12-05 pour un développement futur, rien n'est décidé ni planifié.
Origine : comparaison avec Lively Wallpaper, Wallpaper Engine, Sucrose, ScreenPlay, AutoWall,
weebp et LivePaper (pages officielles et code source lus ce jour-là, logiciels non installés),
et bug « le fond de base ne revient pas au Quitter » (PR #31).

Chaque piste dit ce qui change pour l'Utilisateur, d'où elle vient, et ce qui la freine.
Les pistes qui contredisent un non-objectif de [DESIGN.md](../DESIGN.md) le signalent : les
reprendre demande d'abord de réviser ce non-objectif.

## 1. Gardien : rendre le fond après un arrêt forcé ou un plantage

- **Pour l'Utilisateur** : si Wallflow est tué (gestionnaire des tâches, plantage, outil qui
  coupe le processus), le bureau retrouve son diaporama Windows ou une image de secours, au lieu
  de rester vide jusqu'au prochain lancement.
- **Pourquoi** : aujourd'hui Quitter et Retirer rendent le fond (PR #31), mais un processus tué
  n'exécute plus une ligne. Seul un autre processus vivant peut réparer le bureau.
- **Référence** : Lively le fait avec `Lively.Watchdog`, un petit exécutable séparé qui attend la
  mort du processus principal, ferme les fonds restés ouverts puis demande à Windows de repeindre
  le bureau (`SystemParametersInfo(SPI_SETDESKWALLPAPER, null)`), code lu dans
  `src/Lively/Lively.Utility.Watchdog/Program.cs` du dépôt rocksdanister/lively.
- **À faire mieux que Lively** : ce repeint simple vide le fond enregistré quand l'Utilisateur a
  un diaporama (mesuré le 2026-12-05 : écran noir). Le gardien de Wallflow réutiliserait la
  relance du diaporama et l'image de secours déjà en place.
- **Points d'attention** : un nom d'exécutable différent de `wallflow.exe` (sinon « tuer
  wallflow » le tue aussi) ; détaché de l'arbre de processus de Wallflow ; ne rien faire si
  Wallflow est sorti proprement ; quelques Mo de mémoire en plus et un fichier de plus dans le zip.

## 2. Pause par écran

- **Pour l'Utilisateur** : avec plusieurs écrans, un jeu en plein écran sur l'écran 1 ne fige
  plus le fond de l'écran 2.
- **Aujourd'hui** : la pause auto met en pause tous les écrans à la fois.
- **Référence** : Lively met en pause écran par écran depuis sa v2.2.1 ; Wallpaper Engine est
  critiqué sur ses forums pour une pause commune à tous les écrans.

## 3. Règles de pause par application

- **Pour l'Utilisateur** : choisir « pause quand tel logiciel est au premier plan » (ou au
  contraire « jamais de pause pour celui-ci »), au-delà des règles fixes actuelles (plein écran,
  fenêtre maximisée, verrou de session, batterie, économie d'énergie sous Windows 11).
- **Référence** : Lively (réglages Performance, règles par application).
- **Frein** : ajoute un écran de configuration, à mettre en regard de la fenêtre unique et
  minimale de DESIGN.md.

## 4. Pilotage en ligne de commande

- **Pour l'Utilisateur** : appliquer un fond, mettre en pause ou retirer depuis un script, un
  raccourci ou le planificateur de tâches (par exemple un fond différent le soir).
- **Référence** : Lively (page « Command Line Controls » de son wiki), weebp (`wp`).
- **Base existante** : Wallflow accepte déjà des arguments (`--tray`, `--wake-relaunch`) et
  transmet un signal à l'instance en cours ; il faudrait y ajouter des commandes.

## 5. Fond différent par écran, ou fond étalé sur plusieurs écrans

- **Pour l'Utilisateur** : une vidéo par écran, ou une seule vidéo très large répartie sur tous.
- **Référence** : ScreenPlay, Lively, Sucrose.
- **Contredit DESIGN.md** : « wallpaper différent par écran » est un non-objectif v1, et la
  décision figée est « même wallpaper sur tous les écrans ».

## 6. Fonds en page web ou interactifs, bibliothèque de fonds en ligne

- **Pour l'Utilisateur** : fonds HTML, shaders ou mini-jeux, et catalogue de fonds à télécharger.
- **Référence** : Lively, Wallpaper Engine (Workshop Steam), Sucrose (boutique), ScreenPlay.
- **Contredit DESIGN.md** : non-objectifs v1 (« wallpapers HTML/interactifs, bibliothèque en
  ligne »). Ce serait un autre produit, beaucoup plus lourd (moteur web embarqué), à l'opposé du
  zip de 51 Mo. Noté pour mémoire, non recommandé.

## Défauts connus, non corrigés

- **Relancer Wallflow pendant son message de fermeture le fait planter** : l'instance qui se
  ferme reçoit « montre ta fenêtre » alors que sa fenêtre est déjà fermée. Rare à l'usage.
  Vu le 2026-12-05 dans le journal Application de Windows.
- **Pendant « Retirer le fond d'écran », la surveillance qui relance les lecteurs reste active
  pendant leur arrêt** et pourrait en recréer un. Relevé en revue de code de la PR #31, non
  reproduit.
- **Sortie de veille non revérifiée** depuis la PR #31 (cas de [TEST-MANUEL.md](./TEST-MANUEL.md) §4).

## Ce que Wallflow fait et les autres ne documentent pas

À garder en tête avant de changer de cap : léger (zip de 51 Mo), lecture du WebP animé (converti
en vidéo pour le décodage matériel), pause sur fenêtre maximisée et session verrouillée, et
gestion du diaporama Windows (mis en pause puis relancé, image de secours s'il ne repart pas).
