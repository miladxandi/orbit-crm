# Vendored assets

Nothing on this page is hot-linked, so the marketing bundle works offline and inside a deployed zip.

| file | version | bytes | sha256 |
|---|---|---:|---|
| `three/three.module.min.js` | three 0.170.0 (`build/three.module.min.js`) | 691,648 | `08fd7545d13d2c7fb65ab691530a802dafefd638596501854f267d0fb13c39e7` |
| `three/SVGLoader.js` | three 0.170.0 (`examples/jsm/loaders/SVGLoader.js`) | 69,698 | `7839736ad83df8c25d339f2c1e3b7f49c595e4d444b54905f26bece24702f51f` |
| `../fonts/vazirmatn-var.woff2` | Vazirmatn variable (100–900), copied from `src/Orbit.Ui/wwwroot/fonts` | 50,684 | `e382101336c6eb32cfb31381c027d02d2e0354bad08f6a395d4088beb3db3d91` |

Fetched 2026-12-08 from `https://unpkg.com/three@0.170.0/…` (MIT, `three.js` authors). `SVGLoader.js` imports the
bare specifier `three`, which `index.html` resolves through an import map — keep both files together and leave the
import map in place.

`../assets/orbit-glyph.svg` is the same letterform, extracted from
[`design/orbit-logo/Orbit-Icon-Only.svg`](../../design/orbit-logo/Orbit-Icon-Only.svg): its one white `<path>` with
two closed contours (the ring and its counter), in the file's own `52.03 × 59.04` box. The 2D fallback renders that
file; `hero.js` carries the identical path inlined so the extrusion needs no fetch.
