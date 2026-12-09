/* The hero letterform: the real Orbit «O», extruded, turning under a moving rim light.
   Nothing here reaches the network — three.js is vendored in ./vendor/three (see vendor/README.md)
   and the glyph path is inlined below, so the section renders offline and inside a deployed zip. */

import * as THREE from 'three';
import { SVGLoader } from 'three/addons/loaders/SVGLoader.js';

const GLYPH_SVG = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 52.03 59.04">' +
  '<path fill="#FFFFFF" fill-rule="evenodd" d="M44.15 28.7l0 1.86c0,4.68 -0.85,8.69 -2.55,12.06 ' +
  '-1.7,3.36 -4.05,5.95 -7.05,7.78 -3.02,1.82 -6.46,2.74 -10.37,2.74 -3.91,0 -7.38,-0.92 -10.4,-2.74 ' +
  '-3.02,-1.83 -5.38,-4.42 -7.09,-7.78 -1.7,-3.37 -2.56,-7.38 -2.56,-12.06l0 -1.86c0,-4.67 0.85,-8.69 ' +
  '2.54,-12.07 1.71,-3.37 4.06,-5.97 7.06,-7.79 3.01,-1.83 6.47,-2.74 10.39,-2.74 3.91,0 7.36,0.91 ' +
  '10.38,2.74 3.01,1.82 5.38,4.42 7.09,7.79 1.71,3.38 2.56,7.4 2.56,12.07zm-11.19 1.86l0 -1.92c0,-3.02 ' +
  '-0.35,-5.56 -1.04,-7.62 -0.7,-2.06 -1.69,-3.63 -3,-4.69 -1.31,-1.05 -2.91,-1.59 -4.8,-1.59 -1.94,0 ' +
  '-3.57,0.54 -4.87,1.59 -1.3,1.06 -2.28,2.63 -2.92,4.69 -0.66,2.06 -0.98,4.6 -0.98,7.62l0 1.92c0,2.97 ' +
  '0.34,5.5 0.99,7.59 0.67,2.09 1.65,3.66 2.96,4.75 1.31,1.08 2.94,1.62 4.88,1.62 1.89,0 3.48,-0.54 ' +
  '4.79,-1.62 1.3,-1.09 2.29,-2.66 2.96,-4.75 0.69,-2.09 1.03,-4.62 1.03,-7.59z"/></svg>';

const SCALE = 0.17;

const visual = document.getElementById('hero-visual');
const canvas = document.getElementById('orbit-canvas');

if (visual && canvas) {
  if (window.matchMedia('(prefers-reduced-motion: reduce)').matches) {
    // A still letterform is the answer here, and it is already in the markup: the SVG shows because
    // .is-3d is never added.
    window.__orbitHero = { mode: 'static', reduced: true, info: () => ({ calls: 0 }) };
  } else {
    try {
      run(visual, canvas);
    } catch (err) {
      console.warn('orbit hero: staying with the flat letterform', err);
      window.__orbitHero = { mode: 'fallback', reduced: false, info: () => ({ calls: 0 }) };
    }
  }
}

