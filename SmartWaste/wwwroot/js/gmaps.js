// Підключення Google Maps JavaScript API та спільні допоміжні функції.
// Ключ береться з сервера (appsettings.json → GoogleMaps:ApiKey), щоб не вшивати його в HTML.
let _gmapsPromise = null;

function loadGoogleMaps() {
  if (_gmapsPromise) return _gmapsPromise;
  _gmapsPromise = (async () => {
    const cfg = await api.get('/api/public/config');
    if (!cfg.googleMapsKey) {
      console.warn('GoogleMaps:ApiKey не вказано в appsettings.json — мапа працюватиме з позначкою "for development purposes only".');
    }
    await new Promise((resolve, reject) => {
      window.__gmapsReady = resolve;
      const s = document.createElement('script');
      s.src = 'https://maps.googleapis.com/maps/api/js?v=weekly&language=uk&region=UA&callback=__gmapsReady'
        + (cfg.googleMapsKey ? '&key=' + encodeURIComponent(cfg.googleMapsKey) : '');
      s.async = true;
      s.onerror = () => reject(new Error('Не вдалося завантажити Google Maps'));
      document.head.appendChild(s);
    });
    return cfg;
  })();
  return _gmapsPromise;
}

// Допомога, якщо Google відхилив ключ (помилка авторизації)
window.gm_authFailure = () => {
  document.querySelectorAll('#map, #routeMap').forEach(el => {
    el.insertAdjacentHTML('afterbegin',
      '<div style="position:absolute;z-index:5;left:12px;right:12px;top:12px;background:#fff;border:1px solid #cf3434;color:#cf3434;padding:10px 12px;border-radius:8px;font-size:13.5px">' +
      'Google Maps відхилив ключ API. Перевірте GoogleMaps:ApiKey, увімкнений Maps JavaScript API і оплату в Google Cloud.</div>');
  });
};

const GM_MAP_OPTIONS = {
  center: { lat: 48.51, lng: 32.26 }, zoom: 13,
  mapTypeControl: true, streetViewControl: false, fullscreenControl: true, clickableIcons: false
};

// Пунктирна лінія (у Google Maps пунктир робиться через повторювані символи)
function gmDashedLine(map, path, color, weight = 4) {
  return new google.maps.Polyline({
    map, path, strokeOpacity: 0, geodesic: false,
    icons: [{
      icon: { path: 'M 0,-1 0,1', strokeOpacity: 0.9, strokeColor: color, strokeWeight: weight, scale: 1 },
      offset: '0', repeat: '16px'
    }]
  });
}

// Маркер із цифрою (номер зупинки) або літерою (депо)
function gmBadge(map, position, text, color, title, shiftUpRight = true) {
  return new google.maps.Marker({
    map, position, title, zIndex: 50,
    label: { text: String(text), color: '#fff', fontWeight: '800', fontSize: '11px' },
    icon: {
      path: google.maps.SymbolPath.CIRCLE, scale: 11,
      fillColor: color, fillOpacity: 1, strokeColor: '#fff', strokeWeight: 2,
      anchor: shiftUpRight ? new google.maps.Point(-1.4, 1.4) : new google.maps.Point(0, 0)
    }
  });
}

function gmDistanceM(a, b) {
  const R = 6371000, rad = x => x * Math.PI / 180;
  const dLat = rad(b.lat - a.lat), dLng = rad(b.lng - a.lng);
  const h = Math.sin(dLat / 2) ** 2 + Math.cos(rad(a.lat)) * Math.cos(rad(b.lat)) * Math.sin(dLng / 2) ** 2;
  return 2 * R * Math.asin(Math.sqrt(h));
}

// ---------- Дороги ----------
const ll = p => ({ lat: Number(p.lat), lng: Number(p.lng) });
const _paths = new Map();

// Шлях по вулицях: спершу Google Directions, потім OSRM, в крайньому разі пряма лінія.
function roadPath(a, b, mode = 'driving') {
  a = ll(a); b = ll(b);
  const key = [mode, a.lat, a.lng, b.lat, b.lng].join(',');
  if (!_paths.has(key)) _paths.set(key, findPath(a, b, mode).catch(() => {
    setTimeout(() => _paths.delete(key), 60000); // згодом спробуємо ще раз
    return { points: [a, b], straight: true };
  }));
  return _paths.get(key);
}

