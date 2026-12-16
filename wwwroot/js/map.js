// Публічна мапа на OpenStreetMap (Leaflet): баки, ETA, маршрут до бака, повідомлення, контакти.
// Для гостя: без легенди, без фільтра районів, без списку сміттєвозів на маршруті.
const $ = id => document.getElementById(id);

let map, tripLayerGroup, binLayer = null, binZoomHooked = false;
const BIN_ZOOM = 17;   // від цього масштабу показуємо кожен бак окремо (за його GPS)
let overlays = [], routeOverlays = [];
const siteMarkers = new Map();
let state = null, selectedBin = null, picking = false, drawnKey = '';

// ---------- Фільтр типів відходів ----------
// Порожній набір = «Усі типи» (світяться всі точки). Інакше світяться лише точки з баком обраного(их) типу.
const selTypes = new Set();
const WASTE_COLORS = { Paper: '#1e88e5', Plastic: '#f9a825', Glass: '#2e9d6b', Metal: '#78909c', Organic: '#8d6e63', General: '#455a64' };
const typeOf = b => b.wasteType || 'General';
const binActive = b => selTypes.size === 0 || selTypes.has(typeOf(b));
const typeColor = t => WASTE_COLORS[t] || '#607d8b';
// колір підсвітки: колір типу, якщо обрано рівно один; інакше нейтральний
const glowColor = () => selTypes.size === 1 ? typeColor([...selTypes][0]) : '#2e7d32';

const CENTER = [48.50678, 32.24934]; // Кропивницький (як у OSM-посиланні)
const DEFAULT_ZOOM = 13;

const allBins = () => state.districts.flatMap(d => d.sites.flatMap(s => s.bins.map(b => ({ b, s, d }))));
const findBin = id => allBins().find(x => x.b.binId === id);
const ll = p => [Number(p.lat), Number(p.lng)];

// ---------- Геометрія / маршрути (OSRM, без Google) ----------
function haversineM(a, b) {
  const R = 6371000, rad = x => x * Math.PI / 180;
  const dLat = rad(b[0] - a[0]), dLng = rad(b[1] - a[1]);
  const h = Math.sin(dLat / 2) ** 2 + Math.cos(rad(a[0])) * Math.cos(rad(b[0])) * Math.sin(dLng / 2) ** 2;
  return 2 * R * Math.asin(Math.sqrt(h));
}

const pathLengthM = pts => pts.slice(1).reduce((s, p, i) => s + haversineM(pts[i], p), 0);

const _paths = new Map();
function roadPath(a, b, mode = 'driving') {
  a = ll(a); b = ll(b);
  const key = [mode, a[0], a[1], b[0], b[1]].join(',');
  if (!_paths.has(key)) {
    _paths.set(key, findPath(a, b, mode).catch(() => {
      setTimeout(() => _paths.delete(key), 60000);
      return { points: [a, b], straight: true };
    }));
  }
  return _paths.get(key);
}

async function findPath(a, b, mode) {
  // OSRM: foot через routing.openstreetmap.de, driving — project-osrm
  const base = mode === 'foot'
      ? 'https://routing.openstreetmap.de/routed-foot'
      : 'https://router.project-osrm.org';
  const res = await fetch(
      `${base}/route/v1/driving/${a[1]},${a[0]};${b[1]},${b[0]}?overview=full&geometries=geojson`,
      { signal: AbortSignal.timeout(6000) }
  );
  const data = await res.json();
  if (!data.routes?.length) throw new Error('no route');
  const coords = data.routes[0].geometry.coordinates.map(c => [c[1], c[0]]);
  return { points: [a, ...coords, b], straight: false };
}

// ---------- Маркери ----------
function circleIcon(fill, size = 14, mode = 'normal') {
  // mode: normal | glow (збігається з фільтром) | dim (не збігається)
  let extra = 'box-shadow:0 0 0 1px rgba(0,0,0,.2)', bg = fill, op = 1;
  if (mode === 'glow') extra = `box-shadow:0 0 0 3px ${glowColor()}66,0 0 12px 4px ${glowColor()}aa`;
  if (mode === 'dim') { bg = '#b0b7b3'; op = 0.35; }
  return L.divIcon({
    className: '',
    html: `<span style="display:block;width:${size}px;height:${size}px;border-radius:50%;background:${bg};opacity:${op};border:2.5px solid #fff;${extra}"></span>`,
    iconSize: [size, size],
    iconAnchor: [size / 2, size / 2]
  });
}

