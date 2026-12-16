// Спільні функції для всіх сторінок
const api = {
  async request(method, url, body) {
    const res = await fetch(url, {
      method,
      headers: body ? { 'Content-Type': 'application/json' } : {},
      body: body ? JSON.stringify(body) : undefined,
      credentials: 'same-origin',
      cache: 'no-store'
    });
    let data = null;
    const text = await res.text();
    if (text) { try { data = JSON.parse(text); } catch { data = text; } }
    if (!res.ok) {
      // Якщо сервер повернув не JSON (сторінку винятку) — показуємо перший рядок тексту
      const raw = typeof data === 'string' ? data.split('\n').find(l => l.trim()) : null;
      const err = new Error((data && data.error) || (raw ? `Помилка ${res.status}: ${raw.slice(0, 300)}` : `Помилка ${res.status}`));
      err.status = res.status;
      throw err;
    }
    return data;
  },
  get: (u) => api.request('GET', u),
  post: (u, b) => api.request('POST', u, b ?? {}),
  put: (u, b) => api.request('PUT', u, b),
  del: (u) => api.request('DELETE', u)
};

const ROLE = { admin: 'Адміністратор', dispatcher: 'Диспетчер', driver: 'Водій', loader: 'Вантажник' };

function esc(s) {
  return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

// Колір за рівнем заповненості
function fillColor(pct, thr = { fill: 75, critical: 90 }) {
  if (pct >= thr.critical) return 'var(--crit)';
  if (pct >= thr.fill) return 'var(--high)';
  if (pct >= 50) return 'var(--warn)';
  return 'var(--ok)';
}
function fillHex(pct, thr = { fill: 75, critical: 90 }) {
  if (pct >= thr.critical) return '#cf3434';
  if (pct >= thr.fill) return '#e3702b';
  if (pct >= 50) return '#e0a321';
  return '#2e9d5b';
}

const WASTE_TYPES = { General: 'Змішані', Plastic: 'Пластик', Glass: 'Скло', Paper: 'Папір', Organic: 'Органіка', Metal: 'Метал' };
const wasteName = t => WASTE_TYPES[t] || t;

const STATUS_UA = {
  Scheduled: 'Заплановано', Active: 'Активно', Completed: 'Завершено', DayOff: 'Вихідний', Cancelled: 'Скасовано',
  Available: 'Вільний', OnRoute: 'На маршруті', Maintenance: 'На ремонті',
  Inactive: 'Неактивний'
};
const statusUa = s => STATUS_UA[s] || s;

function fmtTime(iso) {
  if (!iso) return '—';
  const d = new Date(iso);
  return d.toLocaleTimeString('uk-UA', { hour: '2-digit', minute: '2-digit' });
}

function fmtMin(m) {
  if (m == null) return '—';
  if (m < 1) return 'менше хвилини';
  m = Math.round(m);
  return m < 60 ? `${m} хв` : `${Math.floor(m / 60)} год ${m % 60} хв`;
}

function toast(msg) {
  const el = document.createElement('div');
  el.className = 'toast';
  el.textContent = msg;
  document.body.appendChild(el);
  setTimeout(() => el.remove(), 3200);
}

// Шапка: навігація та стан входу
async function initHeader(activePage) {
  let me = { authenticated: false };
  try { me = await api.get('/api/auth/me'); } catch { /* сервер недоступний */ }

  const nav = document.getElementById('nav');
  const links = [{ href: '/', label: 'Мапа', key: 'map' }];
  if (me.authenticated) links.push({ href: '/staff.html', label: 'Робочий кабінет', key: 'staff' });
  nav.innerHTML = links.map(l =>
    `<a href="${l.href}" class="${l.key === activePage ? 'active' : ''}">${l.label}</a>`).join('');

  const box = document.getElementById('userbox');
  if (me.authenticated) {
    box.innerHTML = `<div class="who"><b>${esc(me.fullName)}</b><span>${esc(me.role)}</span></div>
      <button class="btn btn-sm" id="logoutBtn">Вийти</button>`;
    document.getElementById('logoutBtn').onclick = async () => {
      await api.post('/api/auth/logout');
      location.href = '/';
    };
  } else if (activePage !== 'login') {
    box.innerHTML = `<a class="btn btn-sm btn-primary" href="/login.html">Вхід для працівників</a>`;
  }
  return me;
}
