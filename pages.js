'use strict';
const sources={hk4e:'Genshin Wish Export · biuuu',hkrpg:'StarRailWarpExport',nap:'ZzzSignalSearchExport',beyond:'千星奇域祈愿 · Trrrrw'};
const key=()=>state.record+'-'+state.alt+'-'+state.pool;
const drawName=()=>state.record==='beyond'?'千星奇域':games[state.record].name;
const currentUID=()=>window.lacrLedger?.uid()??(state.alt?altUID():uid(state.record==='beyond'?'hk4e':state.record));
const genres=g=>window.lacrLedger?.pools(g)??(g==='beyond'?['常驻颂愿','活动颂愿']:games[g].pools);
const logName=()=>state.record==='beyond'?'颂愿':games[state.record].log;
const sideGame=()=>state.record==='beyond'?'hk4e':state.record;
const formatsFor=g=>['UIGF v4.2',...(g==='beyond'?[]:['UIGF v4.1','UIGF v4.0']),...(g==='hk4e'?['GIGF · UIGF v3.0','GIGF · UIGF v2.2']:g==='hkrpg'?['SRGF v1.0']:[])];
function dataHero(){
 if(window.lacrLedger)return window.lacrLedger.hero();
 const s=state,g=sideGame();
 return `<div class="dataHero ${g}">
 ${img(g+'.webp','art')}<div class="wash"></div>
 <div><div class="heroTitle">${gameHeading(logName()+'记录',drawName(),'recordChooser')}</div>
 <div class="meta">${isExtra(s.record)?'<span>UID '+currentUID()+'</span>':button('uids',`UID ${currentUID()} ${icon('down',14)}`,'uid recordUid')}<span>正式服</span></div></div>
 <div class="heroActions">${isExtra(s.record)?button('math',icon('info',17)+'示例说明','glassBtn'):button('import',icon('import',17)+'导入','glassBtn')+button('export',icon('out',17)+'导出','glassBtn')+button('sync',icon('reload',17)+'更新记录','whiteBtn')}</div>
 </div>`
}
function recordEmpty(){
 if(window.lacrLedger)return window.lacrLedger.empty();
 const g=state.record;
 if(!sources[g])return empty('star','还没有'+logName()+'记录','请在桌面版导入本地备份。','recordChooser','切换游戏');
 const why=state.alt&&state.imported.has(g)?'已保留其他卡池的记录。':'支持 '+sources[g]+' 导出的文件。';
 return empty('star','还没有'+logName()+'记录',why,'import','导入记录')
}
function pullPortrait(g,hit,mark='star'){
 const art=/^[a-f0-9]{24}\.(webp|png|jpg)$/.test(hit.art||'')?'pulls/'+hit.art:window.lacrDesktop?null:portraits[g+'-'+hit.name];
 if(art)return img(art,'portrait'+(hit.art?' itemArt rank'+Number(hit.rank):''),esc(hit.name));
 return '<span class="portrait starpic">'+icon(mark,23)+'</span>'
}
function recordStrip(hits,kind,renderItem){
 if(window.lacrLedger?.strip)return window.lacrLedger.strip(hits,kind,renderItem);
 const rows=hits.map(renderItem).join('');
 if(kind==='supply')return '<div class="tableRows">'+rows+'</div>';
 return '<div class="'+(kind==='chart'?'plot chart':'tableRows list')+' vertical"><div class="ledgerTrack">'+rows+'</div></div>'
}
function poolTabs(g,all){
 const short={
   hk4e:['角色','武器','常驻','新手','集录'],hkrpg:['角色','光锥','常驻','始发','联动角色','联动光锥'],
   nap:['独家','音擎','常驻','邦布','重映','回响'],bh3:['角色','装备','其他'],
   beyond:['常驻','活动','其他'],hyg:['旧服饰','旧家具']
 };
 return '<div class="poolTabs" data-game="'+g+'" role="group" aria-label="切换卡池">'+genres(g).map((label,i)=>{
   if(g==='hyg'&&i<2&&hygModern(g,all)&&!all.pools[i].total)return '';
   const on=i===state.pool;
   return button('poolTab:'+i,esc(short[g]?.[i]||label)+(on?'<i class="poolInk" aria-hidden="true"></i>':''),'poolTab'+(on?' on':''),
     `aria-pressed="${on}" aria-label="${esc(label)}" title="${esc(label)} · ${comma(all.pools[i].total)} 抽"`)
 }).join('')+'</div>'
}
function supplyRecords(all,data,p){
 const i=state.pool,label=esc(genres('bh3')[i]||'其他补给'),hits=data.hits;
 const entries=hits.length?recordStrip(hits,'supply',hit=>{
   const name=esc(hit.name||'—'),category=esc(hit.category||'—'),n=pullQuantity(hit);
   const date=String(hit.day||'').match(/^(\d{4}-\d{2}-\d{2})(?:[ T](\d{2}:\d{2}:\d{2}))?/);
   const time=date?fmtDate(date[1])+(date[2]?'<br>'+date[2]:''):'—';
   const count=n===null?'—':'×'+comma(n);
   const target=hit.target===true?' · 已标记命中':hit.target===false?' · 已标记未命中':'';
   return `<div class="recordRow" title="${date?.[0]||'—'}　${category} · ${name}　${count}${target}">
    <span class="recordFace">${pullPortrait('bh3',hit,overviewSetup.bh3.art[i])}</span>
    <b>${category}</b><time>${time}</time><b>${name}</b><strong>${count}</strong></div>`
 }):'';
 const count=new Set(hits.map(h=>h.item||h.name).filter(Boolean)).size;
 const readings=[['累计抽数',p.total,'抽'],['物品种类',count,'种'],['已标记记录',p.total-(p.unknownTarget||0),'条'],['未标记记录',p.unknownTarget||0,'条']];
 return `<div class="dataPage ledger">${dataHero()}
  <div class="splitSummary">${overview(all)}
  <section class="logGroup"><div class="logTitle"><div>
   <h2 class="poolTitle">${label}</h2></div>
   <div class="logTools">${window.lacrLedger.detailButton(p.total)}</div></div>
   ${poolTabs('bh3',all)}
   ${entries||'<div class="noPlot">这个分类还没有记录</div>'}
  </section>
  <section class="poolSummary"><div class="sumHead"><h2>分类统计</h2><span>${label}</span></div>
   <div class="readings">${readings.map(([k,n,unit])=>`<div class="reading"><span>${k}</span><strong>${comma(n)}<small>${unit}</small></strong></div>`).join('')}</div>
  </section></div></div>`
}
function records(){
 const s=state,g=s.record,all=summaryFor(),index=s.pool;
 if(!all.total&&!all.present)return `<div class="dataPage">${dataHero()}${recordEmpty()}</div>`;
 const data=sample(),p=all.pools[index],opt=overviewSetup[g];
 if(supplyOverview(g,all)&&(p.unknownTarget||!p.total||index===2))return supplyRecords(all,data,p);
 const modern=hygModern(g,all),material=modern&&hygMaterial(index);
 const adjusted=s.raw&&(modern?!material&&!!p.cycles.length:index<2&&(usesUp(g)||g==='hyg'));
 const hits=adjusted?p.cycles:data.hits;
 const rare=modern?(adjusted?'新':'')+gradeName(g,index):adjusted?(index?opt.gear:opt.subject):gradeName(g,index);
 const label=genres(g)[index],pending=adjusted?p.tail:data.pending;
 const count=hits.length;
 const complete=adjusted||data.knownStart?count:Math.max(0,count-1);
 const meanPulls=usesUp(g)?mean(adjusted?p.avg:p.hitAvg)??'—':
   complete&&!data.missing?(hits.reduce((a,b,i)=>i<complete?a+b.pulls:a,0)/complete).toFixed(1):'—';
 const amount=material?hygAmounts(index):null;
 const value=hit=>material?hygQuantity(hit):hit.pulls;
 const unit=material?' 个':' 抽';
 const scale=pullScale(g,index,adjusted,data);
 const maximum=scale||Math.ceil(hits.reduce((a,x)=>Math.max(a,value(x)||0),1)/10)*10;
 const starter=g==='nap'&&index===2&&data.knownStart&&!data.missing?data.hits.at(-1):null;
 const figure=t=>t==null?'—':t+' <small>'+unit.trim()+'</small>';
 const pic=hit=>{
   const badge=!modern&&hit.up===true?`<sup class="upMark" aria-label="当期 UP" title="当期 UP${hit.release==='1'?' · 首发':hit.release==='2'?' · 复刻':''}">UP</sup>`:'';
   const fallback=s.history?`<span class="missingArtName" aria-hidden="true">${esc(hit.name)}</span>`:'';
   return `<div class="recordFace${p.outcomes?.get(hit)?.radiance?' radiance':''}">${pullPortrait(g,hit,opt.art[index]||'star')}${fallback}${badge}</div>`
 };
 const row=(name,value,suffix)=>`<div class="reading"><span>${name}</span><strong>${value}${value==='—'?'':'<small>'+suffix+'</small>'}</strong></div>`;
 const shown=s.history&&!material&&!data.missing&&pending>0&&(!adjusted||p.tailKnown!==false)?[{pity:true},...hits]:hits;
 const plot=shown.length?recordStrip(shown,s.history?'list':'chart',hit=>{
   if(hit.pity)return `<div class="recordRow pityCard"><span>已垫</span><strong>${figure(pending)}</strong></div>`;
   const t=value(hit),width=drawBarWidth(t,maximum,hit===starter),text=t==null?'—':t+unit,n=esc(hit.name);
   const long=!material&&t>70?' longPull':'';
   const date=esc(fmtDate(hit.day)),tip=date+'　'+n+(!modern&&hit.up?' · 当期 UP':'')+' · '+text;
   if(s.history)return `<div class="recordRow" title="${tip}">${pic(hit)}<b class="hitName">${n}</b><strong>${figure(t)}</strong></div>`;
   return `<div class="column${long}" title="${tip}">${pic(hit)}
   <div class="hitCaption"><span class="hitName">${n}</span></div>
   <div class="columnTop" style="--barW:${width}%"><b>${figure(t)}</b>${t==null?'':'<div class="bar"></div>'}</div></div>`
 }):'';
 const readings=row('累计抽数',p.total,'抽')+(material?
   row('获得'+material,amount.total==null||!count?'—':comma(amount.total),'个')+
   row('每抽平均',mean(amount.avg)??'—','个')+row('单抽最多',amount.maximum??'—','个'):
   modern?row('不重复'+(index===1||index===4?'家具':'服饰'),p.targetCount,'件')+
   row('新物品平均抽数',mean(p.avg)??'—','抽')+row('距上次新物品',p.total?p.tail:'—','抽'):
   row(rare+'次数',adjusted&&usesUp(g)?p.targetCount:count,'次')+row(rare+'平均抽数',meanPulls,'抽')+
   row('距上次获得'+rare,p.total&&!data.missing&&(!adjusted||p.tailKnown!==false)?pending:'—','抽'));
 const reason=data.missing?'部分记录缺少等级':data.hits.length?'缺少完整的抽取周期':p.total?'现有记录中没有'+rare:'此卡池还没有记录';
 const emptyPlot=`<div class="noPlot">${reason}${adjusted?button('real','查看原始记录','textBtn'):''}</div>`;
 return `<div class="dataPage ledger">${dataHero()}
 <div class="splitSummary historyBoard">
 <section class="logGroup">
 <div class="logTitle"><div><h2 class="poolTitle">${esc(label)}</h2><small>${material?material+'数量':adjusted?(modern?rare+'抽数':'真实抽数'):rare+'记录'}</small></div>
 <div class="logTools">${window.lacrLedger?.detailButton?.(p.total)||''}<div class="segments">${tag('history:0',icon('chart',17)+'图表',!s.history)}${tag('history:1',icon('grid',17)+'卡片',s.history)}</div></div></div>
 ${poolTabs(g,all)}
 ${plot||emptyPlot}
 </section>
 <div class="ledgerStats">
 ${overview(all,true)}
 <section class="poolSummary">
 <div class="sumHead"><div><h2>卡池明细</h2>${g==='hk4e'&&index===0?button('math:radiance','捕获明光（推定） '+(p.radiance==null?'—':p.radiance+' 次'),'radianceTotal','title="查看捕获明光预测与统计说明"'):''}</div><span>${s.updated.has(key())?'刚刚更新':label}</span></div>
 <div class="readings">${readings}</div>
 </section></div></div></div>`
}
function empty(k,t,desc,act,action){
 return `<section class="empty"><span>${icon(k,42,1.5)}</span><h2>${t}</h2>${desc?'<p class="emptyDetail">'+desc+'</p>':''}${button(act,action,'primary')}</section>`;
}
function signInRequired(k,label){
 const expired=state.expired;
 return `<div class="signPage">${empty(k,expired?'米哈游账号登录已失效':'尚未登录米哈游账号',expired?'用原账号重新登录即可保留已选角色。':'登录后可选择用于'+label+'的角色。','login',expired?'重新扫码':'登录米哈游账号')}</div>`
}
function checkin(){
 if(window.mys)return window.mys.checkin();
 const s=state,total=myRoles().length,done=signedCount(),all=done===total,signing=s.signing.size>0;
 if(!connected())return signInRequired('calendar','签到');
 if(!total)return '<div class="signPage">'+empty('calendar','预览中没有可签到的角色','','account','账号与工具')+'</div>';
 const failures=myRoles().filter(r=>s.issues.has(r.g)).length;
 const action=all?'今日已完成':signing?'签到中…':failures&&failures===total-done?'重试签到':'一键签到';
 return `<div class="signPage">
 <div class="signIntro"><div>${avatar()}<div><h1>米游社签到</h1>${button('account','米哈游账号 '+icon('down',15),'who')}</div></div>
 ${button('signAll',icon(all?'checkCircle':'calendar',20)+action,'primary',signing||all?'disabled':'')}</div>
 <div class="checkBody">
 <section class="checkSummary"><div class="ring" style="--fill:${done/total*360}deg"><div><strong>${done}<small> / ${total}</small></strong><span>今日已签</span></div></div>
 <h2>${all?'今日签到完成':signing?'正在签到':failures?failures+' 个角色签到失败':'还有 '+(total-done)+' 个角色未签到'}</h2>
 ${failures&&!all?'<p>重试时会跳过已签到的角色。</p>':''}
 </section>
 <section class="roleList"><div class="rowTitle">已选角色 <span>本月签到</span></div>
 ${myRoles().map(({g,nick,region,days})=>{
 const ok=s.signed.has(g),ing=s.signing.has(g),err=s.issues.has(g);
 return `<div class="role">${gameImg(g)}<div class="roleText"><b>${games[g].name}</b><span>${nick} · ${region}　${uid(g)}</span>${err?'<span class="error">连接超时，请重试</span>':''}</div>
 <div class="days">${days+(ok?1:0)} 天</div>
 ${button('sign:'+g,ok?icon('check',17)+'已签到':ing?'签到中':err?'重试':'签到','signOne'+(ok?' done':''),ing||ok||signing?'disabled':'')}</div>`}).join('')}
 </section></div>
 <div class="foot">${icon('info',16)}预览中只模拟签到，不会向米游社发送请求。</div></div>`
}