let _googleDirectionsFailed = false;
async function findPath(a, b, mode) {
  if (!_googleDirectionsFailed && google.maps.DirectionsService) {
    try {
      const r = await new google.maps.DirectionsService().route({
        origin: a, destination: b, travelMode: mode === 'foot' ? 'WALKING' : 'DRIVING'
      });
      return { points: r.routes[0].overview_path.map(p => ({ lat: p.lat(), lng: p.lng() })) };
    } catch { _googleDirectionsFailed = true; }
  }
  const base = mode === 'foot' ? 'https://routing.openstreetmap.de/routed-foot' : 'https://router.project-osrm.org';
  const res = await fetch(`${base}/route/v1/driving/${a.lng},${a.lat};${b.lng},${b.lat}?overview=full&geometries=geojson`,
    { signal: AbortSignal.timeout(6000) });
  const data = await res.json();
  return { points: [a, ...data.routes[0].geometry.coordinates.map(c => ({ lat: c[1], lng: c[0] })), b] };
}

const pathLengthM = pts => pts.slice(1).reduce((s, p, i) => s + gmDistanceM(pts[i], p), 0);

// Ділить шлях у точці, що відповідає частці пройденої відстані
function splitPath(pts, fraction) {
  let left = pathLengthM(pts) * fraction;
  for (let i = 1; i < pts.length; i++) {
    const d = gmDistanceM(pts[i - 1], pts[i]);
    if (d >= left && d > 0) {
      const k = left / d;
      const at = { lat: pts[i - 1].lat + (pts[i].lat - pts[i - 1].lat) * k, lng: pts[i - 1].lng + (pts[i].lng - pts[i - 1].lng) * k };
      return { at, done: [...pts.slice(0, i), at], rest: [at, ...pts.slice(i)] };
    }
    left -= d;
  }
  return { at: pts.at(-1), done: pts, rest: [pts.at(-1)] };
}

// Сміттєвози: синя лінія попереду, сіра — пройдений відрізок
function createTripLayer(map, onTruckClick) {
  let items = [], generation = 0;
  return async function draw(trips, depot, dump) {
    const mine = ++generation;
    const prepared = await Promise.all(trips.map(async t => {
      const open = t.stops.filter(s => s.status === 'Pending' || s.status === 'Arrived');
      if (!open.length) return null;
      const leg = splitPath((await roadPath(t.from, open[0])).points, t.progress);
      const next = await Promise.all(open.slice(1).map((s, i) => roadPath(open[i], s)));
      return { t, open, leg, ahead: [...leg.rest, ...next.flatMap(p => p.points)] };
    }));
    if (mine !== generation) return; // уже є свіжіші дані
    items.forEach(o => o.setMap(null));
    items = [];
    for (const p of prepared.filter(Boolean)) {
      items.push(new google.maps.Polyline({ map, path: p.leg.done, strokeColor: '#8a949c', strokeWeight: 5, strokeOpacity: .7, zIndex: 3 }));
      items.push(new google.maps.Polyline({ map, path: p.ahead, strokeColor: '#1a73e8', strokeWeight: 6, strokeOpacity: .85, zIndex: 4 }));
      p.open.filter(s => s.kind === 'Site').forEach(s => items.push(gmBadge(map, ll(s), s.sequenceOrder, '#1a73e8',
        `${s.sequenceOrder}. ${s.title} · через ${fmtMin(s.etaMinutes)}`)));
      const truck = gmBadge(map, p.leg.at, '🚛', '#0b57d0', `Сміттєвоз ${p.t.licensePlate}`, false);
      truck.setZIndex?.(100);
      if (onTruckClick) truck.addListener('click', () => onTruckClick(p.t, truck));
      items.push(truck);
    }
  };
}

// Депо та сміттєзвалище
function drawBases(map, depot, dump) {
  return [
    gmBadge(map, depot, 'Д', '#17231c', 'Депо сміттєвозів', false),
    gmBadge(map, dump, '♻', '#795548', 'Сміттєзвалище: тут закінчується збір', false)
  ];
}

function tripSummary(t) {
  const cur = t.stops.find(s => s.status === 'Pending' || s.status === 'Arrived');
  if (!cur) return 'Рейс завершується';
  return cur.status === 'Arrived' ? `На зупинці: ${cur.title}` : `Їде: ${cur.title} · ${fmtMin(cur.etaMinutes)}`;
}
