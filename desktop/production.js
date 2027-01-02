'use strict';
(() => {
  if (!window.lacrDesktop || location.origin !== 'https://lacr.invalid') return;
  const host = window.chrome.webview;
  const meta=document.querySelector('meta[name="lacr-build"]');
  const version=esc(meta?.content||'开发版');
  const stamp=version.startsWith('Beta.')?'':[meta?.dataset.hash,meta?.dataset.time].filter(Boolean).map(esc).join('　');
  const order = ['hk4e','hkrpg','nap','hyg','bh3'];
  const store = new Map();
  let official = {status:'missing'};
  let task = 'library', initialized = false;
  const entry = (key=state.g) => store.get(key) || {status:initialized?'missing':'checking'};
  const active = info => ['ready','update'].includes(info.status);
  const channelNames = {cn:'国服',bili:'B 服',os:'国际服'};
  const channelOf = g => entry(g).channel ?? 'cn';
  const isChina = g => channelOf(g)==='cn';
  const channelLabel = g => Object.hasOwn(channelNames,channelOf(g))?channelNames[channelOf(g)]:'未知区服';
  const choices = g => {
    const item=entry(g);
    if(item.status!=='ready'||!Array.isArray(item.channels)||!item.channels.includes(channelOf(g)))return [];
    return Object.keys(channelNames).filter(id=>item.channels.includes(id));
  };
  const hasChina=g=>isChina(g)?active(entry(g)):choices(g).includes('cn');
  const missingChina=g=>!isChina(g)&&entry(g).status==='ready'&&!hasChina(g);
  let channelFailure=null;
  const rechecking = () => task==='library'||task==='rescan';
  const officialReady = () => official.status==='ready';
  const officialPanel = () => panel==='launcherPath'||panel==='official';
  const statusText = (info,key) => {
    if(state.pending.has(key))return '正在启动';
    if(state.running.has(key))return '运行中';
    return ({checking:'识别中',ready:'已安装',update:'待更新',rejected:'待确认',missing:'未识别'})[info.status];
  };
  const refreshControl = (label,cls='preview') => button('rescan',icon('reload',16)+(rechecking()?'正在识别':label),
    cls+(rechecking()?' spin':''),`title="重新识别正式服游戏 · F5" ${task?'disabled':''}`);
  state.logged=false;state.signed.clear();state.linked.clear();
  state.available.clear();
  state.fps.clear();
  state.fpsTarget={};
  state.tool=false;
  state.launcher=false;

  const optKey='lacr.launch.options.v1';
  const fields=['fps','dx12'];
  let fpsMobile=false;
  const sizes=['1280x720','1600x900','1920x1080','2560x1440','3840x2160'];
  const windows={default:'跟随游戏',window:'窗口',borderless:'无边框',fullscreen:'全屏'};
  const hdrModes={auto:'跟随游戏',on:'开启',off:'关闭'};
  const validWidth=n=>Number.isInteger(n)&&n>=640&&n<=7680;
  const validHeight=n=>Number.isInteger(n)&&n>=360&&n<=4320;
  const known=(choices,id)=>typeof id==='string'&&Object.hasOwn(choices,id);
  function readDisplay(g,saved){
    const value=saved?.display;
    const pair=validWidth(value?.width)&&validHeight(value?.height);
    const legacy=g==='hk4e'&&saved?.fps===true&&saved.keepHdr===true&&!Object.hasOwn(saved,'display');
    return {
      width:pair?value.width:0,height:pair?value.height:0,
      custom:pair&&(value.custom===true||!sizes.includes(value.width+'x'+value.height)),
      mode:known(windows,value?.mode)?value.mode:'default',
      hdr:legacy?'on':g==='hk4e'&&known(hdrModes,value?.hdr)?value.hdr:'auto'
    };
  }
  const display=Object.fromEntries(order.map(g=>[g,readDisplay(g)]));
  let displayDraft=null;
  const frameApps={hk4e:'Genshin FPS Unlocker 3.6.1',hyg:'PetitPlanet FPS Unlocker 1.2.1'};
  let consent=null,failedLaunch=null,railRecovery='';
  const railMessage=()=>railRecovery==='unknown'?'无法确认星铁是否已退出，已暂停调整帧率。请退出游戏后重新识别。':
    railRecovery==='failed'?'未能恢复星铁原帧率，已保留备份。请退出游戏后重新识别。':'';
  let bgi={enabled:false,path:'',delay:0,starts:0},bgiBusy='',bgiReady=false,bgiChecked=false,bgiRetry=false;
  const withBetterGi=g=>g==='hk4e'&&isChina(g)&&bgi.enabled;
  const mobileApps={
    hk4e:{name:'Genshin FPS Unlocker',url:'https://github.com/34736384/genshin-fps-unlock/releases/tag/v3.6.1',
      hint:'请选择 3.6.1 版的 unlockfps_nc_signed.exe。',note:'请在工具中选择原神国服并开启移动端界面。工具会使用自己的帧率设置。'},
    hkrpg:{name:'HSRUnlocker',url:'https://github.com/L1angYun/HSRUnlocker/releases',
      hint:'安装后，选择安装目录中的 HSRUnlocker.exe。',note:'请在工具中选择移动端界面并启动星穹铁道。当前游戏版本的触屏效果尚未验证。'},
    nap:{name:'ZZZTouchLauncher',url:'https://github.com/ShadowLemoon/ZZZ-TouchLauncher/releases',
      hint:'完整解压后，选择 ZZZTouchLauncher.exe。',note:'首次使用时，按工具提示手动启动一次绝区零。工具记住游戏位置后，下次会自动启动游戏。'},
    hyg:{name:'PetitPlanetTool',url:'https://github.com/yamadafz/PetitPlanetTool/releases/tag/v2.5.16',
      hint:'请选择 2.5.16 版的完整版或轻量版程序。',note:'请在工具中选择星布谷地的触屏模式。工具可能按自身设置自动启动游戏。'}
  };
  const touchState=Object.fromEntries(Object.keys(mobileApps).map(g=>[g,{path:'',busy:'',ready:false}]));
  const hasZzzLink=()=>!!mobileApps[state.g]&&isChina(state.g)&&entry().zzzLink;
  const canOpenZzz=()=>hasZzzLink()&&!!touchState[state.g].path&&entry().status==='ready'&&!folderLocked(state.g);
  const needsGame='找不到国服游戏时，请在「游戏管理」中定位。版本过旧时，请通过官方启动器更新。';
  const exitFirst='请先退出游戏再打开工具。';
  const toolChanged='工具文件已变更或无法读取，请重新选择。';
  function zzzSend(action){
    const g=state.g,link=touchState[g];
    if(link.busy)return;
    link.busy=action;
    if(action!=='state')refresh(true);
    host.postMessage('zzzLink:'+g+':'+action);
  }
  function zzzOptions(){
    const g=state.g,tool=mobileApps[g],link=touchState[g];
    if(!link.ready&&!link.busy)zzzSend('state');
    const locked=!!task||!!link.busy||!link.ready;
    const detail=!link.ready?'':!link.path?tool.hint:entry().status!=='ready'?needsGame:
      state.running.has(g)||state.pending.has(g)?exitFirst:'';
    const main=link.path?row('zzzOpen',tool.name,'打开工具','',detail,locked||!canOpenZzz()?'disabled':''):
      row('zzzPick',tool.name,'选择程序','',detail,locked?'disabled':'');
    return group('触屏工具',main+'<div class="pathDetail zzzDetail"><div class="nativePath">'+esc(link.path)+'</div><div>'+
      '<a class="textBtn" href="'+tool.url+'" target="_blank" rel="noopener noreferrer">前往下载 '+icon('out',15)+'</a>'+
      (link.path?button('zzzPick','更换程序','textBtn',locked?'disabled':'')+button('zzzClear','清除路径','textBtn',locked?'disabled':''):'')+
      '</div></div>');
  }
  function zzzConsent(){
    const link=touchState[state.g];
    return dim('打开触屏工具？',mobileApps[state.g].note+
      '<span class="file nativePath zzzPath">'+esc(link.path)+'</span>'+
      '第三方工具可能请求管理员权限、触发安全软件告警，也有账号风险。请确认工具来源可信。',
      link.busy==='open'?button('zzzConfirm','正在打开…','primary full','disabled aria-busy="true"'):
        pair('options','取消','zzzConfirm','确认打开',!canOpenZzz()));
  }
  function zzzReceive(data){
    const [,g,action]=String(data.command).split(':'),link=touchState[g];
    if(!link?.busy||link.busy!==action||data.command!=='zzzLink:'+g+':'+action)return;
    link.busy='';link.ready=true;
    link.path=typeof data.path==='string'?data.path:'';
    if(g!==state.g||!hasZzzLink()||!['options','zzzConsent'].includes(panel))return;
    if(action==='open'&&panel==='zzzConsent')show('options');
    else refresh(true);
    const messages={
      invalid:mobileApps[g].hint,changed:toolChanged,missing:toolChanged,
      failed:'无法打开工具，请检查文件是否完整及系统提示。',saveFailed:'无法保存工具路径，请检查启动器配置目录的写入权限。',
      running:exitFirst,notReady:needsGame,
      alreadyOpen:'触屏工具已在运行，请切回工具窗口。',opened:'已打开触屏工具，请在工具窗口查看结果。',
      busy:'正在处理其他操作，请稍后重试。',denied:'操作未完成，请重试。'
    };
    if(messages[data.result])notify(messages[data.result]);
  }
  function betterGiOptions(ready){
    if(panel==='options'&&ready&&bgiReady&&!bgiBusy&&!bgiChecked&&!task)betterGiSend('discover');
    const locked=!!task||!!bgiBusy||!bgiReady;
    const status=entry('hk4e').status;
    const detail=status==='checking'?'正在定位原神…':
      !ready?(status==='update'?'请先更新原神正式服。':'请先定位原神正式服。')+
        (bgi.enabled?'仍可关闭联启。':''):
      bgi.enabled?'检测到原神运行后，自动触发 BetterGI 的「启动」。':
      !bgiReady||!bgiChecked?'正在检测 BetterGI…':bgi.path?'':'未检测到安装，请选择 BetterGI.exe。';
    const delay=bgi.enabled?'<label class="row" style="display:flex;align-items:center"><span class="rText">启动延迟<small>0–60 秒，0 表示立即启动</small></span>'+
      '<input data-do="betterGiDelay" type="number" min="0" max="60" step="1" value="'+bgi.delay+'" aria-label="BetterGI 启动延迟（秒）" '+
      'style="font:inherit;width:4.8em;padding:6px 8px;border:1px solid var(--line);border-radius:8px;background:var(--light);color:inherit" '+(locked?'disabled':'')+'> 秒</label>':'';
    return group('联动启动',toggle('betterGi','联启 BetterGI',bgi.enabled,detail,locked||!bgi.enabled&&(!ready||!bgi.path))+
      '<div class="pathDetail" style="padding-left:var(--pad)"><div class="nativePath">'+esc(bgiChecked?bgi.path:'')+'</div><div>'+
      button('betterGiPick','选择程序','textBtn',locked||!ready?'disabled':'')+button('betterGiScan','重新检测','textBtn',locked||!ready?'disabled':'')+
      (bgiChecked&&!bgi.path&&!bgi.enabled?'<a class="textBtn betterGiSite" href="https://www.bettergi.com/" target="_blank" rel="noopener noreferrer">前往官网 '+icon('out',15)+'</a>':'')+
      '</div></div>'+delay);
  }
  function betterGiConsent(){
    return dim('联启 BetterGI','原神正式服启动后，启动器会打开下方程序，并自动触发 BetterGI 的「启动」。'+
      '<span class="file nativePath betterGiPath" style="max-height:18vh;overflow:auto;user-select:text">'+esc(bgi.path)+'</span><br>'+
      '请确认程序来源可信。Windows 可能请求管理员权限。使用第三方工具有账号风险。退出游戏后，BetterGI 不会自动关闭。',
      pair('options','取消','betterGiConfirm','确认开启',bgiBusy),'info');
  }
  function betterGiSend(action){
    if(bgiBusy)return;
    bgiBusy='bgi:'+action;
    if(action==='confirm')layer.querySelector('[data-do=betterGiConfirm]').disabled=true;
    host.postMessage(bgiBusy);
  }
  layer.addEventListener('change',e=>{
    const field=e.target;
    if(field.dataset?.do==='resolution')return changeResolution(e);
    if(field.dataset?.do!=='betterGiDelay'||(!e.isTrusted&&!window.lacrDesktop.inspect)||
       panel!=='options'||!withBetterGi(state.g)||bgiBusy)return;
    const n=field.valueAsNumber;
    if(!Number.isInteger(n)||n<0||n>60){field.value=bgi.delay;notify('请输入 0 到 60 之间的整数');return}
    if(n!==bgi.delay)betterGiSend('delay:'+n);
  });
  function betterGiReceive(data){
    // A launch notification can arrive while the settings drawer has its own request.
    if(data.command&&data.command!==bgiBusy)return;
    const command=data.command===undefined?bgiBusy:data.command;
    const picked=command==='bgi:pick'&&['located','changed'].includes(data.result);
    if(command)bgiBusy='';
    if(command==='bgi:discover'&&data.result==='denied'){
      // The first drawer may have closed while the native host checked that it was open.
      const reopened=panel==='options'&&state.g==='hk4e'&&isChina(state.g)&&entry().status==='ready';
      if(reopened&&!bgiRetry&&!task){
        bgiRetry=true;betterGiSend('discover');return;
      }
      bgiRetry=false;bgiChecked=reopened;
      bgi.path='';
      if(reopened)refresh(true);
      return;
    }
    if(command==='bgi:discover')bgiRetry=false;
    if(command===null&&data.result==='changed'&&!bgiBusy)bgiChecked=false;
    if(command!==null){
      bgiReady=true;
      bgiChecked=data.enabled===true||data.result!=='state'||(!data.command&&!!data.path);
    }
    if(command!==null||!bgiBusy)bgi={enabled:data.enabled===true,path:typeof data.path==='string'?data.path:'',
      delay:Number.isInteger(data.delay)?data.delay:0,starts:data.starts||0};
    if(panel==='betterGiConsent'&&command==='bgi:confirm')show('options');
    if(state.g==='hk4e'||state.pane==='daily'||state.pane==='events'){
      if(!panel||panel==='options'||panel==='event'&&state.eventGame==='hk4e')refresh();
      else render();
    }
    if(command==='bgi:discover'&&['missing','discovered'].includes(data.result))return;
    if(picked&&panel==='options'&&state.g==='hk4e'&&isChina(state.g)&&entry().status==='ready'&&bgi.path&&!bgi.enabled){
      show('betterGiConsent');return
    }
    const message={
      enabled:'已开启 BetterGI 联动',off:'已关闭 BetterGI 联动',located:'已检测到 BetterGI，请核对程序路径',
      missing:'未找到 BetterGI，请在原神启动设置中选择程序',invalid:'无法核验此文件，请选择本机的 BetterGI.exe',
      changed:'BetterGI 路径或文件已变化，请重新检测并确认',saveFailed:'无法保存 BetterGI 设置，请检查本地目录权限',
      denied:'请在原神启动设置中确认 BetterGI 路径',cancelled:'已取消 BetterGI 的系统授权',
      elevationRequired:'BetterGI 需要管理员权限',failed:'BetterGI 启动请求失败，原神不受影响',
      started:'已向 BetterGI 发送启动请求',busy:'正在处理 BetterGI 请求，请稍后再试',
      gameEnded:'未检测到原神运行，已跳过 BetterGI 联启'
    }[data.result];
    if(message)notify(message);
  }
  try {
    const saved=JSON.parse(localStorage.getItem(optKey)||'{}');
    for(const id of order)display[id]=readDisplay(id,saved?.[id]);
    for(const k of fields)for(const id of order)if(games[id][k]&&saved[id]?.[k]===true)state[k].add(id);
    for(const id of order)if(games[id].fps&&saved[id]&&validFpsTarget(id,saved[id].fpsTarget))state.fpsTarget[id]=saved[id].fpsTarget;
    // Only the explicit, FPS-specific choice can enable this setting.
    fpsMobile=state.fps.has('hk4e')&&saved.hk4e?.fpsMobile===true;
  } catch {}
  const privacyKey='lacr.privacy';
  try { state.masked=localStorage.getItem(privacyKey)!=='visible' }
  catch { state.masked=true }
  function saveOptions(){
    const value=Object.fromEntries(order.map(id=>[id,Object.fromEntries(fields.map(k=>[k,!!games[id][k]&&state[k].has(id)]))]));
    for(const id of order)value[id].display=display[id];
    for(const id of order)if(games[id].fps)value[id].fpsTarget=fpsTarget(id);
    value.hk4e.fpsMobile=value.hk4e.fps&&fpsMobile;
    try{localStorage.setItem(optKey,JSON.stringify(value))}catch{notify('本次更改只在当前窗口有效')}
  }
  const supported=(g,k)=>isChina(g)&&entry(g).modes?.includes(k)===true;
  function setFpsTarget(g,value){
    if(g!==state.g||panel!=='options'||entry(g).status!=='ready'||task||state.running.has(g)||state.pending.has(g)||
       !supported(g,'fps')||!state.fps.has(g)||!validFpsTarget(g,value))return;
    state.fpsTarget[g]=value;
    saveOptions();
    render();
  }
  const showFpsMobile=g=>g==='hk4e'&&supported(g,'fps')&&state.fps.has(g)&&supported(g,'fpsMobile');
  const useFpsMobile=g=>showFpsMobile(g)&&fpsMobile;
  const enabled=g=>fields.find(k=>supported(g,k)&&state[k].has(g));
  function optionRows(g,ok){
    const a=games[g],s=state,off=!ok||!!task;
    const busy=s.running.has(g)||s.pending.has(g);
    const canFps=supported(g,'fps');
    const displayFps=entry(g).configuredFps;
    const fpsInfo=s.pending.has(g)?'启动完成后可调整。':frameApps[g]?'':
      s.running.has(g)?(Number.isInteger(displayFps)?'帧率设置为 '+displayFps+' 帧，实际帧率可能不同。':'无法读取游戏帧率设置。'):
      '需将画质设为「自定义」。退出游戏后恢复原帧率。';
    return (a.fps?fpsOptions(g,canFps&&s.fps.has(g),fpsInfo,off||!canFps||s.pending.has(g)):'')+
      (showFpsMobile(g)?toggle('fpsMobile','移动端按钮',fpsMobile,'',off||busy):'')+
      (a.dx12?toggle('dx12','使用 DX12 启动',s.dx12.has(g),'',off||s.pending.has(g)||!supported(g,'dx12'))+
      row('dxHelp','DX12 效果说明','','info'):'');
  }
  const warningTitle=()=>consent?.k==='fpsMobile'?'启用移动端按钮':'启用 '+fpsTarget(state.g)+' 帧';
  function warning(){
    if(!consent||consent.g!==state.g)return null;
    const {g}=consent,target=fpsTarget(g);
    if(consent.k==='fpsMobile')return dim(warningTitle(),
      '由原神帧率组件提供，可能影响游戏兼容性或带来账号风险。关闭最大帧率时会同时关闭移动端按钮。',
      pair('options','取消','accept','确认开启'),'phone');
    const detail=frameApps[g]?'启动器将调用内置组件 '+frameApps[g]+'，仅用于已核验的正式服。组件会独立运行，可能请求管理员权限。':
      '启动前将自定义画质中的帧率设为 '+target+'，退出游戏后恢复原值。若提前关闭启动器，下次打开时恢复。';
    const caution=g==='hk4e'&&target>120?'<br><strong class="fpsWarning">'+fpsWarning+'</strong>':'';
    return dim(warningTitle(),detail+caution+'<br><br>此设置仅对'+games[g].name+'生效。'+
      '第三方功能可能影响游戏兼容性或带来账号风险。',pair('options','取消','accept','确认开启'),'speed');
  }
  function switchOption(k){
    const g=state.g;
    if(entry(g).status!=='ready'||task||state.pending.has(g)||panel!=='options')return;
    if(k==='fpsMobile'){
      if(!showFpsMobile(g)||state.running.has(g))return;
      if(!fpsMobile){consent={g,k};show('warning');return}
      fpsMobile=false;saveOptions();refresh();return;
    }
    if(!supported(g,k))return;
    if(!state[k].has(g)&&k!=='dx12'){consent={g,k};show('warning');return}
    if(g==='hk4e'&&k==='fps')fpsMobile=false;
    flip(state[k],g);saveOptions();refresh();
  }

  function headerControl(){return ''}

  // Keep unavailable settings for later without sending them to the game.
  const canDisplay=g=>g!=='hyg'||enabled(g)==='fps';
  const canSize=g=>g!=='hyg'||canDisplay(g)&&['window','borderless'].includes(display[g].mode);
  function displaySuffix(g){
    if(!canDisplay(g))return '';
    const {width,height,mode,hdr}=display[g];
    const size=width&&canSize(g)?width+'x'+height:'0x0';
    return size==='0x0'&&mode==='default'&&hdr==='auto'?'':':display:'+size+':'+mode+':'+hdr;
  }
  function playLabel(g){
    if(!initialized||rechecking()||entry(g).status==='checking')return '识别中';
    if(state.pending.has(g)||task.startsWith('play:'+g))return '正在启动';
    if(state.running.has(g))return '切回游戏';
    return entry(g).status==='ready'?(enabled(g)?'增强启动':withBetterGi(g)?'联动启动':displaySuffix(g)?'按设置启动':'开始游戏'):entry(g).status==='update'?'前往更新':'定位游戏'
  }
  function playDisabled(g){
    return !order.includes(g)||!initialized||!!task||state.pending.has(g)||entry(g).status==='checking'
  }

  function playAttributes(g){
    const label=playLabel(g),parts=[];
    if(label==='增强启动'||label==='联动启动'||label==='按设置启动'){
      const mode=enabled(g);
      if(mode)parts.push(mode==='fps'?fpsTarget(g)+' 帧':'DX12');
      if(useFpsMobile(g))parts.push('触屏');
      if(withBetterGi(g))parts.push('联启 BetterGI');
      const d=display[g];
      if(d.width&&canSize(g))parts.push(d.width+' × '+d.height);
      if(canDisplay(g)&&d.mode!=='default')parts.push(windows[d.mode]);
      if(d.hdr!=='auto')parts.push('游戏 HDR '+hdrModes[d.hdr]);
    }
    const name=games[g].name+(active(entry(g))?' · '+channelLabel(g):'');
    const desc=esc([label,name,...parts].join(' · '));
    return 'aria-label="'+desc+'"'+(parts.length||!isChina(g)?' title="'+desc+'"':'')+(playDisabled(g)?' disabled':'');
  }

  function launchButtons(){
    const item=entry(), s=state, g=s.g;
    const label=playLabel(g);
    let action='play',symbol='play',pending=false;
    if (rechecking()||s.pending.has(g)||task.startsWith('play:'+g)){symbol='reload';pending=true}
    else if (s.running.has(g)){action='running';symbol='out'}
    else if (item.status==='update'){action='official';symbol='out'}
    else if (item.status!=='ready'){action='locate';symbol='folder'}
    const scanning=!initialized||item.status==='checking';
    let above=button(scanning?'options':'locateGame:'+g,icon(scanning?'reload':'info',16)+
      '<span class="versionState">'+statusText(item,g)+'</span><i></i><span class="versionValue">—</span>'+icon('right',14),
      'modes versionBar','aria-label="'+games[g].name+' · '+statusText(item,g)+'" '+(scanning?'disabled':''));
    if(active(item)){
      const external=isChina(g)&&(item.status==='update'||!!item.preload);
      const info=external?(item.status==='update'?'待更新':'可预下载'):channelLabel(g);
      const version=external?(item.status==='update'?item.latest:item.preload):item.version;
      const mode=enabled(g);
      const currentModes=mode==='fps'?fpsTarget(g)+(useFpsMobile(g)?' · 触屏':' 帧'):mode==='dx12'?'DX12':'';
      const setting=currentModes?'预设 '+currentModes:withBetterGi(g)?'联启 BetterGI':'';
      const observed=isChina(g)&&s.running.has(g)&&g==='hkrpg'&&Number.isInteger(item.configuredFps)?'配置 '+item.configuredFps+' 帧':'';
      const label=external||!isChina(g)?info:g==='hkrpg'&&railRecovery?'帧率待核实':observed||(s.running.has(g)?'运行中':setting||info);
      const hint=games[g].name+' · '+info+' '+version+(g==='hkrpg'&&railRecovery?' · '+railMessage():'')+(setting?' · '+setting+'，实际效果以游戏内为准':'')+(observed?' · '+observed:'')+(withBetterGi(g)&&currentModes?' · 联启 BetterGI':'');
      above=button(external?'official':'options',icon(external?'out':'tune',16)+
        '<span class="versionState">'+label+'</span><i></i>'+
        '<span class="versionValue">'+version+'</span>'+icon('right',14),'modes versionBar','title="'+esc(hint)+'" aria-label="'+esc(hint)+'"');
    }
    const main=button(action,icon(symbol,23,1.7)+'<span>'+label+'</span>','start'+(pending?' spin':''),
      playAttributes(g));
    return above+'<div class="startGroup">'+main+glyph('options','tune','启动设置','startOpts',24)+'</div>';
  }

  function gameLibrary(){
    const installed=state.available.size;
    const footer=initialized&&!installed?
      '<div class="panelFoot launchActions">'+refreshControl('重新识别','secondary')+
      button('official',icon('out',16)+'安装游戏','primary','title="通过米哈游启动器安装游戏" '+(task?'disabled':''))+'</div>':
      '<div class="panelFoot">'+refreshControl('重新识别','primary full')+'</div>';
    const rows=order.map(key=>{
      const info=entry(key), status=statusText(info,key);
      const details=active(info)?`<small>${channelLabel(key)} · ${info.version}</small>`:'';
      return button('go:'+key,gameImg(key)+`<span class="rText">${games[key].name}${details}</span>`+
        `<span class="rVal gameState ${info.status}">${status}${icon('right',17)}</span>`,
        'row',rechecking()?'disabled':'');
    }).join('');
    return title('全部游戏')+
      `<p class="sectionNote">${rechecking()?'正在识别国服、B 服和国际服…':'已识别 '+installed+' 款游戏。发现多个区服时，可在「启动设置」中切换。'}</p>`+
      '<div class="card libraryList">'+rows+'</div>'+
      (installed<order.length&&!rechecking()?'<p class="sectionNote">选择未识别的游戏，可手动关联国服安装目录。</p>':'')+
      footer;
  }

  const Gexe=g=>({hk4e:'YuanShen.exe',hkrpg:'StarRail.exe',nap:'ZenlessZoneZero.exe',hyg:'PetitPlanet.exe',bh3:'BH3.exe'})[g];
  const hypLabel='使用米哈游启动器的路径';
  const folderChoice=request=>request.startsWith('chooseFolder:')||request.startsWith('useHypFolder:');
  const folderLocked=g=>playDisabled(g)||state.running.has(g);
  const hypButton=g=>button('useHypFolder:'+g,hypLabel,'historyPaste',folderLocked(g)?'disabled':'');

  const companionBusy=g=>g==='hk4e'&&!!bgiBusy&&!['bgi:state','bgi:discover'].includes(bgiBusy)||
    !!touchState[g]?.busy&&touchState[g].busy!=='state';
  const channelLocked=g=>folderLocked(g)||companionBusy(g);
  const runningActionDisabled=g=>playDisabled(g)||!state.running.has(g)||entry(g).status!=='ready'||companionBusy(g);
  const displayLocked=g=>entry(g).status!=='ready'||channelLocked(g)||!canDisplay(g);
  const displayError='宽度需为 640–7680 的整数，高度需为 360–4320 的整数。';
  const textWidth=value=>/^[1-9]\d{2,3}$/.test(value)&&validWidth(+value);
  const textHeight=value=>/^[1-9]\d{2,3}$/.test(value)&&validHeight(+value);
  function discardDisplayDraft(){displayDraft=null}
  function invalidSize(g){
    return displayDraft?.game===g&&displayDraft.channel===channelOf(g)&&display[g].custom&&canSize(g);
  }
  function changeResolution(e){
    const g=state.g,field=e.target,choice=field.value,d=display[g];
    if(!e.isTrusted&&!window.lacrDesktop.inspect||panel!=='options'||displayLocked(g)||!canSize(g)||
      field.closest('.displayPanel')?.dataset.game!==g)return;
    if(choice==='custom'){
      d.custom=true;
      if(!d.width){d.width=1920;d.height=1080}
    }else{
      if(choice!=='default'&&!sizes.includes(choice))return;
      [d.width,d.height]=(choice==='default'?'0x0':choice).split('x').map(Number);
      d.custom=false;
    }
    discardDisplayDraft();saveOptions();refresh();
  }
  layer.addEventListener('input',e=>{
    const field=e.target,g=state.g;
    if(!['displayWidth','displayHeight'].includes(field.dataset?.do)||!e.isTrusted&&!window.lacrDesktop.inspect||
       panel!=='options'||displayLocked(g)||!canSize(g)||!display[g].custom)return;
    const box=field.closest('.displayPanel');
    if(box?.dataset.game!==g)return;
    const width=box.querySelector('[data-do=displayWidth]'),height=box.querySelector('[data-do=displayHeight]');
    const badWidth=!textWidth(width.value),badHeight=!textHeight(height.value);
    width.setAttribute('aria-invalid',badWidth);height.setAttribute('aria-invalid',badHeight);
    box.querySelector('.sizeError').hidden=!(badWidth||badHeight);
    const launch=layer.querySelector('[data-do=playConfigured]');
    if(launch)launch.disabled=badWidth||badHeight;
    if(badWidth||badHeight){
      displayDraft={game:g,channel:channelOf(g),width:width.value,height:height.value};
      return;
    }
    discardDisplayDraft();
    display[g].width=+width.value;display[g].height=+height.value;
    saveOptions();render();
  });
  function displayOptions(g){
    const d=display[g],locked=displayLocked(g)?'disabled':'';
    if(!invalidSize(g)||state.running.has(g)||entry(g).status!=='ready')discardDisplayDraft();
    if(!canDisplay(g))return group('启动显示','<p class="sectionNote displayReason">请在国服开启最大帧率后设置窗口模式和分辨率。</p>');
    const frameTool=frameApps[g]&&enabled(g)==='fps';
    const options=(key,label,values,current)=>
      '<div class="displayLine"><span>'+label+'</span><div class="displayChoices" role="group" aria-label="'+label+'">'+
      Object.entries(values).map(([id,text])=>button(key+':'+id,text,current===id?'on':'',
        'aria-pressed="'+(current===id)+'" '+locked)).join('')+'</div></div>';
    const selected=d.custom?'custom':d.width?d.width+'x'+d.height:'default';
    const field=(id,label,value,valid)=>'<label>'+label+'<input type="text" inputmode="numeric" autocomplete="off" '+
      'data-do="'+id+'" value="'+esc(value)+'" aria-invalid="'+!valid(value)+'" aria-describedby="sizeError" '+locked+'></label>';
    const size=displayDraft||d;
    const resolution='<label class="displayLine"><span>分辨率</span><span class="displaySelect">'+
      '<select aria-label="分辨率" data-do="resolution" '+locked+'>'+
      ['default',...sizes,'custom'].map(id=>'<option value="'+id+'"'+(id===selected?' selected':'')+'>'+
        (id==='default'?'跟随游戏':id==='custom'?'自定义':id.replace('x',' × '))+'</option>').join('')+
      '</select>'+icon('down',16)+'</span></label>'+
      (d.custom?'<div class="sizeFields">'+field('displayWidth','宽度',size.width,textWidth)+'×'+field('displayHeight','高度',size.height,textHeight)+
       '</div><p class="sectionNote sizeError" role="status" id="sizeError" '+(displayDraft?'':'hidden')+'>'+displayError+'</p>':'');
    return group('启动显示','<div class="displayPanel" data-game="'+g+'">'+
      options('windowMode','窗口模式',frameTool?{...windows,default:'默认'}:windows,d.mode)+
      (frameTool&&d.mode==='default'?'<p class="sectionNote">帧率组件默认使用全屏。</p>':'')+
      (canSize(g)?resolution:'<p class="sectionNote">选择窗口或无边框后可设置分辨率。</p>')+
      (g==='hyg'&&canSize(g)?'<p class="sectionNote">'+(!d.width?'建议指定分辨率，以免游戏覆盖窗口设置。':'')+
        '首次使用请先正常进入游戏。组件退出时会恢复旧设置，本次游戏内的设置改动可能丢失。</p>':'')+
      (g==='hk4e'?options('gameHdr','游戏 HDR',hdrModes,d.hdr)+
        '<p class="sectionNote">只改游戏设置，退出后保留。需先在 Windows 中开启 HDR。</p>':'')+'</div>');
  }
  function channelControls(g){
    const available=choices(g),busy=task.startsWith('selectChannel:'+g+':');
    const error=channelFailure?.key===g?channelFailure.message:'';
    if(available.length<2&&!error)return '';
    const retry=error&&channelFailure.rescan?button('rescan','重新识别','textBtn',task?'disabled':''):'';
    const locked=channelLocked(g);
    const text=error||(busy?'正在切换区服…':state.running.has(g)||state.pending.has(g)?'请先退出游戏再切换区服。':'');
    const controls=available.length<2?'':'<div class="channelPicker" role="group" aria-label="启动区服" aria-busy="'+busy+'">'+
      available.map(id=>{
        const current=id===channelOf(g);
        return button('selectChannel:'+id,channelNames[id],current?'on':'',
          'aria-pressed="'+current+'" '+(locked?'disabled':''));
      }).join('')+'</div>';
    return '<section class="group"><h3>启动区服</h3>'+controls+
      (text?'<p class="sectionNote'+(error?' warn':'')+'" role="status">'+esc(text)+retry+'</p>':'')+'</section>';
  }

  function gameOptions(){
    const s=state, g=s.g, G=games[g], item=entry(), ok=item.status==='ready';
    const cn=isChina(g);
    const summary=statusText(item,g)+(item.version?'　'+item.version:'');
    const note=folderFailure?.source==='options'&&folderFailure.key===g?'':ok?(item.online?'':'版本信息来自上次核验。'):item.status==='checking'?'':
      item.status==='update'?'请在米哈游启动器中更新至 '+item.latest+'。':
      item.status==='missing'?'':folderErrors[item.failure]||'无法核验游戏目录。请重新选择正式服目录，或在米哈游启动器中修复游戏。';
    const locked=folderLocked(g);
    const runningAttrs=runningActionDisabled(g)?'disabled':'';
    const choose=cn?button('chooseFolder:'+g,ok?'更改位置':'选择目录','textBtn',locked?'disabled':''):'';
    const hyp=cn?row('useHypFolder:'+g,hypLabel,'','reload',null,locked?'disabled':''):'';
    const location=ok?
      button('pathInfo',icon('folder',21)+'<span class="rText">游戏位置</span><span class="rVal">已关联'+icon(s.pathOpen?'up':'down',16)+'</span>','row',`aria-expanded="${!!s.pathOpen}"`)+
      (s.pathOpen?`<div class="pathDetail"><div>${esc(item.path)}</div><div><span>${item.pinned?'手动定位':'自动识别'}</span>${choose}</div></div>`+hyp:'')
      :row('chooseFolder:'+g,'游戏位置','选择目录','folder','国服目录须包含 '+Gexe(g)+'。',locked?'disabled':'')+hyp;
    const enhancements=cn?optionRows(g,ok):'';
    const recovery=cn&&g==='hkrpg'&&railRecovery?'<div class="railRecovery" role="status"><span>'+railMessage()+'</span>'+
      button('rescan',rechecking()?'正在识别':'重新识别','textBtn',task?'disabled':'')+'</div>':'';
    return title('启动设置')+`<div class="introRow">${gameImg(g)}<div><b>${G.name}</b><small>${active(item)?channelLabel(g)+'　':''}${summary}</small></div></div>`+
      channelControls(g)+
      recovery+(enhancements?group('启动增强',enhancements):'')+
      displayOptions(g)+
      (cn&&g==='hk4e'?betterGiOptions(ok):'')+
      (hasZzzLink()?zzzOptions():'')+
      group('游戏管理',location+
        (missingChina(g)?row('locateGame:'+g,'定位国服游戏','','folder','定位后切换到国服',locked?'disabled':''):'')+
        (folderFailure?.source==='options'&&folderFailure.key===g?
          '<p class="sectionNote nativeNote" role="status">本次定位失败。'+esc(folderFailure.message)+'</p>':'')+
        (cn?row('official','官方启动器',officialReady()?'已关联':'未关联','out','用于更新、预下载和修复游戏。'):'')+
        (recovery||channelFailure?.key===g&&channelFailure.rescan?'':row('rescan','重新识别',rechecking()?'正在识别':'','reload',null,task?'disabled':'')))+
      (window.lacrPublic?.wallOptions(g)||'')+
      (note?`<p class="sectionNote nativeNote">${note}</p>`:'')+
      (ok&&s.running.has(g)?'<div class="panelFoot launchActions">'+
        button('closeGame:'+g,'关闭游戏','secondary closeGame',runningAttrs)+
        button('focusGame:'+g,'返回游戏界面','primary',runningAttrs)+'</div>':
      ok&&(enabled(g)||withBetterGi(g)||displaySuffix(g))?'<div class="panelFoot launchActions">'+
        button('plain','本次普通启动','secondary',(locked?'disabled ':'')+'title="本次跳过启动显示、启动增强'+(withBetterGi(g)?'和 BetterGI 联启':'')+'，保留开关设置"')+
        button('playConfigured','按当前设置启动','primary',locked||invalidSize(g)?'disabled':'')+'</div>':'');
  }

  function preferences(){
    const s=state;
    return title('设置')+group('常规',toggle('remember','记住上次选择的游戏',s.lastGame)+toggle('toggleNews','显示游戏资讯',s.newsOn)+toggle('mask','隐藏部分 UID',s.masked))+
      group('游戏',row('library','全部游戏',rechecking()?'识别中':'已识别 '+s.available.size+' 款','grid')+
        row('options','启动设置',games[s.g].short,'tune')+row('launcherPath','米哈游启动器',officialReady()?'已关联':'未关联','out'))+
      group('账号与服务',window.mys?.accountAccess?.()??row('login','米哈游账号','未登录','user'))+
      group('关于',row('demo','HOYO LACR+','','info',version));
  }

  let folderFailure=null,folderOrigin='',locateKey='';
  const folderErrors={
    folderPath:'无法使用此路径。请选择本地磁盘上的游戏目录，避开快捷方式和链接目录。',
    folderExe:'在这个目录里找不到游戏主程序，或无法读取该文件。',
    folderConfig:'游戏配置文件 config.ini 缺失或无法读取，请用米哈游启动器修复游戏。',
    folderHypMissing:'未找到米哈游启动器中这款游戏的安装路径。请手动选择目录，或先在米哈游启动器中关联游戏。',
    folderConfigFormat:'无法解析游戏配置文件 config.ini。请使用米哈游启动器的路径，或先修复游戏。',
    folderGameMismatch:'安装配置对应的是其他游戏或区服。请手动选择这款游戏的国服目录。',
    folderChannel:'所选目录与国服客户端不符。手动定位仅支持国服，B 服和国际服由启动器自动识别。',
    folderSubChannel:'安装配置中的子渠道与国服不符。请手动选择国服游戏目录。',
    folderAttribution:'配置中的推广信息异常，无法确认安装来源。请使用米哈游启动器的路径，或先修复游戏。',
    folderRegistration:'找到了游戏文件，但还不能确认安装渠道。请先在米哈游启动器中关联这款游戏，再回来重新选择。',
    folderVersionConflict:'主程序和游戏文件的版本不一致。请先在米哈游启动器中完成更新或修复。',
    folderMarker:'缺少版本文件 version_info，请用米哈游启动器修复游戏。',
    folderVersion:'本地游戏比已知的正式版本新。请联网后重新选择目录。',
    folderIdentity:'游戏标识文件 app.info 缺失或内容不符。请检查是否选对了游戏。',
    folderSignature:'Windows 无法验证游戏主程序的数字签名。请用米哈游启动器修复游戏。',
    folderDigest:'主程序的文件摘要与官方版本不符，请用米哈游启动器修复游戏。',
    folderAccess:'无法读取游戏目录或文件，请检查读取权限后重试。',
    folderCatalog:'暂时缺少官方版本校验信息，请联网后重新选择目录。',
    folderRejected:'无法确认游戏的安装位置，请重新选择目录。',
    folderSaveFailed:'未能保存游戏位置，请检查配置目录的写入权限。',
    changed:'检查时游戏文件发生了变化，请重新选择目录。',
    update:'所选游戏版本过旧，请使用米哈游启动器更新。'
  };
  function panelFor(type){
    const extra=window.lacrLedger?.panelFor(type)??window.mys?.panelFor(type)??window.lacrPublic?.panelFor(type);
    if(extra!=null)return extra;
    const g=type==='locate'&&locateKey?locateKey:state.g, item=entry(g), name=games[g].name;
    const notLinked=()=>dim('未识别到米哈游启动器',
      '请安装或修复米哈游启动器后重新识别。已核验的正式服游戏仍可直接启动。'+
      '<a class="historyPaste" href="https://launcher.mihoyo.com/" target="_blank" rel="noopener noreferrer">打开米哈游启动器官网 '+icon('out',15)+'</a>',
      pair('dismiss','取消','rescan',rechecking()?'识别中':'重新识别',!!task),'folder');
    switch(type){
      case 'warning':return warning();
      case 'launchFailure':return failedLaunch&&dim(games[failedLaunch.key].name+'启动失败',
        esc(failedLaunch.message)+'<br><br>本次普通启动将跳过启动显示、启动增强和联启，保留原设置。',
        pair('dismiss','取消','plainGame:'+failedLaunch.key,'本次普通启动',!!task),'info');
      case 'betterGiConsent':return betterGiConsent();
      case 'zzzConsent':return zzzConsent();
      case 'dxHelp':return dim('DX12 效果说明','开启 DX12 后，可在游戏画质设置中选择显卡和驱动支持的功能，如光线追踪、超分辨率或帧生成。<br><br>首次启动或更新后可能需要编译着色器。若游戏闪退或显示异常，请关闭 DX12 后重启游戏。',button('options','返回启动设置','primary full'),'info');
      case 'library':case 'first':return gameLibrary();
      case 'options':return gameOptions();
      case 'prefs':return preferences();
      case 'locate':case 'unverified':{
        const failed=folderFailure?.source==='locate'&&folderFailure.key===g;
        const addCn=missingChina(g);
        const detail=failed?esc(folderFailure.message)+(folderFailure.reason==='folderExe'?'<br>请选择包含 '+Gexe(g)+' 的目录。':''):
          addCn?'请选择包含 '+Gexe(g)+' 的国服游戏目录，定位后将切换到国服。':
          item.status==='rejected'?(folderErrors[item.failure]||'无法确认游戏的安装位置。'):'手动选择国服目录时，目录须包含 '+Gexe(g)+'。B 服和国际服由启动器自动识别。';
        return dim((failed?'未能关联':'定位')+'《'+name+'》'+(addCn?'国服':''),
          detail+hypButton(g)+(addCn?'':button('official','打开米哈游启动器','historyPaste')),
          pair('dismiss','取消','chooseFolder:'+g,failed?'重新选择目录':'手动选择目录',folderLocked(g)),'folder');
      }
      case 'official':case 'launcherPath':return officialReady()?dim('米哈游启动器',
        `已核验数字签名　·　${esc(official.version||'')}<span class="file nativePath">${esc(official.path)}</span>`,
        pair('dismiss','关闭','handoff','打开',!!task),'out'):notLinked();
      case 'running':return dim(name+'正在运行','退出游戏后可再次启动。',button('dismiss','知道了','primary full'),'game');
      case 'licenses':return title('软件许可','demo')+'<div class="card"><pre class="licenseText">'+esc((meta?.dataset.licenses||'')+miuixLicense)+'</pre></div>';
      case 'demo':return dim('<span class="buildTitle">HOYO LACR+ '+version+'</span>',
        (stamp?'<span class="buildText">'+stamp+'</span><br><br>':'')+
        '支持国服、B 服和国际服。识别到多个区服后，可在「启动设置」中切换。各区服均可设置启动显示。启动增强仅限国服。<br>长按游戏图标可拖动排序，按 F5 可重新识别游戏。',pair('licenses','软件许可','dismiss','知道了'),'info');
      default:return null;
    }
  }

  function send(request){
    if(task)return;
    channelFailure=null;
    folderFailure=null;
    const addChina=folderChoice(request)&&panel==='locate'&&typeof navOrigins!=='undefined'&&navOrigins.get('locate')?.parent==='options';
    folderOrigin=folderChoice(request)?(addChina?'addChina':panel==='options'?'options':state.pane):'';
    task=request;
    const keepPanel=addChina||panel==='library'||panel==='options'||(request==='rescan'&&officialPanel());
    if(request.startsWith('play:')||!keepPanel)hide();
    refresh();
    host.postMessage(request);
  }

  function openOfficial(){
    if(!officialReady()){show('launcherPath');return}
    send('handoff')
  }
  function locateGame(g,goHome=false){
    if(folderLocked(g))return;
    if(goHome)changePage('home',g);
    folderFailure=null;
    locateKey=g;
    show('locate')
  }
  function playGame(g,plain=false){
    if(playDisabled(g))return;
    if(state.running.has(g)){send('focus:'+g);return}
    if(entry(g).status==='update'){openOfficial();return}
    if(entry(g).status!=='ready'){locateGame(g);return}
    if(!plain&&invalidSize(g)){
      layer.querySelector('.sizeFields [aria-invalid=true]')?.focus();return;
    }
    let selected=plain?'':enabled(g);
    if(selected==='fps'){
      const mobile=useFpsMobile(g),target=fpsTarget(g);
      if(mobile)selected='fpsMobile';
      // The independent HDR preference owns writes, never the frame tool.
      if(g==='hk4e')selected+='NoHdr';
      if(mobile||target!==120)selected+=':'+target;
    }
    if(!plain&&g==='hk4e'&&isChina(g)&&bgiBusy&&bgiBusy!=='bgi:discover'){notify('正在确认 BetterGI 设置，请稍后再试');return}
    send('play:'+g+(selected?':'+selected:'')+(!plain&&withBetterGi(g)?':bgi':'')+(plain?'':displaySuffix(g)))
  }
  function action(a,value,trusted){
    // Once Windows has the request, returning to Play cannot cancel it.
    if(panel==='zzzConsent'&&touchState[state.g]?.busy==='open')return true;
    if(a==='closeGame'||a==='focusGame'){
      if(!trusted||panel!=='options'||value!==state.g||runningActionDisabled(value))return true;
      if(a==='closeGame')send('closeGame:'+value);
      else playGame(value);
      return true;
    }
    if(a==='windowMode'||a==='gameHdr'){
      const g=state.g,hdr=a==='gameHdr';
      if(!trusted&&!window.lacrDesktop.inspect||panel!=='options'||displayLocked(g)||hdr&&g!=='hk4e'||
         !known(hdr?hdrModes:windows,value))return true;
      const key=hdr?'hdr':'mode';
      if(display[g][key]!==value){display[g][key]=value;saveOptions();refresh()}
      return true;
    }
    if(a==='selectChannel'){
      const g=state.g,options=choices(g);
      if(trusted&&panel==='options'&&!channelLocked(g)&&options.length>1&&options.includes(value)&&value!==channelOf(g))
        send('selectChannel:'+g+':'+value);
      return true;
    }
    if(window.lacrLedger?.action(a,value,trusted)||window.mys?.action(a,value,trusted)||window.lacrPublic?.action(a,value,trusted))return true;
    if(['zzzPick','zzzClear','zzzOpen','zzzConfirm'].includes(a)){
      if(!trusted||!hasZzzLink()||task||touchState[state.g].busy||!touchState[state.g].ready)return true;
      if(a==='zzzConfirm'){
        if(panel==='zzzConsent'&&canOpenZzz())zzzSend('open');
      }else if(panel==='options'){
        if(a==='zzzPick')zzzSend('pick');
        if(a==='zzzClear'&&touchState[state.g].path)zzzSend('clear');
        if(a==='zzzOpen'&&canOpenZzz())show('zzzConsent');
      }
      return true;
    }
    if(['betterGi','betterGiPick','betterGiScan','betterGiConfirm'].includes(a)){
      if((!trusted&&!window.lacrDesktop.inspect)||!bgiReady||bgiBusy||task||state.g!=='hk4e'||!isChina(state.g))return true;
      if(a==='betterGiConfirm'){
        if(panel==='betterGiConsent'&&bgi.path&&!bgi.enabled&&entry().status==='ready')betterGiSend('confirm');
        return true
      }
      if(panel!=='options')return true;
      if(entry().status!=='ready'&&a!=='betterGi')return true;
      if(a==='betterGiPick')betterGiSend('pick');
      else if(a==='betterGiScan')betterGiSend('rescan');
      else if(bgi.enabled)betterGiSend('off');
      else if(bgiChecked&&bgi.path&&entry().status==='ready')show('betterGiConsent');
      return true;
    }
    if(a==='options'||a==='dismiss'){consent=null;failedLaunch=null;folderFailure=null;channelFailure=null}
    if(fields.includes(a)||a==='fpsMobile'||a==='accept'){
      if(!trusted&&!window.lacrDesktop.inspect)return true;
      if(a!=='accept'){switchOption(a);return true}
      if(panel==='warning'&&consent&&consent.g===state.g&&supported(state.g,consent.k)&&entry().status==='ready'&&!task&&!state.pending.has(state.g)){
        if(consent.k==='fpsMobile'){
          if(!showFpsMobile(state.g)||state.running.has(state.g))return true;
          fpsMobile=true;
        }else state[consent.k].add(state.g);
        consent=null;saveOptions();render();show('options');
      }
      return true;
    }
    if(a==='licenses'){
      show('licenses');
      return true
    }
    if(a==='dxHelp'){show('dxHelp');return true}
    if(a==='mask'){
      state.masked=!state.masked;
      let warning='';
      try{localStorage.setItem(privacyKey,state.masked?'masked':'visible')}
      catch{
        if(state.masked){
          // Absent means masked. Clear a previous opt-in even if storage is full.
          try{localStorage.removeItem(privacyKey)}
          catch{warning='本次已隐藏 UID，设置未保存，重启后可能显示'}
        }else warning='UID 显示设置未保存，仅当前窗口有效';
      }
      refresh();
      if(warning)notify(warning);
      return true;
    }
    if(a==='chooseFolder'||a==='useHypFolder'){
      if(panel==='options'&&!isChina(state.g))return true;
      const target=panel==='historyProblem'?sideGame():panel==='locate'?locateKey:state.g;
      if((trusted||window.lacrDesktop.inspect)&&value===target&&!folderLocked(value)){
        window.lacrLedger?.choosingFolder?.(value);
        send(a+':'+value);
      }
      return true
    }
    if(a==='rescan'){
      if(!task)send('rescan');
      return true;
    }
    if(['play','plain','playConfigured','playGame','plainGame','running','handoff','official','locate','locateGame'].includes(a)||
        a==='go'&&!active(entry(value))){
      if(!trusted&&!window.lacrDesktop.inspect)return true;
      if(task||!initialized)return true;
      if(a==='official'||a==='handoff'){
        if(isChina(state.g)||officialPanel()||panel==='library'||panel==='locate')openOfficial();
      }
      else if(a==='locate'||a==='go'||a==='locateGame'){
        if(panel==='options'&&(a!=='locateGame'||value!==state.g||!missingChina(value)))return true;
        locateGame(a==='locate'?state.g:value,a==='go');
      }
      else if(a==='running'){
        if(state.running.has(state.g)&&!playDisabled(state.g))send('focus:'+state.g)
      }else if(a==='plainGame'){
        if(panel==='launchFailure'&&failedLaunch?.key===value&&!playDisabled(value)&&
           entry(value).status==='ready'&&!state.running.has(value)){
          failedLaunch=null;playGame(value,true)
        }
      }else if(a==='play'||a==='playGame'||panel==='options')playGame(a==='playGame'?value:state.g,a==='plain');
      return true
    }
    if(a==='pick'&&!state.available.has(value))return true;
    return ['tool','setup','add','scene','stopped','launcher','associated','located','reset','reopen'].includes(a);
  }

  const channelErrors={
    channelBusy:'游戏正在启动或运行，请退出游戏后再切换区服。',
    channelSaveFailed:'未能保存区服设置，请检查配置目录的写入权限后重试。',
    channelUnavailable:'该区服暂不可用，请重新识别后重试。'
  };
  function channelError(key,message,rescan=false){
    if(panel==='options'&&state.g===key)channelFailure={key,message,rescan};
    else notify(games[key].name+'：'+message);
  }
  function receive(data){
    if(data?.type==='zzzLink'){zzzReceive(data);return}
    if(data?.type==='betterGi'){betterGiReceive(data);return}
    const switching=task.startsWith('selectChannel:');
    if(switching&&['busy','serviceError'].includes(data?.type)){
      const g=task.split(':')[1];task='';
      channelError(g,data.type==='busy'?'正在处理其他操作，请稍后重试。':'未能切换区服，请重新识别后重试。',data.type!=='busy');
      refresh();return;
    }
    if(folderChoice(task)&&['busy','serviceError'].includes(data?.type))
      window.lacrLedger?.folderFinished?.(null);
    if(data?.type==='serviceError'){task='';initialized=true;refresh();notify('操作未完成，请重新识别后重试');return}
    if(data?.type==='busy'){task='';refresh();notify('操作进行中，请稍后重试');return}
    if(data?.type!=='library'||!Array.isArray(data.games))return;
    const first=!initialized,request=task,wasPending=state.pending.has(data.key);
    const background=data.result==='running'||data.result==='toolTimeout';
    const closing=request.startsWith('closeGame:'),focusing=request.startsWith('focus:');
    const closeReply=['closeRequested','closeUnavailable','alreadyClosed'].includes(data.result);
    const focusReply=['focused','focusUnavailable'].includes(data.result);
    // A delayed window command must not overwrite another game's snapshot or unlock another action.
    if(closeReply&&request!=='closeGame:'+data.key)return;
    if(focusReply&&request!=='focus:'+data.key)return;
    if(!background&&(closing||focusing)){
      if(closing&&!closeReply)return;
      if(focusing&&(request!=='focus:'+data.key||!focusReply&&!['changed','alreadyStarting','cancelled','notReady'].includes(data.result)))return;
      if(!state.running.has(data.key)){
        task='';refresh();return;
      }
    }
    if(switching&&!background){
      const [,g,target]=request.split(':');
      const info=data.games.find(r=>r.key===g)?.info;
      if(data.key!==g||data.result==='channelChanged'&&
          !(info?.status==='ready'&&info.channel===target&&Array.isArray(info.channels)&&info.channels.includes(target))){
        task='';channelError(g,'返回的游戏或区服不符，请重新识别后重试。',true);
        refresh();return;
      }
      if(data.result!=='channelChanged')channelError(g,channelErrors[data.result]||'未能切换区服，请重新识别后重试。',
        data.result!=='channelBusy'&&data.result!=='channelSaveFailed');
    }else if(data.result==='channelChanged'||!request&&Object.hasOwn(channelErrors,data.result))return;
    const fromHyp=request==='useHypFolder:'+data.key;
    const folderMatch=request==='chooseFolder:'+data.key||fromHyp;
    const linked=folderMatch&&data.result===(fromHyp?'folderHypLinked':'folderLinked');
    const addingChina=folderMatch&&folderOrigin==='addChina'&&panel==='locate'&&state.g===data.key&&locateKey===data.key;
    if(typeof data.result==='string'&&(data.result.startsWith('folder')||data.result==='cancelledFolder')){
      if(!folderChoice(request))return;
      if(!folderMatch||!linked&&['folderLinked','folderHypLinked','folderReset'].includes(data.result)){
        task='';
        window.lacrLedger?.folderFinished?.(null);
        refresh();notify('返回的游戏与所选游戏不一致，请重新选择目录');
        return;
      }
    }
    if(!background)task='';
    store.clear();
    state.available.clear();
    state.running.clear();state.pending.clear();
    state.update.clear();
    for(const g of order){
      const row=data.games.find(x=>x.key===g);
      if(!row)continue;
      store.set(g,{...row.info,configuredFps:row.configuredFps,modes:row.modes||[],zzzLink:row.zzzLink===true});
      // A different edition exposes no enhancements. Keep the CN preferences
      // even when another game's toggle writes the full options object.
      if(isChina(g))for(const field of fields)if(!supported(g,field))state[field].delete(g);
      if(g==='hk4e'&&!state.fps.has(g))fpsMobile=false;
      if(active(row.info))state.available.add(g);
      if(row.starting&&row.info.status==='ready')state.pending.add(g);
      if(row.running&&row.info.status==='ready')state.running.add(g);
      if(row.info.status==='update')state.update.add(g);
    }
    const previousRecovery=railRecovery;
    railRecovery=['unknown','failed'].includes(data.railRecovery)?data.railRecovery:'';
    official=data.official;
    state.launcher=officialReady();
    // A late first scan can guide an idle home page, never an open tool or dialog.
    const initialHome=first&&request==='library'&&!background&&state.pane==='home'&&
      !state.wall&&!panel&&!document.querySelector('#surface[inert]');
    if(initialHome&&!state.available.has(state.g)&&state.available.size){
      state.g=[...state.available][0];state.pic=0;state.tab=0;state.pathOpen=false;
    }
    initialized=true;
    if(!bgiReady&&!bgiBusy&&isChina('hk4e'))betterGiSend('state');
    if(data.result==='running'||first||closeReply&&!state.running.has(data.key))window.lacrLedger?.runningChanged();
    if(linked&&entry(data.key).status==='ready'){
      if(state.g===data.key)state.pathOpen=false;
      if(state.pane==='screenshots'&&state.shotGame===data.key)window.lacrShots?.located?.(data.key)
    }
    if(addingChina&&(linked||data.result==='cancelledFolder'))show('options');
    if(panel==='zzzConsent'&&touchState[state.g]?.busy!=='open'&&!canOpenZzz())show('options');
    if(panel==='warning'&&consent?.k==='fpsMobile'&&
       (!showFpsMobile(state.g)||entry().status!=='ready'||state.running.has(state.g)||state.pending.has(state.g))){
      consent=null;show('options');
    }
    if(panel==='launchFailure'&&failedLaunch&&
       (state.running.has(failedLaunch.key)||state.pending.has(failedLaunch.key)||entry(failedLaunch.key).status!=='ready'))hide();
    if((panel==='running'&&!state.running.has(state.g))||
      (data.result==='rescan'&&['locate','unverified'].includes(panel)))hide();
    if(data.result==='officialChanged'&&request==='handoff'&&!officialReady()&&(!panel||panel==='library'))show('launcherPath');
    // Preserve keyboard focus in the warning during background status checks.
    if(background&&panel==='warning')render();
    else refresh();
    const reselectFolder=folderMatch&&(Object.hasOwn(folderErrors,data.result)||data.result==='channelSaveFailed')&&
      !state.running.has(data.key)&&!state.pending.has(data.key);
    if(!background&&folderChoice(request)){
      window.lacrLedger?.folderFinished?.(data.key,linked&&entry(data.key).status==='ready'?'verified':reselectFolder?'reselect':null);
    }
    gameSwitch.warmGames();
    const product=games[data.key]?.name||'游戏';
    const showCloseResult=panel==='options'&&state.g===data.key&&state.running.has(data.key);
    const messages={
      closeRequested:showCloseResult?'已请求关闭游戏，请留意游戏内提示。':'',
      closeUnavailable:showCloseResult?'未能关闭游戏，请切回游戏后手动退出。':'',
      folderLinked:'已关联《'+product+'》',
      folderHypLinked:'已关联米哈游启动器中的《'+product+'》',
      folderBusy:'请先退出'+product+'，再更改位置',
      folderRejected:'目录未通过正式服校验，请选择包含 '+Gexe(data.key)+' 的游戏目录',
      folderSaveFailed:'未能保存游戏位置，请检查配置目录的写入权限',
      rescan:officialPanel()?(officialReady()?'已识别米哈游启动器':'仍未识别到米哈游启动器'):'已识别 '+state.available.size+' 款正式服游戏',
      started:'已请求启动'+product, openedOfficial:'已请求打开米哈游启动器',
      focusUnavailable:state.running.has(data.key)?product+'正在运行，请从任务栏切回游戏':'未能切回'+product+'，请确认游戏是否仍在运行',
      alreadyStarting:product+'正在启动，请勿重复操作',
      toolStarting:'正在通过帧率组件启动'+product,
      toolConflict:'请先退出已运行的游戏或帧率工具，再重新启动',
      toolUnexpected:'帧率组件目录含未知文件，本次启动已中止。可选择「本次普通启动」',
      toolIntegrity:'帧率组件与当前版本不符，本次启动已中止。可选择「本次普通启动」',
      toolChanged:'帧率组件已变化，请检查组件文件后重试',
      toolAccess:'无法访问帧率组件目录，请检查文件权限',
      toolFailed:'无法启动帧率组件。可在启动设置中选择「本次普通启动」',
      toolRuntime:'帧率组件缺少运行环境，请安装 .NET 10 或 .NET 8 桌面运行时',
      toolMissing:'缺少帧率组件，请检查启动器安装是否完整',
      toolTimeout:'未检测到'+product+'启动，请检查组件和系统授权提示',
      alreadyRunning:product+'正在运行，请勿重复启动',
      changed:request.startsWith('focus:')?'无法核实游戏窗口，请重新识别游戏位置':'安装信息已变化，未启动。请核对游戏位置后重试',
      officialChanged:'官方启动器信息已变化，请重新识别',
      update:product+'需要更新，请打开米哈游启动器',
      notReady:'还没找到游戏，请重新选择安装目录',
      scanFailed:'识别失败，请检查官方安装记录后重试',
      graphicsPreset:'请先将星铁画质设为「自定义」并保存',
      hdrUnavailable:'无法设置游戏 HDR。请先在游戏内保存设置，或改为跟随游戏后重试。',
      graphicsMissing:'无法读取星铁画质设置，请在游戏中保存自定义画质后重试',
      railStateUnknown:'无法确认星铁已退出，本次未启动。请退出游戏后重新识别',
      graphicsChanged:railRecovery==='failed'?'未能恢复星铁原帧率，本次未启动。请退出游戏后重新识别':'未能核实星铁的帧率设置，本次未启动。请先退出游戏再试',
      cancelled:'已取消启动', startFailed:isChina(data.key)?'启动失败，请在米哈游启动器中检查游戏或安装位置':
        '启动失败，请检查'+channelLabel(data.key)+'的游戏文件并重新识别'
    };
    if(!switching&&Object.hasOwn(channelErrors,data.result))messages[data.result]=channelErrors[data.result];
    if(reselectFolder){
      const message=folderErrors[data.result]||channelErrors[data.result];
      messages[data.result]=product+'定位失败。'+message;
      if(addingChina||folderOrigin===state.pane&&!panel&&['home','screenshots','events','daily'].includes(state.pane)&&
          (state.pane==='daily'||navGame()===data.key)){
        locateKey=data.key;
        folderFailure={key:data.key,message,source:'locate',reason:data.result};
        show('locate');
        delete messages[data.result];
      }else if(folderOrigin==='options'&&panel==='options'&&state.g===data.key){
        folderFailure={key:data.key,message,source:'options'};
        refresh(true);
        delete messages[data.result];
      }
    }
    const enhanced=request.startsWith('play:'+data.key+':')&&
      ['toolConflict','toolUnexpected','toolIntegrity','toolChanged','toolAccess','toolFailed',
       'toolRuntime','toolMissing','graphicsPreset','graphicsMissing','graphicsChanged','hdrUnavailable','startFailed'].includes(data.result);
    if(!task&&!panel&&!(data.key==='hkrpg'&&railRecovery)&&(enhanced||wasPending&&data.result==='toolTimeout')&&order.includes(data.key)&&
       entry(data.key).status==='ready'&&!state.running.has(data.key)&&!state.pending.has(data.key)){
      failedLaunch={key:data.key,message:data.result==='hdrUnavailable'?messages[data.result]:messages[data.result].split('。')[0]+'。'};
      show('launchFailure')
    }
    if(railRecovery&&(data.result==='rescan'||previousRecovery!==railRecovery&&!request.startsWith('play:')&&!messages[data.result]))notify(railMessage());
    else if(messages[data.result]&&(panel!=='launchFailure'||data.result==='toolConflict'))notify(messages[data.result]);
    if(initialHome&&!state.available.size&&!panel)show('library');
  }
  host.addEventListener('message',e=>receive(e.data));
  window.lacrGames={headerControl,launchButtons,playLabel,playDisabled,playAttributes,hypButton,panelFor,action,setFpsTarget,discardDisplayDraft,isChina,hasChina,get warningTitle(){return warningTitle()},get initialized(){return initialized},get betterGiStarts(){return bgi.starts}};
})();
