'use strict';

// Player counts are sample data; the mode belongs to the configured endpoint.
const modes = {mirage:'Mirage', awp:'AWP', sandstone:'Sandstone', dust2:'Dust2', aim:'AIM', retake:'Retake', bhop:'BHOP', dm:'DM'};
const demo = [
  [1, 'Mirage #1', 'mirage', 'de_mirage', 29, 32],
  [2, 'AWP #2', 'awp', 'awp_lego_2_4ill', 24, 32],
  [5, 'WH+BHOP Mirage #5', 'mirage', 'de_mirage', 0, 32],
  [7, 'FPS+ Mirage #7', 'mirage', 'de_mirage_fps', 4, 32],
  [9, 'Winter Dust2 #9', 'dust2', 'de_dust2_christmas', 10, 32],
  [11, 'Winter Mirage #11', 'mirage', 'de_mirage_christmas', 1, 32],
  [12, 'BHOP #12', 'bhop', 'bhop_emevaelx3', 2, 20],
  [13, 'Deathmatch #13', 'dm', 'de_mirage', 8, 24],
  [17, 'Retake #17', 'retake', 'de_inferno', 10, 10],
  [18, 'Mirage #18', 'mirage', 'de_mirage', 3, 32],
  [21, 'AIM #21', 'aim', 'aim_redline', 0, 16],
  [23, 'Mirage #23', 'mirage', '', 0, 32],
  [27, 'Sandstone #27', 'sandstone', 'sandstone_new', 12, 32],
  [32, 'BHOP Mirage #32', 'mirage', 'de_mirage', 3, 32],
  [42, 'Winter BHOP AWP #42', 'awp', 'awp_lego_2_winter', 4, 32],
];
const endpoints = demo.map(([id, name, mode, map, players, max]) => ({
  id, name, mode, map, players, max, alias:'cs'+id+'.example', port:27015,
}));
const mapNames = {
  de_ancient:'Ancient', de_anubis:'Anubis', de_dust2:'Dust2', de_inferno:'Inferno',
  de_mirage:'Mirage', de_nuke:'Nuke', de_overpass:'Overpass', de_mirage_fps:'Mirage FPS',
  de_mirage_christmas:'Mirage Christmas', de_dust2_christmas:'Dust2 Christmas',
  awp_lego_2_4ill:'AWP Lego 2 · 4ill', awp_lego_2_winter:'AWP Lego 2 Winter',
  bhop_emevaelx3:'Bhop Emevaelx3', aim_redline:'Aim Redline', sandstone_new:'Sandstone',
};
let view, page, mode, freeOnly, sort, ascending, selected, notice, pending, timer;
const limit = 5;
const hud = document.querySelector('#hud');
const opener = document.querySelector('#open');
const scenario = document.querySelector('#scenario');
function servers() {
  if (scenario.value === 'empty') return [];
  if (scenario.value === 'custom') return endpoints.filter(s => s.map && !['de_mirage','de_inferno'].includes(s.map));
  return endpoints;
}
const online = s => scenario.value !== 'offline' && Boolean(s.map);
const publicAddress = s => s.alias + ':' + s.port;
const allowJoin = s => online(s) && s.max > 0 && s.players < s.max;
const mapFileName = s => s.map.split(/[\\/]/).pop();
const mapKey = s => mapFileName(s).toLowerCase();
const mapName = s => Object.hasOwn(mapNames, mapKey(s)) ? mapNames[mapKey(s)] : mapKey(s);
const mapImage = s => Object.hasOwn(mapNames, mapKey(s)) ? 'maps/'+mapKey(s)+'.webp' : '';
const esc = v => String(v).replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
function btn(action, label, cls='', extra='') {
  return `<button data-action="${action}" class="${cls}" ${extra}>${label}</button>`;
}
const arrow = '<span class="chev" aria-hidden="true">›</span>';
function header(title) {
  return `<header><div><div class="brand"><span class="mark" aria-hidden="true"><i></i><i></i><i></i></span>4ILL.RU</div>
    <h1 id="title" tabindex="-1">${esc(title)}</h1></div>${btn('close','×','icon close','aria-label="Закрыть"')}</header>`;
}
const foot = (...items) => '<div class="footer">' + items.join('') + '</div>';
const back = () => btn('back','‹ Назад','flat');
function pager(n, index) {
  const pages = Math.ceil(n / limit);
  if (pages < 2) return '';
  return `<div class="pager">${btn('prev','‹','icon','aria-label="Предыдущая страница" '+(index === 0 ? 'disabled' : ''))}
    <span>${index + 1} / ${pages}</span>${btn('next','›','icon','aria-label="Следующая страница" '+(index+1 >= pages ? 'disabled' : ''))}</div>`;
}
const message = () => notice ? `<p class="notice ${notice.error ? 'error' : ''}" role="status">${esc(notice.text)}</p>` : '';
function facts(entries) {
  return '<dl class="facts">' + entries.map(([k,v]) => `<div><dt>${esc(k)}</dt><dd>${esc(v)}</dd></div>`).join('') + '</dl>';
}
function modeButton(key, label, count) {
  return btn('mode-'+key, esc(label)+' <b>'+count+'</b>', '', `aria-pressed="${mode===key}" aria-label="${esc(label)}, онлайн: ${count}"`);
}
function modeBar(all) {
  const sums = new Map([['all',0]]);
  for (const s of all) {
    const count = online(s) ? s.players : 0;
    sums.set('all', sums.get('all') + count);
    sums.set(s.mode, (sums.get(s.mode) || 0) + count);
  }
  const tabs = [modeButton('all','Все',sums.get('all'))];
  const ordered = Object.keys(modes).filter(key => sums.has(key)).sort((a,b) => sums.get(b)-sums.get(a));
  for (const key of ordered) tabs.push(modeButton(key,modes[key],sums.get(key)));
  return '<div class="switch" role="group" aria-label="Режимы и игроки онлайн">'+tabs.join('')+'</div>';
}
function occupancy(s) {
  return s.max > 0 ? Math.min(100, Math.round(100*s.players/s.max)) : 0;
}
function column(key, label) {
  const current = sort === key;
  return btn('sort-'+key,label + (current ? (ascending ? ' ↑' : ' ↓') : ''),current ? 'chosen' : '',
    `aria-label="Сортировать по ${{map:'карте',name:'имени',players:'онлайну'}[key]}"`);
}
function row(s) {
  const ok = online(s);
  const full = ok && s.max > 0 && s.players >= s.max;
  const path = ok && mapImage(s);
  const image = path ? `<img alt="" src="${path}">` : '—';
  const percent = occupancy(s);
  const tone = percent <= 40 ? 'low' : percent <= 75 ? 'medium' : 'high';
  const count = ok ? `<span class="count">${s.players} <em>/ ${s.max || '—'}</em></span>
    <span class="track ${tone}"><i style="width:${percent}%"></i></span>` : '<small>Без ответа</small>';
  return btn('server',`<span class="thumb">${image}</span><span><b>${esc(s.name)}</b>
    <small>${ok ? esc(mapName(s)) + (full ? ' · Мест нет' : '') : 'Карта неизвестна'}</small></span><span>${count}</span>${arrow}`,
    'server',`data-id="${s.id}"`);
}
function list() {
  if (scenario.value === 'loading' && pending && !hasSnapshot) {
    return '<div class="empty" role="status"><h2>Получаем список…</h2></div>'+foot(btn('close','В игру','primary bottom-action'));
  }
  const all = servers();
  const options = all.filter(s => (mode === 'all' || s.mode === mode) && (!freeOnly || allowJoin(s))).sort((a,b) => {
    if (online(a) !== online(b)) return online(a) ? -1 : 1;
    if (!online(a)) return 0; // Stable sort preserves configuration order for offline rows.
    const cmp = sort === 'players' ? a.players-b.players
      : (sort === 'map' ? mapName(a) : a.name).localeCompare(sort === 'map' ? mapName(b) : b.name,'ru',{numeric:true});
    return ascending ? cmp : -cmp;
  });
  page = Math.min(page, Math.max(0, Math.ceil(options.length/limit)-1));
  let body = '';
  if (options.length) {
    body = `<div class="grid">${column('map','КАРТА')}${column('name','СЕРВЕР')}${column('players','ОНЛАЙН')}</div>
      <div class="rows">${options.slice(page*limit,(page+1)*limit).map(row).join('')}</div>`;
  } else {
    body = `<div class="empty"><h2>${all.length ? 'Свободных мест не найдено' : 'Список серверов пуст'}</h2>
      ${all.length ? btn('free','Снять фильтр мест') : ''}</div>`;
  }
  return modeBar(all) + body + message() + foot(
    btn('free','Есть места','free-filter',`aria-pressed="${freeOnly}"`), pager(options.length,page), '<div class="tools bottom-action">',
    btn('refresh',pending?'Обновление…':'Обновить','',pending?'disabled':''),
    btn('close','В игру','primary'), '</div>');
}
function detail() {
  const s = selected;
  const ok = online(s);
  const status = !ok ? 'Нет ответа' : s.max < 1 ? 'Число мест неизвестно' : s.players >= s.max ? 'Свободных мест нет' : 'Свободных мест · '+(s.max-s.players);
  const path = ok && mapImage(s);
  const hero = path ? `style="background-image:linear-gradient(0deg,#152022ed,transparent),url(${path})"` : '';
  return `<div class="detail-hero" ${hero}><div><span>Карта</span><b>${ok ? esc(mapFileName(s)) : 'Карта неизвестна'}</b></div></div>`
    + facts([['Игроки',ok ? s.players+' / '+(s.max || '—') : '—'], ['Состояние',status]])
    + '<p class="detail-note">Для подключения введите в консоли игры</p><code class="command">connect '+esc(publicAddress(s))+'</code>'
    + message() + foot(back(),btn('chat','Отправить адрес себе в чат','primary'));
}
function render(focusTitle=false) {
  hud.hidden = view === 'closed';
  opener.hidden = !hud.hidden;
  if (hud.hidden) { opener.focus(); return; }
  const screens = {list:['Серверы',list], detail:[selected?.name,detail]};
  const last = document.activeElement?.dataset;
  const [title, body] = screens[view];
  hud.innerHTML = header(title)+'<div class="content">'+body()+'</div>';
  if (focusTitle) document.querySelector('#title').focus({preventScroll:true});
  else if (last?.action) {
    const target = Array.from(hud.querySelectorAll('button')).find(b => !b.disabled && b.dataset.action===last.action && b.dataset.id===last.id);
    (target || document.querySelector('#title')).focus({preventScroll:true});
  }
}
function stopRefresh() { clearTimeout(timer); pending=false; }
let hasSnapshot;
function reset() {
  stopRefresh(); view='list'; selected=null; notice=null; page=0; mode='all'; freeOnly=false;sort='players';ascending=false;
  hasSnapshot = scenario.value !== 'loading';
  if (!hasSnapshot) {
    pending=true;
    timer=setTimeout(() => {pending=false;hasSnapshot=true;render();},1000);
  }
  render();
}
function goBack() {
  view = view === 'detail' ? 'list' : 'closed';
}
hud.addEventListener('click', event => {
  const button = event.target.closest('button');
  if (!button || button.disabled) return;
  const action = button.dataset.action;
  const oldView=view;
  notice=null;
  if (action === 'close') view='closed';
  else if (action === 'back') goBack();
  else if (action === 'prev' || action === 'next') {
    const step = action === 'next' ? 1 : -1;
    page+=step;
  } else if (action.startsWith('mode-')) {mode=action.slice(5);page=0;}
  else if (action==='free') {freeOnly=!freeOnly;page=0;}
  else if (action.startsWith('sort-')) {
    const key=action.slice(5); ascending = sort===key ? !ascending : key!=='players';sort=key;page=0;
  } else if (action === 'refresh') {
    pending=true;
    timer=setTimeout(() => {pending=false;notice={text:'Список обновлён.'};render();},450);
  } else if (action === 'server') {
    selected=servers().find(s => s.id===Number(button.dataset.id));
    if (!selected) return;
    view='detail';
  } else if (action==='chat') notice={text:'Личный чат · connect '+publicAddress(selected)};
  if (view!==oldView) stopRefresh();
  render(view!==oldView);
});
opener.addEventListener('click',() => {reset();document.querySelector('#title').focus();});
scenario.addEventListener('change',() => reset());
document.addEventListener('keydown',e => {
  if (e.key!=='Escape' || view==='closed' || e.target.tagName==='SELECT') return;
  stopRefresh();notice=null;goBack();render(true);
});
reset();