function badgeIcon(text, color) {
  const isEmoji = /[^\x00-\x7F]/.test(String(text));
  const fs = isEmoji ? 14 : 11;
  return L.divIcon({
    className: '',
    html: `<span style="display:grid;place-items:center;width:24px;height:24px;border-radius:50%;background:${color};color:#fff;font-weight:800;font-size:${fs}px;border:2px solid #fff;box-shadow:0 1px 3px rgba(0,0,0,.25)">${text}</span>`,
    iconSize: [24, 24],
    iconAnchor: [12, 12]
  });
}

function drawBases(depot, dump) {
  return [
    L.marker(ll(depot), { icon: badgeIcon('Д', '#17231c'), title: 'Депо сміттєвозів', zIndexOffset: 50 }).addTo(map),
    L.marker(ll(dump), { icon: badgeIcon('♻', '#795548'), title: 'Сміттєзвалище', zIndexOffset: 50 }).addTo(map)
  ];
}

function sitePopup(site, district) {
  const thr = state.thresholds;
  const bins = site.bins.filter(binActive).map(b => `
    <div class="bin">
      <div class="bin-head"><span>${esc(wasteName(b.wasteType))} · ${b.volumeCapacity} л</span><b style="color:${fillColor(b.fillLevelPct, thr)}">${Number(b.fillLevelPct).toFixed(0)}%</b></div>
      <div class="fill-bar"><i style="width:${b.fillLevelPct}%;background:${fillColor(b.fillLevelPct, thr)}"></i></div>
      ${b.sensor ? `<div class="sensor">Датчик ${esc(b.sensor.serialNumber)} · заряд ${b.sensor.batteryLevel}%</div>` : ''}
      <button class="btn btn-sm" onclick="selectBin(${b.binId})">Обрати цей бак</button>
    </div>`).join('');
  return `<div class="pop"><h3>${esc(site.address)}</h3><div class="sub">${esc(district.districtName)}</div>${bins || '<div class="sub">Баків немає</div>'}</div>`;
}

function binPopup(b, site, district) {
  const thr = state.thresholds;
  return `<div class="pop"><h3>${esc(site.address)}</h3><div class="sub">${esc(district.districtName)}</div>
    <div class="bin">
      <div class="bin-head"><span>${esc(wasteName(b.wasteType))} · ${b.volumeCapacity} л</span><b style="color:${fillColor(b.fillLevelPct, thr)}">${Number(b.fillLevelPct).toFixed(0)}%</b></div>
      <div class="fill-bar"><i style="width:${b.fillLevelPct}%;background:${fillColor(b.fillLevelPct, thr)}"></i></div>
      <div class="sensor">GPS бака: ${Number(b.lat).toFixed(5)}, ${Number(b.lng).toFixed(5)}</div>
      ${b.sensor ? `<div class="sensor">Датчик ${esc(b.sensor.serialNumber)} · заряд ${b.sensor.batteryLevel}%</div>` : ''}
      <button class="btn btn-sm" onclick="selectBin(${b.binId})">Обрати цей бак</button>
    </div></div>`;
}

function syncBinLayer() {
  if (!map || !binLayer) return;
  const show = map.getZoom() >= BIN_ZOOM;
  if (show && !map.hasLayer(binLayer)) binLayer.addTo(map);
  if (!show && map.hasLayer(binLayer)) map.removeLayer(binLayer);
}

// Баки одного майданчика мають однакові координати. Щоб їх можна було розрізнити й натиснути
// на великому масштабі, розводимо маркери по колу (~6 м) — лише на екрані, у БД координата одна.
function spreadLL(b, i, n) {
  const lat = Number(b.lat), lng = Number(b.lng);
  if (n < 2) return [lat, lng];
  const a = 2 * Math.PI * i / n, r = 6;
  return [lat + r * Math.sin(a) / 111320, lng + r * Math.cos(a) / (111320 * Math.cos(lat * Math.PI / 180))];
}

