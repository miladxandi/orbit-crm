/*
 * Minimal DOM helpers the Blazor components cannot express on their own: scroll lock behind
 * overlays, an Escape stack for dialogs, and the global shortcut for the search palette.
 * Everything is namespaced on window.orbitUi and safe to load twice.
 */
(function () {
    if (window.orbitUi) return;

    let locks = 0;
    let previousOverflow = "";
    const escStack = [];
    let keyTarget = null;

    function setScrollLock(on) {
        locks = Math.max(0, locks + (on ? 1 : -1));
        const body = document.body;
        if (locks > 0 && previousOverflow === "") {
            previousOverflow = body.style.overflow || "";
            body.style.overflow = "hidden";
        } else if (locks === 0 && previousOverflow !== undefined) {
            body.style.overflow = previousOverflow;
            previousOverflow = "";
        }
    }

    /** Blazor marshals a byte[] as base64; nothing here ever interpolates page data into code. */
    function toBytes(base64) {
        const bin = atob(base64 || "");
        const bytes = new Uint8Array(bin.length);
        for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
        return bytes;
    }

    const stack = {
        push(id, reference) {
            this.remove(id);
            escStack.push({ id, reference });
            setScrollLock(true);
        },
        remove(id) {
            for (let i = escStack.length - 1; i >= 0; i--) {
                if (escStack[i].id === id) {
                    escStack.splice(i, 1);
                    setScrollLock(false);
                    break;
                }
            }
        },
        top() {
            return escStack.length ? escStack[escStack.length - 1] : null;
        }
    };

    async function onKeyDown(event) {
        if (event.key === "Escape") {
            const top = stack.top();
            if (top) {
                event.preventDefault();
                await top.reference.invokeMethodAsync("CloseFromBrowser");
            }
            return;
        }

        if (keyTarget && (event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k") {
            event.preventDefault();
            await keyTarget.invokeMethodAsync("OpenSearch");
            return;
        }

        if (keyTarget && event.altKey && /^[1-9]$/.test(event.key)) {
            event.preventDefault();
            await keyTarget.invokeMethodAsync("ActivateNav", Number(event.key));
        }
    }

    window.orbitUi = {
        /** Opens a dialog: registers its Escape handler and freezes background scrolling. */
        openDialog(id, dotNetRef) {
            stack.push(id, dotNetRef);
            if (!this._bound) {
                document.addEventListener("keydown", onKeyDown);
                this._bound = true;
            }
            return true;
        },

        closeDialog(id) {
            stack.remove(id);
        },

        /** Layout-level shortcuts (Ctrl/Cmd+K, Alt+digit). Pass null to unbind. */
        bindKeys(dotNetRef) {
            keyTarget = dotNetRef;
            if (dotNetRef && !this._bound) {
                document.addEventListener("keydown", onKeyDown);
                this._bound = true;
            }
            return true;
        },

        /**
         * Native insets a hybrid host (MAUI on Android) reports in CSS pixels. The page cannot read
         * them itself: env(safe-area-inset-*) stays 0 unless the device exposes a display cutout.
         */
        setSafeArea(top, bottom) {
            const px = (v) => (Number.isFinite(v) && v > 0 ? `${Math.round(v)}px` : "0px");
            document.documentElement.style.setProperty("--orbit-safe-native-top", px(top));
            document.documentElement.style.setProperty("--orbit-safe-native-bottom", px(bottom));
            return true;
        },

        /**
         * The palette half of the bridge. orbit-theme-boot.js (loaded in <head>) decides what is painted;
         * this namespace only lets Blazor read it, change it, and hear about the device flipping underneath.
         * bind() hands over a .NET reference so a hybrid shell can match its system-bar icons.
         */
        theme: {
            state() {
                return window.orbitTheme ? window.orbitTheme.state() : { mode: "system", dark: false };
            },

            set(mode) {
                if (!window.orbitTheme) return null;
                return window.orbitTheme.set(mode);
            },

            bind(dotNetRef) {
                if (!window.orbitTheme) return false;

                if (this._themeOff) {
                    this._themeOff();
                    this._themeOff = null;
                }
                if (!dotNetRef) return true;

                this._themeOff = window.orbitTheme.subscribe(function (state) {
                    dotNetRef.invokeMethodAsync("OnThemeChanged", state.mode, state.dark)
                        .catch(function () { /* the circuit is gone */ });
                });
                return true;
            }
        },

        focusFirst(selector) {
            const field = document.querySelector(selector);
            if (field) field.focus();
            return !!field;
        },

        /** Scrolls a Kanban column just enough to keep the dragged card visible. */
        reveal(selector) {
            const node = document.querySelector(selector);
            if (node) node.scrollIntoView({ block: "nearest", inline: "nearest" });
            return !!node;
        },

        /**
         * Saves bytes that the API returned in the response body. Blazor marshals a byte[] to base64,
         * so the page hands over the file as text and nothing is ever interpolated into an eval string.
         */
        download(fileName, contentType, base64) {
            const bytes = toBytes(base64);
            const url = URL.createObjectURL(new Blob([bytes], { type: contentType || "application/octet-stream" }));
            const link = document.createElement("a");
            link.href = url;
            link.download = fileName || "download";
            document.body.appendChild(link);
            link.click();
            link.remove();
            setTimeout(() => URL.revokeObjectURL(url), 2000);
            return true;
        },

        /**
         * The install surface, which only the hosted web app implements: orbit-pwa.js is served by
         * Orbit.Web, so the hybrid shell reaches this facade and gets null. The card then renders nothing
         * instead of throwing on a global that a packaged web view never has.
         */
        pwa: {
            snapshot() { return window.orbitPwa ? window.orbitPwa.state() : null; },
            watch(ref) { return window.orbitPwa ? window.orbitPwa.watch(ref) : null; },
            prompt() { return window.orbitPwa ? window.orbitPwa.prompt() : Promise.resolve("unavailable"); }
        },

        /**
         * Hands call audio to a native &lt;audio&gt; element. The provider file is served through Orbit
         * because the token never reaches the browser, so the bytes arrive here and live as an object URL
         * until the same player is pointed at another recording.
         */
        media: {
            urls: new Map(),

            load(id, base64, contentType, autoplay) {
                const node = document.getElementById(id);
                if (!node) return false;

                this.stop(id);
                const url = URL.createObjectURL(new Blob([toBytes(base64)], { type: contentType || "audio/mpeg" }));
                this.urls.set(id, url);
                node.src = url;
                if (autoplay) node.play().catch(function () { /* a blocked gesture is the user's choice */ });
                return true;
            },

            stop(id) {
                const node = document.getElementById(id);
                if (node) {
                    node.pause();
                    node.removeAttribute("src");
                    node.load();
                }
                const previous = this.urls.get(id);
                if (previous) {
                    URL.revokeObjectURL(previous);
                    this.urls.delete(id);
                }
                return true;
            }
        },

        /** Clipboard, with the legacy path for a plain-http host where navigator.clipboard is absent. */
        async copy(text) {
            const value = String(text || "");
            try {
                if (navigator.clipboard && window.isSecureContext) {
                    await navigator.clipboard.writeText(value);
                    return true;
                }
            } catch (e) { /* falls through to the selection path */ }

            try {
                const area = document.createElement("textarea");
                area.value = value;
                area.setAttribute("readonly", "");
                area.style.position = "fixed";
                area.style.opacity = "0";
                document.body.appendChild(area);
                area.select();
                const ok = document.execCommand("copy");
                area.remove();
                return ok;
            } catch (e) {
                return false;
            }
        },

        /**
         * The browser half of the session. Private mode and a full quota both throw, and an app that
         * cannot remember the user is better than one that cannot start, so every call swallows them.
         */
        tokens: {
            key: "orbit.session",

            read() {
                try {
                    const raw = window.localStorage.getItem(this.key);
                    if (!raw) return null;
                    const value = JSON.parse(raw);
                    return { access: value.a || null, refresh: value.r || null };
                } catch (e) {
                    return null;
                }
            },

            write(access, refresh) {
                try {
                    if (!access && !refresh) window.localStorage.removeItem(this.key);
                    else window.localStorage.setItem(this.key, JSON.stringify({ a: access, r: refresh }));
                } catch (e) {
                    /* storage refused: the session simply lives in memory */
                }
                return true;
            },

            clear() {
                try {
                    window.localStorage.removeItem(this.key);
                } catch (e) {
                    /* nothing to forget */
                }
                return true;
            }
        }
    };
})();
