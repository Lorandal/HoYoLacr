'use strict';
(() => {
  if(!window.lacrDesktop||location.origin!=='https://lacr.invalid')return;
  const host=window.chrome.webview;
  const names={
    hk4e:[...games.hk4e.pools,'新手祈愿','集录祈愿'],
    hkrpg:[...games.hkrpg.pools,'始发跃迁','联动角色跃迁','联动光锥跃迁'],
    nap:[...games.nap.pools,'邦布频段','独家重映','音擎回响'],
    beyond:['常驻颂愿','活动颂愿','其他颂愿'],
    bh3:['角色补给','装备补给','其他补给'],
    hyg:['服饰（旧记录）','家具（旧记录）','寻梦星河','寻梦星辰','花野栖居','云摇晴空','露芽星','乌有雨']
  };
  const titles={'42':'UIGF v4.2','41':'UIGF v4.1','40':'UIGF v4.0','30':'GIGF · UIGF v3.0','22':'GIGF · UIGF v2.2',sr:'SRGF v1.0',local:'LACR 完整备份'};
  const caption=g=>g==='beyond'?'千星奇域':games[g]?.name||'';
  const chosen=new Map(),stats=new WeakMap();
  const blank={hits:[],pending:0,total:0,missing:0,knownStart:false,complete:false};
  let entries=[],loaded=false,error=false,request='',preview=null,format='42',all=false,detail=null;
  let importOrigin=null,detailOrigin=null,commitOrigin=null;
  let viewedBook='';
  const matched=()=>entries.filter(b=>b.key===state.record);
  // The index belongs to one snapshot only. Keep the choice in memory by game
  // and UID so an import cannot redirect a subsequent detail or export request.
  const current=()=>matched().find(b=>b.uid===chosen.get(state.record))||matched()[0];
  function accountName(book){
    const label=maskId(book.uid);
    const similar=entries.filter(x=>x.key===book.key&&maskId(x.uid)===label);
    if(similar.length<2)return label;
    const ordinal=1+similar.filter(x=>x.uid<book.uid).length;
    return label+'（账号 '+ordinal+'）';
  }
  const uid=()=>current()?accountName(current()):'—';
  const pool=i=>current()?.pools[i]||blank;
  const count=()=>matched().length;
  const off=()=>request?'disabled':'';
  function restoreToolbar(){
    // A background library update can render disabled controls during a
    // request. Restore them only in that case, keeping any open dialog.
    if(request||state.pane!=='draw'||!page.querySelector('.dataHero [data-do=import]:disabled'))return;
    if(panel)render();
    else refresh();
  }
  function ask(q,redraw=true){
    if(request)return;
    request=q;host.postMessage('ledger:'+q);
    if(redraw&&!q.startsWith('read'))refresh()
  }
  function summary(){
    if(!loaded&&!request&&!error)ask('read');
    const item=current();
    if(!item){viewedBook='';return {total:0,pools:[],longest:null}}
    const game=state.record,book=game+':'+item.uid;
    // Only choose a populated pool on entry to a different account. Later
    // empty choices are intentional, except for hidden legacy groups.
    if((viewedBook!==book||game==='hyg'&&state.pool<2)&&!item.pools[state.pool]?.total){
      const first=item.pools.findIndex(p=>p.total>0);
      if(first>=0)state.pool=first;
    }
    viewedBook=book;
    if(stats.has(item))return stats.get(item);
    const results=item.pools.map((p,i)=>{
      const mode=game==='hyg'&&!hygMaterial(i)?'new':usesUp(game)&&i<2?'up':'all';
      const r=cycleStats(p,mode,game,i);
      if(p.missing){r.wins=r.losses=r.maxWin=r.maxLoss=0;r.avg=null;r.cycles=[]}
      return r
    });
    const total=results.reduce((a,r,i)=>a+(game==='beyond'&&i===2?0:r.total),0);
    const data={pools:results,total,longest:item.longest,present:item.total};
    stats.set(item,data);return data;
  }
  function label(){
    if(current()?.pools.some(p=>p.missing))return '部分记录缺少物品等级';
    return state.record==='beyond'?'常驻、活动和其他分开统计':'本机记录 · '+count()+' 个 UID';
  }
  function scope(){
    let note='按游戏和 UID 分别统计。';
    if(!usesUp(state.record))note+='首个周期起点不明时，仅显示已知抽数，不计入平均值。';
    if(state.record==='beyond')note+='类型 20012 和 20022 归入「其他颂愿」，不计入常驻和活动。';
    else if(state.record==='nap')note+='独家重映和音擎回响各自计算保底。';
    else if(state.record==='hkrpg')note+='联动跃迁独立计数。';
    else if(state.record==='hk4e')note+='角色活动祈愿和角色活动祈愿 II 共用计数，按各自的 UP 名单标记。';
    if(current()?.pools.some(p=>p.missing))note+='缺少物品等级的卡池暂不计算平均值。';
    return note
  }
  function hero(){
    const g=sideGame(),b=current(),canSync=Object.hasOwn(historyNames,state.record);
    const working=updating()&&!cancelled,locked=canStartUpdate()?'':'disabled';
    if(readAllFor!==state.record)readAllFor='';
    const role=!b?'':count()>1?button('uids','UID '+uid()+' '+icon('down',14),'uid recordUid','aria-haspopup="dialog"'):
      '<span class="recordUid">UID '+uid()+'</span>';
    const scopeHint='默认按账号和卡池逐页比对，遇到整页重复记录就停止。勾选后可查更早的记录。';
    const scopeChoice=canSync?button('readAll','<span class="box" aria-hidden="true">'+icon('check',14,2.6)+'</span>本次全部读取',
      'historyReadAll','role="checkbox" aria-checked="'+(queued?.readAll??(readAllFor===state.record))+'" title="'+scopeHint+'" aria-description="'+scopeHint+'" '+locked):'';
    return `<div class="dataHero ${g}">${img(g+'.webp','art')}<div class="wash"></div>
     <div><div class="heroTitle">${gameHeading(logName()+'记录',drawName(),'recordChooser')}</div><div class="meta">${role}<span>正式服</span></div></div>
     <div class="historyActions"><div class="heroActions">
      ${button('import',icon('import',17)+'导入','glassBtn',off())}
      ${button('export',icon('out',17)+'导出','glassBtn',b?off():'disabled title="当前游戏暂无可导出的记录"')}
      ${canSync?button('sync',icon('reload',17)+(working?'更新中':'更新记录'),'whiteBtn syncLocal'+(working?' spin':''),'title="先在游戏内打开记录页。仅向游戏官方查询，不保存链接。" '+locked):''}
     </div>${scopeChoice}</div></div>`;
  }
  function emptyState(){
    if(error)return empty('folder','无法读取本地记录','原记录已保留，请检查 Windows 账户和文件权限。','readAgain','重新读取');
    if(queued)return empty('reload','正在读取本机记录…','<span role="status">'+caption(queued.game)+' · '+scopeName(queued)+'</span>','cancelQueued','取消更新');
    if(!loaded)return '<section class="empty"><p>正在读取本机记录…</p></section>';
    if(state.record==='bh3')return empty('star','还没有补给记录','可导入 LACR 备份。','pickDraw','选择记录文件');
    if(state.record==='hyg')return empty('star','还没有'+logName()+'记录',
      '暂不支持直接更新，可导入 LACR 备份或 Lotus 单人记录库。',
      'pickDraw','选择记录文件');
    const playing=state.running.has(sideGame());
    return empty('star','还没有'+logName()+'记录','在'+(playing?caption(sideGame()):'游戏')+'中打开'+logName()+'记录，等列表加载完再更新。','sync','更新记录')
  }
  const reference='<a href="https://uigf.org/zh/standards/UIGF.html" target="_blank" rel="noopener noreferrer">UIGF 格式说明 ↗</a>';
  const napStatsLink='<a class="textBtn" href="https://act.mihoyo.com/zzz/event/gacha-record/index.html?game_biz=nap_cn&amp;mhy_auth_required=1&amp;mhy_presentation_style=fullscreen&amp;utm_source=media&amp;utm_medium=mys&amp;utm_campaign=icon" target="_blank" rel="noopener noreferrer">查看官方调频统计 ↗</a>';
  const filePick=q=>q.startsWith('pick:')||q==='pickMini:hk4e';
  const fileLimits='每次最多 100 个文件，单个不超过 48 MiB，合计不超过 96 MiB。';
  const ledgerInfo=body=>'<span class="ledgerInfo">'+body+'</span>';
  const methodNames={wishQr:'米游社扫码读取',wishAccount:'用当前账号读取',link:'官方记录链接',activity:'PowerShell 读取'};
  const methodLabel=()=>attempt?.method?methodNames[attempt.method]+' · ':'';
  // A menu offer is separate from the recovery offer attached to a failed
  // update. It must never occupy the file picker or the ledger request slot.
  let importSession=null,importSerial=0;
  const checksAccount=key=>['hk4e','beyond','nap'].includes(key);
  function openImport(statsPage=false,mini=false){
    const key=state.record;
    if(Object.hasOwn(historyNames,key))importSession={key,serial:++importSerial,statsPage:key==='nap'&&statsPage,mini:key==='hk4e'&&mini};
    show('import');
    if(importSession)host.postMessage('wishImport:'+key+':'+importSession.serial);
  }
  function releaseImport(consumed=false){
    if(!importSession)return;
    importSession=null;
    if(!consumed)host.postMessage('wishImport:cancel');
  }
  const currentImport=()=>state.pane==='draw'&&panel==='import'&&importSession?.key===state.record?importSession:null;
  function importOffer(d){
    const menu=currentImport();
    if(!menu||!checksAccount(menu.key)||menu.offer||d.key!==menu.key||d.serial!==menu.serial||
      typeof d.qr!=='boolean'||typeof d.account!=='boolean'||typeof d.id!=='string'||
      (d.qr||d.account ? !/^[0-9a-f]{32}$/.test(d.id) : d.id!==''))return;
    menu.offer={id:d.id,qr:d.qr,account:d.account};
    refresh(true);
  }
  function retryImportCheck(){
    const menu=currentImport();
    if(!menu?.offer||menu.offer.id||request||cancelled)return;
    releaseImport();
    openImport(menu.statsPage);
  }
  function returnToImport(statsPage=false){
    selectReadAll(attempt.readAll?state.record:'');
    attempt=null;
    openImport(statsPage);
  }
  function readFromImport(method){
    const menu=currentImport();
    if(!menu||menu.mini||request||cancelled)return;
    const {key,offer}=menu,wish=method==='wishQr'||method==='wishAccount';
    if(wish&&!(method==='wishQr'?offer?.qr:offer?.account))return;
    attempt={game:key,method,readAll:readAllFor===key,statsPage:menu.statsPage};
    selectReadAll();
    releaseImport(wish);
    runUpdate(method+':'+(wish?offer.id:key)+(attempt.readAll?':all':''));
  }
  function importPanel(){
    const key=state.record,known=sources[key];
    const fileAttrs='title="'+fileLimits+'" aria-description="'+fileLimits+'" '+off();
    if(isExtra(key))return title('导入记录')+group('',row('pickDraw','选择记录文件','可多选','import',
      key==='hyg'?'LACR 备份或 Lotus 单人记录库（gacha.sqlite）':'LACR 本地备份',fileAttrs));
    const menu=currentImport(),offer=menu?.offer;
    if(menu?.mini)return title('从小程序导入')+group('提瓦特小助手',
      row('pickMini','选择已导出的文件','UIGF','import','',fileAttrs))+
      '<p class="sectionNote">在提瓦特小助手中选择「我要导出UIGF抽卡记录文件」，验证 UID 后导出文件，再回到这里选择文件。</p>'+
      '<p class="sectionNote"><a href="https://www.lelaer.com/uigf.php" target="_blank" rel="noopener noreferrer">前往导出记录 ↗</a><br>将打开第三方网站，启动器不会向其发送账号信息。</p>'+
      button('miniBack','返回上一步','secondary full',off());
    const tip=menu?.statsPage?'<p class="sectionNote" role="status">这是官方调频统计页，无法直接导入明细。'+
      (offer?.qr||offer?.account?'请改用'+[offer.qr?'米游社扫码':'',offer.account?'当前账号':''].filter(Boolean).join('或')+'读取。':'')+'</p>':'';
    const waiting=menu&&checksAccount(key)&&!offer?'<span role="status"> · 正在检查读取方式…</span>':'';
    const direct=group(drawName()+' · 正式服'+waiting+(key==='nap'&&!waiting?'　'+napStatsLink:''),
      (offer&&!offer.id?row('checkImport','米游社读取暂不可用','重新检查','reload','',off()):'')+
      (offer?.qr?row('wishQr',methodNames.wishQr,'','qr','',off()):'')+
      (offer?.account?row('wishAccount',methodNames.wishAccount,'','user','',off()):'')+
      row('pasteHistory',methodNames.link,'读取剪贴板','out','','title="点击后读取剪贴板中的官方记录链接，不保存链接" '+off())+
      row('activityHistory',methodNames.activity,'先打开游戏记录页','keyboard','','title="在后台查找已打开的游戏记录页" '+off())+
      toggle('importReadAll','本次全部读取',readAllFor===key,'',!!request));
    let rows=known?row('importLocal',known,'','import','',off()):'';
    rows+=row('syncAll','同时从四款工具导入','','folder','原神、崩坏：星穹铁道、绝区零、千星奇域',off());
    return title('导入记录')+tip+direct+group('从文件导入',row('pickDraw','选择记录文件','可多选','import','UIGF 4.0–4.2、GIGF 2.x / 3.0、SRGF 1.0、LACR 备份',fileAttrs)+
      (key==='hk4e'?row('miniImport','从小程序导入','提瓦特小助手','folder','',off()):''))+
      group('从本机软件导入',rows)+'<p class="sectionNote">仅在本机处理。确认后才合并，不修改原文件。'+reference+'</p>';
  }
  const historyNames={
    hk4e:{301:'角色活动祈愿',302:'武器活动祈愿',500:'集录祈愿',200:'常驻祈愿',100:'新手祈愿'},
    hkrpg:{11:'角色活动跃迁',12:'光锥活动跃迁',1:'常驻跃迁',2:'始发跃迁',21:'联动角色跃迁',22:'联动光锥跃迁'},
    nap:{2:'独家频段',3:'音擎频段',1:'常驻频段',5:'邦布频段',102:'独家重映',103:'音擎回响'},
    beyond:{1000:'常驻颂愿',2000:'活动颂愿'}
  };
  let status=null,problem='',failedAt='',cancelled=false;
  let useRunning=false,queued=null;
  // The choice belongs to just one update, never to the account or export options.
  let readAllFor='',attempt=null,folderAttempt=null;
  const scopeName=(update=attempt)=>update?.readAll?'全部读取':'增量更新';
  function selectReadAll(game=''){
    readAllFor=game;
    page.querySelector('[data-do=readAll]')?.setAttribute('aria-checked',String(game===state.record));
    if(panel==='import')layer.querySelector('[data-do=importReadAll]')?.setAttribute('aria-checked',String(game===state.record));
  }
  function initialGame(preferred){
    useRunning=true;
    queued=null;
    readAllFor='';
    const active=[...state.running].filter(k=>Object.hasOwn(historyNames,k));
    return active.length===1&&!entries.some(b=>b.key===preferred)?active[0]:preferred;
  }
  function runningChanged(){
    if(!useRunning||state.pane!=='draw'||panel||request&&request!=='read'||queued)return;
    const dest=initialGame(state.record);
    if(dest!==state.record){state.record=dest;state.pool=0;state.alt=false;state.history=false;clearPosition()}
  }
  const wishRequest=q=>q.startsWith('wishQr:')||q.startsWith('wishAccount:');
  const updating=()=>request.startsWith('update:')||request.startsWith('link:')||request.startsWith('activity:')||wishRequest(request);
  const canStartUpdate=()=>!request||request==='read'&&!queued||cancelled;
  const instructions=()=>'在'+caption(state.record)+'正式服打开'+logName()+'记录，等列表加载完再试。';
  // The host owns the operation, including its scope. Never infer eligibility
  // from a progress message, the installed game or a community login.
  function wishOffer(prev,d){
    const offer=d.wishRecovery;
    if(attempt?.game!=='hk4e'||attempt.method||attempt.partial||typeof offer?.id!=='string'||!/^[0-9a-f]{32}$/.test(offer.id)||
      typeof offer.account!=='boolean')return null;
    const original=prev==='update:hk4e'+(attempt.readAll?':all':'')&&
      ['noInstall','noPage','pageNotUpdated','pageBusy','oldPage'].includes(d.result);
    const expired=wishRequest(prev)&&d.result==='wishSessionExpired'&&!offer.account&&!prev.endsWith(':'+offer.id);
    return original||expired?{id:offer.id,account:offer.account}:null;
  }
  const wishChoice=()=>state.pane==='draw'&&panel==='historyProblem'&&!request&&!cancelled&&
    state.record==='hk4e'&&attempt?.game==='hk4e'?attempt.wishRecovery:null;
  function releaseWishOffer(){
    if(panel!=='historyProblem'||request||!attempt?.wishRecovery)return;
    // One-way revocation. Leaving the page can also close this same dialog.
    attempt.wishRecovery=null;
    host.postMessage('ledger:cancel');
  }
  function beginUpdate(g,paste=false,retry=false){
    useRunning=false;
    if(!Object.hasOwn(historyNames,g)||g!==state.record)return;
    if(!canStartUpdate()||retry&&attempt?.game!==g)return;
    if(!retry){
      const next={game:g,readAll:readAllFor===g};
      selectReadAll();
      // The first read belongs to the page. Only the update after it is
      // cancellable, and the game chooser must remain available meanwhile.
      if(request==='read'){
        queued=next;
        refresh();
        page.querySelector('[data-do=cancelQueued]')?.focus();
        return;
      }
      attempt=next;
    }
    if(attempt.method&&(paste||!['activity','link'].includes(attempt.method)))return;
    runUpdate((attempt.method||(paste?'link':'update'))+':'+g+(attempt.readAll?':all':''));
  }
  function runUpdate(command){
    attempt.unrecognized=false;
    attempt.partial=false;
    attempt.wishRecovery=null;
    attempt.viaWish=wishRequest(command);
    attempt.viaLink=command.startsWith('link:');
    status=attempt.viaWish||attempt.method==='activity'?{acquiring:true}:null;problem='';failedAt='';preview=null;
    // The old reply still owns the bridge. The new dialog holds one
    // cancellable retry until that reply and any late preview are settled.
    if(cancelled){show('historyUpdate');return}
    request=command;
    show('historyUpdate');
    host.postMessage('ledger:'+request)
  }
  // The native picker closes historyProblem and clears attempt. Keep only
  // the update that opened it, not a generic intent to read this installation.
  function choosingFolder(product){
    if(state.pane==='draw'&&panel==='historyProblem'&&problem==='noInstall'&&
      !request&&attempt?.game===state.record&&sideGame()===product&&(!attempt.method||attempt.method==='activity'))
      folderAttempt={game:attempt.game,readAll:attempt.readAll,method:attempt.method};
  }
  function folderFinished(product,outcome){
    const saved=folderAttempt;
    folderAttempt=null;
    if(!saved||request||attempt||panel||state.pane!=='draw'||state.record!==saved.game||
      sideGame()!==product||!['verified','reselect'].includes(outcome))return;
    attempt=saved;
    if(outcome==='reselect'){
      problem='noInstall';
      attempt.unrecognized=false;
      show('historyProblem');
      return;
    }
    beginUpdate(saved.game,false,true);
  }
  function closePanel(){
    // A confirmed write cannot be cancelled. Keep its destination until the
    // host replies, even if a caller tries to dismiss the modal directly.
    if(request==='commit')return false;
    if(panel==='import'){releaseImport();importOrigin=null}
    if(panel==='allPulls')closeDetails();
    if(panel==='importPreview')commitOrigin=null;
    if(panel==='export'){
      all=false;
      if(request.startsWith('export:'))host.postMessage('ledger:cancel')
    }
    releaseWishOffer();
    if(['historyUpdate','historyProblem','importPreview'].includes(panel))attempt=null;
    if(panel==='historyUpdate'&&updating()&&!cancelled){
      cancelled=true;
      host.postMessage('ledger:cancel')
    }
    if(panel==='importPreview'&&!request&&preview){preview=null;ask('discard',false)}
  }
  function progressText(){
    if(!status)return request.startsWith('link:')?['检查官方记录页','正在核对游戏和区服…']:['正在查找记录页',''];
    const s=status;
    return [(historyNames[s.key][s.pool]||logName())+'　'+s.slot+' / '+s.total,
      '第 '+s.page+' 页　·　已读取 '+comma(s.received)+' 条']
  }
  function progressPanel(){
    const cancel=button('dismiss','取消更新','secondary full');
    if(cancelled||status?.acquiring){
      const text=cancelled?'等待上次更新结束':'正在获取';
      return dim('<span class="historyStatus" role="status">'+text+'</span>','',cancel,'reload')
    }
    const [label,info]=progressText();
    return dim('正在更新'+logName()+'记录',ledgerInfo(caption(state.record)+' · '+methodLabel()+'正式服 · '+scopeName()+
      '<span class="file historyStatus" role="status"><b>'+label+'</b><span>'+info+'</span></span>'+
      (attempt?.readAll?'只读取官方可查的记录。':'各卡池遇到整页重复记录就停止。')+
      '确认后才保存。'),cancel,'reload')
  }
  function problemPanel(){
    const open=instructions(),product=sideGame();
    const offer=wishChoice(),method=attempt?.method;
    const starting=state.pending?.has(product),busy=starting||state.running.has(product);
    // A stale ready flag can coexist with a failed installation check. Only
    // offer a fresh lookup when the library went from missing to ready.
    const ready=(window.lacrGames?.hasChina?.(product)??state.available?.has(product))&&!state.update?.has(product);
    if(problem==='noInstall'&&attempt&&!ready)attempt.unrecognized=true;
    const found=attempt?.unrecognized&&ready;
    const locating=problem==='noInstall'&&!found&&!busy&&(!method||method==='activity');
    const installHint=offer?
      (busy?'可用米游社读取，或退出游戏后选择目录。':'请选择原神正式服目录，或用米游社读取。'):
      (busy?caption(product)+(starting?'正在启动':'运行中')+'，请退出游戏后再选择正式服目录。':
        '请选择'+caption(product)+'正式服目录，验证后继续更新。');
    const [heading,detail]={
      noInstall:found?['已识别'+caption(product)+'正式服','可继续更新记录。']:
        ['未识别到正式服目录',installHint],
      noPage:['未找到'+logName()+'记录页',offer?'在原神中打开祈愿记录后重试，或用米游社读取。':open],
      pageNotUpdated:['本地记录页尚未更新',offer?'在游戏内翻页后重试，或用米游社读取。':'近两小时没有更新，未联网查询。请在游戏内翻页后重试。'],
      oldPage:['记录查询授权已过期',offer?'重新打开游戏内的祈愿记录，或用米游社读取。':'请在游戏中重新打开记录页，等列表加载完再试。'],
      pageAuth:['无法验证记录页授权','请核对游戏账号，重新打开记录页后重试。'],
      activityUnavailable:['未找到可用的记录页',open],
      wishNoRole:['未找到'+caption(product)+'正式服角色','请在米游社检查角色绑定，或从游戏读取。'],
      wishDifferentRole:['无法确认'+logName()+'记录属于哪个角色',method?'请核对'+caption(state.record)+'角色，再选择读取方式。':
        '请在原神中打开目标角色的祈愿记录，再从游戏读取。'],
      wishUnavailable:['暂时无法从米游社读取','请从游戏读取'+logName()+'记录，或稍后再试。'],
      wishVerify:['需要验证','请在米游社 App 完成验证后重试。'],
      wishSessionExpired:['本次读取授权已过期',method?'请重新选择读取方式。':offer?'可扫码继续，或从游戏读取。':'请从游戏重新读取祈愿记录。'],
      historyDenied:['查询被拒绝（HTTP 403）','原记录已保留，请稍后重试。'],
      historyRejected:['官方未接受查询','未保存新记录，请稍后重试。'],
      historyHttp:['记录查询未完成','原记录已保留，请稍后重试。'],
      historyUnavailable:['记录服务暂时不可用','原记录已保留，请稍后重试。'],
      historyRole:['未能确定补给记录属于哪个角色',open],
      historyInvalid:['记录内容未通过校验','未保存新记录，请稍后重新读取。'],
      pageBusy:['记录页暂时无法读取',offer?'等记录加载完再试，或用米游社读取。':'等记录加载完再试。若仍失败，请检查游戏目录的读取权限。'],
      wrongPage:['无法识别这条记录链接',method==='link'?'请复制'+caption(state.record)+'正式服的官方'+logName()+'记录链接后重试。':
        open],
      historyChanged:['查询结果不一致','未保存新记录。请核对游戏账号，重新打开记录页后重试。'],
      historyLimit:['查询次数过多','未保存新记录。请稍后重新打开游戏记录页再试。'],
      historyNetwork:['连接游戏服务失败','原记录已保留，请检查网络后重试。'],
      historyTimeout:['本次查询超时','原记录已保留，请检查网络后重试。'],
      busy:['启动器正在处理其他任务','请稍后重试。'],
      locked:['无法读取本地记录','原记录已保留，请检查 Windows 账户和文件权限。']
    }[problem]||['未能读取全部记录','未保存新记录。请在游戏中重新打开记录页后重试。'];
    const context=ledgerInfo(methodLabel()+scopeName()+(failedAt?' · '+failedAt:'')+'<br>'+detail)+
      (locating?window.lacrGames?.hypButton?.(product)||'':'');
    const chooseFolder=()=>pair('dismiss','取消','chooseFolder:'+product,'选择目录',window.lacrGames?.playDisabled?.(product));
    if(method){
      // A used account or QR offer cannot be replayed. Return to the picker
      // for a fresh one, keeping the original scope and waiting for a click.
      if(attempt.viaWish)return dim(heading,context,pair('dismiss','取消','changeImport','换个方式'),'info');
      return dim(heading,context+button('changeImport','换个方式','historyPaste'),
        locating?chooseFolder():pair('dismiss','取消','retryHistory',method==='link'?'重读剪贴板':'重新读取'),'info');
    }
    const choices=offer?'<span class="wishChoices" role="group" aria-label="其他读取方式">'+
      (offer.account?button('wishAccount',icon('user',17)+'用当前账号读取'):'')+
      button('wishQr',icon('qr',17)+'米游社扫码读取')+'</span>':'';
    const manual=['noInstall','noPage','pageBusy','pageNotUpdated','oldPage','pageAuth','wrongPage',
      'wishNoRole','wishDifferentRole','wishUnavailable','wishSessionExpired'].includes(problem);
    return dim(heading,context+choices+(manual?button('pasteHistory','使用已复制的官方记录链接','historyPaste','title="仅此时读取剪贴板，不保存链接"'):''),
      locating?chooseFolder():
        pair('dismiss','取消','retryHistory',attempt?.viaWish||attempt?.viaLink?'从游戏重读':'重新读取'),'info')
  }
  const canReselect=d=>d&&!d.online&&d.files?.length>1&&d.files.some(f=>f.failed||!f.rows||f.skipped);
  function sourceLabel(f){
    // Only allow known format markers. The host never sends the original file name.
    const marker=/^(?:LACR|UIGF(?:-[234]\.[012])?|SRGF(?:-1\.0)?|GIGF|gacha-list)?…?\.(?:json|uigf|srgf|gigf|sqlite)$/.test(f.label)?esc(f.label):'';
    const n=f.bytes;
    const size=!Number.isInteger(n)||n<1||n>48*1024*1024?'':n>=1048576?(n/1048576).toFixed(2)+' MB':n>=1024?(n/1024).toFixed(1)+' KB':n+' B';
    return [marker,size].filter(Boolean).join(' · ');
  }
  function importPreview(){
    if(!preview)return null;
    const d=preview;
    const known=d.online&&entries.find(b=>b.key===(d.targetKey||d.keys[0])&&b.uid===d.uid);
    const account=!d.online?d.targetLabel:!state.masked?maskId(d.uid):
      known?accountName(known):d.targetLabel||maskId(d.uid);
    const subject=d.count>1&&d.affected===1&&account?
      d.count+' 个账号，仅 '+caption(d.targetKey)+' UID '+account+' 有变更':account?'UID '+account:d.count+' 个账号';
    const note=d.keys.length?d.keys.map(caption).join('、')+'　·　'+subject:'未找到兼容的国服正式服记录。';
    const changed=d.added||d.filled;
    const result='新增 '+comma(d.added)+' 条，'+(d.filled?'补全 '+comma(d.filled)+' 条，':'')+'重复 '+comma(d.same)+' 条。'+(d.conflict?'另有 '+comma(d.conflict)+' 条冲突，保留原记录。':'')+
      (d.skipped?'跳过 '+comma(d.skipped)+' 条无法识别的记录。':'')+(d.bad?d.bad+' 个文件未能读取。':'');
    const files=d.files?.length>1?'<span tabindex="0" class="file" style="max-height:104px;overflow:auto;text-align:left" aria-label="所选文件核对结果">'+d.files.map(f=>{
      const label=sourceLabel(f);
      const status=f.failed?'无法读取':(f.keys.map(caption).join('、')||'无兼容记录')+
        (f.accounts?' · '+f.accounts+' 个账号分组':'')+' · '+comma(f.rows)+' 条'+(f.skipped?'，跳过 '+comma(f.skipped)+' 条':'');
      return '第 '+f.number+' 份 · '+(label?label+' · ':'')+(f.failed||!f.rows||f.skipped?'<strong>'+status+'</strong>':status);
    }).join('<br>')+'</span>':'';
    const reselect=canReselect(d)?button('repickDraw','重新选择全部文件','historyPaste',off()):'';
    const source=d.online?methodLabel()+scopeName()+' · 仅查询正式服，不保存链接。':(files?'已选 '+d.files.length+' 个文件，':'')+'原文件不变。';
    const jump=!d.online&&(d.count===1||d.affected===1)&&d.targetIndex>=0&&
      ((d.targetKey||d.keys[0])!==state.record||(Number.isInteger(d.existingIndex)?
        d.existingIndex!==current()?.index:d.targetIndex!==current()?.index||d.targetLabel!==uid()));
    const guide=changed&&current()&&(jump||d.online&&d.uid!==current().uid)?
      '<br>保存后将显示该 UID 的记录，不会切换登录账号。':'';
    const incomplete=d.bad||d.skipped||d.files?.some(f=>f.failed||!f.rows);
    return dim(changed?(d.online?'确认更新记录':'确认合并记录'):(d.conflict?'已保留原有记录':incomplete?'未合并记录':d.online&&!attempt?.readAll?'未发现新记录':'记录已是最新'),
      ledgerInfo(note+files+'<span class="file historySummary">'+result+'</span>'+source+(changed?'记录将用当前 Windows 账户加密保存。':'')+guide)+reselect,
      request==='commit'?button('commitDraw','正在保存…','primary full','disabled'):
      changed?pair('discardDraw','取消','commitDraw',filePick(request)?'核对中…':request?'合并中…':d.online?'确认更新':jump?'确认并查看':'确认合并',!!request):button('discardDraw','完成','primary full',off()),d.online?'reload':'import')
  }
  const libraryProblems={
    libraryConflict:'本地记录有冲突，未写入新数据，原记录已保留',
    libraryLimit:'超出本地记录上限（100 个账号分组或 15 万条记录），本次未写入'
  };
  function presentPreview(d){
    // A clean duplicate-only response has no pending write on the host.
    // Empty lists, conflicts and partially read sources still need attention.
    if(!d.added&&!d.filled&&d.same>0&&!d.conflict&&!d.skipped&&!d.bad&&!d.files?.some(f=>f.failed||!f.rows)){
      const message=d.online?methodLabel()+(attempt?.readAll?'记录已是最新':'未发现新记录'):'本机已有这些记录';
      const target=d.count===1&&entries.find(b=>b.key===(d.targetKey||d.keys[0])&&
        (d.online?b.uid===d.uid:b.index===d.targetIndex));
      const label=target?accountName(target):d.targetLabel;
      preview=null;
      if(panel)hide();
      refresh();
      notify(d.keys.map(caption).join('、')+' · '+(label?'UID '+label+' · ':'')+message+' · 重复 '+comma(d.same)+' 条');
      return;
    }
    if(panel==='import')releaseImport();
    preview=d;show('importPreview');
  }
  const selected=()=>all?entries:current()?[current()]:[];
  function amounts(f){
    const set=selected(),total=set.reduce((v,x)=>v+x.total,0),allowed=set.reduce((v,x)=>v+(x.exports[f]||0),0);
    return {total,allowed,missing:total-allowed}
  }
  // Only default to the standard interchange file when it covers the selection.
  // A manual selection of a legacy format still shows the exact skipped count.
  function defaultExport(){
    const {allowed,missing}=amounts('42');
    return allowed>0&&!missing&&!selected().some(x=>x.extraFields)?'42':'local'
  }
  function exportPanel(){
    if(!current())return title('导出记录')+'<p class="sectionNote">当前游戏暂无可导出的记录。</p>';
    const formats=all?['42','local']:['42','41','40','30','22','sr','local'].filter(k=>current()&&Object.hasOwn(current().exports,k));
    if(!formats.includes(format))format=formats[0];
    const {allowed,missing}=amounts(format);
    const choices=formats.map(k=>tag('fileFmt:'+k,'<span class="rText">'+titles[k]+'</span><small>'+comma(amounts(k).allowed)+' 条</small>'+icon('check',18),format===k,'row uidRow')).join('');
    const scope=all?'全部游戏和 UID（'+entries.length+' 个账号分组）':drawName()+' · UID '+uid();
    return title('导出记录')+group('导出范围',toggle('allBooks','全部游戏和 UID',all,'',!!request))+
     group('文件格式',choices)+
     '<p class="sectionNote">'+(format==='local'?'JSON 备份可重新导入 HOYO LACR+。':reference)+'</p>'+
     '<div class="panelFoot"><p class="sectionNote">'+scope+' · '+titles[format]+'</p>'+
       '<p class="warn" style="margin-bottom:10px">导出文件未加密，包含完整游戏 UID。'+
       (missing?'将跳过 '+comma(missing)+' 条不兼容记录。改用「LACR 完整备份」可保留全部记录。':
        format!=='local'&&selected().some(x=>x.extraFields)?'此格式不保留区服或期次，可改用「LACR 完整备份」。':'')+'</p>'+
       button('writeDraw',request?'导出中…':'确认导出 '+comma(allowed)+' 条…','primary full',!allowed||request?'disabled':'title="下一步选择保存位置"')+'</div>'
  }
  const segmentSize=25;
  let mainStrip=null,detailMark=null;
  const owner=()=>state.record+':'+current()?.uid+':'+state.pool;
  const firstPosition=()=>({index:0,fraction:0,end:false,perTile:1});
  const detailButton=total=>total?button('fullList',icon('list',16)+'逐抽','textBtn allHits',
    (state.record==='bh3'?'title="查看全部补给记录" ':'title="包含所有稀有度" ')+(request.startsWith('detail:')?'':off())):'';

  // The summary and the full list use different units. Keep a separate anchor
  // for each, scoped to the exact game, UID and pool. Never send it to disk.
  function rememberPosition(v){
    if(!v?.el?.isConnected||!v.perTile)return;
    // A resize can adjust scrollTop before ResizeObserver recalculates
    // the row count. Don't replace the old anchor with a clamped offset.
    if(v.el.clientWidth!==v.width||v.el.clientHeight!==v.height)return;
    const offset=(v.vertical?v.el.scrollTop:v.el.scrollLeft)*v.scale,units=offset/v.step;
    const near=Math.round(units);
    const position=Math.abs(offset-near*v.step)<=v.scale?near:units;
    const col=Math.max(0,Math.floor(position));
    // Keep the same hit when resizing the grid, even if that card now
    // belongs to the middle of a row. A new row gets its own first hit.
    const index=v.kind==='list'&&Math.floor(v.mark.index/v.perTile)===col?v.mark.index:col*v.perTile;
    v.mark={index:Math.min(v.count-1,index),fraction:Math.max(0,position-col),
      end:offset>0&&offset>=v.travel-v.scale,perTile:v.perTile};
  }
  function disconnect(v){
    v?.observer?.disconnect();
    if(v?.el){v.el=null;v.track=null}
  }
  function clearPosition(){
    disconnect(mainStrip);
    mainStrip=null;detailMark=null;
  }
  function keepHit(prior,hits){
    if(!prior||prior.owner!==owner())return firstPosition();
    rememberPosition(prior);
    const mark={...prior.mark},hit=prior.hits[mark.index];
    if(prior.hits===hits||!mark.index||hit?.day==null)return mark;
    const same=h=>h.day===hit.day&&(h.item&&hit.item?h.item===hit.item:h.name===hit.name);
    const index=hits.findIndex(same);
    if(index>=0&&index===hits.findLastIndex(same))mark.index=index;
    return mark;
  }
  function stripMarkup(v,cls,label){
    const index=Math.min(v.mark.index,v.count-1);
    const first=v.hits?v.hits[index]:v.cache.get(Math.floor(index/segmentSize))?.[index%segmentSize];
    const hint=v.vertical?'上下滑动或使用鼠标滚轮查看。按 Home 回到顶部，按 End 跳至底部。':
      '左右滑动或使用鼠标滚轮查看。按 Home 回到开头，按 End 到末尾。';
    const keys=v.vertical?'ArrowUp ArrowDown':'ArrowLeft ArrowRight';
    return '<div class="'+cls+' ledgerStrip '+v.kind+(v.vertical?' vertical':'')+'" tabindex="0" role="list" aria-label="'+label+
      '" aria-description="'+hint+'" aria-keyshortcuts="Home End '+keys+' PageUp PageDown">'+
      '<div class="ledgerTrack">'+(first?v.renderItem(first):'')+'</div></div>';
  }
  function strip(hits,kind,renderItem){
    const mark=keepHit(mainStrip,hits);
    const focused=mainStrip?.el&&document.activeElement===mainStrip.el;
    disconnect(mainStrip);
    mainStrip={owner:owner(),kind,hits,renderItem,count:hits.length,mark,focused,vertical:kind==='chart'||kind==='list'};
    return stripMarkup(mainStrip,kind==='chart'?'plot':'tableRows',kind==='chart'?'抽卡图表':kind==='supply'?'补给明细':'抽卡记录卡片');
  }
  const chartRow=()=>matchMedia('(max-height:745px)').matches?50:60;
  const detailRow=()=>matchMedia('(max-height:745px)').matches?56:62;
  const cardLabel=()=>matchMedia('(max-height:745px), (max-width:1150px)').matches?24:26;
  function layoutStrip(v,mark,measured=false){
    const el=v.el;
    if(!el?.isConnected||!el.clientWidth||!el.clientHeight)return;
    const width=el.clientWidth,height=el.clientHeight,extent=v.vertical?height:width;
    // Each tile is one row except in the horizontal supply breakdown.
    let perTile=1,tiles=v.count,step,rowHeight,edge=0;
    if(v.kind==='list'){
      perTile=5;
      tiles=Math.ceil(v.count/perTile);
      // Keep five columns across resizes, including a partial last row.
      v.trackWidth=v.track.clientWidth;
      const face=Math.floor(v.trackWidth/perTile)-8;
      const label=v.label=cardLabel();
      v.track.style.setProperty('--card-face',face+'px');
      v.track.style.setProperty('--label-h',label+'px');
      step=rowHeight=face+label+8;
    }else if(v.kind==='detail'){
      step=rowHeight=detailRow();
    }else if(v.vertical){
      step=rowHeight=chartRow();
    }else{
      const tight=Math.min(5,Math.floor(height/46));
      perTile=Math.max(1,tight,Math.floor(height/56));
      tiles=Math.ceil(v.count/perTile);
      const capacity=Math.max(1,Math.floor((width-18)/302));
      step=Math.floor((width-(tiles>capacity?24:0))/Math.min(tiles,capacity));
      edge=Math.max(0,width-step*capacity);
      rowHeight=Math.min(65,Math.floor(height/perTile));
    }
    const full=Math.max(extent,step*tiles+edge);
    // Chromium caps layout dimensions. Only compress the native scrollbar
    // range for unusually large books; individual records stay full size.
    const rail=Math.min(15000000,full),travel=full-extent;
    Object.assign(v,{perTile,tiles,step,travel,scale:travel?travel/(rail-extent):1});
    v.track.style.width=v.vertical?'100%':rail+'px';
    if(v.vertical)v.track.style.height=rail+'px';
    // A non-overlay Windows scrollbar can cost a whole row. Measure once
    // with it in place before anchoring, so a redraw never loses that row.
    if(!measured&&(v.vertical?el.clientWidth!==width:el.clientHeight!==height))return layoutStrip(v,mark,true);
    v.width=el.clientWidth;v.height=el.clientHeight;
    v.track.style.setProperty('--pull-row',rowHeight+'px');
    v.track.replaceChildren();
    el.classList.toggle('canDrag',travel>0);
    const index=Math.min(Math.max(mark.index,0),v.count-1);
    const offset=(Math.floor(index/perTile)+(mark.perTile===perTile?mark.fraction:0))*step;
    el[v.vertical?'scrollTop':'scrollLeft']=(mark.end?travel:Math.min(offset,travel))/v.scale;
    paintStrip(v);
  }
  const stripEntry=(v,i)=>v.hits?v.hits[i]:v.cache.get(Math.floor(i/segmentSize))?.[i%segmentSize];

  // Artwork is independent of the ledger request slot. Re-reading a snapshot
  // here would replace the drawer and could consume an import/preview reply.
  const artFiles=new Map(),loadingArt=new WeakSet();
  let artRevision=0,artSerial=0,artFrame=0,artRequest=null;
  const artKey=(game,r)=>JSON.stringify([game,r.item||'',r.name||'',r.category||'']);
  const artFile=file=>typeof file==='string'&&/^[a-f0-9]{24}\.(webp|png|jpg)$/.test(file);
  const activeStrip=v=>state.pane==='draw'&&v?.el?.isConnected&&v.owner===owner()&&
    (v===mainStrip||v===detail&&panel==='allPulls');
  function rememberArt(key,file){
    if(artFiles.size>=1024&&!artFiles.has(key))artFiles.delete(artFiles.keys().next().value);
    artFiles.set(key,file);
  }
  function loadArt(v,node,r,key,file,retry=false){
    if(loadingArt.has(node))return;
    loadingArt.add(node);
    const image=new Image(),revision=artRevision;
    image.className='portrait itemArt rank'+Number(r.rank);
    image.alt=r.name||'';image.draggable=false;
    image.onload=()=>{
      if(activeStrip(v)&&v.track.contains(node))node.replaceWith(image);
    };
    image.onerror=()=>{
      loadingArt.delete(node);
      if(!activeStrip(v)||!v.track.contains(node))return;
      // A failed decode can be cached even for an HTTP 200. Retry once
      // with a fresh local URL, then wait for the next availability signal.
      if(!retry){loadArt(v,node,r,key,file,true);return}
      if(revision===artRevision)rememberArt(key,null);
      else{artFiles.delete(key);queueArtwork()}
    };
    image.src='assets/pulls/'+file+(retry?'?r='+Date.now():'');
  }
  function watchArt(v,item,r){
    const image=item.querySelector('img.itemArt');
    if(!image||!artFile(r?.art))return;
    image.addEventListener('error',()=>{
      if(!activeStrip(v)||!v.track.contains(image))return;
      const fallback=document.createElement('span');
      fallback.className='portrait starpic';
      fallback.innerHTML=icon(overviewSetup[state.record].art[state.pool]||'star',23);
      image.replaceWith(fallback);
      loadArt(v,fallback,r,artKey(state.record,r),r.art,true);
    },{once:true});
  }
  function queueArtwork(){
    if(!artRevision||artFrame||artRequest||state.pane!=='draw')return;
    artFrame=requestAnimationFrame(()=>{
      artFrame=0;
      const game=state.record,items=new Map();
      for(const v of [detail,mainStrip]){
        if(!activeStrip(v))continue;
        for(const node of v.track.querySelectorAll('.portrait.starpic')){
          if(loadingArt.has(node))continue;
          const r=stripEntry(v,Number(node.closest('[data-index]').dataset.index));
          if(!r)continue;
          const key=artKey(game,r),file=artFiles.get(key);
          if(file)loadArt(v,node,r,key,file);
          else if(file===undefined&&items.size<48){
            const {item='',name='',category=''}=r;
            if((name||item)&&[item,name,category].every(s=>typeof s==='string'&&s.length<=128))
              items.set(key,{item,name,category});
          }
        }
      }
      if(!items.size)return;
      const serial=++artSerial;
      artRequest={serial,game,keys:[...items.keys()],revision:artRevision,
        timer:setTimeout(()=>acceptArtwork({serial,game,files:[]}),5000)};
      host.postMessage({type:'artworkLookup',serial,game,items:[...items.values()]});
    });
  }
  function acceptArtwork(d){
    const req=artRequest;
    if(!req||d.serial!==req.serial||d.game!==req.game)return;
    clearTimeout(req.timer);artRequest=null;
    const files=Array.isArray(d.files)&&d.files.length===req.keys.length?d.files:[];
    req.keys.forEach((key,i)=>{
      if(artFile(files[i]))rememberArt(key,files[i]);
      else if(req.revision===artRevision)rememberArt(key,null);
    });
    queueArtwork();
  }
  function paintStrip(v,changed=-1){
    const el=v.el;
    if(!el?.isConnected||!v.perTile)return;
    const native=v.vertical?el.scrollTop:el.scrollLeft,offset=native*v.scale;
    const extent=v.vertical?el.clientHeight:el.clientWidth;
    const first=Math.max(0,Math.floor((offset+.01)/v.step));
    const last=Math.min(v.tiles-1,Math.floor((offset+extent-.01)/v.step));
    const start=Math.max(0,first-1),end=Math.min(v.tiles-1,last+1);
    rememberPosition(v);
    for(const child of [...v.track.children]){
      const c=Number(child.dataset.col);
      if(c<start||c>end)child.remove();
    }
    let node=v.track.firstElementChild;
    for(let col=start;col<=end;col++){
      const begin=col*v.perTile,stop=Math.min(begin+v.perTile,v.count);
      const exists=node&&Number(node.dataset.col)===col;
      const tile=exists?node:document.createElement('div');
      if(!exists){
        tile.className='ledgerCol';
        tile.dataset.col=col;
        tile.style.width=v.vertical?'100%':v.step+'px';
        if(v.vertical)tile.style.height='var(--pull-row)';
        if(v.kind==='list')tile.style.setProperty('--cards-per-row',v.perTile);
        v.track.insertBefore(tile,node);
      }else node=node.nextElementSibling;
      if(!exists||changed>=0&&stop>changed*segmentSize&&begin<(changed+1)*segmentSize){
        let html='';
        for(let i=begin;i<stop;i++){
          const entry=stripEntry(v,i);
          html+=entry?v.renderItem(entry):'<div class="pullPending" aria-hidden="true"></div>';
        }
        tile.innerHTML=html;
        let i=begin;
        for(const item of tile.children){
          item.dataset.index=i++;
          if(item.classList.contains('pullPending'))continue;
          if(!item.classList.contains('pityCard'))watchArt(v,item,stripEntry(v,i-1));
          item.setAttribute('role','listitem');
          item.setAttribute('aria-setsize',v.count);
          item.setAttribute('aria-posinset',i);
        }
        queueArtwork();
      }
      if(!exists||v.scale!==1)tile.style[v.vertical?'top':'left']=(col*v.step-offset+native)+'px';
    }
    if(v.kind==='detail'){
      v.start=first*v.perTile;v.stop=Math.min((last+1)*v.perTile,v.count);
      loadVisible(v);
    }
  }
  function bindStrip(v,el){
    if(!el||v.el===el)return;
    rememberPosition(v);
    disconnect(v);
    v.el=el;
    v.track=el.querySelector('.ledgerTrack');
    const axis=v.vertical?'scrollTop':'scrollLeft',pointer=v.vertical?'clientY':'clientX';
    layoutStrip(v,v.mark);
    v.observer=new ResizeObserver(observerChanged);
    function observerChanged(_,observer){
      if(v.el!==el||!el.isConnected){observer.disconnect();return}
      if(v.width===el.clientWidth&&v.height===el.clientHeight&&
        (v.kind!=='list'||(v.trackWidth===v.track.clientWidth&&v.label===cardLabel()))&&
        (v.kind!=='chart'||v.step===chartRow())&&(v.kind!=='detail'||v.step===detailRow()))return;
      layoutStrip(v,v.mark);
    }
    v.observer.observe(el);
    if(v.kind==='list')v.observer.observe(v.track);
    el.addEventListener('scroll',()=>{if(v.el===el)paintStrip(v)},{passive:true});
    // The horizontal supply breakdown also accepts a vertical mouse wheel.
    if(!v.vertical)el.addEventListener('wheel',e=>{
      if(e.ctrlKey||!v.travel||Math.abs(e.deltaX)>=Math.abs(e.deltaY))return;
      e.preventDefault();
      const factor=e.deltaMode===1?38:e.deltaMode===2?el.clientWidth:1;
      el.scrollLeft+=e.deltaY*factor/v.scale;
    },{passive:false});
    let drag;
    el.addEventListener('pointerdown',e=>{
      if(e.pointerType==='touch'||e.button!==0||!v.travel)return;
      const rect=el.getBoundingClientRect(),sx=rect.width/el.offsetWidth,sy=rect.height/el.offsetHeight;
      const left=rect.left+el.clientLeft*sx;
      if(e.clientX<left||e.clientX>=left+el.clientWidth*sx||e.clientY>=rect.top+el.clientHeight*sy)return;
      drag={start:e[pointer],offset:el[axis],id:e.pointerId,scale:v.vertical?sy:sx};
      el.setPointerCapture(e.pointerId);
      el.classList.add('dragging');
    });
    el.addEventListener('pointermove',e=>{
      if(drag?.id===e.pointerId)el[axis]=drag.offset+(drag.start-e[pointer])/drag.scale/v.scale;
    });
    el.addEventListener('lostpointercapture',e=>{
      if(drag?.id===e.pointerId){drag=null;el.classList.remove('dragging')}
    });
    el.addEventListener('keydown',e=>{
      if(e.altKey||e.ctrlKey||e.metaKey)return;
      if(v.vertical&&(e.key==='ArrowLeft'||e.key==='ArrowRight'))return;
      const step=v.step,screen=Math.max(1,Math.floor((v.vertical?el.clientHeight:el.clientWidth)/step))*step;
      const amount={ArrowRight:step,ArrowLeft:-step,ArrowDown:step,ArrowUp:-step,
        PageDown:screen,PageUp:-screen,Home:-v.travel,End:v.travel}[e.key];
      if(!Number.isFinite(amount))return;
      e.preventDefault();
      el[axis]=e.key==='Home'?0:e.key==='End'?v.travel/v.scale:el[axis]+amount/v.scale;
    });
    if(v.focused&&!panel||v.kind==='detail'&&v.focused){
      el.focus({preventScroll:true});v.focused=false;
    }
  }
  function mounted(){
    const strip=page.querySelector('.logGroup .ledgerStrip');
    if(strip&&mainStrip)bindStrip(mainStrip,strip);
    else if(state.pane==='draw'&&mainStrip){disconnect(mainStrip);mainStrip=null}
    if(panel==='allPulls'&&detail)bindStrip(detail,layer.querySelector('.pullRows'));
  }
  function detailItem(r){
    const amount=state.record==='hyg'?hygQuantity(r):null;
    const rank=state.record==='bh3'?(pullQuantity(r)?'×'+comma(pullQuantity(r)):r.category):
      state.record==='hyg'?(amount>1||hygMaterial(state.pool)?(amount?'×'+comma(amount):'数量未知'):r.category):
      state.record==='nap'?({'4':'S','3':'A','2':'B'})[r.rank]:(r.rank?r.rank+' 星':'');
    const thumb=pullPortrait(state.record,r,overviewSetup[state.record].art[state.pool]||'star');
    return '<div class="pullLine" title="'+esc(r.name)+'">'+thumb+'<span><b>'+esc(r.name)+(r.up?'<em>UP</em>':'')+'</b><small>'+esc(r.time)+'</small></span><strong>'+esc(rank||'')+'</strong></div>';
  }
  function details(){
    const d=detail;
    if(!d)return title('逐抽记录');
    rememberPosition(d);
    if(d.el)d.focused=document.activeElement===d.el;
    return title('逐抽记录')+'<div class="sectionNote pullNote"><span>'+drawName()+'　·　'+genres(state.record)[state.pool]+'　·　'+comma(d.count)+' 抽</span>'+
      button('retryDetail','读取失败，重试','textBtn','hidden')+'</div>'+stripMarkup(d,'card pullRows','逐抽记录');
  }
  function showDetails(book){
    const id=owner(),count=pool(state.pool).total;
    if(!count)return;
    const mark=detailMark?.owner===id?{...detailMark.mark}:firstPosition();
    if(mark.index&&detailMark?.count!==count)mark.index=Math.max(0,mark.index+count-detailMark.count);
    detail={owner:id,book:book.index,pool:state.pool,kind:'detail',vertical:true,renderItem:detailItem,
      count,cache:new Map(),failed:new Set(),mark,focused:true,start:mark.index,stop:mark.index+1};
    show('allPulls');
    loadVisible(detail);
  }
  function closeDetails(){
    if(!detail)return;
    rememberPosition(detail);
    detailMark={owner:detail.owner,mark:detail.mark,count:detail.count};
    disconnect(detail);
    detail=null;
  }
  function loadVisible(v){
    if(v!==detail||panel!=='allPulls'||state.pane!=='draw'||v.owner!==owner())return;
    const first=Math.floor(v.start/segmentSize),last=Math.floor((v.stop-1)/segmentSize);
    let next=-1,failed=false;
    for(let i=first;i<=last;i++){
      if(v.failed.has(i))failed=true;
      else if(!v.cache.has(i)&&next<0)next=i;
    }
    const retry=layer.querySelector('[data-do=retryDetail]');
    if(retry)retry.hidden=!failed;
    v.el?.setAttribute('aria-busy',String(next>=0));
    if(request||next<0)return;
    detailOrigin={view:v,target:next};
    ask('detail:'+v.book+':'+v.pool+':'+next,false);
  }
  function acceptDetails(d){
    const origin=detailOrigin;
    detailOrigin=null;
    const v=detail;
    if(!v||panel!=='allPulls'||state.pane!=='draw'||owner()!==v.owner)return;
    // A closed/reopened drawer has a new identity, even for the same book.
    if(origin?.view!==v){loadVisible(v);return}
    const n=origin.target;
    if(d.result==='detail'&&d.page===n&&d.total===v.count&&Array.isArray(d.records)&&
      d.records.length===Math.min(segmentSize,v.count-n*segmentSize)){
      v.cache.set(n,d.records);
      const first=Math.floor(v.start/segmentSize),last=Math.floor((v.stop-1)/segmentSize);
      for(const key of v.cache.keys()){
        if(v.cache.size<=Math.max(8,last-first+3))break;
        if(key<first-1||key>last+1)v.cache.delete(key);
      }
      if(v.el)paintStrip(v,n);
    }else v.failed.add(n);
    loadVisible(v);
  }
  function panelFor(type){
    switch(type){
      case 'recordChooser':{
        const multiple=entries.filter(b=>entries.some(x=>x.key===b.key&&x.index!==b.index));
        return multiple.length?chooseGame(true)+group('切换记录账号',multiple.map(b=>tag('bookGame:'+b.index,
          '<span class="rText">'+caption(b.key)+'<small>UID '+accountName(b)+' · '+comma(b.total)+' 条</small></span>'+icon('check',18),b===current(),'row uidRow')).join('')):null;
      }
      case 'uids':return title('选择 UID')+group('',matched().map(b=>tag('book:'+b.index,'<span class="rText">UID '+accountName(b)+'</span>'+comma(b.total)+' 条'+icon('check',18),b===current(),'row uidRow')).join(''));
      case 'import':return importPanel();
      case 'importPreview':return importPreview();
      case 'historyUpdate':return progressPanel();
      case 'historyProblem':return problemPanel();
      case 'export':return exportPanel();
      case 'allPulls':return details();

      default:return null;
    }
  }

  function action(a,v,trusted){
    // A subsequent action (including leaving and returning) supersedes a
    // pending picker, even if the user ends up on the same game again.
    folderAttempt=null;
    if(a==='domain'&&v!==state.record||a==='pool'&&+v!==state.pool)clearPosition();
    if(['page','pick','nav','events'].includes(a))rememberPosition(mainStrip);
    if(['domain','recordChooser','import','export','book','bookGame','pickDraw','page','pick','nav','go','events'].includes(a)){
      useRunning=false;
      releaseWishOffer();
      if(panel==='import'&&!['import','pickDraw','export'].includes(a))releaseImport();
      if(queued){
        queued=null;
        if(state.pane==='draw'&&!panel)refresh();
      }
    }
    if(state.pane!=='draw')return false;
    if(['domain','book','bookGame','page','pick','nav'].includes(a)){
      selectReadAll();importOrigin=detailOrigin=commitOrigin=null;
    }
    const secure=trusted||window.lacrDesktop.inspect;
    const g=state.record,b=current();
    switch(a){
      case 'readAgain':error=false;loaded=false;refresh();break;
      case 'book':case 'bookGame':{
        if(request||panel!==(a==='book'?'uids':'recordChooser'))break;
        const next=entries.find(x=>x.index===+v&&(a==='bookGame'||x.key===g));
        if(!next)break;
        if(next.key!==g||next.uid!==b?.uid)clearPosition();
        chosen.set(next.key,next.uid);
        if(next.key!==g)changePage('draw',next.key);
        else{hide();render()}
        break;
      }
      case 'import':if(secure&&!v&&!request&&!panel)openImport();break;
      case 'miniImport':case 'miniBack':{
        const menu=currentImport();
        if(secure&&!v&&!request&&menu?.key==='hk4e'&&menu.mini===(a==='miniBack')){
          menu.mini=!menu.mini;
          show('import');
          layer.querySelector(menu.mini?'[data-do=pickMini]':'[data-do=miniImport]')?.focus();
        }
        break;
      }
      case 'pickMini':
        if(secure&&!v&&!request&&currentImport()?.mini){
          importOrigin={game:g,panel};
          ask('pickMini:hk4e');
        }
        break;
      case 'checkImport':if(secure&&!v)retryImportCheck();break;
      case 'changeImport':
        if(secure&&!v&&!request&&panel==='historyProblem'&&attempt?.game===g&&attempt.method)returnToImport();
        break;
      case 'export':
        if(!panel&&b&&!request){all=false;format=defaultExport();show('export')}
        break;
      case 'allBooks':if(secure&&panel==='export'&&b&&!request){all=!all;format=defaultExport();refresh(true)}break;
      case 'fileFmt':if(panel==='export'&&b&&!request&&Object.hasOwn(titles,v)&&(all?['42','local'].includes(v):Object.hasOwn(b.exports,v))){format=v;refresh(true)}break;
      case 'writeDraw':if(secure&&panel==='export'&&b&&amounts(format).allowed>0)ask('export:'+(all?'all':b.index)+':'+format);break;
      case 'backExport':case 'previewExport':case 'exportPreview':break;
      case 'readAll':case 'importReadAll':
        if(secure&&!v&&(a==='readAll'?!panel&&canStartUpdate():!request&&currentImport())&&Object.hasOwn(historyNames,g)){
          useRunning=false;
          selectReadAll(readAllFor===g?'':g);
        }
        break;
      case 'sync':if(secure&&!panel)beginUpdate(g);break;
      case 'cancelQueued':
        if(secure&&!panel&&queued){
          queued=null;
          refresh();
          page.querySelector('[data-do=sync]')?.focus();
        }
        break;
      case 'retryHistory':if(secure&&!v&&panel==='historyProblem')beginUpdate(g,false,true);break;
      case 'pasteHistory':
        if(secure&&!v){
          if(panel==='historyProblem')beginUpdate(g,true,true);
          else readFromImport('link');
        }
        break;
      case 'activityHistory':if(secure&&!v)readFromImport('activity');break;
      case 'wishQr':case 'wishAccount':{
        if(secure&&!v&&panel==='import'){readFromImport(a);break}
        const offer=wishChoice();
        if(secure&&!v&&offer&&(a==='wishQr'||offer.account))runUpdate(a+':'+offer.id);
        break;
      }
      case 'repickDraw':
        if(secure&&!request&&panel==='importPreview'&&canReselect(preview)){
          importOrigin={game:g,panel};
          ask(preview.fromMini?'pickMini:hk4e':'pick:'+g);
        }
        break;
      case 'importLocal':case 'syncAll':case 'pickDraw':{
        const emptyPick=a==='pickDraw'&&!panel&&!b&&loaded&&!error&&!Object.hasOwn(historyNames,g);
        if(secure&&!request&&!currentImport()?.mini&&(panel==='import'||emptyPick)&&(a==='pickDraw'||Object.hasOwn(sources,g))){
          importOrigin={game:g,panel};
          ask(a==='pickDraw'?'pick:'+g:'sync:'+(a==='syncAll'?'all':g));
        }
        break;
      }
      case 'commitDraw':
        if(secure&&!request&&panel==='importPreview'&&(preview?.added||preview?.filled)){
          commitOrigin={game:g,uid:b?.uid,pool:state.pool};
          ask('commit');
        }
        break;
      case 'discardDraw':if(!request){preview=null;hide();ask('discard')}break;
      case 'fullList':
        if(secure&&!v&&!panel&&b&&(!request||request.startsWith('detail:')))showDetails(b);
        break;
      case 'retryDetail':
        if(secure&&panel==='allPulls'&&detail?.failed.size){
          detail.failed.clear();
          detail.el?.focus({preventScroll:true});
          loadVisible(detail);
        }
        break;
      case 'importSource':case 'importDone':case 'exportDone':case 'uid':case 'retry':case 'syncFail':break;
      default:return false;
    }
    return true;
  }
  function receive(d){
    if(d?.type==='artworkReady'){
      artRevision++;
      for(const [key,file] of artFiles)if(!file)artFiles.delete(key);
      queueArtwork();return;
    }
    if(d?.type==='artworkLookup'){acceptArtwork(d);return}
    if(d?.type==='wishImport'){importOffer(d);return}
    if(d?.type==='ledgerProgress'){
      if(!updating()||cancelled||d.key!==state.record||panel!=='historyUpdate')return;
      const acquiring=d.acquiring===true;
      if(acquiring&&!request.startsWith('activity:')&&(!request.startsWith('update:')||!['hk4e','hkrpg'].includes(d.key)))return;
      if(attempt&&!acquiring&&(d.slot>1||d.page>1||d.received>0))attempt.partial=true;
      const wasAcquiring=status?.acquiring===true;
      status=acquiring?{acquiring:true}:d;
      if(acquiring!==wasAcquiring){refresh(true);return}
      if(acquiring)return;
      const [label,info]=progressText(),box=layer.querySelector('.historyStatus');
      if(box){box.firstElementChild.textContent=label;box.lastElementChild.textContent=info}
      return;
    }
    if(d?.type!=='ledger')return;
    const prev=request,online=updating();
    if(d.result==='detail'&&!prev.startsWith('detail:'))return;
    request='';
    if(prev.startsWith('detail:')){
      acceptDetails(d);
      restoreToolbar();
      return;
    }
    const visible=state.pane==='draw';
    if(cancelled&&(online||prev==='discard')){
      status=null;
      if(online&&d.result==='preview'){ask('discard',false);return}
      cancelled=false;
      if(visible&&panel==='historyUpdate'&&attempt?.game===state.record)beginUpdate(state.record,false,true);
      else if(visible)refresh();
      return;
    }
    if(prev.startsWith('sync:')||filePick(prev)){
      const origin=importOrigin;
      importOrigin=null;
      const reselect=origin?.panel==='importPreview';
      if(!visible||origin?.game!==state.record||origin.panel!==panel){
        if(reselect)preview=null;
        if(d.result==='preview'||reselect)ask('discard',false);
        if(visible)refresh();
        return;
      }
      if(reselect&&d.result!=='cancelled'){
        preview=null;
        if(d.result!=='preview'){
          hide();
          if(prev==='pickMini:hk4e')openImport(false,true);
        }
      }
    }
    if(online){
      const last=status;
      status=null;
      if(!visible||panel!=='historyUpdate'||attempt?.game!==state.record||d.result==='cancelled'){
        attempt=null;
        if(panel==='historyUpdate')hide();
        if(d.result==='preview')ask('discard',false);
        if(visible)refresh();
        return;
      }
      restoreToolbar();
      if(d.result==='napStatistics'&&attempt.viaLink&&state.record==='nap'){
        returnToImport(true);
        return;
      }
      if(d.result==='wishPromptClosed'&&wishRequest(prev)){
        returnToImport(attempt.statsPage);
        return;
      }
      if(Object.hasOwn(libraryProblems,d.result)){
        preview=null;attempt=null;
        hide();refresh();notify(libraryProblems[d.result]);
        return;
      }
      if(d.result==='historyEmpty'){
        const source=methodLabel();
        preview=null;
        hide();refresh();
        notify(source+'官方记录页返回空列表，本次未写入。请稍后再查。');
        return;
      }
      if(d.result!=='preview'){
        problem=d.result;
        attempt.wishRecovery=wishOffer(prev,d);
        // Only a known pool name and a bounded page number reach the dialog.
        const names=historyNames[state.record];
        if(last?.key===state.record&&names&&Object.hasOwn(names,last.pool)&&
           Number.isInteger(last.page)&&last.page>0&&last.page<=1200&&
           !['noInstall','noPage','pageNotUpdated','wrongPage','pageBusy'].includes(problem))
          failedAt=names[last.pool]+' · 第 '+last.page+' 页';
        show('historyProblem');return
      }
      presentPreview(d);return;
    }
    if(d.result==='ok'){
      entries=d.accounts;error=false;loaded=true;
      if(prev==='read'){
        const pending=queued;
        queued=null;
        if(pending&&visible&&!panel&&state.record===pending.game){
          attempt=pending;
          refresh();
          beginUpdate(pending.game,false,true);
          return;
        }
        runningChanged();
      }
      if(prev==='commit'){
        const update=preview,origin=commitOrigin;
        const follow=visible&&origin?.game===state.record&&panel==='importPreview';
        preview=null;
        if(panel==='importPreview')hide();
        const target=update&&entries.find(b=>b.key===(update.targetKey||update.keys[0])&&
          (update.online?b.uid===update.uid:(update.count===1||update.affected===1)&&b.index===update.targetIndex));
        if(follow&&target){
          chosen.set(target.key,target.uid);
          if(state.record!==target.key){
            selectReadAll();state.record=target.key;state.pool=0;state.history=false;state.alt=false;
          }
        }else if(follow&&origin.uid&&matched().some(b=>b.uid===origin.uid)){
          chosen.set(origin.game,origin.uid);
        }else if(follow&&!current()&&update?.keys.length){
          selectReadAll();state.record=update.keys[0];state.pool=0;state.history=false;
        }
        if(follow&&(origin.game!==state.record||origin.uid!==current()?.uid||origin.pool!==state.pool))clearPosition();
        const subject=target?caption(target.key)+' · UID '+accountName(target)+' · ':
          update?.count>1?(update.affected||update.count)+' 个 UID · ':'';
        notify(subject+(update?.online?'已更新 ':'已合并 ')+comma(update?.added||0)+' 条新记录'+(update?.filled?'，补全 '+comma(update.filled)+' 条':''));
      }
      if(visible)refresh();
      return;
    }
    queued=null;
    if(d.result==='locked')error=true;
    if(d.result==='preview'){
      if(visible&&(filePick(prev)||prev.startsWith('sync:')))presentPreview(prev==='pickMini:hk4e'?{...d,fromMini:true}:d);
      else ask('discard',false);
      return;
    }
    if(visible)refresh();
    if(['exported','verified'].includes(d.result)&&panel==='export'||d.result==='expired'&&panel==='importPreview')hide();
    const message={...libraryProblems,expired:'确认超时，请重新读取记录',invalid:'无法读取文件，请检查格式、大小和访问权限',
      planetInvalid:'无法读取备份。请先关闭 Lotus，再选择国服单人记录库',commitError:'保存失败，原记录已保留。请检查磁盘空间和写入权限后重试。',
      unsupported:'未找到兼容的国服正式服记录',busy:'正在处理其他记录',empty:'未找到本机记录，可从文件导入',
      exportMismatch:'导出校验未通过，未写入文件。原记录已保留。',
      exportRegion:'部分记录缺少区服，未写入文件。原记录已保留。',
      exportLimit:'超过 48 MiB，未写入文件。请按账号分别导出',
      exported:'已导出记录',saveError:'导出失败，请选择可写入的本机目录',verified:'已验证示例记录导出'}[d.result];
    if(prev==='pickMini:hk4e'&&['unsupported','empty'].includes(d.result))notify('文件缺少逐抽明细或包含其他游戏记录，请重新导出《原神》国服的 UIGF 文件。');
    else if(message)notify(message)
  }
  host.addEventListener('message',e=>receive(e.data));
  window.lacrLedger={initialGame,runningChanged,choosingFolder,folderFinished,pools:key=>names[key],uid,pool,summary,action,panelFor,closePanel,hero,empty:emptyState,detailButton,strip,mounted,label,scope,
    get saving(){return request==='commit'},get ready(){return loaded&&!request}};
})();
