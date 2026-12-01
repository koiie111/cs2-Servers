'use strict';

// All settings, endpoints and chat messages live only in this browser tab.
const demo = [
  ['Retake #17', 'de_mirage', 9, 10, 1],
  ['Deathmatch #13', 'de_dust2', 18, 24, 2],
  ['Public #1', 'de_inferno', 22, 24, 0],
  ['Public #2', 'de_nuke', 24, 24, 3],
  ['Retake #2', 'de_ancient', 6, 10, 1],
  ['Public #3', 'de_overpass', 0, 24, 0],
  ['Retake #3', 'de_anubis', 3, 10, 0],
  ['Public #4', '', 0, 24, 0],
];
const endpoints = demo.map(([name, map, players, max, bots], i) => ({
  id: i + 1, name, map, players, max, bots,
  address: '192.0.2.' + (10 + i), alias: 'cs' + (i + 1) + '.example', port: 27015,
}));
const settings = { language:'en', prefix:'[!servers]', commands:'servers', timeout:900, ttl:5, advert:120, bots:true };
let active, disk, view, page, adminPage, filter, sort, ascending, selected, notice, pending, timer;
const limit = 5;
const hud = document.querySelector('#hud');
const opener = document.querySelector('#open');
const role = document.querySelector('#role');
const scenario = document.querySelector('#scenario');
const isRoot = () => role.value === 'root';
function servers() {
  if (scenario.value === 'empty') return [];
  if (scenario.value === 'custom') return [{...endpoints[0], map:'workshop_arena', name:'Тренировка на пользовательских картах сообщества'}];
  return endpoints;
}
const online = s => scenario.value !== 'offline' && Boolean(s.map);
const shown = s => active.bots ? s.players : Math.max(0, s.players - s.bots);
const publicAddress = s => s.alias + ':' + s.port;
const allowJoin = s => online(s) && s.max > 0 && s.players < s.max;
const mapName = s => s.map.replace(/^de_/, '').replace(/^./, c => c.toUpperCase());
const mapImages = new Set(endpoints.map(s => s.map).filter(Boolean));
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
const activeFilter = (f, label) => btn('filter-'+f,label,'',`aria-pressed="${filter === f}"`);
function column(key, label) {
  const current = sort === key;
  return btn('sort-'+key,label + (current ? (ascending ? ' ↑' : ' ↓') : ''),current ? 'chosen' : '',
    `aria-label="Сортировать по ${{map:'карте',name:'имени',players:'онлайну'}[key]}"`);
}
function row(s) {
  const ok = online(s);
  const full = ok && s.max > 0 && s.players >= s.max;
  const image = ok && mapImages.has(s.map) ? `<img alt="" src="maps/${s.map}.webp">` : '—';
  const count = ok ? `<span class="count">${shown(s)} <em>/ ${s.max || '—'}</em></span>
    <span class="track"><i style="width:${Math.min(100, 100 * shown(s) / (s.max || 1))}%"></i></span>` : '<small>Без ответа</small>';
  return btn('server',`<span class="thumb">${image}</span><span><b>${esc(s.name)}</b>
    <small>${ok ? esc(mapName(s)) + (full ? ' · Мест нет' : '') : 'Карта неизвестна'}</small></span><span>${count}</span>${arrow}`,
    'server '+(full ? 'full' : ''),`data-id="${s.id}"`);
}
function list() {
  if (scenario.value === 'loading' && pending && !hasSnapshot) {
    return '<div class="empty" role="status"><h2>Получаем список…</h2></div>'+foot(btn('close','В игру','primary bottom-action'));
  }
  const all = servers();
  const total = all.filter(online).reduce((sum,s) => sum + shown(s), 0);
  const options = all.filter(s => filter === 'all' || allowJoin(s)).sort((a,b) => {
    if (online(a) !== online(b)) return online(a) ? -1 : 1;
    const cmp = sort === 'players' ? shown(a)-shown(b) : a[sort].localeCompare(b[sort],'ru',{numeric:true});
    return (ascending ? cmp : -cmp) || a.id-b.id;
  });
  page = Math.min(page, Math.max(0, Math.ceil(options.length/limit)-1));
  const summary = all.some(online) ? 'Игроков онлайн · '+total : 'На связи · 0 из '+all.length;
  const toolbar = `<div class="toolbar"><div class="switch">${activeFilter('all','Все · '+all.length)}${activeFilter('free','Есть места')}</div>
    <span class="summary">${pending ? 'Обновление…' : summary}</span></div>`;
  let body = '';
  if (options.length) {
    body = `<div class="grid">${column('map','КАРТА')}${column('name','СЕРВЕР')}${column('players','ОНЛАЙН')}</div>
      <div class="rows">${options.slice(page*limit,(page+1)*limit).map(row).join('')}</div>`;
  } else {
    body = `<div class="empty"><h2>${all.length ? 'Свободных мест не найдено' : 'Список серверов пуст'}</h2>
      ${all.length ? btn('filter-all','Показать все') : ''}</div>`;
  }
  return toolbar + body + message() + foot(
    pager(options.length,page), '<div class="tools bottom-action">',
    isRoot() ? btn('admin','Управление','flat') : '', btn('refresh','Обновить','',pending?'disabled':''),
    btn('close','В игру','primary'), '</div>');
}
function detail() {
  const s = selected;
  const ok = online(s);
  const status = !ok ? 'Нет ответа' : s.max < 1 ? 'Число мест неизвестно' : s.players >= s.max ? 'Свободных мест нет' : 'Свободных мест · '+(s.max-s.players);
  const hero = ok && mapImages.has(s.map) ? `style="background-image:linear-gradient(0deg,#152022ed,transparent),url(maps/${s.map}.webp)"` : '';
  return `<div class="detail-hero" ${hero}><div><span>Карта</span><b>${ok ? esc(mapName(s)) : 'Неизвестна'}</b></div></div>`
    + facts([['Игроки',ok ? shown(s)+' / '+(s.max || '—') : '—'], ['Состояние',status]])
    + '<p class="detail-note">Для подключения введите в консоли игры</p><code class="command">connect '+esc(publicAddress(s))+'</code>'
    + message() + foot(back(),btn('chat','Отправить адрес себе в чат','primary'));
}
function actionRow(action, title, caption) {
  return btn(action,`<span><b>${title}</b><small>${caption}</small></span>${arrow}`);
}
function admin() {
  return '<div class="action-list">'+ actionRow('settings','Настройки','Язык, команды, запросы и объявления')
    + actionRow('directory','Список серверов','Адреса для опроса и подключения · '+servers().length)
    + actionRow('reload','Загрузить из файла','Применить настройки с диска')
    + actionRow('save','Записать в файл','Сохранить действующие настройки')+'</div>'
    + message() + foot(back());
}
function config() {
  return facts([['Язык сообщений',active.language],['Команды',active.commands],['Префикс чата',active.prefix],
    ['Ожидание ответа',active.timeout+' мс'],['Хранение ответа',active.ttl+' с'],
    ['Объявления',active.advert ? 'Каждые '+active.advert+' с' : 'Выключены'],['Включать ботов в онлайн',active.bots?'Да':'Нет']])
    + '<p class="note">Настройки меняются в файле конфигурации.</p>' + foot(back());
}
function directory() {
  const all = servers();
  return '<div class="rows">'+(all.slice(adminPage*limit,(adminPage+1)*limit).map(s =>
    btn('endpoint',`<span><b>${esc(s.name)}</b><small>${esc(publicAddress(s))}</small></span>${arrow}`,'config-row',`data-id="${s.id}"`)).join('') || '<p class="note">Список серверов пуст.</p>')
    +'</div>'+foot(back(),pager(all.length,adminPage));
}
function confirmView() {
  const reload = view === 'reload';
  return '<p class="note">'+(reload ? 'Настройки из файла вступят в силу сразу. Новые команды появятся при следующей загрузке плагина.'
    : 'Содержимое файла будет заменено действующими настройками. Правки на диске будут потеряны.')+'</p>'
    + foot(btn('back','Отмена'),btn('confirm',reload?'Загрузить':'Записать','primary'));
}
function render(focusTitle=false) {
  hud.hidden = view === 'closed';
  opener.hidden = !hud.hidden;
  if (hud.hidden) { opener.focus(); return; }
  const screens = {
    list:['Серверы',list], detail:[selected?.name, detail], admin:['Управление',admin],
    settings:['Настройки',config],directory:['Список серверов',directory],
    endpoint:[selected?.name,() => facts([['Адрес опроса', selected.address],['Адрес игрока',selected.alias],['Порт',selected.port]])+foot(back())],
    reload:['Загрузить настройки?',confirmView],save:['Записать настройки?',confirmView]
  };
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
function reset(resetData) {
  stopRefresh(); view='list'; selected=null; notice=null; page=adminPage=0; filter='all';sort='players';ascending=false;
  if (resetData) {active={...settings};disk={...settings,advert:60,bots:false};}
  hasSnapshot = scenario.value !== 'loading';
  if (!hasSnapshot) {
    pending=true;
    timer=setTimeout(() => {pending=false;hasSnapshot=true;render();},1000);
  }
  render();
}
function goBack() {
  view = ({detail:'list',admin:'list',settings:'admin',directory:'admin',endpoint:'directory',reload:'admin',save:'admin'})[view] || 'closed';
}
function apply() {
  const reload = view === 'reload';
  if (reload && scenario.value === 'invalid') notice={text:'Файл не прочитан. Продолжают действовать прежние настройки.',error:true};
  else if (!reload && scenario.value === 'readonly') notice={text:'Не удалось записать файл. Проверьте права на запись.',error:true};
  else if (reload) {active={...disk};notice={text:'Настройки загружены.'};}
  else {disk={...active};notice={text:'Действующие настройки записаны.'};}
  view='admin';
}
hud.addEventListener('click', event => {
  const button = event.target.closest('button');
  if (!button || button.disabled) return;
  const action = button.dataset.action;
  const oldView=view;
  notice=null;
  if (['admin','settings','directory','endpoint','reload','save','confirm'].includes(action) && !isRoot()) return;
  if (action === 'close') view='closed';
  else if (action === 'back') goBack();
  else if (action === 'prev' || action === 'next') {
    const step = action === 'next' ? 1 : -1;
    if (view === 'directory') adminPage+=step; else page+=step;
  } else if (action.startsWith('filter-')) {filter=action.slice(7);page=0;}
  else if (action.startsWith('sort-')) {
    const key=action.slice(5); ascending = sort===key ? !ascending : key!=='players';sort=key;page=0;
  } else if (action === 'refresh') {
    pending=true;
    timer=setTimeout(() => {pending=false;notice={text:'Список обновлён.'};render();},450);
  } else if (action === 'server' || action === 'endpoint') {
    selected=servers().find(s => s.id===Number(button.dataset.id));
    if (!selected) return;
    view=action==='server'?'detail':'endpoint';
  } else if (action==='chat') notice={text:'Личный чат · connect '+publicAddress(selected)};
  else if (action==='confirm') apply();
  else if (['admin','settings','directory','reload','save'].includes(action)) view=action;
  if (view!==oldView) stopRefresh();
  render(view!==oldView);
});
opener.addEventListener('click',() => {reset(false);document.querySelector('#title').focus();});
role.addEventListener('change',() => reset(false));
scenario.addEventListener('change',() => reset(true));
document.addEventListener('keydown',e => {
  if (e.key!=='Escape' || view==='closed' || e.target.tagName==='SELECT') return;
  stopRefresh();notice=null;goBack();render(true);
});
reset(true);
