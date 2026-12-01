"use strict";
const base = document.querySelector('meta[name=resight-path]').content;
const el = id => document.getElementById(id);
const navButtons = document.querySelectorAll("#sidebar-nav [data-view]");
let current = navButtons[0].dataset.view, info, mapSelection = null, renderId = 0, searchTimer;
let inspectorOrder = "newest";
let displayedMapLinks = null;
let displayedInsights = null, compactIntelligencePage = "map";
let displayedActivity = null;
const mapShapes = new WeakMap();
const mapUpdates = new WeakMap();
const mapCameras = new Map();
const finishMapMotion = new WeakMap();
const unsavedPositions = new Map();
let mapStoragePrefix = "";
let intelligent = false, focusedService = null;
const reducedMotion = matchMedia("(prefers-reduced-motion: reduce)");
function tag(name, text, cls) { const n = document.createElement(name); if (text != null)
    n.textContent = text; if (cls)
    n.className = cls; return n; }
function btn(text, fn, cls) { const b = tag("button", text, cls); b.type = "button"; b.onclick = () => guard(fn); return b; }
function msg(text) { el("message").textContent = text; el("message").hidden = !text; }
async function guard(f) { try {
    await f();
}
catch (e) {
    msg(e.message || String(e));
} }
function isoDate(d) { return [d.getFullYear(), String(d.getMonth() + 1).padStart(2, "0"), String(d.getDate()).padStart(2, "0")].join("-"); }
const today = isoDate(new Date());
el("from").value = today;
el("through").value = today;
function range() {
    const custom = el("period").value === "custom", end = custom ? new Date(el("through").value + "T00:00") : new Date();
    const start = custom ? new Date(el("from").value + "T00:00") : new Date(end);
    if (!custom)
        start.setDate(start.getDate() - Number(el("period").value) + 1);
    start.setHours(0, 0, 0, 0);
    end.setHours(0, 0, 0, 0);
    end.setDate(end.getDate() + 1);
    if (!Number.isFinite(+start) || !Number.isFinite(+end) || end <= start)
        throw Error("Choose a valid date range.");
    return { from: start.toISOString(), to: end.toISOString() };
}
async function api(name, params = {}, body, signal) {
    const res = await fetch(base + "/api/" + name + "?" + new URLSearchParams(params), { credentials: "same-origin", method: body === undefined ? "GET" : "POST",
        headers: body === undefined ? {} : { "Content-Type": "application/json", "RequestVerificationToken": info.csrf }, body: body === undefined ? undefined : JSON.stringify(body), signal });
    if (!res.ok) {
        const data = await res.json().catch(() => null);
        throw Error(data?.error || "Request failed (" + res.status + ").");
    }
    const s = await res.text();
    return s ? JSON.parse(s) : null;
}
function panel(title, action) { const n = tag("section", null, "panel"), bar = tag("div", null, "bar"); bar.append(tag("h2", title)); if (action)
    bar.append(action); n.append(bar); return n; }
const noResults = "No results found.";
function emptyState() { return tag("p", noResults, "empty muted"); }
function table(headers, rows) {
    if (!rows.length)
        return emptyState();
    const wrap = tag("div", null, "scroll"), t = tag("table"), h = tag("thead"), r = tag("tr"), b = tag("tbody");
    for (const title of headers)
        r.append(tag("th", title));
    h.append(r);
    t.append(h, b);
    for (const cells of rows) {
        const row = tag("tr");
        for (const value of cells) {
            const td = tag("td");
            if (value instanceof Node)
                td.append(value);
            else
                td.textContent = value ?? "—";
            row.append(td);
        }
        b.append(row);
    }
    wrap.append(t);
    return wrap;
}
const duration = ms => ms == null ? "—" : ms >= 1000 ? (ms / 1000).toFixed(2) + " s" : Math.round(ms * 10) / 10 + " ms";
const badge = (v, failed) => tag("span", v, "badge" + (failed ? " bad" : ""));
function gotoView(name) { current = name; mapSelection = null; idleVisit = ""; el("search").value = ""; return refresh(); }
for (const event of ["pointerdown", "keydown", "wheel"]) {
    el("workspace").addEventListener(event, () => { lastMapInteraction = Date.now(); }, { passive: true });
}
for (const button of navButtons) {
    button.addEventListener("click", () => guard(() => gotoView(button.dataset.view)));
}

const sidebarToggle = el("sidebar-toggle");
// Keep saved layouts and sidebar preferences when the default dashboard route is renamed.
const preferenceBase = base.replace(/\/ReSight\.html$/i, "/DotSight.html");
const sidebarStorageKey = "dotsight.sidebar:" + preferenceBase;
let sidebarPreference = null;
try {
    sidebarPreference = localStorage.getItem(sidebarStorageKey);
} catch { /* Storage can be disabled by the browser. */ }

function applySidebarPreference() {
    const collapsed = sidebarPreference !== "expanded";
    document.body.classList.toggle("sidebar-collapsed", collapsed);
    sidebarToggle.setAttribute("aria-expanded", String(!collapsed));
    sidebarToggle.title = collapsed ? "Expand sidebar" : "Collapse sidebar";
    sidebarToggle.setAttribute("aria-label", sidebarToggle.title);
    for (const button of navButtons) {
        if (collapsed) button.title = button.dataset.view;
        else button.removeAttribute("title");
    }
}