function run(visual, canvas) {
  const renderer = new THREE.WebGLRenderer({ canvas, antialias: true, alpha: true,
    powerPreference: 'high-performance' });
  renderer.setClearAlpha(0);
  renderer.toneMapping = THREE.ACESFilmicToneMapping;
  renderer.toneMappingExposure = 1.06;

  const scene = new THREE.Scene();
  const camera = new THREE.PerspectiveCamera(32, 1, 0.1, 100);
  camera.position.set(0, 0, 16);

  const pivot = new THREE.Group();
  const letter = buildGlyph(scene, pivot);
  if (!letter) {
    renderer.dispose();
    window.__orbitHero = { mode: 'no-shapes', reduced: false, info: () => ({ calls: 0 }) };
    return;
  }

  scene.add(new THREE.AmbientLight(0xffffff, 0.32));

  const key = new THREE.DirectionalLight(0xffffff, 2.2);
  key.position.set(5, 7, 9);
  scene.add(key);

  const rim = new THREE.DirectionalLight(0x9a8cff, 3.6);
  scene.add(rim);

  const spark = new THREE.PointLight(0xd6ccff, 30, 30, 2);
  scene.add(spark);

  const glow = buildGlow();
  scene.add(glow);

  applyEnvironment(renderer, scene);

  visual.classList.add('is-3d');

  let w = 0, h = 0;
  const resize = () => {
    const box = visual.getBoundingClientRect();
    if (box.width < 1 || box.height < 1) return;
    w = Math.round(box.width);
    h = Math.round(box.height);
    renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
    renderer.setSize(w, h, false);
    camera.aspect = w / h;
    camera.updateProjectionMatrix();
  };
  resize();
  new ResizeObserver(resize).observe(visual);

  let onScreen = true;
  new IntersectionObserver((entries) => { onScreen = entries.some(e => e.isIntersecting); },
    { rootMargin: '160px' }).observe(visual);

  const clock = new THREE.Clock();
  let prev = 0;
  let frameCount = 0;

  const frame = () => {
    frameCount++;
    const t = clock.getElapsedTime();
    const dt = Math.min(0.05, Math.max(0, t - prev));
    prev = t;

    pivot.rotation.y += dt * 0.55;
    pivot.rotation.x = Math.sin(t * 0.31) * 0.15;
    pivot.rotation.z = Math.sin(t * 0.23) * 0.05;
    pivot.position.y = Math.sin(t * 0.7) * 0.2;

    const a = t * 0.85;
    rim.position.set(Math.cos(a) * 9, Math.sin(a * 0.7) * 6 + 2.5, Math.sin(a) * 9);
    spark.position.set(Math.cos(-a * 1.25) * 6.5, Math.sin(-a * 0.9) * 5.5, 7.5);

    // The glint is the light passing behind the ring, not a blinking texture.
    const shine = 0.34 + 0.34 * Math.pow(Math.abs(Math.sin(a * 0.5)), 3);
    glow.material.opacity = shine;
    glow.scale.setScalar(11 + shine * 4.5);

    if (onScreen && !document.hidden) renderer.render(scene, camera);
    requestAnimationFrame(frame);
  };
  requestAnimationFrame(frame);

  window.__orbitHero = {
    mode: '3d',
    reduced: false,
    diag: {
      shapes: letter.shapes,
      holes: letter.holes,
      curves: letter.curves,
      tris: letter.tris,
      size: [letter.box.x, letter.box.y, letter.box.z].map(function (v) { return Math.round(v * 100) / 100; }),
      pivotKids: pivot.children.length,
      sceneKids: scene.children.length,
      memGeometries: renderer.info.memory.geometries,
      visible: pivot.visible
    },
    info: () => ({ calls: renderer.info.render.calls, triangles: renderer.info.render.triangles, w, h }),
    // A verification probe runs with the browser panel hidden, where requestAnimationFrame is throttled
    // to a stop; this draws one frame on demand so the render itself stays measurable.
    renderOnce: () => {
      renderer.render(scene, camera);
      return { calls: renderer.info.render.calls, triangles: renderer.info.render.triangles,
        lines: renderer.info.render.lines, points: renderer.info.render.points };
    },
    frames: () => frameCount,
    stop: () => { cancelAnimationFrame(frame); }
  };
}