function renderMap() {
  if (!map) return;
  // Майданчики перемальовуємо лише при змінах, щоб не закривати відкрите вікно
  const key = JSON.stringify([state.districts, state.depot, state.dump, [...selTypes].sort()]);
  if (key === drawnKey) return;
  const first = !drawnKey;
  drawnKey = key;

  overlays.forEach(o => map.removeLayer(o));
  overlays = drawBases(state.depot, state.dump);
  siteMarkers.clear();

  if (binLayer && map.hasLayer(binLayer)) map.removeLayer(binLayer);
  binLayer = L.layerGroup();
  if (!binZoomHooked) { map.on('zoomend', syncBinLayer); binZoomHooked = true; }

  for (const d of state.districts) {
    for (const s of d.sites) {
      const hit = s.bins.filter(binActive);
      const filtering = selTypes.size > 0;
      const matches = hit.length > 0;
      const max = Math.max(0, ...hit.map(b => Number(b.fillLevelPct)));
      const size = 14 + Math.min(s.bins.length, 4) * 2;
      const mode = !filtering ? 'normal' : (matches ? 'glow' : 'dim');
      const m = L.marker(ll(s), {
        icon: circleIcon(fillHex(max, state.thresholds), size, mode),
        title: matches ? `${s.address} — ${max.toFixed(0)}%` : s.address,
        zIndexOffset: mode === 'glow' ? 30 : (mode === 'dim' ? 0 : 10),
        interactive: mode !== 'dim'
      }).addTo(map);
      if (mode !== 'dim') m.bindPopup(() => sitePopup(s, d), { maxWidth: 280 });
      overlays.push(m);
      siteMarkers.set(s.siteId, m);
      s.bins.forEach((b, i) => {
        if (!binActive(b) || b.lat == null || b.lng == null) return;
        L.circleMarker(spreadLL(b, i, s.bins.length), {
          radius: 7, weight: filtering ? 3 : 2, color: filtering ? typeColor(typeOf(b)) : '#fff',
          fillColor: fillHex(Number(b.fillLevelPct), state.thresholds), fillOpacity: 1
        }).bindPopup(() => binPopup(b, s, d), { maxWidth: 260 }).addTo(binLayer);
      });
    }
  }

  syncBinLayer();

  if (first) {
    const bounds = L.latLngBounds([]);
    state.districts.forEach(d => d.sites.forEach(s => bounds.extend(ll(s))));
    bounds.extend(ll(state.depot));
    bounds.extend(ll(state.dump));
    if (bounds.isValid()) map.fitBounds(bounds, { padding: [50, 50] });
  }
}

function renderSidebar() {
  $('binsTotal').textContent = state.binsTotal;
  const sel = $('binSelect');
  if (document.activeElement !== sel) {
    sel.innerHTML = '<option value="">— оберіть бак —</option>' + allBins().filter(({ b }) => binActive(b)).map(({ b, s }) =>
        `<option value="${b.binId}">${esc(s.address)} · ${esc(wasteName(b.wasteType))} (№${b.binId})</option>`).join('');
    sel.value = selectedBin ?? '';
  }
}

// ---------- Найближчі баки для гостя (фільтр за типом + геолокація) ----------
let userPos = null;
const WASTE_ORDER = ['Paper', 'Plastic', 'Glass', 'Metal', 'Organic', 'General'];
const NEAREST_LIMIT = 8;

function binLatLng(b, s) {
  if (b.lat != null && b.lng != null) return [Number(b.lat), Number(b.lng)];
  return ll(s);
}

function fmtDist(m) {
  if (m < 1000) return `${Math.round(m)} м`;
  return `${(m / 1000).toFixed(1)} км`;
}

function fillWasteFilter() {
  const box = $('wasteChips');
  if (!box || !state) return;
  const types = new Set(allBins().map(({ b }) => typeOf(b)));
  const order = [...WASTE_ORDER.filter(t => types.has(t)), ...[...types].filter(t => !WASTE_ORDER.includes(t))];
  for (const t of [...selTypes]) if (!types.has(t)) selTypes.delete(t);
  box.innerHTML =
      `<button type="button" class="waste-chip all${selTypes.size === 0 ? ' on' : ''}" data-type="">Усі типи</button>` +
      order.map(t => `<button type="button" class="waste-chip${selTypes.has(t) ? ' on' : ''}" data-type="${esc(t)}" style="--tc:${typeColor(t)}"><i></i>${esc(wasteName(t))}</button>`).join('');
  box.querySelectorAll('.waste-chip').forEach(el => el.onclick = () => toggleType(el.dataset.type));
}

function toggleType(t) {
  if (!t) selTypes.clear();                       // «Усі типи»
  else if (selTypes.has(t)) selTypes.delete(t);   // зняти вибір
  else selTypes.add(t);
  // якщо обрано всі наявні типи — це те саме, що «Усі»
  const all = new Set(allBins().map(({ b }) => typeOf(b)));
  if (selTypes.size === all.size) selTypes.clear();
  map && map.closePopup();
  fillWasteFilter();
  renderMap();
  renderNearestBins();
}

