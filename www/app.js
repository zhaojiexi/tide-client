'use strict';

const root = document.querySelector('#app');
const modal = document.querySelector('#modal');
const bridge = window.chrome?.webview;
const projectUrl = 'https://github.com/zhaojiexi/tide-client';
const state = {
  page: 'rank', hero: localStorage.getItem('hero') || '157',
  rarity: 'all', query: '', sort: 'win', descending: true, candidates: [], held: [],
  minimum: Number(localStorage.getItem('minimum') ?? 200),
  favorites: JSON.parse(localStorage.getItem('favorites') || '[]'),
  autoUpdate: localStorage.getItem('autoUpdate') !== 'false',
  autoClientUpdate: localStorage.getItem('autoClientUpdate') !== 'false',
  itemSort: 'games', pairSort: 'games', buildStyle:'', buildPage:'routes'
};
const settings = { version: '…', source: '', status: bridge?'starting':'ready' };
const client = { status:'idle', latest:'', message:'' };
let promptOnUpdate = false;
let promptedVersion = '';
let clientWindowVisible = true;
const startupOption = { enabled:false, available:false, pending:false, message:'' };
let startupCheckHandled = false;
const checkInterval = 6 * 60 * 60 * 1000;
let checkTimer;
const overlay = {
  enabled:!!bridge && localStorage.getItem('overlayEnabled')!=='false',
  dockLeft:localStorage.getItem('overlayDockLeft')==='true',
  bench:true, panel:true, cards:true, opacity:1, manual:false
};
let overlayStatus = overlay.enabled?'等待英雄联盟窗口进入前台':'实战识别已关闭';
let inSession = false;
let sessionRevision = 0;
let gameRevision = 0;
let reloadPending = false;
let lastOffer = [];
const labels = { all:'全部', prismatic:'棱彩', gold:'金色', silver:'银色' };
const detailRounds = ['综合','第一轮','第二轮','第三轮','第四轮'];
const destinyId = '3081';
let data;
let pickerMode = '';
let toastTimer;
let liveMessage = '';

