'use strict';
function pair(a,al,b,bl,disabled=false){
 return `<div class="pair">${button(a,al,'secondary')+button(b,bl,'primary',disabled?'disabled':'')}</div>`
}
const title=(label,back='dismiss')=>`<div class="panelTop"><h2>${label}</h2>${glyph(back,'close','关闭')}</div>`;
const group=(name,rows)=>`<section class="group">${name?'<h3>'+name+'</h3>':''}<div class="card">${rows}</div></section>`;
const row=(act,label,value='',k='',desc='',attrs='')=>button(act,`${k?icon(k,21):''}<span class="rText">${label}${desc?'<small>'+desc+'</small>':''}</span><span class="rVal">${value}${icon('right',16)}</span>`,'row'+(desc?' detail':''),attrs);
function toggle(act,label,on,sub='',disable=false,symbol=''){
 return button(act,`${symbol?icon(symbol,21):''}<span class="rText">${label}${sub?'<small>'+sub+'</small>':''}</span><span class="switch"></span>`,'row switchRow'+(sub?' detail':''),`role="switch" aria-checked="${on}" ${disable?'disabled':''}`)
}
const dim=(label,desc,actions='',symbol='info')=>`<div class="modal"><div class="modalIcon">${icon(symbol,28)}</div><h2>${label}</h2><p>${desc}</p>${actions||button('dismiss','知道了','primary full')}</div>`;
function touchPermission(disabled=false){
 return toggle('injection','允许触屏组件注入 DLL',state.touchEnabled,
   state.touchEnabled?'关闭时清除全部触屏选择。帧率和联启单独设置。':'触屏组件有封号风险。开启后还需在每款游戏里单独选择。',disabled,'warning')
}
function touchOption(g,disabled=false){
 if(!games[g].touch)return '';
 if(!state.touchEnabled)return '<div class="row detail permissionLock"><span class="rText">移动端按钮<small>'+(g==='hyg'?'需先启用 DLL 注入':'需先允许触屏组件注入 DLL')+
   button('touchPrefs','查看风险并授权'+icon('right',14),'textBtn',disabled?'disabled':'')+'</small></span>'+
   button('touch','<span class="switch"></span>','switchRow','role="switch" aria-label="移动端按钮" aria-checked="false" disabled')+'</div>';
 const source=g==='hk4e'&&state.fps.has(g)?'由帧率组件同时请求移动端 UI。':'使用 TouchUILaunch 触屏组件。';
 const note=source+'存在封号风险。';
 const busy=disabled&&!state.touch.has(g)&&(state.running.has(g)||state.pending.has(g));
 return toggle('touch','移动端按钮',state.touch.has(g),busy?'退出游戏后可开启移动端按钮。':note,disabled)
}
let touchSourceGame='';
function touchReturnPanel(){return touchSourceGame===state.g?'options':'prefs'}
function touchConsent(){
 return `<div class="modal riskModal">
   <div class="riskHeading"><span class="modalIcon">${icon('warning',29)}</span><div><h2>允许触屏组件注入 DLL？</h2><strong>可能导致账号受限或封禁</strong></div></div>
   <div class="riskBody" id="riskBody">
    <p>仅限国服正式服，需单独选择原神、星穹铁道、绝区零或星布谷地。触屏使用 TouchUILaunch 0.6.3，原神同时开启 120 帧时由帧率组件提供移动端 UI。</p>
    <p>TouchUILaunch 没有 Windows 数字签名，会向游戏注入 DLL。第三方组件可能违反游戏协议，导致封号、崩溃或进度丢失。</p>
    <h3>免责声明</h3>
    <p>HOYO LACR+ 为非官方工具，不保证账号安全或版本兼容。请先核对游戏规则，自行决定是否使用并承担相关风险。</p>
   </div>
   ${button('riskRead','<span class="box">'+icon('check',16)+'</span>我已阅读免责声明并理解以上风险','riskRead','role="checkbox" aria-checked="false"')}
    ${pair(touchReturnPanel(),'取消','riskConfirm','确认启用',true)}
  </div>`
}
function touchAction(a,trusted){
 if(!['touchPrefs','injection','riskRead','riskConfirm','touch'].includes(a))return false;
 if(window.lacrDesktop&&!trusted&&!window.lacrDesktop.inspect)return true;
 const s=state,g=s.g;
 let request;
 if(a==='touchPrefs'){
   if(panel!=='options'||!games[g].touch||s.touchEnabled||layer.querySelector('[data-do=touchPrefs]')?.disabled!==false)return true;
   touchSourceGame=g;show('touchConsent');return true
 }else if(a==='injection'){
   if(panel!=='prefs'||layer.querySelector('[data-do=injection]')?.disabled!==false)return true;
   if(!s.touchEnabled){touchSourceGame='';show('touchConsent');return true}
   request='disable'
 }else if(a==='touch'){
   if(panel!=='options'||!games[g].touch||!s.touchEnabled||layer.querySelector('[data-do=touch]')?.disabled!==false)return true;
   request=g+(s.touch.has(g)?':off':':on')
 }else{
   if(panel!=='touchConsent'||s.touchEnabled)return true;
   const check=layer.querySelector('[data-do=riskRead]'),confirm=layer.querySelector('[data-do=riskConfirm]');
   if(!check||!confirm)return true;
   if(a==='riskRead'){
     const checked=check.ariaChecked!=='true';
     check.ariaChecked=String(checked);confirm.disabled=!checked;return true
   }
   if(check.ariaChecked!=='true'||confirm.disabled)return true;
   request='confirm'
 }
 if(window.lacrGames){window.lacrGames.touch(request);return true}
 if(a==='touch')flip(s.touch,g);
 else {s.touchEnabled=request==='confirm';s.touch.clear()}
 if(panel==='touchConsent')show(touchReturnPanel());
 refresh();return true
}
function options(){
 const s=state,g=s.g,G=games[g],can=G.fps||G.mobile||G.dx12;
 const location=s.available.has(g)?
   button('pathInfo',icon('folder',21)+'<span class="rText">游戏位置</span><span class="rVal">已关联'+icon(s.pathOpen?'up':'down',16)+'</span>','row',`aria-expanded="${!!s.pathOpen}"`)+
   (s.pathOpen?`<div class="pathDetail"><div>${folders[g]} / ${G.exe}</div><div><span>正式服 · 直接启动</span>${button('locate','修改位置','textBtn')}</div></div>`:''):
   row('locate','游戏位置','未定位','folder');
 const enhanced=can?group('启动增强',
   (G.dx12?toggle('dx12','使用 DX12 启动',s.dx12.has(g),'首次启动会编译着色器。若运行异常，可关闭并重启游戏。'):'')+
   (G.fps?toggle('fps','解锁至 120 帧',s.fps.has(g)&&s.tool,'关闭后使用游戏默认帧率。',!s.tool):'')+
   touchOption(g,!s.tool)+
   (G.mobile?toggle('mobile','移动端按钮',s.mobile.has(g)&&s.tool,'',!s.tool):'')):'';
 return title('启动设置')+`<div class="introRow">${gameImg(g)}<div><b>${G.name}</b><small>正式服${versions[g]?'　'+versions[g]:''}</small></div></div>`+
 enhanced+
 (can&&!s.tool&&!G.dx12?`<p class="warn">增强组件不可用。可按游戏默认设置启动。</p>`:'')+
 group('游戏管理',location+row('official','官方启动器','','out','更新和预下载在官方启动器中完成。'))+
 group('外观',toggle('video','视频壁纸',window.lacrMedia.videoEnabled(g),'仅在首页活动时播放，默认静音。',motion.reduce.matches))+
 (can?`<div class="panelFoot">${button('plain','本次使用默认设置启动','secondary full',s.running.has(g)||s.pending.has(g)?'disabled':'')}</div>`:'')
}
function library(first){
 const s=state;
 const choices=first&&detected.length?detected:[...recordGames,'hyg','bh3'];
 return title(first?'添加正式服游戏':'全部游戏')+
 (first?'':`<p class="sectionNote">仅显示正式服</p>`)+
 `<div class="card libraryList">${choices.map(g=>{
 const flag=s.setup.has(g);
 const found=s.available.has(g);
 return button(first?'setup:'+g:'go:'+g,gameImg(g)+`<span class="rText">${games[g].name}<small>${first&&detected.includes(g)?folders[g]:found?'已添加':'未定位'}</small></span>`+(first?`<span class="box">${flag?icon('check',16,2.6):''}</span>`:icon('right',17)),'row',first?`role="checkbox" aria-checked="${flag}"`:'')
 }).join('')}</div>`+(first?pair('dismiss','稍后再说','add','添加 '+s.setup.size+' 款游戏',!s.setup.size):'')
}
function prefs(){
 const s=state;
 return title('设置')+group('常规',toggle('remember','记住上次选择的游戏',s.lastGame)+toggle('toggleNews','显示游戏资讯',s.newsOn)+toggle('mask','隐藏部分 UID',s.masked))+
 group('游戏',row('library','全部游戏',s.available.size+' 款已添加','grid')+row('options','启动设置',games[s.g].short,'tune')+touchPermission()+row('launcherPath','官方启动器',s.launcher?'已关联':'未关联','out'))+
 group('账号与预览',row(connected()?'manage':'login','米哈游账号',s.expired?'登录已失效':s.logged?'已登录':'未登录','user')+row('demo','设计预览','','eye'))
}
function account(){
 const s=state;
 const entry=(p,label,value,ico)=>row('page:'+p,label,value,ico,'',s.pane===p?'aria-current="page"':'');
 const name=s.logged?'米哈游账号':'登录米哈游账号';
 const desc=s.expired?'登录已失效，点击重新扫码':s.logged?'已登录 · 预览':(window.lacrGames?'登录流程示例':'使用米游社 App 扫码');
 const progress=connected()&&myRoles().length?signedCount()===myRoles().length?'已全部签到':signedCount()+' / '+myRoles().length:'';
 return button(connected()?'manage':'login',avatar()+`<span class="rText"><b>${name}</b><small>${desc}</small></span>`+icon('right',18),'idBlock','title="米哈游账号"')+
 `<div class="rule"></div>`+
 entry('daily','今日动态','','clock')+entry('events','版本活动','','calendar')+
 entry('draw','抽卡记录','','star')+entry('screenshots','游戏截图','','photo')+entry('sign','米游社签到',progress,'signMark')+
 `<div class="rule"></div>`+row('prefs','设置','','settings')
}
function manageAccount(){
 const s=state;
 if(!connected())return title('米哈游账号')+row('login','登录米哈游账号',s.expired?'登录已失效':'未登录','user');
 return title('米哈游账号')+`<div class="idBlock">${avatar()}<div><b>米哈游账号</b><small>已登录 · 预览</small></div></div>`+
 group('角色与服务',row('roles','管理游戏角色',myRoles().length+' 个','game','用于今日动态和米游社签到。')+row('login','重新扫码','','reload'))+
 group('隐私',toggle('mask','隐藏部分 UID',s.masked))+`<div class="panelFoot">${button('logout','退出登录','secondary full')}</div>`
}
function scanPreview(step){
 const scanned=step==='scanned',expired=step==='qrExpired';
 const helper=scanned?'已扫码，请在手机上确认登录':expired?'二维码已过期，请刷新后再试':'使用米游社 App 扫码，在手机上确认登录';
 const box=scanned?icon('mobile',72,1.25):expired?icon('reload',57):icon('qr',108,1.25);
 return `<div class="modal qrModal">
 <h2>${state.expired?'重新登录米哈游账号':'登录米哈游账号'}</h2><p>${helper}</p>
 <div class="qrcode ${scanned?'scanned':''}">${box}<small>${scanned?'等待确认':expired?'已过期':'示意图 · 无法扫描'}</small></div>
 <div class="qrHint">仅演示登录流程，不会获取真实账号信息。</div>
 ${pair('dismiss','取消',scanned?'phoneOk':expired?'login':'scanned',scanned?'模拟手机确认':expired?'刷新二维码':'模拟扫码')}</div>`
}
function roleSelection(){
 const s=state;
 if(!roles.length)return title('选择游戏角色')+'<p class="sectionNote">离线预览中没有可选角色。</p>'+button('dismiss','返回','secondary full');
 return title('选择游戏角色')+`<p class="sectionNote">勾选要在今日动态和米游社签到中显示的正式服角色。此处的选择不会切换游戏内账号。</p>`+
 `<div class="card libraryList">${roles.map(({g,nick})=>{
 const flag=s.chosen.has(g);
 return button('chooseRole:'+g,gameImg(g)+`<span class="rText">${games[g].name}<small>${nick} · UID ${uid(g)}</small></span><span class="box">${flag?icon('check',16,2.6):''}</span>`,'row',`role="checkbox" aria-checked="${flag}"`)
 }).join('')}</div><div class="panelFoot">${button('bindRoles','确认选择（'+s.chosen.size+'）','primary full',!s.chosen.size?'disabled':'')}</div>`
}
function chooseGame(draw,choices=draw?logGames:recordGames){
 return title('选择游戏')+group('',choices.map(g=>{
 const on=draw?state.record===g:state.eventGame===g;
 const label=g==='beyond'?'千星奇域':games[g].name;
 const note=draw&&isExtra(g)?(window.lacrLedger?' · 本地':' · 示例'):'';
 return button((draw?'domain:':'events:')+g,gameImg(g==='beyond'?'hk4e':g)+`<span class="rText">${label}${note}</span>`+(on?icon('check',19):''),'row gameChoice'+(on?' on':''),`aria-pressed="${on}"`)
 }).join(''))
}
function review(){
 const s=state;
 return title('设计预览')+`<p class="sectionNote">离线交互稿。启动、登录、签到与导入导出均为模拟，游戏资讯可打开官方原文。</p>`+
 group('体验流程',row('first','首次启动','','game')+row('scene:missing','尚未定位游戏','','folder')+row('unverified','无法确认正式服','','info')+row('scene:update','需要更新','','out')+row('scene:empty','首次导入抽卡记录','','star')+row('scene:partial','部分角色签到失败','','calendar')+row('scene:guest','未登录米哈游账号','','user')+row('scene:expired','账号登录失效','','user')+row('qrExpired','扫码超时','','reload'))+
 group('模拟状态',toggle('tool','增强组件可用',s.tool)+toggle('launcher','官方启动器已关联',s.launcher)+toggle('syncFail','抽卡记录更新失败',s.syncFail))+
 `<div class="panelFoot">${button('reset',icon('reset',18)+'恢复初始预览','secondary full')}</div>`
}
function exchange(isExport){
 const s=state,g=s.record,fmt=formatsFor(g),selected=s.format||0;
 const all=isExport&&s.backupAll,hasData=!isExport||all||!s.alt||s.imported.has(g);
 const sw=fmt.map((v,i)=>button('format:'+i,v+icon('check',17),'row uidRow'+(i===selected?' on':''),`aria-pressed="${i===selected}" ${all&&i?'disabled':''}`)).join('');
 const formatNote=all?'完整备份使用 UIGF v4.2，不含星布谷地和崩坏3。':
 g==='beyond'?'千星奇域独立保存，完整交换需要 UIGF v4.2。':
 selected===0?'UIGF v4.2 可保存多款游戏和多个账号。':
 g==='hkrpg'&&selected>1?'旧版本无法保存的卡池会在导出前提示。':'只交换当前游戏与当前账号的兼容记录。';
 const scope=isExport?group('导出范围',toggle('range','备份全部兼容记录',all,all?'包含祈愿、颂愿、跃迁和调频的全部账号。':'关闭时仅导出当前 UID 的'+logName()+'记录。')):
 group('本地来源',row('importSource',sources[g],'','folder','使用导出副本，不改动原工具。'));
 return title(isExport?'导出记录':'导入记录')+
 `<p class="sectionNote">${all?'全部兼容记录':drawName()+' · '+(isExport?'UID '+currentUID():'正式服')}</p>`+
 scope+group(isExport?'文件格式':'选择示例文件格式',sw+(g==='beyond'?button('blocked','旧版格式 <small>无法保存颂愿记录</small>','row uidRow','disabled'):''))+
 `<p class="sectionNote">${formatNote} <a href="https://uigf.org/zh/standards/UIGF.html" target="_blank" rel="noopener noreferrer">格式说明 ↗</a></p>
 <div class="panelFoot">${button(isExport?'exportPreview':'importPreview',!hasData?'当前 UID 暂无记录':isExport?'预览导出':'检查示例文件','primary full',hasData?'':'disabled')}</div>`
}
function contents(type){
 if(type==='gifts'&&window.lacrGifts)return window.lacrGifts.panel();
 const desktop=window.lacrShots?.panelFor(type)??window.lacrGames?.panelFor(type);
 if(desktop!=null)return desktop;
 const s=state,g=s.g,G=games[g],f=formatsFor(s.record)[s.format||0];
 switch(type){
 case 'touchConsent':return touchConsent();
 case 'options':return options();
 case 'math':return mathPanel();
 case 'prefs':return prefs();
 case 'account':return account();
 case 'manage':return manageAccount();
 case 'roles':return roleSelection();
 case 'choosePool':return title('选择卡池')+group('',genres(s.record).map((label,i)=>tag('pool:'+i,label+icon('check',18),i===s.pool,'row uidRow')).join(''));
 case 'chooseScope':return title('活动类型')+group('',eventScopes.map((label,i)=>tag('eventScope:'+i,label+icon('check',18),i===(s.eventScope||0),'row uidRow')).join(''));
 case 'recordChooser':case 'eventChooser':return chooseGame(type==='recordChooser');
 case 'login':case 'scanned':case 'qrExpired':return scanPreview(type);
 case 'demo':return review();
 case 'library':return library(false);
 case 'event':return activityDetail();
 case 'first':return `<div class="firstArt">${img('brand.svg','','HOYO LACR+')}<h1>从游戏库开始</h1><p>${detected.length?'已识别 '+detected.length+' 款正式服游戏。':'请选择要预览的游戏。'}你可以随时在「全部游戏」里添加其他游戏。</p></div><div class="firstList">${library(true)}</div>`;
 case 'splash':return `<div class="splash">${img('brand.svg','','HOYO LACR+')}<small>个人使用的第三方启动器　·　与米哈游无关联</small>${glyph('dismiss','close','关闭启动页')}</div>`;
 case 'locate':return dim('定位'+G.name,`请选择正式服游戏目录。<span class="file">${folders[g]} &nbsp; / &nbsp; ${G.exe}</span>使用示例路径预览，不读取本机文件。`,pair('dismiss','取消','located','确认目录'),'folder');
 case 'unverified':return dim('无法确认正式服','未保存此位置。请在官方启动器中确认正式服安装位置，再重新选择。',pair('dismiss','取消','locate','重新选择'),'info');
 case 'official':return s.launcher?dim('打开官方启动器',`${G.name}　·　正式服<br>更新和预下载请在官方启动器内完成。`,pair('dismiss','取消','handoff','打开'),'out'):dim('未关联官方启动器','请先选择米哈游启动器。现有游戏可以照常启动。',pair('dismiss','取消','launcherPath','选择位置'),'folder');
 case 'launcherPath':return dim('关联官方启动器','使用已识别的正式服启动器。<span class="file">miHoYo Launcher / launcher.exe</span>',pair('dismiss','取消','associated','关联'),'folder');
 case 'running':return dim('游戏正在运行','此处模拟返回启动器后的状态，完成预览可将启动按钮复原。',pair('dismiss','返回','stopped','模拟退出游戏'),'game');
 case 'warning':return dim('启用第三方组件','第三方功能可能影响游戏兼容性和账号使用。此次仅预览开关效果，不会修改游戏。',pair('options','取消','accept','继续预览'),'info');
 case 'logout':return dim('退出米哈游账号','退出后可继续启动游戏和查看本地抽卡记录。',pair('dismiss','取消','signOut','退出登录'),'user');
 case 'uids':return title('选择 UID')+group('',tag('uid:0',uid(sideGame())+icon('check',18),!s.alt,'row uidRow')+tag('uid:1',altUID()+icon('check',18),s.alt,'row uidRow'));
 case 'import':case 'export':return exchange(type==='export');
 case 'importPreview':{
   const sum=sample().alt.reduce((n,row)=>n+(typeof row==='number'?row:row[1]),0);
   const dupe=s.imported.has(s.record),existing=dupe?sum+(s.updated.has(s.record+'-true-0')?4:0):0;
   const line=(name,n)=>`<div><span>${name}</span><b>${n} 条</b></div>`;
   return `<div class="modal merge">
    <h2>${dupe?'没有新增记录':'确认合并记录'}</h2>
    <p>${drawName()} · UID ${altUID()}<br>${genres(s.record)[0]} · ${f}</p>
    <div class="mergeList">${line('已有记录',existing)+line('文件记录',sum+1)+line('新增',dupe?0:sum)+line('跳过重复',dupe?sum+1:1)+line('合并后',dupe?existing:sum)}</div>
    <p>${dupe?'这份文件里的记录都已存在。':'保留本地记录，只添加尚未收录的抽卡。'}</p>
    ${dupe?button('dismiss','知道了','primary full'):pair('returnImport','上一步','importDone','确认合并')}</div>`}
 case 'exportPreview':return s.backupAll?dim('确认备份','包含所有本地账号的祈愿、颂愿、跃迁和调频记录。<span class="file">UIGF v4.2　·　JSON</span>导出的文件将包含完整游戏 UID。',pair('dismiss','取消','exportDone','确认备份'),'out'):dim('确认导出',`${drawName()}　·　UID ${currentUID()}<span class="file">${f}　·　JSON</span>${s.record==='hk4e'?'仅含原神祈愿，不含千星奇域颂愿。':'仅含此账号的'+logName()+'记录。'}`,pair('dismiss','取消','exportDone','确认导出'),'out');
 case 'syncError':return dim('更新失败','请在游戏内打开对应的正式服记录页，等列表加载后重试。此前的记录已经保留。',pair('dismiss','返回','retry','重试'),'reload');
 case 'min':return dim('已模拟最小化','游戏保持当前状态。',button('dismiss','还原窗口','primary full'),'min');
 case 'closeApp':return dim('结束预览','关闭预览后，可重新打开启动器设计稿。',pair('dismiss','取消','end','结束预览'),'game');
 case 'end':return `<div class="splash">${img('brand.svg','','HOYO LACR+')}${button('reopen','重新打开启动器','primary')}</div>`;
 }
}

