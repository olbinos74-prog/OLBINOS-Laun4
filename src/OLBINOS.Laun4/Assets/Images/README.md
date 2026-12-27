# Image assets

This folder is the central home for launcher artwork.

Suggested organization as the project grows:
- `Brand/` — logos and brand marks
- `Backgrounds/` — page and panel backgrounds
- `Icons/` — UI and navigation icons
- `Instances/` — build/modpack cover images
- `Servers/` — server artwork

Keep source artwork here and reference packaged WPF images as `Resource` items.
The project file includes image files recursively from `Assets\**`, so new images
inside this folder are automatically included in the application resources.
