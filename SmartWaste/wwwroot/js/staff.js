// Робочий кабінет працівника (маршрутні листи без сміттєвозів)
const $ = id => document.getElementById(id);
let me = null, canDispatch = false, users = [];
let tab = 'city';
let gpsWatch = null;

const iso = d => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
const fail = e => { if (e.status === 401) location.href = '/login.html'; else toast(e.message); };
const table = (head, rows, empty) => rows.length
  ? `<table><thead><tr>${head.map(h => `<th>${h}</th>`).join('')}</tr></thead><tbody>${rows.join('')}</tbody></table>`
  : `<div class="empty">${empty}</div>`;

function openForm(title, fields, onSave, onDelete, afterOpen) {
  $('modalTitle').textContent = title;
  $('modalFields').innerHTML = fields.map(f => `
    <div class="field"><label for="m_${f.name}">${f.label}</label>${f.options
      ? `<select id="m_${f.name}">${f.options.map(([v, t]) => `<option value="${esc(v)}" ${String(v) === String(f.value ?? '') ? 'selected' : ''}>${esc(t)}</option>`).join('')}</select>`
      : `<input id="m_${f.name}" type="${f.type || 'text'}" value="${esc(f.value)}" ${f.required ? 'required' : ''} ${f.type === 'number' ? 'step="any"' : ''} ${f.type === 'password' ? 'autocomplete="new-password"' : ''}>`}</div>`).join('');
  $('modalError').textContent = '';
  $('pickMap').hidden = true;
  $('modalDelete').hidden = !onDelete;
  const run = async action => {
    try { await action(); $('modal').hidden = true; toast('Збережено'); refresh(); }
    catch (ex) { $('modalError').textContent = ex.message; }
  };
  $('modalForm').onsubmit = e => {
    e.preventDefault();
    run(() => onSave(Object.fromEntries(fields.map(f => [f.name, $('m_' + f.name).value]))));
  };
  $('modalDelete').onclick = () => { if (confirm('Видалити?')) run(onDelete); };
  $('modal').hidden = false;
  afterOpen?.();
}
$('modalCancel').onclick = () => $('modal').hidden = true;

$('passwordBtn').onclick = () => openForm('Зміна пароля', [
  { name: 'oldPassword', label: 'Поточний пароль', type: 'password', required: true },
  { name: 'newPassword', label: 'Новий пароль (від 6 символів)', type: 'password', required: true }
], v => api.post('/api/auth/password', v));

document.querySelectorAll('.tabs button').forEach(b => b.onclick = () => openTab(b.dataset.tab));
function openTab(name) {
  tab = name;
  document.querySelectorAll('.tabs button').forEach(b => b.classList.toggle('active', b.dataset.tab === name));
  document.querySelectorAll('.tab-panel').forEach(p => p.hidden = p.id !== 'tab-' + name);
  refresh();
}
function refresh() {
  ({ city: loadCity, calendar: loadCalendar, trips: loadTrips, workers: loadWorkers, alerts: loadAlerts, admin: () => loadAdmin() })[tab]().catch(fail);
}

async function loadCity() {
  const [s, m] = await Promise.all([api.get('/api/staff/stats'), api.get('/api/public/map')]);
  $('cityStats').innerHTML = [
    [s.bins, 'баків під контролем'], [s.avgFill + '%', 'середня заповненість'], [s.needCollection, 'потребують вивезення'],
    [s.critical, 'критично заповнені'], [s.crewsOnRoute, 'бригад у рейсі'], [s.newReports, 'нових повідомлень'],
    [s.sites, 'майданчиків'], [s.districts, 'районів']
  ].map(([v, t]) => `<div class="card kpi"><b>${v}</b><span>${t}</span></div>`).join('');
  const rows = m.districts.flatMap(d => d.sites.flatMap(x => x.bins.map(b => ({ b, x, d }))))
    .sort((a, b) => b.b.fillLevelPct - a.b.fillLevelPct).slice(0, 10)
    .map(({ b, x, d }) => `<tr><td>${esc(x.address)}</td><td>${esc(d.districtName)}</td><td>${esc(wasteName(b.wasteType))}</td>
      <td class="num" style="color:${fillColor(b.fillLevelPct, m.thresholds)};font-weight:800">${Number(b.fillLevelPct).toFixed(0)}%</td></tr>`);
  $('topBins').innerHTML = table(['Адреса', 'Район', 'Тип', 'Заповн.'], rows, 'Немає даних');
}

