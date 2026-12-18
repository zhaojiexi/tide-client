'use strict';

const root = document.querySelector('#app');
const modal = document.querySelector('#modal');
const bridge = window.chrome?.webview;
const state = {
  page: 'rank', hero: localStorage.getItem('hero') || '157', stage: 0,
  rarity: 'all', query: '', sort: 'win', descending: true, candidates: [], held: [],
  minimum: Number(localStorage.getItem('minimum') ?? 200),
  favorites: JSON.parse(localStorage.getItem('favorites') || '[]'),
  autoUpdate: localStorage.getItem('autoUpdate') !== 'false',
  autoClientUpdate: localStorage.getItem('autoClientUpdate') !== 'false',
  itemSort: 'games', pairSort: 'games', buildStyle:'', buildPage:'routes'
};
const settings = { version: '0.1.2', source: '', status: 'ready', message: '' };
const client = { status:'idle', latest:'', message:'' };
let startupCheckHandled = false;
const labels = { all:'全部', prismatic:'棱彩', gold:'金色', silver:'银色' };
const rounds = ['综合','第一轮','第二轮','第三轮','第四轮'];
let data;
let pickerMode = '';
let toastTimer;
let liveMessage = '';

const symbols = {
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
    <button class="data-status" ${action('settings')}><i></i>${escapeText(data.patch)}<span>·</span>数据 ${escapeText(data.date.slice(5).replace('-','/'))}</button>
    ${iconBtn('settings','settings','数据与设置')}</div></header>`;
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
    ${state.page==='rank' ? `<strong>选取轮次</strong>${segment('stage',Object.entries(rounds),state.stage)}` : ''}
    <div class="held"><strong>已拿符文</strong>${state.held.map(id=>`<button class="held-icon" ${action('unhold',id)} title="移除${augName(id)}">${emblem(id)}${icon('close',12)}</button>`).join('')}
    ${state.held.length<6 ? `<button class="add-held" ${action('pick','held')} aria-label="添加已拿符文">${icon('plus',15)}${state.held.length?'':'添加'}</button>` : ''}</div>
    <button class="link reset" ${action('reset')}>${icon('reset',15)}重置本局</button>
  </div>`;
}
function statsFor(id, round=state.stage) {
  const record = hero().augments[id];
  if (!record) return null;
  const stats = record[round] || record[0];
  if (!stats) return null;
  return {id,win:stats[0],games:stats[1],fallback:!record[round],thin:stats[1]<state.minimum};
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
  const rows = Object.keys(hero().augments).map(id=>statsFor(id)).filter(r=>r &&
    (state.rarity==='all'||aug(r.id).rarity===state.rarity));
  rows.sort((a,b)=>Number(a.fallback)-Number(b.fallback) ||
    (a[state.sort]-b[state.sort])*(state.descending?-1:1) || b.games-a.games);
  let rank = 0;
  const result = rows.map(row=>{
    const { id, win, games, fallback, thin } = row;
    const index = fallback || thin ? 0 : ++rank;
    if ((thin && !state.query.trim()) || !matchText(aug(id).name,state.query)) return '';
    const chosen = state.candidates.includes(id);
    const held = state.held.includes(id);
    const actionName = held ? '已拿' : chosen ? '取消对比' : '加入对比';
    const tag = fallback ? '综合' : thin ? '小样本' : '';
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
  const rows = state.candidates.map(id=>statsFor(id));
  const eligible = rows.filter(row=>row && !row.thin && !row.fallback);
  const best = Math.max(...eligible.map(row=>row.win));
  const showBest = rows.length>1 && eligible.length===rows.length && eligible.filter(r=>r.win===best).length===1;
  const slots = rows.map(r=>{
    const pairs = paired(r.id);
    const match = pairs[0];
    const first = showBest && r.win===best;
    return `<div class="candidate ${first?'leading':''}">
      <div class="candidate-base">${emblem(r.id)}<button ${action('detail',r.id)} class="candidate-name">${augName(r.id)}
      <small>${r.fallback?'综合':rounds[state.stage]} · ${count(r.games)} 场${r.thin?' · 小样本':''}</small></button>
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
  return `<aside class="panel collection"><div class="panel-title"><h2>${icon('layers')}已拿符文</h2><button class="link" ${action('pick','held')}>添加${icon('plus',16)}</button></div>
    ${state.held.length?state.held.map(id=>`<div class="tagged">${emblem(id)}${augName(id)}${iconBtn('unhold','close','移除',id)}</div>`).join(''):'<p>选择已拿符文，查看与它有配对记录的其他符文。</p>'}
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
    ${ranking?`${rankPanel()}<aside class="scroll right-panel">${comparePanel()}${pairsPanel(true)}</aside>`:
     `${pairsPanel(false)}${pairGuide()}`}</div>`;
  root.innerHTML = `${topBar()}<main class="wrap">${banner()}${content}</main>`;
  syncClientControls();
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
  return Object.keys(hero().augments).filter(id=>!excluding.has(id)&&matchText(aug(id).name,query))
    .map(id=>statsFor(id,pickerMode==='held'?0:state.stage)).filter(Boolean)
    .sort((a,b)=>Number(a.fallback)-Number(b.fallback)||b.games-a.games)
    .map(row=>`<button class="picker-row" ${action(pickerMode,row.id)}>${emblem(row.id)}<span>${augName(row.id)}</span>
    <small>${row.fallback?'综合 ':''}${pct(row.win)}</small></button>`).join('')||'<div class="empty">该英雄暂无匹配记录</div>';
}
function details(id) {
  const stats = hero().augments[id];
  const isHeld = state.held.includes(id);
  const chosen = state.candidates.includes(id);
  const matches = paired(id);
  const current = state.stage;
  openModal(`${emblem(id)}${augName(id)}`, `<div class="detail">
    <p>${escapeText(hero().name)} · ${labels[aug(id).rarity]||''} · 全分段</p>
    ${rounds.map((label,i)=>{
      const row = stats?.[i];
      return `<div class="round-detail ${i===current?'highlight':''}"><span>${label}</span>
        <div class="track"><i style="width:${row?row[0]*100:0}%"></i></div>
        <b>${row?pct(row[0]):'—'}</b><small>${row?count(row[1])+' 场':'无记录'}</small></div>`;
    }).join('')}
    ${matches.map(([a,b,win,games])=>`<p>全阶段搭配 ${augName(String(a)===id?b:a)} · ${pct(win)} / ${count(games)} 场</p>`).join('')}
    <div class="modal-actions"><button class="outline" ${action(isHeld?'unhold':'held',id)}>${isHeld?'从已拿移除':'标记为已拿'}</button>
    ${isHeld?'':`<button class="primary" ${action('candidate',id)}>${chosen?'移出对比':'加入对比'}</button>`}</div></div>`);
}
function pairDetail(value) {
  const [first,second] = value.split(',');
  const match = hero().pairs.find(([a,b])=>[String(a),String(b)].includes(first)&&[String(a),String(b)].includes(second));
  if (!match) return;
  openModal('双符文搭配',`<div class="detail">
    <div class="pair-detail">${[first,second].map(id=>`<button ${action('detail',id)}>${emblem(id)}${augName(id)}<small>单卡综合 ${pct(statsFor(id,0)?.win)}</small></button>`).join(icon('plus'))}</div>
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
      <label class="checkline"><input type="checkbox" id="auto-client-update" ${state.autoClientUpdate?'checked':''}>启动时检查客户端更新</label>
    </div>
    <div class="data-card">
      <div><strong>${escapeText(data.patch)} · 全分段</strong><p>统计截至 ${escapeText(data.date)} · ${count(data.matches)} 场</p></div>
      <button id="check" class="outline" ${action('update')}>${icon('refresh',14)}检查数据更新</button>
    </div>
    <p id="status-text" role="status"></p>
    <label class="checkline"><input type="checkbox" id="auto-update" ${state.autoUpdate?'checked':''}>启动时检查数据更新</label>
    <label class="source-label" for="source">数据仓库地址</label>
    <div class="source-control"><input id="source" type="url" spellcheck="false" autocomplete="off" value="${escapeText(settings.source)}" placeholder="https://github.com/zhaojiexi/tide-data">
      <button class="primary" ${action('save-source')}>保存</button></div>
    <p>GitHub 公开仓库支持 jsDelivr 备用下载，也可填写 GitLab 或极狐 GitLab 的公开项目。清空地址后保存，即可离线使用内置数据。</p>
    <h3>数据与素材来源</h3>
    <p>英雄、各轮符文、组合、出装与加点统计来自 ARAMKit（aramkit.cn），统计截至 ${escapeText(data.date)}。游戏图标取自腾讯公开游戏资料，权利归原权利人所有。</p>
    <p>数据仅供非商业使用。</p>
    </div>`,'configuration');
  syncClientControls();
  updateMessage();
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
function showClientUpdate() {
  if (!client.latest || !['available','downloading','installing'].includes(client.status)) return;
  openModal('客户端更新',`<div class="detail scroll">
    <div class="app-version"><img src="mark.svg" width="36" alt=""><b>潮汐海斗</b>
      <small>v${escapeText(settings.version)}</small>${icon('arrow',16)}<strong>v${escapeText(client.latest)}</strong></div>
    <p id="restart-note">更新后客户端会重启，本局已拿符文和候选记录将清空。请先截图保存当前对局，或等本局结束再更新。</p>
    <p id="install-status" role="status"></p>
    <div class="modal-actions">
      <button class="link" ${action('client-releases')}>查看发布页${icon('right',14)}</button>
      <button id="later-client" class="outline" ${action('close')}>稍后更新</button>
      <button id="install-client" class="primary" ${action('client-install')}>${icon('download',15)}更新并重启</button>
    </div>
  </div>`,'client-dialog');
  syncClientControls();
}
function checkClient(automatic) {
  if (!bridge || clientBusy()) return;
  client.status = 'checking';
  client.message = '正在检查客户端更新…';
  syncClientControls();
  bridge.postMessage(automatic ? 'client-check-auto' : 'client-check');
}
function receiveClient(info) {
  if (!['checking','available','current','error','downloading','installing'].includes(info.status)) return;
  const wasInstalling = client.status==='downloading' || client.status==='installing';
  client.status = info.status;
  if (info.version) settings.version = info.version;
  client.latest = info.latest || (wasInstalling ? client.latest : '');
  client.message = info.message || '';
  syncClientControls();
  if (wasInstalling && info.status==='error' && !modal.open) toast(client.message || '客户端更新失败，请在设置中重试');
}
function updateMessage() {
  const statusText = document.querySelector('#status-text');
  if (!statusText) return;
  statusText.textContent = liveMessage || (settings.source?'已配置数据仓库':'正在使用内置数据');
  for (const field of modal.querySelectorAll('#check, #source, [data-do="save-source"]')) {
    field.disabled = settings.status==='checking';
  }
}
function resetSession() {
  state.stage=0;
  state.held=[];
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
  state.held.push(id);
  state.candidates=state.candidates.filter(x=>x!==id);
  if (take) {
    state.candidates=[];
    state.query='';
    if (state.stage>0 && state.stage<4) {
      state.stage++;
      toast('已记录，切换到'+rounds[state.stage]);
    } else {
      state.stage=0;
      toast('已记录，当前显示综合胜率');
    }
  }
}
function askUpdate() {
  if (!settings.source) {
    liveMessage='请先保存数据仓库地址，当前可离线使用。';
    updateMessage();
    return;
  }
  if (settings.status!=='checking') bridge?.postMessage('update');
}
document.addEventListener('click', event=>{
  const button=event.target.closest('[data-do]');
  if (!button || button.disabled) return;
  const {do:key,value:v}=button.dataset;
  let keep=true;
  switch (key) {
    case 'close': modal.close();return;
    case 'page': state.page=v;keep=false;break;
    case 'settings': showSettings();return;
    case 'client-check': checkClient(false);return;
    case 'client-review': showClientUpdate();return;
    case 'client-releases': bridge?.postMessage('client-releases');return;
    case 'client-install':
      if (!bridge || client.status!=='available' || !client.latest || !modal.open || !modal.classList.contains('client-dialog')) return;
      client.status='downloading';
      client.message='正在下载客户端更新…';
      syncClientControls();
      bridge.postMessage('client-install');
      return;
    case 'save-source':
      if (!bridge) return toast('请在 Windows 客户端中设置数据仓库');
      bridge.postMessage('source:'+document.querySelector('#source').value.trim());
      return;
    case 'update': askUpdate();return;
    case 'heroes':
      openModal('选择英雄',searchBox('hero-search','搜索英雄、称号或拼音首字母')+`<div class="scroll hero-list">${heroList('')}</div>`,'hero-dialog');
      return;
    case 'hero':
      if (v!==state.hero) {
        resetSession();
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
    case 'stage': state.stage=Number(v);keep=false;break;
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
    case 'unhold': state.held=state.held.filter(id=>id!==v);break;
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
  if (id==='auto-update') {
    state.autoUpdate=event.target.checked;
    localStorage.setItem('autoUpdate',String(state.autoUpdate));
  }
  if (id==='auto-client-update') {
    state.autoClientUpdate=event.target.checked;
    localStorage.setItem('autoClientUpdate',String(state.autoClientUpdate));
  }
});
async function loadStats() {
  for(const folder of ['current','data']) {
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
      return;
    } catch(error) { console.error(error); }
  }
  root.innerHTML='<div class="loading">读取数据失败，请检查内置数据包是否完整。</div>';
}
async function startup() {
  await loadStats();
  if (!bridge) return;
  if (data && root.querySelector('#ranking-rows')) bridge.postMessage('app-ready');
  bridge.addEventListener('message',async event=>{
    const info=event.data;
    if (info?.type==='client') return receiveClient(info);
    if (info.type!=='status') return;
    Object.assign(settings,info);
    liveMessage=info.message||'';
    if (info.status==='updated' || info.status==='saved') {
      await loadStats();
      if (modal.open && modal.classList.contains('configuration')) showSettings();
      if (info.status==='updated') toast('数据更新完成');
    }
    updateMessage();
    if (info.status==='ready' && !startupCheckHandled) {
      startupCheckHandled = true;
      if (state.autoClientUpdate) checkClient(true);
    }
    if ((info.status==='ready'&&state.autoUpdate || info.status==='saved')&&info.source) askUpdate();
  });
  bridge.postMessage('settings');
}
startup();
