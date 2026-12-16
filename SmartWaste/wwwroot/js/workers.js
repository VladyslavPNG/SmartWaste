// Вкладка «Працівники» (для диспетчера): картки водіїв і вантажників + повна картка працівника
let workers = [];
let openedWorker = null;

const WORKER_STATUS = {
  OnRoute: ['У рейсі', 'OnRoute'],
  Available: ['На зміні, вільний', 'Available'],
  NoShift: ['Сьогодні без зміни', 'Maintenance'],
  DayOff: ['Вихідний', 'Maintenance'],
  Inactive: ['Акаунт вимкнено', 'Maintenance']
};
const workerBadge = w => { const [t, c] = WORKER_STATUS[w.status] || [w.status, '']; return `<span class="badge ${c}">${t}</span>`; };
const fmtDate = d => new Date(d).toLocaleDateString('uk-UA', { weekday: 'short', day: 'numeric', month: 'short' });
const fmtDateTime = d => d ? new Date(d).toLocaleString('uk-UA', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }) : '—';
const tel = p => p ? `<a href="tel:${esc(p.replace(/[^\d+]/g, ''))}">${esc(p)}</a>` : '—';
const stopKindUa = k => ({ Site: 'майданчик', Dump: 'звалище', Depot: 'депо' }[k] || k);
const stopStatusFull = s => ({
  Pending: 'їде / попереду',
  Arrived: 'на місці, чекає підтвердження',
  Done: 'підтверджено',
  Skipped: 'пропущено'
}[s] || s);

async function loadWorkers() {
  workers = await api.get('/api/staff/workers');
  renderWorkers();
  if (openedWorker != null && !$('workerModal').hidden) renderWorkerModal(openedWorker);
}

function renderWorkers() {
  const q = $('workerSearch').value.trim().toLowerCase();
  const role = $('workerRole').value, st = $('workerStatus').value;
  const list = workers.filter(w =>
    (!role || w.role === role) && (!st || w.status === st) &&
    (!q || [w.fullName, w.phone, w.email, w.login].some(x => (x || '').toLowerCase().includes(q))));
  $('workerCount').textContent = `${list.length} з ${workers.length}`;
  $('workerCards').innerHTML = list.length ? list.map(w => `
    <article class="card worker-card" data-id="${w.userId}" tabindex="0">
      <header><div><div class="plate" style="font-size:16px">${esc(w.fullName)}</div><div class="muted">${esc(w.role)}</div></div>${workerBadge(w)}</header>
      <dl class="kv">
        <dt>Телефон</dt><dd>${tel(w.phone)}</dd>
        <dt>Зміна сьогодні</dt><dd>${w.todayShift ? `${w.todayShift.start}–${w.todayShift.end} (${statusUa(w.todayShift.status)})` : '—'}</dd>
        ${w.trip ? `<dt>Зараз</dt><dd>${esc(w.trip.current || 'завершує рейс')}${w.trip.etaMinutes != null ? ' · ' + fmtMin(w.trip.etaMinutes) : ''}</dd>` : `<dt>Рейсів</dt><dd>${w.stats.tripsCompleted} · ${w.stats.totalKm} км</dd>`}
      </dl>
    </article>`).join('') : '<div class="card empty">Нікого не знайдено</div>';
  $('workerCards').querySelectorAll('.worker-card').forEach(c => {
    c.onclick = e => { if (!e.target.closest('a')) openWorker(Number(c.dataset.id)); };
    c.onkeydown = e => { if (e.key === 'Enter') openWorker(Number(c.dataset.id)); };
  });
}

['workerSearch', 'workerRole', 'workerStatus'].forEach(id => {
  $(id).addEventListener(id === 'workerSearch' ? 'input' : 'change', renderWorkers);
});

async function openWorker(id) {
  if (!workers.some(w => w.userId === id)) workers = await api.get('/api/staff/workers').catch(e => { fail(e); return []; });
  if (!workers.some(w => w.userId === id)) return;
  openedWorker = id;
  renderWorkerModal(id);
  $('workerModal').hidden = false;
}