let month = new Date(new Date().getFullYear(), new Date().getMonth(), 1);
let calRequest = 0;
async function loadCalendar() {
  const mine = ++calRequest;
  const start = new Date(month);
  start.setDate(1 - (month.getDay() + 6) % 7);
  const last = new Date(month.getFullYear(), month.getMonth() + 1, 0);
  const count = Math.ceil(((month.getDay() + 6) % 7 + last.getDate()) / 7) * 7;
  const days = [...Array(count)].map((_, i) => new Date(start.getFullYear(), start.getMonth(), start.getDate() + i));
  const userId = $('calUser').value;
  const [items, tripData] = await Promise.all([
    api.get(`/api/staff/schedules?from=${iso(days[0])}&to=${iso(days.at(-1))}${userId ? '&userId=' + userId : ''}`),
    api.get(`/api/staff/calendar/trips?from=${iso(days[0])}&to=${iso(days.at(-1))}`)
  ]);
  if (mine !== calRequest) return;
  const tripsByDay = {};
  tripData.items.forEach(t => (tripsByDay[t.date] ||= []).push(t));
  calCtx = { items, tripsByDay, team: canDispatch && !userId };
  const ym = `${month.getFullYear()}-${String(month.getMonth() + 1).padStart(2, '0')}`;
  const monthTrips = tripData.items.filter(t => t.date.startsWith(ym));
  renderCalSummary(monthTrips);
  renderHistory(monthTrips);
  const team = canDispatch && !userId;
  $('monthName').textContent = month.toLocaleDateString('uk-UA', { month: 'long', year: 'numeric' });
  const today = iso(new Date());
  $('calendar').innerHTML = ['Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Нд'].map(d => `<div class="cal-head">${d}</div>`).join('') +
    days.map(d => {
      const ds = iso(d);
      const dayItems = items.filter(s => s.workDate === ds);
      return `<div class="cal-day ${d.getMonth() !== month.getMonth() ? 'other' : ''} ${ds === today ? 'today' : ''} ${ds === selectedDay ? 'selected' : ''}" data-date="${ds}">
        <div class="cal-num">${d.getDate()}</div>
        ${(tripsByDay[ds] || []).length ? `<small class="cal-trip">${tripsByDay[ds].length} рейс · ${nf(tripsByDay[ds].reduce((a, t) => a + Number(t.distanceKm), 0))} км</small>` : ''}
        ${dayItems.map(s => `
          <button class="shift st-${s.status}" data-id="${s.scheduleId}">${team ? esc(s.fullName.split(' ')[0]) + ' · ' : ''}${s.shiftStart}–${s.shiftEnd}</button>`).join('')}
      </div>`;
    }).join('');
  $('calendar').querySelectorAll('.shift').forEach(b => b.onclick = e => {
    e.stopPropagation();
    const s = items.find(x => x.scheduleId === Number(b.dataset.id));
    editShift(s);
  });
  $('calendar').querySelectorAll('.cal-day').forEach(c => c.onclick = () => showDay(c.dataset.date, true));
  if (selectedDay) showDay(selectedDay); else $('dayPanel').hidden = true;
}

// ---------- Календар: хто на зміні + підсумки рейсів та економія ----------
let calCtx = null, selectedDay = null;
const nf = v => v == null ? '—' : Number(v).toFixed(1).replace('.', ',');
const savedHtml = (v, unit) => v == null ? '—'
  : Number(v) >= 0 ? `<span class="save-pos">${nf(v)} ${unit}</span>` : `<span class="save-neg">−${nf(-v)} ${unit} (перевитрата)</span>`;

