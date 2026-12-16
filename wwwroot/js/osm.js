// Спільні функції мапи на OpenStreetMap (Leaflet) + маршрутизація OSRM.
// Замінює gmaps.js для публічної мапи, рейсів і вибору координат у адмінці.

const OSM_CENTER = [48.50678, 32.24934];
const OSM_DEFAULT_ZOOM = 13;

function osmTileLayer() {
  return L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', {
    maxZoom: 19,
    attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a>'
  });
}

function osmMap(el, opts = {}) {
  const map = L.map(el, {
    center: opts.center || OSM_CENTER,
    zoom: opts.zoom ?? OSM_DEFAULT_ZOOM,
    zoomControl: true
  });
  osmTileLayer().addTo(map);
  return map;
}

const ll = p => ({ lat: Number(p.lat ?? p[0]), lng: Number(p.lng ?? p[1]) });
const latLng = p => L.latLng(Number(p.lat ?? p[0]), Number(p.lng ?? p[1]));

function haversineM(a, b) {
  a = ll(a); b = ll(b);
  const R = 6371000, rad = x => x * Math.PI / 180;
  const dLat = rad(b.lat - a.lat), dLng = rad(b.lng - a.lng);
  const h = Math.sin(dLat / 2) ** 2 + Math.cos(rad(a.lat)) * Math.cos(rad(b.lat)) * Math.sin(dLng / 2) ** 2;
  return 2 * R * Math.asin(Math.sqrt(h));
}

const pathLengthM = pts => {
  const arr = pts.map(p => ll(p));
  return arr.slice(1).reduce((s, p, i) => s + haversineM(arr[i], p), 0);
};

const _paths = new Map();
function roadPath(a, b, mode = 'driving') {
  a = ll(a); b = ll(b);
  const key = [mode, a.lat, a.lng, b.lat, b.lng].join(',');
  if (!_paths.has(key)) {
    _paths.set(key, findPath(a, b, mode).catch(() => {
      setTimeout(() => _paths.delete(key), 60000);
      return { points: [a, b], straight: true };
    }));
  }
  return _paths.get(key);
}

async function findPath(a, b, mode) {
  const base = mode === 'foot'
    ? 'https://routing.openstreetmap.de/routed-foot'
    : 'https://router.project-osrm.org';
  const res = await fetch(
    `${base}/route/v1/driving/${a.lng},${a.lat};${b.lng},${b.lat}?overview=full&geometries=geojson`,
    { signal: AbortSignal.timeout(6000) }
  );
  const data = await res.json();
  if (!data.routes?.length) throw new Error('no route');
  const coords = data.routes[0].geometry.coordinates.map(c => ({ lat: c[1], lng: c[0] }));
  return { points: [a, ...coords, b], straight: false };
}