sidebarToggle.addEventListener("click", () => {
    sidebarPreference = document.body.classList.contains("sidebar-collapsed") ? "expanded" : "collapsed";
    applySidebarPreference();
    try {
        localStorage.setItem(sidebarStorageKey, sidebarPreference);
    } catch { /* Keep the preference for the current page. */ }
});
applySidebarPreference();
const livePreferences = new Map();
let liveTimer, liveRequest, rendering = 0, livePanel, lastUpdated, lastMapRange, liveFailed = false;
let inspectorTotal = 0;
const linkKey = link => JSON.stringify([link.kind, link.service, link.peer]);
function liveEnabled() {
    const period = el("period").value;
    return livePreferences.get(period) ?? (period === "1");
}
function updateLiveControl() {
    el("map-live").hidden = current !== "Application map";
    const toggle = el("live-toggle"), status = el("live-updated");
    toggle.setAttribute("aria-checked", String(liveEnabled()));
    toggle.title = liveEnabled() ? "Pause live updates" : "Turn on live updates";
    const time = lastUpdated ? "Updated " + lastUpdated.toLocaleTimeString() : "";
    status.textContent = [liveFailed && liveEnabled() ? "Retrying" : "", time].filter(Boolean).join(" · ");
    status.classList.toggle("stale", liveFailed);
}
function cancelLive() {
    clearTimeout(liveTimer);
    liveRequest?.abort();
    liveRequest = null;
}
function scheduleLive(delay = 5000) {
    clearTimeout(liveTimer);
    if (!rendering && !liveRequest && !document.hidden && current === "Application map" && liveEnabled())
        liveTimer = setTimeout(pollMap, delay);
}
function selectedTotal(links) {
    if (!mapSelection) return 0;
    if (mapSelection.insightCount) return mapSelection.insightCount(displayedInsights);
    const f = mapSelection.filters;
    return links.reduce((total, link) => total + (link.kind === f.kind && (!f.service || link.service === f.service) &&
        (!f.peer || link.peer === f.peer) ? (f.failed ? link.failures : link.calls) : 0), 0);
}
function mapService(services) {
    if (services.includes(focusedService)) return focusedService;
    return !services.length || services.includes(info.service) ? info.service : services[0];
}
async function loadInsights(service, dates, reuse, signal) {
    const key = JSON.stringify([service, dates.from, dates.to]);
    if (reuse && displayedInsights?.key === key && Date.now() - displayedInsights.loaded < 15000) return displayedInsights;
    try {
        const result = await api("map-insights", { ...dates, service }, undefined, signal);
        return { ...result, key, loaded: Date.now() };
    } catch (error) {
        if (signal?.aborted) throw error;
        return { service, error: error.message, key };
    }
}
async function loadMapDetails(links, dates, reuse, signal) {
    if (!intelligent) return [null, null];
    const service = mapService([...new Set(links.map(e => e.service))].sort());
    return Promise.all([
        links.length ? loadInsights(service, dates, reuse, signal) : null,
        loadOrbRequest(links, service, dates, signal)
    ]);
}
function mapUpdated(dates) {
    lastMapRange = dates.from + "/" + dates.to;
    lastUpdated = new Date();
    liveFailed = false;
    updateLiveControl();
}
async function pollMap() {
    if (!livePanel) { await guard(refresh); return; }
    const request = new AbortController();
    liveRequest = request;
    try {
        const dates = range(), links = await api("map", dates, undefined, request.signal);
        if (request.signal.aborted) return;
        const [insights, activity] = await loadMapDetails(links, dates, true, request.signal);
        if (request.signal.aborted) return;
        const arrived = newOrbRequest(displayedActivity, activity);
        const canvas = livePanel.lastElementChild;
        if (canvas.querySelector(".node:active, .dragging") || finishMapMotion.has(canvas)) return;
        displayedActivity = activity;
        displayedInsights = insights;
        const periodChanged = lastMapRange !== dates.from + "/" + dates.to;
        const oldFailures = new Map(displayedMapLinks.map(link => [linkKey(link), link.failures]));
        const changed = new Set(links.filter(link => !periodChanged && link.failures > (oldFailures.get(linkKey(link)) ?? 0)).map(linkKey));
        if (!mapUpdates.get(canvas)?.(links, changed) && (links.length || displayedMapLinks.length)) {
            const orbFocused = document.activeElement?.closest(".request-orb");
            const focused = document.activeElement?.closest("[data-map-key]")?.dataset.mapKey;
            const next = graph(links, livePanel, changed);
            canvas.replaceWith(next);
            if (orbFocused) next.querySelector(".request-orb")?.focus({ preventScroll: true });
            if (focused) [...next.querySelectorAll("[data-map-key]")].find(n => n.dataset.mapKey === focused)?.focus({ preventScroll: true });
        }
        displayedMapLinks = links;
        if (intelligent) syncStandby(livePanel, links, dates);
        if (arrived) pulseRequestOrb(livePanel);
        const latest = el("inspect-latest");
        if (latest && (periodChanged || selectedTotal(links) !== inspectorTotal)) latest.hidden = false;
        mapUpdated(dates);
    } catch (error) {
        if (!request.signal.aborted) { liveFailed = true; updateLiveControl(); }
    } finally {
        if (liveRequest === request) { liveRequest = null; scheduleLive(); }
    }
}
el("live-toggle").onclick = () => {
    livePreferences.set(el("period").value, !liveEnabled());
    cancelLive();
    updateLiveControl();
    scheduleLive(0);
};
document.addEventListener("visibilitychange", () => {
    cancelLive();
    scheduleLive(0);
});
async function refresh(revealSelection = false) {
    const rev = ++renderId;
    cancelLive();
    livePanel = null;
    rendering = rev;
    updateLiveControl();
    try {
        await renderView(rev, revealSelection);
    } catch (error) {
        if (renderId !== rev) return;
        liveFailed = true;
        updateLiveControl();
        throw error;
    } finally {
        if (rendering === rev) { rendering = 0; scheduleLive(); }
    }
}
async function renderView(rev, revealSelection) {
    msg("");
    if (el("details").open) el("details").close();
    if (el("row-dialog").open) el("row-dialog").close();
    el("title").textContent = current;
    el("toolbar").hidden = current === "Tests";
    document.title = current + " · ReSight";
    for (const button of navButtons)
        button.setAttribute("aria-current", button.dataset.view === current ? "page" : "false");
    el("map-mode").hidden = current !== "Application map";
    el("reset-positions").hidden = true;
    el("find").hidden = !["All requests", "Failures", "Logs"].includes(current);
    el("dates").hidden = el("period").value !== "custom";
    const newInfo = await api("info");
    if (rev !== renderId) return;
    info = newInfo;
    const prefix = "dotsight.map.v1:" + preferenceBase + ":" + info.mapPreferenceScope + ":";
    if (mapStoragePrefix !== prefix) {
        mapStoragePrefix = prefix;
        let direction;
        try { direction = localStorage.getItem(prefix + "direction"); } catch { /* Browser storage may be disabled. */ }
        direction ??= matchMedia("(max-width: 600px)").matches ? "down" : "across";
        el("lay").querySelector(direction === "down" ? '[value="down"]' : '[value="across"]').checked = true;
        intelligent = false;
        focusedService = null;
        try { intelligent = localStorage.getItem(prefix + "mode") === "intelligent"; } catch { /* Use Normal initially. */ }
        el("map-mode").querySelector(intelligent ? '[value="intelligent"]' : '[value="normal"]').checked = true;
    }
    el("lay").hidden = current !== "Application map" || intelligent;
    el("context").textContent = info.application + " / " + info.environment;
    const w = document.createDocumentFragment();
    const dates = current === "Tests" ? null : range();
    let selectionPanel, mapPanel, mapFrame, mapLinks = null, insights = null, activity = null;
    if (current === "Application map" || current === "Integrations") {
        const links = await api("map", dates);
        if (current === "Application map") {
            if (mapSelection?.period && mapSelection.period !== dates.from + "/" + dates.to) mapSelection = null;
            [insights, activity] = await loadMapDetails(links, dates, false);
            if (rev !== renderId) return;
            mapPanel = panel(intelligent ? "Service intelligence" : "Observed connections");
            mapPanel.classList.toggle("intelligent-panel", intelligent);
            if (intelligent) mapPanel.firstElementChild.append(tag("small", "Local telemetry analysis", "analysis-source"));
            mapPanel.setAttribute("aria-live", "off");
            mapLinks = links;
            mapFrame = tag("div", null, "map-frame");
            mapFrame.append(mapPanel);
            w.append(mapFrame);
        }
        else {
            const p = panel("Outgoing calls");
            p.append(table(["Integration", "Service", "Type", "Calls", "Failed", "Avg. duration", "Actions"], links.filter(x => x.kind !== "Request").map(x => [
                x.peer, x.service, x.kind, x.calls, x.failures, duration(x.durationMs), eventListAction(edgeSelection(x))
            ])));
            w.append(p);
        }
        if (mapFrame && mapSelection) {
            selectionPanel = await events(mapSelection.filters, mapSelection.title, true);
            mapFrame.append(selectionPanel);
        }
    }
    else if (current === "Endpoints") {
        const routes = await api("endpoints", dates), p = panel("Registered routes");
        p.append(table(["Endpoint", "Service", "Requests", "Failed", "Avg. duration", "Actions"], routes.map(x => [
            x.operation, x.service, x.calls, x.failures, duration(x.durationMs),
            eventListAction({ title: x.operation + " · " + x.service, filters: { kind: "Request", route: x.operation, service: x.service } })
        ])));
        w.append(p);
    }
    else if (current === "Tests") {
        w.append(await tests());
    }
    else if (current === "Alerts") {
        w.append(await alerts());
    }
    else
        w.append(await events({ kind: current === "Logs" ? "Log" : "Request", failed: current === "Failures" }, current));
    if (rev === renderId) {
        const workspace = el("workspace");
        if (mapFrame) {
            const mode = intelligent ? "intelligent" : "normal";
            mapFrame.classList.toggle("mode-enter", Boolean(workspace.dataset.mode && workspace.dataset.mode !== mode));
            workspace.dataset.mode = mode;
        }
        workspace.classList.toggle("view-enter", Boolean(workspace.dataset.view && workspace.dataset.view !== current));
        workspace.dataset.view = current;
        displayedMapLinks = mapLinks;
        displayedInsights = insights;
        const arrived = newOrbRequest(displayedActivity, activity);
        displayedActivity = activity;
        const focusedKey = document.activeElement?.closest("[data-map-key]:focus-visible")?.dataset.mapKey;
        mapResize.disconnect();
        workspace.replaceChildren(w);
        if (mapPanel) {
            mapPanel.append(graph(mapLinks, mapPanel));
            if (intelligent) syncStandby(mapPanel, mapLinks, dates);
            if (arrived) pulseRequestOrb(mapPanel);
            mapResize.observe(mapPanel);
            livePanel = mapPanel;
            inspectorTotal = selectedTotal(mapLinks);
            mapUpdated(dates);
        }
        if (focusedKey) {
            const replacement = [...el("workspace").querySelectorAll("[data-map-key]")].find(node => node.dataset.mapKey === focusedKey);
            replacement?.focus({ preventScroll: true });
        }
        if (revealSelection && selectionPanel) selectionPanel.querySelector("h2").focus({ preventScroll: true });
        if (info.dropped)
            msg(info.dropped + " observations dropped because the capture buffer filled.");
    }
}
function edgeSelection({ kind, service, peer }) {
    return { filters: { kind, service, peer }, title: kind === "Request" ? peer + " → " + service : service + " → " + peer };
}
function selectMapItem(selection) {
    mapSelection = selection;
    return refresh(true);
}
function closeMapInspector() {
    const inspector = el("map-inspector");
    if (!inspector) return;
    const selected = mapSelection?.signalKey ?
        [...el("workspace").querySelectorAll("[data-signal-key]")].find(n => n.dataset.signalKey === mapSelection.signalKey) :
        el("workspace").querySelector('[data-map-key][aria-current="true"]');
    mapSelection = null;
    ++renderId;
    inspector.remove();
    selected?.setAttribute("aria-current", "false");
    selected?.focus({ preventScroll: true });
}
document.addEventListener("keydown", event => {
    if (event.key === "Escape" && !document.querySelector("dialog[open]") && el("map-inspector")) {
        event.preventDefault();
        closeMapInspector();
    }
});
function inspectorEvents(rows) {
    if (!rows.length) return emptyState();
    const list = tag("ul", null, "inspector-events");
    for (const row of rows) {
        const item = tag("li"), summary = tag("div", null, "inspector-operation");
        summary.append(tag("strong", row.operation), badge(row.status ?? row.level ?? (row.failed ? "Failed" : "OK"), row.failed));
        const meta = tag("small", null, "inspector-meta");
        const time = tag("time", new Date(row.at).toLocaleString());
        time.dateTime = row.at;
        meta.append(tag("span", row.peer || row.service), tag("span", duration(row.durationMs)), time);
        item.append(summary, meta, traceAction(row));
        list.append(item);
    }
    return list;
}
async function events(filters, title, inInspector = false) {
    const close = inInspector ? btn("×", closeMapInspector, "inspector-close") : null;
    const p = title ? panel(title, close) : tag("div"), holder = tag("div"), footer = tag("div", null, "foot");
    const query = { ...range(), ...filters, search: el("search").value };
    let accumulated = [], order = inInspector ? inspectorOrder : null, revision = 0;
    if (inInspector) {
        p.id = "map-inspector";
        p.setAttribute("aria-labelledby", "inspector-heading");
        const heading = p.querySelector("h2");
        heading.id = "inspector-heading";
        heading.tabIndex = -1;
        close.title = "Close request panel";
        close.setAttribute("aria-label", close.title);
        holder.className = "inspector-content";
        const sort = el("date-sort").content.firstElementChild.cloneNode(true);
        sort.querySelector('input[value="' + order + '"]').checked = true;
        sort.onchange = event => guard(async () => {
            const chosen = event.target.value;
            try {
                await page(null, chosen);
            } catch (error) {
                sort.querySelector('input[value="' + order + '"]').checked = true;
                throw error;
            }
        });
        p.append(sort);
        const latest = btn("Show latest", () => { inspectorOrder = "newest"; return selectMapItem(mapSelection); }, "inspector-latest");
        latest.id = "inspect-latest";
        latest.hidden = true;
        p.append(latest);
    }
    p.append(holder, footer);
    async function page(cursor, chosen = order) {
        const version = ++revision, more = footer.querySelector("button");
        if (more) more.disabled = true;
        let result;
        try {
            result = await api("events", { ...query, ...(chosen ? { order: chosen } : {}), ...cursor });
        } catch (error) {
            if (version !== revision) return;
            if (more) more.disabled = false;
            throw error;
        }
        if (version !== revision) return;
        if (inInspector && p.isConnected) inspectorOrder = chosen;
        order = chosen;
        accumulated = cursor ? accumulated.concat(result.rows) : result.rows;
        holder.replaceChildren(inInspector ? inspectorEvents(accumulated) : table(["Operation", "Peer", "Result", "Time", "Duration", "Actions"], accumulated.map(x => [
            x.operation, x.peer || x.service, badge(x.status ?? x.level ?? (x.failed ? "Failed" : "OK"), x.failed), new Date(x.at).toLocaleString(), duration(x.durationMs), traceAction(x)
        ])));
        if (!cursor) holder.scrollTop = 0;
        const next = chosen ? result.next : { before: result.next };
        footer.hidden = accumulated.length === 0;
        footer.replaceChildren(result.next ? btn("Load more", () => page(next)) : tag("span", accumulated.length + " recorded events"));
    }
    await page();
    return p;
}
function dialogAction(label, dialogId, open) {
    const button = el("trace-action").content.firstElementChild.cloneNode(true);
    button.title = label;
    button.setAttribute("aria-label", label);
    button.setAttribute("aria-controls", dialogId);
    button.onclick = () => guard(() => open(button));
    return button;
}
function traceAction(row) {
    return dialogAction("View trace details for " + row.operation, "details", button => openTrace(row, button));
}
function eventListAction({ title, filters }) {
    const label = filters.kind === "Request" ? "Requests for " : "Calls from ";
    return rowAction(label + title, () => events(filters, null));
}
function rowAction(title, render) {
    return dialogAction("View " + title, "row-dialog", button => openRowDialog(title, render, button));
}
let rowRevision = 0;
async function openRowDialog(title, render, trigger) {
    const version = ++rowRevision, dialog = el("row-dialog"), content = el("row-content");
    el("row-title").textContent = title;
    const status = tag("p", "Loading…", "foot");
    status.setAttribute("role", "status");
    content.replaceChildren(status);
    trigger.focus({ preventScroll: true });
    dialog.showModal();
    content.scrollTop = 0;
    try {
        const body = await render();
        if (dialog.open && version === rowRevision) content.replaceChildren(body);
    } catch (error) {
        if (dialog.open && version === rowRevision) status.textContent = error.message;
    }
}
let traceRevision = 0;
function requestOutcome(row) {
    if (row.exception) {
        const section = tag("section", null, "trace-exception");
        section.append(tag("h3", "Backend exception"), tag("code", row.exception.type), tag("p", row.exception.message));
        return section;
    }
    if (row.kind === "Request" && row.status >= 400)
        return tag("p", "Service returned HTTP " + row.status + ".", "trace-response");
    return null;
}
async function openTrace(row, trigger) {
    const revision = ++traceRevision, dialog = el("details"), content = el("trace-content");
    const summary = detailFields([["Peer", row.peer || row.service], ["Result", row.status ?? row.level ?? (row.failed ? "Failed" : "OK")],
        ["Time", new Date(row.at).toLocaleString()], ["Duration", duration(row.durationMs)], ["Trace ID", row.traceId]]);
    const timeline = tag("div");
    const loading = tag("p", "Loading trace…", "foot");
    loading.setAttribute("role", "status");
    timeline.append(loading);
    content.replaceChildren(tag("h3", row.operation, "trace-operation"), summary);
    const outcome = requestOutcome(row);
    if (outcome) content.append(outcome);
    content.append(timeline);
    trigger.focus({ preventScroll: true });
    dialog.showModal();
    content.scrollTop = 0;
    let rows;
    try {
        rows = await api("trace/" + encodeURIComponent(row.traceId));
    } catch (error) {
        if (revision === traceRevision && dialog.open) {
            loading.textContent = error.message || "Could not load this trace.";
        }
        return;
    }
    if (revision !== traceRevision || !dialog.open) return;
    if (!rows.length) {
        loading.replaceWith(emptyState());
        return;
    }
    timeline.replaceChildren();
    const start = Math.min(...rows.map(x => +new Date(x.at))), total = Math.max(1, ...rows.map(x => +new Date(x.at) - start + x.durationMs));
    for (const x of rows) {
        const item = tag("div", null, "trace-row"), line = tag("div", null, "inline");
        line.append(tag("strong", x.operation), badge(x.status ?? x.level ?? x.kind, x.failed), tag("small", x.service + (x.peer ? " · " + x.peer : "") + " · " + duration(x.durationMs)));
        item.append(line);
        if (x.exception && x.id !== row.id) item.append(requestOutcome(x));
        if (x.details)
            item.append(tag("pre", x.details));
        const bar = tag("div", null, "tracebar" + (x.failed ? " redbar" : ""));
        bar.setAttribute("aria-hidden", "true");
        bar.style.marginLeft = (100 * (+new Date(x.at) - start) / total) + "%";
        bar.style.width = (100 * x.durationMs / total) + "%";
        item.append(bar);
        timeline.append(item);
    }
}
const mapGlyphs = {
    browser: "M3 4h18v15H3z M3 8h18 M6 6h1m2 0h1",
    client: "M3 4h18v16H3z M6 9l3 3-3 3m6 0h5",
    upstream: "M9 2h6v5H9z M2 16h6v5H2z M16 16h6v5h-6z M12 7v5M5 16v-4h14v4",
    server: "M3 3h18v7H3z M3 14h18v7H3z M6 6.5h1m3 0h4 M6 17.5h1m3 0h4",
    database: "M4 6a8 3.5 0 1 0 16 0a8 3.5 0 1 0-16 0 M4 6v12c0 4.7 16 4.7 16 0V6 M4 12c0 4.7 16 4.7 16 0",
    shipping: "M2 5h12v12H8m-4 0H2V5 M14 9h4l4 5v3h-3m-5 0h1 M4 18a2 2 0 1 0 4 0a2 2 0 1 0-4 0 M15 18a2 2 0 1 0 4 0a2 2 0 1 0-4 0",
    email: "M2 5h20v14H2z M2 6l10 7L22 6",
    payment: "M2 5h20v14H2z M2 10h20 M5 15h4",
    http: "M2 12a10 10 0 1 0 20 0a10 10 0 1 0-20 0 M2 12h20 M12 2c-5.5 5-5.5 15 0 20 5.5-5 5.5-15 0-20z"
};

