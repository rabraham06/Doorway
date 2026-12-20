// Doorway's web map: the floors, search and routes of the Doorway API, drawn in SVG.
// Plan coordinates are metres with z pointing north; the SVG uses (x, -z) so north is up.
"use strict";

const NS = "http://www.w3.org/2000/svg";
const $ = id => document.getElementById(id);
const svg = $("map");

const state = {
  buildings: [],
  floorId: null,
  plan: null,        // the floor's plan, as /api/floors/{id} gives it
  nodes: new Map(),  // node id -> {x, z}
  selected: null,    // the place on the card
  from: null,        // route start (a place)
  to: null,          // route destination (a place)
  view: null,        // {x, y, w, h} in SVG units
  extent: null,
};

const ICONS = { restroom: "WC", elevator: "E", stairs: "S", exit: "→" };
const KIND_NAMES = { room: "Room", restroom: "Restroom", elevator: "Elevator", stairs: "Stairs", exit: "Entrance" };

async function getJson(url) {
  const response = await fetch(url);
  if (!response.ok) {
    let message = `${response.status} ${response.statusText}`;
    try { message = (await response.json()).error || message; } catch { /* not JSON */ }
    throw new Error(message);
  }
  return response.json();
}

function status(text) { $("status").textContent = text || ""; }

function el(name, attrs = {}, parent) {
  const node = document.createElementNS(NS, name);
  for (const [k, v] of Object.entries(attrs)) node.setAttribute(k, v);
  if (parent) parent.appendChild(node);
  return node;
}

// ---- Floors ----

async function loadBuildings() {
  state.buildings = await getJson("api/buildings");
  const select = $("floor");
  select.innerHTML = "";
  for (const b of state.buildings)
    for (const f of b.floors) {
      const option = document.createElement("option");
      option.value = f.id;
      option.textContent = b.floors.length > 1 ? `${b.name} (${b.shortName}), ${f.name}` : `${b.name} (${b.shortName})`;
      select.appendChild(option);
    }
  select.onchange = () => showFloor(select.value);
}

async function showFloor(floorId, then) {
  if (state.floorId !== floorId) {
    status("Loading the floor…");
    state.plan = await getJson(`api/floors/${encodeURIComponent(floorId)}`);
    state.floorId = floorId;
    state.nodes = new Map(state.plan.nodes.map(n => [n.id, n]));
    $("floor").value = floorId;
    clearRoute(false);
    select(null);
    draw();
    fit();
    status("");
  }
  if (then) then();
}

function placePoint(place) {
  const door = place.doors && place.doors[0];
  const node = door && state.nodes.get(door.node);
  return node ? { x: node.x, y: -node.z } : null;
}

function labelFor(place) {
  return state.plan.labels.find(l => l.text === place.name)
    || state.plan.labels.find(l => place.name.startsWith(l.text + " "));
}

// Where a place sits on the map: its label, else outside its first door.
function placeSpot(place) {
  const label = place.kind === "room" ? labelFor(place) : null;
  return label ? { x: label.x, y: -label.z } : placePoint(place);
}

function draw() {
  svg.innerHTML = "";
  const plan = state.plan, image = plan.image;
  const w = image.width * image.metersPerPixel, h = image.height * image.metersPerPixel;
  state.extent = { x: image.left, y: -image.top, w, h };

  el("image", { href: `maps/${state.floorId}.png`, x: image.left, y: -image.top, width: w, height: h,
    preserveAspectRatio: "none" }, svg);

  const labels = el("g", {}, svg);
  for (const label of plan.labels) {
    const place = plan.places.find(p => p.name === label.text)
      || plan.places.find(p => p.name.startsWith(label.text + " "));
    const text = el("text", { x: label.x, y: -label.z, class: label.area < 40 ? "label small" : "label" }, labels);
    text.textContent = label.text;
    if (place) {
      text.dataset.place = place.id;
      text.addEventListener("click", e => { e.stopPropagation(); select(place); });
    }
  }

  const amenities = el("g", {}, svg);
  for (const place of plan.places) {
    if (place.kind === "room") continue;
    const p = placePoint(place);
    if (!p) continue;
    const g = el("g", { class: `amenity ${place.kind}`, transform: `translate(${p.x} ${p.y})` }, amenities);
    el("circle", { r: 0.75 }, g);
    el("text", {}, g).textContent = ICONS[place.kind] || "•";
    const title = el("title", {}, g);
    title.textContent = place.name;
    g.addEventListener("click", e => { e.stopPropagation(); select(place); });
  }

  el("g", { id: "route-layer" }, svg);
  el("g", { id: "pin-layer" }, svg);
  drawPins();
}

