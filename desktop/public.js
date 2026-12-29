'use strict';
(()=>{
  if(!window.lacrDesktop||location.origin!=='https://lacr.invalid')return;
  const host=window.chrome.webview,media=window.lacrMedia,cache=new Map(),rows=new Map();
  const defaults=Object.fromEntries(ids.map(key=>[key,news[key].pictures]));
  const eventGames=['hk4e','hkrpg','nap','hyg','bh3'], video=new Map();
  const decoding=new Map(),feeds=new Map(),failedNews=new Map();
  const freshness=900000, retryDelay=60000;
  const retryLater=key=>cache.set(key,Date.now()-freshness+retryDelay);
  let pending=0, inFlight='',enableRefresh=0;
  const eventWait=g=>Math.max(0,(cache.get('events:'+g)||0)+1500-Date.now());
  function stopFetch(){
    if(!inFlight)return;
    cache.delete(inFlight);
    host.postMessage('wallStop');
    inFlight=''
  }
  const num=n=>String(n).padStart(2,'0');
  const china=ms=>new Date(ms+28800000);
  const day=ms=>Math.floor((ms+28800000)/86400000);
  const stamp=ms=>{const d=china(ms);return (d.getUTCMonth()+1)+'/'+num(d.getUTCDate())};
  const display=ms=>stamp(ms)+' '+num(china(ms).getUTCHours())+':'+num(china(ms).getUTCMinutes());
  const request=(what,key,refresh=false)=>{
    const s=what+':'+key, now=Date.now();
    if(!refresh&&now-(cache.get(s)||0)<freshness)return;
    if(what==='news'&&failedNews.has(key)){
      failedNews.set(key,'loading');syncNewsRetry();
    }
    if(what==='wall'||what==='still'){
      stopFetch();
      cache.delete((what==='wall'?'still:':'wall:')+key);
      inFlight=s;
    }
    cache.set(s,now);host.postMessage(s);
  };
  function update(){
    syncVideoButton();
    syncNewsRetry();
    tick();
    if(!window.lacrGames?.initialized)return;
    const g=state.g;
    clearTimeout(pending);
    const kind=media.videoEnabled(g)&&!state.running.size?'wall':'still';
    if(inFlight&&(document.hidden||state.pane!=='home'||inFlight!==kind+':'+g))stopFetch();
    if(state.pane==='events'){
      if(eventGames.includes(state.eventGame))request('events',state.eventGame);
    }else if(state.pane==='home'&&eventGames.includes(g)&&!document.hidden){
      pending=setTimeout(()=>{
        if(state.g!==g||state.pane!=='home'||document.hidden)return;
        if(state.newsOn&&!state.wall)request('news',g);
        if(kind==='wall'&&video.get(g)?.url&&media.videoEnabled(g))media.setVideo(g,video.get(g).url);
        request(kind,g);
      },350);
    }
  }
  function unavailable(g){
    const prior=video.get(g);
    if(prior)video.set(g,{...prior,url:null,failed:true});
    if(g===state.g)syncVideoButton();
    if(inSettings(g))refresh(true);
  }
  const galleries=new Map();
  const inSettings=g=>state.g===g&&['backgrounds','options'].includes(panel);
  const chosen=(g,items=galleries.get(g)?.options||[])=>{
    const data=video.get(g);
    if(data?.local)return null;
    if(data?.choice)return items.find(item=>item.id===data.choice);
    if(items[0]?.id==='group'&&media.videoEnabled(g)&&!state.running.size&&!data?.failed&&!data?.failedDownload)
      return items.find(x=>x.dynamic)||items[0];
    return items[0];
  };
  function preview(url,cls){
    return '<span class="'+cls+'">'+(url?'<img src="'+esc(url)+'" alt="" decoding="async">':'')+'</span>';
  }
  function wallpaperName(g,item,items){
    if(item?.id==='group')return '版本群像';
    const i=items.filter(x=>x.id!=='group').indexOf(item);
    return i<0?'官方背景':'官方背景 '+num(i+1);
  }
  function wallOptions(g){
    const data=video.get(g),items=galleries.get(g)?.options||[],item=chosen(g,items);
    const label=data?.local?'本地视频':!data?.choice?'跟随版本':wallpaperName(g,item,items);
    const active=media.videoEnabled(g)&&!state.running.size&&!!(data?.url||data?.loading)&&!data?.failed&&!data?.failedDownload;
    const thumb=preview(data?.image||'assets/default-wall.svg','wallSample');
    return group('外观',button('backgrounds',thumb+'<span class="rText">背景选择</span><span class="rVal">'+
      label+' · '+(active?'动态':'静态')+icon('right',16)+'</span>','row wallpaperRow'));
  }
  function videoSettings(g){
    const data=video.get(g),items=galleries.get(g)?.options||[],item=chosen(g,items);
    const still=!!(item&&!item.dynamic&&(data?.choice||!items.some(x=>x.dynamic)));
    const disabled=motion.reduce.matches||still;
    const detail=motion.reduce.matches?'系统已开启“减少动态效果”。':
      still?'该背景仅支持静态显示。':!media.videoEnabled(g)?'':
      state.running.size?'游戏运行期间已暂停视频背景，退出游戏后自动恢复。':
      data?.failed?'视频播放失败，已改用静态背景。':data?.failedDownload?'视频下载失败，暂用静态背景。':
      data?.offline&&!data?.url?'背景更新失败，暂用静态背景。':
      data?.loading?'正在下载视频…':'';
    return {disabled,detail,enabled:!disabled&&media.videoEnabled(g)};
  }
  function syncVideoButton(){
    const control=page.querySelector('.navVideo');
    if(!control||state.pane!=='home')return;
    const {disabled,enabled,detail}=videoSettings(state.g);
    const changed=control.ariaPressed!==String(enabled)||control.disabled!==disabled;
    control.disabled=disabled;
    control.title=disabled?detail:(enabled?'暂停播放视频背景':'当前为静态背景，点击继续播放视频')+(detail?' · '+detail:'');
    if(changed){
      control.ariaPressed=String(enabled);
      const mark=enabled?'<svg width="18" height="18" viewBox="0 0 18 18" aria-hidden="true"><path d="M5 3v12m8-12v12" stroke="currentColor" stroke-width="2.5" stroke-linecap="round"/></svg>':icon(disabled?'photo':'play',18);
      control.querySelector('.shortcutContent').innerHTML=mark+'<span>'+(disabled?'静态背景':enabled?'暂停播放':'继续播放')+'</span>';
    }
  }
  function gallery(g){
    const data=video.get(g),list=galleries.get(g),items=list?.options||[],item=chosen(g,items);
    const {disabled,enabled,detail}=videoSettings(g);
    const rows=items.map(entry=>{
      const active=entry===item,name=wallpaperName(g,entry,items);
      const badge=entry.dynamic?icon('play',13)+'动态':'静态';
      return button('chooseWall:'+entry.id,
        preview(entry.image,'wallThumb')+'<span class="wallLabel"><b>'+name+'</b><small>'+badge+'</small></span>'+
        (active?'<span class="wallCheck">'+icon('check',15)+'</span>':''),
        'wallChoice'+(active?' on':''),'aria-pressed="'+active+'" '+(!entry.image?'disabled':''));
    }).join('');
    const follow=!data?.local&&!data?.choice;
    const fallback=list?.loading?'正在加载官方背景…':list?.offline?'官方背景加载失败':'暂无可用的官方背景';
    const retry=list?.offline||(!list?.loading&&(!items.length||items.some(x=>!x.image)))?button('retryGallery','重新加载','textBtn'):'';
    const header='<div class="panelTop wallTitle">'+glyph('backOptions','left','返回启动设置')+'<h2>背景选择</h2>'+glyph('dismiss','close','关闭')+'</div>';
    return header+group('',toggle('video','视频背景',enabled,detail,disabled))+
      '<section class="group wallGroup"><div class="wallHeading"><h3>'+games[g].name+'</h3>'+
      (items.length?button('chooseWall:auto',follow?icon('check',15)+'跟随版本':'恢复默认','textBtn',follow?'disabled':''):'')+
      '</div><div class="card wallGrid">'+(rows||'<p class="wallEmpty">'+fallback+(retry?'　'+retry:'')+'</p>')+'</div>'+
      (items.length&&retry?'<div class="wallNotice">'+(list?.offline?'更新失败，已保留上次的背景列表':'部分背景加载失败')+retry+'</div>':'')+
      '</section>'+group('本地背景',row('pickWall',data?.local?'更换本地视频':'选择本地视频','MP4 / WebM','folder')+
        (data?.local?row('clearWall','恢复官方背景','','reload'):''));
  }
  function loadGallery(g){
    galleries.set(g,{options:galleries.get(g)?.options,loading:true});
    host.postMessage('gallery:'+g);
  }
  function leaveGallery(){host.postMessage('galleryStop')}
  function syncNewsRetry(){
    const g=state.g,container=page.querySelector('.newsBody');
    if(!container||state.pane!=='home')return;
    let control=container.querySelector('[data-do=retryNews]');
    const status=failedNews.get(g);
    if(!status){control?.remove();return}
    if(!control){
      container.insertAdjacentHTML('beforeend',glyph('retryNews','reload','重新加载资讯','collapse',15));
      control=container.lastElementChild;
      control.style.left='9px';control.style.right='auto';control.style.top='12px';
    }
    control.disabled=status==='loading';
    const reason=status==='pictures'?'资讯图片加载失败':feeds.has(g)?'更新失败，已保留上次的资讯':'更新失败，当前显示内置资讯';
    control.title=control.disabled?'正在重新加载资讯':reason+' · 重新加载';
    control.setAttribute('aria-label',control.title);
  }
  function failNews(g,reason){
    failedNews.set(g,reason);
    retryLater('news:'+g);
    if(g===state.g)syncNewsRetry();
  }
  function setFeed(g,feed){
    if(!feed?.groups?.some(a=>a.length)){failNews(g,'news');return}
    failedNews.delete(g);
    feeds.set(g,feed);
    news[g].groups=feed.groups;
    const pictures=feed.pictures.map(p=>defaults[g].find(i=>i.link===p.link)||p);
    const paint=()=>{
      if(state.pane==='home'&&state.g===g&&state.newsOn){
        updateNews();syncNewsRetry();
      }
    };
    // Publish text now. Keep the last usable banner until a replacement loads.
    paint();
    const apply=()=>{
      if(feeds.get(g)!==feed)return;
      // Text and the first image can arrive separately while a user is
      // reading a later slide. Preserve the exact image/link pair if present.
      const old=news[g].pictures;
      const same=(a,b)=>a.link===b.link&&media.src(a)===media.src(b);
      if(old.length===pictures.length&&pictures.every((p,i)=>same(p,old[i])))return;
      if(state.g===g){
        const current=old[state.pic];
        state.pic=current?Math.max(0,pictures.findIndex(p=>same(p,current))):0;
      }
      news[g].pictures=pictures;
      paint();
    };
    const tryFirst=()=>{
      if(feeds.get(g)!==feed)return;
      if(!pictures.length){failNews(g,'pictures');return}
      if(!pictures[0].url){apply();return}
      const img=new Image();
      img.onload=apply;
      img.onerror=()=>{pictures.shift();tryFirst()};
      img.src=pictures[0].url;
    };
    if(pictures.length)tryFirst();
  }
  async function handle(data){
    const g=data?.key;
    if(!ids.includes(g))return;
    if(data.offline)retryLater(data.type+':'+g);
    if(data.type==='news')setFeed(g,data.feed);
    if(data.type==='gallery'){
      galleries.set(g,{...data,options:data.options||galleries.get(g)?.options||[]});
      if(g===state.g)syncVideoButton();
      if(inSettings(g))refresh(true);
      return;
    }
    if(['wall','pickWall','clearWall'].includes(data.type)){
      if(data.cancelled)return;
      if(data.type==='wall'&&!data.loading&&!data.cached&&inFlight.endsWith(':'+g))inFlight='';
      if(data.offline)retryLater('still:'+g);
      if(data.offline&&data.type==='pickWall'){notify('无法打开视频，请选择本地 MP4 或 WebM 文件');return}
      if(data.local&&!media.videoEnabled(g)&&data.type==='pickWall'&&!motion.reduce.matches)media.toggleVideo(g);
      // A cached poster or a committed video preview can still be decoding
      // when the refresh fails. Preserve that poster and finish its status.
      if(data.offline&&data.type==='wall'){
        const pending=decoding.get(g),old=pending?.scene||video.get(g);
        if(data.selected&&!old?.loading){
          if(g===state.g)notify('背景加载失败，已保留原背景');
          return;
        }
        const fallback={...old,loading:false,offline:true,failedDownload:!!(old?.loading||old?.failedDownload)};
        if(pending)pending.scene=fallback;
        else video.set(g,fallback);
        if(g===state.g)syncVideoButton();
        if(inSettings(g))refresh(true);
        return;
      }
      const ticket={scene:data};
      decoding.set(g,ticket);
      const ready=!(data.image||video.get(g)?.image)||await gameSwitch.edition(g,data);
      if(decoding.get(g)!==ticket)return;
      decoding.delete(g);
      if(!ready){
        retryLater('wall:'+g);retryLater('still:'+g);
        if(data.selected&&g===state.g)notify('背景图片加载失败，请重试');
        return;
      }
      data=ticket.scene;
      video.set(g,data);
      media.setVideo(g,data.url||(data.image?null:undefined));
      if(g===state.g)syncVideoButton();
      if(inSettings(g))refresh(true);
    }
    if(data.type==='events'){
      const previous=rows.get(g);
      const old=previous?.list||[];
      const list=data.events?[...data.events]:old;
      const unavailable=new Map();
      if(data.gameOffline)unavailable.set('game','游戏公告');
      if(data.communityOffline)unavailable.set('community','社区活动');
      if(data.bannersOffline)unavailable.set('banners',poolLabels[g]+'公告');
      const missing=[...unavailable.values()].join('、');
      if(missing&&data.events){
        // Only retain entries for the feed that failed. Identical titles can recur.
        const identity=item=>JSON.stringify([item.title,item.category==='星海唤舟'?item.start.slice(0,10):item.start,item.end,!!item.outside]);
        const exists=new Set(list.map(identity));
        for(const item of old){
          const key=identity(item);
          if(unavailable.has(item.feed||(item.outside?'community':'game'))&&!exists.has(key)){
            list.push(item);exists.add(key);
          }
        }
      }
      rows.set(g,{list,offline:data.offline,unavailable,at:data.events?Date.now():previous?.at});
      if(previous?.pending&&state.pane==='events'&&state.eventGame===g){
        notify(data.offline?(old.length?'更新失败，仍显示上次的活动日程':'活动日程更新失败，请稍后重试'):missing?missing+'更新失败':'活动日程已更新');
      }
      if(state.pane==='events'&&state.eventGame===g)refresh();
    }
  }
  host.addEventListener('message',e=>handle(e.data));
  function action(a,v,trusted){
    if(a==='retryNews'){
      const g=state.g;
      if(trusted&&state.pane==='home'&&!panel&&state.newsOn&&!state.wall&&failedNews.has(g)&&failedNews.get(g)!=='loading')
        request('news',g,true);
      return true;
    }
    if(a==='backgrounds'&&panel==='options'){
      loadGallery(state.g);show('backgrounds');return true;
    }
    if(a==='video'||a==='navVideo'){
      if(!trusted&&!window.lacrDesktop.inspect)return true;
      if(a==='video'?panel!=='backgrounds':panel||state.pane!=='home'||state.wall)return true;
      if(videoSettings(state.g).disabled)return true;
      media.toggleVideo(state.g);
      cache.delete('wall:'+state.g);cache.delete('still:'+state.g);
      update();
      if(panel==='backgrounds')refresh(true);
      return true;
    }
    if(['backOptions','chooseWall','retryGallery','pickWall','clearWall'].includes(a)){
      if(panel!=='backgrounds'||(!trusted&&!window.lacrDesktop.inspect))return true;
      if(a==='backOptions'){leaveGallery();show('options');return true}
      if(a==='retryGallery'){loadGallery(state.g);refresh(true);return true}
      if(a==='chooseWall'){
        const g=state.g,items=galleries.get(g)?.options;
        if(!items?.length||v!=='auto'&&!items.some(b=>b.id===v&&b.image))return true;
        stopFetch();
        cache.delete('wall:'+g);cache.delete('still:'+g);
        const kind=media.videoEnabled(g)&&!state.running.size?'wall':'still';
        inFlight=kind+':'+g;
        cache.set(inFlight,Date.now());
        host.postMessage(inFlight+':'+v);
        return true;
      }
      request(a,state.g,true);
      return true;
    }
    if(a==='refreshEvents'){
      const g=state.eventGame;
      if(!eventWait(g)&&rows.has(g)&&!rows.get(g).pending){
        rows.get(g).pending=true;request('events',g,true);refresh();
      }
      return true;
    }
    return false;
  }
  // The widest official event illustrations place the character and equipment
  // on opposite sides. Centre cropping these strips hides both subjects.
  document.addEventListener('load',({target})=>{
    if(!(target instanceof HTMLImageElement)||!target.matches('.eventName img,.eventModal .eventBanner'))return;
    target.classList.toggle('wideEventArt',target.naturalHeight>0&&target.naturalWidth>=5*target.naturalHeight);
  },true);
  function panelFor(type){
    if(type==='backgrounds')return gallery(state.g);
    if(type==='eventChooser')return chooseGame(false,eventGames);
    return null;
  }
  function poolContent(e){
    // Leave the full announcement in the tooltip and in the link's accessible name.
    let title=e.title;
    if(e.category==='祈愿')title=/^「([^「」]+)」\s*祈愿(?:：|$)/.exec(title)?.[1]||title;
    else if(e.category==='补给')title=title.split('丨')[0].trim()||title;
    else if(/^(跃迁|调频)$/.test(e.category)&&title.includes(' · '))title=title.split(' · ').at(-1)||title;
    return '<b class="poolName" title="'+esc(e.title)+'">'+esc(title)+'</b>'
  }
  // Repaint only the timer text. Rebuild at an actual status boundary to
  // reapply the current filter. A hidden page never keeps a ticking interval.
  let clockTimer=0,changeAt=Infinity;
  function tick(){
    clearTimeout(clockTimer);
    if(state.pane!=='events'||document.hidden||!page.querySelector('.eventBoard'))return;
    const now=Date.now();
    if(now>=changeAt&&!panel){refresh();return}
    for(const n of page.querySelectorAll('.eventBoard .until[data-end]')){
      const begin=+n.dataset.begin,end=+n.dataset.end;
      const value=eventClock(begin,end,now,!!n.dataset.afterUpdate);
      if(n.textContent!==value)n.textContent=value;
      n.classList.toggle('soon',now>=begin&&now<end&&end-now<=172800000)
    }
    clockTimer=setTimeout(tick,1010-now%1000);
  }
  function events(){
    const g=state.eventGame,t=state.eventTab||0,record=rows.get(g),now=Date.now(),today=day(now);
    const missing=[...(record?.unavailable||[])].filter(([source])=>matchesScope(source==='community'))
      .map(([,name])=>name).join('、');
    const when=record?.offline?(record.at?'更新失败，上次更新于 '+display(record.at)+'（北京时间）':'日程更新失败'):missing?missing+'更新失败':'';
    const loading=!record||record.pending;
    const list=(record?.list||[]).map((o,i)=>({...o,i,begin:Date.parse(o.start),finish:Date.parse(o.end)}))
      .filter(o=>o.begin<o.finish&&day(o.begin)<=today+13&&day(o.finish)>=today-4);
    changeAt=(today+1)*86400000-28800000;
    for(const e of list){
      if(e.begin>now)changeAt=Math.min(changeAt,e.begin);
      if(e.finish>now)changeAt=Math.min(changeAt,e.finish)
    }
    const wait=eventWait(g);
    clearTimeout(enableRefresh);
    if(!loading&&wait)enableRefresh=setTimeout(()=>{
      if(state.pane==='events'&&state.eventGame===g&&!rows.get(g)?.pending)
        page.querySelector('[data-do=refreshEvents]')?.removeAttribute('aria-disabled');
    },wait);
    // Keep keyboard focus during a request. The action guard also enforces the cooldown.
    const label=loading?'刷新中':'刷新';
    const reload=edgeShortcut('refreshEvents',icon('reload',18),label,'eventRefresh'+(loading?' spin':''),
      'aria-label="'+label+'" aria-busy="'+!!loading+'"'+(loading||wait?' aria-disabled="true"':'')+
      (!loading&&when?' title="'+esc(when)+'"':''));
    const empty=problem=>loading?'正在加载活动日程…':record?.offline?'活动日程更新失败，请稍后重试。':problem?problem+'更新失败，请稍后重试。':'';
    const rank=e=>e.finish<=now?2:e.begin>now?1:0;
    const seen=new Set();
    let pools='',other='';
    for(const e of list.sort((a,b)=>rank(a)-rank(b)||(rank(a)===1?a.begin-b.begin:rank(a)===2?b.finish-a.finish:a.finish-b.finish))){
      if(t===1&&rank(e)!==0||t===2&&rank(e)!==1)continue;
      const pool=!e.outside&&e.category===poolLabels[g];
      if(pool&&e.finish<=now)continue;
      if(!pool&&!matchesScope(e.outside))continue;
      const identity=JSON.stringify([e.title,e.begin,e.finish,!!e.outside]);
      if(seen.has(identity))continue;
      seen.add(identity);
      const picture=e.image||'assets/day-'+g+'.webp';
      const backup=pool&&e.backupImage&&e.backupImage!==picture?' data-backup="'+esc(e.backupImage)+'"':'';
      const art='<img loading="'+(pool?'eager':'lazy')+'" class="'+(pool?'poolCover':'')+'" alt=""'+backup+' src="'+esc(picture)+'">';
      const body=pool?poolContent(e):eventName(art,e.title);
      const date=(e.startNote?stamp(e.begin)+' '+e.startNote:display(e.begin))+' – '+display(e.finish);
      const card=eventCard(body+eventTiming(e.begin,e.finish,now,date,!!e.startNote),e.link,e.title+' · '+date,pool?art:null);
      if(pool)pools+=card;else other+=card
    }
    const daily=window.mys?.eventDaily?.(g)||'';
    return eventBoard(g,t,reload,pools,other,daily,empty(missing),empty(record?.unavailable?.get('banners')||record?.unavailable?.get('game')))
  }
  document.addEventListener('error',({target})=>{
    if(!(target instanceof HTMLImageElement)||!target.closest('.eventBoard'))return;
    if(target.dataset.backup){
      const src=target.dataset.backup;
      delete target.dataset.backup;
      target.src=src;
      return;
    }
    if(target.dataset.replaced)return;
    target.dataset.replaced='1';
    target.src='assets/day-'+state.eventGame+'.webp';
  },true);
  document.addEventListener('visibilitychange',update);
  window.lacrPublic={update,action,events,eventGames,panelFor,wallOptions,leaveGallery,unavailable,poster:g=>video.get(g)?.image};
})();
