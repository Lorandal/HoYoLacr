'use strict';
(() => {
 const keys=['hk4e','hkrpg','nap','hyg','bh3'];
 let game='',serial=0,pending=0,feed=null,requestTimer,expiryTimer,feedback=null;
 const desktop=()=>window.lacrDesktop&&window.chrome?.webview;
 const opened=()=>panel==='gifts'&&game!=='';
 const displayCode=code=>code.replace(/[a-z]/g,c=>c.toUpperCase());
 const live=(row,now=Date.now())=>row.expires===null||row.expires>now;
 const retained=(row,now)=>row.hideAt==null||row.hideAt>now;
 function visible(now){
   const rows=(feed?.items||[]).filter(row=>retained(row,now));
   return rows.filter(r=>live(r,now)).concat(rows.filter(r=>!live(r,now)).sort((a,b)=>b.expires-a.expires));
 }
 const pad=n=>String(n).padStart(2,'0');
 function china(ms,full=false){
   const d=new Date(ms+8*3600000);
   const year=d.getUTCFullYear(),now=new Date(Date.now()+8*3600000);
   const date=(full||year!==now.getUTCFullYear()?year+'/':'')+pad(d.getUTCMonth()+1)+'/'+pad(d.getUTCDate());
   const time=pad(d.getUTCHours())+':'+pad(d.getUTCMinutes())+(full?':'+pad(d.getUTCSeconds()):'');
   return (!full&&d.toISOString().slice(0,10)===now.toISOString().slice(0,10)?'':date+' ')+time;
 }
 function deadline(row){
   if(row.expires===null)return '-';
   // A day-only end is exclusive at the next midnight in China. Older
   // BetterGI replies did not include an explicit precision flag.
   const dateOnly=row.dateOnly??(row.uncertain&&row.source==='BetterGI'&&(row.expires+8*3600000)%86400000===0);
   return china(row.expires-(dateOnly?1:0),true)+' 到期';
 }
 function status(){
   if(pending)return feed?.items.length?'正在刷新':'正在获取兑换码';
   if(!feed)return '仅限桌面版';
   const time=feed.updated?china(feed.updated):'';
   switch(feed.status){
    case 'cached':return time?'缓存 · '+time:'内置列表';
    case 'offline':return feed.items.length?'离线 · '+(time?'上次更新 '+time:'内置列表'):'当前离线';
    case 'partial':return '部分兑换码未更新'+(time?' · '+time:'');
    case 'error':return '刷新失败'+(feed.items.length?'，仍显示上次的兑换码':'');
    default:return time?'更新于 '+time:'内置列表';
   }
 }
 // One anonymous lookup for the game on screen. A drawer can join it, but
 // a stale response can never paint another game's page or mark it read.
 const notices=new Map(),nearWindow=86400000,pollPeriod=15*60000;
 const current=()=>state.pane==='events'?state.eventGame:state.pane==='home'&&!state.wall?state.g:'';
 const near=(row,now)=>!row.uncertain&&row.expires!=null&&row.expires>now&&row.expires-now<=nearWindow;
 const storage=key=>'lacr.gifts.seen.v1.'+key;
 let watch='',dwell,tick,background;
 function notice(key){
   if(!notices.has(key)){
     let seen=new Map();
     try{
       const saved=JSON.parse(localStorage.getItem(storage(key))||'[]');
       if(Array.isArray(saved))seen=new Map(saved.slice(-512).filter(v=>Array.isArray(v)&&
         typeof v[0]==='string'&&Number.isSafeInteger(v[1])));
     }catch{}
     notices.set(key,{seen,items:[],last:0,status:'',reconnect:false});
   }
   return notices.get(key);
 }
 function badge(){
   clearTimeout(tick);
   const key=current(),target=page.querySelector('[data-do="gifts"]');
   if(!target||!keys.includes(key))return;
   const entry=notice(key),now=Date.now();
   const reading=opened()&&game===key&&!document.hidden&&feed?.items;
   let fresh=false,urgent=false,changed=false,next=Infinity;
   for(const row of entry.items){
     const end=row.expires,soon=near(row,now);
     if(end!==null){
       if(end<=now)continue;
       next=Math.min(next,end);
       if(!row.uncertain&&end-now>nearWindow)next=Math.min(next,end-nearWindow);
     }
     const id=displayCode(row.code),last=entry.seen.get(id);
     if(reading&&feed.items.some(r=>displayCode(r.code)===id)){
       const value=soon?end:last||0;
       if(last!==value){
         entry.seen.delete(id);entry.seen.set(id,value);changed=true;
       }
     }else{
       if(last===undefined)fresh=true;
       // A corrected cutoff in the same 24-hour window is not a new alert.
       if(soon&&(!last||end-last>=nearWindow))urgent=true;
     }
   }
   if(changed){
     while(entry.seen.size>512)entry.seen.delete(entry.seen.keys().next().value);
     try{localStorage.setItem(storage(key),JSON.stringify([...entry.seen]))}catch{}
   }
   const dot=target.querySelector('.giftDot');
   if(fresh||urgent){
     if(!dot)target.insertAdjacentHTML('beforeend','<span class="giftDot" aria-hidden="true"></span>');
     target.setAttribute('aria-description',urgent?'有兑换码将在 24 小时内到期':'有新兑换码');
   }else{
     dot?.remove();target.removeAttribute('aria-description');
   }
   if(Number.isFinite(next))tick=setTimeout(()=>{
     if(opened()&&game===key)expire();
     badge();
   },Math.min(2147483647,Math.max(1,next-now)));
 }
 function remember(key,result){
   const entry=notice(key);
   if(result)entry.items=result.items;
   const now=Date.now();
   entry.last=result?.status==='cached'&&result.updated>0?Math.min(now,result.updated):now;
   entry.status=result?.status||'error';
   entry.reconnect=false;
   badge();
 }
 function endProbe(){
   if(!background)return;
   clearTimeout(background.timer);
   desktop()?.removeEventListener('message',onProbe);
   background=null;
 }
 function updateFeed(result){
   const previous=feed?.items||[];
   if(result){
     // Keep keyboard focus on the same displayed code after either kind of
     // refresh. Copy feedback belongs only to the exact original spelling.
     const ids=new Map(previous.map(row=>[displayCode(row.code),row.id]));
     for(const row of result.items)row.id=ids.get(displayCode(row.code))||row.id;
     feed=result;
     if(feedback&&!feed.items.some(row=>row.id===feedback.id&&row.code===feedback.code))feedback=null;
   }else feed={status:'error',items:previous,updated:feed?.updated||0};
   return previous;
 }
 function completeProbe(key,result){
   endProbe();
   if(current()!==key){sync();return}
   if(opened()&&key===game&&!pending){
     // A poll with identical rows only needs to update the small status line.
     const previous=updateFeed(result);
     const stamp=layer.querySelector('.giftHeading [role=status]');
     if(stamp&&previous.length&&JSON.stringify(previous)===JSON.stringify(feed.items))
       stamp.textContent=status();
     else paint();
     expire();
   }
   remember(key,result);sync();
 }
 function onProbe({data}){
   if(!background||data?.type!=='gifts'||data.key!==background.key||data.serial!==background.id)return;
   completeProbe(data.key,parse(data));
 }
 function sync(){
   const key=current(),host=desktop();
   if(watch!==key){
     endProbe();clearTimeout(dwell);dwell=null;watch=key;
   }
   badge();
   if(!host||!keys.includes(key)||dwell||background||pending||document.hidden||opened()&&game!==key)return;
   const entry=notice(key);
   const interval=entry.reconnect?3100:['offline','partial','error'].includes(entry.status)?60000:pollPeriod;
   const delay=Math.max(1500,Math.min(interval,entry.last+interval-Date.now()));
   dwell=setTimeout(()=>{
     dwell=null;
     if(current()!==key||document.hidden||pending||opened()&&game!==key)return;
     const id=++serial;
     background={key,id,timer:setTimeout(()=>completeProbe(key,null),30000)};
     host.addEventListener('message',onProbe);
     try{host.postMessage('gifts:'+key+':'+id+(entry.reconnect?':refresh':''))}
     catch{completeProbe(key,null)}
   },delay);
 }
 function line(row,now){
   const expired=!live(row,now),active=feedback?.id===row.id?feedback.state:'';
   const display=esc(displayCode(row.code));
   const label=active==='done'?'已复制':active==='writing'?'复制中':'复制';
   return '<div class="giftLine'+(expired?' expired':'')+'"><div class="giftMain"><b class="giftCode">'+
     (active==='failed'?esc(row.code):display)+'</b>'+
     (active==='failed'?'<p class="giftHelp" role="alert">自动复制失败，请按 Ctrl+C 手动复制。</p>':'')+
     (row.reward?'<p>'+esc(row.reward)+'</p>':'')+'</div>'+
     button('giftCopy:'+row.id,label,'giftCopy'+(active==='done'?' copied':''),'aria-label="'+label+' '+display+'"')+
     '<div class="giftMeta"><span'+(near(row,now)?' class="ending"':'')+'>'+(expired?'已过期 · ':'')+deadline(row)+'</span></div></div>';
 }
 function results(now){
   const rows=visible(now);
   if(rows.length)return '<div class="card giftList">'+rows.map(row=>line(row,now)).join('')+'</div>';
   if(pending)return '';
   const reason=!feed?'请打开桌面版启动器查看兑换码。':
     feed.status==='offline'?'暂无缓存的兑换码，请联网后刷新。':
     feed.status==='error'?'暂时无法获取兑换码，请稍后刷新。':
     feed.status==='partial'?'暂时无法获取兑换码，请稍后刷新。':'暂无兑换码';
   return '<div class="giftEmpty card"><p>'+reason+'</p></div>';
 }
 function body(){
   return '<div class="giftHeader"><div class="giftBar"><div class="giftHeading">'+gameImg(game)+
    '<div><b>'+esc(games[game].name)+'</b><p role="status">'+status()+'</p></div></div>'+
    (desktop()?button('giftRefresh',icon('reload',16)+'刷新','giftRefresh'+(pending?' spin':''),'aria-disabled="'+!!pending+'"'):'')+
    '</div></div><div class="giftResults" aria-busy="'+!!pending+'">'+results(Date.now())+'</div>';
 }
 function content(){
   // An unrelated host reply can rebuild the whole drawer via show(), which
   // replaces the selected node. Restore it after the panel regains focus.
   if(feedback?.state==='failed'&&window.getSelection()?.toString()===feedback.code)
     queueMicrotask(selectFailedCode);
   return title('国服兑换码')+'<div class="giftBody">'+body()+'</div>';
 }
 function selectFailedCode(){
   if(!opened()||feedback?.state!=='failed')return;
   const code=layer.querySelector('.giftHelp')?.previousElementSibling;
   if(!code)return;
   const selection=window.getSelection(),range=document.createRange();
   range.selectNodeContents(code);
   selection.removeAllRanges();selection.addRange(range);
 }
 function paint(){
   if(!opened())return;
   const wrap=layer.querySelector('.giftBody');
   if(!wrap)return;
   const prior=wrap.contains(document.activeElement)?document.activeElement.dataset.do:null;
   wrap.innerHTML=body();
   if(prior){
     const target=wrap.querySelector('[data-do="'+CSS.escape(prior)+'"]:enabled')||wrap.querySelector('[data-do=giftRefresh]');
     target?.focus({preventScroll:true});
   }
   selectFailedCode();
 }
 function expire(){
   clearTimeout(expiryTimer);
   if(!opened()||!feed)return;
   const now=Date.now(),rows=feed.items.filter(row=>retained(row,now));
   if(rows.length!==feed.items.length){
     feed.items=rows;
     if(feedback&&!rows.some(row=>row.id===feedback.id))feedback=null;
   }
   if(layer.querySelectorAll('.giftLine').length!==rows.length||
      layer.querySelectorAll('.giftLine.expired').length!==rows.filter(r=>!live(r,now)).length||
      layer.querySelectorAll('.giftMeta .ending').length!==rows.filter(r=>near(r,now)).length)paint();
   let next=Infinity;
   for(const row of rows){
     if(row.expires===null)continue;
     next=Math.min(next,live(row,now)?row.expires:row.hideAt??Infinity);
   }
   if(Number.isFinite(next))expiryTimer=setTimeout(expire,Math.min(2147483647,Math.max(1,next-now)));
 }
 function finish(result){
   clearTimeout(requestTimer);
   pending=0;
   updateFeed(result);
   paint();expire();remember(game,result);sync();
 }
 function parse(data){
   if(!['ok','cached','offline','partial'].includes(data.status)||!Array.isArray(data.items)||
      !/^[0-9a-f]{32}$/.test(data.revision))return null;
   const seen=new Set(),items=[];
   for(const item of data.items){
     if(!item||typeof item.code!=='string'||!item.code.trim()||seen.has(displayCode(item.code))||
       (item.expires!==null&&(!Number.isSafeInteger(item.expires)||item.expires<=0||item.expires>253402271999999)))continue;
     if(item.hideAt!=null&&(!Number.isSafeInteger(item.hideAt)||item.expires===null||item.hideAt<=item.expires))continue;
     if(!retained(item,Date.now()))continue;
     seen.add(displayCode(item.code));
     items.push({...item,id:data.serial+'-'+items.length});
   }
   return {status:data.status,updated:data.updated,items};
 }
 function receive({data}){
   if(!opened()||!pending||data?.type!=='gifts'||data.key!==game||data.serial!==pending)return;
   finish(parse(data));
 }
 function request(key,force=false){
   const host=desktop(),join=background?.key===key?background.id:0;
   clearTimeout(dwell);dwell=null;
   endProbe();clearTimeout(requestTimer);
   if(!force){
     clearTimeout(expiryTimer);
     game=key;feed=null;feedback=null;
   }
   pending=host?(join||++serial):0;
   if(!panel){
     show('gifts');
     host?.addEventListener('message',receive);
   }else paint();
   if(!host)return;
   requestTimer=setTimeout(()=>finish(null),30000);
   if(!join)try{host.postMessage('gifts:'+game+':'+pending+(force?':refresh':''))}
   catch{finish(null)}
 }
 function close(){
   desktop()?.removeEventListener('message',receive);
   clearTimeout(requestTimer);clearTimeout(expiryTimer);
   game='';feed=null;pending=0;feedback=null;sync();
 }
 async function copy(id){
   expire();
   const row=feed?.items.find(r=>r.id===id);
   if(!row||feedback?.state==='writing')return;
   const attempt=feedback={id,code:row.code,state:'writing'};
   const control=layer.querySelector('[data-do="giftCopy:'+id+'"]');
   control.textContent='复制中';
   control.setAttribute('aria-label','复制中 '+displayCode(row.code));
   try{
     await navigator.clipboard.writeText(row.code);
     attempt.state='done';
   }catch{attempt.state='failed'}
   expire();
   if(feedback!==attempt||!opened())return;
   paint();
   if(attempt.state==='failed'){
     const code=layer.querySelector('[data-do="giftCopy:'+id+'"]').parentElement.querySelector('.giftCode');
     code.scrollIntoView({block:'nearest'});
   }
 }
 function action(a,v,trusted){
   if(!['gifts','giftRefresh','giftCopy'].includes(a))return false;
   if(!trusted)return true;
   if(a==='gifts'&&!panel){
     const key=current();
     if(keys.includes(key))request(key);
   }else if(opened()){
     if(a==='giftRefresh'&&!pending)request(game,true);
     if(a==='giftCopy')copy(v);
   }
   return true;
 }
 function resume(event){
   const key=current();
   if(keys.includes(key)){
     const entry=notice(key);
     if(event.type==='online'&&['offline','partial','error'].includes(entry.status))entry.reconnect=true;
     if(document.hidden||entry.reconnect||entry.last&&Date.now()-entry.last>=pollPeriod){
       clearTimeout(dwell);dwell=null;
     }
   }
   expire();sync();
 }
 document.addEventListener('visibilitychange',resume);
 window.addEventListener('focus',resume);
 window.addEventListener('online',resume);
 window.lacrGifts={panel:content,action,close,sync};
})();