const symbols = {
  overlay:'M3 4h18v16H3zM13 7h5v5h-5zM6 16h5',
  lobby:'M3 6h5v5H3zM10 6h5v5h-5zM17 6h4v5h-4zM4 16h16M7 19h10',
  cards:'M2 6h5v12H2zM10 4h4v16h-4zM17 6h5v12h-5z',
  rank:'M4 20V9h4v11zm7 0V4h4v16zm7 0v-7h3v7z',
  layers:'M12 3 2 8l10 5 10-5z M2 12l10 5 10-5M2 16l10 5 10-5',
  link:'M10 13a5 5 0 0 0 7 .3l3-3a5 5 0 0 0-7-7l-1.7 1.6 M14 11a5 5 0 0 0-7-.3l-3 3a5 5 0 0 0 7 7l1.7-1.6',
  sword:'m9 16 12-12-1 5-9 9m-5-6 7 7M3 21l6-6M2 19l3 3M9 9l-5-5 1 5 2 2m9 3 3-3m-4 5 5 5m-2 1 4-4',
  search:'M18 10.5a7.5 7.5 0 1 1-15 0 7.5 7.5 0 0 1 15 0zm-2 5.5 5 5',
  star:'m12 2 3 6.5 7 .8-5 5 1.4 7L12 18l-6.4 3.3L7 14.4l-5-5 7-.9Z',
  change:'M4 8h16l-4-4M20 16H4l4 4',
  down:'m6 9 6 6 6-6', right:'m9 6 6 6-6 6', arrow:'M5 12h14m-6-6 6 6-6 6',
  plus:'M5 12h14M12 5v14', close:'M6 6l12 12M18 6 6 18', check:'M4 12l5 5L20 6',
  sort:'M12 4v16m-5-5 5 5 5-5',
  reset:'M4 11a8.5 8.5 0 1 1 2 7M4 5v6h6',
  download:'M12 3v12m-5-5 5 5 5-5M4 15v5h16v-5',
  refresh:'M3 11a9 9 0 0 1 15-6l3 3m0-5v5h-5M21 13a9 9 0 0 1-15 6l-3-3m0 5v-5h5',
  settings:'M9 3h6l.6 2.3 2.1 1.3 2.4-.6 2.5 4-1.8 1.8V14l1.5 1.7-2.7 4-2.3-.7-2.1 1-.5 2H9.3l-.6-2-2.1-1-2.3.7-2.6-4L3.3 14v-2.2l-1.8-1.7L4 6l2.4.6 2.1-1.3z M15.5 12.5a3.5 3.5 0 1 1-7 0 3.5 3.5 0 1 1 7 0',
  filter:'M4 7h8m4 0h4M4 17h3m4 0h9M12 5v4m-5 6v4',
  compare:'M3 5h7v14H3zm11 0h7v14h-7z', trophy:'M7 3h10v6a5 5 0 0 1-10 0zM7 5H3a6 6 0 0 0 5 7m9-7h4a6 6 0 0 1-5 7m-4 2v6m-4 1h8',
  info:'M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0M12 11v5m0-9v.3',
  bag:'M4 8h16l1 13H3zM8 9V7a4 4 0 0 1 8 0v2', spark:'m12 2 3 7 7 3-7 3-3 7-3-7-7-3 7-3Z'
};
function icon(name, size=18) {
  return `<svg class="icon" aria-hidden="true" width="${size}" height="${size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round" stroke-linecap="round"><path d="${symbols[name]}"/></svg>`;
}
function escapeText(value) {
  return String(value ?? '').replace(/[&<>"']/g, c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
}
const pct = value => Number.isFinite(value) ? (100*value).toFixed(2)+'%' : '—';
const count = value => Number.isFinite(value) ? value.toLocaleString('en-US') : '—';
const compact = n => n >= 10000 ? (n/10000).toFixed(1)+' 万' : count(n);
const hero = () => data.heroes[state.hero];
const aug = id => data.augments[id] || {name:'符文 '+id,rarity:'silver'};
const augName = id => escapeText(aug(id).name);
const safeId = id => /^\d+$/.test(String(id)) ? String(id) : '0';
const itemName = id => escapeText(data.items[id] || '装备 '+id);
function image(kind, id, alt='') {
  return `<img src="../assets/${kind}/${safeId(id)}.webp" alt="${escapeText(alt)}" draggable="false">`;
}
function emblem(id) {
  const rarity = Object.hasOwn(labels,aug(id).rarity) ? aug(id).rarity : 'silver';
  return `<span class="emblem ${rarity}" title="${augName(id)} · ${labels[rarity]}">${image('augments',id)}</span>`;
}
document.addEventListener('error', event=>{
  const el = event.target;
  if (el.tagName === 'IMG' && el.parentElement) {
    el.replaceWith(Object.assign(document.createElement('span'), {textContent:(el.alt || el.parentElement.title || '◇').slice(0,1),className:'fallback'}));
  }
},true);
const action = (key, value='') => `data-do="${key}" data-value="${escapeText(value)}"`;
const iconBtn = (key, name, label, value='') => `<button class="icon-btn" aria-label="${label}" title="${label}" ${action(key,value)}>${icon(name)}</button>`;
function toast(message) {
  const target = document.querySelector('#toast');
  target.textContent = message;
  target.classList.add('shown');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(()=>target.classList.remove('shown'), 3000);
}
function searchBox(id, placeholder, value='') {
  return `<label class="search">${icon('search',16)}<input id="${id}" type="search" autocomplete="off" placeholder="${placeholder}" aria-label="${placeholder}" value="${escapeText(value)}"></label>`;
}
function segment(key, entries, active) {
  return `<div class="segment">${entries.map(([value,name])=>`<button ${action(key,value)} aria-pressed="${String(active)===String(value)}">${name}</button>`).join('')}</div>`;
}

function topBar() {
  const links = [['rank','layers','符文推荐'], ['pairs','link','双符文搭配'], ['build','sword','出装加点']];
  return `<header><div class="wrap top">
    <button class="brand" ${action('page','rank')}><img src="mark.svg" width="36" height="36" alt="">潮汐海斗</button>
    <nav>${links.map(([id,glyph,name])=>`<button class="${state.page===id?'active':''}" ${action('page',id)}>${icon(glyph)}${name}</button>`).join('')}</nav>
    <div class="spacer"></div>
    <button id="client-badge" class="client-badge" ${action('client-review')} hidden>${icon('download',15)}<span></span></button>
    <button id="overlay-launch" class="overlay-launch" aria-haspopup="dialog" aria-describedby="display-mode-tip" ${action('overlay')}>${icon('overlay',17)}局内浮窗<i ${overlay.enabled?'':'hidden'}></i></button>
    <button class="data-status" ${action('settings')}><i></i>${escapeText(data.patch)}<span>·</span>全分段</button>
    <a class="project-link" href="${projectUrl}" target="_blank" rel="noopener noreferrer" aria-label="打开潮汐海斗 GitHub 项目" ${action('project-home')}>GitHub${icon('right',13)}</a>
    ${iconBtn('settings','settings','数据与设置')}</div></header>`;
}
const beijingClock = new Intl.DateTimeFormat('zh-CN', {
  timeZone:'Asia/Shanghai', year:'numeric', month:'2-digit', day:'2-digit',
  hour:'2-digit', minute:'2-digit', hourCycle:'h23'
});
function beijingTime(ms) {
  const date = new Date(Number(ms));
  return ms>0 && Number.isFinite(date.getTime()) ? beijingClock.format(date).replaceAll('/','-') : '';
}
function dataTimes() {
  const built = beijingTime(data.build);
  return `<span>统计截至 <b>${escapeText(data.date)}</b></span>
    <span>数据生成 <b>${built || '暂无时间'}</b>${built?'（北京时间）':''}</span>`;
}
function dataBar() {
  return `<section class="data-bar" aria-label="统计数据更新">
    <div class="data-times">${dataTimes()}</div>
    <div class="data-feedback"><span id="home-status" role="status"></span><span class="last-checked" title="北京时间"></span></div>
    <label class="checkline"><input type="checkbox" id="home-auto-update" ${state.autoUpdate?'checked':''}>每 6 小时检查数据更新</label>
    <button class="outline data-check" ${action('update')}>${icon('refresh',15)}<span>检查数据更新</span></button>
  </section>`;
}
function banner() {
  const h = hero();
  const favorite = state.favorites.includes(state.hero);
  return `<section class="banner">
    <button class="portrait" ${action('heroes')} aria-label="选择英雄">${image('heroes',state.hero,h.name)}</button>
    <div class="identity"><div><h1>${escapeText(h.name)}</h1><button class="star ${favorite?'selected':''}" ${action('favorite')} aria-label="${favorite?'取消收藏':'收藏英雄'}" title="${favorite?'取消收藏':'收藏英雄'}">${icon('star',17)}</button></div><p>${escapeText(h.title)}</p></div>
    <button class="switch" ${action('heroes')}>${icon('change',15)}切换英雄</button>
    <div class="metrics"><div>英雄胜率<b>${pct(h.win)}</b></div><div>出场场次<b>${compact(h.games)}</b></div></div>
  </section>`;
}
function sessionBar() {
  return `<div class="session">
    ${state.page==='rank' ? `<h2>${icon('rank')}综合胜率</h2>` : ''}
    <div class="held"><strong>已拿符文</strong>${state.held.map(id=>`<button class="held-icon" ${action('unhold',id)} title="移除${augName(id)}">${emblem(id)}${icon('close',12)}</button>`).join('')}
    ${state.held.length<6 ? `<button class="add-held" ${action('pick','held')} aria-label="添加已拿符文">${icon('plus',15)}${state.held.length?'':'添加'}</button>` : ''}</div>
    <button class="link reset" ${action('reset')}>${icon('reset',15)}重置本局</button>
  </div>`;
}
function statsFor(id) {
  const stats = hero().augments[id]?.[0];
  if (!stats) return null;
  return {id,win:stats[0],games:stats[1],thin:stats[1]<state.minimum};
}
function delta(win) {
  const value = (win - hero().win) * 100;
  return `<span class="delta ${value<0?'negative':''}" title="胜率与该英雄全阶段均值之差，单位为百分点">${value>0?'+':''}${value.toFixed(2)}</span>`;
}
function headerSort(key, name) {
  const selected = state.sort === key;
  return `<button class="sort ${selected?'selected':''} ${state.descending?'':'asc'}" ${action('sort',key)}>${name}${icon('sort',14)}</button>`;
}
function rankPanel() {
  return `<section class="panel ranking"><div class="rank-controls">
     <div class="rarities">${Object.entries(labels).map(([id,name])=>`<button class="${state.rarity===id?'active':''}" ${action('rarity',id)}>${id!=='all'?`<i class="gem ${id}"></i>`:''}${name}</button>`).join('')}</div>
     <div class="spacer"></div>${searchBox('rank-search','搜索符文',state.query)}
     ${iconBtn('filter','filter','样本筛选')}</div>
     <div class="columns table-head"><span>排名</span><span>符文名称</span>${headerSort('win','胜率')}<span title="与英雄全阶段胜率相比，相差多少个百分点">较均值 ${icon('info',13)}</span>${headerSort('games','场次')}<span>对比</span></div>
     <div class="scroll rows" id="ranking-rows">${rankRows()}</div></section>`;
}
function matchText(text,query) {
  return text.toLowerCase().replace(/\s/g,'').includes(query.toLowerCase().replace(/\s/g,''));
}
function rankRows() {
  const rows = Object.keys(hero().augments).map(statsFor).filter(r=>r &&
    (state.rarity==='all'||aug(r.id).rarity===state.rarity));
  rows.sort((a,b)=>(a[state.sort]-b[state.sort])*(state.descending?-1:1) || b.games-a.games);
  let rank = 0;
  const result = rows.map(row=>{
    const { id, win, games, thin } = row;
    const index = thin ? 0 : ++rank;
    if ((thin && !state.query.trim()) || !matchText(aug(id).name,state.query)) return '';
    const chosen = state.candidates.includes(id);
    const held = state.held.includes(id);
    const actionName = held ? '已拿' : chosen ? '取消对比' : '加入对比';
    const tag = thin ? '小样本' : '';
    return `<div class="columns row">
      <span class="num n${index}">${index||'—'}</span>
      <button class="row-name" ${action('detail',id)}>${emblem(id)}<span>${augName(id)}</span>${tag?`<small>${tag}</small>`:''}</button>
      <div class="rate"><b>${pct(win)}</b><span><i style="width:${Math.max(0,Math.min(100,win*100))}%"></i></span></div>
      ${delta(win)}<span class="games">${count(games)}</span>
      <button class="plus ${chosen?'added':''}" title="${actionName}" aria-label="${actionName} ${augName(id)}" ${action('candidate',id)} ${held?'disabled':''}>${icon(chosen||held?'check':'plus',16)}</button>
    </div>`;
  }).join('');
  return result || `<div class="empty">没有符合条件的符文<button class="link" ${action('show-all')}>清除筛选</button></div>`;
}
function paired(id) {
  const matches = hero().pairs.filter(([a,b])=>(String(a)===id&&state.held.includes(String(b)))||
    (String(b)===id&&state.held.includes(String(a))));
  return matches.sort((a,b)=>b[3]-a[3]);
}
function comparePanel() {
  const rows = state.candidates.map(statsFor).filter(Boolean);
  const eligible = rows.filter(row=>!row.thin);
  const best = Math.max(...eligible.map(row=>row.win));
  const showBest = rows.length>1 && eligible.length===rows.length && eligible.filter(r=>r.win===best).length===1;
  const slots = rows.map(r=>{
    const pairs = paired(r.id);
    const match = pairs[0];
    const first = showBest && r.win===best;
    return `<div class="candidate ${first?'leading':''}">
      <div class="candidate-base">${emblem(r.id)}<button ${action('detail',r.id)} class="candidate-name">${augName(r.id)}
      <small>综合 · ${count(r.games)} 场${r.thin?' · 小样本':''}</small></button>
      <b>${pct(r.win)}</b><button class="take" ${action('take',r.id)}>选它</button>${iconBtn('candidate','close','移除候选',r.id)}</div>
      ${state.held.length?`<p>${match?`全阶段搭配 ${augName(String(match[0])===r.id?match[1]:match[0])} · ${pct(match[2])} / ${count(match[3])} 场`:'与已拿符文暂无配对记录'}</p>`:''}</div>`;
  }).join('');
  return `<section class="panel compare"><div class="panel-title"><h2>${icon('compare',18)}三选一对比</h2>
    ${rows.length?`<button class="link" ${action('clear')}>清空</button>`:`<span class="muted">0 / 3</span>`}</div>
    ${slots}${rows.length===0?`<div class="blanks">${[1,2,3].map(i=>`<button aria-label="添加候选 ${i}" ${action('pick','candidate')}>${icon('plus',22)}</button>`).join('')}</div>
    <p class="hint">点击排行中的 ＋，对比本轮候选符文</p>`:rows.length<3?`<button class="add-more" ${action('pick','candidate')}>${icon('plus',15)}添加候选 · ${rows.length} / 3</button>`:''}
  </section>`;
}
function pairRows(preview=false) {
  const rows = hero().pairs.filter(([a,b])=>!state.held.length ||
    state.held.includes(String(a))!==state.held.includes(String(b)));
  const sort = preview || state.pairSort==='games' ? 3 : 2;
  rows.sort((a,b)=>b[sort]-a[sort]);
  if (!rows.length) return '<div class="empty">当前已拿符文暂无可用搭配记录</div>';
  return rows.slice(0,preview?3:rows.length).map(([a,b,win,games])=>{
    if (state.held.includes(String(b))) [a,b]=[b,a];
    return `<button class="pair" ${action('pair',a+','+b)}>
      <span class="double">${emblem(a)}${icon('plus',12)}${emblem(b)}</span>
      <span class="pair-names"><span>${augName(a)}</span><span>${augName(b)}</span></span>
      <span class="pair-stats"><b>${pct(win)}</b><small>${count(games)} 场</small></span>
      ${preview?'':icon('right',16)}</button>`;
  }).join('');
}
function pairsPanel(preview) {
  return `<section class="panel pairs ${preview?'preview':''}"><div class="panel-title">
    <h2>${icon('link',19)}${state.held.length?'已拿符文搭配':'热门搭配'}</h2>
    ${preview?`<button class="link" ${action('page','pairs')}>全部${icon('right',14)}</button>`:
      segment('pairSort',[['games','按场次'],['win','按胜率']],state.pairSort)}
    </div><div class="scroll">${pairRows(preview)}</div></section>`;
}
function pairGuide() {
  return `<aside class="panel collection"><div class="panel-title"><h2>${icon('layers')}本局已拿符文</h2><button class="link" ${action('pick','held')}>添加${icon('plus',16)}</button></div>
    ${state.held.length?state.held.map(id=>`<div class="tagged">${emblem(id)}${augName(id)}${iconBtn('unhold','close','移除',id)}</div>`).join(''):'<p>选牌后会尝试核对已拿图标。未识别到的符文可点「添加」补记，对局结束后自动清空。</p>'}
    ${destinySection(true)}
    <div class="note">${escapeText(hero().name)}共收录 ${hero().pairs.length} 对组合。组合统计覆盖全阶段，未收录的搭配不显示胜率。</div>
    <button class="outline" ${action('page','rank')}>返回三选一对比${icon('arrow',15)}</button>
  </aside>`;
}
function itemRow(row) {
  const [id,win,games] = row;
  const thin = games < state.minimum;
  return `<div class="item-row ${thin?'sample-low':''}">${image('items',id,data.items[id])}<span>${itemName(id)}</span>
    <b>${pct(win)}</b><small>${thin?'小样本 · ':''}${games?count(games)+' 场':'—'}</small></div>`;
}
function destinySection(summary=false) {
  if (summary && !state.held.includes(destinyId)) return '';
  const source = hero().destinyItems;
  const rows = Array.isArray(source) ? source.filter(row=>Array.isArray(row) &&
    Number.isInteger(row[0]) && row[0]>0 && Object.hasOwn(data.items,row[0]) &&
    Number.isFinite(row[1]) && row[1]>=0 && row[1]<=1 && Number.isInteger(row[2]) && row[2]>0)
    .sort((a,b)=>b[1]-a[1] || b[2]-a[2] || a[0]-b[0])
    .filter((row,i,all)=>all.findIndex(r=>r[0]===row[0])===i) : [];
  return `<section class="destiny${summary?' panel destiny-summary':''}">
    <div class="panel-title"><h2>${icon('sword',17)}${summary?'命运之武器 · 首件':'首件装备胜率'}</h2>
      ${summary?`<button class="link" ${action('detail',destinyId)}>${rows.length>3?'全部 '+rows.length+' 件':'详情'}${icon('right',14)}</button>`:''}
    </div>
    ${!summary && rows.length?'<small>仅统计本英雄持有该符文且首件为对应装备的对局。</small>':''}
    ${rows.length?(summary?rows.slice(0,3):rows).map(itemRow).join(''):'<small>暂无专项记录</small>'}
  </section>`;
}
function skillList(h) {
  return [...h.skills].sort((a,b)=>b[2]-a[2]).map(([main,sec,win,games])=>`<div class="item-row skill">
    <span>主 <kbd>${escapeText(main)}</kbd> 副 <kbd>${escapeText(sec)}</kbd></span>
    <b>${pct(win)}</b><small>${games?count(games)+' 场':'—'}</small></div>`).join('');
}
function routeList(h) {
  const keys = h.buildStyles || [];
  const names = {crit:'暴击',on_hit:'攻击特效',ap:'法强',tank:'坦克',utility:'辅助',hybrid:'混合',bruiser:'战士',lethality:'穿甲',ad:'物理'};
  const styles = [...new Set(keys)];
  if (!styles.includes(state.buildStyle)) state.buildStyle='';
  const routes = h.builds.map(([items,win,games],i)=>({items,win,games,style:keys[i]}))
      .filter(row=>!state.buildStyle || row.style===state.buildStyle)
      .sort((a,b)=>b.games-a.games);
  const filters = styles.length>1 ? `<div class="styles">${['',...styles].map(key=>
    `<button class="${state.buildStyle===key?'selected':''}" ${action('buildStyle',key)}>${key?names[key]||'其他':'全部'}</button>`).join('')}</div>` : '';
  return filters + routes.map(({items,win,games,style})=>`<div class="item-row build-row">
    <div>${items.map(id=>`<span title="${itemName(id)}">${image('items',id,data.items[id])}</span>`).join(icon('arrow',13))}</div>
    <span class="style-name">${names[style]||''}</span>
    <b>${pct(win)}</b><small>${games?count(games)+' 场':'—'}</small></div>`).join('');
}
function builds() {
  const h = hero();
  const items = [...h.items].sort((a,b)=>state.itemSort==='games' ? b[2]-a[2] :
    Number(a[2]<state.minimum)-Number(b[2]<state.minimum) || b[1]-a[1]);
  const noData = '<div class="empty">本期暂无记录</div>';
  return `<div class="build-grid">
    <section class="panel equipment"><div class="panel-title"><h2>${icon('bag')}成装</h2>${segment('itemSort',[['games','按场次'],['win','按胜率']],state.itemSort)}</div>
      <div class="scroll">${items.map(itemRow).join('')||noData}</div></section>
    <aside class="panel build-details">
      <div class="panel-title">${segment('buildPage',[['routes','核心三件套'],['skills','技能加点'],['boots','鞋子']],state.buildPage)}</div>
      <div class="scroll">${(state.buildPage==='routes' ? routeList(h) : state.buildPage==='boots' ? h.boots.map(itemRow).join('') : skillList(h)) || noData}</div>
    </aside></div>`;
}
function render(preserve=false) {
  const scroll = preserve ? document.querySelector('#ranking-rows')?.scrollTop : 0;
  const ranking = state.page==='rank';
  const content = state.page==='build' ? builds() : `${sessionBar()}<div class="columns-main ${ranking?'':'for-pairs'}">
    ${ranking?`${rankPanel()}<aside class="scroll right-panel">${comparePanel()}${destinySection(true)}${pairsPanel(true)}</aside>`:
     `${pairsPanel(false)}${pairGuide()}`}</div>`;
  root.innerHTML = `${topBar()}<main class="wrap">${banner()}
    <p id="display-mode-tip" class="display-mode-tip">
      ${icon('info',17)}<strong>局内卡牌识别建议使用「无边框」</strong>
      <span>进游戏后按 Esc → 视频 → 窗口模式 → 无边框</span>
    </p>
    ${dataBar()}${content}</main>`;
  syncClientControls();
  updateMessage();
  sendOverlay();
  if (scroll && ranking) document.querySelector('#ranking-rows').scrollTop=scroll;
}

function openModal(title, body, className='') {
  modal.className = className;
  modal.innerHTML = `<div class="modal-title"><h2>${title}</h2>${iconBtn('close','close','关闭')}</div>${body}`;
  if (!modal.open) modal.showModal();
  modal.querySelector('input[type=search]')?.focus();
}
function heroList(query) {
  const ids = Object.keys(data.heroes).filter(id=>{
    const h = data.heroes[id];
    return matchText([h.name,h.title,h.keywords,id].join(' '),query);
  });
  ids.sort((a,b)=>Number(state.favorites.includes(b))-Number(state.favorites.includes(a)) ||
    data.heroes[a].name.localeCompare(data.heroes[b].name,'zh-CN'));
  return ids.map(id=>`<button class="hero-choice ${id===state.hero?'current':''}" title="${escapeText(data.heroes[id].title)}" ${action('hero',id)}>
  ${image('heroes',id,data.heroes[id].name)}${state.favorites.includes(id)?icon('star',14):''}<span>${escapeText(data.heroes[id].name)}</span></button>`).join('')||'<div class="empty">没有匹配的英雄</div>';
}
function pickerList(query) {
  const excluding = new Set([...state.held,...(pickerMode==='candidate'?state.candidates:[])]);
  const recent=pickerMode==='held' && !query.trim()?lastOffer.filter(id=>!excluding.has(id)):[];
  const suggested=recent.length?`<div class="recent-title">上次候选 · 点选补记</div>${recent.map(id=>
    `<button class="picker-row recent" ${action('held',id)}>${emblem(id)}<span>${augName(id)}</span></button>`).join('')}<div class="recent-title">其他符文</div>`:'';
  const rows=Object.keys(hero().augments).filter(id=>!excluding.has(id)&&!recent.includes(id)&&matchText(aug(id).name,query))
    .map(statsFor).filter(Boolean)
    .sort((a,b)=>b.games-a.games)
    .map(row=>`<button class="picker-row" ${action(pickerMode,row.id)}>${emblem(row.id)}<span>${augName(row.id)}</span>
    <small>${pct(row.win)}</small></button>`).join('');
  return (suggested+rows)||'<div class="empty">该英雄暂无匹配记录</div>';
}
function details(id) {
  const stats = hero().augments[id];
  const isHeld = state.held.includes(id);
  const chosen = state.candidates.includes(id);
  const matches = paired(id);
  openModal(`${emblem(id)}${augName(id)}`, `<div class="detail scroll">
    <p>${escapeText(hero().name)} · ${labels[aug(id).rarity]||''} · 全分段</p>
    ${detailRounds.map((label,i)=>{
      const row = stats?.[i];
      return `<div class="round-detail ${i===0?'highlight':''}"><span>${label}</span>
        <div class="track"><i style="width:${row?row[0]*100:0}%"></i></div>
        <b>${row?pct(row[0]):'—'}</b><small>${row?count(row[1])+' 场':'无记录'}</small></div>`;
    }).join('')}
    ${id===destinyId?destinySection():''}
    ${matches.map(([a,b,win,games])=>`<p>全阶段搭配 ${augName(String(a)===id?b:a)} · ${pct(win)} / ${count(games)} 场</p>`).join('')}
    <div class="modal-actions"><button class="outline" ${action(isHeld?'unhold':'held',id)}>${isHeld?'从已拿移除':'标记为已拿'}</button>
    ${isHeld?'':`<button class="primary" ${action('candidate',id)}>${chosen?'移出对比':'加入对比'}</button>`}</div></div>`);
}
function pairDetail(value) {
  const [first,second] = value.split(',');
  const match = hero().pairs.find(([a,b])=>[String(a),String(b)].includes(first)&&[String(a),String(b)].includes(second));
  if (!match) return;
  openModal('双符文搭配',`<div class="detail">
    <div class="pair-detail">${[first,second].map(id=>`<button ${action('detail',id)}>${emblem(id)}${augName(id)}<small>单卡综合 ${pct(statsFor(id)?.win)}</small></button>`).join(icon('plus'))}</div>
    <div class="pair-result"><b>${pct(match[2])}</b><span>组合胜率 · ${count(match[3])} 场 · 全阶段</span></div>
    <div class="modal-actions">${[first,second].map(id=>`<button class="outline" ${action('held',id)} ${state.held.includes(id)?'disabled':''}>已拿 ${augName(id)}</button>`).join('')}</div></div>`);
}
function showSettings() {
  openModal('数据与设置',`<div class="settings scroll">
    <div class="client-settings">
      <div class="app-version"><img src="mark.svg" width="36" alt=""><b>潮汐海斗</b><small id="client-version">v${escapeText(settings.version)}</small>
        <button id="client-check" class="outline" ${action('client-check')}>${icon('refresh',14)}检查客户端更新</button>
      </div>
      <div class="client-feedback">
        <p id="client-status" role="status"></p>
        <button class="link" id="client-review" ${action('client-review')} hidden>查看更新${icon('right',14)}</button>
      </div>
      <label class="checkline"><input type="checkbox" id="auto-client-update" ${state.autoClientUpdate?'checked':''}>每 6 小时检查客户端更新</label>
      <label class="checkline"><input type="checkbox" id="startup-option" disabled>开机自动启动</label>
      <p id="startup-status" role="status"></p>
    </div>
    <div class="data-card">
      <div><strong id="data-summary"></strong><div class="data-times"></div><small class="last-checked" title="北京时间"></small></div>
      <button id="check" class="outline data-check" ${action('update')}>${icon('refresh',14)}<span>检查数据更新</span></button>
    </div>
    <p id="status-text" role="status"></p>
    <label class="checkline"><input type="checkbox" id="auto-update" ${state.autoUpdate?'checked':''}>每 6 小时检查数据更新</label>
    <label class="source-label" for="source">数据仓库地址</label>
    <div class="source-control"><input id="source" type="url" spellcheck="false" autocomplete="off" value="${escapeText(settings.source)}" placeholder="https://github.com/zhaojiexi/tide-data">
      <button class="primary" ${action('save-source')}>保存</button></div>
    <p id="source-hint"></p>
    <h3>数据与素材来源</h3>
    <p>英雄、各轮符文、组合、出装与加点统计来自 ARAMKit（aramkit.cn）。游戏图标取自腾讯公开游戏资料，权利归原权利人所有。</p>
    <p>五杀乐队强化胜率取自 AramHex（github.com/czgreat/aramhex-data），已筛选并转换格式，按 CC BY-NC 4.0 授权。国服综合统计不分选择等级，少于 3,000 场标为小样本。</p>
    <p>数据仅供非商业使用。</p>
    </div>`,'configuration');
  syncClientControls();
  updateMessage();
  requestStartupOption('query');
}
function syncStartupOption() {
  const box=modal.querySelector('#startup-option');
  if (!box) return;
  box.checked=startupOption.enabled;
  box.disabled=startupOption.pending || !startupOption.available;
  modal.querySelector('#startup-status').textContent=startupOption.message;
}
function requestStartupOption(value) {
  if (!startupOption.pending) {
    startupOption.pending=!!bridge;
    startupOption.message=!bridge ? '仅 Windows 客户端支持此设置。' :
      value==='query' ? '正在读取开机启动设置…' : '正在保存开机启动设置…';
    bridge?.postMessage('startup-'+value);
  }
  syncStartupOption();
}
function receiveStartupOption(info) {
  if (info.firstRun) toast(info.message || (info.enabled ? '已开启开机自动启动，可在「数据与设置」中关闭' : '开机启动设置未生效'));
  startupOption.pending=false;
  startupOption.enabled=info.enabled===true;
  startupOption.available=info.available===true;
  startupOption.message=info.message || (!startupOption.available?'当前无法设置开机启动。':
    startupOption.enabled?'登录 Windows 后将自动启动。':'');
  syncStartupOption();
}
function clientBusy() {
  return ['checking','downloading','installing'].includes(client.status);
}
function syncClientControls() {
  const available = client.status==='available' && !!client.latest;
  const installing = client.status==='downloading' || client.status==='installing';
  const badge = root.querySelector('#client-badge');
  if (badge) {
    badge.hidden = !available && !installing;
    badge.querySelector('span').textContent = installing ? (client.status==='downloading'?'下载中':'正在安装') : '有新版本';
    badge.title = available ? '查看客户端更新 v'+client.latest : client.message;
  }
  if (!modal.open) return;
  if (modal.classList.contains('configuration')) {
    modal.querySelector('#client-version').textContent = 'v'+settings.version;
    modal.querySelector('#client-check').disabled = clientBusy();
    modal.querySelector('#client-review').hidden = !available;
    const feedback = modal.querySelector('#client-status');
    feedback.textContent = available ? '可更新至 v'+client.latest : client.message;
    feedback.classList.toggle('warning', client.status==='error');
  }
  if (modal.classList.contains('client-dialog')) {
    modal.querySelector('#install-client').disabled = !available;
    modal.querySelector('#later-client').textContent = available ? '稍后更新' : '关闭';
    const feedback = modal.querySelector('#install-status');
    feedback.textContent = available ? '' : client.message;
    feedback.classList.toggle('warning', client.status==='error');
    modal.querySelector('#restart-note').hidden = !available;
    modal.querySelector('#install-client').hidden = !available;
  }
}
// Only the native updater can report a verified offer. A postponed prompt
// stays in this window and never brings the client to the foreground.
function showPendingUpdate() {
  if (!promptOnUpdate || client.status!=='available' || !client.latest ||
      !state.autoClientUpdate || client.latest===promptedVersion ||
      !clientWindowVisible || document.hidden || inSession || modal.open) return;
  showClientUpdate();
}
function showClientUpdate() {
  if (!client.latest || !['available','downloading','installing'].includes(client.status)) return;
  promptOnUpdate = false;
  promptedVersion = client.latest;
  openModal(client.status==='available' ? '发现新版本' : '客户端更新',`<div class="detail scroll">
    <div class="app-version"><img src="mark.svg" width="36" alt=""><b>潮汐海斗</b>
      <small>v${escapeText(settings.version)}</small>${icon('arrow',16)}<strong>v${escapeText(client.latest)}</strong></div>
    <p id="restart-note">更新后客户端会重启。仍在同一局时会尝试恢复已确认的英雄和已拿符文，候选记录会清空。建议等本局结束再更新。</p>
    <p id="install-status" role="status"></p>
    <div class="modal-actions">
      <button class="link" ${action('client-releases')}>查看发布页${icon('right',14)}</button>
      <button id="later-client" class="outline" ${action('close')}>稍后更新</button>
      <button id="install-client" class="primary" ${action('client-install')}>${icon('download',15)}更新并重启</button>
    </div>
  </div>`,'client-dialog');
  syncClientControls();
}
// Count attempts, including failed and manual requests, separately from the
// last successful data check shown in the UI. Honor older profiles on upgrade.
function remainingTime(channel) {
  const saved = channel==='data'
    ? localStorage.getItem('lastDataAttempt:'+settings.source) ?? localStorage.getItem('lastDataCheck:'+settings.source)
    : localStorage.getItem('lastClientAttempt');
  const last = Number(saved);
  const elapsed = Date.now() - last;
  return last>0 && elapsed>=0 && elapsed<checkInterval ? checkInterval-elapsed : 0;
}
function scheduleChecks() {
  clearTimeout(checkTimer);
  if (!bridge || !startupCheckHandled) return;
  // Busy channels reschedule when they finish. Only the next deadline needs a timer.
  let delay = Infinity;
  if (state.autoUpdate && settings.source && !dataBusy()) {
    const wait = remainingTime('data');
    if (wait) delay = wait;
    else askUpdate();
  }
  if (state.autoClientUpdate && !clientBusy() && !modal.matches('.client-dialog[open]')) {
    const wait = remainingTime('client');
    if (wait) delay = Math.min(delay,wait);
    else checkClient('auto');
  }
  if (Number.isFinite(delay)) checkTimer = setTimeout(scheduleChecks,delay);
}
function checkClient(source) {
  if (!bridge || clientBusy()) return;
  promptOnUpdate = source==='auto';
  localStorage.setItem('lastClientAttempt',String(Date.now()));
  client.status = 'checking';
  client.message = '正在检查客户端更新…';
  syncClientControls();
  bridge.postMessage(source==='auto' ? 'client-check-auto' : 'client-check');
}
function receiveClient(info) {
  if (!['checking','available','current','error','downloading','installing'].includes(info.status)) return;
  const wasInstalling = client.status==='downloading' || client.status==='installing';
  client.status = info.status;
  if (typeof info.visible==='boolean') clientWindowVisible=info.visible;
  if (info.version) settings.version = info.version;
  client.latest = info.latest || (wasInstalling ? client.latest : '');
  client.message = info.message || '';
  if (info.status!=='checking' && (info.status!=='available' || !client.latest || !state.autoClientUpdate)) promptOnUpdate=false;
  syncClientControls();
  showPendingUpdate();
  scheduleChecks();
  if (wasInstalling && info.status==='error' && !modal.open) toast(client.message || '客户端更新失败，请在设置中重试');
}
function sendOverlay() {
  if (!data || !bridge) return;
  bridge.postMessage('overlay:'+JSON.stringify({
    hero:state.hero, held:state.held, candidates:state.candidates,
    ...overlay, stage:0, sessionRevision, gameRevision
  }));
}
function displayOverlayStatus() {
  const label = modal.querySelector('#overlay-status');
  if (label) label.textContent = overlayStatus;
  const indicator = root.querySelector('#overlay-launch i');
  if (indicator) indicator.hidden = !overlay.enabled;
}
function receiveOverlay(info) {
  if (!overlay.enabled && !info.reset) return;
  inSession=info.inSession===true;
  if (!inSession) showPendingUpdate();
  if (overlay.enabled && typeof info.status==='string') {
    overlayStatus = info.status;
    displayOverlayStatus();
  }
  if (!data || info.preview===true) return;
  if (info.reset===true) overlay.manual=false;
  if (overlay.manual && info.hero) return;
  const next = String(info.hero || '');
  const changed = next!==state.hero && Object.hasOwn(data.heroes,next);
  if (!changed && info.reset!==true) return;
  resetSession(inSession && !info.reset);
  if (changed) {
    state.hero = next;
    state.buildStyle = '';
  }
  if (modal.open && !modal.matches('.overlay-dialog, .configuration, .hero-dialog, .client-dialog')) modal.close();
  render();
  if (modal.open && modal.matches('.overlay-dialog')) showOverlay();
}
function receiveOffer(info) {
  if (!data || !overlay.enabled || !overlay.cards || info.revision!==sessionRevision ||
      String(info.hero)!==state.hero || !Array.isArray(info.ids)) return;
  lastOffer=info.ids.map(String).filter(id=>Object.hasOwn(data.augments,id)).slice(0,4);
}
function receiveHeld(info) {
  if (!data || !overlay.enabled || !overlay.cards || info.revision!==sessionRevision || String(info.hero)!==state.hero) return;
  const ids=Array.isArray(info.ids) ? info.ids : [info.id];
  const added=[...new Set(ids.map(String))].filter(id=>Object.hasOwn(data.augments,id) && !state.held.includes(id)).slice(0,6-state.held.length);
  if (!added.length) return;
  for (const id of added) hold(id,false);
  // A late confirmation may precede an already known pick. Only accept a
  // complete ordering of the current IDs, never drop a manual entry.
  const ordered = [...new Set(ids.map(String))];
  if (ordered.length===state.held.length && ordered.every(id=>state.held.includes(id))) state.held=ordered;
  render(true);
  if (modal.open && modal.matches('.picker')) {
    const list=modal.querySelector('.picker-list');
    if (list) list.innerHTML=pickerList(modal.querySelector('#pick-search')?.value||'');
  }
  toast('本局已拿 · '+added.map(id=>aug(id).name).join('、'));
}
function showOverlay() {
  const previews = [['lobby','lobby','预览选人界面'],['cards','cards','预览三选一'],['panel','overlay','预览悬停小窗']];
  const options = [['bench','队伍和备战席'],['cards','选牌胜率'],['panel','悬停小窗'],['dockLeft','小鹿放在左上角']];
  openModal('局内浮窗',`<div class="overlay-settings scroll">
    <div class="preview-actions">${previews.map(([value,glyph,label])=>
      `<button ${action('preview',value)}>${icon(glyph,23)}${label}</button>`).join('')}</div>
    <div class="opacity-row"><span>小窗背景</span>${segment('opacity',[[0,'透明'],[1,'半透明'],[2,'不透明']],overlay.opacity)}</div>
    <div class="opacity-row"><span>本局英雄</span>${segment('heroMode',[['auto','自动识别'],['lock','锁定 '+escapeText(hero().name)]],overlay.manual?'lock':'auto')}</div>
    <div class="overlay-controls">
      <label class="overlay-toggle"><strong>实战识别</strong><small>下次启动沿用此设置</small>
        <input type="checkbox" role="switch" aria-label="实战识别" data-overlay="enabled" ${overlay.enabled?'checked':''} ${bridge?'':'disabled'}></label>
      <p>点「重新识别」可重读英雄或候选卡，漏记时可悬停底部符文图标核对。自动识别只处理前台游戏的局部画面，不保存截图。</p>
      <div class="overlay-options">${options.map(([key,label])=>
        `<label class="checkline"><input type="checkbox" data-overlay="${key}" ${overlay[key]?'checked':''}>${label}</label>`).join('')}</div>
    </div>
    <div class="overlay-state"><span>当前状态</span><span id="overlay-status" role="status">${escapeText(overlayStatus)}</span></div>
  </div>`,'overlay-dialog');
}
function dataBusy() {
  return ['starting','saving','checking','loading'].includes(settings.status);
}
function updateMessage() {
  const pending = dataBusy();
  const failed = settings.status==='error';
  const last = settings.source && beijingTime(localStorage.getItem('lastDataCheck:'+settings.source));
  const message = liveMessage || (settings.status==='starting'?'正在读取设置…':settings.source?'已加载本地统计。':'正在使用内置数据。');
  for (const label of document.querySelectorAll('.last-checked')) {
    label.textContent = last ? '上次成功检查 '+last : '尚无成功检查记录';
  }
  for (const label of document.querySelectorAll('#home-status, #status-text')) {
    label.textContent = message;
    label.title = message;
    label.classList.toggle('warning',failed);
  }
  for (const button of document.querySelectorAll('.data-check')) {
    button.disabled = pending;
    button.setAttribute('aria-busy',String(pending));
    button.querySelector('span').textContent = settings.status==='checking'?'检查中…':
      settings.status==='loading'?'载入中…':'检查数据更新';
  }
  for (const box of document.querySelectorAll('#auto-update, #home-auto-update')) box.checked=state.autoUpdate;
  for (const field of modal.querySelectorAll('#source, [data-do="save-source"]')) field.disabled=pending;
  const summary = modal.querySelector('#data-summary');
  const hint = modal.querySelector('#source-hint');
  if (hint) {
    const useCos=settings.cos && settings.source==='https://github.com/zhaojiexi/tide-data';
    hint.textContent = (useCos?'默认统计和客户端更新优先使用腾讯云 COS，连接失败时回退到 GitHub。':
      '支持 GitHub、GitLab 和极狐 GitLab 的公开数据仓库。') + '清空地址并保存后，仅使用内置统计。';
  }
  if (summary && data) {
    summary.textContent = data.patch+' · 全分段 · '+count(data.matches)+' 场';
    modal.querySelector('.data-times').innerHTML=dataTimes();
  }
}
function resetSession(keepHeld=false) {
  sessionRevision++;
  lastOffer=[];
  if(!keepHeld){gameRevision++;state.held=[];}
  state.candidates=[];
  state.query='';
  state.rarity='all';
}
function toggleCandidate(id) {
  if (state.held.includes(id)) return;
  if (state.candidates.includes(id)) state.candidates=state.candidates.filter(x=>x!==id);
  else if (state.candidates.length===3) return toast('已选三张，先移除一张再添加');
  else state.candidates.push(id);
  state.page='rank';
}
function hold(id, take) {
  if (state.held.includes(id)) return;
  if (state.held.length>=6) return toast('已拿记录已满，请先移除一张');
  sessionRevision++;
  state.held.push(id);
  if (lastOffer.includes(id)) lastOffer=[];
  state.candidates=state.candidates.filter(x=>x!==id);
  if (take) {
    state.candidates=[];
    state.query='';
    toast('已记入本局已拿符文');
  }
}
function askUpdate() {
  if (dataBusy()) return;
  if (!bridge || !settings.source) {
    liveMessage=bridge?'请先保存数据仓库地址，当前可离线使用。':'请在 Windows 客户端中检查更新。';
    if (bridge && !modal.open) showSettings();
    updateMessage();
    return;
  }
  settings.status='checking';
  localStorage.setItem('lastDataAttempt:'+settings.source,String(Date.now()));
  liveMessage='正在检查统计数据…';
  updateMessage();
  bridge.postMessage('update');
}
document.addEventListener('click', event=>{
  const button=event.target.closest('[data-do]');
  if (!button || button.disabled) return;
  const {do:key,value:v}=button.dataset;
  let keep=true;
  switch (key) {
    case 'close': modal.close();return;
    case 'project-home':
      if (bridge) {
        event.preventDefault();
        bridge.postMessage('project-home');
      }
      return;
    case 'page': state.page=v;keep=false;break;
    case 'settings': showSettings();return;
    case 'client-check': checkClient('manual');return;
    case 'client-review': showClientUpdate();return;
    case 'client-releases': bridge?.postMessage('client-releases');return;
    case 'client-install':
      if (!bridge || client.status!=='available' || !client.latest || !modal.open || !modal.classList.contains('client-dialog')) return;
      client.status='downloading';
      client.message='正在下载客户端更新…';
      syncClientControls();
      bridge.postMessage('client-install');
      return;
    case 'overlay': showOverlay();return;
    case 'heroMode':
      overlay.manual=v==='lock';
      showOverlay();
      sendOverlay();
      return;
    case 'preview':
      if (bridge) bridge.postMessage('preview:'+v);
      else {
        overlayStatus='请在 Windows 客户端中预览浮窗';
        displayOverlayStatus();
      }
      return;
    case 'opacity':
      overlay.opacity=Number(v);
      for (const option of modal.querySelectorAll('[data-do="opacity"]')) {
        option.setAttribute('aria-pressed',String(option===button));
      }
      sendOverlay();
      return;
    case 'save-source':
      if (!bridge) return toast('请在 Windows 客户端中设置数据仓库');
      if (dataBusy()) return;
      settings.status='saving';
      liveMessage='正在保存数据仓库…';
      updateMessage();
      bridge.postMessage('source:'+document.querySelector('#source').value.trim());
      return;
    case 'update': askUpdate();return;
    case 'heroes':
      openModal('选择英雄',searchBox('hero-search','搜索英雄、称号或拼音首字母')+`<div class="scroll hero-list">${heroList('')}</div>`,'hero-dialog');
      return;
    case 'hero':
      if (overlay.enabled && inSession) {
        overlay.manual=true;
        toast('本局已锁定 '+data.heroes[v].name+'，可在「局内浮窗」恢复自动识别');
      }
      if (v!==state.hero) {
        resetSession(inSession);
        state.hero=v;
        state.buildStyle='';
        localStorage.setItem('hero',v);
        keep=false;
      }
      break;
    case 'favorite':
      state.favorites=state.favorites.includes(state.hero)?state.favorites.filter(id=>id!==state.hero):[state.hero,...state.favorites];
      localStorage.setItem('favorites',JSON.stringify(state.favorites));
      toast(state.favorites.includes(state.hero)?'已收藏，切换英雄时将优先显示':'已取消收藏');
      break;
    case 'rarity': state.rarity=v;keep=false;break;
    case 'show-all':
      state.rarity='all';
      state.query='';
      state.minimum=0;
      localStorage.setItem('minimum','0');
      keep=false;
      break;
    case 'sort':
      state.descending=state.sort===v?!state.descending:true;
      state.sort=v;
      keep=false;
      break;
    case 'filter':
      openModal('最低样本场次',`<div class="detail">${segment('threshold',[['0','不限'],['200','200 场'],['1000','1,000 场'],['5000','5,000 场']],state.minimum)}
      <p>符文排行隐藏低于此场次的记录，搜索时仍可查看。成装按胜率排序时，小样本装备排在最后。</p></div>`);
      return;
    case 'threshold': state.minimum=Number(v);localStorage.setItem('minimum',v);keep=false;break;
    case 'pick':
      pickerMode=v;
      openModal(v==='held'?'添加已拿符文':'添加候选符文',searchBox('pick-search','搜索符文名称')+`<div class="picker-list scroll">${pickerList('')}</div>`,'picker');
      return;
    case 'candidate': toggleCandidate(v);break;
    case 'take': hold(v,true);keep=false;break;
    case 'held': hold(v,false);break;
    case 'unhold': sessionRevision++;state.held=state.held.filter(id=>id!==v);break;
    case 'clear': state.candidates=[];break;
    case 'reset': resetSession();keep=false;toast('已清空本局记录');break;
    case 'detail': details(v);return;
    case 'pair': pairDetail(v);return;
    case 'itemSort': state.itemSort=v;break;
    case 'pairSort': state.pairSort=v;break;
    case 'buildStyle': state.buildStyle=v;break;
    case 'buildPage': state.buildPage=v;break;
    default: return;
  }
  if (modal.open) modal.close();
  render(keep);
});
function resumeChecks() {
  showPendingUpdate();
  scheduleChecks();
}
modal.addEventListener('close',resumeChecks);
document.addEventListener('visibilitychange',()=>{ if (!document.hidden) resumeChecks(); });
modal.addEventListener('click',e=>{
  if(e.target!==modal) return;
  const box=modal.getBoundingClientRect();
  if (e.clientX<box.left || e.clientX>box.right || e.clientY<box.top || e.clientY>box.bottom) modal.close();
});
document.addEventListener('input',event=>{
  const {id,value}=event.target;
  if (id==='rank-search') {
    state.query=value;
    const rows=document.querySelector('#ranking-rows');
    rows.innerHTML=rankRows();
    rows.scrollTop=0;
  }
  if (id==='hero-search') document.querySelector('.hero-list').innerHTML=heroList(value);
  if (id==='pick-search') document.querySelector('.picker-list').innerHTML=pickerList(value);
  if (id==='auto-update' || id==='home-auto-update') {
    state.autoUpdate=event.target.checked;
    localStorage.setItem('autoUpdate',String(state.autoUpdate));
    updateMessage();
    scheduleChecks();
  }
  if (id==='startup-option' && startupOption.available && !startupOption.pending) {
    requestStartupOption(event.target.checked?'on':'off');
  }
  if (id==='auto-client-update') {
    state.autoClientUpdate=event.target.checked;
    if (!state.autoClientUpdate) promptOnUpdate=false;
    localStorage.setItem('autoClientUpdate',String(state.autoClientUpdate));
    scheduleChecks();
  }
  const key=event.target.dataset.overlay;
  if (['enabled','bench','panel','cards','dockLeft'].includes(key)) {
    overlay[key]=event.target.checked;
    if (key==='dockLeft') localStorage.setItem('overlayDockLeft',String(overlay.dockLeft));
    if (key==='enabled') {
      localStorage.setItem('overlayEnabled',String(overlay.enabled));
      inSession=false;
      overlayStatus=overlay.enabled?'等待英雄联盟窗口进入前台':'实战识别已关闭';
      displayOverlayStatus();
    }
    sendOverlay();
  }
});
async function loadStats() {
  for(const folder of data?['current']:['current','data']) {
    try {
      const result=await fetch('../'+folder+'/stats.json',{cache:'no-store'});
      if (!result.ok) continue;
      const next=await result.json();
      if (!next.heroes || !next.augments || !next.items || !Object.keys(next.heroes).length) continue;
      if (!next.heroes[state.hero]) state.hero=Object.keys(next.heroes)[0];
      if (data && data.patch!==next.patch) resetSession();
      data=next;
      state.candidates=state.candidates.filter(id=>hero().augments[id]?.[0]);
      state.held=state.held.filter(id=>data.augments[id]);
      render();
      return true;
    } catch(error) { console.error(error); }
  }
  if (!data) root.innerHTML='<div class="loading">读取数据失败，请检查内置数据包是否完整。</div>';
  return false;
}
async function startup() {
  bridge?.addEventListener('message',async event=>{
    const info=event.data;
    if (info?.type==='client-visibility') {
      clientWindowVisible=info.visible===true;
      if (clientWindowVisible) resumeChecks();
      return;
    }
    if (info?.type==='reopen' || info?.type==='clock-changed') {
      resumeChecks();
      return;
    }
    if (info?.type==='client') return receiveClient(info);
    if (info?.type==='startup-option') return receiveStartupOption(info);
    if (info?.type==='last-offer') return receiveOffer(info);
    if (info?.type==='confirmed-held') return receiveHeld(info);
    if (info?.type==='overlay') return receiveOverlay(info);
    if (info?.type!=='status') return;
    settings.cos=info.cos===true;
    if (info.status==='ready' && startupCheckHandled) return;
    if (info.version) settings.version=info.version;
    settings.status=info.status;
    if (typeof info.source==='string') settings.source=info.source;
    liveMessage=info.message||'';
    if (info.status==='updated' || info.status==='saved' || (reloadPending && info.status==='current')) {
      const source=modal.querySelector('#source');
      if (source && info.status==='saved') source.value=settings.source;
      settings.status='loading';
      liveMessage='正在载入统计数据…';
      updateMessage();
      reloadPending=!await loadStats();
      if (reloadPending) {
        settings.status='error';
        liveMessage='新统计读取失败，继续使用当前数据。';
        updateMessage();
        scheduleChecks();
        return;
      }
      settings.status=info.status;
      liveMessage=info.message||'';
      if (info.status==='updated') toast('数据更新完成');
    }
    if ((info.status==='updated' || info.status==='current') && settings.source) {
      localStorage.setItem('lastDataCheck:'+settings.source,String(Date.now()));
    }
    updateMessage();
    if (info.status==='ready' && !startupCheckHandled) {
      startupCheckHandled = true;
      if (state.autoClientUpdate && remainingTime('client')) {
        promptOnUpdate = true;
        bridge.postMessage('client-restore');
      }
    }
    // Saving a source is a user-initiated request, like the manual Check button.
    if (info.status==='saved' && settings.source) askUpdate();
    scheduleChecks();
  });
  await loadStats();
  if (!bridge) return;
  if (data && root.querySelector('#ranking-rows')) bridge.postMessage('app-ready');
  bridge.postMessage('settings');
}
startup();