function renderNearestBins() {
  const box = $('nearestBins');
  const hint = $('nearestHint');
  if (!box) return;
  if (!userPos) {
    box.innerHTML = '';
    if (hint) hint.textContent = 'Дозвольте доступ до геолокації, щоб побачити найближчі баки.';
    return;
  }
  if (hint) hint.textContent = 'Баки від найближчого — оберіть тип у фільтрі вище.';

  const filter = selTypes.size === 1 ? [...selTypes][0] : '';
  const thr = state.thresholds;
  let items = allBins().map(({ b, s, d }) => {
    const pos = binLatLng(b, s);
    return { b, s, d, dist: haversineM(userPos, pos) };
  });
  items = items.filter(x => binActive(x.b));
  items.sort((a, b) => a.dist - b.dist);
  items = items.slice(0, NEAREST_LIMIT);

  if (!items.length) {
    box.innerHTML = '<div class="info-box">Баки не знайдено</div>';
    return;
  }

  box.innerHTML = items.map(({ b, s, dist }) => {
    const pct = Number(b.fillLevelPct);
    const typeLabel = filter ? '' : ` · ${esc(wasteName(b.wasteType))}`;
    return `<button type="button" class="bin-item" data-bin="${b.binId}">
      <span class="addr">${esc(s.address)}</span>
      <span class="pct" style="color:${fillColor(pct, thr)}">${pct.toFixed(0)}%</span>
      <span class="meta">${fmtDist(dist)}${typeLabel} · ${b.volumeCapacity} л</span>
    </button>`;
  }).join('');

  box.querySelectorAll('[data-bin]').forEach(el => {
    el.onclick = () => selectBin(Number(el.dataset.bin));
  });
}

function requestNearest() {
  if (!navigator.geolocation) {
    toast('Браузер не підтримує геолокацію');
    return;
  }
  const btn = $('nearestBtn');
  if (btn) { btn.disabled = true; btn.textContent = 'Визначаємо…'; }
  navigator.geolocation.getCurrentPosition(
      p => {
        userPos = [p.coords.latitude, p.coords.longitude];
        renderNearestBins();
        if (btn) { btn.disabled = false; btn.textContent = 'Оновити місце'; }
        if (map) {
          if (window._meMarker) map.removeLayer(window._meMarker);
          window._meMarker = L.circleMarker(userPos, {
            radius: 8, weight: 3, color: '#1a73e8', fillColor: '#4285f4', fillOpacity: 0.9
          }).addTo(map).bindTooltip('Ви тут', { permanent: false });
        }
      },
      () => {
        toast('Не вдалося визначити місцезнаходження');
        if (btn) { btn.disabled = false; btn.textContent = 'Знайти біля мене'; }
      },
      { enableHighAccuracy: true, timeout: 12000, maximumAge: 30000 }
  );
}

async function renderBinInfo() {
  const found = selectedBin && findBin(selectedBin);
  if (!found) selectedBin = null;
  $('pickStartBtn').disabled = $('myPosBtn').disabled = !found || !map;
  const normal = found && Number(found.b.fillLevelPct) < state.thresholds.fill;
  $('reportBtn').disabled = !normal;
  if (!found) { $('binInfo').textContent = 'Бак не обрано'; return; }
  const id = selectedBin;
  const e = await api.get(`/api/public/bins/${id}/eta`);
  if (id !== selectedBin) return;
  const text = {
    coming: `Приїде через <b>${fmtMin(e.minutes)}</b>`,
    here: '<b>Сміттєвоз зараз біля бака</b>',
    done: 'У цьому рейсі сміття вже забрали',
    skipped: 'У цьому рейсі забрати не вдалося',
    notPlanned: 'Не входить у поточний рейс (заповненість у нормі)',
    noTrip: 'Рейс ще не розпочато, часу прибуття поки немає'
  }[e.state];
  $('binInfo').innerHTML = `<div>${esc(found.s.address)} · заповненість <b style="color:${fillColor(found.b.fillLevelPct, state.thresholds)}">${Number(found.b.fillLevelPct).toFixed(0)}%</b></div>
    <div>${text}</div><div class="muted">${e.driver ? 'Бригада: ' + esc(e.driver) : ''}${normal ? '' : ' · бак уже позначено на вивезення'}</div>`;
}

window.selectBin = function (id) {
  selectedBin = id || null;
  $('binSelect').value = selectedBin ?? '';
  clearRoute();
  const f = selectedBin && findBin(selectedBin);
  if (f && map) {
    map.closePopup();
    map.panTo(ll(f.s));
  }
  renderBinInfo().catch(e => toast(e.message));
};

// ---------- Маршрут від місця до бака ----------
let routeRequest = 0;
function clearRoute() {
  routeRequest++;
  routeOverlays.forEach(o => map.removeLayer(o));
  routeOverlays = [];
  picking = false;
  $('routeInfo').hidden = true;
  $('clearRouteBtn').hidden = true;
  if (map) map.getContainer().style.cursor = '';
}