function renderCalSummary(trips) {
  const cmp = trips.filter(t => t.savedKm != null);
  const sum = (arr, f) => arr.reduce((a, t) => a + Number(f(t) ?? 0), 0);
  const zero = !trips.length;
  const sKm = sum(cmp, t => t.savedKm), sMin = sum(cmp, t => t.savedMin);
  const min0 = m => m < 0.5 ? '0 хв' : fmtMin(m);
  const cards = [
    [trips.length, 'рейсів за місяць'],
    [zero ? '0 км' : nf(sum(trips, t => t.distanceKm)) + ' км', 'проїхано'],
    [sum(trips, t => t.stopsVisited), 'точок вивезено'],
    [min0(sum(trips, t => t.durationMin)), 'час у рейсах'],
    [zero ? '0 км' : cmp.length ? nf(Math.abs(sKm)) + ' км' : '—', sKm < 0 ? 'перевитрата кілометражу' : 'економія кілометражу'],
    [zero ? '0 хв' : cmp.length ? min0(Math.abs(sMin)) : '—', sMin < 0 ? 'перевитрата часу' : 'економія часу']
  ];
  $('calSummary').innerHTML = cards.map(([v, t]) => `<div class="card kpi"><b>${v}</b><span>${t}</span></div>`).join('');
}

const STOP_UA = { Done: 'вивезено', Skipped: 'пропущено', Arrived: 'приїхали', Pending: 'не доїхали' };
function stopLabel(st) {
  if (st.kind === 'Dump') return st.status === 'Done' ? 'розвантаження' : 'звалище (не доїхали)';
  if (st.kind === 'Depot') return st.status === 'Done' ? 'повернення в депо' : 'депо (не доїхали)';
  return STOP_UA[st.status] || st.status;
}

function tripCardHtml(t, withDate) {
  const date = withDate ? new Date(t.date + 'T00:00:00').toLocaleDateString('uk-UA', { weekday: 'short', day: 'numeric', month: 'long' }) : '';
  const route = (t.stops || []).map(st =>
    `<li><b>${esc(st.title)}</b> — ${stopLabel(st)}${st.confirmedAt ? ', ' + fmtTime(st.confirmedAt) : ''}</li>`).join('');
  return `
    <div class="trip-sum">
      ${canDispatch ? `<button class="btn btn-sm btn-danger trip-del" data-del-trip="${t.tripId}" title="Видалити цей рейс з історії">Видалити</button>` : ''}
      <b>${withDate ? esc(date) + ' · ' : ''}водій ${esc(t.driver)}${t.loader ? ', вантажник ' + esc(t.loader) : ''}</b>
      <div class="grid">
        <div><span>Час рейсу</span>${fmtTime(t.startedAt)}–${fmtTime(t.finishedAt)} (${fmtMin(t.durationMin)})</div>
        <div><span>Точок вивезено</span>${t.stopsVisited}${t.stopsSkipped ? ` (пропущено ${t.stopsSkipped})` : ''}${t.baselineStops != null ? ` з ${t.baselineStops} усіх` : ''}</div>
        <div><span>Проїхано</span>${nf(t.distanceKm)} км${t.baselineKm != null ? ` (по всіх точках ${nf(t.baselineKm)} км)` : ''}</div>
        <div><span>Економія кілометражу</span>${savedHtml(t.savedKm, 'км')}</div>
        <div><span>Економія часу</span>${savedHtml(t.savedMin, 'хв')}</div>
      </div>
      <details><summary>Де були: маршрут (${(t.stops || []).length} зупинок)</summary><ol class="route">${route}</ol></details>
    </div>`;
}

document.addEventListener('click', e => {
  const b = e.target.closest('[data-del-trip]');
  if (!b) return;
  if (!confirm('Видалити цей рейс з історії? Дію не можна скасувати.')) return;
  b.disabled = true;
  api.del(`/api/staff/trips/${b.dataset.delTrip}`)
    .then(() => { toast('Рейс видалено'); return loadCalendar(); })
    .catch(ex => {
      b.disabled = false;
      if (ex.status === 404) { toast('Рейс уже видалено — оновлюю список'); return loadCalendar(); }
      fail(ex);
    });
});

