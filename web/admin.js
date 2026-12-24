'use strict';

(() => {
  const el = id => document.getElementById(id);
  const names = {
    all: '全部', pending: '待审核', active: '已开通', disabled: '已停用',
    expired: '已到期', exhausted: '流量用完'
  };
  const pageSize = 15;
  const base = '/yunqiao/api/admin';
  let users = [], csrf = '', filter = 'all', page = 1, selected = null;
  let offset = 0, busy = false, confirmation = null, toastTimer;
  const now = () => Math.floor(Date.now() / 1000) + offset;
  const desktop = el('dashboard');

  function make(tag, cls, text) {
    const node = document.createElement(tag);
    if (cls) node.className = cls;
    if (text !== undefined) node.textContent = text;
    return node;
  }

  function message(id, text = '') {
    el(id).textContent = text;
    el(id).hidden = !text;
  }

  function toast(text) {
    clearTimeout(toastTimer);
    message('toast', text);
    toastTimer = setTimeout(() => message('toast'), 3500);
  }

  function show(id) {
    for (const view of ['loading', 'login', 'dashboard']) el(view).hidden = view !== id;
    el('account').hidden = id !== 'dashboard';
    document.title = (id === 'dashboard' ? '用户管理' : '管理员登录') + ' · sitsike';
  }

  function resetSession(note = '') {
    csrf = '';
    users = [];
    filter = 'all';
    page = 1;
    selected = null;
    confirmation = null;
    el('account').open = false;
    document.querySelectorAll('dialog[open]').forEach(d => d.close());
    el('rows').replaceChildren();
    el('adminName').textContent = '';
    el('search').value = '';
    el('loginForm').reset();
    el('passwordForm').reset();
    setPasswordVisible(false);
    message('notice');
    message('loginError', note);
    show('login');
    el('username').focus();
  }

  class SessionEnded extends Error {}
  async function api(path, body) {
    const headers = { Accept: 'application/json' };
    const options = { headers, credentials: 'same-origin', cache: 'no-store', redirect: 'error' };
    if (body !== undefined) {
      options.method = 'POST';
      headers['Content-Type'] = 'application/json';
      if (path !== '/login') {
        if (!csrf) throw new Error('会话无效，请刷新页面。');
        headers['X-CSRF-Token'] = csrf;
      }
      options.body = JSON.stringify(body);
    }
    const controller = new AbortController();
    options.signal = controller.signal;
    const timeout = setTimeout(() => controller.abort(), 20000);
    let res, data;
    try {
      res = await fetch(base + path, options);
      data = await res.json().catch(() => null);
    } catch {
      throw new Error(body === undefined
        ? '无法连接服务器，请检查网络后重试。'
        : '未收到服务器确认，请刷新页面核对结果。');
    } finally {
      clearTimeout(timeout);
    }
    if (res.status === 401 && path !== '/login') {
      const hadSession = Boolean(csrf);
      resetSession(hadSession ? '登录已过期，请重新登录。' : '');
      throw new SessionEnded();
    }
    if (!res.ok || !data || !data.ok) {
      throw new Error(typeof data?.error === 'string' ? data.error : '请求失败，请稍后重试。');
    }
    return data;
  }

  async function task(fn, feedback, form) {
    if (busy) return;
    busy = true;
    const controls = Array.from(document.querySelectorAll('button:not([disabled])'));
    controls.forEach(b => { b.disabled = true; });
    const fields = form ? Array.from(form.querySelectorAll('input:not([disabled])')) : [];
    fields.forEach(i => { i.readOnly = true; });
    fields.filter(i => i.type === 'checkbox').forEach(i => { i.disabled = true; });
    message(feedback);
    try {
      await fn();
    } catch (error) {
      if (!(error instanceof SessionEnded)) message(feedback, error.message);
    } finally {
      controls.forEach(b => { b.disabled = false; });
      fields.forEach(i => { i.readOnly = false; i.disabled = false; });
      busy = false;
      if (!desktop.hidden) updatePager();
    }
  }

  function beijing(t) {
    return new Date((t + 28800) * 1000).toISOString().slice(0, 19);
  }

  function expires() {
    const value = el('expiry').value;
    return value ? Date.parse(value + '+08:00') / 1000 : 0;
  }

  function formatSize(n) {
    const units = ['B', 'KB', 'MB', 'GB', 'TB', 'PB'];
    let i = 0;
    while (n >= 1000 && i < units.length - 1) {
      n /= 1000;
      i++;
    }
    return Number(n.toFixed(2)) + ' ' + units[i];
  }

  function parseQuota() {
    const raw = el('quota').value.trim();
    if (!/^\d{1,10}(?:\.\d{1,9})?$/.test(raw)) return null;
    const [integer, decimal = ''] = raw.split('.');
    const bytes = Number(integer + decimal.padEnd(9, '0'));
    return Number.isSafeInteger(bytes) && bytes <= 9000000000000000 ? bytes : null;
  }

  function timeCell(timestamp, fallback, past = false) {
    const node = make('td', past ? 'time past' : 'time');
    if (timestamp) {
      const text = beijing(timestamp);
      node.append(text.slice(0, 10), make('span', 'meta', text.slice(11, 19)));
    } else {
      node.textContent = fallback;
    }
    return node;
  }

  function usageCell(user) {
    const node = make('td');
    const area = make('div', 'usage');
    const values = make('div', 'quantity');
    const used = user.used_bytes;
    const limit = user.quota_bytes;
    values.append(make('b', '', formatSize(used)), make('span', 'limit', '/ ' + (limit ? formatSize(limit) : '不限')));
    area.append(values);
    if (limit > 0) {
      const fraction = used / limit;
      const bar = make('progress', fraction >= 1 ? 'full' : (fraction >= .8 ? 'high' : ''));
      bar.max = 1;
      bar.value = Math.min(1, fraction);
      bar.setAttribute('aria-label', '流量配额已用 ' + Math.round(fraction * 100) + '%');
      bar.title = bar.getAttribute('aria-label');
      area.append(bar);
    }
    const detail = make('div', 'meta');
    detail.append(make('span', '', '↑ 上行 ' + formatSize(user.upload_bytes)),
                  make('span', '', '↓ 下行 ' + formatSize(user.download_bytes)));
    area.append(detail);
    node.append(area);
    return node;
  }

  function action(text, cls, user, callback) {
    const b = make('button', cls, text);
    b.setAttribute('aria-label', text + ' ' + user.username);
    b.addEventListener('click', () => { if (!busy) callback(user); });
    return b;
  }

  function renderRow(user) {
    const row = make('tr');
    const account = make('td');
    const name = make('bdi', 'user-name', user.username);
    account.append(name, make('span', 'meta', 'ID ' + user.id));
    const state = make('td');
    state.append(make('span', 'badge ' + user.status, names[user.status]));
    const last = timeCell(user.last_seen, '从未在线');
    if (user.online) last.replaceChildren(make('span', 'online', '在线'));
    const cell = make('td');
    const buttons = make('div', 'row-buttons');
    const activate = user.status === 'pending' || !user.enabled;
    buttons.append(action(activate ? '开通' : '修改', activate ? 'open' : '', user, openEditor));
    if (user.enabled && user.status !== 'pending') {
      buttons.append(action('禁用', 'disable', user, disable));
    }
    cell.append(buttons);
    row.append(account, state, usageCell(user),
      timeCell(user.expires_at, '永不到期', user.expires_at && user.expires_at <= now()), last, cell);
    return row;
  }

  function filtered() {
    const query = el('search').value.trim().toLowerCase();
    return users.filter(u => (filter === 'all' || u.status === filter) &&
      (!query || u.username.toLowerCase().includes(query) || String(u.id) === query.replace(/^#/, '')));
  }

  function updatePager(rows = filtered()) {
    const n = rows.length;
    const pages = Math.max(1, Math.ceil(n / pageSize));
    page = Math.min(page, pages);
    el('prev').disabled = page <= 1;
    el('next').disabled = page >= pages;
    el('page').textContent = page + ' / ' + pages;
    el('resultCount').textContent = '共 ' + n + ' 位用户';
    el('pager').hidden = n === 0;
  }

  function render() {
    const rows = filtered();
    updatePager(rows);
    const start = (page - 1) * pageSize;
    el('rows').replaceChildren(...rows.slice(start, start + pageSize).map(renderRow));
    el('empty').hidden = rows.length !== 0;
    el('clearFilters').hidden = users.length === 0;
    el('emptyTitle').textContent = users.length ? '没有匹配的用户' : '暂无用户';
    el('emptyMessage').textContent = users.length ? '试试其他用户名或筛选条件。' : '用户在 Windows 客户端注册后，将显示在这里。';
    for (const b of el('filters').children) b.setAttribute('aria-pressed', String(filter === b.dataset.status));
  }

  function summary(serverTime) {
    const pending = users.filter(u => u.status === 'pending').length;
    el('total').textContent = users.length;
    el('pending').textContent = pending;
    el('online').textContent = users.filter(u => u.online).length;
    const [num, unit] = formatSize(users.reduce((n, x) => n + x.used_bytes, 0)).split(' ');
    el('traffic').replaceChildren(num, make('small', '', ' ' + unit));
    el('updated').textContent = '更新于 ' + beijing(serverTime).slice(11) + ' · 北京时间';
    for (const b of el('filters').children) {
      const key = b.dataset.status;
      const count = key === 'all' ? users.length : users.filter(u => u.status === key).length;
      b.replaceChildren(names[key], make('span', 'count', count));
    }
  }

  async function refresh() {
    el('refresh').setAttribute('aria-busy', 'true');
    try {
      const data = await api('/users');
      if (!data.csrf || !Array.isArray(data.users) || !Number.isFinite(data.server_time)) {
        throw new Error('用户数据不完整，请稍后刷新。');
      }
      users = data.users;
      offset = data.server_time - Math.floor(Date.now() / 1000);
      csrf = data.csrf;
      el('adminName').textContent = data.username;
      el('avatar').textContent = Array.from(data.username)[0]?.toUpperCase() || '管';
      summary(data.server_time);
      render();
      message('notice');
      show('dashboard');
    } finally {
      el('refresh').removeAttribute('aria-busy');
    }
  }

  function setPasswordVisible(showText) {
    el('password').type = showText ? 'text' : 'password';
    el('showPassword').setAttribute('aria-pressed', String(showText));
    el('showPassword').setAttribute('aria-label', showText ? '隐藏密码' : '显示密码');
    el('showPassword').querySelector('use').setAttribute('href', showText ? '#eye-off' : '#eye');
  }

  el('showPassword').onclick = () => setPasswordVisible(el('password').type === 'password');
  el('loginForm').onsubmit = e => {
    e.preventDefault();
    task(async () => {
      const data = await api('/login', { username: el('username').value.trim(), password: el('password').value });
      csrf = data.csrf;
      el('password').value = '';
      setPasswordVisible(false);
      await refresh();
    }, 'loginError', e.currentTarget);
  };

  for (const [key, name] of Object.entries(names)) {
    const button = make('button', '', name);
    button.dataset.status = key;
    button.onclick = () => {
      filter = key;
      page = 1;
      render();
    };
    el('filters').append(button);
  }
  el('search').oninput = () => { page = 1; render(); };
  el('clearFilters').onclick = () => { el('search').value = ''; page = 1; filter = 'all'; render(); };
  el('prev').onclick = () => { page--; render(); };
  el('next').onclick = () => { page++; render(); };
  el('refresh').onclick = () => task(refresh, 'notice');
  document.addEventListener('click', e => {
    if (!el('account').contains(e.target)) el('account').open = false;
  });
  document.addEventListener('keydown', e => {
    if (e.key === 'Escape' && el('account').open) {
      el('account').open = false;
      el('account').querySelector('summary').focus();
    }
  });

  for (const dialog of document.querySelectorAll('dialog')) {
    dialog.addEventListener('cancel', e => { if (busy) e.preventDefault(); });
    dialog.querySelectorAll('[data-close]').forEach(button => {
      button.onclick = () => { if (!busy) dialog.close(); };
    });
  }

  function openEditor(user) {
    selected = user;
    const activate = user.status === 'pending' || !user.enabled;
    el('editTitle').textContent = activate ? '开通用户' : '修改用户';
    el('editUser').textContent = user.username + ' · ID ' + user.id;
    el('enabled').checked = true;
    const whole = Math.floor(user.quota_bytes / 1e9);
    const remainder = String(user.quota_bytes % 1e9).padStart(9, '0').replace(/0+$/, '');
    el('quota').value = String(whole) + (remainder ? '.' + remainder : '');
    el('quotaHint').textContent = '已用 ' + formatSize(user.used_bytes) + '。填写 0 表示不限流量。';
    el('expiry').value = user.expires_at ? beijing(user.expires_at) : '';
    el('resetUsage').checked = false;
    message('editError');
    editHints();
    el('edit').showModal();
  }

  function editHints() {
    const t = expires();
    el('expiryHint').textContent = t ? (t <= now() ? '该时间已过，请调整后开通。' : '到期后将无法连接。') : '时间留空表示永不到期。';
    el('save').textContent = el('resetUsage').checked ? '下一步' :
      el('enabled').checked && (!selected.enabled || selected.status === 'pending') ? '确认开通' : '保存修改';
  }
  el('editForm').oninput = editHints;
  for (const button of document.querySelectorAll('[data-days]')) {
    button.onclick = () => {
      const days = Number(button.dataset.days);
      const t = Math.max(expires() || 0, now()) + days * 86400;
      if (days && t > 253402271999) return message('editError', '到期时间超出可选范围。');
      el('expiry').value = days ? beijing(t) : '';
      message('editError');
      editHints();
    };
  }

  function ask(title, text, action, fn) {
    confirmation = fn;
    el('confirmTitle').textContent = title;
    el('confirmMessage').textContent = text;
    el('confirm').textContent = action;
    message('confirmError');
    el('confirmDialog').showModal();
  }
  el('confirmForm').onsubmit = e => {
    e.preventDefault();
    if (confirmation) task(confirmation, 'confirmError', e.currentTarget);
  };
  el('confirmDialog').onclose = () => { confirmation = null; };

  async function saveUser(id, payload) {
    await api('/users/' + id, payload);
    if (el('confirmDialog').open) el('confirmDialog').close();
    if (el('edit').open) el('edit').close();
    toast('用户设置已保存');
    try {
      await refresh();
    } catch (error) {
      if (!(error instanceof SessionEnded)) message('notice', '已保存，但列表更新失败。请点击刷新核对。');
    }
  }

  function disable(user) {
    ask('禁用用户', '确认禁用「' + user.username + '」？停用后该用户将无法连接，原配额和流量记录会保留。',
        '确认禁用', () => saveUser(user.id, {
          enabled: false, quota_bytes: user.quota_bytes, expires_at: user.expires_at, reset_usage: false
        }));
  }

  el('editForm').onsubmit = e => {
    e.preventDefault();
    const user = selected;
    const data = {
      enabled: el('enabled').checked,
      quota_bytes: parseQuota(),
      expires_at: expires(),
      reset_usage: el('resetUsage').checked
    };
    const fail = text => message('editError', text);
    if (data.quota_bytes === null) return fail('请填写有效的非负 GB 数值，最多 9 位小数。');
    if (!Number.isSafeInteger(data.expires_at) || data.expires_at < 0) return fail('请检查到期日期和时间。');
    if (data.enabled && data.expires_at && data.expires_at <= now()) return fail('开通用户时请选择未来时间，或选择永不到期。');
    if (data.enabled && !data.reset_usage && data.quota_bytes && data.quota_bytes <= user.used_bytes) {
      return fail('当前配额已用完。请增加配额、设为不限或重置已用流量。');
    }
    message('editError');
    const submit = () => saveUser(user.id, data);
    if (data.reset_usage) {
      ask('确认重置流量', '将清零「' + user.username + '」已用的 ' + formatSize(user.used_bytes) +
        ' 上下行流量，并保存本次修改。' + (!data.enabled ? '该用户也会被停用。' : '') +
        '\n流量记录无法恢复。', '确认重置并保存', submit);
    } else if (!data.enabled && user.enabled) {
      ask('禁用用户', '确认禁用「' + user.username + '」并保存本次修改？停用后该用户将无法连接。', '确认禁用', submit);
    } else {
      task(submit, 'editError', e.currentTarget);
    }
  };

  el('changePassword').onclick = () => {
    el('account').open = false;
    el('passwordForm').reset();
    el('passwordUser').value = el('adminName').textContent;
    message('passwordError');
    el('passwordDialog').showModal();
  };
  el('passwordDialog').onclose = () => el('passwordForm').reset();
  el('passwordForm').onsubmit = e => {
    e.preventDefault();
    const old_password = el('current').value;
    const new_password = el('newPassword').value;
    if ([old_password, new_password].some(p => Array.from(p).length < 10 || Array.from(p).length > 128 || !p.trim())) {
      return message('passwordError', '当前密码和新密码均需为 10 至 128 个字符。');
    }
    if (old_password === new_password) return message('passwordError', '新密码不能与当前密码相同。');
    if (new_password !== el('repeat').value) return message('passwordError', '两次输入的新密码不一致。');
    task(async () => {
      await api('/password', { old_password, new_password });
      resetSession();
      toast('密码已修改，请使用新密码登录。');
    }, 'passwordError', e.currentTarget);
  };
  el('logout').onclick = () => {
    el('account').open = false;
    task(async () => { await api('/logout', {}); resetSession(); }, 'notice');
  };
  task(async () => {
    try {
      await refresh();
    } catch (error) {
      if (!(error instanceof SessionEnded)) resetSession(error.message);
    }
  }, 'loginError');
})();
