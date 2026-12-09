/*
 * Loaded synchronously in <head>, before the first paint, because a page that paints light and then
 * flips dark is worse than a page that waits a frame. This file owns the whole decision: the stored
 * preference (system|light|dark), the device answer, and the meta colour a native shell reads.
 */
(function () {
    if (window.orbitTheme) return;

    const KEY = "orbit.theme";
    const modes = { system: true, light: true, dark: true };
    const query = window.matchMedia ? window.matchMedia("(prefers-color-scheme: dark)") : null;
    const listeners = [];

    function stored() {
        try {
            const raw = window.localStorage.getItem(KEY);
            return raw && modes[raw] ? raw : "system";
        } catch (e) {
            /* storage refused (private mode, quota): the session still gets a theme, it just resets */
            return "system";
        }
    }

    function resolve(mode) {
        if (mode !== "system") return mode;
        return query && query.matches ? "dark" : "light";
    }

    /*
     * The status-bar icons of a hybrid host sit over --surface, so the meta colour has to follow the
     * palette too; otherwise Android paints a stale bar colour in landscape where the cutout letterboxes.
     */
    function syncMeta() {
        const meta = document.querySelector('meta[name="theme-color"]');
        if (!meta) return;
        const surface = getComputedStyle(document.documentElement).getPropertyValue("--surface").trim();
        if (surface) meta.setAttribute("content", surface);
    }

    function paint() {
        const mode = stored();
        const theme = resolve(mode);
        document.documentElement.dataset.theme = theme;
        syncMeta();
        return { mode: mode, theme: theme, dark: theme === "dark" };
    }

    let state = paint();

    function emit() {
        for (const listener of listeners.slice()) {
            try { listener(state); } catch (e) { /* one bad subscriber must not stop the rest */ }
        }
    }

    if (query) {
        const onDevice = function () {
            // An explicit choice outranks the device, so only "system" reacts.
            if (state.mode !== "system") return;
            state = paint();
            emit();
        };
        if (query.addEventListener) query.addEventListener("change", onDevice);
        else if (query.addListener) query.addListener(onDevice);
    }

    window.orbitTheme = {
        state: function () { return state; },

        set: function (mode) {
            const next = modes[mode] ? mode : "system";
            try { window.localStorage.setItem(KEY, next); } catch (e) { /* in-memory only */ }
            state = paint();
            emit();
            return state;
        },

        /** The device can flip while the web view is paused; a host calls this when it comes back. */
        refresh: function () {
            state = paint();
            emit();
            return state;
        },

        subscribe: function (fn) {
            listeners.push(fn);
            return function () {
                const i = listeners.indexOf(fn);
                if (i >= 0) listeners.splice(i, 1);
            };
        }
    };
})();