function mapPeerIcon(kind, peer) {
    if (kind === "Request") {
        if (peer === "Web browser") return "browser";
        return peer === "Upstream service" ? "upstream" : "client";
    }
    if (kind === "SQL" || kind === "PostgreSQL") return "database";
    if (/\bshipping\b/i.test(peer)) return "shipping";
    if (/\b(e?mail|smtp)\b/i.test(peer)) return "email";
    if (/\bpayments?\b/i.test(peer)) return "payment";
    return "http";
}

const mapResize = new ResizeObserver(([entry]) => {
    const canvas = entry.target.querySelector(".mapcanvas");
    if (!canvas?.isConnected || !displayedMapLinks) return;
    if (canvas.dataset.size === canvas.clientWidth + "x" + canvas.clientHeight) return;
    const focused = document.activeElement?.closest("[data-map-key]")?.dataset.mapKey;
    const orbFocused = document.activeElement?.closest(".request-orb");
    const next = graph(displayedMapLinks, entry.target);
    canvas.replaceWith(next);
    if (orbFocused) next.querySelector(".request-orb")?.focus({ preventScroll: true });
    if (focused) [...next.querySelectorAll("[data-map-key]")].find(item => item.dataset.mapKey === focused)?.focus({ preventScroll: true });
});
function changeMapLayout() {
    const direction = el("lay").querySelector("input:checked").value;
    try { localStorage.setItem(mapStoragePrefix + "direction", direction); } catch { /* The current page still switches. */ }
    const oldMap = el("workspace").querySelector(".mapcanvas");
    if (!oldMap || current !== "Application map" || !displayedMapLinks) return;
    const previousMatrix = oldMap.querySelector("svg").getScreenCTM();
    const next = graph(displayedMapLinks, oldMap.parentElement);
    oldMap.replaceWith(next);
    const nextMatrix = next.querySelector("svg").getScreenCTM();
    if (reducedMotion.matches || !previousMatrix || !nextMatrix) return;

    // The two SVG layouts can have different scales and origins on screen.
    const transform = nextMatrix.inverse().multiply(previousMatrix);
    const previous = mapShapes.get(oldMap), moves = [];
    for (const [key, shape] of mapShapes.get(next)) {
        const old = previous.get(key);
        if (!old) continue;
        const from = [];
        for (let i = 0; i < old.points.length; i += 2) {
            const point = new DOMPoint(old.points[i], old.points[i + 1]).matrixTransform(transform);
            from.push(point.x, point.y);
        }
        moves.push({ shape, from, to: shape.points });
    }
    const start = performance.now();
    let finished = false;
    function frame(now) {
        if (finished || !next.isConnected) return;
        const progress = reducedMotion.matches ? 1 : Math.min(1, (now - start) / 280);
        const ease = progress * progress * (3 - 2 * progress);
        for (const { shape, from, to } of moves) {
            shape.points = progress === 1 ? to : to.map((value, i) => from[i] + (value - from[i]) * ease);
            shape.draw(shape.points);
        }
        if (progress < 1) requestAnimationFrame(frame);
        else { finished = true; finishMapMotion.delete(next); }
    }
    finishMapMotion.set(next, () => frame(start + 280));
    frame(start);
}

