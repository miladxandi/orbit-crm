/*
 * Orbit shell cache. The data of this CRM always comes from the Open API over a live circuit, so the
 * worker never pretends to be an offline database: it keeps the files that make the app *look* like
 * Orbit (styles, scripts, fonts, icons, the offline page) so a launch without a network still paints a
 * real page instead of a browser error.
 *
 * Everything is network-first on purpose. An offline-first cache would serve yesterday's orbit-ui.css
 * after a deploy, and a stale stylesheet reads as a broken fix. Revalidation is cheap here: Kestrel
 * answers with 304 for these paths.
 */

const SHELL = 'orbit-shell-v3';
const OFFLINE = '/offline.html';

const ASSETS = [
    OFFLINE,
    '/manifest.webmanifest',
    '/Orbit.Web.styles.css',
    '/_framework/blazor.web.js',
    '/_content/Orbit.Ui/css/orbit-ui.css',
    '/_content/Orbit.Ui/js/orbit-theme-boot.js',
    '/_content/Orbit.Ui/js/orbit-ui.js',
    '/_content/Orbit.Ui/js/orbit-charts.js',
    '/_content/Orbit.Ui/libs/apexcharts/apexcharts.css',
    '/_content/Orbit.Ui/libs/apexcharts/apexcharts.min.js',
    '/_content/Orbit.Ui/fonts/vazirmatn-var.woff2',
    '/_content/Orbit.Ui/fonts/vazirmatn-var-medium.woff2',
    '/_content/Orbit.Ui/fonts/vazirmatn-var-bold.woff2',
    '/_content/Orbit.Ui/img/orbit-logo.svg',
    '/icons/icon-192.png',
    '/icons/icon-512.png',
    '/icons/apple-touch-icon.png',
    '/icons/favicon-32.png',
    '/icons/favicon-16.png'
];

// Content-addressed or version-pinned: a fresh copy only ever arrives with a new file name, so the
// cache can answer first and the network never has to be waited for.
const IMMUTABLE = [
    '/_content/Orbit.Ui/fonts/',
    '/_content/Orbit.Ui/libs/apexcharts/',
    '/icons/'
];

// A cached answer here would be wrong rather than merely old: the circuit, and anything the API host
// puts behind auth and ownership checks.
const BYPASS = ['/_blazor', '/api/'];

self.addEventListener('install', event => {
    event.waitUntil((async () => {
        const cache = await caches.open(SHELL);
        await Promise.allSettled(ASSETS.map(url => cache.add(new Request(url, { cache: 'reload' }))));
        await self.skipWaiting();
    })());
});

self.addEventListener('activate', event => {
    event.waitUntil((async () => {
        for (const key of await caches.keys()) {
            if (key !== SHELL) await caches.delete(key);
        }
        await self.clients.claim();
    })());
});

self.addEventListener('fetch', event => {
    const request = event.request;
    if (request.method !== 'GET') return;

    const url = new URL(request.url);
    // The Open API is a different origin and carries the user's rows: pass through untouched.
    if (url.origin !== self.location.origin) return;
    if (BYPASS.some(prefix => url.pathname.startsWith(prefix))) return;

    if (request.mode === 'navigate') {
        event.respondWith(fetch(request).catch(() => caches.match(OFFLINE)));
        return;
    }

    if (IMMUTABLE.some(prefix => url.pathname.startsWith(prefix))) {
        event.respondWith(caches.match(request).then(hit => hit || fetchAndCache(request)));
        return;
    }

    event.respondWith(fetchAndCache(request).catch(() => caches.match(request)));
});

async function fetchAndCache(request) {
    // no-cache, not no-store: the browser still sends its validator and Kestrel answers 304, but a
    // long-dated Cache-Control from a proxy can never be the reason a deploy goes unseen.
    const response = await fetch(request, { cache: 'no-cache' });
    if (response.ok && !response.headers.get('Set-Cookie')) {
        const cache = await caches.open(SHELL);
        cache.put(request, response.clone());
    }
    return response;
}
