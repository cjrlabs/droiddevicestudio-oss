# DroidDevice Studio brand

**Mark:** the dD monogram, a D whose counter holds a lowercase d ("DroidDevice" in one sign). It is the sibling of the
iDevice Studio mark (same D, same rounded stroke ends, the d takes the place of the i). Wordmark: "DroidDevice Studio"
in Inter Display SemiBold, converted to outlines (OFL-1.1 allows this).

## Files

| File | Use |
|---|---|
| `mark.svg` | Symbol, brand teal, 32 px and up |
| `mark-small.svg` | Small-size cut for 16–24 px (bigger d on a 16 px grid) |
| `mark-black.svg`, `mark-small-black.svg` | One colour (print, engraving, stamps) |
| `lockup-horizontal.svg` | Symbol + wordmark on light backgrounds |
| `lockup-horizontal-dark.svg` | On dark backgrounds (`#40CFAE` + `#F5F5F7`) |
| `lockup-horizontal-white.svg`, `-black.svg` | One colour, reversed / plain |
| `lockup-stacked.svg`, `-black.svg` | Square-ish spaces (social, splash) |
| `app.ico` | Windows icon: 16/20/24 from the small cut, 32/40/48/64/128/256 from the mark (exe, window, installer). Copy in `src/DroidDeviceStudio.App/Assets/app.ico` |
| `web/` | Favicon (`favicon.ico`, `favicon.svg`), PNG icons, `apple-touch-icon.png`, `site.webmanifest`, `head-snippet.html` |
| `build_kit.py` | Rebuilds the masters: `python branding/build_kit.py branding <Inter-4.1.zip>` (needs `fonttools`) |

## Colours

| Name | HEX | RGB | Use |
|---|---|---|---|
| Brand teal | `#007F66` | 0 127 102 | Mark on light backgrounds, app accent, accent buttons (white text 5.0:1) |
| Light teal | `#40CFAE` | 64 207 174 | Mark on dark backgrounds, app accent in the dark theme |
| Ink | `#1D1D1F` | 29 29 31 | Wordmark on light backgrounds |
| Paper | `#F5F5F7` | 245 245 247 | Wordmark on dark backgrounds |

Teal on purpose, not Android green (`#3DDC84`): the app is not a Google product and should not look like one. The values
live in `src/DroidDeviceStudio.App/Styles/Tokens.axaml` (`AccentColor`, `SystemAccentColor*`); the sidebar draws the
mark from the `LogoMark` geometry in the accent colour, so it follows the theme.

## Rules

- **Clear space:** at least the width of the d's stem (≈ 1/8 of the mark height) on every side.
- **Minimum size:** mark 16 px (use `mark-small.svg` up to 24 px); horizontal lockup 140 px wide.
- **Backgrounds:** brand teal on white or light grey; light teal or white on dark. On photos only in white with enough
  contrast.
- **Don't:** stretch or rotate, recolour outside the palette (no Android green), add shadows, outlines or gradients,
  fill the d, set the wordmark in another font, or combine the mark with the Android robot.

## Notes

- Trademark: no clearance search has been done (the name "Droid" also still needs checking, see CLAUDE.md). Check the
  DPMA/EUIPO databases and a reverse image search before a public launch.
- The d inside the D is a real cut-out (even-odd fill): whatever is behind the mark shows through; the d's own counter
  is an island of the mark colour.