function drawPins() {
  const layer = $("pin-layer");
  if (!layer) return;
  layer.innerHTML = "";
  document.querySelectorAll(".label.selected").forEach(t => t.classList.remove("selected"));
  if (state.selected) {
    const spot = placeSpot(state.selected);
    if (spot) el("circle", { cx: spot.x, cy: spot.y, r: 2.2, class: "pin-select" }, layer);
    const text = document.querySelector(`.label[data-place="${CSS.escape(state.selected.id)}"]`);
    if (text) text.classList.add("selected");
  }
  if (state.from) {
    const p = placePoint(state.from);
    if (p) el("circle", { cx: p.x, cy: p.y, r: 0.7, class: "pin-start" }, layer);
  }
}

// ---- Pan and zoom ----

function setView(view) {
  state.view = view;
  svg.setAttribute("viewBox", `${view.x} ${view.y} ${view.w} ${view.h}`);
}

function fit() {
  const e = state.extent, pad = 0.04;
  setView({ x: e.x - e.w * pad, y: e.y - e.h * pad, w: e.w * (1 + 2 * pad), h: e.h * (1 + 2 * pad) });
}

// The SVG point under a client position, allowing for preserveAspectRatio's letterboxing.
function toSvg(clientX, clientY) {
  const point = new DOMPoint(clientX, clientY).matrixTransform(svg.getScreenCTM().inverse());
  return { x: point.x, y: point.y };
}

function zoomAt(factor, clientX, clientY) {
  const v = state.view;
  const rect = svg.getBoundingClientRect();
  const at = toSvg(clientX ?? rect.left + rect.width / 2, clientY ?? rect.top + rect.height / 2);
  const max = Math.max(state.extent.w, state.extent.h) * 1.5;
  const w = Math.min(Math.max(v.w * factor, 8), max);
  const k = w / v.w;
  setView({ x: at.x - (at.x - v.x) * k, y: at.y - (at.y - v.y) * k, w, h: v.h * k });
}

function centerOn(point) {
  const v = state.view;
  const w = Math.min(v.w, 60), h = v.h * w / v.w;
  setView({ x: point.x - w / 2, y: point.y - h / 2, w, h });
}

svg.addEventListener("wheel", e => {
  e.preventDefault();
  zoomAt(Math.exp(e.deltaY * 0.0015), e.clientX, e.clientY);
}, { passive: false });

// The map only captures the pointer once it has moved: capturing on pointerdown would send the click to the
// SVG instead of the room label or icon under it, so nothing on the map could be picked.
const pointers = new Map();
let drag = null, pinch = null, suppressClick = false;
svg.addEventListener("pointerdown", e => {
  if (pointers.size === 0) suppressClick = false;
  pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
  if (pointers.size === 1) drag = { start: toSvg(e.clientX, e.clientY), client: { x: e.clientX, y: e.clientY }, moved: false };
  if (pointers.size === 2) {
    const [a, b] = [...pointers.values()];
    pinch = Math.hypot(a.x - b.x, a.y - b.y);
    drag = null;
  }
});
svg.addEventListener("pointermove", e => {
  if (!pointers.has(e.pointerId)) return;
  pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
  if (pinch && pointers.size === 2) {
    const [a, b] = [...pointers.values()];
    const d = Math.hypot(a.x - b.x, a.y - b.y);
    zoomAt(pinch / d, (a.x + b.x) / 2, (a.y + b.y) / 2);
    pinch = d;
  } else if (drag) {
    if (!drag.moved) {
      if (Math.hypot(e.clientX - drag.client.x, e.clientY - drag.client.y) < 4) return;
      drag.moved = true;
      svg.setPointerCapture(e.pointerId);
      svg.classList.add("dragging");
    }
    const now = toSvg(e.clientX, e.clientY);
    setView({ ...state.view, x: state.view.x - (now.x - drag.start.x), y: state.view.y - (now.y - drag.start.y) });
  }
});
function endPointer(e) {
  if (drag && drag.moved) suppressClick = true;
  pointers.delete(e.pointerId);
  if (pointers.size < 2) pinch = null;
  if (pointers.size === 0) { drag = null; svg.classList.remove("dragging"); }
}
svg.addEventListener("pointerup", endPointer);
svg.addEventListener("pointercancel", endPointer);
// A drag that ends over a label isn't a tap on it.
svg.addEventListener("click", e => {
  if (suppressClick) { e.stopPropagation(); e.preventDefault(); }
  suppressClick = false;
}, true);
$("zoom-in").onclick = () => zoomAt(1 / 1.5);
$("zoom-out").onclick = () => zoomAt(1.5);
$("zoom-fit").onclick = fit;

// ---- Places ----

function select(place) {
  state.selected = place;
  const card = $("place");
  card.hidden = !place;
  if (place) {
    $("place-kind").textContent = KIND_NAMES[place.kind] || place.kind;
    $("place-name").textContent = place.name;
    const building = state.buildings.find(b => b.floors.some(f => f.id === state.floorId));
    $("place-detail").textContent = [place.detail, building && building.shortName].filter(Boolean).join(" · ");
    $("go-from").hidden = !(place.doors && place.doors.length);
  }
  drawPins();
}

