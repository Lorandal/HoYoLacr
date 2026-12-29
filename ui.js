'use strict';
const $=s=>document.querySelector(s),bar=$('#bar'),page=$('#page'),rail=$('#rail'),layer=$('#layer');
let state=initial(),panel='',previous=null,noteTimer,scenario='',timers=[],busy=false;
const sceneImage=src=>window.lacrDesktop&&src.endsWith('.webp')&&!src.startsWith('pulls/')?
  (window.lacrPublic?.poster(src.split('.')[0])||'assets/default-wall.svg'):'assets/'+src;
const img=(src,cls='',alt='')=>`<img class="${cls}" alt="${alt}" src="${sceneImage(src)}" draggable="false">`;
const esc=s=>String(s).replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;');
const button=(act,html,cls='',attrs='')=>`<button type="button" data-do="${act}" class="${cls}" ${attrs}>${html}</button>`;
const glyph=(act,k,title,cls='',s=20)=>button(act,icon(k,s),'glyph '+cls,`aria-label="${title}" title="${title}"`);
const tag=(act,txt,sel,cls='')=>button(act,txt,cls+(sel?' on':''),`aria-pressed="${sel}"`);
const avatar=()=>window.mys?window.mys.userFace():`<span class="avatar loggedOut">${icon('user',26)}</span>`;
const gameImg=(g,cls='')=>img(g+'-icon.png','game-img '+cls);
function notify(msg){clearTimeout(noteTimer);const t=$('#toast');t.textContent=msg;t.classList.add('show');noteTimer=setTimeout(()=>t.classList.remove('show'),2600)}
function delay(fn,ms){timers.push(setTimeout(fn,ms))}
function flip(set,key){set.has(key)?set.delete(key):set.add(key)}
const maskId=id=>!id?'—':state.masked?id.slice(0,2)+'****'+id.slice(6):id;
const uid=g=>maskId(games[g]?.uid);
// The standalone view has no secondary account or account identifier.
const altUID=()=>'—';
const accountID=()=>'—';
const myRoles=()=>roles.filter(r=>state.linked.has(r.g));
const signedCount=()=>myRoles().filter(r=>state.signed.has(r.g)).length;
const connected=()=>state.logged&&!state.expired;
function caption(action,symbol,label){
 return button(action,'<span class="winGlyph" aria-hidden="true">'+symbol+'</span>','glyph sys'+(action==='closeApp'?' x':''),'aria-label="'+label+'" title="'+label+'"');
}
const navTools=[
 ['daily','clock','今日动态'],['events','calendar','版本活动'],['draw','star','抽卡记录'],
 ['screenshots','photo','游戏截图'],['sign','signMark','米游社签到']
];
function navShortcuts(){
 if(state.wall)return '';
 return '<nav class="navTools" aria-label="常用工具">'+navTools.map(([id,mark,name])=>
  button('nav:'+id,icon(mark,19),'navTool',`title="${name}" aria-label="${name}"${state.pane===id?' aria-current="page"':''}`)
 ).join('')+'</nav><span class="sep"></span>';
}
function navGame(){
 const s=state;
 if(s.pane==='draw')return s.record==='beyond'?'hk4e':s.record;
 if(s.pane==='events')return s.eventGame;
 if(s.pane==='screenshots')return s.shotGame;
 return s.pane==='home'?s.g:undefined;
}
const navScrollAreas='.timeline,.dailyPage,.dataPage,.tableRows,.roleList,.checkRows,.shotScroll';
const navOffsets=()=>Array.from(page.querySelectorAll(navScrollAreas),el=>el.scrollTop);
function navApplyOffsets(offsets){
 page.querySelectorAll(navScrollAreas).forEach((el,i)=>{if(offsets[i])el.scrollTop=offsets[i]});
}
// The gallery replaces its loading screen after the asynchronous scan.
let navGalleryObserver;
function navRestore(offsets){
 if(state.pane!=='screenshots'||!offsets[0]||page.querySelector('.shotList'))return navApplyOffsets(offsets);
 navGalleryObserver=new MutationObserver(()=>{
  if(!page.querySelector('.shotList')&&page.querySelector('[aria-busy="true"]'))return;
  navGalleryObserver.disconnect();
  navApplyOffsets(offsets);
 });
 navGalleryObserver.observe(page,{childList:true});
}
function renderNavigation(root,html){
 const action=root.contains(document.activeElement)&&document.activeElement.dataset.do;
 root.innerHTML=html;
 if(root===rail)window.lacrUpdate?.badge?.();
 if(action)root.querySelector('[data-do="'+CSS.escape(action)+'"]:enabled')?.focus({preventScroll:true});
}
function header(){
 const s=state;
 const full=window.lacrDesktop?.maximized??!!document.fullscreenElement;
 const back=s.pane==='home'?'':button('page:home',icon('left',17)+'返回游戏','backGame','title="返回'+games[s.g].name+(s.navHistory?.length?'':' · Esc')+'"');
 const extra=window.lacrGames?.headerControl()??button('demo','设计预览','preview','title="预览首次启动、缺少组件等情况"');
 renderNavigation(bar,`<div class="barStart">${button('logo',img('brand.svg','','HOYO LACR+'),'brand','title="启动页"')}${back}</div>
 <div class="tools">${navShortcuts()}${extra?extra+'<span class="sep"></span>':''}${caption('min','&#xE921;','最小化')}${caption('max',full?'&#xE923;':'&#xE922;',full?'还原':window.lacrDesktop?'最大化':'全屏预览')}${caption('closeApp','&#xE8BB;',window.lacrGames?'关闭':'关闭预览')}</div>`);
}
function side(){
 const s=state;
 const group=gameSwitch.ordered(window.lacrGames?[...s.available]:[...new Set([...s.available,s.g])]);
 const current=navGame();
 renderNavigation(rail,`<div class="gamebar">${gameSwitch.marker(group.indexOf(current))}${group.map(g=>{
 const focus=current===g;
 return button('pick:'+g,gameImg(g)+`<span class="tip">${games[g].name}</span>`,'pick'+(focus?' selected':''),`aria-label="${games[g].name}" aria-description="长按并拖动即可排序，也可以按住 Alt，再按向上或向下键" aria-keyshortcuts="Alt+ArrowUp Alt+ArrowDown" aria-pressed="${focus}"`)
 }).join('')}${button('library',`<span class="all"><svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.8"><rect x="2.15" y="2.15" width="8.1" height="8.1" rx="2.55"/><rect x="14.25" y="2.65" width="7.1" height="7.1" rx="2.2"/><rect x="2.65" y="14.25" width="7.1" height="7.1" rx="2.2"/><rect x="13.75" y="13.75" width="8.1" height="8.1" rx="2.55"/></svg></span><span class="tip">全部游戏</span>`,'pick','aria-label="全部游戏"')}</div>
 <div class="divider"></div>${button('account',`<span class="accountFace">${avatar()}<i class="menuIcon">${icon('menu',13,2.4)}</i></span><span class="tip">账号与工具</span>`,'pick account'+(s.pane!=='home'?' active':''),'aria-label="米哈游账号与工具" aria-haspopup="dialog"')}`);
}
function render(from){
 window.lacrDesktop?.remember(state);
 const s=state;
 const schedule=s.pane==='events'?[s.eventGame,s.eventTab,s.eventScope].join(':'):'';
 const scroll=schedule&&page.dataset.schedule===schedule?page.querySelector('.timeline')?.scrollTop:0;
 if(!from&&s.pane==='home'&&page.className==='home'&&page.querySelector('.cover.'+s.g)
    &&!!page.querySelector('.cover.clean')===s.wall){
   header();side();
   const launch=page.querySelector('.launch'), controls=launchControls();
   if(launch.dataset.controls!==controls){launch.innerHTML=controls;launch.dataset.controls=controls}
   if(page.querySelector('.news').classList.contains('compact')===s.newsOn)updateNews();
 }else if(!from||!gameSwitch.swap(from)){
   header();side();
   page.className=s.pane;
   page.dataset.schedule=schedule;
   const drawFocus=s.pane==='draw'&&page.contains(document.activeElement)&&
     document.activeElement.matches('[data-do=uids],[data-do=recordChooser],[data-do=choosePool]')&&panelFocusSelector();
   page.innerHTML=s.pane==='home'?home():s.pane==='draw'?records():s.pane==='events'?events():s.pane==='daily'?daily():s.pane==='screenshots'?window.lacrShots.view():checkin();
   if(s.pane==='draw'){
     window.lacrLedger?.mounted?.();
     if(drawFocus)page.querySelector(drawFocus)?.focus({preventScroll:true});
   }
   if(scroll)page.querySelector('.timeline').scrollTop=scroll;
   if(s.pane==='home'){gameSwitch.display();updateNews()}
 }
 window.lacrMedia.sync();window.lacrPublic?.update();window.mys?.onPage();window.lacrShots?.update();window.lacrGifts?.sync?.();
 document.title='HOYO LACR+ · '+({home:games[s.g].name,draw:'抽卡记录',screenshots:'游戏截图',sign:'米游社签到',events:'活动',daily:'动态'})[s.pane]+(window.lacrGames?'':' · 设计预览');
}
function navExporting(){
 if(window.lacrLedger?.saving){notify('正在保存抽卡记录，请稍候');return true}
 if(state.pane!=='screenshots'||!window.lacrShots?.exporting)return false;
 notify('请等截图导出完成后再切换页面');
 return true;
}
function changePage(p,g,pointer=false,restore=null){
 if(navExporting())return;
 const s=state,before=s.pane;
 const current=navGame(),preferred=current||s.g;
 navGalleryObserver?.disconnect();
 if(p==='home')s.navHistory=[];
 else if(before!=='home'&&p!==before&&!restore){
   const history=s.navHistory??=[];
   if(history.length>=24)history.shift();
   history.push({pane:before,game:before==='draw'?s.record:current,scroll:navOffsets(),
     pool:s.pool,alt:s.alt,history:s.history,tab:s.eventTab,scope:s.eventScope});
 }
 const fromChooser=(panel==='recordChooser'&&p==='draw')||(panel==='eventChooser'&&p==='events')||(panel==='shotChooser'&&p==='screenshots');
 const from=pointer&&s.pane==='home'&&p==='home'&&games[g]&&g!==s.g&&!s.wall?s.g:null;
 hide();
 if(p==='home'&&g&&games[g]){
   if(s.g!==g){s.tab=0;s.pic=0}
   s.g=g;
 }
 if(before==='screenshots'&&p!=='screenshots'){
   window.gallerySend?.('close',s.shotGame);
   window.lacrShots.close();
 }
 if(p==='screenshots')s.shotGame=g||preferred;
 if(p==='draw'){
   const manual=before==='draw'?s.record:before!=='home'&&current;
   const dest=g||manual||window.lacrLedger?.initialGame(preferred)||preferred;
   if(logGames.includes(dest)&&s.record!==dest){s.record=dest;s.pool=0;s.alt=false;s.history=false}
   if(restore){s.pool=restore.pool;s.alt=restore.alt;s.history=restore.history}
 }
 if(p==='events'){
   const available=window.lacrPublic?.eventGames||recordGames;
   s.eventGame=available.includes(g||preferred)?g||preferred:'hk4e';
   // A role's direct link opens all events. Changing the calendar's own game keeps its filters.
   const direct=before!=='events'&&!!g;
   s.eventTab=restore?.tab??(direct?0:s.eventTab??0);
   s.eventScope=restore?.scope??(direct?0:s.eventScope??0);
 }
 s.wall=false;s.pane=p;render(from);motion.pageIn(before);
 if(restore)navRestore(restore.scroll);
 if(fromChooser)page.querySelector('.gameHeading .eventChoice')?.focus({preventScroll:true});
 else if(motion.keyboard&&!panel){
   const target=p==='home'?rail.querySelector('.pick.selected')||rail.querySelector('[data-do=library]'):bar.querySelector('.navTool[aria-current]');
   target?.focus({preventScroll:true});
 }
}
function launchControls(){
 if(window.lacrGames)return window.lacrGames.launchButtons();
 const s=state,g=s.g,G=games[g],isOn=k=>s[k].has(g)&&s.tool;
 const mode=!s.available.has(g)?'定位游戏':s.pending.has(g)?'正在启动':s.running.has(g)?'游戏运行中':s.update.has(g)?'前往更新':'开始游戏';
 const act=({定位游戏:'locate',游戏运行中:'running',前往更新:'official'})[mode]||'play';
 const options=[G.fps?(icon('speed',18)+(isOn('fps')?'120 FPS':'默认帧率')):'',G.mobile||G.touch&&s.touchEnabled?(icon(isOn('mobile')||isOn('touch')?'phone':'keyboard',17)+(isOn('mobile')||isOn('touch')?'移动端按钮':'键鼠')):'',G.dx12&&s.dx12.has(g)?'DX12':''].filter(Boolean);
 return `${options.length?button('options',options.join('<i></i>')+icon('right',14),'modes','title="启动设置"'):''}
   <div class="startGroup">${button(act,icon(mode==='开始游戏'?'play':mode==='定位游戏'?'folder':mode==='前往更新'?'out':mode==='正在启动'?'reload':'checkCircle',23,1.7)+'<span>'+mode+'</span>','start'+(s.pending.has(g)?' spin':''),s.pending.has(g)?'disabled':'')+glyph('options','tune','启动设置','startOpts',24)}</div>`;
}
function edgeShortcut(action,mark,label,style,attrs){
 const face='<span class="shortcutFace"><span class="shortcutContent">'+mark+'<span>'+label+'</span></span></span>';
 return button(action,face,'edgeShortcut '+(style==='newsPeek'?'':'toolShortcut ')+style,attrs);
}
// Moving a mouse does not clear :focus-visible. Give the pointer the
// caption without taking keyboard focus or changing the next Tab target.
page.addEventListener('pointermove',event=>{
 const focused=document.activeElement;
 if(event.pointerType!=='touch'&&focused?.classList.contains('toolShortcut')&&
    !focused.classList.contains('pointerMoved'))focused.classList.add('pointerMoved');
},{passive:true});
for(const type of ['keydown','focusout'])page.addEventListener(type,event=>{
 if(event.target.classList.contains('toolShortcut'))event.target.classList.remove('pointerMoved');
});
function home(){
 const s=state,g=s.g;
 return `<div class="cover ${g} ${s.wall?'clean':''}">
  <div class="gameMedia"></div>
  <div class="artTools">
   ${!s.wall?edgeShortcut('official',icon('out',17),'官方启动器','launcherShortcut','aria-label="官方启动器" aria-description="更新与预下载"'):''}
   ${!s.wall&&window.lacrGifts?edgeShortcut('gifts',icon('gift',18),'兑换码','giftsShortcut','aria-label="兑换码"'):''}
   ${!s.wall&&window.lacrPublic?edgeShortcut('navVideo',icon('play',18),'继续播放','navVideo','aria-label="视频背景"'):''}
   ${edgeShortcut('wall',icon(s.wall?'eye':'hide',19),s.wall?'显示界面':'隐藏界面','wallShortcut',s.wall?'aria-label="返回游戏主页"':'aria-label="只看壁纸"')}
  </div>
  <section class="news" aria-label="游戏资讯"></section>
  <section class="launch" aria-label="启动操作">${launchControls()}</section></div>`
}
// Keep the banner, focus and links alive while changing category. Only a new
// feed can change the available categories or the contents of the rail.
const newsRender=new WeakMap();
function selectNewsTab(card,index,animate){
 const body=card?.querySelector('.newsBody');
 if(!body)return;
 const tabs=[...body.querySelectorAll('.newsTab')];
 const slot=tabs.findIndex(t=>t.dataset.do==='news:'+index);
 if(slot<0)return;
 state.tab=index;
 body.classList.toggle('switchTab',animate&&!motion.reduce.matches);
 body.style.setProperty('--selection',slot);
 tabs.forEach((tab,i)=>{
   tab.classList.toggle('on',i===slot);
   tab.ariaPressed=String(i===slot);
 });
 body.querySelectorAll('.headlinePage').forEach((pane,i)=>pane.inert=i!==slot);
}
function updateNews(){
 const s=state,n=$('.news');if(!n)return;
 const {pictures,groups}=news[s.g];
 const previous=newsRender.get(n),focus=n.contains(document.activeElement)?document.activeElement:null;
 n.classList.toggle('compact',!s.newsOn);
 if(!groups[s.tab]?.length)s.tab=groups.findIndex(a=>a.length);
 const tabNames=['活动','公告','资讯'];
 if(!pictures[s.pic])s.pic=0;
 const p=pictures[s.pic];
 const ext=(url,html,cls,title)=>`<a class="${cls}" href="${esc(url)}" target="_blank" rel="noopener noreferrer" title="${esc(title)}">${html}</a>`;
 if(!n.querySelector('.banner')){
   n.innerHTML=`<div class="newsDeck"><div class="banner">
    ${ext(p.link,'<img draggable="false" decoding="async" alt="查看活动详情">','bannerLink','在浏览器中查看原文')}
    <div class="slides"></div>
    ${glyph('prevPic','left','上一张','flip prev',17)+glyph('nextPic','right','下一张','flip next',17)}
    </div><div class="newsBody"><div class="newsNav"></div><div class="headlines"></div></div></div>`+
     edgeShortcut('toggleNews',icon('news',18),'游戏资讯'+icon('up',14),'newsPeek','aria-expanded="false" aria-label="展开游戏资讯"');
 }
 const link=n.querySelector('.bannerLink'),image=link.firstElementChild,src=window.lacrMedia.src(p);
 const slides=n.querySelector('.slides'),nav=n.querySelector('.newsNav');
 const changed=previous?.game!==s.g||previous.pictures!==pictures||previous.open!==s.newsOn||
   image.getAttribute('src')!==src||slides.childElementCount!==pictures.length||
   slides.querySelector('.slide.on')?.dataset.do!=='pic:'+s.pic;
 if(image.getAttribute('src')!==src)image.src=src;
 if(link.getAttribute('href')!==p.link)link.href=p.link;
 if(slides.childElementCount!==pictures.length){
   slides.innerHTML=pictures.map((_,i)=>tag('pic:'+i,`<i class="dotInk"></i><span class="sr">第 ${i+1} 张</span>`,i===s.pic,'slide')).join('');
 }
 if(changed)window.lacrMedia.indicate(slides,s.pic,false);
 const available=tabNames.map((_,i)=>i).filter(i=>groups[i]?.length);
 const list=n.querySelector('.headlines');
 const tabsChanged=nav.dataset.tabs!==available.join(',');
 if(tabsChanged){
   nav.dataset.tabs=available.join(',');
   const buttons=available.map(i=>tag('news:'+i,tabNames[i],i===s.tab,'newsTab')).join('');
   const labels=available.map(i=>'<span>'+tabNames[i]+'</span>').join('');
   nav.innerHTML='<div class="newsTabs">'+buttons+'<div class="newsHighlight" aria-hidden="true" inert>'+labels+'</div></div>'+
     glyph('toggleNews','down','收起资讯','collapse',16);
 }
 const rows=available.map(i=>groups[i].slice(0,2).map(o=>
   ext(o.link,`<span>${esc(o.title)}</span><time>${esc(o.date)}</time>`,'post',o.title)).join(''));
 // A new article in another category must not replace a focused link, reset
 // a pending picture request or interrupt a tab transition.
 if(tabsChanged){
   list.innerHTML='<div class="headlineRail">'+rows.map(html=>'<div class="headlinePage" inert>'+html+'</div>').join('')+'</div>';
 }else list.querySelectorAll('.headlinePage').forEach((pane,i)=>{
   if(previous?.rows[i]!==rows[i])pane.innerHTML=rows[i];
 });
 newsRender.set(n,{game:s.g,pictures,open:s.newsOn,rows});
 if(tabsChanged||nav.querySelector('.newsTab.on')?.dataset.do!=='news:'+s.tab)selectNewsTab(n,s.tab,false);
 const full=n.querySelector('.newsDeck'),peek=n.querySelector('.newsPeek'),fold=n.querySelector('.collapse');
 full.inert=!s.newsOn;
 peek.inert=s.newsOn;
 fold.setAttribute('aria-expanded','true');
 (s.newsOn?peek:fold).removeAttribute('data-do');
 (s.newsOn?fold:peek).dataset.do='toggleNews';
 n.classList.toggle('single',pictures.length===1);
 if(focus&&s.newsOn&&!s.wall&&!panel&&(!focus.isConnected||changed&&focus.matches('.slide,.flip'))){
   let same;
   if(focus.matches('.post'))same=[...list.querySelectorAll('.headlinePage:not([inert]) a')].find(a=>a.href===focus.href);
   else if(pictures.length===1&&focus.matches('.slide,.flip'))same=link;
   else if(focus.matches('.slide')){
     const old=previous?.pictures[Number(focus.dataset.do.slice(4))];
     const index=old?pictures.findIndex(pic=>pic.link===old.link&&window.lacrMedia.src(pic)===window.lacrMedia.src(old)):-1;
     same=slides.children[index]||slides.querySelector('.slide.on');
   }else if(focus.matches('.flip'))same=focus;
   else same=[...nav.querySelectorAll('button')].find(b=>b.dataset.do===focus.dataset.do);
   (same||nav.querySelector('.newsTab.on')||fold).focus({preventScroll:true});
 }
 if(changed)window.lacrMedia.reset(true);
}

// Native scroll also covers touch inertia, keyboard navigation and thumb drag.
(() => {
 const fading=new WeakMap();
 document.getElementById('surface').addEventListener('scroll',({target})=>{
  if(!(target instanceof HTMLElement))return;
  if(!fading.has(target))target.classList.add('scrollingNow');
  clearTimeout(fading.get(target));
  fading.set(target,setTimeout(()=>{
   target.classList.remove('scrollingNow');
   fading.delete(target);
  },700));
 },{capture:true,passive:true});
})();