function renderWorkerModal(id) {
  const w = workers.find(x => x.userId === id);
  if (!w) { $('workerModal').hidden = true; return; }
  const t = w.trip;
  const kinds = { Pending: 'Попереду', Arrived: 'На місці', Done: 'Готово', Skipped: 'Пропущено' };

  const stopsHtml = t?.stops?.length
    ? `<div class="table-wrap" style="margin-top:8px"><table><thead><tr><th>#</th><th>Зупинка</th><th>Тип</th><th>Стан</th><th>Через</th></tr></thead><tbody>
      ${t.stops.map(s => `<tr class="stop-${s.status}"><td>${s.sequenceOrder}</td><td>${esc(s.title)}</td>
        <td>${stopKindUa(s.kind)}</td><td>${kinds[s.status] || s.status}</td>
        <td>${s.status === 'Pending' && s.etaMinutes != null ? fmtMin(s.etaMinutes) : (s.confirmedAt ? fmtDateTime(s.confirmedAt) : '—')}</td></tr>`).join('')}
      </tbody></table></div>`
    : '';

  const recentTripsHtml = (w.recentTrips || []).length
    ? `<div class="table-wrap"><table><thead><tr>
        <th>Початок</th><th>Кінець</th><th>Роль</th><th>Партнер</th><th>Км</th><th>Майд.</th><th>Хв</th>
      </tr></thead><tbody>
      ${w.recentTrips.map(r => `<tr>
        <td>${fmtDateTime(r.startedAt)}</td>
        <td>${fmtDateTime(r.finishedAt)}</td>
        <td>${r.asDriver ? 'водій' : 'вантажник'}</td>
        <td>${esc(r.partner || '—')}</td>
        <td class="num">${Number(r.distanceKm).toFixed(1)}</td>
        <td class="num">${r.sitesDone}${r.sitesSkipped ? ' / −' + r.sitesSkipped : ''}</td>
        <td class="num">${r.durationMin != null ? r.durationMin : '—'}</td>
      </tr>`).join('')}
      </tbody></table></div>`
    : '<div class="muted">Завершених рейсів ще немає</div>';

  const recentShiftsHtml = (w.recentShifts || []).length
    ? `<div class="table-wrap"><table><tbody>
      ${w.recentShifts.map(s => `<tr><td>${fmtDate(s.workDate)}</td><td>${s.start}–${s.end}</td>
        <td>${statusUa(s.status)}</td><td>${esc(s.note || '')}</td></tr>`).join('')}
      </tbody></table></div>`
    : '<div class="muted">Немає записів за останні 14 днів</div>';

  $('workerBody').innerHTML = `
    <div style="display:flex;justify-content:space-between;gap:10px;align-items:flex-start">
      <div><h3 style="margin:0">${esc(w.fullName)}</h3><div class="muted">${esc(w.role)} · ${w.isActive ? 'акаунт активний' : 'акаунт вимкнено'}</div></div>
      ${workerBadge(w)}
    </div>

    <h4 class="wk-h">Контакти</h4>
    <dl class="kv"><dt>Телефон</dt><dd>${tel(w.phone)}</dd>
      <dt>Email</dt><dd><a href="mailto:${esc(w.email)}">${esc(w.email)}</a></dd>
      <dt>Логін</dt><dd>${esc(w.login)}</dd></dl>

    <h4 class="wk-h">Поточний рейс</h4>
    ${t ? `<dl class="kv">
      <dt>Роль у рейсі</dt><dd>${t.asDriver ? 'водій' : 'вантажник'}</dd>
      <dt>${t.asDriver ? 'Вантажник' : 'Водій'}</dt><dd>${esc(t.partner || '—')}${t.partnerPhone ? ' · ' + tel(t.partnerPhone) : ''}</dd>
      <dt>Початок рейсу</dt><dd>${fmtDateTime(t.startedAt)}</dd>
      <dt>Зараз</dt><dd>${esc(t.current || 'завершує рейс')}${t.currentStatus ? ' (' + stopStatusFull(t.currentStatus) + ')' : ''}${t.etaMinutes != null ? ' · ' + fmtMin(t.etaMinutes) : ''}</dd>
      <dt>Майданчики</dt><dd>обслужено ${t.sitesDone}, залишилось ${t.sitesLeft}</dd>
      <dt>Пройдено</dt><dd>${Number(t.distanceKm).toFixed(1)} км</dd>
      <dt>Координати</dt><dd>${Number(t.position.lat).toFixed(5)}, ${Number(t.position.lng).toFixed(5)}</dd>
      <dt>GPS</dt><dd>${t.live ? '<span class="live-dot"></span>наживо' : 'сигналу немає (симуляція руху)'}${t.lastSeenAt ? ' · остання точка ' + fmtTime(t.lastSeenAt) : ''}</dd>
      ${t.progress != null && t.currentStatus === 'Pending' ? `<dt>Прогрес плеча</dt><dd>${Math.round(Number(t.progress) * 100)}%</dd>` : ''}
    </dl>
    ${stopsHtml}
    <div style="margin-top:8px"><button class="btn btn-sm btn-primary" id="wkShowMap">Показати на карті</button></div>`
      : '<div class="muted">Зараз не в рейсі</div>'}

    <h4 class="wk-h">Зміна сьогодні</h4>
    <div>${w.todayShift ? `${w.todayShift.start}–${w.todayShift.end} · ${statusUa(w.todayShift.status)}${w.todayShift.note ? ' · ' + esc(w.todayShift.note) : ''}` : '<span class="muted">Не заплановано</span>'}</div>

    <h4 class="wk-h">Графік на 7 днів</h4>
    ${w.upcoming.length ? `<table><tbody>${w.upcoming.map(s => `<tr><td>${fmtDate(s.workDate)}</td><td>${s.start}–${s.end}</td><td>${statusUa(s.status)}</td><td>${esc(s.note || '')}</td></tr>`).join('')}</tbody></table>` : '<div class="muted">Змін немає</div>'}

    <h4 class="wk-h">Історія змін (14 днів)</h4>
    ${recentShiftsHtml}

    <h4 class="wk-h">Статистика (завершені рейси)</h4>
    <dl class="kv"><dt>Рейсів</dt><dd>${w.stats.tripsCompleted}</dd>
      <dt>Кілометраж</dt><dd>${w.stats.totalKm} км</dd>
      <dt>Майданчиків обслужено</dt><dd>${w.stats.sitesServed}</dd>
      <dt>Останній рейс</dt><dd>${fmtDateTime(w.stats.lastTripAt)}</dd></dl>

    <h4 class="wk-h">Останні рейси</h4>
    ${recentTripsHtml}

    <div class="modal-actions"><button type="button" class="btn" id="wkClose">Закрити</button></div>`;
  $('wkClose').onclick = () => { $('workerModal').hidden = true; openedWorker = null; };
  const showBtn = $('wkShowMap');
  if (showBtn) showBtn.onclick = () => {
    $('workerModal').hidden = true; openedWorker = null;
    followTrip = t.tripId;
    openTab('trips');
    setTimeout(() => { tripLayer?.focus(t.tripId); tripLayer?.follow(followTrip); }, 600);
  };
}
$('workerModal').addEventListener('click', e => { if (e.target === $('workerModal')) { $('workerModal').hidden = true; openedWorker = null; } });
