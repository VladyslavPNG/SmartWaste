// Адміністрування: працівники, райони, майданчики, баки (без сміттєвозів)
let adminData = null, adminKind = 'users';

const byId = (list, key, id) => adminData[list].find(x => x[key] === id);
const num = v => v === '' || v == null ? null : Number(v);

const ADMIN = {
  users: {
    title: 'Працівники', key: 'userId', head: ['ПІБ', 'Логін', 'Роль', 'Телефон', 'Доступ'],
    row: u => [u.fullName, u.login, u.roleName, u.phone || '—', u.isActive ? 'увімкнено' : 'вимкнено'],
    fields: u => [
      { name: 'fullName', label: 'ПІБ', value: u?.fullName, required: true },
      { name: 'login', label: 'Логін', value: u?.login, required: true },
      { name: 'password', label: u ? 'Новий пароль (порожньо — без змін)' : 'Пароль (від 6 символів)', type: 'password', required: !u },
      { name: 'email', label: 'Email', type: 'email', value: u?.email, required: true },
      { name: 'phone', label: 'Телефон', value: u?.phone },
      { name: 'roleId', label: 'Роль', value: u?.roleId, options: adminData.roles.map(r => [r.roleId, r.roleName]) },
      // Доступ = чи може людина увійти в систему. Вимкнено = логін відхиляється, сесія скидається.
      { name: 'isActive', label: 'Доступ до системи (увімкнено — може увійти; вимкнено — вхід заборонено, зручно замість видалення)',
        value: u?.isActive ?? true, options: [[true, 'увімкнено — може увійти'], [false, 'вимкнено — вхід заборонено']] }
    ],
    body: v => ({ ...v, roleId: Number(v.roleId), isActive: v.isActive === 'true' })
  },
  districts: {
    title: 'Райони', key: 'districtId', head: ['Назва', 'Населення'],
    row: d => [d.districtName, d.population ?? '—'],
    fields: d => [
      { name: 'districtName', label: 'Назва', value: d?.districtName, required: true },
      { name: 'population', label: 'Населення', type: 'number', value: d?.population }
    ],
    body: v => ({ ...v, population: num(v.population) == null ? null : Math.min(Math.round(num(v.population)), 2147483647) })
  },
  sites: {
    title: 'Майданчики', key: 'siteId', head: ['Адреса', 'Район', 'Координати'],
    row: s => [s.address, byId('districts', 'districtId', s.districtId)?.districtName, `${s.latitude}, ${s.longitude}`],
    fields: s => [
      { name: 'street', label: 'Вулиця (напр. «вул. Соборна»)', value: s?.street, required: true },
      { name: 'building', label: 'Будинок / орієнтир', value: s?.building, required: true },
      { name: 'districtId', label: 'Район', value: s?.districtId, options: adminData.districts.map(d => [d.districtId, d.districtName]) },
      { name: 'latitude', label: 'Широта (або натисніть на мапі)', type: 'number', value: s?.latitude, required: true },
      { name: 'longitude', label: 'Довгота', type: 'number', value: s?.longitude, required: true }
    ],
    body: v => ({ ...v, districtId: Number(v.districtId || 0), latitude: Number(v.latitude), longitude: Number(v.longitude) }),
    afterOpen: pickOnMap
  },
  bins: {
    title: 'Баки', key: 'binId', head: ['№', 'Майданчик', 'Тип', "Об'єм, л", 'Заповненість', 'GPS (як у майданчика)', 'Датчик'],
    row: b => [b.binId, byId('sites', 'siteId', b.siteId)?.address, wasteName(b.wasteType), b.volumeCapacity, Math.round(b.fillLevelPct) + '%',
      `${Number(b.latitude).toFixed(5)}, ${Number(b.longitude).toFixed(5)}`, b.serialNumber],
    fields: b => [
      { name: 'siteId', label: 'Майданчик', value: b?.siteId, options: adminData.sites.map(s => [s.siteId, s.address]) },
      { name: 'wasteType', label: 'Тип відходів', value: b?.wasteType ?? 'General', options: Object.entries(WASTE_TYPES) },
      { name: 'volumeCapacity', label: "Об'єм, л", type: 'number', value: b?.volumeCapacity ?? 1100, required: true },
      { name: 'latitude', label: 'Широта бака (така сама, як у майданчика)', type: 'number', value: b?.latitude },
      { name: 'longitude', label: 'Довгота бака (така сама, як у майданчика)', type: 'number', value: b?.longitude }
    ],
    body: v => ({ siteId: Number(v.siteId || 0), wasteType: v.wasteType, volumeCapacity: Math.round(Number(v.volumeCapacity)),
      latitude: Number(v.latitude), longitude: Number(v.longitude) }),
    afterOpen: binAtSiteLocation
  },
  points: {
    title: 'Точки (депо / звалище)', key: 'pointId', head: ['Тип', 'Назва', 'Координати', 'Основна', 'Активна'],
    row: p => [
      p.kind === 'Depot' ? 'Депо' : 'Звалище',
      p.title,
      `${Number(p.latitude).toFixed(5)}, ${Number(p.longitude).toFixed(5)}`,
      p.isDefault ? 'так' : '—',
      p.isActive ? 'так' : 'ні'
    ],
    fields: p => [
      { name: 'kind', label: 'Тип', value: p?.kind ?? 'Depot', options: [['Depot', 'Депо'], ['Dump', 'Сміттєзвалище']] },
      { name: 'title', label: 'Назва', value: p?.title, required: true },
      { name: 'latitude', label: 'Широта (або клік на мапі)', type: 'number', value: p?.latitude, required: true },
      { name: 'longitude', label: 'Довгота', type: 'number', value: p?.longitude, required: true },
      { name: 'isDefault', label: 'Основна для маршрутів (одна на тип)', value: p?.isDefault ?? false, options: [[true, 'так — використовувати в маршрутах'], [false, 'ні']] },
      { name: 'isActive', label: 'Активна (показувати / брати в роботу)', value: p?.isActive ?? true, options: [[true, 'активна'], [false, 'вимкнена']] }
    ],
    body: v => ({
      kind: v.kind, title: v.title,
      latitude: Number(v.latitude), longitude: Number(v.longitude),
      isDefault: v.isDefault === 'true', isActive: v.isActive === 'true'
    }),
    afterOpen: pickOnMap
  }
};

