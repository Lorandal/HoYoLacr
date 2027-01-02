
let newsMotionTimer;
// Remember only safe, navigable parents. A scan, import or confirmation must
// never be replayed by returning from another dialog.
const navChildren={
 account:['prefs','manage'],prefs:['demo','library','options','launcherPath','manage'],
 options:['dxHelp','warning','backgrounds','betterGiConsent','zzzConsent','locate'],
 demo:['licenses'],manage:['roles','logout']
};
const navOrigins=new Map();
function navEscapePanel(trusted){
 const source=panel,origin=navOrigins.get(source);
 const back=origin?.parent??
  ({dxHelp:'options',warning:'options',betterGiConsent:'options',zzzConsent:'options',backgrounds:'options',licenses:'demo',logout:'manage'})[source];
 if(!back){hide();return}
 if(source==='backgrounds')window.lacrPublic?.leaveGallery();
 act(back,trusted);
 if(panel!==back||origin?.parent!==back)return;
 const body=layer.querySelector('.drawerScroll');
 if(body)body.scrollTop=origin.top;
 layer.querySelector('[data-do="'+CSS.escape(origin.action)+'"]:enabled')?.focus({preventScroll:true});
}
function act(action,trusted=false,pointer=false,restore=null){
 if(!['min','max','closeApp'].includes(action)&&navExporting())return;
 const parent=panel;
 if(!parent)navOrigins.clear();
 const children=navChildren[parent];
 const top=children?layer.querySelector('.drawerScroll')?.scrollTop||0:0;
 const result=dispatchAction(action,trusted,pointer,restore);
 if(children?.includes(panel))navOrigins.set(panel,{parent,action,top});
 return result;
}
function dispatchAction(action,trusted,pointer,restore){
 if(action==='viewUpdate'){
   if(panel||!trusted||!bar.querySelector('.updateShortcut'))return;
   show('prefs');
   previous='.pick.account';
   layer.querySelector('.appUpdate')?.scrollIntoView({block:'nearest'});
   return;
 }
 if(action==='logo'){
   if(panel||state.pane==='home'&&!state.wall)return;
   action='page:home'
 }
 if(action.startsWith('poolTab:')){
   if(panel||state.pane!=='draw'||!page.querySelector('.poolTab[data-do="'+CSS.escape(action)+'"]'))return;
   if(+action.slice(8)===state.pool)return;
   action='pool:'+action.slice(8)
 }
 if(action==='dismiss'&&panel==='locate'&&navOrigins.get('locate')?.parent==='options')return navEscapePanel(trusted);
 if(action.startsWith('nav:')){
  const target=action.slice(4);
  if(panel||target===state.pane||!navTools.some(([id])=>id===target))return;
  action='page:'+target;
 }
 const [a,v]=action.split(':'),s=state,g=s.g;
 if(a==='pick'&&(panel||!ids.includes(v)))return;
 if(window.lacrGifts?.action(a,v,trusted)||window.lacrShots?.action(a,v,trusted)||window.lacrDesktop?.command(a)||window.lacrGames?.action(a,v,trusted))return;
 if(['import','export'].includes(a)){s.format=0;s.backupAll=false;return show(a)}
 if(a==='roles'||a==='phoneOk'){s.chosen=new Set(s.logged?s.linked:roles.map(r=>r.g));return show('roles')}
 if(a==='options')s.pathOpen=false;
 if(['math','unverified','manage','recordChooser','eventChooser','scanned','qrExpired','exportPreview','demo','first','options','prefs','library','account','official','launcherPath','locate','min','closeApp','logout','login','running','uids','import','importPreview','end'].includes(a)){
   if(a==='first')s.setup=new Set(detected);return show(a)
 }
 switch(a){
  case 'dismiss':return hide();
  case 'reset':return reset();
  case 'reopen':changePage('home',s.lastGame?g:[...s.available][0]||'hk4e');break;
  case 'page':changePage(v,restore?.game,false,restore);break;
  case 'domain':changePage('draw',v);break;
  case 'eventScope':if(s.pane==='events'&&!panel&&['1','2'].includes(v)&&+v!==s.eventScope){s.eventScope=+v;refresh()}break;
  case 'eventTab':s.eventTab=+v;refresh();break;
  case 'events':changePage('events',v);break;
  case 'reloadDaily':s.fresh=true;refresh();notify('示例动态已刷新');break;
  case 'format':s.format=+v;refresh();break;
  case 'pathInfo':s.pathOpen=!s.pathOpen;refresh();break;
  case 'returnImport':show('import');break;
  case 'range':s.backupAll=!s.backupAll;s.format=0;refresh();break;
  case 'importSource':show('importPreview');break;
  case 'exportDone':hide();notify('已模拟导出，没有生成文件');break;
  case 'go':changePage('home',v,pointer);break;
  // The rail always opens the game's home. Only the title chooser changes a tool's scope.
  case 'pick':
    if(s.pane!=='home'||v!==g||s.wall)changePage('home',v,pointer);
    break;
  case 'max':(document.fullscreenElement?document.exitFullscreen():document.documentElement.requestFullscreen()).catch(()=>notify('请按 F11 切换全屏'));break;
  case 'wall':s.wall=!s.wall;render();break;
  case 'news':if(s.tab!==Number(v))selectNewsTab(page.querySelector('.news'),Number(v),pointer);break;
  case 'pic':window.lacrMedia.step(Number(v),pointer);break;
  case 'nextPic':case 'prevPic':window.lacrMedia.advance(a==='nextPic'?1:-1,pointer);break;

  case 'toggleNews':{
    const card=page.querySelector('.news');
    const animate=card&&pointer&&!panel&&!document.hidden&&!motion.reduce.matches;
    clearTimeout(newsMotionTimer);
    card?.classList.toggle('foldMotion',!!animate);
    s.newsOn=!s.newsOn;
    if(card&&!panel){
      window.lacrDesktop?.remember(s);
      updateNews();
      window.lacrPublic?.update();
      if(!pointer)card.querySelector('[data-do="toggleNews"]')?.focus({preventScroll:true});
    }else refresh();
    if(animate)newsMotionTimer=setTimeout(()=>card.classList.remove('foldMotion'),330);
    break;
  }
  case 'video':window.lacrMedia.toggleVideo(g);refresh();break;
  case 'remember':s.lastGame=!s.lastGame;refresh();break;
  case 'mask':s.masked=!s.masked;refresh();break;
  case 'setup':flip(s.setup,v);refresh();break;
  case 'add':s.available=new Set(s.setup);s.fps.clear();s.update.clear();s.running.clear();s.pending.clear();changePage('home',[...s.available][0]);notify('已在预览中添加 '+s.available.size+' 款正式服游戏');break;
  case 'located':s.available.add(g);hide();render();notify('示例目录已关联');break;
  case 'associated':s.launcher=true;hide();render();notify('已模拟关联官方启动器');break;
  case 'handoff':hide();notify('已模拟打开《'+games[g].name+'》官方启动器');break;
  case 'play':launch();break;
  case 'plain':launch(true);break;
  case 'stopped':s.running.delete(g);hide();render();break;
  case 'tool':case 'launcher':case 'syncFail':s[a]=!s[a];refresh();break;
  case 'dx12':if(games[g].dx12){flip(s.dx12,g);refresh()}break;
  case 'fps':
    if(!games[g][a]||!s.tool)return;
    if(!s[a].has(g)&&!s.accepted){scenario=a;show('warning');return}
    flip(s[a],g);refresh();break;
  case 'accept':s.accepted=true;s[scenario].add(g);render();show('options');break;
  case 'real':s.raw=!s.raw;refresh();break;
  case 'pool':s.pool=+v;refresh();break;
  case 'history':s.history=v==='1';refresh();break;
  case 'uid':s.alt=v==='1';s.pool=0;hide();render();break;
  case 'importDone':s.imported.add(s.record);s.alt=true;s.pool=0;hide();render();notify('已模拟导入，记录未保存到本地');break;
  case 'sync':sync();break;
  case 'retry':s.syncFail=false;hide();sync();break;
  case 'sign':sign([v]);break;
  case 'signAll':sign(myRoles().map(r=>r.g));break;
  case 'signOut':s.logged=false;s.expired=false;s.fresh=false;hide();render();notify('已退出示例账号');break;
  case 'chooseRole':flip(s.chosen,v);refresh();break;
  case 'bindRoles':
    if(!s.chosen.size)return;
    s.linked=new Set(s.chosen);s.logged=true;s.expired=false;s.fresh=false;
    hide();render();notify('已选择 '+s.linked.size+' 个示例角色');break;
  case 'scene':
    hide();
    if(v==='guest'){s.logged=false;s.expired=false;changePage('home');show('account')}
    if(v==='empty'){if(isExtra(s.record))s.record='hk4e';s.alt=true;for(const k of s.updated)if(k.startsWith(s.record+'-true-'))s.updated.delete(k);s.imported.delete(s.record);s.pool=0;changePage('draw',s.record)}
    if(v==='expired'){s.logged=true;s.expired=true;changePage('daily')}
    if(v==='partial'){s.logged=true;s.expired=false;s.linked=new Set(roles.map(r=>r.g));s.fail=true;s.signed=new Set(['hkrpg']);s.issues.clear();changePage('sign');sign(['hk4e','nap'])}
    if(v==='missing'||v==='update'){
      s.running.delete(g);s.pending.delete(g);s.update.delete(g);
      if(v==='missing')s.available.delete(g);
      else {s.update.add(g);s.available.add(g);s.launcher=true}
      changePage('home',g)
    }
    break;
 }
}
// Reuse the loaded cover (including a fallback) for the calendar's colour fill.
document.addEventListener('load',({target})=>{
  if(!(target instanceof HTMLImageElement)||!target.matches('.eventName img')||!target.naturalHeight)return;
  const card=target.closest('.eventRow');
  if(!card)return;
  card.style.setProperty('--art-width','calc(var(--bar-h) * '+target.naturalWidth/target.naturalHeight+')');
  card.style.setProperty('--event-art','url('+JSON.stringify(target.currentSrc)+')');
},true);
document.addEventListener('error',({target})=>{
 if(!target?.matches?.('.spendAmount > img.spendCurrency'))return;
 const label=document.createElement('small');
 label.textContent=target.alt;
 target.parentNode.append(label);
 target.remove()
},true);
document.addEventListener('click',e=>{
 const b=e.target.closest('button[data-do]');
 if(!b){
   if(e.target.classList.contains('veil')&&panel!=='end'&&!navExporting()){
     if(panel==='locate'||panel==='zzzConsent')navEscapePanel(e.isTrusted);
     else hide()
   }
   return
 }
 const focus=b.matches(':focus-visible'),what=b.dataset.do;
 act(what,e.isTrusted,e.detail>0);
 if(focus&&!panel&&document.activeElement===document.body&&!document.contains(b))document.querySelector(`[data-do="${what}"]`)?.focus({preventScroll:true})
});
document.addEventListener('keydown',e=>{
 if(e.defaultPrevented)return;
 const editing=e.isComposing||e.target.isContentEditable||e.target.matches?.('input,textarea,select');
 const protectedView=panel||editing||page.querySelector('[data-do="busy"],.shotTools [data-do="shotAll"],.shotPage[aria-busy="true"]');
 if(e.key==='F1'||e.key==='F5'){
   if(protectedView||e.repeat){e.preventDefault();return}
   if(e.key==='F1'){e.preventDefault();act('demo',e.isTrusted)}
   else if(window.lacrGames){e.preventDefault();act('rescan',e.isTrusted)}
   return;
 }
 if(e.key==='Escape'){
   if(e.isComposing||e.repeat)return;
   if(navExporting()){e.preventDefault();return}
   if(panel){e.preventDefault();navEscapePanel(e.isTrusted)}
   else if(state.wall){state.wall=false;render()}
   else if(state.pane!=='home'){
     e.preventDefault();
     const restore=state.navHistory?.pop();
     // Use the ordinary page action to clear pending choices in the outgoing tool.
     act('page:'+(restore?.pane||'home'),e.isTrusted,false,restore);
   }
 }else if(e.key==='Tab'&&panel){
   const list=Array.from(layer.querySelectorAll('button:not(:disabled),a[href],.pullRows[tabindex="0"]'));
   if(e.shiftKey&&(document.activeElement===list[0]||document.activeElement===layer.querySelector('section'))){e.preventDefault();list.at(-1)?.focus()}
   else if(!e.shiftKey&&document.activeElement===list.at(-1)){e.preventDefault();list[0]?.focus()}
 }else if(!protectedView&&!e.repeat&&!e.ctrlKey&&!e.metaKey&&!e.altKey&&e.key>='1'&&e.key<='5'){
   const b=rail.querySelectorAll('[data-do^="pick:"]')[+e.key-1];if(b)act(b.dataset.do,e.isTrusted)
 }
});
document.addEventListener('fullscreenchange',header);
function fit(){
 const r=Math.min(1,innerWidth/1010,innerHeight/630);
 document.documentElement.style.setProperty('--scale',r);
 document.documentElement.style.setProperty('--stageW',(innerWidth/r)+'px');
 document.documentElement.style.setProperty('--stageH',(innerHeight/r)+'px')
}
window.addEventListener('resize',fit);fit();
const route=location.hash.substring(1).split('/');
if(ids.includes(route[1]))state.g=route[1];
if(['events','daily','draw','sign','screenshots'].includes(route[0]))changePage(route[0]);else render();
if(['prefs','first','demo','account','options','library'].includes(route[0]))show(route[0]);
if(route[0]==='draw'&&route[1]==='beyond')act('domain:beyond');
if(['partial','expired','guest','empty','update','missing'].includes(route[0]))act('scene:'+route[0]);
if(['login','scanned','roles','manage','qrExpired'].includes(route[0])){
 if(['login','scanned','qrExpired'].includes(route[0])){state.logged=false;render()}
 act(route[0])
}
if(route[0]==='merge'&&!isExtra(route[1])){changePage('draw',route[1]);state.format=route[1]==='hkrpg'?3:0;show('importPreview')}
if(route[0]==='path'){show('options');act('pathInfo')}
if(route[0]==='unverified')show('unverified');
if(['history','detail','math','real'].includes(route[0])){changePage('draw',route[1]);if(route[0]!=='detail')act(route[0]==='history'?'history:1':route[0])}
if(route[0]==='recordChooser'){changePage('draw');show('recordChooser')}
if(['import','export'].includes(route[0])&&!isExtra(route[1])){changePage('draw',route[1]);act(route[0])}

if(route[0]==='weapon'){changePage('draw',route[1]);act('pool:1')}
