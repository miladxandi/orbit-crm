/*
 * The install surface: registers the shell worker and keeps one readable state object for the circuit.
 *
 * Blazor Server cannot cache its own pages, so the worker is registered after the load event — a
 * service-worker fetch handler competing with the first SignalR handshake makes the circuit look slow
 * on a cold start for no benefit.
 */
(function () {
    if (window.orbitPwa) return;

    const standalone = window.matchMedia ? window.matchMedia('(display-mode: standalone)') : null;
    let registration = null;
    let deferred = null;
    let installed = !!(standalone && standalone.matches);
    let reference = null;

    const secure = location.protocol === 'https:' || location.hostname === 'localhost' || location.hostname === '127.0.0.1';
    const supported = 'serviceWorker' in navigator && secure;

    function state() {
        return {
            supported: supported,
            registered: !!registration,
            installable: !!deferred,
            installed: installed
        };
    }

    function emit() {
        const next = state();
        window.dispatchEvent(new CustomEvent('orbit-pwa:state', { detail: next }));
        if (reference) {
            try { reference.invokeMethodAsync('OnPwaState', next); } catch (e) { /* circuit gone */ }
        }
    }

    window.addEventListener('beforeinstallprompt', function (event) {
        // Held, not auto-shown: the install card offers it, and a prompt fired on page load is dismissed
        // reflexively and then suppressed by the browser for a long while.
        event.preventDefault();
        deferred = event;
        emit();
    });

    window.addEventListener('appinstalled', function () {
        deferred = null;
        installed = true;
        emit();
    });

    if (standalone && standalone.addEventListener) {
        standalone.addEventListener('change', function (event) {
            installed = event.matches;
            emit();
        });
    }

    window.orbitPwa = {
        state: state,

        register: function () {
            if (!supported || registration) return Promise.resolve(false);
            return navigator.serviceWorker
                .register('/sw.js', { scope: '/' })
                .then(function (reg) {
                    registration = reg;
                    emit();
                    return true;
                })
                .catch(function () { return false; });
        },

        /** Hands the current state to a circuit and every later change; a null ref detaches it. */
        watch: function (ref) {
            reference = ref || null;
            return state();
        },

        /** 'accepted' | 'dismissed' | 'unavailable' — the caller decides what to say in each case. */
        prompt: function () {
            if (!deferred) return Promise.resolve('unavailable');
            const choice = deferred;
            deferred = null;
            emit();

            return choice.prompt().then(function () {
                return choice.userChoice;
            }).then(function (result) {
                if (!result || result.outcome !== 'accepted') emit();
                return result ? result.outcome : 'dismissed';
            }).catch(function () { return 'unavailable'; });
        }
    };

    // Registered on load, and the worker takes over the next visit; this one keeps its live circuit.
    window.addEventListener('load', function () {
        if (!navigator.serviceWorker) return;
        navigator.serviceWorker.getRegistration('/').then(function (existing) {
            if (existing) {
                registration = existing;
                emit();
                return;
            }
            window.orbitPwa.register().then(function (ok) { if (!ok) emit(); });
        });
    });
})();