// Бак стоїть на місці свого майданчика: при виборі майданчика його координати
// підставляються в поля бака автоматично (поля лише для перегляду), на мапі — точка майданчика.
function binAtSiteLocation() {
  const sel = $('m_siteId'), lat = $('m_latitude'), lng = $('m_longitude');
  lat.readOnly = lng.readOnly = true;
  lat.style.background = lng.style.background = 'var(--bg2, #f1f3f2)';
  const box = $('pickMap');
  box.hidden = false;
  if (box._leaflet_id) { box._leaflet_id = null; box.innerHTML = ''; }
  const map = osmMap(box, { zoom: 16 });
  setTimeout(() => map.invalidateSize(), 50);
  let marker = null;
  const sync = () => {
    const s = byId('sites', 'siteId', Number(sel.value));
    if (!s) return;
    lat.value = s.latitude; lng.value = s.longitude;
    if (marker) map.removeLayer(marker);
    marker = L.marker(latLng({ lat: Number(s.latitude), lng: Number(s.longitude) })).addTo(map);
    map.setView([Number(s.latitude), Number(s.longitude)], 16);
  };
  sel.onchange = sync;
  sync();
}

async function pickOnMap() {
  const box = $('pickMap');
  box.hidden = false;
  if (box._leaflet_id) {
    box._leaflet_id = null;
    box.innerHTML = '';
  }
  const map = osmMap(box, { zoom: 14 });
  setTimeout(() => map.invalidateSize(), 50);
  let marker = null;
  const place = p => {
    if (marker) map.removeLayer(marker);
    marker = L.marker(latLng(p)).addTo(map);
  };
  const lat = Number($('m_latitude').value), lng = Number($('m_longitude').value);
  if (lat && lng) {
    place({ lat, lng });
    map.setView([lat, lng], 15);
  }
  map.on('click', e => {
    $('m_latitude').value = e.latlng.lat.toFixed(6);
    $('m_longitude').value = e.latlng.lng.toFixed(6);
    place(e.latlng);
  });
}

async function loadAdmin() {
  adminData = await api.get('/api/admin/data');
  const cfg = ADMIN[adminKind];
  $('adminNav').innerHTML = Object.entries(ADMIN).map(([k, c]) =>
    `<button class="btn btn-sm ${k === adminKind ? 'btn-primary' : ''}" data-kind="${k}">${c.title}</button>`).join('')
    + '<span class="spacer"></span><button class="btn btn-sm btn-primary" id="adminAdd">+ Додати</button>';
  $('adminNav').querySelectorAll('[data-kind]').forEach(b => b.onclick = () => { adminKind = b.dataset.kind; loadAdmin().catch(fail); });
  $('adminAdd').onclick = () => editEntity(null);
  const list = adminData[adminKind];
  $('adminTable').innerHTML = table([...cfg.head, ''], list.map(x =>
    `<tr>${cfg.row(x).map(c => `<td>${esc(c)}</td>`).join('')}<td><button class="btn btn-sm" data-edit="${x[cfg.key]}">Редагувати</button></td></tr>`), 'Поки порожньо');
  $('adminTable').querySelectorAll('[data-edit]').forEach(b => b.onclick = () => editEntity(list.find(x => x[cfg.key] === Number(b.dataset.edit))));
}

function editEntity(x) {
  const cfg = ADMIN[adminKind], url = `/api/admin/${adminKind}`;
  openForm(`${cfg.title}: ${x ? 'редагування' : 'додавання'}`, cfg.fields(x),
    v => x ? api.put(`${url}/${x[cfg.key]}`, cfg.body(v)) : api.post(url, cfg.body(v)),
    x && !cfg.noDelete ? () => api.del(`${url}/${x[cfg.key]}`) : null,
    cfg.afterOpen);
}