function connectionPoints(a, b, vertical) {
    const distance = Math.hypot(b.x - a.x, b.y - a.y) || 1;
    const dx = (b.x - a.x) / distance, dy = (b.y - a.y) / distance;
    const x1 = a.x + (vertical ? 0 : dx * (a.radius + 2));
    const y1 = a.y + (vertical ? (dy >= 0 ? a.radius + 22 : -a.radius - 2) : dy * (a.radius + 2));
    const x2 = b.x - dx * (b.radius + 4), y2 = b.y - dy * (b.radius + 4);
    const mx = (x1 + x2) / 2, my = (y1 + y2) / 2;
    return vertical ? [x1, y1, x1, my, x2, my, x2, y2] : [x1, y1, mx, y1, mx, y2, x2, y2];
}

function enableNodeDragging(node, model, root, move, save) {
    let drag = null, suppressClick = false;
    const point = event => new DOMPoint(event.clientX, event.clientY).matrixTransform(root.getScreenCTM().inverse());
    node.onpointerdown = event => {
        if (!event.isPrimary || event.button !== 0) return;
        finishMapMotion.get(root.closest(".mapcanvas"))?.();
        suppressClick = false;
        drag = { id: event.pointerId, start: point(event), screenX: event.clientX, screenY: event.clientY, x: model.x, y: model.y, moved: false };
        node.setPointerCapture(event.pointerId);
    };
    node.onpointermove = event => {
        if (!drag || drag.id !== event.pointerId) return;
        if (!drag.moved && Math.hypot(event.clientX - drag.screenX, event.clientY - drag.screenY) < 5) return;
        drag.moved = true;
        node.classList.add("dragging");
        const now = point(event);
        move(drag.x + now.x - drag.start.x, drag.y + now.y - drag.start.y);
    };
    function end(event, commit) {
        if (!drag || drag.id !== event.pointerId) return;
        if (drag.moved) {
            suppressClick = true;
            if (commit) save();
            else move(drag.x, drag.y);
        }
        drag = null;
        node.classList.remove("dragging");
        if (node.hasPointerCapture(event.pointerId)) node.releasePointerCapture(event.pointerId);
    }
    node.onpointerup = e => end(e, true);
    node.onpointercancel = node.onlostpointercapture = e => end(e, false);
    node.addEventListener("click", e => {
        if (suppressClick && e.detail !== 0) { e.stopImmediatePropagation(); suppressClick = false; }
    }, true);
    node.addEventListener("keydown", e => {
        const delta = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[e.key];
        if (!delta) return;
        e.preventDefault();
        finishMapMotion.get(root.closest(".mapcanvas"))?.();
        const step = e.shiftKey ? 24 : 8;
        move(model.x + delta[0] * step, model.y + delta[1] * step);
        save();
    });
}

function intelligentControls(wrap, services) {
    wrap.classList.add("hud-map");
    const strip = tag("div", null, "hud-strip"), service = tag("div", null, "hud-service");
    service.append(tag("small", "Service"), tag("strong", focusedService));
    if (services.length > 1) {
        const controls = tag("div", null, "hud-navigation");
        for (const [delta, name] of [[-1, "Previous service"], [1, "Next service"]]) {
            const button = btn(delta < 0 ? "‹" : "›", async () => {
                focusedService = services[(services.indexOf(focusedService) + delta + services.length) % services.length];
                mapSelection = null;
                await refresh();
                el("workspace").querySelector('button[aria-label="' + name + '"]')?.focus();
            });
            button.title = name;
            button.setAttribute("aria-label", name);
            controls.append(button);
        }
        service.append(controls);
    }
    strip.append(service);
    function metric(name) {
        const cell = tag("div", null, "hud-metric"), value = tag("strong", "—");
        cell.append(tag("small", name), value);
        strip.append(cell);
        return value;
    }
    const requests = metric("Requests"), failed = metric("Failed"), latency = metric("Avg. duration");
    const outbound = metric("Dependency calls");
    wrap.append(strip);
    const instruments = intelligencePanels(focusedService);
    const orb = requestOrb();
    wrap.append(orb.button);
    const switcher = tag("div", null, "hud-pages");
    switcher.setAttribute("role", "group");
    switcher.setAttribute("aria-label", "Intelligent view panels");
    function showPage(name) {
        compactIntelligencePage = name;
        wrap.dataset.hudPage = name;
        for (const button of switcher.children) button.setAttribute("aria-pressed", String(button.value === name));
    }
    for (const [name, title] of [["map", "Map"], ["signals", "Signals"]]) {
        const button = btn(title, () => showPage(name));
        button.value = name;
        switcher.append(button);
    }
    showPage(compactIntelligencePage);
    wrap.append(switcher, instruments.rail, instruments.traffic);
    const footer = tag("div", null, "hud-insight"), label = tag("span"), value = tag("strong");
    let selection;
    const action = btn("View requests", () => selectMapItem(selection));
    footer.append(label, value, action);
    const number = new Intl.NumberFormat();
    function update(links) {
        const incoming = links.filter(e => e.kind === "Request");
        const total = incoming.reduce((n, e) => n + e.calls, 0);
        const errors = incoming.reduce((n, e) => n + e.failures, 0);
        requests.textContent = number.format(total);
        failed.textContent = number.format(errors);
        failed.classList.toggle("hud-error", errors > 0);
        latency.textContent = total ? duration(incoming.reduce((n, e) => n + e.durationMs * e.calls, 0) / total) : "—";
        outbound.textContent = number.format(links.reduce((n, e) => n + (e.kind === "Request" ? 0 : e.calls), 0));
        instruments.update(displayedInsights);
        orb.update(displayedActivity);
        footer.hidden = links.length === 0;
        if (!links.length) return;
        const target = links.reduce((a, b) => b.failures > a.failures ||
            (b.failures === a.failures && b.durationMs > a.durationMs) ? b : a);
        selection = edgeSelection(target);
        const origin = selection.title;
        if (target.failures) {
            label.textContent = "Most failures";
            value.textContent = origin + " · " + number.format(target.failures) + (target.failures === 1 ? " failure" : " failures");
            selection = { title: "Failures · " + origin, filters: { ...selection.filters, failed: true } };
        } else {
            label.textContent = "Slowest connection";
            value.textContent = origin + " · " + duration(target.durationMs) + " avg.";
        }
        footer.classList.toggle("has-failures", Boolean(target.failures));
        action.textContent = target.failures ? "View failures" : target.kind === "Request" ? "View requests" : "View calls";
    }
    return { footer, update };
}

