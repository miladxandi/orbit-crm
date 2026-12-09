/*
 * ApexCharts bridge. The library is vendored under wwwroot/libs/apexcharts (v5.0.0, the last release
 * whose manifest still says MIT) so the hybrid shell paints charts with no internet access at all.
 *
 * .NET owns every figure: labels, values and finished display strings arrive from the page and this
 * file only decides how they are painted. The one exception is an axis tick, which Apex invents itself —
 * those go through faNumber, a digit map, never a business format.
 */
(function () {
    if (window.orbitCharts) return;

    const LIB = "_content/Orbit.Ui/libs/apexcharts/apexcharts.min.js";
    const FA = ["۰", "۱", "۲", "۳", "۴", "۵", "۶", "۷", "۸", "۹"];
    const charts = new Map();
    let loading = null;

    function toFa(text) {
        return String(text).replace(/[0-9]/g, function (d) { return FA[Number(d)]; });
    }

    function faNumber(value) {
        const n = Number(value);
        if (!Number.isFinite(n)) return toFa(value);
        const ascii = n.toLocaleString("en-US", { maximumFractionDigits: Number.isInteger(n) ? 0 : 1 });
        return toFa(ascii).replace(/\./g, "٫");
    }

    /** Series colours are design tokens, and an SVG attribute never resolves var(), so read them here. */
    function resolve(value, fallback) {
        if (!value) return fallback;
        const m = /^var\((--[a-z0-9_-]+)\)$/i.exec(String(value).trim());
        if (!m) return String(value);
        const found = getComputedStyle(document.documentElement).getPropertyValue(m[1]).trim();
        return found || fallback;
    }

    function palette() {
        const cs = getComputedStyle(document.documentElement);
        const get = function (name, fallback) {
            const v = cs.getPropertyValue(name).trim();
            return v || fallback;
        };
        return {
            ink: get("--ink", "#1d2538"),
            muted: get("--muted", "#657087"),
            line: get("--line", "#e5e8ef"),
            brand: get("--brand", "#5546de"),
            brandDark: get("--brand-dark", "#4436b8"),
            success: get("--success", "#147d61"),
            danger: get("--danger", "#b42318"),
            surface: get("--surface", "#ffffff"),
            dark: document.documentElement.dataset.theme === "dark"
        };
    }

    function loadLib() {
        if (window.ApexCharts) return Promise.resolve();
        if (loading) return loading;

        loading = new Promise(function (done, failed) {
            const tag = document.createElement("script");
            tag.src = LIB;
            tag.async = true;
            tag.onload = function () { done(); };
            tag.onerror = function () {
                loading = null;
                tag.remove();
                failed(new Error("apexcharts-unavailable"));
            };
            document.head.appendChild(tag);
        });
        return loading;
    }

    /**
     * Persian reads a timeline from its right edge, and the CSS layout already puts the first bar there,
     * so a series is reversed before handing it to a chart that always draws categories left to right.
     */
    function oriented(spec) {
        const labels = spec.labels || [];
        const series = spec.series || [];
        if (!spec.reverse) return { labels: labels, series: series };

        return {
            labels: labels.slice().reverse(),
            series: series.map(function (s) {
                return {
                    name: s.name,
                    values: (s.values || []).slice().reverse(),
                    texts: (s.texts || []).slice().reverse(),
                    tips: (s.tips || []).slice().reverse(),
                    colors: (s.colors || []).slice().reverse()
                };
            })
        };
    }

    function buildOptions(id, spec) {
        const p = palette();
        const view = oriented(spec);
        const series = view.series;
        const first = series[0] || { values: [], texts: [], colors: [] };
        const axis = spec.axis || {};
        const bars = spec.bars || {};
        const line = spec.line || {};
        const kind = spec.type || "bar";
        const round = kind === "donut" || kind === "pie";

        let colors;
        if (round || bars.distributed) {
            // Per-datum colours have to follow the reversed data so a bar keeps its own stage colour.
            const per = (first.colors || []).map(function (c) { return resolve(c, p.brand); });
            colors = per.length ? per : [p.brand];
        } else {
            // A series colour is not positional: read it from the untouched spec, not the reversed copy.
            colors = (spec.series || []).map(function (s) { return resolve(s.colors && s.colors[0], p.brand); });
        }

        /** A page that formats money hands over the string; a bare count falls back to the digit map. */
        const display = function (s, i, value, list) {
            const arr = (s && s[list]) || (s && s.texts) || [];
            return arr[i] || faNumber(value);
        };

        const opts = {
            chart: {
                id: id,
                type: kind,
                height: spec.height || 220,
                fontFamily: "'Vazirmatn', system-ui, sans-serif",
                foreColor: p.muted,
                background: "transparent",
                toolbar: { show: false },
                zoom: { enabled: false },
                animations: {
                    enabled: true,
                    speed: 460,
                    animateGradually: { enabled: true, delay: 50 },
                    dynamicAnimation: { enabled: true, speed: 240 }
                },
                dropShadow: round ? { enabled: false } : {
                    enabled: true,
                    top: 6,
                    left: 0,
                    blur: 9,
                    opacity: p.dark ? 0.5 : 0.12,
                    color: p.brand
                },
                accessibility: { enabled: true }
            },
            theme: { mode: p.dark ? "dark" : "light" },
            colors: colors,
            // A ring reads one flat array (a number per slice); an axis chart reads one object per series.
            series: round
                ? (first.values || []).map(Number)
                : series.map(function (s) {
                    return { name: s.name || "", data: (s.values || []).map(Number) };
                }),
            grid: {
                show: !round,
                borderColor: p.line,
                strokeDashArray: 3,
                xaxis: { lines: { show: false } },
                yaxis: { lines: { show: true } },
                padding: { top: 6, right: 2, bottom: 0, left: 2 }
            },
            dataLabels: { enabled: false },
            tooltip: {
                enabled: true,
                shared: !round && series.length > 1,
                followCursor: !round && series.length === 1,
                theme: "dark",
                marker: { show: true },
                y: {
                    formatter: function (val, o) {
                        const s = (o && series[o.seriesIndex]) || series[0] || {};
                        return display(s, o ? o.dataPointIndex : 0, val, "tips");
                    }
                }
            },
            legend: { show: false },
            noData: {
                text: "داده‌ای برای نمایش نیست",
                align: "center",
                verticalAlign: "middle",
                style: { color: p.muted, fontSize: "13px", fontFamily: "inherit" }
            }
        };

        if (spec.legend && spec.legend.show) {
            opts.legend = {
                show: true,
                position: "bottom",
                foreColor: p.muted,
                itemMargin: { horizontal: 10, vertical: 4 },
                markers: { width: 8, height: 8, radius: 4, offsetY: 1 },
                labels: { colors: p.muted }
            };
        }

        if (round) {
            opts.stroke = { show: true, width: 3, lineCap: "round", colors: [p.surface] };
            opts.plotOptions = {
                pie: {
                    expandOnClickData: false,
                    donut: {
                        size: (spec.donut && spec.donut.hole) || "66%",
                        labels: { show: false }
                    },
                    states: { hover: { filter: { type: "lighten", value: 0.05 } } }
                }
            };
            return opts;
        }

        opts.xaxis = {
            categories: view.labels,
            labels: {
                show: axis.x !== false,
                rotate: 0,
                rotateAlways: false,
                hideOverflowingLabels: true,
                offsetY: 6,
                style: { fontSize: "11px", fontFamily: "inherit", colors: p.muted }
            },
            axisBorder: { show: false },
            axisTicks: { show: false },
            tooltip: { enabled: false }
        };
        opts.yaxis = {
            show: axis.y !== false,
            tickAmount: axis.ticks || 4,
            labels: {
                show: axis.labels !== false,
                formatter: function (val) { return faNumber(val); }
            },
            axisBorder: { show: false }
        };

        if (kind === "bar") {
            opts.plotOptions = {
                bar: {
                    horizontal: !!bars.horizontal,
                    columnWidth: bars.width || "52%",
                    barHeight: bars.width || "56%",
                    borderRadius: bars.radius === undefined ? 7 : bars.radius,
                    borderRadiusWhenStacked: "last",
                    distributed: !!bars.distributed,
                    dataLabels: { enabled: !!spec.showValues, textAnchor: "middle" }
                }
            };
            opts.fill = bars.distributed
                ? { type: "solid" }
                : {
                    type: "gradient",
                    gradient: {
                        shade: p.dark ? "dark" : "light",
                        type: bars.horizontal ? "horizontal" : "vertical",
                        shadeIntensity: 0.14,
                        gradientToColors: [resolve("var(--brand-dark)", "#4436b8")],
                        inverseColors: false,
                        opacityFrom: 1,
                        opacityTo: 0.78,
                        stops: [0, 90]
                    }
                };
        } else {
            opts.stroke = { curve: line.curve || "smooth", width: line.width || 3, lineCap: "round" };
            opts.markers = {
                size: line.markers === false ? 0 : 4,
                strokeWidth: 2,
                strokeColors: p.surface,
                colors: [p.surface],
                hover: { size: 7, sizeOffset: 1 }
            };
            opts.fill = line.area
                ? {
                    type: "gradient",
                    gradient: {
                        shade: p.dark ? "dark" : "light",
                        type: "vertical",
                        shadeIntensity: 0.2,
                        inverseColors: false,
                        opacityFrom: p.dark ? 0.55 : 0.4,
                        opacityTo: 0.02,
                        stops: [0, 95]
                    }
                }
                : { type: "solid" };
        }

        if (spec.showValues) {
            opts.dataLabels = {
                enabled: true,
                offsetY: bars.horizontal ? 0 : -18,
                textAnchor: "middle",
                formatter: function (val, o) {
                    const s = (o && series[o.seriesIndex]) || series[0] || {};
                    return display(s, o ? o.dataPointIndex : 0, val, "texts");
                },
                style: {
                    fontSize: "11px",
                    fontWeight: 600,
                    fontFamily: "inherit",
                    colors: [p.ink]
                },
                background: { enabled: false }
            };
            if (kind === "bar") opts.plotOptions.bar.dataLabels.enabled = true;
        }

        return opts;
    }

    function fail(el) {
        if (!el) return;
        const note = document.createElement("p");
        note.className = "orbit-chart-fallback";
        note.textContent = "نمودار نمایش داده نشد. صفحه را دوباره باز کنید.";
        el.textContent = "";
        el.appendChild(note);
    }

    async function paint(id, spec) {
        const el = document.getElementById(id);
        if (!el) return false;

        try {
            await loadLib();
        } catch (e) {
            fail(el);
            return false;
        }

        const existing = charts.get(id);
        if (existing && existing.chart) {
            try {
                existing.chart.updateOptions(buildOptions(id, spec), true, true, false);
                existing.spec = spec;
                return true;
            } catch (e) {
                try { existing.chart.destroy(); } catch (dead) { /* already torn down */ }
                charts.delete(id);
            }
        }

        try {
            const chart = new window.ApexCharts(el, buildOptions(id, spec));
            await chart.render();
            charts.set(id, { id: id, el: el, spec: spec, chart: chart });
            return true;
        } catch (e) {
            fail(el);
            return false;
        }
    }

    /*
     * Every colour comes from a CSS custom property, so a theme flip leaves painted charts stale. They
     * are rebuilt from the spec they were given instead of sending the numbers back over the wire.
     */
    function repaint() {
        for (const entry of charts.values()) {
            try {
                entry.chart.updateOptions(buildOptions(entry.id, entry.spec), true, false, false);
            } catch (e) { /* the next render catches up */ }
        }
    }

    if (window.orbitTheme) window.orbitTheme.subscribe(repaint);

    window.orbitCharts = {
        render: function (id, spec) { return paint(id, typeof spec === "string" ? JSON.parse(spec) : spec); },
        update: function (id, spec) { return paint(id, typeof spec === "string" ? JSON.parse(spec) : spec); },
        dispose: function (id) {
            const entry = charts.get(id);
            if (!entry) return false;
            charts.delete(id);
            try { entry.chart.destroy(); } catch (e) { /* the node went with the page */ }
            return true;
        },
        refresh: repaint,
        count: function () { return charts.size; }
    };
})();