function renderHistory(trips) {
  const list = [...trips].sort((a, b) => b.startedAt.localeCompare(a.startedAt));
  $('tripHistory').innerHTML = `<header><h4>Історія рейсів за місяць (${list.length})</h4></header>`
    + (list.length ? list.map(t => tripCardHtml(t, true)).join('') : '<div class="empty">Завершених рейсів за цей місяць немає</div>');
}

function showDay(ds, scroll) {
  if (!calCtx) return;
  selectedDay = ds;
  document.querySelectorAll('.cal-day').forEach(c => c.classList.toggle('selected', c.dataset.date === ds));
  const shifts = calCtx.items.filter(s => s.workDate === ds);
  const trips = calCtx.tripsByDay[ds] || [];
  const dateText = new Date(ds + 'T00:00:00').toLocaleDateString('uk-UA', { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' });

  const shiftsHtml = table(['Працівник', 'Роль', 'Зміна', 'Статус', 'Примітка'],
    shifts.map(s => `<tr><td>${esc(s.fullName)}</td><td>${esc(s.role)}</td><td class="num">${s.shiftStart}–${s.shiftEnd}</td>
      <td><span class="shift st-${s.status}" style="display:inline-block;width:auto">${statusUa(s.status)}</span></td><td>${esc(s.note || '')}</td></tr>`),
    'На цей день змін немає');

  const tripsHtml = trips.length ? trips.map(t => tripCardHtml(t, false)).join('') : '<div class="empty">Завершених рейсів цього дня немає</div>';

  const withCmp = trips.filter(t => t.savedKm != null);
  const dayTotal = withCmp.length > 1
    ? `<div>Разом за день, економія: ${savedHtml(withCmp.reduce((a, t) => a + Number(t.savedKm), 0), 'км')}, ${savedHtml(withCmp.reduce((a, t) => a + Number(t.savedMin), 0), 'хв')}</div>` : '';

  $('dayPanel').innerHTML = `
    <header><h4>${esc(dateText)}</h4><button class="btn btn-sm" id="closeDay">Закрити</button></header>
    <div><h4>Хто на зміні</h4><div class="table-wrap">${shiftsHtml}</div></div>
    <div><h4>Рейси за день</h4>${tripsHtml}${dayTotal}</div>
    <div class="muted" style="font-size:12px">Економія — порівняння з об'їздом усіх майданчиків за найкоротшим маршрутом (депо → усі точки → звалище → депо). Час розрахунковий: середня швидкість і хвилини на обслуговування точки.</div>`;
  $('dayPanel').hidden = false;
  if (scroll) $('dayPanel').scrollIntoView({ behavior: 'smooth', block: 'nearest' });
  $('closeDay').onclick = () => { selectedDay = null; $('dayPanel').hidden = true; document.querySelectorAll('.cal-day.selected').forEach(c => c.classList.remove('selected')); };
}
function editShift(s) {
  openForm(s ? 'Зміна' : 'Нова зміна', [
    ...(canDispatch ? [{ name: 'userId', label: 'Працівник', value: s?.userId, options: users.map(u => [u.userId, `${u.fullName} — ${u.role}`]) }] : []),
    { name: 'workDate', label: 'Дата', type: 'date', value: s?.workDate ?? iso(new Date()), required: true },
    { name: 'shiftStart', label: 'Початок', type: 'time', value: s?.shiftStart ?? '07:00', required: true },
    { name: 'shiftEnd', label: 'Кінець', type: 'time', value: s?.shiftEnd ?? '16:00', required: true },
    { name: 'status', label: 'Статус', value: s?.status ?? 'Scheduled', options: ['Scheduled', 'Active', 'Completed', 'DayOff', 'Cancelled'].map(x => [x, statusUa(x)]) },
    { name: 'note', label: 'Примітка', value: s?.note ?? '' }
  ], v => {
    const body = {
      userId: Number(v.userId || me.userId),
      workDate: v.workDate,
      shiftStart: v.shiftStart.length === 5 ? v.shiftStart + ':00' : v.shiftStart,
      shiftEnd: v.shiftEnd.length === 5 ? v.shiftEnd + ':00' : v.shiftEnd,
      status: v.status,
      note: v.note
    };
    return s ? api.put(`/api/staff/schedules/${s.scheduleId}`, body) : api.post('/api/staff/schedules', body);
  }, s ? () => api.del(`/api/staff/schedules/${s.scheduleId}`) : null);
}
$('prevMonth').onclick = () => { month = new Date(month.getFullYear(), month.getMonth() - 1, 1); loadCalendar().catch(fail); };
$('nextMonth').onclick = () => { month = new Date(month.getFullYear(), month.getMonth() + 1, 1); loadCalendar().catch(fail); };
$('thisMonth').onclick = () => { month = new Date(new Date().getFullYear(), new Date().getMonth(), 1); loadCalendar().catch(fail); };
$('addShift').onclick = () => editShift(null);
$('calUser').onchange = () => loadCalendar().catch(fail);

// ---------- Рейси ----------
let routeMap = null, tripLayer = null, siteLayer = null, fitted = false, tripHtml = '', barHtml = '';

function ensureRouteMap(m) {
  if (!routeMap) {
    routeMap = osmMap($('routeMap'));
    drawBases(routeMap, m.depot, m.dump);
    siteLayer = L.layerGroup().addTo(routeMap);
    drawSites(m);
    tripLayer = createTripLayer(routeMap);
  }
  setTimeout(() => {
    routeMap.invalidateSize();
    if (!fitted) {
      const b = L.latLngBounds([]);
      b.extend(latLng(m.depot));
      b.extend(latLng(m.dump));
      m.districts.forEach(d => d.sites.forEach(s => b.extend(latLng(s))));
      if (b.isValid()) routeMap.fitBounds(b, { padding: [40, 40] });
      fitted = true;
    }
  }, 80);
}

let staffBinLayer = null, staffBinHooked = false;
function syncStaffBins() {
  if (!routeMap || !staffBinLayer) return;
  const show = routeMap.getZoom() >= 17;      // кожен бак окремо — на великому масштабі
  if (show && !routeMap.hasLayer(staffBinLayer)) staffBinLayer.addTo(routeMap);
  if (!show && routeMap.hasLayer(staffBinLayer)) routeMap.removeLayer(staffBinLayer);
}

function drawSites(m) {
  siteLayer.clearLayers();
  if (staffBinLayer && routeMap.hasLayer(staffBinLayer)) routeMap.removeLayer(staffBinLayer);
  staffBinLayer = L.layerGroup();
  if (!staffBinHooked) { routeMap.on('zoomend', syncStaffBins); staffBinHooked = true; }
  for (const d of m.districts) {
    for (const s of d.sites) {
      const max = Math.max(0, ...s.bins.map(b => Number(b.fillLevelPct)));
      const size = 12 + Math.min(s.bins.length, 4);
      L.marker(latLng(s), {
        icon: circleIcon(fillHex(max, m.thresholds), size),
        title: `${s.address} — ${max.toFixed(0)}%`,
        zIndexOffset: 5
      }).bindPopup(`<b>${esc(s.address)}</b><br>${esc(d.districtName)}<br>макс. ${max.toFixed(0)}%`).addTo(siteLayer);
      for (const b of s.bins) {
        if (b.lat == null || b.lng == null) continue;
        L.circleMarker([Number(b.lat), Number(b.lng)], {
          radius: 6, weight: 2, color: '#fff', fillColor: fillHex(Number(b.fillLevelPct), m.thresholds), fillOpacity: 1
        }).bindPopup(`<b>${esc(s.address)}</b><br>${esc(wasteName(b.wasteType))} · ${b.volumeCapacity} л · ${Number(b.fillLevelPct).toFixed(0)}%<br>
          <span class="muted">GPS ${Number(b.lat).toFixed(5)}, ${Number(b.lng).toFixed(5)}${b.sensor ? ' · ' + esc(b.sensor.serialNumber) + ', заряд ' + b.sensor.batteryLevel + '%' : ''}</span>`)
          .addTo(staffBinLayer);
      }
    }
  }
  syncStaffBins();
}

function startGps(tripId) {
  if (!navigator.geolocation) return;
  if (gpsWatch != null) navigator.geolocation.clearWatch(gpsWatch);
  gpsWatch = navigator.geolocation.watchPosition(
    p => {
      api.post(`/api/staff/trips/${tripId}/gps`, {
        lat: p.coords.latitude,
        lng: p.coords.longitude
      }).catch(() => {});
    },
    () => {},
    { enableHighAccuracy: true, maximumAge: 10000, timeout: 15000 }
  );
}

let tripsBusy = false, mapCache = null, mapCacheAt = 0, followTrip = null;
async function loadTrips() {
  if (tripsBusy) return;
  tripsBusy = true;
  try { await loadTripsInner(); } finally { tripsBusy = false; }
}
async function loadTripsInner() {
  // Мапа міста (баки, пороги) — оновлюємо раз на 5 с і одразу після підтвердження, а рейси — щоразу
  const needMap = !mapCache || Date.now() - mapCacheAt > 5000;
  const [trips, crew, fresh] = await Promise.all([
    api.get('/api/staff/trips'),
    api.get('/api/staff/crew').catch(() => ({ drivers: [], loaders: [] })),
    needMap ? api.get('/api/public/map') : Promise.resolve(null)
  ]);
  if (fresh) { mapCache = fresh; mapCacheAt = Date.now(); if (routeMap) drawSites(fresh); }
  const m = mapCache;

  const myTrip = trips.find(t => t.driverId === me.userId || t.loaderId === me.userId);
  if (myTrip && me.role === ROLE.driver) startGps(myTrip.tripId);

  let bar = '';
  if (canDispatch) {
    bar = `<div class="btn-col" style="flex-direction:row;flex-wrap:wrap;gap:8px;align-items:center">
      <select class="btn" id="startDriver"><option value="">Водій…</option>${(crew.drivers || []).map(d =>
        `<option value="${d.userId}">${esc(d.fullName)}</option>`).join('')}</select>
      <select class="btn" id="startLoader"><option value="">Вантажник (опційно)</option>${(crew.loaders || []).map(d =>
        `<option value="${d.userId}">${esc(d.fullName)}</option>`).join('')}</select>
      <button class="btn btn-primary" id="startTripBtn">Почати маршрутний лист</button>
    </div>`;
  } else if (me.role === ROLE.driver && !trips.some(t => t.driverId === me.userId)) {
    bar = `<div class="btn-col" style="flex-direction:row;flex-wrap:wrap;gap:8px;align-items:center">
      <select class="btn" id="startLoader"><option value="">Вантажник (опційно)</option>${(crew.loaders || []).map(d =>
        `<option value="${d.userId}">${esc(d.fullName)}</option>`).join('')}</select>
      <button class="btn btn-primary" id="startTripBtn">Почати зміну / маршрутний лист</button>
    </div>`;
  }
  if (bar !== barHtml) {
    $('startBar').innerHTML = barHtml = bar;
    const btn = $('startTripBtn');
    if (btn) btn.onclick = () => {
      const body = {
        loaderId: $('startLoader')?.value ? Number($('startLoader').value) : null,
        driverId: $('startDriver')?.value ? Number($('startDriver').value) : null
      };
      act(btn, () => api.post('/api/staff/trips/start', body));
    };
  }

  const kinds = { Pending: 'Попереду', Arrived: 'Чекає підтвердження', Done: 'Підтверджено', Skipped: 'Не забрано' };
  const html = trips.length ? trips.map(t => {
    const cur = t.stops.find(s => s.status === 'Pending' || s.status === 'Arrived');
    const may = canDispatch || t.driverId === me.userId || t.loaderId === me.userId;
    let action = '';
    if (cur?.status === 'Arrived') {
      const label = { Site: 'Підтверджую: сміття забрано', Dump: 'Підтверджую: вивантажено на звалищі', Depot: 'У депо, завершити зміну' }[cur.kind];
      action = `<div class="confirm"><b>${esc(cur.title)}</b>${cur.kind === 'Site' ? '<div class="muted">Датчики показують 0%</div>' : ''}
        ${may ? `<button class="btn btn-primary" data-trip="${t.tripId}" data-stop="${cur.stopId}" data-ok="1">${label}</button>
        ${cur.kind === 'Site' ? `<button class="btn btn-danger" data-trip="${t.tripId}" data-stop="${cur.stopId}" data-ok="0">Не вдалося забрати</button>` : ''}` : '<div>Чекаємо підтвердження</div>'}</div>`;
    }
    const unload = (canDispatch || t.driverId === me.userId) && cur && cur.kind === 'Site' && cur.status === 'Pending'
      ? `<button class="btn btn-sm" data-unload="${t.tripId}">Їду розвантажуватись</button>` : '';
    return `<article class="card trip">
      <header><div class="plate">${canDispatch && t.driverId ? `<a href="#" class="worker-link" data-worker="${t.driverId}">${esc(t.driver || 'Водій')}</a>` : esc(t.driver || 'Водій')}</div>
        <span class="badge OnRoute">${t.distanceKm != null ? Number(t.distanceKm).toFixed(1) + ' км' : 'у рейсі'}</span></header>
      <div class="muted">Вантажник: ${canDispatch && t.loaderId ? `<a href="#" class="worker-link" data-worker="${t.loaderId}">${esc(t.loader)}</a>` : esc(t.loader || '—')}</div>
      <div class="muted">${t.live ? '<span class="live-dot"></span>GPS наживо' : 'GPS-сигналу немає — рух симулюється'}${t.startedAt ? ' · рейс з ' + fmtTime(t.startedAt) : ''}</div>
      <div>${esc(tripSummary(t))}</div>${action}
      <div class="table-wrap">${table(['#', 'Зупинка', 'Стан', 'Через'], t.stops.map(s => `
        <tr class="stop-${s.status}"><td>${s.sequenceOrder}</td><td>${esc(s.title)}</td><td>${kinds[s.status]}</td><td>${s.status === 'Pending' ? fmtMin(s.etaMinutes) : '—'}</td></tr>`), '')}</div>
      <div class="btn-col" style="flex-direction:row;gap:8px;margin-top:8px"><button class="btn btn-sm" data-focus="${t.tripId}">На карті</button>
        <button class="btn btn-sm ${followTrip === t.tripId ? 'btn-primary' : ''}" data-follow="${t.tripId}">${followTrip === t.tripId ? 'Стежу ✓' : 'Стежити'}</button>${unload}
      ${canDispatch ? `<button class="btn btn-sm btn-danger" data-cancel="${t.tripId}">Скасувати рейс</button>` : ''}</div>
    </article>`;
  }).join('') : '<div class="card empty">Активних маршрутних листів немає</div>';

  if (html !== tripHtml) {
    $('tripList').innerHTML = tripHtml = html;
    $('tripList').querySelectorAll('[data-stop]').forEach(b => b.onclick = () =>
      act(b, () => api.post(`/api/staff/trips/${b.dataset.trip}/stops/${b.dataset.stop}/confirm`, { collected: b.dataset.ok === '1' })));
    $('tripList').querySelectorAll('[data-cancel]').forEach(b => b.onclick = () => {
      if (confirm('Скасувати рейс?')) act(b, () => api.post(`/api/staff/trips/${b.dataset.cancel}/cancel`));
    });
    $('tripList').querySelectorAll('[data-focus]').forEach(b => b.onclick = () => tripLayer?.focus(Number(b.dataset.focus)));
    $('tripList').querySelectorAll('[data-follow]').forEach(b => b.onclick = () => {
      const id = Number(b.dataset.follow);
      followTrip = followTrip === id ? null : id;
      tripLayer?.follow(followTrip);
      tripHtml = '';           // перемалювати кнопки
      loadTrips().catch(fail);
    });
    $('tripList').querySelectorAll('[data-worker]').forEach(a => a.onclick = e => { e.preventDefault(); openWorker(Number(a.dataset.worker)); });
    $('tripList').querySelectorAll('[data-unload]').forEach(b => b.onclick = () =>
      act(b, () => api.post(`/api/staff/trips/${b.dataset.unload}/unload`)));
  }

  ensureRouteMap(m);
  if (tripLayer) tripLayer(trips, m.depot, m.dump);
}

async function act(button, action) {
  button.disabled = true;
  try { await action(); fitted = false; mapCacheAt = 0; await loadTrips(); }
  catch (ex) { button.disabled = false; fail(ex); }
}

async function loadAlerts() {
  const a = await api.get('/api/staff/alerts');
  const n = a.reports.length + a.fullBins.length;
  $('alertCount').textContent = n ? `(${n})` : '';
  $('alertReports').innerHTML = table(['Коли', 'Бак', 'Датчик', 'Коментар', ''], a.reports.map(r => `
    <tr><td>${new Date(r.createdAt).toLocaleString('uk-UA')}</td><td>${esc(r.address)} (№${r.binId})</td><td class="num">${Number(r.fillLevelPct).toFixed(0)}%</td><td>${esc(r.comment || '—')}</td>
    <td>${canDispatch ? `<button class="btn btn-sm btn-primary" data-r="${r.reportId}" data-ok="1">Прийняти в маршрут</button> <button class="btn btn-sm" data-r="${r.reportId}" data-ok="0">Відхилити</button>` : ''}</td></tr>`), 'Нових повідомлень немає');
  $('alertReports').querySelectorAll('[data-r]').forEach(b => b.onclick = () =>
    api.post(`/api/staff/reports/${b.dataset.r}/review`, { accept: b.dataset.ok === '1' }).then(loadAlerts).catch(fail));
  $('alertBins').innerHTML = table(['Адреса', 'Район', 'Тип', 'Заповн.'], a.fullBins.map(b => `
    <tr><td>${esc(b.address)}</td><td>${esc(b.districtName)}</td><td>${esc(wasteName(b.wasteType))}</td>
    <td class="num ${b.critical ? 'pill-crit' : ''}">${Number(b.fillLevelPct).toFixed(0)}%</td></tr>`), 'Усі баки в нормі');
  $('alertSensors').innerHTML = table(['Датчик', 'Адреса', 'Заряд', 'Статус'], a.sensorIssues.map(s => `
    <tr><td>${esc(s.serialNumber)}</td><td>${esc(s.address)}</td><td class="num">${s.batteryLevel}%</td><td>${statusUa(s.status)}</td></tr>`), 'Усі датчики працюють');
}

$('simulateBtn').onclick = () => api.post('/api/staff/simulate').then(() => { toast('Датчики надіслали нові показання'); refresh(); }).catch(fail);

window.addEventListener('DOMContentLoaded', async () => {
  me = await initHeader('staff');
  if (!me.authenticated) { location.href = '/login.html'; return; }
  canDispatch = me.role === ROLE.admin || me.role === ROLE.dispatcher;
  $('greeting').textContent = `${me.fullName} · ${me.role}`;
  $('simulateBtn').hidden = !canDispatch;
  document.querySelector('[data-tab="admin"]').hidden = me.role !== ROLE.admin;
  document.querySelector('[data-tab="workers"]').hidden = !canDispatch;
  const trucksTab = document.querySelector('[data-tab="trucks"]');
  if (trucksTab) trucksTab.hidden = true;
  const trucksPanel = $('tab-trucks');
  if (trucksPanel) trucksPanel.hidden = true;
  try {
    if (canDispatch) {
      users = await api.get('/api/staff/users');
      $('calUser').hidden = false;
      $('calUser').innerHTML = '<option value="">Уся команда</option>' + users.map(u => `<option value="${u.userId}">${esc(u.fullName)}</option>`).join('');
    }
  } catch (ex) { fail(ex); }
  openTab(me.role === ROLE.driver || me.role === ROLE.loader ? 'trips' : 'city');
  loadAlerts().catch(fail);
  let tick = 0;
  // Рейси оновлюємо частіше (~1.8 с), щоб маркер плавно їхав по дорозі;
  // місто/працівники — рідше.
  setInterval(() => {
    tick++;
    if (tab === 'trips') refresh();
    else if ((tab === 'city' || tab === 'workers') && tick % 3 === 0) refresh();
  }, 1800);
});
