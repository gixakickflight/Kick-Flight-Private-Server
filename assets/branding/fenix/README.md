# Fenix branding

App icon and favicon: the black Phoenix on yellow (`fenix-icon-1024.png`, what the client build ships).
Website header and social image: the "Kick-Flight Fenix" logo (`fenix-title-logo.png`, also used in game).

## Files
| File | Use |
| --- | --- |
| `fenix-icon-1024.png` | Launcher and notification icon source |
| `fenix-icon-{512,192,180,64,32,16}.png`, `favicon.ico` | Resized from `fenix-icon-1024.png`: web icons and favicon |
| `fenix-title-logo.png` | Title/loading logo; source of the site header logo and `og:image` |
| `fenix-f-1024.png` | Transparent mark used by the adaptive-icon foreground and notification silhouette |
| `fenix-icon.svg`, `fenix-f.svg` | Retired "F" mark; do not regenerate icons from these |

Site copies, all in `deploy/site/assets/` (nginx only serves `/assets/` from this folder): `fenix-logo.png` (600x257),
`fenix-og.png` (1200x630), `favicon.ico`, `fenix-icon-{180,192,512}.png`. `fenix-f.png` and `kick-flight-logo.png`
are legacy URLs that now hold the current logo, because pages saved in the server state still link them.

## Regenerating
Resize only, e.g. `magick fenix-icon-1024.png -resize 180x180 fenix-icon-180.png`.