function addMapZoom(wrap, stage, diagram, key, svg) {
    const levels = [0.5, 0.75, 1, 1.25, 1.5, 2, 2.5, 3];
    const fit = levels.indexOf(1);
    const camera = mapCameras.get(key) ?? { level: fit, x: 0.5, y: 0.5 };
    mapCameras.set(key, camera);
    const controls = tag("div", null, "map-zoom");
    controls.setAttribute("role", "group");
    controls.setAttribute("aria-label", "Map zoom");
    function control(label, path, action) {
        const button = btn("", action);
        button.title = label;
        button.setAttribute("aria-label", label);
        button.setAttribute("aria-controls", diagram.id);
        const icon = svg("svg", { viewBox: "0 0 24 24", "aria-hidden": true });
        icon.append(svg("path", { d: path }));
        button.append(icon);
        controls.append(button);
        return button;
    }
    control("Fit map", "M9 4H4v5m11-5h5v5M4 15v5h5m11-5v5h-5", () => {
        camera.x = camera.y = 0.5;
        apply(fit);
    });
    const plus = control("Zoom in", "M12 5v14M5 12h14", () => apply(camera.level + 1));
    const minus = control("Zoom out", "M5 12h14", () => apply(camera.level - 1));
    const status = tag("span", null, "zoom-status");
    status.setAttribute("role", "status");
    controls.append(status);
    wrap.append(controls);
    function center() {
        if (!stage.isConnected || !stage.clientWidth || !stage.clientHeight) return;
        stage.scrollLeft = camera.x * stage.scrollWidth - stage.clientWidth / 2;
        stage.scrollTop = camera.y * stage.scrollHeight - stage.clientHeight / 2;
    }
    function apply(level) {
        camera.level = level;
        const size = levels[level] * 100;
        diagram.style.width = diagram.style.height = size + "%";
        diagram.style.top = Math.max(0, (100 - size) / 2) + "%";
        plus.disabled = level === levels.length - 1;
        minus.disabled = level === 0;
        status.textContent = "Map zoom " + size + "%";
        center();
    }
    stage.addEventListener("scroll", () => {
        if (!stage.isConnected || !stage.clientWidth || !stage.clientHeight) return;
        camera.x = (stage.scrollLeft + stage.clientWidth / 2) / stage.scrollWidth;
        camera.y = (stage.scrollTop + stage.clientHeight / 2) / stage.scrollHeight;
    }, { passive: true });
    apply(camera.level);
    requestAnimationFrame(center);
}

