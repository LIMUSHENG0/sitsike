'use strict';

(() => {
  const el = id => document.getElementById(id);
  const names = {
    all: '全部', online: '在线', pending: '待审核', active: '已开通', disabled: '已停用',
    expired: '已到期', exhausted: '流量用完', unavailable: '不可用'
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
    document.title = (id === 'dashboard' ? views[view] : '管理员登录') + ' · sitsike';
  }

  const views = { home: '总览', users: '用户管理', servers: '服务器', logs: '访问日志' };
  const events = {
    target: ['访问目标', 'live'], register: ['注册', 'people'], login: ['登录', 'lock', 'good'],
    connect: ['连接', 'live', 'good'], disconnect: ['断开连接', 'exit', 'neutral'],
    logout: ['退出登录', 'exit', 'neutral'], denied: ['拒绝访问', 'disable', 'warn'],
    expired: ['到期', 'clock', 'warn'], 'member.update': ['更新用户', 'pen'],
    'server.add': ['添加服务器', 'plus'], 'server.enable': ['启用服务器', 'check', 'good'],
    'server.disable': ['停用服务器', 'disable', 'warn'], 'server.ticket': ['生成票据', 'lock'],
    'server.enroll': ['服务器接入', 'machine', 'good'], terms: ['同意条款', 'check'],
    'server.ready': ['服务器就绪', 'machine', 'good'], 'admin.login': ['管理员登录', 'shield'],
    'admin.password': ['修改管理密码', 'lock']
  };
  let servers = [], view = 'home', nextBefore = null, expiryTimer, enrollmentExpires = 0;
  const svgNS = 'http://www.w3.org/2000/svg';
  function svg(tag, attrs = {}) {
    const node = document.createElementNS(svgNS, tag);
    for (const [key, value] of Object.entries(attrs)) node.setAttribute(key, value);
    return node;
  }
  function icon(name, extra = '') {
    const node = svg('svg', { class: 'ico ' + extra, 'aria-hidden': true });
    node.append(svg('use', { href: '#' + name }));
    return node;
  }
  function drawWaves() {
    for (const layer of document.querySelectorAll('.flow')) {
      layer.setAttribute('viewBox', '0 0 500 220');
      layer.setAttribute('preserveAspectRatio', 'none');
      for (let i = 0; i < 27; i++) {
        const d = 'M-5 ' + (204 + i * 2.5) + ' C180 ' + (34 + i * 10) +
          ' 275 ' + (368 - i * 8) + ' 510 ' + (28 + i * 6);
        layer.append(svg('path', {fill: 'none', stroke: '#baedff', opacity: '.2', 'stroke-width': '.7', d}));
        if (i % 8 === 0) layer.append(svg('path', {class:'spark', fill:'none', stroke:'#d3fcff',
          'stroke-width':1.7, 'stroke-linecap':'round', pathLength:100 + i, d}));
      }
    }
  }
  function setMotion(reduced) {
    document.documentElement.classList.toggle('reduced', reduced);
    el('lessMotion').setAttribute('aria-pressed', String(reduced));
  }
  drawWaves();
  try { setMotion(localStorage.getItem('sitsike.reduceMotion') === '1'); } catch {}
  el('lessMotion').onclick = () => {
    const reduced = !document.documentElement.classList.contains('reduced');
    setMotion(reduced);
    try { localStorage.setItem('sitsike.reduceMotion', reduced ? '1' : '0'); } catch {}
  };

  function resetSession(note = '') {
    csrf = '';
    users = [];
    servers = [];
    view = 'home';
    filter = 'all';
    page = 1;
    selected = null;
    confirmation = null;
    nextBefore = null;
    clearEnrollment();
    el('account').open = false;
    document.querySelectorAll('dialog[open]').forEach(d => d.close());
    for (const id of ['rows','ranking','machineList','latest','timeline','serversList','adminName','avatar',
      'assign','logServer','logUser','serverFilter','editUser','quotaHint','deadline','toast',
      'confirmMessage','total','pending','online','waiting','liveServers','traffic','sent','received',
      'resultCount','updated']) el(id).replaceChildren();
    for (const button of el('filters').children) button.textContent = names[button.dataset.status];
    el('editLogs').onclick = null;
    el('search').value = '';
    el('logAction').value = '';
    for (const form of document.forms) form.reset();
    setPasswordVisible(false);
    message('notice');
    message('toast');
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
    document.body.setAttribute('aria-busy','true');
    const controls = Array.from(document.querySelectorAll('button:not([disabled])'));
    controls.forEach(b => { b.disabled = true; });
    const fields = form ? Array.from(form.querySelectorAll('input:not([disabled]):not([readonly])')) : [];
    const selects = Array.from(document.querySelectorAll('select:not([disabled])'));
    selects.forEach(s => { s.disabled = true; });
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
      selects.forEach(s => { s.disabled = false; });
      busy = false;
      document.body.removeAttribute('aria-busy');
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

  function action(label, glyph, fn, cls = '', text = '') {
    const b = make('button', cls);
    b.type = 'button';
    b.title = label;
    b.setAttribute('aria-label', label);
    if (glyph) b.append(icon(glyph));
    if (text) b.append(text);
    b.onclick = () => { if (!busy) fn(); };
    return b;
  }
  function avatar(u) {
    return make('span', 'avatar v' + (u.id % 5), Array.from(u.username)[0].toUpperCase());
  }
  function badge(text, cls) {
    return make('span','badge ' + cls, text);
  }
  function clipped(text) {
    const label = make('bdi', 'clip', text);
    label.title = text;
    return label;
  }
  function byId(id) {
    return servers.find(s => s.id === id);
  }
  function renderRow(user) {
    const row = make('tr');
    const account = make('td');
    const who = action('详情 ' + user.username, '', () => openEditor(user), 'who');
    const name = make('div');
    name.append(clipped(user.username), make('span', 'meta', 'ID ' + user.id));
    who.append(avatar(user), name);
    account.append(who);
    const state = make('td');
    state.append(badge(names[user.status], user.status));
    const node = make('td');
    node.append(clipped(byId(user.server_id)?.name || '默认服务器'));
    const speeds = make('td', '', '↓ ' + (user.download_mbps || '不限'));
    speeds.append(make('span', 'meta', '↑ ' + (user.upload_mbps || '不限')));
    const last = timeCell(user.last_seen, '从未在线');
    if (user.online) last.replaceChildren(make('span', 'online', '在线'));
    const cell = make('td');
    const buttons = make('div', 'row-buttons');
    const activate = user.status === 'pending' || !user.enabled;
    buttons.append(action((activate ? '开通 ' : '修改 ') + user.username, activate ? '' : 'pen',
      () => openEditor(user), activate ? 'open' : '', activate ? '开通' : ''));
    buttons.append(action('访问日志 ' + user.username, 'history', () => viewLogs(user.id)));
    if (!activate) buttons.append(action('禁用 ' + user.username, 'disable', () => disable(user), 'disable'));
    cell.append(buttons);
    row.append(account, state, node, usageCell(user), speeds,
      timeCell(user.expires_at, '永不到期', user.expires_at && user.expires_at <= now()), last, cell);
    ['','','服务器','流量 / 配额','限速 · Mbps','到期时间','最近在线',''].forEach((label,i) => {
      if (label) row.cells[i].dataset.label = label;
    });
    return row;
  }

  function matches(u, key) {
    if (key === 'unavailable') return !['active','pending'].includes(u.status);
    return key === 'all' || (key === 'online' ? u.online : u.status === key);
  }
  function filtered() {
    const query = el('search').value.trim().toLowerCase();
    const machine = Number(el('serverFilter').value);
    return users.filter(u => matches(u, filter) && (!machine || machine === u.server_id) &&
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
    for (const b of el('filters').children) {
      b.setAttribute('aria-pressed', String(filter === b.dataset.status));
      if (b.dataset.status === 'unavailable') b.hidden = filter !== 'unavailable';
    }
  }

  function noData(target, glyph, title) {
    const box = make('div', 'empty');
    box.append(icon(glyph), make('strong', '', title));
    target.replaceChildren(box);
  }

  function rankBar(u, max) {
    const bar = svg('svg', { class:'bar', 'aria-hidden':true });
    const fraction = max ? 100 / max : 0;
    bar.append(svg('rect', {width: u.used_bytes * fraction + '%', height:'100%', fill:'#4e71f3', rx:5}),
      svg('rect', {width: u.download_bytes * fraction + '%', height:'100%', fill:'#42c9cf', rx:5}));
    return bar;
  }
  function overview() {
    const rank = el('ranking');
    rank.replaceChildren();
    const sorted = users.filter(u => u.used_bytes > 0).sort((a,b) => b.used_bytes - a.used_bytes).slice(0,5);
    for (const [i,u] of sorted.entries()) {
      const button = action(u.username + ' · 下载 ' + formatSize(u.download_bytes) + ' · 上传 ' +
        formatSize(u.upload_bytes), '', () => openEditor(u), 'item');
      button.append(make('em', '', String(i + 1).padStart(2,'0')), avatar(u), clipped(u.username),
        rankBar(u, sorted[0].used_bytes), make('b', '', formatSize(u.used_bytes)));
      rank.append(button);
    }
    if (!sorted.length) noData(rank, 'rank', '暂无流量');
    const list = el('machineList');
    list.replaceChildren();
    for (const s of servers.slice(0,5)) {
      const button = action(s.name + ' · 查看用户', '', () => viewUsers('all',s.id), 'item');
      const compact = make('div','compact');
      compact.append(clipped(s.name), make('small', 'meta', s.assigned + ' 位用户'));
      button.append(icon('machine', s.enabled && s.online ? '' : 'off'), compact, serverBadge(s));
      list.append(button);
    }
    if (!servers.length) noData(list, 'machine', '暂无服务器');
    if (servers.length && servers.length <= 2 && users.length) {
      const split = make('div','distribution');
      const ring = svg('svg',{viewBox:'0 0 120 120', 'aria-hidden':true});
      const key = make('div','distribution-key');
      let start = 0;
      for (const [filterKey,color] of [['active','#486ff2'],['pending','#f6ae46'],['unavailable','#a4b4d2']]) {
        const n = users.filter(u => matches(u,filterKey)).length;
        if (n) {
          const share = n * 100 / users.length;
          const gap = share === 100 ? 0 : Math.min(.8,share/4);
          ring.append(svg('circle',{cx:60,cy:60,r:49,pathLength:100,fill:'none',stroke:color,'stroke-width':13,
            'stroke-dasharray':(share-gap) + ' 100','stroke-dashoffset':-start,transform:'rotate(-90 60 60)'}));
          start += share;
        }
        const item = action(names[filterKey] + ' ' + n + ' 人','',() => viewUsers(filterKey));
        const dot = svg('svg',{width:10,height:10,'aria-hidden':true});
        dot.append(svg('circle',{cx:5,cy:5,r:4.5,fill:color}));
        item.append(dot,names[filterKey],make('b','',n));
        key.append(item);
      }
      const holder = make('div','ring');
      const center = make('div','',users.length);
      center.append(make('small','','全部用户'));
      holder.append(ring,center);
      split.append(holder,key);
      list.append(split);
    }
  }

  function selectOptions(id, all, values) {
    const select = el(id);
    const old = select.value;
    select.replaceChildren(new Option(all, ''), ...values.map(([text, value]) => new Option(text,value)));
    if (old && values.some(([,value]) => String(value) === old)) select.value = old;
  }
  function summary(t) {
    const count = key => users.filter(u => matches(u,key)).length;
    el('total').textContent = users.length;
    el('pending').textContent = el('waiting').textContent = count('pending');
    el('pending').hidden = count('pending') === 0;
    el('online').textContent = count('online');
    el('liveServers').replaceChildren(String(servers.filter(s => s.online && s.enabled).length), make('small','', ' / ' + servers.length));
    const sum = key => formatSize(users.reduce((n, x) => n + x[key], 0));
    const [num, unit] = sum('used_bytes').split(' ');
    el('traffic').replaceChildren(num, make('small', '', ' ' + unit));
    el('received').textContent = sum('download_bytes');
    el('sent').textContent = sum('upload_bytes');
    el('updated').textContent = beijing(t).slice(11) + ' 更新';
    for (const b of el('filters').children) {
      const key = b.dataset.status;
      b.replaceChildren(names[key], make('span', 'count', count(key)));
    }
    const machines = servers.map(s => [s.name, s.id]);
    selectOptions('serverFilter','全部服务器',machines);
    selectOptions('logServer','全部服务器',machines);
    selectOptions('logUser','全部用户',users.map(u => [u.username + ' · #' + u.id, u.id]));
  }

  function switchPage(name) {
    view = name;
    for (const key of Object.keys(views)) el(key + 'View').hidden = key !== name;
    for (const b of document.querySelectorAll('[data-view]')) {
      if (b.dataset.view === name) b.setAttribute('aria-current','page');
      else b.removeAttribute('aria-current');
    }
    el('title').textContent = views[name];
    document.title = views[name] + ' · sitsike';
    window.scrollTo(0,0);
    message('toast');
    el('account').open = false;
  }

  function navigate(name) {
    if (busy) return;
    switchPage(name);
    if (name === 'home' || name === 'logs') task(() => loadLogs(), 'notice');
  }

  function viewUsers(key, serverId = '') {
    filter = key;
    el('serverFilter').value = serverId;
    el('search').value = '';
    page = 1;
    render();
    navigate('users');
  }
  function viewLogs(uid = '', serverId = '') {
    el('logUser').value = uid;
    el('logServer').value = serverId;
    el('logAction').value = '';
    navigate('logs');
  }

  function logRow(log) {
    const [label,glyph,tone] = Object.hasOwn(events,log.action) ? events[log.action] : [log.action,'history'];
    const row = make('div','event');
    const name = clipped(log.username || (log.uid ? '#' + log.uid : '管理端'));
    name.classList.add('identity');
    const machine = clipped(log.server_name || byId(log.server_id)?.name || '—');
    machine.classList.add('machine');
    const detail = typeof log.detail === 'string' && !log.detail.startsWith('[') && log.detail !== log.server_name ? log.detail : '';
    const note = make('bdi','note',detail);
    row.append(icon(glyph,tone), make('span','topic',label), name, machine, note,
      make('time','',beijing(log.at).replace('T',' ')));
    return row;
  }
  async function loadLogs(append = false) {
    const home = view === 'home';
    const target = home ? el('latest') : el('timeline');
    const query = new URLSearchParams();
    if (!home) {
      for (const [key,id] of [['uid','logUser'],['server_id','logServer'],['action','logAction']]) {
        if (el(id).value) query.set(key,el(id).value);
      }
      if (append && nextBefore) query.set('before',nextBefore);
      el('moreLogs').hidden = true;
    }
    if (!append) target.replaceChildren(make('span','spinner'));
    try {
      const data = await api('/logs' + (query.toString() ? '?' + query : ''));
      if (!Array.isArray(data.logs)) throw new Error('日志数据不完整。');
      if (!append) target.replaceChildren();
      target.append(...(home ? data.logs.slice(0,5) : data.logs).map(logRow));
      if (!target.childElementCount) noData(target,'history','暂无匹配的访问记录');
      if (!home) {
        nextBefore = data.next_before;
        el('moreLogs').hidden = !nextBefore;
      }
    } catch (error) {
      if (error instanceof SessionEnded) throw error;
      if (!append) noData(target,'history','日志暂不可用');
      else el('moreLogs').hidden = false;
      message('notice', error.message);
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
      servers = Array.isArray(data.servers) ? data.servers : [];
      offset = data.server_time - Math.floor(Date.now() / 1000);
      csrf = data.csrf;
      el('adminName').textContent = data.username;
      el('avatar').textContent = Array.from(data.username)[0]?.toUpperCase() || '管';
      summary(data.server_time);
      overview();
      render();
      renderServers();
      message('notice');
      const first = desktop.hidden;
      show('dashboard');
      if (first) switchPage(view);
      if (view === 'home' || view === 'logs') await loadLogs();
    } finally {
      el('refresh').removeAttribute('aria-busy');
    }
  }

  el('allUsers').onclick = () => viewUsers('all');
  el('onlineUsers').onclick = () => viewUsers('online');
  el('waitingUsers').onclick = () => viewUsers('pending');
  el('serverCount').onclick = () => navigate('servers');
  el('serverFilter').onchange = () => { page = 1; render(); };
  for (const button of document.querySelectorAll('[data-view],[data-go]')) {
    button.onclick = () => {
      if (button.dataset.go === 'users') viewUsers('all');
      else if (button.dataset.go === 'logs') viewLogs();
      else navigate(button.dataset.view || button.dataset.go);
    };
  }
  selectOptions('logAction', '全部事件', Object.entries(events).map(([key,[label]]) => [label,key]));
  for (const id of ['logUser','logServer','logAction']) el(id).onchange = () => task(() => loadLogs(),'notice');
  el('resetLogs').onclick = () => viewLogs();
  el('moreLogs').onclick = () => task(() => loadLogs(true),'notice');

  function serverBadge(s) {
    if (!s.enabled) return badge('已停用','disabled');
    if (!s.online) return s.last_seen || s.id === 1 ? badge('离线','offline') : badge('待接入','pending');
    return badge('在线','active');
  }
  function renderServers() {
    const list = el('serversList');
    list.replaceChildren();
    for (const s of servers) {
      const card = make('section','server panel');
      const top = make('div','server-top');
      const name = make('h2','',s.name);
      if (s.id === 1) name.append(make('small','','默认服务器'));
      top.append(icon('machine'),name,serverBadge(s));
      const details = make('div','server-main');
      for (const [label,value] of [['域名',s.host],['地址', s.address + ' · UDP ' + s.port],
        ['分配用户',s.assigned],['最近在线',s.last_seen ? beijing(s.last_seen).replace('T',' ') : '—']]) {
        const row = make('div','server-data');
        row.append(make('span','',label), make('bdi','',value));
        details.append(row);
      }
      const buttons = make('div','server-actions');
      buttons.append(action('查看用户 ' + s.name,'people',() => viewUsers('all',s.id),'link','用户'),
        action('查看日志 ' + s.name,'history',() => viewLogs('',s.id),'link','日志'));
      if (s.id !== 1) {
        if (s.enabled) buttons.append(action('重新接入 ' + s.name,'',() => serverChange(s,'enroll'),'link','重新接入'));
        const label = s.enabled ? '停用' : '启用';
        buttons.append(action(label + ' ' + s.name,'',() => serverChange(s,s.enabled ? 'disable' : 'enable'),
          'button' + (s.enabled ? ' disable' : ''),label));
      }
      card.append(top,details,buttons);
      list.append(card);
    }
    if (!servers.length) noData(list,'machine','暂无服务器');
  }

  async function afterServer(data, enrolled) {
    if (el('serverDialog').open) el('serverDialog').close();
    if (el('confirmDialog').open) el('confirmDialog').close();
    switchPage('servers');
    if (enrolled) {
      if (data.command && data.enrollment_token && data.expires_at) showEnrollment(data);
      else toast('未收到接入指令，请刷新并重新接入。');
    } else toast('服务器设置已保存');
    try {
      await refresh();
    } catch (error) {
      if (!(error instanceof SessionEnded)) message('notice', '已保存，但列表刷新失败。请点击刷新核对。');
    }
  }

  function serverChange(server, op) {
    const name = '「' + server.name + '」';
    const [label,text] = {
      enable:['启用','确认启用' + name + '？'],
      disable:['停用','确认停用' + name + '？其 ' + server.assigned + ' 位用户将无法通过这台服务器连接。'],
      enroll:['重新接入','为' + name + '重新生成一次性票据？旧票据将失效，成功接入后原连接会断开。']
    }[op];
    ask(label + '服务器', text, '确认' + label, async () => {
      const data = await api('/servers/' + server.id, { action: op });
      await afterServer(data, op === 'enroll');
    });
    el('confirm').classList.toggle('danger',op !== 'enable');
    el('confirm').classList.toggle('primary',op === 'enable');
  }

  el('addServer').onclick = () => {
    el('serverForm').reset();
    message('serverError');
    el('serverDialog').showModal();
  };
  el('serverForm').onsubmit = e => {
    e.preventDefault();
    const name = el('serverName').value.trim();
    const host = el('serverHost').value.trim().toLowerCase();
    const address = el('address').value.trim();
    const port = el('serverPort').valueAsNumber;
    if (!name) return message('serverError','请填写服务器名称。');
    const labels = host.split('.');
    if (labels.length < 2 || /^\d+$/.test(labels[labels.length-1]) ||
      ['invalid','local','localhost','internal'].includes(labels[labels.length-1]) ||
      !labels.every(x => /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/.test(x))) {
      return message('serverError','请填写完整 ASCII 域名，不含协议、端口和路径。');
    }
    const parts = address.split('.');
    if (parts.length !== 4 || !parts.every(x => /^(?:0|[1-9]\d{0,2})$/.test(x) && Number(x) < 256)) {
      return message('serverError','请填写有效的公网 IPv4 地址。');
    }
    task(async () => {
      const data = await api('/servers',{ name,host,address,port });
      await afterServer(data,true);
    },'serverError',e.currentTarget);
  };

  function clearEnrollment() {
    clearInterval(expiryTimer);
    enrollmentExpires = 0;
    el('command').value = el('ticket').value = '';
    el('ticket').type = 'password';
    el('showToken').setAttribute('aria-pressed','false');
    el('showToken').setAttribute('aria-label','显示票据');
    el('showToken').querySelector('use').setAttribute('href','#eye');
    message('copyStatus');
  }
  function showEnrollment(data) {
    clearEnrollment();
    enrollmentExpires = data.expires_at;
    el('command').value = data.command;
    el('ticket').value = data.enrollment_token;
    const displayName = data.server.name;
    data = null;
    const update = () => {
      const t = enrollmentExpires - now();
      if (t <= 0) {
        clearEnrollment();
        el('enroll').close();
        toast('票据已过期，请在服务器列表重新接入。');
        return;
      }
      el('deadline').textContent = displayName + ' · 票据剩余 ' + Math.floor(t/60) + ' 分 ' + (t%60) + ' 秒';
    };
    el('enroll').showModal();
    expiryTimer = setInterval(update,1000);
    update();
  }
  el('showToken').onclick = () => {
    const reveal = el('ticket').type === 'password';
    el('ticket').type = reveal ? 'text' : 'password';
    el('showToken').setAttribute('aria-pressed',String(reveal));
    el('showToken').setAttribute('aria-label',reveal ? '隐藏票据' : '显示票据');
    el('showToken').querySelector('use').setAttribute('href',reveal ? '#eye-off' : '#eye');
  };
  el('enroll').onclose = clearEnrollment;
  window.addEventListener('pagehide', () => {
    clearEnrollment();
    if (el('enroll').open) el('enroll').close();
  });
  for (const b of document.querySelectorAll('[data-copy]')) {
    b.onclick = async () => {
      if (now() >= enrollmentExpires) return;
      try {
        await navigator.clipboard.writeText(el(b.dataset.copy).value);
        message('copyStatus',b.dataset.copy === 'ticket' ? '票据已复制，粘贴后请清除剪贴板。' : '安装指令已复制。');
      } catch {
        el(b.dataset.copy).select();
        message('copyStatus','浏览器未允许复制，请手动复制。');
      }
    };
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
  el('clearFilters').onclick = () => viewUsers('all');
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
    el('downloadLimit').value = user.download_mbps || 0;
    el('uploadLimit').value = user.upload_mbps || 0;
    el('assign').replaceChildren(...servers.map(s => {
      const available = s.enabled && s.online;
      const option = new Option(s.name + (available ? '' : s.enabled ? ' · 离线' : ' · 已停用'),s.id);
      option.disabled = !available && s.id !== user.server_id;
      return option;
    }));
    el('assign').value = user.server_id || 1;
    el('editLogs').onclick = () => {
      el('edit').close();
      viewLogs(user.id);
    };
    const whole = Math.floor(user.quota_bytes / 1e9);
    const remainder = String(user.quota_bytes % 1e9).padStart(9, '0').replace(/0+$/, '');
    el('quota').value = String(whole) + (remainder ? '.' + remainder : '');
    el('quotaHint').textContent = '已用 ' + formatSize(user.used_bytes) + '。填写 0 表示不限流量。';
    el('expiry').value = user.expires_at ? beijing(user.expires_at) : '';
    el('resetUsage').checked = false;
    message('editError');
    editHints();
    el('edit').showModal();
    el('edit').scrollTop = 0;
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
    el('confirm').className = 'button danger';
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
          enabled: false, quota_bytes: user.quota_bytes, expires_at: user.expires_at, reset_usage: false,
          server_id: user.server_id, download_mbps: user.download_mbps, upload_mbps: user.upload_mbps
        }));
  }

  el('editForm').onsubmit = e => {
    e.preventDefault();
    const user = selected;
    const data = {
      enabled: el('enabled').checked,
      server_id: Number(el('assign').value),
      download_mbps: el('downloadLimit').valueAsNumber,
      upload_mbps: el('uploadLimit').valueAsNumber,
      quota_bytes: parseQuota(),
      expires_at: expires(),
      reset_usage: el('resetUsage').checked
    };
    const fail = text => message('editError', text);
    if (!byId(data.server_id)) return fail('请选择有效的服务器。');
    if (![data.download_mbps,data.upload_mbps].every(n => Number.isInteger(n) && n >= 0 && n <= 10000)) {
      return fail('限速请填写 0 至 10000 之间的整数。');
    }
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
    } else if (user.online && (data.server_id !== user.server_id ||
      data.download_mbps !== user.download_mbps || data.upload_mbps !== user.upload_mbps)) {
      ask('更新连接设置','「' + user.username + '」正在使用线路。修改服务器或限速后，需要重新连接。','确认保存',submit);
      el('confirm').className = 'button primary';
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
