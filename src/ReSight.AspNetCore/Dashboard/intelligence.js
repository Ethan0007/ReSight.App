"use strict";

// All panels and drill-downs use the same application, service and selected period.
function intelligencePanels(service) {
    const rail = tag("section", null, "signal-rail");
    rail.setAttribute("aria-label", "Service diagnostics");
    const traffic = tag("section", null, "signal-traffic");
    const count = new Intl.NumberFormat();
    const groups = [
        [2, "success", "2xx"], [3, "redirect", "3xx"], [4, "clientError", "4xx"],
        [5, "serverError", "5xx"], [1, "informational", "1xx"], [0, "other", "Other"]
    ];
    let previous;
    function section(parent, title, hint) {
        const box = tag("section", null, "signal-card"), head = tag("div", null, "signal-heading");
        head.append(tag("h3", title));
        if (hint) head.append(tag("small", hint));
        box.append(head);
        parent.append(box);
        return box;
    }
    function drill(key, title, filters, insightCount, period) {
        const b = btn("", () => selectMapItem({ signalKey: key, title, filters: { kind: "Request", service, ...filters }, insightCount, period }));
        b.dataset.signalKey = key;
        b.setAttribute("aria-label", title);
        return b;
    }
    function time(ms, span) {
        return new Intl.DateTimeFormat(undefined, span > 86400000 ? { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit" } :
            { hour: "2-digit", minute: "2-digit" }).format(ms);
    }
    function update(data) {
        if (previous === data) return;
        previous = data;
        const focus = document.activeElement?.dataset.signalKey;
        rail.replaceChildren();
        traffic.replaceChildren();
        const profile = section(rail, "Response profile", "HTTP");
        const ranking = section(rail, "Slowest endpoints", "P95");
        const findings = section(rail, "Failure analysis");
        const plot = section(traffic, "Request activity");
        if (!data?.summary || !data.summary.requests) {
            for (const box of [profile, ranking, findings, plot])
                box.append(data?.error ? tag("p", "Analysis unavailable. Refresh to retry.", "signal-note") : emptyState());
            return;
        }
        const s = data.summary;
        const profileBody = tag("div", null, "profile-body");
        const gauge = tag("div", null, "response-gauge");
        const rate = (s.requests - s.failures) / s.requests * 100;
        gauge.append(tag("strong", rate.toFixed(1) + "%"), tag("small", "Success"));
        gauge.title = count.format(s.requests - s.failures) + " of " + count.format(s.requests) + " requests succeeded";
        const legend = tag("div", null, "response-legend"), stops = [];
        let start = 0;
        for (const [status, field, label] of groups) {
            const value = s[field];
            if (!value && status < 2) continue;
            const end = start + 100 * value / s.requests;
            if (value) stops.push("var(--http-" + status + ") " + start + "% " + end + "%");
            start = end;
            const item = drill("http-" + status, label + " responses · " + service, { statusClass: status }, d => d?.summary?.[field]);
            item.disabled = !value;
            item.style.setProperty("--swatch", "var(--http-" + status + ")");
            item.append(tag("span", label), tag("strong", count.format(value)));
            legend.append(item);
        }
        gauge.style.setProperty("--segments", "conic-gradient(from -90deg," + stops.join(",") + ")");
        profileBody.append(gauge, legend);
        profile.append(profileBody);
        for (const route of data.routes) {
            const item = drill("route-" + route.operation, route.operation + " · " + service, { route: route.operation },
                d => d?.routes?.find(r => r.operation === route.operation)?.requests);
            item.className = "ranked-route";
            item.title = route.operation + " · " + count.format(route.requests) + " requests · 95th percentile " + duration(route.p95);
            item.style.setProperty("--bar-width", (data.routes[0].p95 ? 100 * route.p95 / data.routes[0].p95 : 0) + "%");
            item.append(tag("span", route.operation), tag("strong", duration(route.p95)), tag("small", count.format(route.requests) + (route.requests === 1 ? " request" : " requests")));
            ranking.append(item);
        }
        const top = data.topFailure[0];
        if (top) {
            const item = drill("failing-route", "Failures · " + top.operation, { route: top.operation, failed: true },
                d => d?.topFailure?.find(r => r.operation === top.operation)?.failures);
            item.className = "signal-finding";
            item.append(tag("strong", top.operation), tag("span", count.format(top.failures) + " of " + count.format(s.failures) + " request failures"), tag("i", "↗"));
            findings.append(item);
        } else findings.append(tag("p", "All recorded requests succeeded.", "signal-note"));
        const delta = s.previousRequests ? 100 * (s.failures / s.requests - s.previousFailures / s.previousRequests) : null;
        const note = tag("p", delta === null ? "No requests in the preceding interval." :
            "Failure rate " + (delta > 0 ? "+" : "") + delta.toFixed(1) + " pp vs. the preceding interval.", "signal-note");
        note.title = "Compared with the immediately preceding interval of the same elapsed duration.";
        findings.append(note);

        const legendKey = tag("div", null, "traffic-key");
        legendKey.append(tag("span", "Succeeded"), tag("span", "Failed"));
        plot.firstElementChild.append(legendKey);
        const bars = tag("div", null, "traffic-bars"), begin = Date.parse(data.from), end = Date.parse(data.end);
        const peak = Math.max(1, ...data.buckets.map(b => b.requests));
        const byBucket = new Map(data.buckets.map(b => [b.bucket, b]));
        for (let i = 0; i < 24; i++) {
            const b = byBucket.get(i), left = begin + i * data.bucketMs, right = Math.min(end, left + data.bucketMs);
            const title = time(left, end - begin) + " – " + time(Math.max(left, right), end - begin) +
                " · " + count.format(b?.requests ?? 0) + " requests · " + count.format(b?.failures ?? 0) + " failed";
            const item = drill("bucket-" + i, title, { from: new Date(left).toISOString(), to: new Date(Math.max(right, left)).toISOString() },
                () => null, range().from + "/" + range().to);
            item.disabled = !b?.requests;
            item.title = title;
            const bar = tag("span");
            bar.style.height = (b ? Math.max(4, 100 * b.requests / peak) : 0) + "%";
            bar.style.setProperty("--fail-part", (b ? b.failures / b.requests * 100 : 0) + "%");
            item.append(bar);
            bars.append(item);
        }
        const ticks = tag("div", null, "traffic-ticks");
        for (const instant of [begin, (begin + end) / 2, end]) ticks.append(tag("span", time(instant, end - begin)));
        plot.append(bars, ticks);
        if (focus) [...rail.querySelectorAll("button"), ...traffic.querySelectorAll("button")]
            .find(b => b.dataset.signalKey === focus && !b.disabled)?.focus({ preventScroll: true });
    }
    return { rail, traffic, update };
}

async function loadOrbRequest(links, service, dates, signal) {
    const key = JSON.stringify([info.mapPreferenceScope, service, dates.from, dates.to]);
    const incoming = links.filter(link => link.service === service && link.kind === "Request");
    const signature = JSON.stringify(incoming.map(link => [link.peer, link.calls, link.lastSeen]));
    const previous = displayedActivity?.key === key ? displayedActivity : null;
    if (previous?.signature === signature && !previous.error) return previous;
    if (!incoming.length) return { key, signature, row: null };
    try {
        // The events feed defaults to newest recorded ID, including late-arriving requests.
        const result = await api("events", { ...dates, service, kind: "Request", pageSize: 1 }, undefined, signal);
        return { key, signature, row: result.rows[0] ?? null };
    } catch (error) {
        if (signal?.aborted) throw error;
        return { key, signature, row: null, error: true };
    }
}
function newOrbRequest(previous, next) {
    if (!previous || !next?.row || previous.key !== next.key || previous.error || previous === next) return false;
    return next.row.traceId !== previous.row?.traceId || next.row.spanId !== previous.row?.spanId;
}
function requestOrb() {
    let current;
    const button = btn("", () => openTrace(current.row, button), "request-orb");
    button.setAttribute("aria-controls", "details");
    button.setAttribute("aria-haspopup", "dialog");
    const sphere = document.createElement("resight-orb");
    sphere.setAttribute("compact", "");
    sphere.setAttribute("aria-hidden", "true");
    const card = tag("span", null, "request-slip");
    const caption = tag("small", "Latest request"), operation = tag("strong"), details = tag("span", null, "slip-meta");
    card.append(caption, operation, details);
    button.append(sphere, card);
    function update(activity) {
        if (current === activity) return;
        current = activity;
        const row = activity?.row;
        button.disabled = !row;
        sphere.toggleAttribute("failed", Boolean(row?.failed));
        operation.textContent = row?.operation ?? (activity?.error ? "Request unavailable" : "No requests");
        details.replaceChildren();
        if (row) {
            const status = tag("span", row.status ?? (row.failed ? "Failed" : "OK"));
            status.className = row.failed ? "slip-error" : "slip-ok";
            details.append(status, document.createTextNode(" · " + duration(row.durationMs)));
        }
        const label = row ? "Open latest request: " + row.operation + " · " + details.textContent : operation.textContent;
        button.setAttribute("aria-label", label);
        button.title = row ? label + " · " + new Date(row.at).toLocaleString() : label;
    }
    return { button, update };
}
function pulseRequestOrb(panel) {
    if (reducedMotion.matches) return;
    const button = panel.querySelector(".request-orb");
    if (!button || !button.getClientRects().length) return;
    button.classList.remove("received");
    void button.offsetWidth;
    button.classList.add("received");
}

let idleVisit = "", idleDismissed = false, lastMapInteraction = 0;
// The standby instrument is generated locally. Its particles are decorative geometry.
function orbGeometry() {
    let seed = 104729;
    const random = () => ((seed = Math.imul(1664525, seed) + 1013904223 >>> 0) / 4294967296);
    const paths = [], stars = [];
    function point(lat, lon, radius) {
        return [radius * Math.cos(lat) * Math.cos(lon), radius * Math.sin(lat), radius * Math.cos(lat) * Math.sin(lon)];
    }
    for (let i = 0; i < 650; i++) {
        const lat = Math.asin(random() * 2 - 1), lon = random() * 2 * Math.PI;
        const radius = i < 82 ? .24 + random() * .11 : i < 210 ? .59 + random() * .11 : .84 + random() * .15;
        const points = [], span = .05 + random() * (i % 9 ? .32 : 1.15), jump = (random() - .5) * .16;
        for (let j = 0; j <= 8; j++) {
            const t = j / 8;
            points.push(point(lat + (j >= 5 ? jump : 0), lon + span * t, radius));
        }
        paths.push({ points, weight: .4 + random() * 1.15, light: random() });
    }
    for (let i = 0; i < 16; i++) {
        const tilt = random() * Math.PI, spin = random() * Math.PI, radius = .43 + random() * .63;
        const arc = random() * 4 + 1, offset = random() * 6, points = [];
        for (let j = 0; j <= 68; j++) {
            const a = offset + arc * j / 68, x = radius * Math.cos(a), y = radius * Math.sin(a) * Math.cos(tilt);
            points.push([x * Math.cos(spin) - y * Math.sin(spin), x * Math.sin(spin) + y * Math.cos(spin), radius * Math.sin(a) * Math.sin(tilt)]);
        }
        paths.push({ points, weight: 1.1, light: .85 });
    }
    for (let i = 0; i < 720; i++) {
        stars.push({ point: point(Math.asin(2 * random() - 1), 6.283 * random(), .88 + .11 * random()), size: .4 + random() * 1.4 });
    }
    return { paths, stars };
}
let standbyMesh, compactMesh;
const orbGlowStops = [0, .032, .12, .29, .62, .86, 1];
const amberOrb = {
    glow: ["#fff3b6","#ffd376","#eb860e9c","#be630b42","#d786151c","#c47b142a","#64370000"],
    line: "#e79024", highlight: "#ffcf77", star: "#ffd794"
};
const redOrb = {
    glow: ["#ffe4df","#ffb2a8","#dc615b9c","#ad434242","#c651501c","#b748482a","#58282800"],
    line: "#d96a65", highlight: "#f4a29a", star: "#f8b9b0"
};
customElements.define("resight-orb", class extends HTMLElement {
    static get observedAttributes() { return ["failed"]; }
    attributeChangedCallback() { this.redraw?.(); }
    connectedCallback() {
        const canvas = document.createElement("canvas");
        this.replaceChildren(canvas);
        const ctx = canvas.getContext("2d");
        if (!ctx) return;
        standbyMesh ??= orbGeometry();
        const compact = this.hasAttribute("compact");
        if (compact) compactMesh ??= {
            paths: standbyMesh.paths.filter((path, index) => index % 4 === 0 || path.points.length > 9),
            stars: standbyMesh.stars.filter((star, index) => index % 5 === 0)
        };
        const mesh = compact ? compactMesh : standbyMesh;
        let frame = 0, last = 0, angle = .82;
        const motion = matchMedia("(prefers-reduced-motion: reduce)");
        const sphere = this;
        function draw() {
            const size = Math.min(900, Math.round(canvas.clientWidth * Math.min(devicePixelRatio, 2)));
            if (!size) return;
            if (canvas.width !== size || canvas.height !== size) canvas.width = canvas.height = size;
            ctx.setTransform(size / 480, 0, 0, size / 480, 0, 0);
            ctx.clearRect(0, 0, 480, 480);
            const c = Math.cos(angle), s = Math.sin(angle), tilt = -.24;
            function project([x,y,z]) {
                const nx = x*c+z*s, nz = z*c-x*s, ny = y*Math.cos(tilt)-nz*Math.sin(tilt);
                const depth = nz*Math.cos(tilt)+y*Math.sin(tilt), k = 183 / (1 - depth * .13);
                return [240 + k * (nx*.957 - ny*.29), 240 + k * (ny*.957 + nx*.29), depth];
            }
            const glow = ctx.createRadialGradient(242,236,1,240,240,211);
            const palette = sphere.hasAttribute("failed") ? redOrb : amberOrb;
            orbGlowStops.forEach((at, index) => glow.addColorStop(at, palette.glow[index]));
            ctx.fillStyle = glow;
            ctx.fillRect(0,0,480,480);
            ctx.globalCompositeOperation = "lighter";
            for (const path of mesh.paths) {
                const first = project(path.points[0]), bright = (first[2]+1)/2;
                ctx.globalAlpha = .12 + .56 * bright * (.35 + path.light);
                ctx.strokeStyle = path.light > .74 ? palette.highlight : palette.line;
                ctx.lineWidth = path.weight * (.68 + .55*bright) * (compact ? 2.8 : 1);
                ctx.beginPath();
                ctx.moveTo(first[0],first[1]);
                for (let i=1;i<path.points.length;i++) { const p=project(path.points[i]); ctx.lineTo(p[0],p[1]); }
                ctx.stroke();
            }
            ctx.fillStyle = palette.star;
            for (const star of mesh.stars) {
                const [x,y,z] = project(star.point);
                ctx.globalAlpha = .15 + .62 * ((z+1)/2);
                const side = star.size * (compact ? 2 : 1);
                ctx.fillRect(x,y,side,side);
            }
            ctx.globalAlpha = 1;
            ctx.globalCompositeOperation = "source-over";
        }
        function tick(now) {
            if (now-last >= 45) { angle += last ? Math.min(now-last, 100) * .00019 : 0; draw(); last = now; }
            frame = requestAnimationFrame(tick);
        }
        function play() {
            cancelAnimationFrame(frame); last = 0;
            if (document.hidden || !canvas.clientWidth) return;
            draw();
            if (!motion.matches) frame = requestAnimationFrame(tick);
        }
        const resize = new ResizeObserver(play);
        resize.observe(canvas);
        this.redraw = draw;
        document.addEventListener("visibilitychange", play);
        motion.addEventListener("change", play);
        this.stop = () => { cancelAnimationFrame(frame); resize.disconnect(); document.removeEventListener("visibilitychange", play); motion.removeEventListener("change", play); };
        play();
    }
    disconnectedCallback() { this.stop?.(); this.redraw = null; }
});

function syncStandby(panel, links, dates) {
    const key = JSON.stringify([focusedService, dates.from, dates.to]);
    if (idleVisit !== key) { idleVisit = key; idleDismissed = false; lastMapInteraction = 0; }
    const incoming = links.filter(e => e.service === focusedService && e.kind === "Request");
    const last = incoming.reduce((latest, e) => Math.max(latest, Date.parse(e.lastSeen) || 0), 0);
    const now = Date.now();
    const quiet = !incoming.length || (liveEnabled() && Date.parse(dates.from) <= now && now < Date.parse(dates.to) &&
        last > 0 && now - last >= 60000);
    if (!quiet) idleDismissed = false;
    const visible = quiet && !idleDismissed && !mapSelection && !document.querySelector("dialog[open]") && now - lastMapInteraction >= 60000;
    let overlay = panel.querySelector(".standby");
    const canvas = panel.querySelector(".mapcanvas");
    canvas.inert = Boolean(visible);
    panel.classList.toggle("is-idle", Boolean(visible));
    if (!visible) { overlay?.remove(); return; }
    if (overlay) return;
    overlay = tag("div", null, "standby");
    const button = tag("button", null, "orb-button");
    button.type = "button";
    button.setAttribute("aria-label", "Open Intelligent View");
    const orb = document.createElement("resight-orb");
    orb.setAttribute("aria-hidden", "true");
    button.append(orb, tag("strong", "Telemetry standby"), tag("span", "Open Intelligent View  ↗"));
    overlay.append(button, tag("small", incoming.length ? "No incoming requests in the last 60 seconds." : "No incoming requests in this period."));
    button.onclick = () => {
        idleDismissed = true;
        syncStandby(panel, links, dates);
        const heading = panel.querySelector("h2");
        heading.tabIndex = -1;
        heading.focus({ preventScroll: true });
    };
    panel.insertBefore(overlay, canvas);
}
