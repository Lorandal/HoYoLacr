'use strict';
const motion=(()=>{
  const reduce=matchMedia('(prefers-reduced-motion: reduce)');
  const ease='cubic-bezier(.22,.85,.25,1)';
  const running=new WeakMap(),managed=new WeakSet();
  const active=a=>a?.playState==='running'||a?.playState==='paused';
  let opening,leaving,enteringPage;
  let pointer=true;
  document.addEventListener('pointerdown',()=>pointer=true,true);
  document.addEventListener('keydown',()=>pointer=false,true);
  reduce.addEventListener('change',()=>{
    if(!reduce.matches)return;
    for(const animation of document.getAnimations())if(managed.has(animation))animation.cancel();
    clearExit();
  });
  function move(el,frames,duration,curve=ease,delay=0){
    if(!el||!el.animate||reduce.matches)return;
    const animation=el.animate(frames,{duration,easing:curve,delay,fill:'backwards'});
    managed.add(animation);
    return animation;
  }
  function y(el){const t=getComputedStyle(el).transform;return t==='none'?0:new DOMMatrixReadOnly(t).m42}
  function track(el,base,goal,v=0,settle=.28,damping=1){
    if(!el)return;
    const prior=running.get(el);
    if(prior&&prior.animation.playState==='running'){
      const now=(prior.animation.currentTime||0)/1000;
      v=(prior.value(now+.001)-prior.value(now))/.001;
    }
    prior?.animation.cancel();
    const delta=base-goal;
    if(reduce.matches||!Number.isFinite(delta)||Math.abs(delta)<.2&&Math.abs(v)<25)return;
    const w=7.5/settle, damp=w*damping, freq=w*Math.sqrt(1-damping*damping);
    const curve=t=>Math.exp(-damp*t)*(freq===0?delta+(v+damp*delta)*t:
      delta*Math.cos(freq*t)+(v+damp*delta)*Math.sin(freq*t)/freq);
    const seconds=Math.min(.295,settle*1.23);
    const frames=Array.from({length:43},(_,i)=>({
      transform:'translate3d(0,'+(goal+(i===42?0:curve(seconds*i/42)))+'px,0)'
    }));
    const animation=move(el,frames,seconds*1000,'linear');
    if(!animation)return;
    running.set(el,{animation,value:curve});
    const clean=()=>{if(running.get(el)?.animation===animation)running.delete(el)};
    animation.onfinish=animation.oncancel=clean;
  }
  function slidePlate(plate,position){
    const a=y(plate);
    const slot=Number(position.match(/calc\((-?\d+)/)?.[1]||0);
    const height=parseFloat(getComputedStyle(plate).height)+parseFloat(getComputedStyle(plate.parentElement).rowGap);
    plate.style.transform=position;
    track(plate,a,slot*height,0,Math.min(.24,.21+Math.abs(slot*height-a)*.00016));
  }
  const panelBody=section=>section.querySelector(':scope>.modal')||section;
  function pose(el){
    const style=getComputedStyle(el);
    return {transform:style.transform,opacity:style.opacity};
  }
  function clearExit(){
    if(!leaving)return;
    leaving.shade.remove();
    leaving.slide?.cancel();
    leaving.fade?.cancel();
    leaving=null;
  }
  function panelIn(el,prior){
    if(!el)return;
    const body=panelBody(el),shade=el.parentElement;
    if(prior===panel){
      // refresh() replaces the nodes, even when only a status line changed.
      // Keep both timelines instead of jumping to the end or replaying them.
      if(active(opening?.slide))opening.slide.effect.target=body;
      if(active(opening?.fade))opening.fade.effect.target=shade;
      return;
    }
    const returning=leaving?.back===panel&&leaving.name===prior;
    const resume=leaving?.name===panel&&active(leaving.slide)?pose(leaving.body):null;
    const opacity=leaving?getComputedStyle(leaving.shade).opacity:0;
    if(!returning)clearExit();
    const drawer=el.matches('.drawer'),pop=el.matches('.popover'),nested=opening?.drawer;
    opening={drawer};
    if(returning||!pointer||document.hidden)return;
    if(reduce.matches){opening.slide=body.animate([{opacity:.1},{opacity:1}],{duration:105});return}
    const start=resume||(drawer?{transform:'translateX('+(nested?22:76)+'px)',opacity:.2}:
      {transform:pop?'translate(-10px,10px) scale(.91)':'translateY(8px) scale(.96)',opacity:0});
    opening.slide=move(body,[start,{transform:'none',opacity:1}],resume?175:drawer?280:pop?185:225,'cubic-bezier(.23,1,.32,1)');
    if(!prior)opening.fade=move(shade,[{opacity},{opacity:1}],135);
  }
  function panelOut(back=''){
    const old=layer.firstElementChild;
    const current=opening;
    opening=null;
    // Escape must discard the live image immediately, including pending loads.
    if(!old||document.hidden||reduce.matches||(!pointer&&panel==='shotPreview'))return;
    const el=panelBody(old.firstElementChild);
    const from=pose(el),opacity=getComputedStyle(old).opacity;
    current?.slide?.cancel();current?.fade?.cancel();
    clearExit();
    old.setAttribute('aria-hidden','true');old.inert=true;old.classList.add('dismissing');
    const surface=document.querySelector('#surface');
    for(const control of old.querySelectorAll('[data-do]'))control.removeAttribute('data-do');
    // The restored parent takes focus and owns the single backdrop immediately.
    if(back){old.style.backgroundColor='transparent';old.style.zIndex='9'}
    surface.insertBefore(old,layer);
    const side=el.matches('.drawer'),duration=side?225:185;
    const end=side?'translateX(76px)':el.matches('.popover')?'translate(-10px,10px) scale(.91)':'translateY(8px) scale(.96)';
    // Opacity is inherited visually. Fading the body as well as the backdrop
    // squared the fade and made a 160 ms exit nearly invisible after 50 ms.
    const slide=move(el,[from,{transform:end,opacity:from.opacity}],duration,'cubic-bezier(.3,.05,.55,1)');
    const fade=move(old,[{opacity},{opacity:0}],duration,'cubic-bezier(.35,0,.65,1)');
    if(!fade){old.remove();return}
    leaving={name:panel,back,body:el,shade:old,slide,fade};
    fade.onfinish=fade.oncancel=()=>{old.remove();if(leaving?.shade===old)leaving=null};
  }
  function pageIn(before){
    if(!pointer||!page.firstElementChild){enteringPage?.cancel();clearExit();return}
    if(before===state.pane||active(enteringPage))return;
    if(reduce.matches){enteringPage=page.animate([{opacity:.6},{opacity:1}],{duration:95});return}
    enteringPage=move(page,[{opacity:.5,transform:'translateY(8px) scale(.995)'},{opacity:1,transform:'none'}],225);
    enterRows();
  }
  function enterRows(){
    if(!pointer||reduce.matches)return;
    const list=page.querySelectorAll('.dailyGrid>.note,.eventRow,.roleList>.role');
    for(const [i,row] of [...list].slice(0,14).entries()){
      move(row,[{opacity:.3,translate:'0 5px'},{opacity:1,translate:'0 0'}],200,ease,Math.min(i,3)*30);
    }
  }
  function segmentPosition(tab){
    if(!tab)return null;
    // A second click can arrive between frames. Carry the painted position
    // across the redraw, in local CSS pixels even when the window is scaled.
    const plate=tab.parentElement.querySelector('.segmentPlate');
    const matrix=plate&&new DOMMatrixReadOnly(getComputedStyle(plate).transform);
    return {action:tab.dataset.do,plate,left:plate?plate.offsetLeft+matrix.m41:tab.offsetLeft,
      width:plate?plate.offsetWidth*matrix.a:tab.offsetWidth};
  }
  function moveSegment(tab,prior){
    if(!tab||!prior||!pointer||reduce.matches)return;
    if(tab.dataset.do===prior.action){
      // A host reply can replace the view mid-slide without changing the tab.
      if(prior.plate&&!prior.plate.isConnected)tab.parentElement.append(prior.plate);
      return;
    }
    const x=prior.left-tab.offsetLeft,width=tab.offsetWidth;
    if(!width||!prior.width||Math.abs(x)<.25&&Math.abs(width-prior.width)<.25)return;
    const plate=document.createElement('i');
    plate.className='segmentPlate';plate.setAttribute('aria-hidden','true');
    Object.assign(plate.style,{left:tab.offsetLeft+'px',top:tab.offsetTop+'px',
      width:width+'px',height:tab.offsetHeight+'px'});
    tab.parentElement.append(plate);
    const animation=move(plate,[{transform:'translateX('+x+'px) scaleX('+prior.width/width+')'},
      {transform:'none'}],180,'cubic-bezier(.23,1,.32,1)');
    if(!animation)plate.remove();
    else animation.onfinish=animation.oncancel=()=>plate.remove();
  }
  function poolPosition(before=false){
    if(state.pane!=='draw'||document.hidden)return;
    const tab=page.querySelector('.logGroup .poolTabs>.poolTab.on'),ink=tab?.querySelector('.poolInk');
    if(!ink)return;
    const index=Number(tab.dataset.do.split(':')[1]);
    // The action updates state before replacing the previous tab's DOM.
    if(before&&index===state.pool&&!ink.getAnimations().some(active))return;
    // Capture the painted selection, including an unfinished slide. All
    // distances are local to the tab group, independent of page scale/scroll.
    const tabs=tab.parentElement,box=tabs.getBoundingClientRect(),line=ink.getBoundingClientRect();
    if(!box.width||!line.width)return;
    const scale=tabs.offsetWidth/box.width;
    const nodes=[ink,page.querySelector('.logGroup>:is(.vertical,.noPlot,.ledgerStrip,.plot,.tableRows)'),
      page.querySelector('.poolSummary .readings')];
    return {game:state.record,title:page.querySelector('.heroTitle')?.textContent,
      index,nodes,
      center:(line.left+line.width/2-box.left)*scale,width:line.width*scale,
      animations:nodes.map(el=>el?.getAnimations().find(a=>managed.has(a)&&active(a)))};
  }
  function movePool(from){
    if(!from||reduce.matches||!pointer)return;
    const to=poolPosition();
    if(!to||from.game!==to.game||from.title!==to.title||to.index!==state.pool)return;
    if(from.index===to.index){
      // An asynchronous ledger refresh may replace the strip during a slide.
      from.animations.forEach((a,i)=>{if(a&&to.nodes[i]&&active(a))a.effect.target=to.nodes[i]});
      return;
    }
    const [ink,records,readings]=to.nodes,dir=Math.sign(to.index-from.index);
    const quick=!!from.animations[0];
    from.animations.forEach(a=>a?.cancel());
    move(ink,[{translate:(from.center-to.center)+'px 0',scale:(from.width/to.width)+' 1'},
      {translate:'0 0',scale:'1 1'}],quick?145:185);
    for(const el of [records,readings]){
      const dx=dir*(el===records?8:5)*(quick ? .5 : 1);
      move(el,[{translate:dx+'px 0',opacity:quick ? .94 : .82},{translate:'0 0',opacity:1}],quick?110:155);
    }
  }
  function beforeRefresh(){
    if(!pointer||reduce.matches)return null;
    const checked=new Map();
    for(const el of document.querySelectorAll('#page [role=switch],#layer [role=switch]')){
      const node=el.querySelector('.switch');
      if(!node)continue;
      checked.set(el.dataset.do,{node,value:el.ariaChecked,moving:node.getAnimations({subtree:true}).some(active),
        color:getComputedStyle(node).backgroundColor,thumb:getComputedStyle(node,'::after').transform});
    }
    const tab=page.querySelector('.segments .on'), details=layer.querySelector('.pathDetail');
    return {checked,tab:segmentPosition(tab),scope:segmentPosition(page.querySelector('.eventKinds .on')),
      details:!!details,pool:poolPosition(true)};
  }
  function afterRefresh(prev){
    if(!prev)return;
    for(const el of document.querySelectorAll('#page [role=switch],#layer [role=switch]')){
      const from=prev.checked.get(el.dataset.do);
      if(!from||from.value===el.ariaChecked&&!from.moving)continue;
      const current=el.querySelector('.switch');
      if(!current||current===from.node)continue;
      current.style.setProperty('--switch-color',from.color);
      current.style.setProperty('--switch-thumb',from.thumb);
      current.classList.add('resuming');
      current.getBoundingClientRect();
      current.classList.remove('resuming');
      current.style.removeProperty('--switch-color');
      current.style.removeProperty('--switch-thumb');
    }
    if(!prev.details)move(layer.querySelector('.pathDetail'),[{opacity:.1,transform:'translateY(-6px)'},{opacity:1,transform:'none'}],175);
    moveSegment(page.querySelector('.segments .on'),prev.tab);
    moveSegment(page.querySelector('.eventKinds .on'),prev.scope);
    movePool(prev.pool);
  }
  return {get keyboard(){return !pointer},move,track,slidePlate,panelIn,panelOut,pageIn,enterRows,beforeRefresh,afterRefresh,reduce};
})();

window.lacrMedia=(()=>{
  let timer=0, preloadTimer=0, active=true, video=null, url='', choice='', warm=null;
  let frozen=null,retire=0,pendingPic=null;
  const desktop=location.origin==='https://lacr.invalid';
  const bundled=g=>desktop?null:'assets/'+g+'-wall.webm';
  const interval=6000, videos=new Map(desktop?[]:ids.map(g=>[g,bundled(g)])), disable=new Set();
  const paused=()=>document.hidden||!active||!!panel||state.pane!=='home'||state.running.size>0;
  const blocked=()=>paused()||!state.newsOn||state.wall||motion.reduce.matches||
      page.querySelector('.news')?.matches(':hover,:has(:focus-visible)')||news[state.g].pictures.length<2;
  const src=p=>p.url||'assets/'+p.file;
  const videoEnabled=g=>!disable.has(g)&&!motion.reduce.matches;
  function discard(v){
    if(!v)return;
    v.onplaying=v.onerror=null;
    v.pause();v.removeAttribute('src');v.load();v.remove();
  }
  function release(){
    clearTimeout(retire);
    discard(frozen?.node);frozen=null;
  }
  function videoSync(){
    const key=state.g,scene=page.querySelector('.gameScene.current.'+key+' .sceneInk');
    const item=videos.get(key);
    if(frozen&&(!frozen.node.isConnected||document.hidden||state.running.size))release();
    if(video&&(!scene||choice!==key||!videoEnabled(key)||url!==item||state.running.size)){
      if(choice!==key&&video.isConnected&&!paused()&&!motion.reduce.matches){
        release();
        video.pause();
        frozen={node:video,key:choice,url};
        retire=setTimeout(release,375);
      }else discard(video);
      video=null;url='';
    }
    if(!scene||!videoEnabled(key))return;
    if(paused()){video?.pause();return}
    if(!item)return;
    if(!video&&frozen?.key===key&&frozen.url===item){
      clearTimeout(retire);video=frozen.node;url=item;choice=key;frozen=null;
    }
    if(!video){
      if(scene.closest('.gameMedia.switching'))return;
      choice=key;url=item;
      const v=video=document.createElement('video');
      v.muted=true;v.defaultMuted=true;v.loop=true;v.playsInline=true;v.controls=false;
      v.disablePictureInPicture=true;v.disableRemotePlayback=true;v.preload='auto';
      v.className='wallVideo';v.setAttribute('aria-hidden','true');
      v.onplaying=()=>{if(v===video)v.classList.add('playing')};
      v.onerror=()=>{
        if(v!==video)return;
        videos.delete(key);discard(v);video=null;url='';
        window.lacrPublic?.unavailable(key);
      };
      v.src=item;
    }
    if(video.parentNode!==scene)scene.querySelector('.art').after(video);
    if(video.paused){
      const current=video;
      current.play().catch(error=>{
        if(current===video&&error.name!=='AbortError'&&!paused())current.onerror?.();
      });
    }
  }
  function sync(){
    clearTimeout(timer);clearTimeout(preloadTimer);
    videoSync();
    if(blocked()){
      if(pendingPic?.automatic)pendingPic=null;
      return;
    }
    if(pendingPic)return;
    preloadTimer=setTimeout(()=>{
      if(blocked())return;
      const list=news[state.g].pictures;
      warm=new Image();warm.decoding='async';warm.src=src(list[(state.pic+1)%list.length]);
    },950);
    timer=setTimeout(()=>{if(!blocked())step(state.pic+1,true,1,true)},interval);
  }
  function indicate(slides,next,animate){
    slides.classList.toggle('shifting',animate&&!motion.reduce.matches);
    slides.style.setProperty('--picture',next);
    [...slides.children].forEach((dot,i)=>{
      dot.classList.toggle('on',i===next);
      dot.ariaPressed=String(i===next);
    });
  }
  // Count quick arrow presses from the requested picture, not the last
  // decoded one. Clicking the visible picture cancels a still pending change.
  function advance(direction,animate){
    const from=pendingPic&&!pendingPic.automatic?pendingPic.next:state.pic;
    step(from+direction,animate,direction);
  }
  function settleBanner(group){
    group?.querySelectorAll('.bannerOld').forEach(img=>img.remove());
    group?.querySelector('.bannerLink img')?.getAnimations().forEach(a=>a.cancel());
  }
  function picturePose(img){
    const css=getComputedStyle(img);
    return {transform:css.transform,opacity:css.opacity};
  }
  function step(target,animate=true,delta=target<state.pic?-1:1,automatic=false){
    const game=state.g,data=news[game].pictures,next=(target+data.length)%data.length;
    const group=page.querySelector('.banner'), link=group?.querySelector('.bannerLink');
    if(!link||!data[next]||state.pic===next){reset();return}
    clearTimeout(timer);clearTimeout(preloadTimer);
    const p=data[next],request={next,automatic};
    pendingPic=request;
    const valid=()=>link.isConnected&&pendingPic===request&&game===state.g&&data===news[game].pictures;
    const incoming=new Image();
    incoming.alt='查看活动详情';incoming.draggable=false;incoming.decoding='async';
    const show=()=>{
      if(!valid())return;
      if(automatic&&blocked()){reset();return}
      pendingPic=null;
      state.pic=next;
      const current=link.firstElementChild;
      let start={transform:'translateX('+delta*19+'%)',opacity:0};
      if(current&&animate&&!motion.reduce.matches){
        // Retarget from the actual composited positions, including an image
        // that is still leaving when the user immediately reverses direction.
        const back=[...group.querySelectorAll('.bannerOld')].find(img=>img.src===incoming.src);
        const from=picturePose(current);
        if(back){start=picturePose(back);back.remove()}
        current.getAnimations().forEach(a=>a.cancel());
        current.className='bannerOld';current.alt='';link.before(current);
        const anim=motion.move(current,[from,{transform:'translateX('+(-delta*12)+'%)',opacity:0}],255);
        if(anim)anim.onfinish=anim.oncancel=()=>current.remove();else current.remove();
      }else settleBanner(group);
      link.href=p.link;link.replaceChildren(incoming);
      if(animate)motion.move(incoming,[start,{transform:'none',opacity:1}],265,'cubic-bezier(.23,1,.32,1)');
      indicate(group.querySelector('.slides'),next,animate);
      sync();
    };
    incoming.src=src(p);
    if(incoming.complete&&incoming.naturalWidth)show();
    else {incoming.onload=show;incoming.onerror=()=>{
      if(!valid())return;
      const visible=data[state.pic];
      if(data.length>1)data.splice(next,1);
      state.pic=Math.max(0,data.indexOf(visible));
      updateNews();
    }}
  }
  function reset(settle=false){pendingPic=null;if(settle)settleBanner(page.querySelector('.banner'));sync()}
  function setVideo(g,next){if(next===undefined)next=bundled(g);if(next)videos.set(g,next);else videos.delete(g);videoSync()}
  function toggleVideo(g){
    if(disable.has(g))disable.delete(g);else disable.add(g);
    try{localStorage.setItem('lacr.no.video',JSON.stringify([...disable]))}
    catch{notify('视频背景设置未保存，仅本次有效')}
    sync();
  }
  try{for(const id of JSON.parse(localStorage.getItem('lacr.no.video')||'[]'))if(ids.includes(id))disable.add(id)}catch{}
  for(const event of ['pointerover','pointerout','focusin','focusout'])page.addEventListener(event,e=>{
    const root=e.target.closest('.news');
    if(root&&!root.contains(e.relatedTarget))requestAnimationFrame(sync);
  });
  document.addEventListener('visibilitychange',sync);
  window.addEventListener('blur',()=>{active=false;sync()});
  window.addEventListener('focus',()=>{active=true;sync()});
  motion.reduce.addEventListener('change',()=>{
    if(motion.reduce.matches)settleBanner(page.querySelector('.banner'));
    release();sync();window.lacrPublic?.update();
  });
  window.addEventListener('pagehide',()=>{release();discard(video);video=null;url=''});
  return {sync,videoSync,reset,step,advance,indicate,src,setVideo,toggleVideo,videoEnabled,interval,bundled};
})();