$("go-from").onclick = () => { state.from = state.selected; updateRoute(); };
$("go-to").onclick = () => { state.to = state.selected; updateRoute(); };
$("route-clear").onclick = () => clearRoute(true);

function clearRoute(redraw) {
  state.from = state.to = null;
  $("route").hidden = true;
  const layer = $("route-layer");
  if (layer) layer.innerHTML = "";
  if (redraw) drawPins();
}

function describe(step, previous) {
  const metres = Math.round(step.distanceM - previous);
  const walk = metres > 0 ? `Walk ${metres} m, then ` : "";
  const turn = {
    Straight: "continue straight", SlightLeft: "bear left", Left: "turn left", SharpLeft: "turn sharp left",
    SlightRight: "bear right", Right: "turn right", SharpRight: "turn sharp right", TurnAround: "turn around",
  }[step.maneuver];
  if (step.maneuver === "Arrive") return metres > 0 ? `Walk ${metres} m to arrive` : "Arrive";
  return walk + (turn || step.maneuver);
}

async function updateRoute() {
  $("route").hidden = false;
  $("route-from").textContent = state.from ? state.from.name : "Pick a start";
  $("route-to").textContent = state.to ? state.to.name : "Pick a destination";
  $("route-summary").textContent = "";
  $("steps").innerHTML = "";
  const layer = $("route-layer");
  layer.innerHTML = "";
  drawPins();
  if (!state.from || !state.to) {
    $("route-summary").textContent = state.from ? "Now pick where you're going." : "Now pick where you're starting.";
    return;
  }
  try {
    const q = new URLSearchParams({ floor: state.floorId, from: state.from.id, to: state.to.id });
    const route = await getJson(`api/route?${q}`);
    const points = route.points.map(p => `${p.x},${-p.z}`).join(" ");
    el("polyline", { points, class: "route-casing" }, layer);
    el("polyline", { points, class: "route-line" }, layer);
    const end = route.points[route.points.length - 1];
    el("circle", { cx: end.x, cy: -end.z, r: 0.7, class: "pin-end" }, layer);

    const minutes = Math.max(1, Math.round(route.lengthM / 1.3 / 60));
    $("route-summary").textContent = `${Math.round(route.lengthM)} m · about ${minutes} min`;
    let previous = 0;
    for (const step of route.steps) {
      const li = document.createElement("li");
      li.textContent = describe(step, previous);
      previous = step.distanceM;
      $("steps").appendChild(li);
    }
    status("");
  } catch (error) {
    status(`No route: ${error.message}`);
  }
}

// ---- Search ----

let searchTimer = 0, searchSeq = 0;
$("search").addEventListener("input", () => {
  clearTimeout(searchTimer);
  searchTimer = setTimeout(search, 200);
});
$("search-form").addEventListener("submit", e => {
  e.preventDefault();
  const first = $("results").querySelector("li");
  if (first) first.click(); else search();
});

async function search() {
  const q = $("search").value.trim();
  const list = $("results");
  const seq = ++searchSeq;
  if (!q) { list.hidden = true; return; }
  try {
    const hits = await getJson(`api/search?${new URLSearchParams({ q, limit: 8 })}`);
    if (seq !== searchSeq) return;
    list.innerHTML = "";
    for (const hit of hits) {
      const li = document.createElement("li");
      li.textContent = hit.name;
      const small = document.createElement("small");
      small.textContent = [hit.detail, hit.building].filter(Boolean).join(" · ");
      li.appendChild(small);
      li.onclick = () => openHit(hit);
      list.appendChild(li);
    }
    if (!hits.length) list.innerHTML = "<li><small>No rooms match.</small></li>";
    list.hidden = false;
  } catch (error) {
    status(error.message);
  }
}

function openHit(hit) {
  $("results").hidden = true;
  $("search").value = hit.name;
  showFloor(hit.floorId, () => {
    const place = state.plan.places.find(p => p.id === hit.placeId);
    if (!place) return;
    select(place);
    const spot = placeSpot(place);
    if (spot) centerOn(spot);
  });
}

// ---- Stats ----

async function loadStats() {
  try {
    const stats = await getJson("api/stats");
    if (!stats.walks) return;
    const parts = [`${stats.walks} test walk${stats.walks === 1 ? "" : "s"} uploaded`];
    const latest = stats.byVersion && stats.byVersion.find(v => v.checkpointErrorMedianM != null);
    if (latest) parts.push(`median position error ${latest.checkpointErrorMedianM.toFixed(1)} m (app ${latest.appVersion})`);
    $("stats").textContent = parts.join(" · ");
  } catch { /* the map works without stats */ }
}

// ---- Start ----

(async () => {
  try {
    await loadBuildings();
    const params = new URLSearchParams(location.search);
    const first = params.get("floor") || $("floor").value;
    await showFloor(first);
    loadStats();
  } catch (error) {
    status(`The API didn't answer: ${error.message}. It may be waking up; reload in a few seconds.`);
  }
})();
