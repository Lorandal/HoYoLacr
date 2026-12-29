'use strict';
(() => {
  const host = window.chrome?.webview;
  if (location.origin !== 'https://lacr.invalid' || !host) return;
  const prefKey = 'lacr.desktop.preferences.v1';
  const sys = new Set(['min','max','closeApp']);
  document.documentElement.classList.add('desktopApp');
  const edges=document.createElement('div');
  edges.className='frameEdges';
  edges.setAttribute('aria-hidden','true');
  for(const side of ['n','s','w','e','nw','ne','sw','se']){
    const edge=document.createElement('i');
    edge.className=side;
    edge.style.cursor=side+'-resize';
    edge.addEventListener('pointerdown',e=>{
      if(e.isTrusted && e.button===0 && !window.lacrDesktop.maximized){
        e.preventDefault();host.postMessage('resize');
      }
    });
    edges.append(edge);
  }
  document.body.append(edges);
  const inCaption=target=>!panel&&target instanceof Element&&bar.contains(target)&&
    !target.closest('button,a,input,[role=button],[data-do],[inert]');
  let press=null;
  bar.addEventListener('pointerdown',e=>{
    if(!e.isTrusted||!e.isPrimary||e.button!==0||!inCaption(e.target))return;
    press={id:e.pointerId,x:e.clientX,y:e.clientY};
    bar.setPointerCapture(e.pointerId);
  });
  bar.addEventListener('pointermove',e=>{
    if(!e.isTrusted||press?.id!==e.pointerId||!(e.buttons&1)||panel)return;
    if(Math.hypot(e.clientX-press.x,e.clientY-press.y)<3)return;
    press=null;
    if(bar.hasPointerCapture(e.pointerId))bar.releasePointerCapture(e.pointerId);
    host.postMessage('drag');
  });
  for(const type of ['pointerup','pointercancel','lostpointercapture'])bar.addEventListener(type,e=>{
    if(press?.id===e.pointerId)press=null;
  });
  bar.addEventListener('dblclick',e=>{
    if(e.isTrusted&&e.button===0&&inCaption(e.target))host.postMessage('max');
  });
  let previous = '', lastUnsaved = '';
  try {
    const pref = JSON.parse(localStorage.getItem(prefKey) || '{}');
    state.newsOn = pref.newsOn !== false;
    state.lastGame = pref.lastGame !== false;
    if (state.lastGame && ids.includes(pref.game)) state.g = pref.game;
  } catch {}
  window.lacrDesktop = {
    maximized:false, inspect:false,
    command(name) {
      if (!sys.has(name)) return false;
      host.postMessage(name);
      return true;
    },
    remember(s) {
      if (!window.lacrGames?.initialized) return;
      const game = s.lastGame && ids.includes(s.g) ? s.g : null;
      const value = JSON.stringify({lastGame:s.lastGame, game, newsOn:s.newsOn});
      if (previous === value) { lastUnsaved=''; return; }
      try {
        localStorage.setItem(prefKey,value);
        previous=value;
        lastUnsaved='';
      } catch {
        if (lastUnsaved!==value) notify('设置未保存，仅当前窗口有效');
        lastUnsaved=value;
      }
    }
  };
  let galleryRequest=0;
  window.gallerySend=(action,game,options={})=>{
    if((action!=='close'&&(state.pane!=='screenshots'||game!==state.shotGame))||!['scan','folder','reveal','export','choose','reset','close'].includes(action))return false;
    if(['choose','reset','export','folder','reveal'].includes(action)&&!navigator.userActivation.isActive&&!window.lacrDesktop.inspect)return false;
    host.postMessage({type:'gallery',request:++galleryRequest,action,game,page:1,
      ids:options.ids||(options.id?[options.id]:[]),confirmed:false});
    return true;
  };
  host.addEventListener('message',event=>{
    if(event.data?.type==='galleryReply'){
      if(event.data.request===galleryRequest)window.lacrShots.receive({...event.data.payload,custom:event.data.custom===true});
      return;
    }
    if(event.data?.type==='frame'){
      const classes=document.documentElement.classList;
      classes.toggle('systemGlass',event.data.glass===true);
      classes.toggle('frameActive',event.data.active===true);
      return;
    }
    if (event.data === 'inspection') { window.lacrDesktop.inspect=true; return; }
    if (event.data === 'maximized' || event.data === 'restored') {
      window.lacrDesktop.maximized = event.data === 'maximized';
      edges.hidden=window.lacrDesktop.maximized;
      header();
    } else if (event.data === 'linkFailed') notify('无法打开浏览器，请检查默认浏览器设置');
  });
})();
