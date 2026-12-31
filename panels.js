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
const railTargets=[30,60,120];
const validFpsTarget=(g,value)=>g==='hkrpg'?railTargets.includes(value):Number.isInteger(value)&&value>=30&&value<=240;
const fpsTarget=g=>state.fpsTarget?.[g]??120;
const fpsWarning='超过 120 帧时，游戏在部分场景下可能强制退出。';
const fpsPosition=(g,value)=>g==='hkrpg'?railTargets.indexOf(value)/2:(value-30)/210;
function fpsOptions(g,on,info,disabled){
 const value=fpsTarget(g),control=toggle('fps','最大帧率'+(on?'':' · '+value+' 帧'),on,info,disabled);
 if(!on)return control;
 const rail=g==='hkrpg',locked=disabled||state.running.has(g)?'disabled':'';
 const attrs='step="1" aria-label="最大帧率（帧/秒）" '+locked;
 const limits='min="30" max="'+(rail?120:240)+'" value="'+value+'" ';
 const range=rail?'min="0" max="2" value="'+railTargets.indexOf(value)+'" ':limits;
 const quick=g==='hk4e'?button('fps120','120','fpsStop','aria-label="设为 120 帧" '+locked):rail?'<span>60</span>':'';
 return control+'<div class="fpsControl" data-game="'+g+'">'+
   '<div class="fpsScale"><input type="range" data-do="fpsRange" style="--position:'+fpsPosition(g,value)+'" aria-valuetext="'+value+' 帧" '+range+attrs+'>'+
   '<div class="fpsMarks"><span>30</span>'+quick+'<span>'+(rail?120:240)+'</span></div></div>'+
   '<label class="fpsField"><input type="number" inputmode="numeric" data-do="fpsNumber" '+limits+attrs+'>帧</label>'+
   (g==='hk4e'?'<p class="fpsWarning" aria-live="polite" '+(value>120?'':'hidden')+'>'+icon('warning',17)+fpsWarning+'</p>':'')+'</div>'
}
function syncFps(control,value){
 const range=control.querySelector('[data-do=fpsRange]');
 const g=control.dataset.game,index=g==='hkrpg'?railTargets.indexOf(value):value;
 if(range.valueAsNumber!==index)range.value=index;
 range.style.setProperty('--position',fpsPosition(g,value));
 range.setAttribute('aria-valuetext',value+' 帧');
 const warning=control.querySelector('.fpsWarning');
 if(warning)warning.hidden=value<=120;
}
function editFps(e){
 const action=e.target.dataset?.do;
 if(action!=='fpsRange'&&action!=='fpsNumber'&&action!=='fps120')return;
 if(e.target.dataset.replacing||e.type==='focusout'&&action!=='fpsNumber'||e.type==='click'&&action!=='fps120')return;
 const control=e.target.closest('.fpsControl'),g=state.g;
 if(!control||control.dataset.game!==g||panel!=='options'||e.target.disabled||!state.fps.has(g)||
    state.running.has(g)||state.pending.has(g)||window.lacrDesktop&&!e.isTrusted&&!window.lacrDesktop.inspect)return;
 const field=control.querySelector('[data-do=fpsNumber]'),previous=fpsTarget(g);
 const cancel=e.type==='keydown'&&e.key==='Escape';
 if(e.type==='keydown'){
   if(action!=='fpsNumber'||e.isComposing||e.key!=='Enter'&&!cancel)return;
   if(cancel&&field.value===String(previous))return;
   e.preventDefault()
 }
 const next=action==='fps120'?120:action==='fpsRange'&&g==='hkrpg'?railTargets[e.target.valueAsNumber]:e.target.valueAsNumber;
 const valid=validFpsTarget(g,next)&&(action!=='fpsNumber'||/^[0-9]+$/.test(field.value));
 const value=valid&&!cancel?next:previous;
 if(action!=='fpsNumber'||e.type!=='input')field.value=value;
 syncFps(control,value);
 if(e.type==='input'||cancel)return;
 if(!valid){notify(g==='hkrpg'?'请选择 30、60 或 120 帧':'请输入 30 到 240 之间的整数');return}
 if(previous===value)return;
 if(window.lacrGames)window.lacrGames.setFpsTarget(g,value);
 else {(state.fpsTarget??={})[g]=value;render()}
}
for(const type of ['input','change','keydown','click','focusout'])layer.addEventListener(type,editFps);
const dim=(label,desc,actions='',symbol='info')=>`<div class="modal"><div class="modalIcon">${icon(symbol,28)}</div><h2>${label}</h2><p>${desc}</p>${actions||button('dismiss','知道了','primary full')}</div>`;
function touchPermission(disabled=false){
 return toggle('injection','允许触屏组件注入 DLL',state.touchEnabled,
   state.touchEnabled?'关闭后清除各游戏的触屏设置，保留帧率和联启设置。':'有封号风险。授权后还需为每款游戏单独开启。',disabled,'warning')
}
function touchOption(g,disabled=false){
 if(!games[g].touch)return '';
 if(!state.touchEnabled)return '<div class="row detail permissionLock"><span class="rText">移动端按钮<small>'+(g==='hyg'?'需先启用 DLL 注入':'需先允许注入 DLL')+
   button('touchPrefs','查看风险并授权'+icon('right',14),'textBtn',disabled?'disabled':'')+'</small></span>'+
   button('touch','<span class="switch"></span>','switchRow','role="switch" aria-label="移动端按钮" aria-checked="false" disabled')+'</div>';
 const source=g==='hk4e'&&state.fps.has(g)?'由帧率组件提供，':'使用 TouchUILaunch，';
 const note=g==='hyg'?'使用触屏组件（TouchUILaunch）有封号风险，也可能导致掉线或视角晃动。':source+'有封号风险。';
 const busy=disabled&&!state.touch.has(g)&&(state.running.has(g)||state.pending.has(g));
 return toggle('touch','移动端按钮',state.touch.has(g),busy?'退出游戏后可开启。':note,disabled)
}
let touchSourceGame='';
function touchReturnPanel(){return touchSourceGame===state.g?'options':'prefs'}
function touchConsent(){
 return `<div class="modal riskModal">
   <div class="riskHeading"><span class="modalIcon">${icon('warning',29)}</span><div><h2>允许触屏组件注入 DLL？</h2><strong>可能导致账号受限或封禁</strong></div></div>
   <div class="riskBody" id="riskBody">
    <p>TouchUILaunch 0.7.1 没有 Windows 数字签名。向游戏注入 DLL 可能违反游戏协议，也可能导致游戏崩溃或进度丢失。</p>
    <p>仅限原神、星穹铁道、绝区零和星布谷地国服正式服。授权后需在各游戏的「启动设置」中开启「移动端按钮」。若同时开启帧率调整，原神的触屏功能将由帧率组件提供。</p>
    <h3>免责声明</h3>
    <p>HOYO LACR+ 是非官方工具，无法保证账号安全或版本兼容。请先核对游戏规则，自行决定是否使用并承担风险。</p>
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
   (G.dx12?toggle('dx12','使用 DX12 启动',s.dx12.has(g),'首次启动会编译着色器。如果游戏出现异常，请关闭此项并重启游戏。'):'')+
   (G.fps?fpsOptions(g,s.fps.has(g)&&s.tool,'',!s.tool||s.pending.has(g)):'')+
   touchOption(g,!s.tool)+
   (G.mobile?toggle('mobile','移动端按钮',s.mobile.has(g)&&s.tool,'',!s.tool):'')):'';
 return title('启动设置')+`<div class="introRow">${gameImg(g)}<div><b>${G.name}</b><small>正式服${versions[g]?'　'+versions[g]:''}</small></div></div>`+
 enhanced+
 (can&&!s.tool&&!G.dx12?`<p class="warn">增强组件不可用，仍可按默认设置启动。</p>`:'')+
 group('游戏管理',location+row('official','官方启动器','更新与预下载','out'))+
 group('外观',toggle('video','视频壁纸',window.lacrMedia.videoEnabled(g),'',motion.reduce.matches))+
 (can?`<div class="panelFoot">${button('plain','本次按默认设置启动','secondary full',s.running.has(g)||s.pending.has(g)?'disabled':'')}</div>`:'')
}
function library(first){
 const s=state;
 const choices=first&&detected.length?detected:[...recordGames,'hyg','bh3'];
 return title(first?'添加正式服游戏':'全部游戏')+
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
 const desc=s.expired?'登录已失效，请重新扫码':s.logged?'已登录 · 预览':(window.lacrGames?'登录流程示例':'使用米游社 App 扫码');
 const progress=connected()&&myRoles().length?signedCount()===myRoles().length?'已全部签到':signedCount()+' / '+myRoles().length:'';
 return button(connected()?'manage':'login',avatar()+`<span class="rText"><b>${name}</b><small>${desc}</small></span>`+icon('right',18),'idBlock','title="米哈游账号"')+
 `<div class="rule"></div>`+
 entry('events','动态活动','','calendar')+
 entry('draw','抽卡记录','','star')+entry('screenshots','游戏截图','','photo')+entry('sign','米游社签到',progress,'signMark')+
 `<div class="rule"></div>`+row('prefs','设置','','settings')
}
function manageAccount(){
 const s=state;
 if(!connected())return title('米哈游账号')+row('login','登录米哈游账号',s.expired?'登录已失效':'未登录','user');
 return title('米哈游账号')+`<div class="idBlock">${avatar()}<div><b>米哈游账号</b><small>已登录 · 预览</small></div></div>`+
 group('角色与服务',row('roles','管理游戏角色',myRoles().length+' 个','game','用于动态活动和米游社签到。')+row('login','重新扫码','','reload'))+
 group('隐私',toggle('mask','隐藏部分 UID',s.masked))+`<div class="panelFoot">${button('logout','退出登录','secondary full')}</div>`
}
function scanPreview(step){
 const scanned=step==='scanned',expired=step==='qrExpired';
 const helper=scanned?'请在手机上确认登录':expired?'请刷新二维码后重新扫码':'使用米游社 App 扫码并确认登录';
 const box=scanned?icon('mobile',72,1.25):expired?icon('reload',57):icon('qr',108,1.25);
 return `<div class="modal qrModal">
 <h2>${state.expired?'重新登录米哈游账号':'登录米哈游账号'}</h2><p>${helper}</p>
 <div class="qrcode ${scanned?'scanned':''}">${box}<small>${scanned?'等待确认':expired?'已过期':'示意图 · 无法扫描'}</small></div>
 <div class="qrHint">模拟登录，不读取账号信息。</div>
 ${pair('dismiss','取消',scanned?'phoneOk':expired?'login':'scanned',scanned?'模拟手机确认':expired?'刷新二维码':'模拟扫码')}</div>`
}
function roleSelection(){
 const s=state;
 if(!roles.length)return title('选择游戏角色')+'<p class="sectionNote">暂无可选角色。</p>'+button('dismiss','返回','secondary full');
 return title('选择游戏角色')+`<p class="sectionNote">所选正式服角色将用于动态活动和米游社签到，不会切换游戏账号。</p>`+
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
 return title('设计预览')+`<p class="sectionNote">启动游戏、登录、签到和导入导出均为模拟操作。点击资讯链接可查看官方原文。</p>`+
 group('体验流程',row('first','首次启动','','game')+row('scene:missing','尚未定位游戏','','folder')+row('unverified','无法确认正式服','','info')+row('scene:update','需要更新','','out')+row('scene:empty','首次导入抽卡记录','','star')+row('scene:partial','部分角色签到失败','','calendar')+row('scene:guest','未登录米哈游账号','','user')+row('scene:expired','账号登录失效','','user')+row('qrExpired','扫码超时','','reload'))+
 group('模拟状态',toggle('tool','增强组件可用',s.tool)+toggle('launcher','官方启动器已关联',s.launcher)+toggle('syncFail','抽卡记录更新失败',s.syncFail))+
 `<div class="panelFoot">${button('reset',icon('reset',18)+'恢复初始预览','secondary full')}</div>`
}
function exchange(isExport){
 const s=state,g=s.record,fmt=formatsFor(g),selected=s.format||0;
 const all=isExport&&s.backupAll,hasData=!isExport||all||!s.alt||s.imported.has(g);
 const sw=fmt.map((v,i)=>button('format:'+i,v+icon('check',17),'row uidRow'+(i===selected?' on':''),`aria-pressed="${i===selected}" ${all&&i?'disabled':''}`)).join('');
 const formatNote=all?'UIGF v4.2 不含星布谷地和崩坏3的记录。':
 g==='beyond'?'千星奇域记录单独保存，请使用 UIGF v4.2。':
 selected===0?'UIGF v4.2 支持多款游戏和多个账号。':
 g==='hkrpg'&&selected>1?'旧版格式不支持部分卡池。':'仅支持当前游戏和账号的记录。';
 const scope=isExport?group('导出范围',toggle('range','备份所有账号的记录',all,all?'仅包含祈愿、颂愿、跃迁和调频记录。':'仅导出当前 UID 的'+logName()+'记录。')):
 group('导入来源',row('importSource',sources[g],'','folder','仅读取文件副本，不会修改原文件。'));
 return title(isExport?'导出记录':'导入记录')+
 `<p class="sectionNote">${all?'UIGF v4.2 支持的所有记录':drawName()+' · '+(isExport?'UID '+currentUID():'正式服')}</p>`+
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

 case 'recordChooser':case 'eventChooser':return chooseGame(type==='recordChooser');
 case 'login':case 'scanned':case 'qrExpired':return scanPreview(type);
 case 'demo':return review();
 case 'library':return library(false);
 case 'first':return `<div class="firstArt">${img('brand.svg','','HOYO LACR+')}<h1>从游戏库开始</h1><p>${detected.length?'已识别 '+detected.length+' 款正式服游戏。':'请选择要预览的游戏。'}稍后可在「全部游戏」中添加。</p></div><div class="firstList">${library(true)}</div>`;

 case 'locate':return dim('定位'+G.name,`请选择正式服游戏目录。<span class="file">${folders[g]} &nbsp; / &nbsp; ${G.exe}</span>示例路径，不读取本机文件。`,pair('dismiss','取消','located','确认目录'),'folder');
 case 'unverified':return dim('无法确认正式服','未保存游戏位置。请在官方启动器中核对安装目录后重新选择。',pair('dismiss','取消','locate','重新选择'),'info');
 case 'official':return s.launcher?dim('打开官方启动器',`在官方启动器中更新或预下载${G.name}正式服。`,pair('dismiss','取消','handoff','打开'),'out'):dim('未关联官方启动器','请选择米哈游启动器。已安装的游戏仍可直接启动。',pair('dismiss','取消','launcherPath','选择位置'),'folder');
 case 'launcherPath':return dim('关联官方启动器','已找到米哈游启动器。<span class="file">miHoYo Launcher / launcher.exe</span>',pair('dismiss','取消','associated','关联'),'folder');
 case 'running':return dim('游戏正在运行','模拟退出后可再次启动。',pair('dismiss','返回','stopped','模拟退出游戏'),'game');
 case 'warning':return dim('启用第三方组件','第三方组件可能影响游戏兼容性和账号安全。预览不会修改游戏。',pair('options','取消','accept','继续预览'),'info');
 case 'logout':return dim('退出米哈游账号','退出后仍可启动游戏、查看本地抽卡记录。',pair('dismiss','取消','signOut','退出登录'),'user');
 case 'uids':return title('选择 UID')+group('',tag('uid:0',uid(sideGame())+icon('check',18),!s.alt,'row uidRow')+tag('uid:1',altUID()+icon('check',18),s.alt,'row uidRow'));
 case 'import':case 'export':return exchange(type==='export');
 case 'importPreview':{
   const sum=sample().alt.reduce((n,row)=>n+(typeof row==='number'?row:row[1]),0);
   const dupe=s.imported.has(s.record),existing=dupe?sum+(s.updated.has(s.record+'-true-0')?4:0):0;
   const line=(name,n)=>`<div><span>${name}</span><b>${n} 条</b></div>`;
   return `<div class="modal merge">
    <h2>${dupe?'没有新增记录':'确认合并记录'}</h2>
    <p>${drawName()} · UID ${altUID()}<br>${genres(s.record)[0]} · ${f}</p>
    <div class="mergeList">${line('已有记录',existing)+line('文件中的记录',sum+1)+line('新增',dupe?0:sum)+line('跳过重复记录',dupe?sum+1:1)+line('合并后',dupe?existing:sum)}</div>
    ${dupe?'':'<p>保留本地记录，只导入新记录。</p>'}
    ${dupe?button('dismiss','知道了','primary full'):pair('returnImport','上一步','importDone','确认合并')}</div>`}
 case 'exportPreview':return s.backupAll?dim('确认备份','包含所有本地账号的祈愿、颂愿、跃迁和调频记录。<span class="file">UIGF v4.2　·　JSON</span>导出的文件包含完整 UID。',pair('dismiss','取消','exportDone','确认备份'),'out'):dim('确认导出',`${drawName()}　·　UID ${currentUID()}<span class="file">${f}　·　JSON</span>${s.record==='hk4e'?'仅含原神祈愿，不含千星奇域颂愿。':'仅含此账号的'+logName()+'记录。'}导出的文件包含完整 UID。`,pair('dismiss','取消','exportDone','确认导出'),'out');
 case 'syncError':return dim('更新失败','已保留本地记录。请在正式服游戏内打开抽卡记录，等列表加载完成后重试。',pair('dismiss','返回','retry','重试'),'reload');
 case 'min':return dim('已模拟最小化','游戏状态不变。',button('dismiss','还原窗口','primary full'),'min');
 case 'closeApp':return dim('结束预览','稍后可重新打开预览。',pair('dismiss','取消','end','结束预览'),'game');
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
 if(before&&before!==type&&navOrigins.get(before)?.parent===type)motion.panelOut(type);
 panel=type;
 const shape=type==='demo'&&window.lacrDesktop?'dialog':['options','backgrounds','prefs','library','demo','import','export','manage','roles','forums','math','allPulls','licenses','gifts'].includes(type)?'drawer':type==='account'?'popover':['uids','recordChooser','eventChooser','shotChooser','chooseScope'].includes(type)?'chooser':type==='first'?'first':type==='end'?'splashShell':'dialog';
 layer.innerHTML=`<div class="veil ${shape}Veil"><section class="${shape}" role="${type==='touchConsent'?'alertdialog':'dialog'}" ${type==='touchConsent'?'aria-describedby="riskBody"':''} aria-modal="true" aria-label="${({options:'启动设置',backgrounds:'背景选择',betterGiConsent:'联启 BetterGI',warning:'启用 '+fpsTarget(state.g)+' 帧',touchConsent:'触屏组件注入 DLL 的风险和免责声明',prefs:'设置',account:'米哈游账号与工具',manage:'米哈游账号',math:'统计说明',login:'扫码登录',scanned:'手机确认',roles:'选择游戏角色',forums:'选择社区版块',recordChooser:'选择游戏',eventChooser:'选择游戏',shotChooser:'选择游戏',shotPreview:'截图预览',chooseScope:'活动类型',demo:window.lacrDesktop?'关于启动器':'设计预览',library:'全部游戏',first:'首次启动',uids:'选择 UID',import:'导入记录',importPreview:'确认记录',historyUpdate:'更新记录',historyProblem:'更新提示',export:'导出记录',allPulls:'逐抽记录',gifts:'国服兑换码',licenses:'开源许可'})[type]||'提示'}">${contents(type)}</section></div>`;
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
 // Delayed discovery replies can repaint this drawer between two keystrokes.
 const draft=keep==='options'&&document.activeElement?.dataset?.do==='fpsNumber'?document.activeElement:null;
 if(draft)draft.dataset.replacing='true';
 if(panelOnly!==true||!keep)render();
 if(keep){show(keep);layer.querySelector('.drawerScroll,section:not(.drawer)').scrollTop=scroll||0;layer.firstChild.classList.add('steady')}
 motion.afterRefresh(prior);
 if(focus){
   const target=(keep?layer:document).querySelector(focus);
   if(draft&&target&&!target.disabled&&draft.closest('.fpsControl')?.dataset.game===state.g){
     target.value=draft.value;
     if(validFpsTarget(state.g,target.valueAsNumber))syncFps(target.closest('.fpsControl'),target.valueAsNumber);
   }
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
   if(!s.signing.size)notify(myRoles().some(r=>s.issues.has(r.g))?'部分角色签到失败，可逐个重试':'签到预览完成')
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