const dailySamples={
 hk4e:['原粹树脂',156,200,'今天 17:52',[['每日委托','3 / 4'],['探索派遣','2 人已完成'],['洞天宝钱','1,820 / 2,400']]],
 hkrpg:['开拓力',218,300,'今天 20:12',[['每日实训','500 / 500'],['委托派遣','4 人已完成'],['后备开拓力','860 / 2,400']]],
 nap:['电量',120,240,'明天 00:00',[['今日活跃度','300 / 400'],['录像店经营','营业中'],['刮刮卡','已完成']]]
};
function daily(){
 if(window.mys)return window.mys.daily();
 const s=state;
 if(!connected())return signInRequired('clock','今日动态');
 if(!myRoles().length)return '<div class="signPage">'+empty('clock','预览中没有可显示的角色','','account','账号与工具')+'</div>';
 return `<div class="dailyPage">
 <div class="pageHead"><div><h1>今日动态</h1><div class="subhead">${s.fresh?'示例数据已刷新':'示例数据'}</div></div><div>${button('reloadDaily',icon('reload',18)+'刷新','whiteBtn')+button('page:sign',icon('calendar',18)+'签到 '+signedCount()+'/'+myRoles().length,'primary')}</div></div>
 <div class="dailyGrid">${myRoles().map(({g,nick})=>{
  const [label,val,max,when,rows]=dailySamples[g];
  return `<article class="note ${g}">
   <div class="noteImg">${img(g+'.webp','art')}<div class="noteName"><b>${games[g].name}</b><span>${nick} · ${uid(g)}</span></div></div>
   <div class="power"><div>${label}<strong>${val}<small> / ${max}</small></strong></div><div class="track"><i style="width:${val/max*100}%"></i></div><span>${icon('clock',15)}预计${when} 恢复至上限</span></div>
   <div class="noteRows">${rows.map(([l,t])=>`<div>${l}<b>${t}</b></div>`).join('')}</div>
   <div class="noteBottom">${button('events:'+g,'查看活动'+icon('right',14),'textBtn')+button('go:'+g,'游戏主页'+icon('arrow',16),'textBtn')}</div>
  </article>`
 }).join('')}</div></div>`
}
const schedules={
 hk4e:[['极夜初晓时','角色活动祈愿',-11,6,'a4.png'],['提瓦特拼好豆','创作征集',-2,12,1],['仍将续写的旅途','主题讨论',-9,2,0],['浪迹浮尘里','主题创作',4,14,2]],
 hkrpg:[['戏剧之王','联动主题活动',-4,18,1],['星空剧场 4','音乐分享',-8,2,0],['走近星穹','角色专题',-4,11,2],['下半期活动跃迁','角色跃迁',12,30,'a12.png']],
 nap:[['限时频段','独家频段',-5,9,'a30.jpg'],['丽都导览','主题视频',-1,5,0],['耀嘉音音乐特辑','音乐分享',-15,1,2],['前瞻特别节目','版本预告',3,3,1]]
};
function fmtDate(i){if(typeof i==='string')return i.slice(0,10).replaceAll('-','/');const d=new Date(2026,11,27+i);return (d.getMonth()+1)+'/'+String(d.getDate()).padStart(2,'0')}
const eventPic=(g,id)=>typeof id==='number'?news[g].pictures[id].file:id;
const matchesScope=outside=>(state.eventScope===2)===!!outside;
function gameHeading(label,name,action){
 const chooser=button(action,name+'<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6.8 9.5a.8.8 0 0 1 .62-1.3h9.16a.8.8 0 0 1 .62 1.3l-4.58 5.56a.8.8 0 0 1-1.24 0z" fill="currentColor"/></svg>','eventChoice','title="切换游戏" aria-haspopup="dialog"');
 return `<h1 class="gameHeading">${label}<span aria-hidden="true"> · </span>${chooser}</h1>`
}
function eventHeading(g,t,reload=''){
 const tools=(window.lacrGifts?edgeShortcut('gifts',icon('gift',18),'兑换码','eventGifts','aria-label="兑换码"'):'')+reload;
 return `<div class="pageHead">${gameHeading('动态活动',games[g].name,'eventChooser')}
 <div>${tools?'<div class="eventActions">'+tools+'</div>':''}<div class="segments">${['全部','进行中','即将开始'].map((txt,i)=>tag('eventTab:'+i,txt,i===t)).join('')}</div></div></div>`
}
function eventName(art,title){
 return `<span class="eventName">${art}<span><b>${esc(title)}</b></span></span>`
}
function eventSource(url){
 return typeof url==='string'&&/^https:\/\/(?:www\.miyoushe\.com\/(?:ys|sr|zzz|planet|bh3)\/article\/[1-9]\d{0,16}\/?|(?:(?:sr|zzz)\.mihoyo\.com\/news|www\.bh3\.com\/news\/693)\/[1-9]\d{0,16})$/.test(url);
}
function eventCard(body,url,title,poolArt=null,track=''){
 const linked=eventSource(url),caption=esc(title),pool=poolArt!==null;
 const attrs=linked?' href="'+esc(url)+'" target="_blank" rel="noopener noreferrer"':'';
 if(pool)body+=linked?'<a class="poolLink navExternal"'+attrs+' aria-label="'+caption+'">'+poolArt+'</a>':poolArt;
 const card=linked&&!pool?'<a class="eventRow navExternal" title="'+caption+'"'+attrs+'>'+body+'</a>':
   '<article class="eventRow" title="'+caption+'">'+body+'</article>';
 return '<div class="navEvent"'+track+'>'+card+'</div>'
}
// Each column represents one Beijing calendar day. An end at exactly midnight
// belongs to the previous day's bar. The tooltip keeps the precise timestamps.
function eventCalendar(entries,now){
 if(!entries.length)return {ruler:'',cards:''};
 const day=ms=>Math.floor((ms+28800000)/86400000),today=day(now);
 const dates=entries.map(e=>({...e,first:day(e.begin),last:day(e.finish-1)}));
 const start=Math.max(today-21,Math.min(today-2,...dates.map(e=>e.first)));
 const end=Math.min(today+42,Math.max(today+4,...dates.map(e=>e.last)));
 const count=end-start+1,percent=n=>100*n/count+'%';
 const date=d=>{const t=new Date(d*86400000);return (t.getUTCMonth()+1)+'.'+String(t.getUTCDate()).padStart(2,'0')};
 // Space the labels from today so a new month cannot push two labels together.
 const step=Math.ceil(count/8);
 let ticks='';
 for(let d=start;d<=end;d++){
   if((d-today)%step)continue;
   ticks+='<span style="--tick:'+percent(d-start+.5)+'"'+(d===today?' aria-current="date"':'')+'>'+date(d)+'</span>'
 }
 const ruler='<div class="eventScale"><div data-first="'+start+'" data-days="'+count+'" style="--day:'+percent(1)+'">'+ticks+'</div></div>';
 const cards=dates.map(e=>{
   const left=Math.max(0,e.first-start),right=Math.max(0,end-e.last),days=count-left-right;
   const track=' style="--start:'+percent(left)+';--span:'+percent(days)+'"';
   return eventCard(e.body,e.link,e.title,null,track);
 }).join('');
 return {ruler,cards}
}
const poolLabels={hk4e:'祈愿',hkrpg:'跃迁',nap:'调频',hyg:'星海唤舟',bh3:'补给'};
function eventBoard(g,tab,reload,pools,other,daily,error='',poolError=''){
 const scope=state.eventScope===2?2:1;
 const kinds=['游戏活动','社区活动'].map((name,i)=>tag('eventScope:'+(i+1),name,scope===i+1,'eventFilter')).join('');
 const blank=msg=>'<p class="noEvents">'+esc(msg)+'</p>';
 return '<div class="eventsPage">'+eventHeading(g,tab,reload)+'<div class="eventBoard noteRight"><aside class="eventSide">'+
   '<section class="eventPools"><div class="eventTools"><h2>'+poolLabels[g]+'</h2></div><div class="eventPoolList">'+
   (pools||blank(poolError||'暂无符合筛选条件的卡池。'))+'</div></section>'+
   '<section class="eventDaily">'+daily+'</section></aside>'+
   '<section class="timeline"><div class="eventTools"><div class="eventKinds segments">'+kinds+'</div></div>'+
   other.ruler+'<div class="eventCards">'+(other.cards||blank(error||'暂无符合筛选条件的活动。'))+'</div></section></div></div>'
}
function eventClock(begin,end,now,afterUpdate=false){
 if(now>=end)return '已结束';
 const future=begin>now;
 if(future&&afterUpdate)return '更新后开启';
 const secs=Math.ceil(((future?begin:end)-now)/1000),days=Math.floor(secs/86400);
 const pair=n=>String(Math.floor(n)).padStart(2,'0');
 return (future?'距开启 ':'距结束 ')+(days?days+' 天 ':'')+pair(secs%86400/3600)+':'+pair(secs%3600/60)+':'+pair(secs%60)
}
function eventClockMarkup(value){
 // Keep each time unit as a single, normally shaped run.
 return esc(value).replace(/\d+/g,n=>'<span class="clockUnit">'+n+'</span>')
}
function updateEventClock(node,value){
 const old=node.textContent;
 if(old===value)return;
 if(old.replace(/\d+/g,'#')!==value.replace(/\d+/g,'#')){
   node.innerHTML=eventClockMarkup(value);
   return
 }
 const units=value.match(/\d+/g)||[];
 units.forEach((unit,i)=>{
   const text=node.children[i].firstChild;
   if(text.data!==unit)text.data=unit
 });
}
function eventTiming(begin,end,now,period,afterUpdate=false){
 const soon=now>=begin&&now<end&&end-now<=172800000;
 return '<span title="'+esc(period)+'" aria-description="'+esc(period)+'" class="until'+(soon?' soon':'')+'" data-begin="'+begin+
  '" data-end="'+end+'"'+(afterUpdate?' data-after-update="true"':'')+'>'+eventClockMarkup(eventClock(begin,end,now,afterUpdate))+'</span>'
}
function sampleEventSource(g,i,pic){
 return typeof pic==='number'?news[g].pictures[pic].link:g==='hk4e'&&i===0?news[g].groups[1][0].link:null;
}
function events(){
 if(window.lacrPublic)return window.lacrPublic.events();
 const g=state.eventGame,t=state.eventTab||0,start=Date.UTC(2026,11,26,16);
 let pools='';
 const other=[];
 schedules[g].forEach(([n,type,from,to,pic],i)=>{
   const pool=/祈愿|跃迁|频段/.test(type),outside=!pool&&!type.includes('联动主题');
   if(t===1&&(from>0||to<0)||t===2&&from<=0||!pool&&!matchesScope(outside))return;
   const art=img(eventPic(g,pic),pool?'poolCover':'');
   const body=pool?'<b class="poolName">'+esc(n)+'</b>':eventName(art,n);
   const period=fmtDate(from)+' – '+fmtDate(to);
   const begin=start+from*86400000,finish=start+(to+1)*86400000-1;
   const content=body+eventTiming(begin,finish,start,period),link=sampleEventSource(g,i,pic),title=n+' · '+period;
   if(pool)pools+=eventCard(content,link,title,art);else other.push({begin,finish,body:content,link,title})
 });
 const sample=dailySamples[g],role=myRoles().find(r=>r.g===g);
 const note=connected()&&role&&sample?'<article class="note"><div class="noteName">'+esc(role.nick)+'</div><div class="noteRows">'+
   [[sample[0],sample[1]+' / '+sample[2]],...sample[4]].map(([l,t])=>'<div>'+esc(l)+'<b>'+esc(t)+'</b></div>').join('')+'</div></article>':
   button(connected()?'roles':'login',connected()?'选择游戏角色':'登录后查看便笺','textBtn');
 return eventBoard(g,t,'',pools,eventCalendar(other,start),'<div class="eventTools eventDailyHead"><h2>便笺</h2></div><div class="eventDailyBody eventDailyCards">'+note+'</div>')
}
