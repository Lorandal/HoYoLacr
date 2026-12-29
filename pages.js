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
 return '<div class="'+(kind==='chart'?'plot':'tableRows')+'">'+hits.map(renderItem).join('')+'</div>'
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
   ${button('choosePool',label+icon('down',16),'poolTitle','title="切换补给分类"')}</div>
   <div class="logTools">${window.lacrLedger.detailButton(p.total)}</div></div>
   ${entries||'<div class="noPlot">这个分类还没有记录'+button('choosePool','切换分类','textBtn')+'</div>'}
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
 const meanPulls=complete&&!data.missing?(hits.reduce((a,b,i)=>i<complete?a+b.pulls:a,0)/complete).toFixed(1):'—';
 const amount=material?hygAmounts(index):null;
 const value=hit=>material?hygQuantity(hit):hit.pulls;
 const unit=material?' 个':' 抽';
 const maximum=hits.reduce((a,x)=>Math.max(a,value(x)||0),1);
 const pic=hit=>{
   const badge=!modern&&hit.up===true?`<sup class="upMark" aria-label="当期 UP" title="当期 UP${hit.release==='1'?' · 首发':hit.release==='2'?' · 复刻':''}">UP</sup>`:'';
   return `<div class="recordFace">${pullPortrait(g,hit,opt.art[index]||'star')}${badge}</div>`
 };
 const row=(name,value,suffix)=>`<div class="reading"><span>${name}</span><strong>${value}${value==='—'?'':'<small>'+suffix+'</small>'}</strong></div>`;
 const plot=count?recordStrip(hits,s.history?'list':'chart',hit=>{
   const t=value(hit),width=(t||0)/maximum*100,text=t==null?'—':t+unit,n=esc(hit.name);
   if(s.history)return `<div class="recordRow" title="${fmtDate(hit.day)}　${n} · ${text}">${pic(hit)}<b>${n}</b><time>${fmtDate(hit.day)}</time><div class="track"><i style="width:${width}%"></i></div><strong>${text}</strong></div>`;
   return `<div class="column" title="${fmtDate(hit.day)}　${n}${!modern&&hit.up?' · 当期 UP':''} · ${text}">
   <div class="columnTop" style="--barH:${width}%"><b>${material?text:t??'—'}</b>${t==null?'':'<div class="bar"></div>'}</div>${pic(hit)}<span>${n}</span></div>`
 }):'';
 const readings=row('累计抽数',p.total,'抽')+(material?
   row('获得'+material,amount.total==null||!count?'—':comma(amount.total),'个')+
   row('每抽平均',mean(amount.avg)??'—','个')+row('单抽最多',amount.maximum??'—','个'):
   modern?row('不重复'+(index===1||index===4?'家具':'服饰'),p.targetCount,'件')+
   row('新物品平均抽数',mean(p.avg)??'—','抽')+row('距上次新物品',p.total?p.tail:'—','抽'):
   row(rare+'次数',count,'次')+row(rare+'平均抽数',meanPulls,'抽')+row('距上次获得'+rare,p.total&&!data.missing?pending:'—','抽'));
 const reason=data.missing?'部分记录缺少等级':data.hits.length?'缺少完整的抽取周期':p.total?'现有记录中没有'+rare:'此卡池还没有记录';
 const emptyPlot=`<div class="noPlot">${reason}${button(adjusted?'real':'choosePool',adjusted?'查看原始记录':'切换卡池','textBtn')}</div>`;
 return `<div class="dataPage ledger">${dataHero()}
 <div class="splitSummary">${overview(all)}
 <section class="logGroup">
 <div class="logTitle"><div>${button('choosePool',label+icon('down',16),'poolTitle','title="切换卡池"')}<small>${material?material+'数量':adjusted?(modern?rare+'抽数':'真实抽数'):rare+'记录'}</small></div>
 <div class="logTools">${window.lacrLedger?.detailButton?.(p.total)||''}<div class="segments">${tag('history:0',icon('chart',17)+'图表',!s.history)}${tag('history:1',icon('list',17)+'列表',s.history)}</div></div></div>
 ${plot||emptyPlot}
 </section>
 <section class="poolSummary">
 <div class="sumHead"><h2>卡池明细</h2><span>${s.updated.has(key())?'刚刚更新':label}</span></div>
 <div class="readings">${readings}</div>
 </section></div></div>`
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
const eventScopes=['全部活动','游戏活动','社区活动'];
const matchesScope=outside=>!state.eventScope||state.eventScope===(outside?2:1);
function calendarMonth(month,year){
 return '<div class="calendarMonth"><h2>'+month+' 月 <small>'+year+'</small></h2>'+
   button('chooseScope',eventScopes[state.eventScope||0]+icon('down',14),'eventFilter','title="筛选活动类型" aria-haspopup="dialog"')+'</div>';
}
function gameHeading(label,name,action){
 const chooser=button(action,name+'<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6.8 9.5a.8.8 0 0 1 .62-1.3h9.16a.8.8 0 0 1 .62 1.3l-4.58 5.56a.8.8 0 0 1-1.24 0z" fill="currentColor"/></svg>','eventChoice','title="切换游戏" aria-haspopup="dialog"');
 return `<h1 class="gameHeading">${label}<span aria-hidden="true"> · </span>${chooser}</h1>`
}
function eventHeading(g,t,reload=''){
 return `<div class="pageHead">${gameHeading('版本活动',games[g].name,'eventChooser')}
 <div>${window.lacrGifts?edgeShortcut('gifts',icon('gift',18),'兑换码','eventGifts','aria-label="兑换码"'):''}${reload}<div class="segments">${['全部','进行中','即将开始'].map((txt,i)=>tag('eventTab:'+i,txt,i===t)).join('')}</div></div></div>`
}
function eventCategory(category){
 return !category||['活动','限时活动','限时参与','游戏活动','游戏内活动','社区活动'].includes(category)?'':esc(category);
}
function eventName(art,title,category,outside){
 return `<span class="eventName">${art}<span><b>${esc(title)}</b><small><em class="${outside?'outside':'inside'}">${outside?'社区活动':'游戏活动'}</em>${eventCategory(category)}</small></span></span>`
}
function eventSource(url){
 return typeof url==='string'&&/^https:\/\/(?:www\.miyoushe\.com\/(?:ys|sr|zzz|planet|bh3)\/article\/\d{1,17}\/?|(?:(?:sr|zzz)\.mihoyo\.com\/news|www\.bh3\.com\/news\/693)\/[1-9]\d{0,16})$/.test(url);
}
function eventRowLink(row,url,title){
 if(!eventSource(url))return row;
 return '<div class="navEvent">'+row+'<a class="navEventLink" target="_blank" rel="noopener noreferrer" href="'+esc(url)+
  '" aria-label="查看原文 · '+esc(title)+'" title="在浏览器中查看原文">查看原文'+icon('out',14)+'</a></div>';
}
function sampleEventSource(g,i,pic){
 return typeof pic==='number'?news[g].pictures[pic].link:g==='hk4e'&&i===0?news[g].groups[1][0].link:null;
}
function events(){
 if(window.lacrPublic)return window.lacrPublic.events();
 const s=state,g=s.eventGame,t=s.eventTab||0;
 const matches=([,type,start,end])=>matchesScope(!/祈愿|跃迁|频段|联动主题/.test(type))&&(t===0||(t===1&&start<=0&&end>=0)||(t===2&&start>0));
 const days=Array.from({length:18},(_,i)=>i-4);
 const list=schedules[g].map((item,i)=>[item,i]).filter(([item])=>matches(item));
 return `<div class="eventsPage">${eventHeading(g,t)}
 <div class="timeline">
 <div class="calendarHead">${calendarMonth(12,2026)}<div class="dates">${days.map(d=>`<span class="${d===0?'today':''}">${d===0?'今':d===5?'1/1':Number(fmtDate(d).split('/')[1])}</span>`).join('')}</div></div>
 ${!list.length?'<p class="noEvents">暂无符合条件的活动。</p>':list.map(([[n,type,start,end,pic],i])=>{
 const inFuture=start>0;
 const begin=Math.max(-4,start),finish=Math.min(13,end);
 const row=button('event:'+i,`${eventName(img(eventPic(g,pic)),n,type,!/祈愿|跃迁|频段|联动主题/.test(type))}
 <span class="lane"><span class="runBar c${i%4}" style="grid-column:${begin+5}/${finish+6}">${finish-begin>=3?fmtDate(start)+' – '+fmtDate(end):''}</span></span>
 <span class="until ${end<=2?'soon':''}">${inFuture?start+' 天后开始':'剩余 '+end+' 天'} ${icon('right',16)}</span>`,'eventRow');
 return eventRowLink(row,sampleEventSource(g,i,pic),n)
 }).join('')}</div></div>`
}
function activityDetail(){
 const g=state.eventGame,[n,type,start,end,pic]=schedules[g][state.eventIndex];
 const url=sampleEventSource(g,state.eventIndex,pic);
 const link=url?`<a class="textBtn newsSource" href="${esc(url)}" target="_blank" rel="noopener noreferrer">查看原文 ↗</a>`:'';
 return `<div class="modal eventModal">${img(eventPic(g,pic),'eventBanner')}<h2>${esc(n)}</h2><p class="eventMeta">${games[g].name} · ${/祈愿|跃迁|频段|联动主题/.test(type)?'游戏活动':'社区活动'} · ${type}<br>${fmtDate(start)} – ${fmtDate(end)}　示例日程</p>${link}${pair('dismiss','返回','go:'+g,'游戏主页')}</div>`
}