function graph(links, panel, newFailures = new Set()) {
    el("reset-positions").hidden = true;
    if (!links.length && !intelligent)
        return emptyState();
    const services = [...new Set(links.map(e => e.service))].sort();
    if (intelligent) {
        focusedService = mapService(services);
        links = links.filter(e => e.service === focusedService);
    }
    const svg = (name, attrs, text) => { const n = document.createElementNS("http://www.w3.org/2000/svg", name); for (const [k, v] of Object.entries(attrs))
        n.setAttribute(k, v); if (text != null)
        n.textContent = text; return n; };
    const selectedKey = JSON.stringify(mapSelection?.filters);
    function mapButton(className, selection, accessibleName) {
        const key = JSON.stringify(selection.filters);
        const group = svg("g", { class: className, role: "button", tabindex: 0, "data-map-key": key,
            "aria-label": accessibleName, "aria-current": key === selectedKey });
        group.onclick = () => guard(() => selectMapItem(selection));
        group.onkeydown = event => {
            if (event.key === "Enter" || event.key === " ") {
                event.preventDefault();
                if (!event.repeat) group.onclick();
            }
        };
        return group;
    }
    const wrap = tag("div", null, "mapcanvas scroll"), lanes = [new Map(), new Map(), new Map()];
    if (!links.length) {
        const hud = intelligentControls(wrap, services);
        const stage = tag("div", null, "hud-stage hud-empty-stage");
        stage.append(emptyState());
        wrap.append(stage, hud.footer);
        wrap.classList.toggle("hud-split", panel.clientWidth >= 880);
        wrap.dataset.size = panel.clientWidth + "x" + Math.max(1, panel.clientHeight - panel.querySelector(".bar").offsetHeight);
        hud.update([]);
        return wrap;
    }
    const shapes = new Map();
    mapShapes.set(wrap, shapes);
    function place(group, points, draw) {
        const shape = { points, draw };
        shapes.set(group.dataset.mapKey, shape);
        draw(points);
        return shape;
    }
    for (const e of links) {
        if (!lanes[1].has(e.service))
            lanes[1].set(e.service, { name: e.service, icon: "server", calls: 0, failures: 0 });
        const inbound = e.kind === "Request";
        if (inbound) {
            const service = lanes[1].get(e.service);
            service.calls += e.calls;
            service.failures += e.failures;
        }
        const peerKey = JSON.stringify([e.kind, e.peer]);
        lanes[inbound ? 0 : 2].set(peerKey, { name: e.peer, kind: e.kind, icon: mapPeerIcon(e.kind, e.peer),
            type: inbound ? "" : e.kind === "SQL" ? "SQL Server" : e.kind });
    }
    const activeLanes = lanes.filter(lane => lane.size > 0);
    const vertical = !intelligent && el("lay").querySelector("input:checked").value === "down", max = Math.max(...activeLanes.map(lane => lane.size));
    if (vertical) wrap.classList.add("map-vertical");
    const availableWidth = panel.clientWidth;
    const availableHeight = Math.max(1, panel.clientHeight - panel.querySelector(".bar").offsetHeight);
    wrap.dataset.size = availableWidth + "x" + availableHeight;
    const hud = intelligent ? intelligentControls(wrap, services) : null;
    const split = hud && availableWidth >= 880;
    if (hud) wrap.classList.toggle("hud-split", Boolean(split));
    const stageWidth = split ? availableWidth - Math.min(330, Math.max(260, availableWidth * .24)) : availableWidth;
    const compact = hud && stageWidth < 560;
    const width = Math.max(stageWidth * .8, compact ? Math.max(300, max * 90) : intelligent ? 540 : vertical ? max * 120 : 530);
    const height = intelligent ? Math.max((availableHeight - (split ? 225 : 130)) * .8, compact ? 490 : max * 80 + 60, 300) :
        Math.max(availableHeight * .8, vertical ? 110 + (activeLanes.length - 1) * 125 : max * 88 + 32);
    const labelWidth = Math.min(184, vertical || compact ? width / max - 8 : width / 3 - 8);
    const inset = labelWidth / 2 + 4;
    const positionPrefix = mapStoragePrefix + (intelligent ? "radial:" + (compact ? "compact:" : "wide:") +
        JSON.stringify(focusedService) + ":" : vertical ? "down:" : "across:");
    wrap.dataset.positionPrefix = positionPrefix;
    function constrain(n, x, y) {
        n.x = Math.max(inset, Math.min(width - inset, x));
        n.y = Math.max(n.radius + 5, Math.min(height - n.radius - (n.type ? 36 : 22), y));
    }
    const root = svg("svg", { id: "map-diagram", viewBox: "0 0 " + width + " " + height, role: "group", "aria-label": "Application map connections" });
    const stage = tag("div", null, hud ? "diagram-stage hud-stage" : "diagram-stage");
    stage.append(root);
    wrap.append(stage);
    if (hud) wrap.append(hud.footer);
    addMapZoom(wrap, stage, root, positionPrefix, svg);
    const defs = svg("defs", {});
    const lineColor = intelligent ? "#41aab8" : "#8394a7", failedColor = intelligent ? "#ff7682" : "#bf3949";
    for (const [id, color] of [["normal", lineColor], ["failed", failedColor]]) {
        const marker = svg("marker", { id: "map-arrow-" + id, viewBox: "0 0 8 8", refX: 7, refY: 4,
            markerWidth: 6, markerHeight: 6, orient: "auto", markerUnits: "userSpaceOnUse" });
        marker.append(svg("path", { d: "M0 0L8 4L0 8Z", fill: color }));
        defs.append(marker);
    }
    root.append(defs);
    activeLanes.forEach((lane, i) => {
        const fraction = activeLanes.length === 1 ? .5 : i / (activeLanes.length - 1);
        const x = inset + (width - 2 * inset) * fraction, y = 44 + (height - 112) * fraction;
        let j = 0;
        for (const n of lane.values()) {
            n.x = vertical ? width * (j + .5) / lane.size : x;
            n.y = vertical ? y : 5 + (height - 35) * (j + .5) / lane.size;
            n.radius = lane === lanes[1] ? 35 : 21;
            if (hud) {
                const side = lane === lanes[0] ? -1 : lane === lanes[2] ? 1 : 0;
                const extent = lane.size === 2 ? .58 : .99;
                const angle = lane.size === 1 ? 0 : (j * 2 / (lane.size - 1) - 1) * extent;
                n.radius = side ? 17 : 43;
                n.x = width / 2 + side * (width / 2 - inset) * Math.cos(angle);
                n.y = height / 2 - 9 + (side ? (height / 2 - 48) * Math.sin(angle) / Math.sin(.99) : 0);
                if (compact && side) {
                    n.x = width / 2 + (width / 2 - inset) * Math.sin(angle) / Math.sin(.99);
                    n.y = height / 2 + side * (height / 2 - 59) * (1 - .22 * Math.abs(Math.sin(angle)));
                }
            }
            n.connections = [];
            n.storageKey = positionPrefix + JSON.stringify([lane === lanes[1] ? "service" : n.kind, n.name]);
            let saved = unsavedPositions.get(n.storageKey);
            try { saved ??= JSON.parse(localStorage.getItem(n.storageKey)); } catch { /* Use automatic placement. */ }
            if (Array.isArray(saved) && saved.length === 2 && saved.every(v => Number.isFinite(v) && v >= 0 && v <= 1)) {
                constrain(n, saved[0] * width, saved[1] * height);
                el("reset-positions").hidden = false;
            }
            j++;
        }
    });
    const measure = document.createElement("canvas").getContext("2d");
    const edgeUpdates = new Map(), healthUpdates = new Map();
    const fontFamily = getComputedStyle(document.body).fontFamily;
    measure.font = "10px " + fontFamily;
    for (const e of links) {
        const inbound = e.kind === "Request", service = lanes[1].get(e.service);
        const peer = lanes[inbound ? 0 : 2].get(JSON.stringify([e.kind, e.peer]));
        const a = inbound ? peer : service, b = inbound ? service : peer;
        const selection = edgeSelection(e);
        const group = mapButton("map-edge", selection, selection.title);
        const failureSelection = { filters: { ...selection.filters, failed: true }, title: "Failures · " + selection.title };
        const failure = mapButton("map-failure", failureSelection, failureSelection.title);
        const icon = svg("g", {}), tip = svg("title", {});
        icon.append(svg("circle", { r: 12, fill: "transparent" }), svg("circle", { r: 7, class: "marker" }), svg("text", { y: 4 }, "!"));
        failure.append(tip, icon);
        const path = svg("path", { fill: "none", "stroke-width": 1.6 });
        const pulse = hud ? svg("path", { class: "hud-packet", pathLength: 100, "aria-hidden": "true" }) : null;
        const hit = svg("path", { class: "linehit" });
        const label = svg("g", { class: "edgelabel", "text-anchor": "middle" });
        const edgeShape = place(group, connectionPoints(a, b, vertical || compact), ([ax, ay, cx, cy, dx, dy, bx, by]) => {
            const curve = `M ${ax} ${ay} C ${cx} ${cy} ${dx} ${dy} ${bx} ${by}`;
            path.setAttribute("d", curve);
            pulse?.setAttribute("d", curve);
            hit.setAttribute("d", curve);
            const center = `translate(${(ax + bx) / 2} ${(ay + by) / 2})`;
            label.setAttribute("transform", center);
            failure.setAttribute("transform", center);
        });
        const reconnect = () => {
            edgeShape.points = connectionPoints(a, b, vertical || compact);
            edgeShape.draw(edgeShape.points);
        };
        a.connections.push(reconnect);
        b.connections.push(reconnect);
        const target = svg("rect", { y: -15, height: 36, fill: "transparent" });
        const pill = svg("rect", { class: "timing-pill", y: -9, height: 14, rx: 7 });
        const timing = svg("text", { y: 1.5 }), count = svg("text", { y: 16, class: "call-count" });
        label.append(target, pill, timing, count);
        let previous;
        edgeUpdates.set(linkKey(e), (link, highlight) => {
            if (previous && previous.calls === link.calls && previous.failures === link.failures && previous.durationMs === link.durationMs) return;
            if (pulse && previous && liveEnabled() && !document.hidden && !reducedMotion.matches && link.calls > previous.calls) {
                pulse.setAttribute("stroke", link.failures > previous.failures ? "#ff8792" : "#96fff4");
                pulse.animate([
                    { strokeDashoffset: "6", opacity: 0 }, { opacity: 1, offset: .14 },
                    { opacity: 1, offset: .78 }, { strokeDashoffset: "-100", opacity: 0 }
                ], { duration: 1100, easing: "linear" });
            }
            previous = link;
            const text = duration(link.durationMs);
            if (timing.textContent !== text) {
                measure.font = "10px " + fontFamily;
                const width = Math.ceil(measure.measureText(text).width) + 12, hitWidth = Math.max(68, width);
                timing.textContent = text;
                pill.setAttribute("width", width); pill.setAttribute("x", -width / 2);
                target.setAttribute("width", hitWidth); target.setAttribute("x", -hitWidth / 2);
                icon.setAttribute("transform", "translate(" + (width / 2 + 10) + " -2)");
            }
            count.textContent = link.calls + (link.calls === 1 ? " call" : " calls");
            group.setAttribute("aria-label", a.name + " to " + b.name + ", " + count.textContent + ", " + link.failures + " failures, average " + text);
            path.setAttribute("stroke", link.failures ? failedColor : lineColor);
            path.setAttribute("marker-end", "url(#map-arrow-" + (link.failures ? "failed" : "normal") + ")");
            failure.toggleAttribute("hidden", !link.failures);
            tip.textContent = "View " + link.failures + (link.failures === 1 ? " failure" : " failures") + " from " + a.name + " to " + b.name;
            failure.setAttribute("aria-label", tip.textContent);
            if (highlight) {
                group.classList.add("new-failure");
                setTimeout(() => group.classList.remove("new-failure"), 3000);
            }
        });
        group.append(path);
        if (pulse) group.append(pulse);
        group.append(hit, label);
        root.append(group, failure);
    }
    measure.font = "500 10.5px " + fontFamily;
    for (const lane of lanes) {
        for (const n of lane.values()) {
            const service = n.icon === "server";
            const role = service ? "Backend service" : n.kind === "Request" ? "Caller" : "Dependency";
            const title = [role, n.name, n.type].filter(Boolean).join(", ");
            const selection = service
                ? { filters: { kind: "Request", service: n.name }, title: "Requests to " + n.name }
                : { filters: { kind: n.kind, peer: n.name }, title: (n.kind === "Request" ? "Requests from " : n.kind + " calls to ") + n.name };
            const node = mapButton("node", selection, role + ". " + selection.title + (service ? ", " + n.failures + " failed of " + n.calls : ""));
            const shape = place(node, [n.x, n.y], ([x, y]) => node.setAttribute("transform", `translate(${x} ${y})`));
            node.setAttribute("aria-description", "Drag or use the arrow keys to move. Press Enter to view requests.");
            enableNodeDragging(node, n, root, (x, y) => {
                constrain(n, x, y);
                shape.points = [n.x, n.y];
                shape.draw(shape.points);
                for (const reconnect of n.connections) reconnect();
            }, () => {
                const position = [n.x / width, n.y / height];
                try {
                    localStorage.setItem(n.storageKey, JSON.stringify(position));
                    unsavedPositions.delete(n.storageKey);
                } catch {
                    unsavedPositions.set(n.storageKey, position);
                    msg("Browser storage is unavailable. Positions will last for this page session.");
                }
                el("reset-positions").hidden = false;
            });
            node.append(svg("title", {}, title + " · Drag to move"), svg("circle", { r: n.radius + 3.5, class: "node-highlight" }),
                svg("circle", { r: n.radius, class: service && n.calls ? "health-ring" : "component-ring" }));
            if (hud) {
                const bezel = svg("g", { class: "hud-bezel", "pointer-events": "none", "aria-hidden": "true" });
                bezel.append(svg("circle", { r: n.radius + 5, class: "hud-bezel-line" }),
                    svg("circle", { r: n.radius + 8, class: service ? "hud-bezel-ticks" : "hud-satellite-arc" }));
                if (service) bezel.append(svg("circle", { r: n.radius + 14, class: "hud-bezel-arc" }));
                node.prepend(bezel);
            }
            const glyphY = service && n.calls ? -23 : -12;
            node.append(svg("path", { d: mapGlyphs[n.icon], class: "map-glyph glyph-" + n.icon, transform: "translate(-12 " + glyphY + ")", "aria-hidden": "true" }));
            if (service && n.calls) {
                const arc = svg("circle", { r: n.radius, class: "failure-arc", pathLength: 100, transform: "rotate(-90)" });
                const rate = svg("text", { y: 17, "text-anchor": "middle", class: "failure-rate" });
                node.append(arc, rate);
                let lastCalls, lastFailures;
                healthUpdates.set(n.name, ({ calls, failures }) => {
                    if (calls === lastCalls && failures === lastFailures) return;
                    lastCalls = calls; lastFailures = failures;
                    const ratio = failures / calls;
                    const percent = ratio > 0 && ratio < .001 ? "<0.1" : ratio < 1 && ratio > .999 ? ">99.9" : +(100 * ratio).toFixed(1);
                    arc.setAttribute("stroke-dasharray", (100 * ratio) + " " + (100 * (1 - ratio)));
                    arc.toggleAttribute("hidden", !failures);
                    rate.textContent = percent + "% failed";
                    const outcome = failures + " failed of " + calls + " requests";
                    node.setAttribute("aria-label", role + ". " + selection.title + ", " + outcome);
                    node.querySelector("title").textContent = title + ", " + outcome + " · Drag to move";
                });
            }
            let caption = n.name;
            if (measure.measureText(caption).width > labelWidth) {
                const letters = Array.from(caption);
                let low = 0, high = letters.length;
                while (low < high) {
                    const mid = Math.ceil((low + high) / 2);
                    if (measure.measureText(letters.slice(0, mid).join("") + "…").width <= labelWidth) low = mid;
                    else high = mid - 1;
                }
                caption = letters.slice(0, low).join("") + "…";
            }
            node.append(svg("text", { y: n.radius + (hud && service ? 29 : 17), "text-anchor": "middle", class: "component-name" }, caption));
            if (n.type) node.append(svg("text", { y: n.radius + 32, "text-anchor": "middle", class: "component-type" }, n.type));
            root.append(node);
        }
    }
    function update(links, highlights) {
        if (links.length !== edgeUpdates.size || links.some(link => !edgeUpdates.has(linkKey(link)))) return false;
        const totals = new Map();
        for (const link of links) {
            const key = linkKey(link);
            edgeUpdates.get(key)(link, highlights.has(key));
            if (link.kind === "Request") {
                const total = totals.get(link.service) ?? { calls: 0, failures: 0 };
                total.calls += link.calls; total.failures += link.failures;
                totals.set(link.service, total);
            }
        }
        for (const [service, total] of totals) healthUpdates.get(service)(total);
        hud?.update(links);
        return true;
    }
    update(links, newFailures);
    mapUpdates.set(wrap, hud ? (all, highlights) => {
        const nextServices = [...new Set(all.map(e => e.service))].sort();
        if (JSON.stringify(nextServices) !== JSON.stringify(services)) return false;
        return update(all.filter(e => e.service === focusedService), highlights);
    } : update);
    return wrap;
}
function resetMapPositions() {
    const prefix = el("workspace").querySelector(".mapcanvas")?.dataset.positionPrefix;
    if (!prefix) return;
    for (const key of unsavedPositions.keys()) if (key.startsWith(prefix)) unsavedPositions.delete(key);
    try {
        for (const key of Object.keys(localStorage)) if (key.startsWith(prefix)) localStorage.removeItem(key);
    } catch { msg("Browser storage is unavailable."); }
    if (intelligent) {
        el("map-mode").querySelector("input:checked").focus();
        return guard(refresh);
    }
    changeMapLayout();
    el("lay").querySelector("input:checked").focus();
}
function detailFields(fields, className = "trace-summary") {
    const summary = tag("dl", null, className);
    for (const [label, value] of fields) {
        const entry = tag("div");
        entry.append(tag("dt", label), tag("dd", value ?? "—"));
        summary.append(entry);
    }
    return summary;
}
function testStatus(status) {
    const style = { Passed: "", Failed: " bad", Incomplete: " caution", Skipped: " caution" };
    return tag("span", status, "badge" + (style[status] ?? " neutral"));
}
function testAction(run) {
    return rowAction(run.suite + " · " + run.buildId, async () => {
        const r = await api("tests/" + run.id);
        const body = tag("div");
        body.append(detailFields([
            ["Result", r.status], ["Suite", r.suite], ["Type", r.kind], ["Build", r.buildId],
            ["CI run", r.run], ["Attempt", r.attempt], ["Test environment", r.environment],
            ["Finished", new Date(r.finishedAt).toLocaleString()], ["Duration", duration(r.durationMs)],
            ["Total", r.total], ["Passed", r.passed], ["Failed", r.failed], ["Skipped", r.skipped]
        ]));
        if (r.failedMethods.length) {
            body.append(table(["Reported failed methods (up to 50)"], r.failedMethods.map(name => [name])));
        } else if (r.status === "Failed") {
            body.append(tag("p", "The report did not include a failed method name.", "foot"));
        }
        if (r.reportUrl) {
            const line = tag("p", null, "foot"), link = tag("a", "Open CI run");
            link.href = r.reportUrl;
            link.target = "_blank";
            link.rel = "noopener noreferrer";
            line.append(link);
            body.append(line);
        }
        return body;
    });
}
async function tests() {
    const [overview, first] = await Promise.all([api("tests"), api("tests/history")]);
    const container = tag("div", null, "stack");
    const summary = panel("Deployed build"), history = panel("Report history");
    summary.append(tag("p", overview.buildId ? "Build · " + overview.buildId :
        "Set ReSight:Tests:BuildId on this deployment to match its test reports.", "foot"));
    const rows = [];
    for (const kind of ["Unit", "Integration"]) {
        const reported = overview.rows.filter(r => r.kind === kind);
        const configured = Object.entries(overview.suites).filter(([, type]) => type.toLowerCase() === kind.toLowerCase());
        const suites = new Set([...configured.map(([name]) => name), ...reported.map(r => r.suite)]);
        if (!suites.size) rows.push([kind, null, testStatus("Unknown"), null, null, null]);
        for (const name of [...suites].sort()) {
            const r = reported.find(row => row.suite === name);
            rows.push([kind, name, testStatus(r?.status ?? (overview.buildId ? "No report for build" : "Unknown")),
                r?.total, r?.environment, r ? testAction(r) : null]);
        }
    }
    summary.append(table(["Type", "Suite", "Result", "Tests", "Test environment", "Actions"], rows));
    const holder = tag("div"), more = btn("Load more", async () => {
        more.disabled = true;
        try { show(await api("tests/history", { before: next })); }
        finally { more.disabled = false; }
    });
    const footer = tag("div", null, "foot");
    footer.append(more);
    history.append(holder, footer);
    const items = [];
    let next;
    function show(page) {
        next = page.next;
        items.push(...page.rows);
        holder.replaceChildren(table(["Build", "Suite", "Type", "Result", "Tests", "Test environment", "Finished", "Actions"],
            items.map(r => [r.buildId, r.suite, r.kind, testStatus(r.status), r.total, r.environment,
                new Date(r.finishedAt).toLocaleString(), testAction(r)])));
        footer.hidden = !next;
    }
    show(first);
    container.append(summary, history);
    return container;
}
async function alerts() {
    const container = tag("div", null, "stack");
    const rules = await api("rules");
    const create = btn("New rule", () => openRowDialog("New rule", () => ruleForm({
        id: "00000000-0000-0000-0000-000000000000", revision: 0,
        rule: { name: "", route: "all", statusGroup: "5xx", threshold: 1, minutes: 5, cooldown: 15, recipients: "", enabled: true }
    }), create), "primary");
    const p = panel("Email rules", create);
    p.append(table(["Rule", "Route", "Status", "Threshold", "State", "Actions"], rules.map(x => {
        const actions = tag("div", null, "actions");
        actions.append(rowAction("Rule · " + x.rule.name, () => ruleForm(x)), btn(x.rule.enabled ? "Pause" : "Enable", async () => {
            await api("rules", {}, { ...x, rule: { ...x.rule, enabled: !x.rule.enabled } });
            await refresh();
        }));
        return [x.rule.name, x.rule.route, x.rule.statusGroup, x.rule.threshold + " in " + x.rule.minutes + " min", x.rule.enabled ? "Enabled" : "Paused", actions];
    })));
    container.append(p);
    const settings = await api("email-settings");
    const sender = panel("Email sender", settings.customSender ? null : btn("Edit sender", () => editEmailSender(settings)));
    const fields = settings.customSender ? [["Delivery service", settings.customSender]] : [
        ["SMTP server", settings.host ? settings.host + ":" + settings.port : "Unconfigured"],
        ["Sender address", settings.from || "Unconfigured"]
    ];
    sender.append(detailFields(fields, "sender-summary"));
    const test = tag("form", null, "test-sender"), label = tag("label", "Test recipient"), to = tag("input");
    to.type = "email";
    to.required = true;
    to.placeholder = "name@example.com";
    label.append(to);
    const send = tag("button", "Send test email");
    send.type = "submit";
    const feedback = tag("p", settings.problem, "sender-feedback");
    feedback.id = "test-email-status";
    feedback.setAttribute("role", "status");
    feedback.classList.toggle("problem", Boolean(settings.problem));
    send.setAttribute("aria-describedby", feedback.id);
    test.append(label, send, feedback);
    test.onsubmit = async event => {
        event.preventDefault();
        if (send.disabled) return;
        send.disabled = true;
        feedback.classList.remove("problem");
        feedback.textContent = "Queuing test email…";
        try {
            await api("test-email", {}, { to: to.value.trim() });
            feedback.textContent = "Test email queued. Check delivery history for the outcome.";
            await guard(loadDeliveries);
        } catch (error) {
            feedback.textContent = error.message;
            feedback.classList.add("problem");
        } finally { send.disabled = false; }
    };
    sender.append(test);
    container.append(sender);
    const delivery = panel("Delivery history");
    const deliveryRows = tag("div");
    delivery.append(deliveryRows);
    async function loadDeliveries() {
        const jobs = await api("deliveries");
        deliveryRows.replaceChildren(table(["Recipient", "Subject", "Delivery", "Attempts", "Last error", "Actions"], jobs.map(j => [
        j.recipient, j.subject, j.state, j.attempts, j.lastError, rowAction("Delivery · " + j.subject, () => detailFields([
            ["Recipient", j.recipient], ["Subject", j.subject], ["Delivery", j.state], ["Attempts", j.attempts],
            ["Created", new Date(j.created).toLocaleString()], ["Last error", j.lastError]
        ]))
        ])));
    }
    await loadDeliveries();
    container.append(delivery);
    return container;
}
function editEmailSender(settings) {
    const dialog = el("sender-dialog"), form = el("sender-form"), fields = form.elements;
    const transport = el("sender-transport"), error = el("sender-error");
    transport.hidden = transport.disabled = settings.serverManagedTransport;
    fields.host.value = settings.host;
    fields.port.value = settings.port;
    fields.useStartTls.checked = settings.useStartTls;
    fields.from.value = settings.from;
    error.textContent = "";
    form.onsubmit = async event => {
        event.preventDefault();
        const save = form.querySelector("button[type=submit]");
        save.disabled = true;
        try {
            await api("email-settings", {}, { host: fields.host.value.trim(), port: fields.port.valueAsNumber,
                useStartTls: fields.useStartTls.checked, from: fields.from.value.trim(), revision: settings.revision });
            dialog.close();
            await refresh();
            msg("Email sender updated.");
            [...el("workspace").querySelectorAll("button")].find(button => button.textContent === "Edit sender")?.focus({ preventScroll: true });
        } catch (ex) {
            error.textContent = ex.message;
            if (!dialog.open) msg(ex.message);
        } finally { save.disabled = false; }
    };
    dialog.showModal();
}
async function ruleForm(model) {
    const form = tag("form", null, "formbox"), fields = {};
    const routes = await api("endpoints", range());
    function field(key, label, type, choices) {
        const l = tag("label", label), i = tag(choices ? "select" : "input");
        if (choices)
            for (const [value, name] of choices) {
                const option = tag("option", name);
                option.value = value;
                i.append(option);
            }
        else {
            i.type = type || "text";
            i.required = type !== "checkbox";
        }
        if (type === "number") {
            i.min = key === "cooldown" ? 0 : 1;
            i.step = 1;
        }
        if (key === "recipients")
            i.multiple = true;
        if (type === "checkbox") {
            i.checked = model.rule[key];
            l.className = "check";
        }
        else
            i.value = model.rule[key];
        fields[key] = i;
        l.append(i);
        form.append(l);
    }
    field("name", "Rule name");
    field("route", "Endpoint", null, [["all", "All endpoints"], ...[...new Set([...routes.map(r => r.operation), model.rule.route].filter(r => r !== "all"))].map(r => [r, r])]);
    field("statusGroup", "Response status", null, [["5xx", "5xx · Server errors"], ["4xx", "4xx · Client errors"], ["both", "4xx and 5xx"]]);
    field("threshold", "Matching requests", "number");
    field("minutes", "Within (minutes)", "number");
    field("cooldown", "Cooldown (minutes)", "number");
    field("recipients", "Email recipients (comma-separated)", "email");
    field("enabled", "Enabled", "checkbox");
    function read() { const rule = {}; for (const [k, i] of Object.entries(fields))
        rule[k] = i.type === "checkbox" ? i.checked : i.type === "number" ? i.valueAsNumber : i.value; return rule; }
    const actions = tag("div", null, "actions"), preview = tag("p", null, "wide");
    preview.setAttribute("role", "status");
    actions.append(btn("Preview matches", async () => {
        try {
            const matches = await api("preview", range(), read());
            preview.textContent = matches.length ? matches.map(m => m.operation + " · " + m.matches + " matching responses").join(" / ") : noResults;
        } catch (error) { preview.textContent = error.message; }
    }), tag("button", "Save rule", "primary"));
    form.append(actions, preview);
    form.onsubmit = async event => {
        event.preventDefault();
        const save = form.querySelector("button.primary");
        save.disabled = true;
        try {
            await api("rules", {}, { ...model, rule: read() });
            if (form.isConnected && el("row-dialog").open) el("row-dialog").close();
            await refresh();
            msg("Rule saved.");
        } catch (error) { preview.textContent = error.message; }
        finally { save.disabled = false; }
    };
    return form;
}
el("refresh").onclick = () => guard(refresh);
function setupPeriodPicker() {
    const trigger = el("period"), list = el("period-options");
    const options = Array.from(list.children);
    let active, prefix = "", lastTyped = 0;

    function highlight(option) {
        active?.classList.remove("active");
        active = option;
        active.classList.add("active");
        trigger.setAttribute("aria-activedescendant", active.id);
        active.scrollIntoView({ block: "nearest" });
    }
    function positionList() {
        if (list.hidden) return;
        const box = trigger.getBoundingClientRect();
        const below = window.innerHeight - box.bottom - 8, above = box.top - 8;
        const up = below < list.scrollHeight + 2 && above > below;
        list.classList.toggle("opens-up", up);
        list.style.setProperty("--period-room", Math.max(1, up ? above : below) + "px");
    }
    function open() {
        if (!list.hidden) return;
        list.hidden = false;
        positionList();
        trigger.setAttribute("aria-expanded", "true");
        highlight(options.find(option => option.dataset.value === trigger.value));
    }
    function close() {
        list.hidden = true;
        trigger.setAttribute("aria-expanded", "false");
        trigger.removeAttribute("aria-activedescendant");
        prefix = "";
    }
    function choose(option) {
        close();
        if (trigger.value === option.dataset.value) return;
        trigger.value = option.dataset.value;
        el("period-value").textContent = option.textContent;
        for (const item of options) item.setAttribute("aria-selected", String(item === option));
        guard(refresh);
    }
    trigger.onclick = () => list.hidden ? open() : close();
    trigger.onblur = close;
    list.onmousedown = event => event.preventDefault(); // Keep keyboard focus on the combobox.
    list.onclick = event => {
        const option = event.target.closest("[role=option]");
        if (option) choose(option);
    };
    document.addEventListener("pointerdown", event => {
        if (!list.hidden && !el("period-picker").contains(event.target)) close();
    });
    window.addEventListener("resize", positionList);
    trigger.onkeydown = event => {
        const key = event.key;
        if (key === "Escape" && !list.hidden) {
            event.preventDefault();
            event.stopPropagation();
            close();
        } else if (key === "Tab") {
            if (!list.hidden) choose(active);
        } else if (key === "Enter" || key === " ") {
            event.preventDefault();
            if (!event.repeat) list.hidden ? open() : choose(active);
        } else if (["ArrowDown", "ArrowUp", "Home", "End"].includes(key)) {
            event.preventDefault();
            const wasClosed = list.hidden;
            open();
            if (key === "Home") highlight(options[0]);
            else if (key === "End") highlight(options.at(-1));
            else if (!wasClosed) {
                const index = options.indexOf(active) + (key === "ArrowDown" ? 1 : -1);
                highlight(options[Math.max(0, Math.min(options.length - 1, index))]);
            }
        } else if (key.length === 1 && !event.altKey && !event.ctrlKey && !event.metaKey) {
            open();
            const letter = key.toLowerCase(), now = performance.now();
            prefix = now - lastTyped < 700 && prefix !== letter ? prefix + letter : letter;
            lastTyped = now;
            const start = options.indexOf(active) + 1;
            const match = options.slice(start).concat(options.slice(0, start))
                .find(option => option.textContent.toLowerCase().startsWith(prefix));
            if (match) highlight(match);
        }
    };
}
setupPeriodPicker();
el("from").onchange = el("through").onchange = () => guard(refresh);
el("lay").onchange = changeMapLayout;
el("map-mode").onchange = event => guard(async () => {
    intelligent = event.target.value === "intelligent";
    idleVisit = "";
    if (!intelligent && mapSelection?.signalKey) mapSelection = null;
    if (intelligent && mapSelection?.filters.service) focusedService = mapSelection.filters.service;
    try { localStorage.setItem(mapStoragePrefix + "mode", event.target.value); } catch { /* Keep the in-page choice. */ }
    await refresh();
});
el("reset-positions").onclick = resetMapPositions;
el("search").oninput = () => { clearTimeout(searchTimer); searchTimer = setTimeout(() => guard(refresh), 200); };
guard(refresh);
