'use strict';

const gameSwitch = (() => {
  const pictures = new Map();
  const reduce = matchMedia('(prefers-reduced-motion: reduce)');
  let revision = 0, settle = 0, warming = false;

  const markerPosition = index => `translateY(calc(${index} * (100% + var(--pick-gap))))`;
  function marker(index){
    const position=markerPosition(Math.max(index,0));
    const plate=index<0?'':'<span aria-hidden="true" class="railSelection" style="transform:'+position+'"></span>';
    return plate+'<span aria-hidden="true" class="railCursor" data-index="'+index+'" style="transform:'+position+'"><i class="railAccent"></i></span>';
  }
  let returnTimer;
  function pointAt(target){
    clearTimeout(returnTimer);
    const cursor=rail.querySelector('.railCursor');
    if(!cursor||drag?.held)return;
    const item=target||rail.querySelector('.pick.selected');
    const index=item?[...rail.querySelectorAll(pickSelector)].indexOf(item):-1;
    const from=Number(cursor.dataset.index);
    if(from===index)return;
    cursor.dataset.index=String(index);
    if(index<0)return;
    if(from<0)cursor.style.transform=markerPosition(index);
    else motion.slidePlate(cursor,markerPosition(index));
  }
  function select(g){
    const buttons=[...rail.querySelectorAll('[data-do^="pick:"]')];
    const indicator=rail.querySelector('.railSelection'), index=buttons.findIndex(x=>x.dataset.do==='pick:'+g);
    if(!indicator||index<0)return false;
    for(const b of buttons){
      const selected=b===buttons[index];
      b.classList.toggle('selected',selected);
      b.setAttribute('aria-pressed',String(selected));
    }
    motion.slidePlate(indicator,markerPosition(index));
    pointAt(buttons[index]);
    return true;
  }

  const backdrop=g=>!window.lacrDesktop&&g==='nap'?'nap-poster.webp':g+'.webp';
  function picture(g){
    if(!pictures.has(g)){
      const el=document.createElement('div');
      el.className='gameScene '+g;
      el.dataset.scene=g;
      el.innerHTML='<div class="sceneInk">'+img(backdrop(g),'art',games[g].name)+'<div class="light"></div>'+
        (window.lacrDesktop?'<div class="lockup">'+img(g+'-logo.png','symbol',games[g].name):
        '<div class="lockup edition">'+img(g+'-theme.webp','themeArt',games[g].name+' · 版本主题'))+'</div></div>';
      const images=[...el.querySelectorAll('img')];
      const background=g!==state.g;
      if(background)for(const image of images)image.fetchPriority='low';
      const ready=Promise.allSettled(images.map(i=>i.decode()));
      const entry={el,ready};
      const first=news[g].pictures[0];
      if(background&&first?.file&&state.newsOn&&!navigator.connection?.saveData){
        const poster=new Image();
        poster.decoding='async';
        poster.fetchPriority='low';
        poster.src='assets/'+first.file;
        poster.decode().catch(()=>{});
        entry.poster=poster;
      }
      pictures.set(g,entry);
    }
    return pictures.get(g);
  }

  const editions=new Map();
  async function edition(g,info){
    const entry=pictures.get(g);
    if(!entry)return false;
    const before=editions.get(g),id=info?.image||'bundled';
    const baked=!!info?.baked;
    if(before?.done&&before.id===id&&before.theme===info?.theme&&before.baked===baked)return true;
    const token={id,theme:info?.theme,baked,done:false};
    editions.set(g,token);
    const art=new Image(),title=new Image();
    art.src=info?.image||(window.lacrDesktop?'assets/default-wall.svg':'assets/'+backdrop(g));
    title.src=info?.theme||'assets/'+g+'-logo.png';
    let themed=!!info?.theme;
    try{
      await Promise.all([art.decode(),title.decode().catch(async()=>{
        themed=false;title.src='assets/'+g+'-logo.png';await title.decode();
      })]);
    }catch{if(editions.get(g)===token)editions.delete(g);return false}
    if(editions.get(g)!==token)return false;
    const scene=entry.el,slot=scene.querySelector('.lockup');
    scene.classList.toggle('printedPoster',baked);
    scene.querySelector('.art').src=art.src;
    slot.classList.toggle('edition',themed);
    const logo=slot.querySelector('img');
    logo.className=themed?'themeArt':'symbol';
    logo.src=title.src;
    token.done=true;
    return true;
  }

  function warmGames(){
    if(warming || document.hidden || state.running.size || state.pane!=='home'||navigator.connection?.saveData)return;
    const next=[...state.available].find(g=>games[g]&&!pictures.has(g));
    if(!next)return;
    warming=true;
    const warm=()=>{
      if(document.hidden||state.running.size||state.pane!=='home'||!state.available.has(next)){warming=false;return}
      picture(next).ready.finally(()=>{warming=false;warmGames()});
    };
    if('requestIdleCallback' in window)requestIdleCallback(warm,{timeout:900});
    else setTimeout(warm,120);
  }

  page.addEventListener('transitionend',e=>{
    const el=e.target;
    if(!el.matches('.gameScene')||!['opacity','transform'].includes(e.propertyName)||el.getAnimations().length)return;
    if(!el.classList.contains('visible'))el.remove();
    else while(el.previousElementSibling)el.previousElementSibling.remove();
  });

  function display(from){
    const id=++revision;
    clearTimeout(settle);
    const g=state.g, stage=page.querySelector('.gameMedia');
    if(!stage)return;
    const {el,ready}=picture(g);
    if(!from||!stage.childElementCount){
      stage.className='gameMedia';
      el.classList.remove('fromAbove');
      el.classList.add('visible','current');
      el.removeAttribute('aria-hidden');
      stage.replaceChildren(el);
      warmGames();
      return;
    }
    ready.then(()=>{
      if(id!==revision||state.g!==g||!stage.isConnected)return;
      stage.classList.add('switching');
      if(el.parentNode!==stage){
        // An intermediate choice may still be decoding. Navigate relative to
        // the cover the user actually saw, using the latest rail order.
        const previous=stage.querySelector('.gameScene.current')?.dataset.scene||from;
        const keys=ordered([...state.available]);
        el.classList.remove('visible','current');
        el.classList.toggle('fromAbove',keys.indexOf(g)<keys.indexOf(previous));
        stage.append(el);
        el.getBoundingClientRect();
      }
      let above=false;
      for (const layer of stage.children){
        const picked=layer===el;
        layer.classList.toggle('current',picked);
        if(picked){
          layer.removeAttribute('aria-hidden');
          layer.classList.add('visible');
          above=true;
        } else {
          layer.setAttribute('aria-hidden','true');
          if(above)layer.classList.remove('visible');
        }
      }
      window.lacrMedia.sync();
      settle=setTimeout(()=>{
        if(id!==revision||!stage.isConnected)return;
        for(const layer of [...stage.children])if(layer!==el)layer.remove();
        stage.classList.remove('switching');
        window.lacrMedia.videoSync();
        page.querySelector('.news')?.classList.remove('switchedNews');
      }, reduce.matches?180:320);
    });
  }

  function swap(from){
    const root=page.querySelector('.cover');
    if(!root||!select(state.g))return false;
    root.className='cover '+state.g;
    const launch=root.querySelector('.launch');
    const controls=launchControls();
    if(launch.dataset.controls!==controls){launch.innerHTML=controls;launch.dataset.controls=controls}
    root.querySelector('.news').classList.add('switchedNews');
    updateNews();
    display(from);
    return true;
  }

  rail.addEventListener('pointerover',e=>{
    const item=e.target.closest('[data-do^="pick:"]');
    if(item&&e.pointerType==='mouse'&&!drag?.held&&!panel){
      pointAt(item);
      const g=item.dataset.do.slice(5);
      if(games[g])picture(g);
    }
  });
  rail.addEventListener('pointerout',e=>{
    if(e.pointerType!=='mouse'||drag?.held||!e.target.closest(pickSelector))return;
    if(e.relatedTarget?.closest?.(pickSelector))return;
    clearTimeout(returnTimer);
    returnTimer=setTimeout(()=>pointAt(),45);
  });
  rail.addEventListener('pointerleave',()=>pointAt());
  window.addEventListener('blur',()=>pointAt());
  const orderKey='lacr.game.order.v1';
  let order=[], drag=null, skipClick=false;
  try {
    const saved=JSON.parse(localStorage.getItem(orderKey)||'[]');
    if(Array.isArray(saved))order=[...new Set(saved.filter(g=>ids.includes(g)))];
  } catch {}
  function ordered(keys){
    const rest=new Set(keys), result=order.filter(key=>rest.delete(key));
    return result.concat([...rest]);
  }
  const pickSelector='[data-do^="pick:"]';
  const buttonKeys=buttons=>buttons.map(b=>b.dataset.do.slice(5));
  function reorder(keys,from,to,focus=false){
    if(from===to)return;
    const [g]=keys.splice(from,1);
    keys.splice(to,0,g);
    let next=0;
    order=ordered([...keys,...ids]).map(k=>keys.includes(k)?keys[next++]:k);
    try {localStorage.setItem(orderKey,JSON.stringify(order))}
    catch {notify('排序未保存，重新打开后将恢复原来的顺序')}
    side();
    if(focus)rail.querySelector('[data-do="pick:'+g+'"]')?.focus({preventScroll:true});
  }
  function finish(commit,animate=true){
    const d=drag;
    if(!d)return;
    drag=null;
    clearTimeout(d.timer);
    if(d.item.hasPointerCapture(d.pointer))d.item.releasePointerCapture(d.pointer);
    if(!d.held)return;
    skipClick=true;
    if(!d.item.isConnected)return;
    const positions=animate&&new Map(d.buttons.map(b=>[b.dataset.do,b.getBoundingClientRect().top]));
    d.group.classList.remove('sorting');
    d.item.classList.remove('held');
    for(const b of d.buttons)b.style.removeProperty('transform');
    if(d.plate)d.plate.style.transform=markerPosition(d.selected);
    if(commit)reorder(buttonKeys(d.buttons),d.from,d.to);
    pointAt(rail.querySelector('.pick:hover[data-do^="pick:"]'));
    if(!animate)return;
    for(const item of rail.querySelectorAll(pickSelector)){
      const y=positions.get(item.dataset.do);
      if(y===undefined)continue;
      item.getAnimations().filter(a=>a.transitionProperty==='transform').forEach(a=>a.cancel());
      const held=item.dataset.do===d.item.dataset.do;
      motion.track(item,(y-item.getBoundingClientRect().top)/d.scale,0,held&&commit?(d.speed||0)/d.scale:0,.28,held?.87:1);
      if(held)motion.move(item.querySelector('img'),[{transform:'scale(1.11)'},{transform:'scale(1)'}],205);
    }
  }
  function resetRail(){
    finish(false,false);
    // Spring frames use the old slot size. The base CSS transform already
    // follows the resized layout or the cancelled item's original position.
    for(const a of rail.getAnimations({subtree:true})){
      if(a.transitionProperty&&a.transitionProperty!=='transform')continue;
      if(a.effect.target.matches('.railSelection,.railCursor,.gamebar .pick,.gamebar .game-img'))a.cancel();
    }
  }
  function slide(d,y){
    const now=performance.now(), last=d.prev, t=now-(last?.t||now);
    if(last&&t>1)d.speed=t>82?0:Math.max(-1050,Math.min(1050,1000*(y-last.y)/t));
    d.prev={y,t:now};
    const dy=Math.max(-d.from*d.step,Math.min((d.buttons.length-1-d.from)*d.step,y-d.y));
    const more=y-d.y-dy;
    const over=more*15/(44+Math.abs(more));
    const target=d.from+Math.round(dy/d.step);
    d.item.style.transform='translateY('+((dy+over)/d.scale)+'px)';
    if(d.to===target)return;
    d.to=target;
    for(const [i,b] of d.buttons.entries()){
      const shift=i<d.from&&i>=target?1:i>d.from&&i<=target?-1:0;
      if(i!==d.from)b.style.transform=markerPosition(shift);
      if(i===d.selected&&d.plate)d.plate.style.transform=markerPosition(i===d.from?target:i+shift);
    }
  }
  rail.addEventListener('pointerdown',e=>{
    const item=e.target.closest(pickSelector);
    if(!item||drag||!e.isPrimary||e.button!==0||panel)return;
    const group=item.closest('.gamebar'), buttons=[...group.querySelectorAll(pickSelector)];
    if(buttons.length<2)return;
    const from=buttons.indexOf(item);
    const d=drag={group,item,buttons,from,to:from,x:e.clientX,y:e.clientY,pointer:e.pointerId,
      selected:buttons.findIndex(b=>b.classList.contains('selected')),plate:group.querySelector('.railSelection')};
    d.timer=setTimeout(()=>{
      if(drag!==d||!item.isConnected||panel)return finish(false);
      const scale=parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--scale'))||1;
      d.step=(parseFloat(getComputedStyle(item).height)+parseFloat(getComputedStyle(group).rowGap))*scale;
      if(!(d.step>0))return finish(false);
      try {item.setPointerCapture(d.pointer)} catch {return finish(false)}
      clearTimeout(returnTimer);
      d.scale=scale;d.held=true;
      group.classList.add('sorting');item.classList.add('held');
      slide(d,d.y);
    },300);
  });
  window.addEventListener('pointermove',e=>{
    const d=drag;
    if(!d||d.pointer!==e.pointerId)return;
    if(!d.item.isConnected||!e.buttons)return finish(false);
    if(d.held){slide(d,e.clientY);return}
    if(Math.hypot(e.clientX-d.x,e.clientY-d.y)>9){skipClick=true;finish(false)}
  });
  window.addEventListener('pointerup',e=>{
    if(drag?.pointer!==e.pointerId)return;
    if(drag.held)slide(drag,e.clientY);
    finish(true);
  });
  for(const type of ['pointercancel','lostpointercapture'])window.addEventListener(type,e=>{
    if(drag?.pointer===e.pointerId)finish(false);
  });
  for(const type of ['blur','resize'])window.addEventListener(type,resetRail);
  document.addEventListener('pointerdown',()=>{skipClick=false},true);
  document.addEventListener('click',e=>{
    if(skipClick&&e.detail>0){skipClick=false;e.preventDefault();e.stopImmediatePropagation()}
  },true);
  rail.addEventListener('contextmenu',e=>{if(e.target.closest(pickSelector))e.preventDefault()});
  document.addEventListener('keydown',e=>{
    if(drag&&e.key==='Escape'){resetRail();e.preventDefault();e.stopImmediatePropagation();return}
    if(panel||!e.altKey||e.ctrlKey||e.metaKey||!['ArrowUp','ArrowDown'].includes(e.key))return;
    const item=e.target.closest(pickSelector);
    if(!item)return;
    e.preventDefault();
    const buttons=[...rail.querySelectorAll(pickSelector)], from=buttons.indexOf(item);
    reorder(buttonKeys(buttons),from,Math.max(0,Math.min(buttons.length-1,from+(e.key==='ArrowUp'?-1:1))),true);
  },true);
  return {marker,display,swap,ordered,warmGames,edition};
})();
