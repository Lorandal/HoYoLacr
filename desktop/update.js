'use strict';
(() => {
  const host=window.chrome?.webview;
  if(!host||!window.lacrDesktop||location.origin!=='https://lacr.invalid')return;
  const installed=document.querySelector('meta[name="lacr-build"]')?.content||'开发版';
  const sources={gitlab:'GitLab',github:'GitHub'};
  const stages=['idle','checking','current','available','fetching','ready','failed'];
  let info={source:'gitlab',stage:'idle',version:'',notes:'',progress:0,resources:'waiting',message:''};
  let pending='',resourcePending=false,packageTap=false;
  const isPackage=()=>['available','fetching','ready'].includes(info.stage)||info.stage==='failed'&&!!info.version;
  const switchingLocked=()=>!!pending||['checking','fetching'].includes(info.stage);
  const updateAction=()=>({
    idle:['check','检查更新'],checking:['','正在检查…'],current:['check','检查更新'],
    available:['download','下载更新'],fetching:['cancel','取消下载'],ready:['install','安装并重启'],
    failed:info.version?['download','重新下载']:['check','重新检查']
  })[info.stage];
  function summary(){
    const {stage,version,notes,message}=info;
    const prefix=notes.match(/^(Beta\.(\d+\.\d+\.\d+\.\d+)_[A-F0-9]{7})\s+/);
    const full=prefix&&prefix[2]===version?prefix[1]:version;
    const details=full===version?notes:notes.slice(prefix[0].length);
    const heading={
      idle:'当前版本',checking:'正在检查更新',current:'已是最新版本',available:'发现新版本',
      fetching:'正在下载更新',ready:'更新包已下载',failed:version?'更新失败':'检查更新失败'
    }[stage];
    const [command,label]=updateAction();
    const caption=({install:'准备安装…',cancel:'正在取消…',download:'准备下载…',check:'正在检查…'})[pending]||label;
    const action=command?button('appUpdate:'+command,caption,'updateAction '+(command==='cancel'?'secondary':'primary'),
      pending?'disabled':''):'';
    return '<div class="updateHeader"><div role="status" tabindex="-1"><b>'+heading+'</b><small>'+
      esc(isPackage()?full:installed)+'</small></div>'+action+'</div>'+
      (stage==='fetching'?'<div class="updateProgress"><progress aria-label="更新下载进度" max="100"></progress><span></span></div>':'')+
      (message?'<p role="status" class="updateMessage'+(stage==='failed'?' error':'')+'">'+esc(message)+'</p>':'')+
      (isPackage()&&details?'<div class="updateNotes" role="region" aria-label="更新内容">'+esc(details)+'</div>':'');
  }
  function options(){
    const choices=Object.entries(sources).map(([key,label])=>button('appUpdate:source:'+key,label,'',
      'aria-pressed="'+(key===info.source)+'" '+(switchingLocked()?'disabled':''))).join('');
    const status={waiting:'',fetching:'正在准备…',ready:'已就绪',failed:'准备失败'}[info.resources];
    const retry=!resourcePending&&['failed','waiting'].includes(info.resources);
    const detail=retry&&info.resources==='failed'&&typeof info.resourceMessage==='string'?info.resourceMessage:'';
    return '<div class="updateLine"><span>更新源</span><div class="updateSources" role="group" aria-label="更新源">'+choices+'</div></div>'+
      '<div class="updateLine"><span>离线资源</span><small role="status" data-resource-status tabindex="-1">'+(resourcePending?'正在准备…':status)+'</small>'+
      (retry?button('appUpdate:resources',status?'重试':'准备资源','textBtn',
        'aria-label="'+(status?'重新准备':'准备')+'离线资源"'+(detail?' aria-describedby="resourceFailure"':'')+(pending==='install'?' disabled':'')):'')+'</div>'+
      (detail?'<p id="resourceFailure" class="updateMessage error" role="status">'+esc(detail)+'</p>':'');
  }
  const seenKey='lacr.update.seen.v1';
  let seen='';
  try{seen=localStorage.getItem(seenKey)||''}catch{}
  function badge(){
    const label=info.stage==='ready'?'可安装':info.stage==='available'?'有新版本':'';
    const account=document.querySelector('.pick.account'),face=account?.querySelector('.accountFace');
    const unread=label&&info.version&&seen!==info.version;
    const tools=bar.querySelector('.tools');
    if(tools){
      let shortcut=tools.querySelector('.updateShortcut');
      if(unread){
        if(!shortcut){
          shortcut=document.createElement('button');
          shortcut.type='button';
          shortcut.className='updateShortcut';
          shortcut.dataset.do='viewUpdate';
          tools.prepend(shortcut);
        }
        shortcut.textContent=info.stage==='ready'?'更新就绪':label;
        shortcut.title='查看启动器更新（'+info.version+'）';
        shortcut.setAttribute('aria-label',shortcut.textContent+'，'+shortcut.title);
      }else shortcut?.remove();
    }
    if(face){
      const dot=face.querySelector('.appUpdateDot');
      if(unread){
        if(!dot)face.insertAdjacentHTML('beforeend','<span class="appUpdateDot" aria-hidden="true"></span>');
        account.setAttribute('aria-description',info.stage==='ready'?'启动器更新包已下载，可在设置中安装':'启动器有新版本，可在设置中查看');
      }else{
        dot?.remove();
        account.removeAttribute('aria-description');
      }
    }
    const slot=layer.querySelector('[data-do=prefs] .rVal');
    if(!slot)return;
    let mark=slot.querySelector('.appUpdateNotice');
    if(!label){mark?.remove();return}
    if(!mark){mark=document.createElement('span');mark.className='appUpdateNotice';slot.prepend(mark)}
    mark.textContent=label;
  }
  function paint(progressOnly=false){
    if(panel!=='prefs'){if(!progressOnly)badge();return}
    const card=layer.querySelector('.appUpdate .card');
    if(!card)return;
    if(!progressOnly){
      const focus=card.contains(document.activeElement)?document.activeElement:null;
      const keyboard=focus?.matches(':focus-visible');
      const previous=card.querySelector('.updateNotes'),offset=previous?.scrollTop;
      card.innerHTML=summary()+options();
      const notes=card.querySelector('.updateNotes');
      if(notes&&notes.scrollHeight>notes.clientHeight){
        notes.tabIndex=0;
        if(previous?.textContent===notes.textContent)notes.scrollTop=offset;
      }
      if(focus){
        const resourceFocus=keyboard&&focus.matches('[data-resource-status],[data-do="appUpdate:resources"]');
        const target=resourceFocus?(card.querySelector('[data-do="appUpdate:resources"]:enabled')||card.querySelector('[data-resource-status]')):
          focus===previous?notes:[...card.querySelectorAll('button:enabled')].find(b=>b.dataset.do===focus.dataset.do);
        // Keep Tab near the update. Never move focus to a new installation
        // action just because a download happened to finish.
        (target||(keyboard?card.querySelector('.updateHeader [role=status]'):null))?.focus({preventScroll:true});
      }
    }
    if(!document.hidden&&info.version&&seen!==info.version&&['available','ready'].includes(info.stage)){
      seen=info.version;
      try{localStorage.setItem(seenKey,seen)}catch{}
    }
    badge();
    const track=card.querySelector('progress');
    if(track){track.value=info.progress;track.nextElementSibling.textContent=info.progress+'%'}
  }
  function click(event){
    const target=event.target.closest('button');
    if(!target)return;
    event.stopPropagation();
    if(!event.isTrusted||panel!=='prefs'||target.disabled||!event.currentTarget.contains(target)||
       event.currentTarget!==layer.querySelector('.appUpdate'))return;
    const action=target.dataset.do;
    let command='';
    if(action==='appUpdate:resources'&&!resourcePending&&pending!=='install'&&['waiting','failed'].includes(info.resources)){
      command='resources';
      resourcePending=true;
    }else if(!pending){
      const other=info.source==='gitlab'?'github':'gitlab';
      const [available]=updateAction();
      if(!switchingLocked()&&action==='appUpdate:source:'+other)command='source:'+other;
      else if(available&&action==='appUpdate:'+available)command=available;
      // A fast second tap on Download/Cancel cannot accept installation.
      if(!command||command==='install'&&event.detail>1&&packageTap)return;
      if(event.detail)packageTap=command==='download'||command==='cancel'||command==='install';
      pending=command;
    }
    if(!command)return;
    paint();
    try{host.postMessage('appUpdate:'+command)}
    catch{
      if(command==='resources')resourcePending=false;
      else pending='';
      paint();notify('操作失败，请重试');
    }
  }
  function mount(type,el,before){
    if(type==='account'){badge();return}
    if(type!=='prefs')return;
    // A background refresh replaces the entire drawer, even between the
    // two clicks. Touch counts can also span two separate visits to Settings.
    if(before!=='prefs')packageTap=false;
    const card=document.createElement('section');
    card.className='group appUpdate';
    card.innerHTML='<h3>启动器更新</h3><div class="card"></div>';
    const body=el.querySelector('.drawerScroll');
    if(body.firstElementChild)body.firstElementChild.after(card);
    else body.append(card);
    card.addEventListener('click',click);
    card.addEventListener('keydown',e=>{
      if(e.repeat&&['Enter',' '].includes(e.key)&&e.target.closest('button'))e.preventDefault();
    });
    paint();
  }
  host.addEventListener('message',({data:d})=>{
    if(d?.type!=='appUpdate'||!['gitlab','github'].includes(d.source)||!stages.includes(d.stage)||
       !['waiting','fetching','ready','failed'].includes(d.resources)||typeof d.version!=='string'||
       (d.version?!/^\d{1,5}(?:\.\d{1,5}){3}$/.test(d.version):['available','fetching','ready'].includes(d.stage))||
       typeof d.notes!=='string'||typeof d.message!=='string'||!Number.isInteger(d.progress)||d.progress<0||d.progress>100)return;
    const previous=pending,wasPreparing=resourcePending;
    const resourceChanged=d.resources!==info.resources;
    if(resourceChanged||d.resources==='failed'&&d.stage===info.stage&&d.progress===info.progress)resourcePending=false;
    // Resource and update replies can arrive independently. A progress
    // report already in flight does not acknowledge a cancellation.
    if(d.source!==info.source)pending='';
    else if(pending==='cancel'){if(d.stage!=='fetching')pending=''}
    else if(pending==='install'){if(d.stage!=='ready'||d.message)pending=''}
    else if(pending==='download'){if(['fetching','ready','failed'].includes(d.stage))pending=''}
    else if(!resourceChanged||d.stage!==info.stage||d.message!==info.message)pending='';
    const onlyProgress=wasPreparing===resourcePending&&previous===pending&&
      ['source','stage','version','notes','message','resources','resourceMessage'].every(k=>info[k]===d[k]);
    info=d;
    paint(onlyProgress);
  });
  document.addEventListener('visibilitychange',()=>{
    if(!document.hidden&&panel==='prefs')paint(true);
  });
  window.lacrUpdate=Object.freeze({mount,badge});
})();