async function buildRoute(start) {
  const f = findBin(selectedBin);
  if (!f) return;
  clearRoute();
  const mine = routeRequest, mode = $('travelMode').value;
  const path = await roadPath(start, f.s, mode);
  if (mine !== routeRequest) return;
  const latlngs = path.points.map(p => L.latLng(p[0], p[1]));
  routeOverlays = [
    L.polyline(latlngs, { color: '#c2255c', weight: 5, opacity: 0.9 }).addTo(map),
    L.marker(latlngs[0], { icon: badgeIcon('А', '#c2255c'), title: 'Початок', zIndexOffset: 40 }).addTo(map),
    L.marker(latlngs.at(-1), { icon: badgeIcon('Б', '#c2255c'), title: f.s.address, zIndexOffset: 40 }).addTo(map)
  ];
  map.fitBounds(L.latLngBounds(latlngs), { padding: [60, 60] });
  const m = pathLengthM(path.points);
  $('routeInfo').hidden = false;
  $('clearRouteBtn').hidden = false;
  $('routeInfo').innerHTML = `<b>${(m / 1000).toFixed(2)} км · ≈ ${fmtMin(m / 1000 / (mode === 'foot' ? 4.8 : 25) * 60)}</b>
    ${path.straight ? '<div class="muted">Дорожній сервіс недоступний: показано пряму лінію</div>' : ''}`;
}

$('binSelect').onchange = e => selectBin(Number(e.target.value));
$('clearRouteBtn').onclick = clearRoute;
$('pickStartBtn').onclick = () => {
  clearRoute();
  picking = true;
  if (map) map.getContainer().style.cursor = 'crosshair';
  $('routeInfo').hidden = false;
  $('routeInfo').textContent = 'Натисніть на мапі місце, звідки йдете';
};
$('myPosBtn').onclick = () => {
  if (!navigator.geolocation) return toast('Браузер не підтримує геолокацію');
  navigator.geolocation.getCurrentPosition(
      p => buildRoute({ lat: p.coords.latitude, lng: p.coords.longitude }),
      () => toast('Не вдалося визначити місце. Вкажіть його на мапі.'),
      { timeout: 10000 }
  );
};

// ---------- Повідомлення ----------
$('reportBtn').onclick = () => {
  const f = findBin(selectedBin);
  $('reportBin').textContent = `${f.s.address} · ${wasteName(f.b.wasteType)} (№${f.b.binId})`;
  $('reportText').value = ''; $('reportError').textContent = '';
  $('reportModal').hidden = false;
};
$('reportCancel').onclick = () => $('reportModal').hidden = true;
$('reportForm').onsubmit = async e => {
  e.preventDefault();
  try {
    await api.post('/api/public/reports', { binId: selectedBin, comment: $('reportText').value });
    $('reportModal').hidden = true;
    toast('Дякуємо! Диспетчер перевірить повідомлення.');
  } catch (ex) { $('reportError').textContent = ex.message; }
};

async function loadContacts() {
  const c = await api.get('/api/public/contacts');
  $('contacts').innerHTML = `<b>${esc(c.name)}</b>
    <div>☎ <a href="tel:${esc((c.phone || '').replace(/[^+\d]/g, ''))}">${esc(c.phone)}</a></div>
    <div>✉ <a href="mailto:${esc(c.email)}">${esc(c.email)}</a></div>
    <div>${esc(c.address)}</div><div class="muted">${esc(c.hours)}</div>`;
}

async function load() {
  try {
    state = await api.get('/api/public/map');
    renderMap();
    renderSidebar();
    fillWasteFilter();
    if (userPos) renderNearestBins();
    await renderBinInfo();
    $('updated').textContent = 'Оновлено о ' + new Date().toLocaleTimeString('uk-UA');
  } catch (e) {
    $('updated').textContent = 'Не вдалося завантажити дані: ' + e.message;
  }
}

(async () => {
  initHeader('map');
  loadContacts().catch(() => {});

  map = L.map('map', {
    center: CENTER,
    zoom: DEFAULT_ZOOM,
    zoomControl: true
  });
  L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', {
    maxZoom: 19,
    attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a>'
  }).addTo(map);

  map.on('click', e => {
    if (picking) {
      buildRoute({ lat: e.latlng.lat, lng: e.latlng.lng });
    }
  });

  const nearestBtn = $('nearestBtn');
  if (nearestBtn) nearestBtn.onclick = requestNearest;

  await load();
  setInterval(load, 4000);
})();