function splitPath(pts, fraction) {
  const arr = pts.map(p => ll(p));
  let left = pathLengthM(arr) * fraction;
  for (let i = 1; i < arr.length; i++) {
    const d = haversineM(arr[i - 1], arr[i]);
    if (d >= left && d > 0) {
      const k = left / d;
      const at = {
        lat: arr[i - 1].lat + (arr[i].lat - arr[i - 1].lat) * k,
        lng: arr[i - 1].lng + (arr[i].lng - arr[i - 1].lng) * k
      };
      return { at, done: [...arr.slice(0, i), at], rest: [at, ...arr.slice(i)] };
    }
    left -= d;
  }
  return { at: arr.at(-1), done: arr, rest: [arr.at(-1)] };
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

function circleIcon(fill, size = 14) {
  return L.divIcon({
    className: '',
    html: `<span style="display:block;width:${size}px;height:${size}px;border-radius:50%;background:${fill};border:2.5px solid #fff;box-shadow:0 0 0 1px rgba(0,0,0,.2)"></span>`,
    iconSize: [size, size],
    iconAnchor: [size / 2, size / 2]
  });
}

function osmBadge(map, position, text, color, title) {
  return L.marker(latLng(position), {
    icon: badgeIcon(text, color),
    title: title || '',
    zIndexOffset: 50
  }).addTo(map);
}

function drawBases(map, depot, dump) {
  return [
    osmBadge(map, depot, 'Д', '#17231c', 'Депо сміттєвозів'),
    osmBadge(map, dump, '♻', '#795548', 'Сміттєзвалище: тут закінчується збір')
  ];
}

// ---------- Рух бригад ----------
// Бригада їде по дорожній геометрії (OSRM) і рухається плавно: між опитуваннями сервера
// позиція інтерполюється кадр за кадром. Сірим показано вже пройдений шлях (усі підтверджені
// зупинки + частина поточного плеча), синім — те, що попереду.

function prepPath(points) {
  const pts = points.map(ll);
  const cum = [0];
  for (let i = 1; i < pts.length; i++) cum.push(cum[i - 1] + haversineM(pts[i - 1], pts[i]));
  return { pts, cum, total: cum[cum.length - 1] || 0 };
}

// Точка на відстані frac (0..1) довжини шляху; idx — перша вершина після неї
function pointAt(pp, frac) {
  const { pts, cum, total } = pp;
  if (pts.length < 2 || total === 0) return { at: pts[0], idx: 1 };
  const d = Math.min(Math.max(frac, 0), 1) * total;
  let lo = 1, hi = pts.length - 1;
  while (lo < hi) { const mid = (lo + hi) >> 1; if (cum[mid] >= d) hi = mid; else lo = mid + 1; }
  const seg = cum[lo] - cum[lo - 1];
  const k = seg > 0 ? (d - cum[lo - 1]) / seg : 0;
  const a = pts[lo - 1], c = pts[lo];
  return { at: { lat: a.lat + (c.lat - a.lat) * k, lng: a.lng + (c.lng - a.lng) * k }, idx: lo };
}

// Індекс вершини шляху, з якої починається «те, що попереду», для реальної GPS-точки
function aheadIndex(pts, pos) {
  let best = 0, bd = Infinity;
  for (let i = 0; i < pts.length; i++) {
    const d = haversineM(pts[i], pos);
    if (d < bd) { bd = d; best = i; }
  }
  if (best < pts.length - 1 && haversineM(pos, pts[best + 1]) < haversineM(pts[best], pts[best + 1])) best++;
  return best;
}

function truckIcon(label, live) {
  return L.divIcon({
    className: '',
    html: `<div class="truck ${live ? 'live' : ''}"><span class="truck-ico">🚛</span><span class="truck-lbl">${esc(label)}</span></div>`,
    iconSize: [34, 34],
    iconAnchor: [17, 17]
  });
}

function createTripLayer(map) {
  const crews = new Map();        // tripId -> стан відображення бригади
  let generation = 0, raf = 0, followId = null, lastFollow = 0;
  const lerp = (a, b, k) => a + (b - a) * k;

  async function prepare(t, depot) {
    const open = t.stops.filter(s => s.status === 'Pending' || s.status === 'Arrived');
    if (!open.length) return null;
    const target = open[0];
    const visited = t.stops.filter(s => s.status === 'Done' || s.status === 'Skipped')
      .sort((a, b) => a.sequenceOrder - b.sequenceOrder);
    const chain = [ll(depot), ...visited.map(ll)];
    if (haversineM(chain.at(-1), t.from) > 30) chain.push(ll(t.from));
    const [past, leg, tail] = await Promise.all([
      Promise.all(chain.slice(1).map((p, i) => roadPath(chain[i], p))),
      roadPath(t.from, target),
      Promise.all(open.slice(1).map((s, i) => roadPath(open[i], s)))
    ]);
    return {
      open, target,
      past: past.flatMap(p => p.points),
      leg: prepPath(leg.points),
      tail: tail.flatMap(p => p.points)
    };
  }

  function popupHtml(c) {
    const t = c.t, cur = c.prep.target;
    const pct = c.mode === 'sim' && c.p != null && cur.status === 'Pending'
      ? ` · ${Math.round(c.p * 100)}% шляху` : '';
    return `<b>${esc(t.driver || 'Водій')}</b>${t.loader ? '<br>Вантажник: ' + esc(t.loader) : ''}
      <br>${cur.status === 'Arrived' ? 'На зупинці' : 'Їде'}: ${esc(cur.title)}${cur.status === 'Pending' ? ' · ' + fmtMin(cur.etaMinutes) : ''}${pct}
      <br><span class="muted">${t.live ? 'GPS наживо' : 'позиція симулюється по дорозі'}</span>`;
  }

  function badges(c) {
    const sig = c.prep.open.map(s => `${s.stopId}:${s.status}:${Math.round(s.etaMinutes ?? 0)}`).join('|');
    if (sig === c.badgeSig) return;
    c.badgeSig = sig;
    c.badgeItems.forEach(o => map.removeLayer(o));
    c.badgeItems = c.prep.open.filter(s => s.kind === 'Site').map(s =>
      osmBadge(map, s, s.sequenceOrder, '#1a73e8', `${s.sequenceOrder}. ${s.title} · через ${fmtMin(s.etaMinutes)}`));
  }

  // Оцінка швидкості прогресу (1/мс) за eta або за зміною progress між опитуваннями
  function estimateRate(t, prevP, prevAt) {
    const etaMin = t.stops?.find(s => s.status === 'Pending')?.etaMinutes;
    if (etaMin != null && etaMin > 0.05 && (t.progress ?? 0) < 1) {
      const left = 1 - (t.progress ?? 0);
      return left / (etaMin * 60 * 1000); // частка шляху на мс
    }
    if (prevP != null && prevAt != null && t.progress != null) {
      const dp = t.progress - prevP;
      const dt = performance.now() - prevAt;
      if (dp > 0.001 && dt > 200) return dp / dt;
    }
    // запасний варіант: ~2 хв на плече
    return 1 / (2 * 60 * 1000);
  }

  function apply(t, prep) {
    let c = crews.get(t.tripId);
    const mode = t.live ? 'live' : 'sim';
    const now = performance.now();
    if (!c) {
      c = {
        mode, legKey: null, anim: null, badgeItems: [], badgeSig: '', liveTrail: [], lastUpdate: now,
        rate: 0, serverP: 0, lastFrame: now,
        doneLine: L.polyline([], { color: '#8a949c', weight: 5, opacity: 0.75 }).addTo(map),
        aheadLine: L.polyline([], { color: '#1a73e8', weight: 6, opacity: 0.85 }).addTo(map),
        trailLine: L.polyline([], { color: '#e67700', weight: 3, opacity: 0.55, dashArray: '6 8' }).addTo(map),
        marker: L.marker(latLng(t.position), { icon: truckIcon(t.driver || 'Бригада', t.live), zIndexOffset: 100 }).addTo(map)
      };
      c.marker.bindPopup(() => popupHtml(c));
      crews.set(t.tripId, c);
    }
    const prevP = c.serverP;
    const prevAt = c.lastUpdate;
    const pollDt = Math.max(400, now - c.lastUpdate);
    // Плавна інтерполяція між опитуваннями: тривалість ≈ інтервал опитування
    const dur = Math.min(3500, Math.max(900, pollDt * 0.95));
    c.lastUpdate = now;
    c.t = t; c.prep = prep;

    const legKey = `${t.from.lat},${t.from.lng}>${prep.target.stopId}`;
    const snap = c.legKey !== legKey || c.mode !== mode;
    if (c.mode !== mode || snap) c.marker.setIcon(truckIcon(t.driver || 'Бригада', t.live));
    if (c.legKey !== legKey) { c.liveTrail = []; c.p = null; }
    c.legKey = legKey; c.mode = mode;
    c.leg = prep.leg;

    if (mode === 'sim') {
      const to = Math.min(0.999, t.progress ?? 0);
      // якщо клієнт уже «забіг» вперед за рахунок екстраполяції — не відкочуємо назад
      const from = snap || c.p == null ? to : Math.min(c.p, to + 0.02);
      const startFrom = (c.p != null && !snap && c.p > to) ? c.p : from;
      c.serverP = to;
      c.rate = estimateRate(t, prevP, prevAt);
      c.p = startFrom;
      c.anim = { t0: now, dur, from: startFrom, to: Math.max(startFrom, to), coast: true };
    } else {
      const to = ll(t.position);
      const from = snap || !c.pos ? to : c.pos;
      c.pos = from;
      if (!c.liveTrail.length || haversineM(c.liveTrail.at(-1), to) > 8) c.liveTrail.push(to);
      // обмежуємо хвіст GPS, щоб не роздувати лінію
      if (c.liveTrail.length > 80) c.liveTrail = c.liveTrail.slice(-80);
      c.liveRest = prep.leg.pts.slice(aheadIndex(prep.leg.pts, to));
      c.anim = { t0: now, dur, from, to, coast: false };
    }
    badges(c);
    if (c.marker.isPopupOpen()) c.marker.setPopupContent(popupHtml(c));
  }

  function frame(now) {
    raf = 0;
    if (!crews.size) return;
    for (const [id, c] of crews) {
      if (!c.anim && c.mode !== 'sim') continue;
      let pos, done, ahead;
      if (c.mode === 'sim' && c.leg) {
        // 1) інтерполяція до останнього server progress
        // 2) далі — плавний «coast» за оціненою швидкістю, щоб не завмирати між опитуваннями
        if (c.anim) {
          const k = Math.min(1, (now - c.anim.t0) / Math.max(1, c.anim.dur));
          c.p = lerp(c.anim.from, c.anim.to, k);
          if (k >= 1 && c.anim.coast && c.rate > 0 && c.p < 0.995) {
            // продовжуємо рух до наступного оновлення з сервера
            const dt = now - (c.lastFrame || now);
            c.p = Math.min(0.995, c.p + c.rate * dt);
            c.anim = { t0: now, dur: 1000, from: c.p, to: c.p, coast: true };
          }
        } else if (c.rate > 0 && c.p != null && c.p < 0.995) {
          const dt = now - (c.lastFrame || now);
          c.p = Math.min(0.995, c.p + c.rate * dt);
        }
        c.lastFrame = now;
        const s = pointAt(c.leg, c.p ?? 0);
        pos = s.at;
        done = [...c.prep.past, ...c.leg.pts.slice(0, s.idx), s.at];
        ahead = [s.at, ...c.leg.pts.slice(s.idx), ...c.prep.tail];
        // помаранчевий «слід» поточного плеча — вже пройдена частина дороги
        if (c.trailLine) c.trailLine.setLatLngs(c.leg.pts.slice(0, s.idx).concat([s.at]).map(latLng));
      } else if (c.anim) {
        const k = Math.min(1, (now - c.anim.t0) / Math.max(1, c.anim.dur));
        const f = c.anim.from, to = c.anim.to;
        pos = { lat: lerp(f.lat, to.lat, k), lng: lerp(f.lng, to.lng, k) };
        c.pos = pos;
        done = [...c.prep.past, ...c.liveTrail, pos];
        ahead = [pos, ...(c.liveRest || []), ...c.prep.tail];
        if (c.trailLine) c.trailLine.setLatLngs(c.liveTrail.map(latLng));
      } else {
        continue;
      }
      c.marker.setLatLng(pos);
      c.doneLine.setLatLngs(done.map(latLng));
      c.aheadLine.setLatLngs(ahead.map(latLng));
      if (followId === id && now - lastFollow > 120) {
        lastFollow = now;
        map.setView(pos, map.getZoom(), { animate: false });
      }
      if (c.marker.isPopupOpen() && now - (c.lastPopup || 0) > 800) {
        c.lastPopup = now;
        c.marker.setPopupContent(popupHtml(c));
      }
    }
    raf = requestAnimationFrame(frame);
  }
  const kick = () => { if (!raf) raf = requestAnimationFrame(frame); };

  function drop(c) {
    [c.doneLine, c.aheadLine, c.trailLine, c.marker, ...c.badgeItems].filter(Boolean).forEach(o => map.removeLayer(o));
  }

  async function draw(trips, depot, dump) {
    const mine = ++generation;
    const prepared = await Promise.all(trips.map(async t => [t, await prepare(t, depot)]));
    if (mine !== generation) return;
    const seen = new Set();
    for (const [t, prep] of prepared) {
      if (!prep) continue;
      seen.add(t.tripId);
      apply(t, prep);
    }
    for (const [id, c] of [...crews]) if (!seen.has(id)) { drop(c); crews.delete(id); if (followId === id) followId = null; }
    kick();
  }

  draw.focus = id => {
    const c = crews.get(id);
    if (!c) return;
    map.setView(c.marker.getLatLng(), Math.max(map.getZoom(), 15), { animate: true });
    c.marker.openPopup();
  };
  draw.follow = id => { followId = id; };
  return draw;
}

function tripSummary(t) {
  const cur = t.stops.find(s => s.status === 'Pending' || s.status === 'Arrived');
  if (!cur) return 'Рейс завершується';
  return cur.status === 'Arrived' ? `На зупинці: ${cur.title}` : `Їде: ${cur.title} · ${fmtMin(cur.etaMinutes)}`;
}