function buildGlyph(scene, pivot) {
  const paths = new SVGLoader().parse(GLYPH_SVG).paths;
  const shapes = [];
  for (const path of paths) shapes.push(...SVGLoader.createShapes(path));
  if (shapes.length === 0) return null;

  const caps = new THREE.MeshStandardMaterial({ color: 0xffffff, metalness: 0.95, roughness: 0.17,
    envMapIntensity: 1.35 });
  const walls = new THREE.MeshStandardMaterial({ color: 0xcfc7ff, metalness: 0.86, roughness: 0.42,
    envMapIntensity: 1.05 });

  const inner = new THREE.Group();
  const tris = [];
  for (const shape of shapes) {
    const geo = new THREE.ExtrudeGeometry(shape, {
      depth: 3.1, curveSegments: 22, bevelEnabled: true, bevelThickness: 0.6, bevelSize: 0.42,
      bevelOffset: 0, bevelSegments: 5
    });
    tris.push(geo.getIndex() ? geo.getIndex().count / 3 : geo.attributes.position.count / 3);
    inner.add(new THREE.Mesh(geo, [caps, walls]));
  }

  // SVG counts y downward; the flip puts the letterform the right way up.
  inner.scale.set(SCALE, -SCALE, SCALE);
  inner.updateMatrixWorld(true);

  const box = new THREE.Box3().setFromObject(inner);
  if (box.isEmpty() || !isFinite(box.min.x)) return null;
  inner.position.sub(box.getCenter(new THREE.Vector3()));
  inner.updateMatrixWorld(true);

  // Everything is hung off `pivot`, which is what turns; adding the letter to the scene as well would
  // silently reparent it out of the thing the animation rotates.
  pivot.add(inner);
  scene.add(pivot);
  // One shape carrying the counter as a hole is what makes this an O rather than a filled disc.
  return { inner: inner, shapes: shapes.length, holes: shapes.map(function (sh) { return sh.holes.length; }),
    curves: shapes.map(function (sh) { return sh.curves.length + sh.holes.reduce(function (n, hh) { return n + hh.curves.length; }, 0); }),
    tris: tris, box: box.getSize(new THREE.Vector3()) };
}

function buildGlow() {
  const size = 256;
  const cv = document.createElement('canvas');
  cv.width = cv.height = size;
  const ctx = cv.getContext('2d');
  const grad = ctx.createRadialGradient(size / 2, size / 2, 0, size / 2, size / 2, size / 2);
  grad.addColorStop(0, 'rgba(170,155,255,0.95)');
  grad.addColorStop(0.42, 'rgba(96,80,220,0.30)');
  grad.addColorStop(1, 'rgba(0,0,0,0)');
  ctx.fillStyle = grad;
  ctx.fillRect(0, 0, size, size);

  const tex = new THREE.CanvasTexture(cv);
  tex.colorSpace = THREE.SRGBColorSpace;

  const sprite = new THREE.Sprite(new THREE.SpriteMaterial({ map: tex, transparent: true,
    blending: THREE.AdditiveBlending, depthWrite: false, opacity: 0.4 }));
  sprite.position.z = -3.5;
  sprite.scale.setScalar(12);
  return sprite;
}

/* Metal needs something to reflect. Six generated gradient faces cost a few kilobytes and keep the
   page free of an .hdr download, which a self-hosted marketing bundle should not depend on. */
function applyEnvironment(renderer, scene) {
  const pairs = [
    [0x8f83ff, 0x2a2358], [0x5a4fd0, 0x141026],
    [0xffffff, 0x9a8cff], [0x181430, 0x241d4a],
    [0x7a6cf0, 0x241d4a], [0x4a3fa8, 0x171233]
  ];

  const images = pairs.map(([from, to]) => {
    const cv = document.createElement('canvas');
    cv.width = cv.height = 128;
    const ctx = cv.getContext('2d');
    const g = ctx.createLinearGradient(0, 0, 0, 128);
    g.addColorStop(0, '#' + from.toString(16).padStart(6, '0'));
    g.addColorStop(1, '#' + to.toString(16).padStart(6, '0'));
    ctx.fillStyle = g;
    ctx.fillRect(0, 0, 128, 128);
    return cv;
  });

  const cube = new THREE.CubeTexture(images);
  cube.colorSpace = THREE.SRGBColorSpace;
  cube.needsUpdate = true;

  const pmrem = new THREE.PMREMGenerator(renderer);
  scene.environment = pmrem.fromCubemap(cube).texture;
  pmrem.dispose();
}