let launchControl=null;
layer.addEventListener('focusin',({target})=>{
 launchControl=(panel==='options'||panel==='prefs')&&target.dataset.do?target:null
});
function panelFocusSelector(active=document.activeElement){
 const action=active?.dataset?.do;
 if(!action)return '';
 return (active.classList.contains('startOpts')?'.startOpts':'')+'[data-do="'+CSS.escape(action)+'"]'
}
function show(type){
 const before=panel;
 if(!panel)previous=panelFocusSelector();
 if(before==='options'&&type==='betterGiConsent'&&document.activeElement?.dataset?.do==='betterGiPick'){
   navOrigins.set(type,{parent:before,action:'betterGiPick',top:layer.querySelector('.drawerScroll').scrollTop})
 }
 panel=type;
 const shape=type==='demo'&&window.lacrDesktop?'dialog':['options','backgrounds','prefs','library','demo','import','export','manage','roles','forums','math','allPulls','licenses','gifts'].includes(type)?'drawer':type==='account'?'popover':['uids','choosePool','recordChooser','eventChooser','shotChooser','chooseScope'].includes(type)?'chooser':type==='first'?'first':type==='splash'||type==='end'?'splashShell':'dialog';
 layer.innerHTML=`<div class="veil ${shape}Veil"><section class="${shape}" role="${type==='touchConsent'?'alertdialog':'dialog'}" ${type==='touchConsent'?'aria-describedby="riskBody"':''} aria-modal="true" aria-label="${({options:'启动设置',backgrounds:'背景选择',betterGiConsent:'联启 BetterGI',warning:'启用 120 帧',touchConsent:'触屏组件注入 DLL 的风险和免责声明',prefs:'设置',account:'米哈游账号与工具',manage:'米哈游账号',math:'统计说明',login:'扫码登录',scanned:'手机确认',roles:'选择游戏角色',forums:'选择社区版块',choosePool:'选择卡池',recordChooser:'选择游戏',eventChooser:'选择游戏',shotChooser:'选择游戏',shotPreview:'截图预览',chooseScope:'活动类型',demo:window.lacrDesktop?'关于启动器':'设计预览',library:'全部游戏',first:'首次启动',splash:'启动页',uids:'选择 UID',import:'导入记录',importPreview:'确认记录',historyUpdate:'更新记录',historyProblem:'更新提示',export:'导出记录',allPulls:'逐抽记录',gifts:'国服兑换码',licenses:'开源许可'})[type]||'提示'}">${contents(type)}</section></div>`;
 const el=layer.querySelector('section');
 if(shape==='drawer'){
   const head=el.querySelector(':scope>.panelTop'),foot=el.querySelector(':scope>.panelFoot');
   const body=document.createElement('div');body.className='drawerScroll';
   for(const item of [...el.children])if(item!==head&&item!==foot)body.appendChild(item);
   head.after(body)
 }
 if(type==='prefs'||type==='account')window.lacrUpdate?.mount(type,el,before);
 $('.window').inert=true;el.tabIndex=-1;el.focus({preventScroll:true});motion.panelIn(el,before);window.lacrMedia?.sync();window.mys?.onPage();
 if(before==='touchConsent'&&type===touchReturnPanel()){
   const control=type==='prefs'?'injection':state.touchEnabled?'touch':'touchPrefs';
   el.querySelector('[data-do='+control+']:enabled')?.focus()
 }else if(type==='options'&&before&&before!==type){
   const origin=navOrigins.get(before);
   if(origin?.parent===type){
     el.querySelector('.drawerScroll').scrollTop=origin.top;
     el.querySelector('[data-do="'+CSS.escape(origin.action)+'"]:enabled')?.focus()
   }
 }
 if(type==='allPulls')window.lacrLedger?.mounted?.();
}
function hide(){
 if(!panel)return;
 if(window.lacrLedger?.closePanel()===false)return;
 if(panel==='backgrounds')window.lacrPublic?.leaveGallery();
 if(panel==='gifts')window.lacrGifts?.close();
 if(panel==='login')window.mys?.cancelScan();
 motion.panelOut();panel='';layer.innerHTML='';window.lacrMedia?.sync();window.mys?.onPage();$('.window').inert=false;
 launchControl=null;
 if(previous)document.querySelector(previous)?.focus({preventScroll:true}); previous=null;
}
function refresh(panelOnly=false){
 const prior=motion.beforeRefresh(),keep=panel,scroll=layer.querySelector('.drawerScroll,section:not(.drawer)')?.scrollTop;
 const suspended=launchControl?.disabled&&launchControl.isConnected,focus=panelFocusSelector(suspended?launchControl:document.activeElement);
 if(panelOnly!==true||!keep)render();
 if(keep){show(keep);layer.querySelector('.drawerScroll,section:not(.drawer)').scrollTop=scroll||0;layer.firstChild.classList.add('steady')}
 motion.afterRefresh(prior);
 if(focus){
   const target=(keep?layer:document).querySelector(focus);
   if(target?.disabled&&(keep==='options'||keep==='prefs'))launchControl=target;
   else target?.focus({preventScroll:!suspended})
 }
}
function launch(plain=false){
 const s=state,g=s.g;if(!s.available.has(g))return show('locate');
 if(s.running.has(g))return show('running');
 if(s.pending.has(g))return;
 if(s.update.has(g))return show('official');
 hide();s.pending.add(g);render();
 delay(()=>{if(!s.pending.delete(g))return;s.running.add(g);refresh();notify('已模拟启动'+games[g].name+(plain?' · 使用默认设置':''))},900)
}
function sign(targets){
 const s=state;if(!connected())return show('login');
 if(s.signing.size)return;
 targets=targets.filter(g=>s.linked.has(g)&&!s.signed.has(g));
 targets.forEach(g=>{s.signing.add(g);s.issues.delete(g)});render();
 targets.forEach((g,i)=>delay(()=>{
   const fail=s.fail&&g==='nap';
   s.signing.delete(g);
   if(fail){s.issues.add(g);s.fail=false}else s.signed.add(g);
   refresh();
   if(!s.signing.size)notify(myRoles().some(r=>s.issues.has(r.g))?'部分角色签到失败，可单独重试':'签到预览完成')
 },520+i*470))
}
function reset(){
 timers.forEach(clearTimeout);timers=[];busy=false;hide();state=initial();render();$('#toast').classList.remove('show')
}
function sync(){
 const s=state;if(busy)return;
 const g=s.record,k=key(),name=drawName();
 busy=true;const btn=$('[data-do="sync"]');btn.disabled=true;btn.classList.add('spin');btn.innerHTML=icon('reload',17)+'更新中';
 delay(()=>{
  busy=false;
  if(s.syncFail){
   refresh();
   if(!panel&&s.pane==='draw'&&k===key())show('syncError');else notify('抽卡记录更新失败，已保留上次结果');
   return
  }
  if(s.alt)s.imported.add(g);
  const seen=s.updated.has(k);s.updated.add(k);refresh();notify(seen?'未发现新记录':name+' · 模拟新增 4 抽，未出高稀有度物品')
 },650)
}
