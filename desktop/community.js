'use strict';
(()=>{
  if(!window.lacrDesktop||location.origin!=='https://lacr.invalid')return;
  const host=window.chrome.webview;
  // Native windows live outside the WebView. Keep their shade independent of
  // the scaled page, title bar, resize edges and the launcher panel stack.
  const surface=document.getElementById('surface');
  const dialogEvents=['keydown','click','dblclick','pointerdown','contextmenu','wheel'];
  let dialogShade=null,hadInert=false,wishDialog=false;
  function blockLauncherInput(event){
    event.preventDefault();
    event.stopImmediatePropagation();
  }
  function nativeDialog(visible){
    if(!surface||visible===Boolean(dialogShade))return;
    if(visible){
      if(panel==='login'&&layer.querySelector('.passportCard'))return;
      dialogShade=document.createElement('div');
      dialogShade.id='accountDialogShade';
      dialogShade.setAttribute('aria-hidden','true');
      document.body.appendChild(dialogShade);
      hadInert=surface.hasAttribute('inert');
      surface.setAttribute('inert','');
      surface.classList.add('accountDialogOpen');
      // Older WebViews may not implement inert. Also stop global shortcuts
      // and keyboard activations that would otherwise reach document handlers.
      for(const event of dialogEvents)window.addEventListener(event,blockLauncherInput,{capture:true,passive:false});
    }else{
      for(const event of dialogEvents)window.removeEventListener(event,blockLauncherInput,true);
      dialogShade.remove();
      dialogShade=null;
      surface.classList.remove('accountDialogOpen');
      if(!hadInert)surface.removeAttribute('inert');
    }
  }
  window.addEventListener('pagehide',()=>{wishDialog=false;nativeDialog(false)});
  let account={logged:false,expired:false,roles:[],remembered:false},input='',chosen=new Set(),tried=false,loading=false,when={sign:0,daily:0};
  let qrState='loading',loginOrigin=null,logoutOrigin=null,manualRoleRead=false;
  let roleReadIssue='';
  const readCancelled='已取消读取角色';
  const noRoleAccess='暂未获得角色读取权限';
  const roles=()=>account.roles.filter(r=>r.selected);
  const alias=()=>account.user?.name||roles()[0]?.nick||account.roles[0]?.nick||'米哈游账号';
  const ready=()=>account.logged&&!account.expired;
  const canResume=()=>!ready()&&!account.expired&&(account.canRetryRoles||account.remembered);
  const busy=()=>!!input||account.busy;
  const off=()=>busy()?'disabled':'';
  const scanInput=kind=>kind==='loginWeb'||kind==='login'&&!account.unifiedAvailable;
  const authInput=kind=>kind==='login'||kind==='loginWeb'||kind==='loginSms';
  const guestHeading=()=>busy()?(authInput(input)?'等待登录确认…':'正在读取角色…'):
    account.expired?'上次登录已失效':roleReadIssue||(canResume()?'未能读取角色':'登录米哈游账号');
  const widgetGame=g=>['hk4e','hkrpg','nap'].includes(g);
  const freshRole=r=>(r.note||r.basics)&&!r.noteError&&!r.fromCache;
  function partialDailyNotice(game){
    const selected=roles().filter(r=>widgetGame(r.g)&&(!game||r.g===game));
    const onlyDefault=!selected.some(freshRole)&&dailyCards(selected).some(r=>r.defaultWidget&&!r.fromCache);
    return onlyDefault?'已登录，仅获取到默认角色的小组件数据':'已登录，部分角色数据未更新';
  }
  const upgradeHint='请用米游社 App 扫码授权，基础功能仍可使用。';
  const needsAuthorization=r=>r.selected&&widgetGame(r.g)&&r.noteAction==='authorize'&&
    ['none','expired','mismatch'].includes(account.dailyAuth);
  function dailyEntry(){
    if(!ready()||!roles().some(needsAuthorization))return '';
    return row('connectDaily','更新登录授权','','user',upgradeHint,off());
  }
  function roleNotice(unverified=false){
    if(!(account.partial&&account.roles.length)&&!unverified&&!roleReadIssue)return '';
    const message=[roleReadIssue||(account.partial?'部分角色未能读取':''),unverified?'未能核对米哈游账号':''].filter(Boolean).join('，');
    return '<div class="roleNotice"'+(unverified?' id="dailyLoginRule"':'')+'><span role="status">'+message+'</span>'+
      button('refreshRoles',input==='roles'?'读取中…':'重新读取角色','textBtn',off())+'</div>';
  }
  const signed=()=>roles().filter(r=>r.status==='done').length;
  const known=items=>items.some(r=>r.status==='pending'||r.status==='done');
  const signProgress=()=>known(roles())?signed():'—';
  function signProgressButton(selected){
    const verify=selected.some(r=>r.signAction==='verify'),renew=selected.some(r=>r.signAction==='authorize');
    const hint=verify?'需验证':renew?'需授权':selected.some(r=>r.status==='error')?'待刷新':'';
    return button('page:sign','查看进度 '+signProgress()+'/'+selected.length+(hint?' · '+hint:''),
      hint?'whiteBtn signAttention':'whiteBtn');
  }
  const boardKey='lacr.community.boards.v1';
  let boardChoice=null,picked=new Set(),forumVisit='',forumAway=false;
  try{
    const saved=JSON.parse(localStorage.getItem(boardKey));
    if(Array.isArray(saved))boardChoice=new Set(saved);
  }catch{}
  const boardList=()=>account.forum?.boards||[];
  const boards=()=>boardChoice===null?boardList():boardList().filter(b=>boardChoice.has(b.key));
  const boardPaths={hk4e:'ys',hkrpg:'sr',nap:'zzz',hyg:'planet',bh3:'bh3',bh2:'bh2',wd:'wd',hna:'hna',dby:'dby'};
  function challengedBoard(){
    const forum=account.forum;
    if(forum?.state!=='challenge')return;
    if(forum.challengeBoard)return boards().find(b=>b.key===forum.challengeBoard);
    const matches=boards().filter(b=>b.code&&b.code===forum.code);
    if(matches.length===1)return matches[0];
  }
  // Only follow an actual visit to an official board, not unrelated focus changes.
  document.addEventListener('click',event=>{
    const link=event.target.closest?.('.forumLink[data-board]');
    if(!event.isTrusted||!link||panel||state.pane!=='sign'||!page.contains(link))return;
    forumVisit=link.dataset.board;forumAway=false;
  });
  function leaveForum(){if(forumVisit)forumAway=true}
  function forgetForum(){forumVisit='';forumAway=false}
  const forumDone=()=>boards().filter(b=>b.status==='done').length;
  function readForums(connect=false){
    if(busy()||!ready())return;
    const all=boardList(),chosen=boards();
    if(!chosen.length)return;
    forgetForum();
    const mask=all.length===chosen.length?'':':'+all.map(b=>chosen.includes(b)?'1':'0').join('');
    when.boards=Date.now();
    send((connect?'connectForum':'forums')+mask);
  }
  const boardMessage={
    login:'请用当前账号登录米游社。',
    identity:'无法核对通行证账号，请重新读取角色。',
    mismatch:'账号不一致，请用当前通行证账号登录米游社。',
    challenge:'请用当前账号在米游社 App 完成验证，再返回刷新。',
    limited:'操作频繁，请稍后刷新。',
    unavailable:'暂时无法查询打卡状态，请稍后刷新。',
    partial:'部分版块的打卡状态未知，请稍后刷新。',
    forbidden:'查询被拒绝，请在米游社 App 中检查账号后刷新。',
    network:'查询中断，部分版块状态未知。请稍后刷新。',
    newDay:'已过零点，请刷新今日打卡状态。'
  };
  const clock=ms=>new Date(ms).toLocaleTimeString('zh-CN',{hour:'2-digit',minute:'2-digit',hour12:false});
  function userFace(){
    if(!ready())return '<span class="avatar loggedOut">'+icon('user',26)+'</span>';
    const name=alias(),src=account.user?.photo;
    return src&&/^data:image\/(?:png|jpeg|webp|gif);base64,/.test(src)
      ?'<img class="avatar accountImage" alt="'+esc(name)+'" src="'+esc(src)+'">'
      :'<span class="avatar accountInitial" title="'+esc(name)+'">'+esc(Array.from(name)[0])+'</span>';
  }
  function syncFace(){
    const face=document.querySelector('.accountFace .avatar');
    if(face)face.outerHTML=userFace();
  }
  document.addEventListener('error',e=>{
    if(!e.target.matches?.('img.accountImage')||!account.user||e.target.src!==account.user.photo)return;
    account.user.photo=null;
    document.querySelectorAll('img.accountImage').forEach(node=>node.outerHTML=userFace());
  },true);
  function send(kind){
    if(busy())return;
    if(kind.startsWith('daily'))for(const r of roles()){
      if((r.fromCache||kind.startsWith('dailyMissing:'))&&dailyTarget(r,kind))r.cacheRequested=true;
    }
    input=kind;host.postMessage('mys:'+kind);
  }
  function setChosen(){
    // Only the selector's draft is prefilled. The host owns confirmed roles.
    const saved=roles();
    const draft=account.needsSelection&&!saved.length?account.roles:saved;
    chosen=new Set(draft.map(r=>r.index));
  }
  // The native host owns both account dialogs and every credential field.
  function loginMethods(){
    const retry=canResume()?'<div class="retryAccount">'+button('resumeRoles',icon('reload',16)+'重新读取角色','textBtn',off())+
      button('logout','退出登录','textBtn',off())+'</div>':'';
    return retry+'<div class="loginMethods" role="group" aria-label="米哈游账号登录">'+
      button('login',icon('qr',18)+'扫码登录','primary',off())+
      button('loginSms',icon('phone',18)+'手机验证码登录','whiteBtn',off())+
      '</div><p class="loginHint">扫码登录支持米游社小组件。短信登录以通行证网页授权为准。</p>';
  }
  function accountAccess(){
    if(ready())return row('manage','米哈游账号','已登录','user','',off());
    if(!account.smsAvailable)return row('login','米哈游账号','未登录','user','',off());
    return '<div class="accountAccess"><b>'+guestHeading()+'</b>'+loginMethods()+'</div>';
  }
  function menu(){
    resetForNewDay();
    const rowPage=(id,name,extra,mark)=>row('page:'+id,name,extra,mark,'',state.pane===id?'aria-current="page"':'');
    const status=ready()?[roles().length?'角色 '+signProgress()+'/'+roles().length:'',boards().length&&account.forum?.state==='ready'&&!boards().some(b=>b.status==='unknown'||b.status==='checking')?'社区 '+forumDone()+'/'+boards().length:''].filter(Boolean).join(' · '):'';
    const retry=canResume();
    const title=ready()?esc(alias()):guestHeading();
    const text=ready()?'米哈游账号　·　'+roles().length+' 个角色':retry?'重新读取角色':'使用米游社 App 扫码';
    const entry=account.smsAvailable&&!ready()?
      '<div class="guestMenu"><b>'+title+'</b>'+loginMethods()+'</div>':
      button(ready()?'manage':retry?'resumeRoles':'login',userFace()+'<span class="rText"><b>'+title+'</b><small>'+text+'</small></span>'+icon('right',18),'idBlock',off());
    return entry+
      '<div class="rule"></div>'+rowPage('events','动态活动','','calendar')+
      rowPage('draw','抽卡记录','','star')+rowPage('screenshots','游戏截图','','photo')+rowPage('sign','米游社签到',status,'signMark')+
      '<div class="rule"></div>'+row('prefs','设置','','settings');
  }
  function panelFor(type){
    switch(type){
      case 'account':return menu();
      case 'login':return scanCard();
      case 'logout':return dim('退出米哈游账号','将清除本机启动器里的登录状态和角色选择，不影响抽卡记录和游戏登录。',pair(ready()?'manage':'cancelLogout','取消','signOut','退出登录',busy()),'user');
      case 'manage':return title('米哈游账号')+'<div class="idBlock">'+userFace()+'<div><b>'+esc(alias())+'</b></div></div>'+
        group('角色与服务',row('roles','管理游戏角色',roles().length+' 个','game','用于动态活动和米游社签到。',off())+
          row('refreshRoles','重新读取角色',input==='roles'?'读取中':'','reload','',off())+dailyEntry())+
        group('隐私',toggle('mask','隐藏部分 UID',state.masked))+
        '<div class="panelFoot">'+button('logout','退出登录','secondary full',off())+'</div>';
      case 'forums':return title('选择社区版块')+'<div class="boardTools"><span>只提醒所选版块的打卡状态</span>'+
        button('allBoards',picked.size===boardList().length?'取消全选':'全选','textBtn')+'</div>'+
        '<div class="card libraryList">'+boardList().map(b=>
          button('chooseBoard:'+b.key,gameImg(b.key)+'<span class="rText">'+esc(b.title)+'</span>'+
          '<span class="box">'+(picked.has(b.key)?icon('check',16,2.6):'')+'</span>','row','role="checkbox" aria-checked="'+picked.has(b.key)+'"')
        ).join('')+'</div><div class="panelFoot">'+button('bindBoards',picked.size?'确认选择（'+picked.size+'）':'关闭社区提醒','primary full',off())+'</div>';
      case 'roles':return title('选择游戏角色')+'<div class="boardTools"><span>用于动态活动和一键签到</span>'+
        button('allRoles',chosen.size===account.roles.length?'取消全选':'全选','textBtn',off())+'</div>'+
        '<div class="card libraryList">'+account.roles.map(r=>{
          const on=chosen.has(r.index);
          return button('chooseRole:'+r.index,gameImg(r.g)+'<span class="rText">'+games[r.g].name+'<small>'+esc(r.nick)+' · '+esc(r.region)+'　'+maskId(r.uid)+'</small></span>'+
            '<span class="box">'+(on?icon('check',16,2.6):'')+'</span>','row','role="checkbox" aria-checked="'+on+'"');
        }).join('')+'</div>'+roleNotice()+
        '<div class="panelFoot">'+button('bindRoles','确认选择（'+chosen.size+'）','primary full',!chosen.size||busy()?'disabled':'')+'</div>';
      default:return null;
    }
  }
  function scanCard(){
    const status={
      loading:['正在获取二维码…','reload'],ready:['',''],scanned:['已扫码，请在手机上确认','phone'],
      expired:['二维码已过期','reload'],failed:['暂时无法获取二维码','qr'],waiting:['正在确认登录状态…','user'],
      web:['请在官方网页完成登录','out'],reading:['正在读取正式服角色…','user'],profile:['正在同步头像和昵称…','user']
    }[qrState];
    const retry=['failed','expired'].includes(qrState),reading=['reading','profile','web'].includes(qrState);
    return '<div class="modal qrModal passportCard">'+
      '<div class="scanHead"><h2>登录米哈游账号</h2><p>使用米游社 App 扫码</p></div>'+
      '<div class="scanMount '+qrState+'" role="status" aria-live="polite">'+
      (status[1]?icon(status[1],38):'')+'<span>'+status[0]+'</span>'+
      (retry?button('qrRefresh','刷新二维码','scanLink'):'')+'</div>'+
      '<div class="scanFoot"><div class="scanOrigin">'+icon('checkCircle',15)+'米哈游通行证 · user.mihoyo.com</div>'+
      '<div class="scanActions">'+(reading?'':button('qrWeb','其他登录方式','scanLink'))+
      (reading?'':['scanned','waiting'].includes(qrState)?button('qrConfirm','已确认，读取角色','scanLink'):retry?'':button('qrRefresh','刷新二维码','scanLink',qrState==='loading'?'disabled':''))+
      button('dismiss','取消','scanLink cancelScan')+'</div></div></div>';
  }
  function rememberOrigin(action){
    return panel==='account'||panel==='prefs'?
      {panel,pane:state.pane,action,top:layer.querySelector('.drawerScroll')?.scrollTop||0}:null;
  }
  function returnToOrigin(origin){
    if(!origin||state.pane!==origin.pane)return;
    show(origin.panel);
    const body=layer.querySelector('.drawerScroll');
    if(body)body.scrollTop=origin.top;
    const target=layer.querySelector('[data-do="'+origin.action+'"]:enabled')||layer.querySelector('[data-do=login]:enabled');
    target?.focus({preventScroll:true});
  }
  function login(kind){
    if(busy()||ready()||kind==='loginSms'&&!account.smsAvailable||kind==='loginWeb'&&!account.unifiedAvailable)return;
    loginOrigin=rememberOrigin(kind);
    document.querySelector('#toast')?.classList.remove('show');
    if(scanInput(kind)){
      qrState='loading';
      show('login');
    }else hide();
    send(kind);
    // Native login reports the previous session in progress snapshots. The
    // old expiry notice must not be mistaken for the new scan's result.
    if(!scanInput(kind)&&['daily','sign'].includes(state.pane))refresh();
    else if(!scanInput(kind))updateEventDaily();
  }
  function restoreLoginOrigin(result){
    const origin=loginOrigin;
    loginOrigin=null;
    if(ready()||panel||!['cancelled','accountSmsCancelled','dailyCancelled',
      'accountSmsUnavailable','dailyUnavailable','loginTimeout','network','expired','challenge','dailyMismatch','dailyChallenge',
      'dailyLimited','dailySessionExpired','roleAccess','roleReadCancelled','guest'].includes(result))return;
    returnToOrigin(origin);
  }
  function cancelScan(){
    if(scanInput(input))host.postMessage('qr:cancel');
  }
  const needsRead=r=>!r.noteError&&(r.fromCache||!r.note&&!r.basics);
  const dailyTarget=(r,kind=input)=>r.selected&&(kind==='daily'||kind==='daily:'+r.index||kind==='daily:'+r.g||
    (kind==='dailyMissing'||kind==='dailyMissing:'+r.g)&&needsRead(r));
  const eventRoles=()=>roles().filter(r=>r.g===state.eventGame);
  const connecting=kind=>kind==='connectDaily'||kind.startsWith('connectDaily:');
  let dailyFocus='';
  function dailyAction(v){
    const embedded=state.pane==='events',selected=embedded?eventRoles():roles();
    if(panel||!embedded&&state.pane!=='daily'||!ready()||!selected.length)return;
    if(v!==undefined&&!selected.some(r=>String(r.index)===v))return;
    const suffix=v===undefined?'':':'+v;
    dailyFocus=document.activeElement?.dataset?.do==='reloadDaily'+suffix?'reloadDaily'+suffix:'';
    when.daily=Date.now();
    send(embedded&&!suffix?'daily:'+state.eventGame:'daily'+suffix);
    if(embedded)updateEventDaily();
  }
  function action(a,v,trusted){
    if(a==='logout'&&!ready()){
      if(!canResume()||busy())return true;
      logoutOrigin=rememberOrigin(a);
      show('logout');
      return true;
    }
    // Escape uses the launcher's usual logout -> manage route. A guest
    // recovering a session has no account-management page to return to.
    if(a==='cancelLogout'||a==='manage'&&!ready()){
      if(panel==='logout'){
        hide();
        returnToOrigin(logoutOrigin);
        logoutOrigin=null;
      }
      return true;
    }
    if(authInput(a)){
      if((trusted||window.lacrDesktop.inspect)&&v===undefined)login(a);
      return true;
    }
    if(['qrConfirm','qrRefresh','qrWeb'].includes(a)){
      if((!trusted&&!window.lacrDesktop.inspect)||panel!=='login'||!scanInput(input))return true;
      const kind=({qrConfirm:'confirm',qrRefresh:'refresh',qrWeb:'web'})[a];
      qrState=kind==='refresh'?'loading':kind==='web'?'web':'reading';
      host.postMessage('qr:'+kind);
      refresh(true);
      return true;
    }
    if(['forums','chooseBoard','allBoards','bindBoards','connectForum','readForums'].includes(a)){
      if((!trusted&&!window.lacrDesktop.inspect)||busy()||!ready())return true;
      if(a==='forums'){
        picked=new Set(boards().map(b=>b.key));show('forums');return true;
      }
      if(['chooseBoard','allBoards','bindBoards'].includes(a)){
        if(panel!=='forums')return true;
        if(a==='chooseBoard'&&boardList().some(b=>b.key===v)){flip(picked,v);refresh(true)}
        if(a==='allBoards'){picked=picked.size===boardList().length?new Set():new Set(boardList().map(b=>b.key));refresh(true)}
        if(a==='bindBoards'){
          forgetForum();
          boardChoice=new Set(picked);
          try{localStorage.setItem(boardKey,JSON.stringify([...boardChoice]))}catch{notify('本次更改只在当前窗口有效')}
          hide();refresh();
          if(state.pane==='sign'&&(account.forum?.state==='unknown'||
            account.forum?.state==='ready'&&boards().some(b=>b.status==='unknown')))readForums();
        }
        return true;
      }
      if(state.pane!=='sign'||panel)return true;
      readForums(a==='connectForum');
      return true;
    }
    if(a==='connectDaily'){
      if(!trusted||v!==undefined||busy()||!ready()||!roles().some(needsAuthorization))return true;
      const embedded=!panel&&state.pane==='events';
      if(embedded?!eventRoles().some(needsAuthorization):panel!=='manage'&&(panel||state.pane!=='daily'))return true;
      dailyFocus=!panel&&document.activeElement?.dataset?.do===a?a:'';
      send(embedded?a+':'+state.eventGame:a);
      if(embedded)updateEventDaily();
      return true;
    }
    if(a==='renewAccount'){
      if(trusted&&v===undefined&&!panel&&state.pane==='sign'&&ready()&&!busy()&&
        roles().some(r=>r.signAction==='authorize'))send(a);
      return true;
    }
    if(a==='roles'){if(ready()&&!busy()){setChosen();show('roles')}return true}
    if(a==='chooseRole'||a==='allRoles'){
      if(panel!=='roles'||busy())return true;
      if(a==='allRoles')chosen=chosen.size===account.roles.length?new Set():new Set(account.roles.map(r=>r.index));
      else if(account.roles.some(r=>String(r.index)===v))flip(chosen,Number(v));
      refresh(true);return true;
    }
    if(!['signOut','refreshRoles','bindRoles','sign','signAll','readSigns','readSign','reloadDaily','verifyDaily','resumeRoles'].includes(a))return false;
    if(!trusted&&!window.lacrDesktop.inspect||busy())return true;
    if(a==='signOut'&&panel==='logout'){logoutOrigin=null;hide();send('out')}
    if(a==='refreshRoles'||a==='resumeRoles'){
      manualRoleRead=true;
      loginOrigin=a==='resumeRoles'?rememberOrigin(a):null;
      if(loginOrigin)hide();
      send('roles');
    }
    if(a==='bindRoles'&&panel==='roles'&&chosen.size)send('select:'+account.roles.map(r=>chosen.has(r.index)?1:0).join(''));
    if(a==='sign'||a==='signAll'||a==='readSign'||a==='readSigns'){
      if(!ready()||panel||!roles().length)return true;
      if(state.pane!=='sign'&&!(state.pane==='daily'&&a==='signAll'))return true;
      const target=roles().find(r=>String(r.index)===v);
      if(a==='sign'&&target?.status==='pending'&&!target.signAction)send('sign:'+v);
      if(a==='signAll'&&v===undefined&&roles().some(r=>r.status!=='done'))send('sign');
      if(a==='readSign'&&target)send('read:'+v);
      if(a==='readSigns'&&v===undefined)send('read');
    }
    if(a==='reloadDaily'||a==='verifyDaily'&&roles().some(r=>r.noteAction==='verify'&&String(r.index)===v))dailyAction(v);
    return true;
  }
  function autoload(){
    if(!window.lacrGames.initialized||busy()||loading)return;
    if(account.remembered&&!tried&&!ready()&&!account.expired){tried=true;send('roles');return}
    if(panel||!['sign','daily','events'].includes(state.pane))return;
    if(!ready())return;
    if(state.pane==='events'){
      if(page.querySelector('.eventDaily')&&eventRoles().some(r=>needsRead(r)&&!r.cacheRequested)){
        send('dailyMissing:'+state.eventGame);
        updateEventDaily();
      }
      return;
    }
    if(state.pane==='sign'){
      if(forumAway&&forumVisit&&!document.hidden){
        const pending=boards().some(b=>b.key===forumVisit&&b.status==='pending')||challengedBoard()?.key===forumVisit;
        forgetForum();
        if(pending){readForums();return}
      }
      if(roles().some(r=>r.status==='unknown')&&Date.now()-when.sign>30000){when.sign=Date.now();send('read');return}
      if(account.forum?.state==='unknown'&&Date.now()-(when.boards||0)>30000)readForums();
    }
    if(state.pane==='daily'&&Date.now()-when.daily>30000){
      const selected=roles(),missing=selected.filter(r=>needsRead(r)&&!r.cacheRequested);
      if(!missing.length)return;
      when.daily=Date.now();
      send(missing.length===selected.length?'daily':'dailyMissing');
    }
  }
  const sameRole=(a,b)=>a.g===b.g&&a.uid===b.uid&&a.region===b.region;
  function dailyScroll(data){
    if(state.pane!=='daily'||!ready()||!data.logged||data.expired||!Array.isArray(data.roles)||
      data.accountRevision!==account.accountRevision)return 0;
    const before=roles(),after=data.roles.filter(r=>r.selected);
    if(before.length!==after.length||before.some((r,i)=>!sameRole(r,after[i])))return 0;
    return page.querySelector('.dailyPage')?.scrollTop||0;
  }
  function receive(data){
    if(data?.type==='accountDialog'){
      if(typeof data.visible==='boolean'){
        if(data.owner==='wish')wishDialog=data.visible;
        else if(wishDialog)return;
        nativeDialog(data.visible);
      }
      return;
    }
    if(data?.type==='ledger'&&wishDialog&&data.result!=='busy'){
      wishDialog=false;
      nativeDialog(false);
    }
    if(data?.type==='qr'){
      if(scanInput(input)&&panel==='login'&&qrState!==data.state){qrState=data.state;refresh(true)}
      return;
    }
    if(data?.type!=='mys')return;
    if(Number.isInteger(data.accountRevision)&&data.accountRevision<account.accountRevision)return;
    // A terminal reply releases the launcher even if a closing notification
    // was lost during native startup, cancellation or failure.
    if(dialogShade&&!wishDialog&&!data.busy&&!['state','progress','busy'].includes(data.result))nativeDialog(false);
    const last=input,next={...account,...data};
    const manualReply=last==='roles'&&manualRoleRead;
    // Recovery can finish on the home page before a service view opens.
    // Distinguish a blocked role read from a failed login or note refresh.
    const readingRoles=last==='roles'||authInput(last)&&next.canRetryRoles&&!account.canRetryRoles;
    const roleFailure=readingRoles&&({
      challenge:'请先在米游社完成验证',
      dailyLimited:'读取角色过于频繁，请稍后再试',
      dailyUnavailable:'角色服务暂不可用，请稍后再试'
    })[data.result];
    const signingOut=data.result==='out'||data.result==='outIncomplete';
    if(signingOut)Object.assign(next,{logged:false,expired:false,remembered:false,canRetryRoles:false,
      partial:false,needsSelection:false,forum:null,unified:false});
    // Confirming a login and authorizing role reads are separate decisions.
    // Keep the denial for this session when an unrelated state snapshot arrives.
    if(signingOut||next.expired||!next.canRetryRoles||data.result==='ready'||data.result==='empty'){
      roleReadIssue='';
    }else if(data.result==='roleAccess'){
      const code=data.roleCode;
      roleReadIssue=data.canRetryRoles===true?noRoleAccess+
        (Number.isInteger(code)&&code!==0&&Math.abs(code)<=999999?'（错误码 '+code+'）':''):'';
    }else if(data.result==='roleReadCancelled'){
      roleReadIssue=readCancelled;
    }else if(roleFailure){
      roleReadIssue=roleFailure;
    }else if((authInput(last)||last==='roles')&&['network','loginTimeout','challenge'].includes(data.result)){
      roleReadIssue='';
    }
    const dailyTop=dailyScroll(next);
    if(!next.logged||next.expired){
      next.roles=[];next.user=null;next.dailyAuth=undefined;next.widgets=[];dailyFocus='';noteChoices.clear();forgetForum();
    }else{
      // A matching role is not proof that the account stayed the same.
      const changedRoles=next.accountRevision!==account.accountRevision||
        ['ready','empty'].includes(data.result)&&!account.roles.some(old=>next.roles.some(r=>sameRole(r,old)));
      if(authInput(last)||changedRoles){noteChoices.clear();forgetForum()}
      else for(const [g,key] of noteChoices){
        if(!next.roles.some(r=>r.selected&&r.g===g&&(key==='widget'||noteKey(r)===key)))noteChoices.delete(g);
      }
      next.user=data.user||(authInput(last)||changedRoles?null:account.user);
      if(Array.isArray(data.roles)||authInput(last)){
        next.dailyAuth=data.dailyAuth;
        next.widgets=data.widgets||[];
      }else if(data.result==='network'&&Array.isArray(next.widgets)){
        const failedGames=new Set(roles().filter(r=>dailyTarget(r,last)).map(r=>r.g));
        next.widgets=next.widgets.map(w=>failedGames.has(w.game)?{...w,fromCache:true}:w);
      }
      // A host transport failure can be just {result:'network',busy:false}.
      // Keep the local failure attached to that reading across unrelated replies.
      if(!authInput(last)&&!changedRoles&&account.day===next.day)for(const r of next.roles){
        const prior=account.roles.find(old=>sameRole(r,old));
        // Re-rendering an unchanged snapshot must not start another refresh.
        const sameReading=prior&&prior.at===r.at&&prior.fromCache===r.fromCache;
        if(sameReading&&prior.cacheRequested)r.cacheRequested=true;
        // A widget-only role has no timestamp of its own. A new widget can
        // clear a transport failure without changing the role snapshot.
        const transportFailure=data.result==='network'&&!Array.isArray(data.roles)&&dailyTarget(r,last);
        if(!transportFailure&&r.noteError&&(!r.defaultWidgetOnly||next.widgets?.some(w=>w.game===r.g&&!w.fromCache)))continue;
        if(transportFailure||(sameReading&&prior.localReadError)||(data.result==='network'&&dailyTarget(r,last))){
          r.noteError='本次读取失败，请检查网络后刷新';r.defaultWidgetOnly=false;r.localReadError=true;
        }
      }
    }
    const faceChanged=account.user!==next.user||account.expired!==next.expired||account.logged!==next.logged;
    account=next;
    state.logged=ready();state.expired=account.expired;
    if(!data.busy){
      input='';manualRoleRead=false;
      if(canResume()&&(authInput(last)||last==='roles'||data.result==='roleReadCancelled'||data.result==='roleAccess'))tried=true;
      // Start the auto-read delay after the user has finished with the
      // official page. Taking time to scan must not trigger a second fetch.
      if(connecting(last)){
        when.daily=Date.now();
        // Closing account management should not trigger unrelated queries.
        if(state.pane==='sign')when.sign=when.boards=when.daily;
      }else if(last.startsWith('daily'))when.daily=Date.now();
      if(last==='read'||last.startsWith('read:')||last.startsWith('sign')||last==='renewAccount'){
        // A blocked batch can leave other roles unknown. Returning to the
        // page must not turn those rows into a retry of the blocked request.
        when.sign=['challenge','signLimited','signForbidden','signAccess'].includes(data.result)?Infinity:Date.now();
      }
      if(last==='renewAccount'&&data.result==='accountRenewed'&&ready()&&!panel&&state.pane==='sign'&&roles().length)send('read');
    }
    if(faceChanged)syncFace();
    if(data.result==='busy'||data.result==='progress'&&authInput(last))return;
    if(authInput(last)&&!data.busy&&panel==='login')hide();
    const message=roleFailure||({loginTimeout:'读取角色超时，请检查网络后重试',network:'未能连接米游社，请稍后重试',challenge:'请在米游社完成验证，再返回刷新',
      signLimited:'操作频繁，已停止签到。请稍后刷新状态',
      signForbidden:'签到请求被拒绝，请在米游社确认后刷新状态',
      signAccess:'签到授权失效，请在签到页更新',
      cancelled:authInput(last)||connecting(last)||last==='renewAccount'?'已取消登录':'已取消操作',
      accountRenewed:'登录授权已更新',accountSmsCancelled:'已取消手机验证码登录',
      accountSmsUnavailable:'无法打开米哈游通行证登录页，请稍后重试',
      dailyConnected:'登录授权已更新',dailyCancelled:'已取消更新授权',
      dailySessionExpired:ready()?'登录仍有效，请更新便笺授权':'便笺授权不可用，请重新登录',dailyLimited:'登录过于频繁，请稍后再试',
      dailyNoData:'已登录，未获取到最新便笺',dailySomeData:data.result==='dailySomeData'&&partialDailyNotice(last.split(':')[1]),
      dailyChallenge:'请在米游社 App 完成验证，再返回刷新',
      dailyMismatch:'账号不一致，请用当前账号重新扫码',dailyUnavailable:'无法更新登录授权，请稍后重试',
      empty:account.partial?'部分角色未能读取，请稍后重试':'未找到已绑定的国服正式服角色',
      roleAccess:roleReadIssue||noRoleAccess,roleReadCancelled:readCancelled,
      expired:account.expired?'上次登录已失效，请重新登录':'未能确认角色读取权限，请重新读取角色',
      selected:state.pane==='sign'?'':'已保存角色选择',selectedTemporary:'选择已生效，读完全部角色后才能保存',
      unselected:connecting(last)?'请先选择原神、星穹铁道或绝区零的角色':'请先选择角色',
      out:'已退出登录',outIncomplete:'已退出登录，本机部分登录信息未清除',guest:'请先登录米哈游账号'})[data.result];
    loading=true;
    if(data.result==='ready'||data.result==='empty')when={sign:0,daily:0,boards:0};
    if(data.result==='ready'){
      const firstChoice=account.needsSelection??(account.roles.length>1);
      const fromLogin=authInput(last)||manualReply&&loginOrigin;
      if(fromLogin&&firstChoice||!roles().length&&panel==='manage'){setChosen();show('roles')}
      else if(panel==='roles')setChosen();
    }
    if(data.result==='selected'||data.result==='selectedTemporary'){hide();when={sign:0,daily:0}}
    if(signingOut){
      hide();loginOrigin=logoutOrigin=null;tried=data.result==='outIncomplete';chosen.clear();picked.clear();boardChoice=null;forgetForum();
      try{localStorage.removeItem(boardKey)}catch{}
      when={sign:0,daily:0};
    }
    if(data.result==='updated'&&last.startsWith('sign')&&roles().some(r=>r.error))notify('部分角色签到失败，请检查状态');
    const saveWarning=!data.busy&&ready()&&data.roleSaveFailed&&
      (data.result==='selectedTemporary'&&!account.partial||
        ['ready','selected','accountRenewed','dailyConnected','dailySomeData','dailyNoData'].includes(data.result));
    const loginWarning=data.rememberFailed&&!data.busy&&ready()&&(authInput(last)||connecting(last)||last==='renewAccount');
    if(saveWarning||loginWarning){
      const warnings=[saveWarning?'角色仍可使用，本次选择未保存':'',loginWarning?'本机未能保存登录状态':''];
      if(data.result==='dailySomeData'||data.result==='dailyNoData')warnings.unshift(message);
      notify(warnings.filter(Boolean).join('。'));
    }else if(message&&(last!=='roles'||manualReply||panel||['sign','daily'].includes(state.pane)))notify(message);
    if(state.pane==='events'){
      updateEventDaily();
      if(['account','roles','manage','login','prefs'].includes(panel))refresh(true);
    }else if(['sign','daily'].includes(state.pane)||['account','roles','manage','login','forums','prefs'].includes(panel)||authInput(last)||last==='out'){
      const offsets=[...page.querySelectorAll('.checkRows')].map(el=>el.scrollTop);
      refresh();
      page.querySelectorAll('.checkRows').forEach((el,i)=>{el.scrollTop=offsets[i]||0});
      if(dailyTop)page.querySelector('.dailyPage')?.scrollTo(0,dailyTop);
    }
    if((authInput(last)||manualReply)&&!data.busy)restoreLoginOrigin(data.result);
    loading=false;
    if(!data.busy&&dailyFocus){
      if(state.pane==='daily'&&!panel&&document.activeElement===document.body){
        const target=page.querySelector('[data-do="'+dailyFocus+'"]')||
          page.querySelector('[data-do="reloadDaily"]');
        target?.focus({preventScroll:true});
      }
      dailyFocus='';
    }
    if(!data.busy&&(['state','ready','selected','selectedTemporary','empty','updated'].includes(data.result)||
      state.pane==='events'&&data.result==='dailyPartial'))autoload();
  }
  function guest(mark){
    const loading=busy();
    if(ready()&&account.roles.length&&!roles().length)
      return '<div class="signPage">'+empty(mark,'尚未选择角色','所选角色用于动态活动和签到。','roles','选择角色')+roleNotice()+'</div>';
    const retry=ready()||canResume();
    const label=!ready()||loading?guestHeading():account.partial?'部分角色未能读取':'未找到正式服角色';
    const note=loading&&authInput(input)?'请在登录窗口完成验证。':!loading&&roleReadIssue?'请重试或切换登录方式。':
      ready()&&!account.partial?'请在米游社绑定国服正式服角色，再返回刷新。':retry&&!loading?'请检查网络后重新读取。':'';
    if(account.smsAvailable&&(!loading||authInput(input))&&!ready())
      return '<div class="signPage"><section class="empty guestLogin"><span>'+icon(mark,42,1.5)+'</span><h2>'+label+'</h2>'+
        (note?'<p>'+note+'</p>':'')+loginMethods()+'</section></div>';
    if(!loading&&!retry&&!account.expired&&!roleReadIssue&&state.pane==='events')
      return '<div class="signPage"><section class="empty">'+button('login','登录米哈游账号','primary')+'</section></div>';
    return '<div class="signPage">'+empty(mark,label,note,loading?'busy':retry?'resumeRoles':'login',
      loading?'正在读取…':retry?'重新读取':'登录米哈游账号')+'</div>';
  }
  function checkin(){
    resetForNewDay();
    if(!ready())return guest('calendar');
    const done=signed(),n=roles().length,all=n>0&&done===n;
    const list=roles().map(r=>{
      const ok=r.status==='done',ing=r.status==='loading',pending=r.status==='pending';
      const user=esc(r.nick)+' · '+esc(r.region)+'　'+maskId(r.uid);
      const verify=!ok&&!ing&&r.signAction==='verify',authorize=!ok&&!ing&&r.signAction==='authorize';
      const label=ok?icon('check',17)+'已签到':ing?'处理中':verify?'验证后刷新':authorize?'更新授权':pending?'签到':'刷新状态';
      const action=authorize?'renewAccount':(!verify&&(pending||ok)?'sign:':'readSign:')+r.index;
      const path=verify?'<p class="roleHelp">米游社 App → '+esc(games[r.g].name)+' → 游戏签到，按提示完成验证。</p>':
        authorize?'<p class="roleHelp">'+upgradeHint+'</p>':'';
      return `<div class="role">${gameImg(r.g)}<div class="roleText"><b>${games[r.g].name}</b><span title="${user}">${user}</span>
       ${r.error?'<span class="error" title="'+esc(r.error)+'">'+esc(r.error)+'</span>':''}${path}</div><div class="days">${r.days==null?'':'本月 '+r.days+' 天'}</div>
       ${button(action,label,'signOne'+(ok?' done':''),ok||busy()?'disabled':'')}</div>`
    }).join('');
    const forum=account.forum?.state||'unknown',items=boards(),count=forumDone();
    const connect=['login','mismatch'].includes(forum),identify=forum==='identity';
    const challenge=challengedBoard();
    const guide=challenge&&Object.hasOwn(boardPaths,challenge.key)?
      '在米游社 App 打开「<a class="forumLink" data-board="'+challenge.key+'" href="https://www.miyoushe.com/'+boardPaths[challenge.key]+
      '/" target="_blank" rel="noopener noreferrer">'+esc(challenge.title)+'版块'+icon('out',14)+'</a>」，按提示完成验证。':boardMessage[forum];
    const note=items.length?(guide||'')+(account.forum?.code?'（'+esc(account.forum.code)+'）':''):'';
    const signActions=button('signAll',all?'已完成':input.startsWith('sign')?'签到中…':'一键签到','primary',all||busy()||!n?'disabled':'');
    const forumAction=!items.length?'':button(connect?'connectForum':identify?'refreshRoles':'readForums',
      connect?(forum==='mismatch'?'切换账号':'连接米游社'):identify?'读取角色':input.startsWith('forums')?'查询中…':forum==='challenge'?'验证后刷新':'刷新版块','primary',off());
    const entry=b=>{
      let status;
      if(b.status==='done')status='<span class="boardStatus done">'+icon('check',17)+'已打卡</span>';
      else if(b.status==='pending'&&Object.hasOwn(boardPaths,b.key)){
        const path=boardPaths[b.key];
        status='<a href="https://www.miyoushe.com/'+path+'/" class="boardStatus forumLink" data-board="'+esc(b.key)+'" target="_blank" rel="noopener noreferrer" title="前往米游社" aria-label="'+esc(b.title)+'今日未打卡，前往米游社">未打卡'+icon('out',15)+'</a>';
      }else status=b.status==='checking'?'<span class="boardStatus">查询中</span>':'<span class="boardStatus unknown">未确认</span>';
      return '<div class="boardRow">'+gameImg(b.key)+'<div class="roleText"><b>'+esc(b.title)+'</b>'+
        (b.code?'<span class="error">'+esc(b.code)+'</span>':'')+'</div>'+status+'</div>';
    };
    const heading=(title,num,total,actions)=>`<div class="checkHead"><div><h2>${title}</h2><span aria-live="polite">${num??'—'} / ${total}</span></div>${actions}</div>
      <div class="track"><i style="width:${total&&num!=null?num/total*100:0}%"></i></div>`;
    const missing=account.roles.length?
      empty('game','尚未选择角色','请选择要签到的游戏角色。','roles','选择角色'):
      empty('game',account.partial?'部分角色未能读取':'暂无正式服角色','仍可查看社区打卡状态。','resumeRoles','重新读取');
    return `<div class="signPage signHub"><div class="signIntro"><div>${userFace()}<div><h1>米游社签到</h1>${button('manage','<span>'+esc(alias())+'</span>'+icon('down',14),'who','title="管理账号"')}</div></div>
      <div class="serviceActs">${n?button('roles','管理角色','whiteBtn',off()):''}${button('readSigns',icon('reload',17)+(input==='read'?'刷新中…':'刷新签到状态'),'whiteBtn',busy()||!n?'disabled':'')}</div></div>${roleNotice()}
      <div class="checkBody">
        <section class="roleList">${heading('游戏签到',known(roles())?done:null,n,signActions)}
          <div class="checkRows roleRows">${list||missing}</div></section>
        <section class="roleList forumList">${heading('社区打卡',known(items)?count:null,items.length,'<div class="forumActions">'+button('forums',icon('tune',19),'glyph','aria-label="选择社区版块" title="选择社区版块" '+off())+forumAction+'</div>')}
          ${note?'<p class="boardNotice" role="status">'+note+'</p>':''}
          <div class="checkRows boardRows">${items.map(entry).join('')||'<p class="boardEmpty">社区提醒已关闭。可在右上角重新选择版块。</p>'}</div></section>
      </div><div class="foot">${icon('info',16)}刷新状态不会提交签到。点击「未打卡」前往米游社，返回后自动刷新所选版块。</div></div>`;
  }

  // img() maps desktop WebP files to the active home poster. Daily cards have
  // dedicated embedded covers and must also work before visiting each game.
  const dailyCover=g=>'<img class="art" alt="" src="assets/day-'+esc(g)+'.webp" draggable="false">';
  function dailyStatus(text,r){
    const code=text.match(/（(?:错误码 -?\d+|HTTP \d{3})）$/u);
    const status='<p class="noteMessage" role="status">'+(code?
      esc(text.slice(0,-code[0].length))+'<span class="noteCode">'+esc(code[0])+'</span>':esc(text))+'</p>';
    if(r.noteAction==='verify'){
      const hint='<p class="noteMessage">米游社 App → '+esc(games[r.g].name)+' → 战绩，选择对应角色并按提示验证。</p>';
      return '<div class="notePrompt">'+status+hint+button('verifyDaily:'+r.index,'验证后刷新','noteRecord',off())+'</div>';
    }
    if(!needsAuthorization(r))return status;
    const action=button('connectDaily',connecting(input)?'正在更新…':'更新登录授权','noteRecord',
      'aria-label="更新登录授权，'+esc(games[r.g].name)+'" '+off());
    return '<div class="notePrompt">'+status+'<p class="noteMessage">'+upgradeHint+'</p>'+action+'</div>';
  }
  const hasCurrent=d=>Number.isSafeInteger(d.current)&&d.current>=0;
  const hasLimit=d=>Number.isSafeInteger(d.max)&&d.max>0;
  const partialNote=d=>d&&(!hasCurrent(d)||!hasLimit(d));
  function dailyContent(r,embedded=false){
    const d=r.note,b=r.basics;
    if(!d&&!b)return '';
    const rows='<div class="noteRows">'+(b||d).rows.map(([l,t])=>{
      const unknownLevel=r.g==='hyg'&&l==='角色等级'&&!(Number(t)>0);
      return '<div><span>'+esc(l)+'</span><b>'+(unknownLevel?'—':esc(t))+'</b></div>';
    }).join('')+'</div>';
    const prior=(r.fromCache||r.noteError)?(r.at?'上次更新 '+clock(r.at):'上次数据'):'';
    if(b)return '<div class="roleBasics noteMessage"><b>角色基础资料</b>暂无实时体力数据'+(prior?'<br>'+prior:'')+'</div>'+rows;
    const label=esc(d.label),source=r.defaultWidget?(prior?'上次数据':'读取于 '+clock(r.at)):
      d.widget?(prior?'米游社小组件':'实时小组件'):partialNote(d)?'部分便笺':'完整便笺';
    if(partialNote(d)){
      const amount=hasCurrent(d)?label+' '+d.current:hasLimit(d)?label+'上限 '+d.max:'';
      const missing=hasCurrent(d)?label+'上限':hasLimit(d)?'当前'+label:label+'数据';
      return '<div class="notePartial noteMessage">'+(amount?'<b>'+amount+'</b>':'')+'米游社未返回'+missing+
        (source?'<br>'+source:'')+(prior?'<br>'+prior:'')+'</div>'+rows;
    }
    const overCap=r.g==='bh3'&&d.current>d.max;
    const details=[];
    if(source&&(!embedded||r.defaultWidget||d.widget))details.push(source);
    if(overCap)details.push('自然恢复上限 '+d.max);
    if(prior)details.push(prior);
    else if(!overCap&&!r.noteError){
      if(d.current>=d.max)details.push('已满');
      else if(d.seconds&&r.at)details.push('回满时间 '+new Date(r.at+d.seconds*1000).toLocaleString('zh-CN',{month:'numeric',day:'numeric',hour:'2-digit',minute:'2-digit'}));
      else details.push('暂无恢复时间');
    }
    return `<div class="power"${embedded&&source?' title="'+esc(source)+'"':''}><div>${label}<strong>${d.current}${overCap?'':'<small> / '+d.max+'</small>'}</strong></div>
      <div class="track"><i style="width:${Math.min(100,d.current*100/d.max)}%"></i></div>
      ${details.length?'<span>'+icon(overCap?'info':'clock',15)+details.join(' · ')+'</span>':''}</div>${rows}`;
  }
  // A default widget has no verified role identity. Keep it out of account.roles,
  // including the selection, check-in count, auto-refresh and role cache.
  function dailyCards(selected,embedded=false){
    const cards=selected.slice();
    if(!Array.isArray(account.widgets)||account.dailyAuth==='mismatch')return cards;
    const seen=new Set();
    for(const w of account.widgets){
      if(!w||!['hk4e','hkrpg','nap'].includes(w.game)||seen.has(w.game)||
        !Array.isArray(w.note?.rows)||!Number.isSafeInteger(w.at)||w.at<=0)continue;
      const matching=selected.filter(r=>r.g===w.game);
      if(!matching.length)continue;
      seen.add(w.game);
      const card={defaultWidget:true,g:w.game,note:w.note,at:w.at,fromCache:w.fromCache,issues:[]};
      cards.splice(cards.indexOf(matching.at(-1))+1,0,card);
      for(const r of matching){
        // Only the visual shell is shared. A verified reading (even a cached
        // one) stays on its own card; a failure belongs to the selected role.
        if(r.note||r.basics)continue;
        const fallback=r.defaultWidgetOnly&&!w.fromCache;
        if(needsAuthorization(r)||r.noteAction==='verify'||r.noteError&&!fallback||
            matching.length>1&&(!fallback||embedded))card.issues.push(r);
        else if(matching.length===1){
          card.index=r.index;
          card.readDetail=r.noteError;
        }
        cards.splice(cards.indexOf(r),1);
      }
    }
    return cards;
  }
  function noteIdentity(r){
    return '<span class="noteIdentity">'+(r.defaultWidget?'米游社小组件 · 默认角色':
      '<bdi dir="auto">'+esc(r.nick)+'</bdi><bdi dir="ltr">'+esc(maskId(r.uid))+'</bdi>')+'</span>';
  }
  function noteReload(r){
    if(r.index===undefined)return '';
    const retry=r.defaultWidget?'重新读取'+games[r.g].name+'动态':'刷新'+games[r.g].name+'（'+r.nick+'）的便笺';
    const hint=r.defaultWidget?'重新读取此游戏':'仅刷新此角色';
    const detail=r.readDetail?esc(r.readDetail):'';
    return button('reloadDaily:'+r.index,icon('reload',18),'noteReload',
      'aria-label="'+esc(retry)+'" title="'+hint+(detail?' · '+detail:'')+'" '+
      (detail?'aria-description="'+detail+'" ':'')+off());
  }
  function noteStatus(r){
    const pending=dailyTarget(r)?(r.g==='hyg'?'正在读取角色基础资料…':'正在读取实时便笺…'):'尚未读取，请点「刷新」';
    return dailyStatus(r.noteError||pending,r);
  }
  function dailyCard(r,embedded=false,hidden=false,issue=-1){
    const content=dailyContent(r,embedded);
    const reading='<div class="noteImg">'+(embedded?'':dailyCover(r.g))+noteReload(r)+
      '<div class="noteName">'+(embedded?'':'<b>'+games[r.g].name+'</b>')+noteIdentity(r)+'</div></div>'+
      content+(r.noteError||!content?noteStatus(r):'');
    const grouped=r.issues?.length>0;
    const separate=embedded&&r.issues?.length>1;
    const body=grouped?'<section class="defaultWidget"'+(separate&&issue!==-1?' hidden':'')+'>'+reading+'</section>'+
      r.issues.map((role,i)=>'<section class="noteRoleIssue"'+(separate&&issue!==i?' hidden':'')+'>'+noteIdentity(role)+noteReload(role)+
        noteStatus(role)+'</section>').join(''):reading;
    const actions=embedded?'':'<div class="noteBottom">'+button('events:'+r.g,'查看活动'+icon('right',14),'textBtn')+
      button('playGame:'+r.g,esc(window.lacrGames.playLabel?.(r.g)||'启动游戏')+icon('arrow',16),'textBtn',
        window.lacrGames.playAttributes?.(r.g)??(window.lacrGames.playDisabled?.(r.g)?'disabled':''))+'</div>';
    return '<article class="note '+r.g+(grouped?' groupedWidget':r.defaultWidget?' defaultWidget':'')+'"'+(hidden?' hidden':'')+'>'+body+actions+'</article>';
  }
  // This only changes the visible note, never the host's selected roles.
  // Remember an identity instead of its transient position in a response.
  const noteChoices=new Map();
  const noteKey=r=>r.defaultWidget?'widget':JSON.stringify([r.g,r.region,r.uid]);
  function noteOptions(cards){
    return cards.flatMap((r,card)=>[{role:r,card,issue:-1},...(r.issues?.length>1?
      r.issues.map((role,issue)=>({role,card,issue})):[])]);
  }
  function noteSelector(options,active){
    if(options.length<2)return '';
    const labels=options.map(({role:r})=>r.defaultWidget?'默认角色（米游社小组件）':
      [r.nick,r.region,maskId(r.uid)].filter(Boolean).join(' · '));
    return '<label class="notePicker"><span aria-hidden="true">切换角色'+icon('down',14)+'</span>'+
      '<select class="noteChoice" aria-label="切换角色" title="切换角色">'+
      labels.map((label,i)=>{
        const group=options.filter((_,j)=>labels[j]===label);
        const ordinal=1+group.filter(x=>noteKey(x.role)<noteKey(options[i].role)).length;
        return '<option value="'+i+'"'+(i===active?' selected':'')+'>'+
          (group.length>1?'#'+ordinal+' ':'')+esc(label)+'</option>';
      }).join('')+'</select></label>';
  }
  document.addEventListener('change',({target})=>{
    if(state.pane!=='events'||panel||!ready()||!target.matches?.('.eventDailyHead select.noteChoice')||
      !page.contains(target))return;
    const next=noteOptions(dailyCards(eventRoles(),true))[target.selectedIndex];
    if(!next)return;
    const area=target.closest('.eventDaily'),notes=area.querySelectorAll('.eventDailyBody>.note');
    if(!notes[next.card])return;
    noteChoices.set(state.eventGame,noteKey(next.role));
    notes.forEach((n,i)=>n.hidden=i!==next.card);
    const current=notes[next.card],issues=current.querySelectorAll('.noteRoleIssue');
    if(issues.length>1){
      current.querySelector('.defaultWidget').hidden=next.issue!==-1;
      issues.forEach((n,i)=>n.hidden=i!==next.issue);
    }
    area.querySelector('.eventDailyBody').scrollTop=0;
  });
  function eventDaily(g){
    resetForNewDay();
    const selected=roles().filter(r=>r.g===g);
    const manage=ready()&&selected.length?button('roles','管理角色'+icon('right',14),'textBtn',off()):'';
    const reload=ready()&&selected.length?button('reloadDaily',icon('reload',16)+'刷新','textBtn',
      'aria-label="刷新便笺" '+off()):'';
    let body,selector='';
    if(!ready()||!account.roles.length)body=guest('clock');
    else if(!selected.length){
      const available=account.roles.some(r=>r.g===g);
      body='<div class="signPage">'+empty('clock',available?'尚未选择当前游戏的角色':'未找到当前游戏的正式服角色',
        '',available?'roles':'refreshRoles',available?'选择角色':'重新读取角色')+roleNotice()+'</div>';
    }else{
      const unverified=account.dailyAuth==='unavailable'&&selected.some(r=>widgetGame(r.g)&&r.noteError);
      const cards=dailyCards(selected,true),options=noteOptions(cards);
      const active=Math.max(0,options.findIndex(o=>noteKey(o.role)===noteChoices.get(g)));
      const {card,issue}=options[active];
      selector=noteSelector(options,active);
      body=roleNotice(unverified)+cards.map((r,i)=>dailyCard(r,true,i!==card,i===card?issue:-1)).join('');
    }
    return '<div class="eventTools eventDailyHead"><h2>便笺</h2>'+selector+manage+reload+'</div>'+
      '<div class="eventDailyBody eventDailyCards" aria-busy="'+!!busy()+'">'+body+'</div>';
  }
  // Public events and account replies arrive independently. Only patch the
  // local note area so calendar focus, filters and scroll stay untouched.
  function updateEventDaily(){
    if(state.pane!=='events')return;
    const area=page.querySelector('.eventDaily');
    if(!area)return;
    const top=area.querySelector('.eventDailyBody')?.scrollTop||0;
    const choosing=area.querySelector('.noteChoice')===document.activeElement;
    const active=area.contains(document.activeElement)?document.activeElement.dataset.do:'';
    if(active)dailyFocus=active;
    area.innerHTML=eventDaily(state.eventGame);
    area.querySelector('.eventDailyBody').scrollTop=top;
    if(choosing&&!panel)area.querySelector('.noteChoice')?.focus({preventScroll:true});
    if(!panel&&!busy()&&dailyFocus&&document.activeElement===document.body){
      const target=area.querySelector('[data-do="'+CSS.escape(dailyFocus)+'"]:enabled')||
        area.querySelector('[data-do=reloadDaily]:enabled,[data-do=roles]:enabled,[data-do=login]:enabled');
      target?.focus({preventScroll:true});
    }
  }
  function daily(){
    if(!ready()||!roles().length)return guest('clock');
    const selected=roles(),cards=dailyCards(selected),latest=Math.max(...cards.map(r=>r.at||0));
    const failed=cards.filter(r=>r.noteError||r.issues?.length).length,cached=cards.filter(r=>r.fromCache).length;
    const fallback=cards.some(r=>r.defaultWidget&&!r.fromCache);
    const summary=input==='connectDaily'?'正在更新登录授权…':input.startsWith('daily')?'正在读取…':
      fallback&&failed?(selected.some(freshRole)?'部分角色未更新，含默认角色的小组件数据':'仅有默认角色的小组件数据'):
      failed===cards.length?'本次未获取到新数据':failed?'部分角色未能更新':
      cached===cards.length?'显示上次更新的数据':cached?'部分角色仍显示上次的数据':
      cards.some(r=>partialNote(r.note))?'部分数据未能更新':!latest?'米游社实时便笺':
      cards.some(r=>r.defaultWidget)?'含默认角色的小组件数据':
      selected.some(needsRead)?'部分角色尚未读取':
      (selected.some(r=>r.note?.widget)?'含实时小组件数据 · ':'最近更新于 ')+clock(latest);
    const unverified=account.dailyAuth==='unavailable'&&selected.some(r=>widgetGame(r.g)&&r.noteError);
    return `<div class="dailyPage"><div class="pageHead"><div><div class="dailyHeading"><h1>今日动态</h1>${button('roles','管理角色'+icon('right',14),'textBtn',off())}</div><div class="subhead" role="status">${summary}</div></div>
     <div class="dailyActions">${button('reloadDaily',icon('reload',18)+'刷新','whiteBtn',off())+
       signProgressButton(selected)+
       button('signAll',signed()===selected.length?'已全部签到':input==='sign'?'签到中…':'一键签到（已选 '+selected.length+' 个角色）',
         'primary',busy()||signed()===selected.length?'disabled':'')}</div></div>${roleNotice(unverified)}
     <div class="dailyGrid">${cards.map(r=>dailyCard(r)).join('')}</div></div>`;
  }
  host.addEventListener('message',e=>receive(e.data));
  function resetForNewDay(){
    const today=new Date(Date.now()+28800000).toISOString().slice(0,10);
    if(account.day&&account.day!==today){
      account.day=today;
      account.widgets=[];
      noteChoices.clear();
      if(account.forum){account.forum.state='unknown';account.forum.code='';for(const b of boardList()){b.status='unknown';b.code=''}}
      for(const role of account.roles){
        role.status='unknown';role.error='';role.signAction='';role.noteError='';role.noteAction='';role.localReadError=false;
        role.fromCache=false;role.defaultWidgetOnly=false;role.cacheRequested=false;
        role.note=null;role.basics=null;role.at=0;
      }
      when={sign:0,daily:0,boards:0};
      return true;
    }
    return false;
  }
  function onPage(){
    const changed=resetForNewDay();
    clearTimeout(dayTimer);
    if(ready()&&(['sign','daily','events'].includes(state.pane)||panel==='account')){
      const now=Date.now()+28800000;
      dayTimer=setTimeout(()=>{if(!document.hidden)onPage()},86400000-now%86400000+250);
      if(changed&&state.pane==='events')updateEventDaily();
      else if(changed){refresh();return}
    }
    if(!loading)queueMicrotask(autoload);
  }
  let dayTimer;
  window.addEventListener('blur',leaveForum);
  window.addEventListener('focus',onPage);
  document.addEventListener('visibilitychange',()=>{if(document.hidden)leaveForum();else onPage()});
  window.mys={action,panelFor,checkin,daily,eventDaily,userFace,onPage,ready,cancelScan,accountAccess};
})();
