# Issue 003 — Volume dans le tray

> **Statut : ⛔ Obsolète — son retiré du produit.** Décision `menu-tray-vermillon` (2026-08-10,
> voir DESIGN.md) : plus aucun contrôle de volume nulle part, `Wallpaper` toujours muet en dur
> (`MpvPlayer.cs` `mute=yes`). `Settings.Volume`/`Muted` et tout le plumbing associé ont été
> retirés. `gh issue list` ne montre aucune issue ouverte sur ce dépôt — ce fichier ne doit plus
> se lire comme un travail restant.

## What to build

Ajouter un contrôle de volume et un indicateur muet dans le menu contextuel de l'icône de
la zone de notification (tray), pour permettre à l'Utilisateur de régler le volume sans
ouvrir la fenêtre.

## Acceptance criteria

- [x] Le menu du tray contient un sous-menu ou une entrée pour le volume
- [ ] Un slider (ou un équivalent WPF-UI) permet de régler le volume 0-100 depuis le tray
- [x] L'état muet est visible dans le tray (icône ou texte)
- [x] Le toggle muet est accessible depuis le tray
- [x] Les changements depuis le tray sont immédiats et persistés
- [x] L'état du tray est synchronisé avec celui de la fenêtre (si l'un change, l'autre suit)
- [x] `dotnet build` réussi

## Blocked by

- Issue 002
