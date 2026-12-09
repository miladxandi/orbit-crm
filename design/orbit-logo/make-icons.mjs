/*
 * Regenerates every shipped form of the Orbit mark from one file: Orbit-Curved.svg.
 *
 *   node design/orbit-logo/make-icons.mjs            # the five SVGs
 *   node design/orbit-logo/make-icons.mjs --rasters  # + the web/Android/iOS PNGs (needs Chrome)
 *
 * The export carries its artwork twice: a base64 raster of itself and, underneath, the vector plate and
 * glyph paths. Only the vectors are read here. The soft drop shadow baked into the raster is dropped
 * because Resizetizer renders the adaptive layers through Skia, which ignores SVG filters, and an icon
 * that only shadows on some platforms is not one mark.
 *
 * Raster icons get the full-bleed square plate, not the rounded Curved outline: browsers, launchers and
 * iOS all apply their own mask, and a pre-rounded source doubles that radius into a floating tile.
 */
import fs from "node:fs";
import path from "node:path";
import { execFileSync } from "node:child_process";

const HERE = path.dirname(new URL(import.meta.url).pathname.replace(/^\/(\w:)/, "$1"));
const REPO = path.resolve(HERE, "..", "..");
const SRC = path.join(HERE, "Orbit-Curved.svg");
const S = 152.55;

const src = fs.readFileSync(SRC, "utf8");
const plate = /class="fil0" d="([^"]+)"/.exec(src)[1];
const glyph = /class="fil1" d="([^"]+)"/.exec(src)[1];
const g = /<linearGradient id="id1"[^>]*x1="([-\d.]+)" y1="([-\d.]+)" x2="([-\d.]+)" y2="([-\d.]+)"[\s\S]*?stop-color:#([0-9A-Fa-f]{6})[\s\S]*?stop-color:#([0-9A-Fa-f]{6})/.exec(src);
const [, gx1, gy1, gx2, gy2, c0, c1] = g;

// The glyph's own box, measured from the path: used to centre the splash mark.
const GLYPH = { x: 42.66, y: 37.65, w: 65.75, h: 77.27 };

const gradient = (id, k) => `    <linearGradient id="${id}" gradientUnits="userSpaceOnUse" x1="${(gx1 * k).toFixed(3)}" y1="${(gy1 * k).toFixed(3)}" x2="${(gx2 * k).toFixed(3)}" y2="${(gy2 * k).toFixed(3)}">
      <stop offset="0" stop-color="#${c0}"/>
      <stop offset="1" stop-color="#${c1}"/>
    </linearGradient>`;

const doc = (size, defs, body) => `<?xml version="1.0" encoding="UTF-8"?>
<svg xmlns="http://www.w3.org/2000/svg" width="${size}" height="${size}" viewBox="0 0 ${size} ${size}">
  <defs>
${defs}
  </defs>
${body}
</svg>
`;

const white = (transform) => `  <g${transform ? ` transform="${transform}"` : ""}>
    <path fill="#ffffff" fill-rule="nonzero" d="${glyph}"/>
  </g>`;

const ADAPT = 432;
const ka = ADAPT / S;
const SP = 512;
const ksp = (SP * 0.8) / GLYPH.h;
const gcx = (GLYPH.x + GLYPH.w / 2).toFixed(3);
const gcy = (GLYPH.y + GLYPH.h / 2).toFixed(3);

const svgs = {
  // In-app and browser-tab mark: the Curved artwork minus its raster and shadow.
  "src/Orbit.Ui/wwwroot/img/orbit-logo.svg": doc(S, gradient("orbitPlate", 1),
    `  <path fill="url(#orbitPlate)" fill-rule="nonzero" d="${plate}"/>
  <path fill="#ffffff" fill-rule="nonzero" d="${glyph}"/>`),

  // Adaptive background: full bleed, because every launcher mask crops the edges.
  "src/Orbit.Maui/Resources/AppIcon/appicon.svg": doc(ADAPT, gradient("orbitPlate", ka),
    `  <rect width="${ADAPT}" height="${ADAPT}" fill="url(#orbitPlate)"/>`),

  // Adaptive foreground: the glyph exactly where the Curved artwork puts it.
  "src/Orbit.Maui/Resources/AppIcon/appiconfg.svg": doc(ADAPT,
    "    <!-- mark only: the plate is the background layer, so no colour is painted here -->",
    white(`scale(${ka.toFixed(5)})`)),

  // Splash: the mark alone on the MauiSplashScreen field, centred on its own box.
  "src/Orbit.Maui/Resources/Splash/splash.svg": doc(SP,
    "    <!-- white mark on the brand field supplied by MauiSplashScreen Color -->",
    white(`translate(${SP / 2},${SP / 2}) scale(${ksp.toFixed(5)}) translate(-${gcx},-${gcy})`))
};

// Square source for the rasters, kept out of the shipped tree.
const squareTmp = path.join(REPO, "design/orbit-logo/.orbit-logo-square.svg");
svgs["design/orbit-logo/.orbit-logo-square.svg"] = doc(S, gradient("orbitPlate", 1),
  `  <rect width="${S}" height="${S}" fill="url(#orbitPlate)"/>
  <path fill="#ffffff" fill-rule="nonzero" d="${glyph}"/>`);

for (const [rel, text] of Object.entries(svgs)) {
  const to = path.join(REPO, rel);
  fs.mkdirSync(path.dirname(to), { recursive: true });
  fs.writeFileSync(to, text);
  console.log(rel, text.length + "B");
}

if (!process.argv.includes("--rasters")) {
  console.log("\nSVGs written. Re-run with --rasters for the PNG icons (needs Chrome).");
  fs.rmSync(squareTmp, { force: true });
} else {
  const chrome = process.env.CHROME ||
    "C:/Program Files/Google/Chrome/Application/chrome.exe";
  const OUT = path.join(REPO, "src/Orbit.Web/wwwroot/icons");
  fs.mkdirSync(OUT, { recursive: true });

  const icons = [
    ["favicon-16.png", 16],
    ["favicon-32.png", 32],
    ["apple-touch-icon.png", 180],
    ["icon-192.png", 192],
    ["icon-512.png", 512]
  ];

  for (const [name, px] of icons) {
    const html = path.join(REPO, "design/orbit-logo/.icon-" + px + ".html");
    fs.writeFileSync(html, `<!doctype html><meta charset=utf-8><style>html,body{margin:0;padding:0}` +
      `img{display:block;width:${px}px;height:${px}px}</style>` +
      `<img src="file:///${squareTmp.replace(/\\/g, "/")}">`);
    execFileSync(chrome, [
      "--headless=new", "--disable-gpu", "--no-first-run", "--hide-scrollbars",
      "--default-background-color=00000000", "--force-device-scale-factor=1",
      `--window-size=${px},${px}`, `--screenshot=${path.join(OUT, name)}`,
      "file:///" + html.replace(/\\/g, "/")
    ], { stdio: "ignore" });
    fs.rmSync(html, { force: true });
    const b = fs.readFileSync(path.join(OUT, name));
    console.log("icons/" + name, b.readUInt32BE(16) + "x" + b.readUInt32BE(20), b.length + "B");
  }
  fs.rmSync(squareTmp, { force: true });
}
