'use strict';
const demoBanner={
 hk4e:['10210121','10221'], hkrpg:['1012021','1221'], nap:['1021212','1021'],
 beyond:['','121'],bh3:['121','112'],hyg:['','']
};
const altBanner={hk4e:'20',hkrpg:'10',nap:'10',beyond:''};
const overviewSetup={
 hk4e:{subject:'UP 角色',gear:'限定武器',money:'原石',rate:160,art:['user','sword'],main:'角色活动祈愿'},
 hkrpg:{subject:'UP 角色',gear:'限定光锥',money:'星琼',rate:160,art:['user','layers'],main:'角色活动跃迁'},
 nap:{subject:'限定代理人',gear:'限定音擎',money:'菲林',rate:160,art:['user','disc'],main:'独家频段'},
 beyond:{subject:'常驻四星形录',gear:'活动五星装扮',tokens:['重现晶簇','绮刻之楔'],art:['layers','garment']},
 hyg:{subject:'新服饰部件',gear:'新家具',art:['garment','chair','garment','garment','chair','layers','grid','layers']},
 bh3:{subject:'S 级角色',gear:'目标武器',tokens:['角色补给卡','装备补给卡'],art:['user','sword','layers']}
};
const isExtra=g=>g==='hyg'||g==='bh3';
const usesUp=g=>recordGames.includes(g);
// Indices 0 and 1 retain old imports. A stack size is never a pull count.
const hygMaterial=i=>i===6?'小积木':i===5||i===7?'小星线':'';
const hygModern=(g,m)=>g==='hyg'&&!!window.lacrLedger&&m.pools.some((p,i)=>i>=2&&p.total);
const supplyOverview=(g,m)=>g==='bh3'&&!!window.lacrLedger&&m.pools.some((p,i)=>p.unknownTarget>0||i===2&&p.total);
function pullQuantity(hit){
 const q=hit.quantity;
 if(typeof q!=='number'&&(typeof q!=='string'||!/^\d+$/.test(q)))return null;
 return Number.isSafeInteger(+q)&&+q>0?+q:null
}
const hygQuantity=pullQuantity;
function hygAmounts(...indices){
 let total=0,maximum=0,count=0;
 for(const i of indices)for(const hit of sample(i).hits){
   const n=hygQuantity(hit);
   if(n===null||!Number.isSafeInteger(total+n))return {total:null,maximum:null,avg:null};
   total+=n;maximum=Math.max(maximum,n);count++
 }
 return {total,maximum:maximum||null,avg:count?total/count:null}
}
function gradeName(g,i){
 if(g==='hyg')return hygMaterial(i)||(i===1||i===4?'家具':'服饰部件');
 return g==='nap'?'S 级':g==='beyond'?(i?'五星装扮':'四星形录'):g==='bh3'?['S 级角色','目标武器','其他补给'][i]:'五星'
}
function sample(index=state.pool){
 if(window.lacrLedger)return window.lacrLedger.pool(index);
 const s=state,g=s.record;
 const model=book[g],alt=fallbackPool[g]||[0];
 const [p,...items]=s.alt?(index===0&&s.imported.has(g)?alt:[0]):model[index];
 const pending=p+(s.updated.has(g+'-'+s.alt+'-'+index)&&items.length?4:0);
 const codes=(s.alt?altBanner[g]:demoBanner[g]?.[index])||'';
 const days=g==='hyg'?[1,4,6,11,18,21]:[9,30,67,102,134,165,237,300];
 const hits=items.map(([name,pulls],i)=>({name,pulls,day:-days[i],up:codes[i]===undefined?null:codes[i]!=='0',release:codes[i]||null}));
 return {pending,items,hits,alt,knownStart:!s.alt,complete:!s.alt}
}
function cycleStats(pool,mode){
 // Unmarked supplies and the uncategorized group use the complete drop list.
 if(pool.unknownTarget>0||pool.unknownTarget===0&&pool.hits[0]?.pool==='other'){
   const targetCount=pool.hits.filter(h=>h.target===true).length;
   return {total:pool.total??pool.hits.length,unknownTarget:pool.unknownTarget,targetCount,count:targetCount,
     hitDays:pool.hits.map(h=>h.day),cycles:[],sum:0,avg:null,pending:null,tail:null,
     wins:0,losses:0,maxWin:0,maxLoss:0,debut:0,rerun:0}
 }
 let carry=0,eligible=pool.knownStart,total=pool.pending,guaranteed=pool.knownStart?false:null;
 let wins=0,losses=0,streak=0,last=null,maxWin=0,maxLoss=0,debut=0,rerun=0,targetCount=0;
 const cycles=[],owned=new Set(),hitDays=pool.pending?[0]:[];
 for(const hit of [...pool.hits].reverse()){
   const {name,pulls,day,up,release}=hit;
   total+=pulls;carry+=pulls;hitDays.push(day);
   const target=mode==='new'?!owned.has(name):mode==='up'?up:true;
   owned.add(name);
   if(mode==='up'){
     if(up===null){guaranteed=null;eligible=false;last=null;streak=0;carry=0;continue}
     if(guaranteed===false){
       if(up)wins++;else losses++;
       streak=(last===up?streak:0)+1;last=up;
       if(up)maxWin=Math.max(maxWin,streak);else maxLoss=Math.max(maxLoss,streak)
     }
     guaranteed=!up;
   }
   if(!target)continue;
   if(release==='1')debut++;if(release==='2')rerun++;
   targetCount++;
   if(eligible)cycles.push({...hit,pulls:carry});
   eligible=true;carry=0
 }
 const sum=cycles.reduce((n,r)=>n+r.pulls,0);
 return {total,hitDays,cycles:cycles.reverse(),sum,avg:cycles.length?sum/cycles.length:null,
  targetCount,count:pool.hits.length,pending:pool.pending,tail:carry+pool.pending,
  wins,losses,maxWin,maxLoss,debut,rerun}
}
function calculateOverview(g,pools){
 const poolsStats=pools.map((p,i)=>cycleStats(p,g==='hyg'&&!hygMaterial(i)?'new':usesUp(g)&&i<2?'up':'all'));
 const total=poolsStats.reduce((a,x)=>a+x.total,0);
 const days=[...new Set(poolsStats.flatMap(r=>r.hitDays))].sort((a,b)=>a-b);
 const longest=days.length>1&&days.every(Number.isFinite)&&pools.every(p=>p.complete)?Math.max(...days.slice(1).map((d,i)=>d-days[i]-1)):null;
 return {pools:poolsStats,total,longest}
}
const summaryFor=()=>window.lacrLedger?.summary()??calculateOverview(state.record,genres(state.record).map((_,i)=>sample(i)));
const comma=n=>n.toLocaleString('zh-CN');
const mean=n=>n==null?null:n.toFixed(1);
const ratio=(a,b)=>{if(!a&&!b)return null;const left=Math.round(100*a/(a+b));return left+':'+(100-left)};
const rate=(a,b)=>b?(100*a/b).toFixed(1):null;
function overviewMetrics(g,m){
 const {pools:[a,b],total,longest}=m;
 const setup=overviewSetup[g],tries=a.wins+a.losses;
 const count=['总抽数',comma(total)],absence=['最长未抽间隔',longest,'天'];
 const avg0=[setup.subject+'平均',mean(a.avg),'抽'],avg1=[setup.gear+'平均',mean(b.avg),'抽'];
 const split=['首发 / 复刻',ratio(a.debut,a.rerun)];
 if(usesUp(g))return [
  ['小保底不歪',rate(a.wins,tries),'%'],count,avg0,avg1,
  ['最多连 UP',tries?a.maxWin:null,'次'],['最多连歪',tries?a.maxLoss:null,'次'],absence,
  [g==='nap'?'首发 / 复刻出 S 比':'首发 / 复刻出金比',split[1]]
 ];
 if(hygModern(g,m)){
   const draws=(...ids)=>comma(ids.reduce((sum,i)=>sum+m.pools[i].total,0));
   const amount=(...ids)=>{const n=hygAmounts(...ids).total;return n===null?null:comma(n)};
   return [['有记录的卡池',m.pools.filter(p=>p.total).length,'个'],count,['奇造抽数',draws(5,6,7),'抽'],absence,
    ['服饰抽数',draws(0,2,3),'抽'],['家具抽数',draws(1,4),'抽'],['小星线',amount(5,7),'个'],['小积木',amount(6),'个']]
 }
 if(g==='hyg'){
   const unique=a.targetCount+b.targetCount,all=a.count+b.count;
   return [['新部件占比',rate(unique,all),'%'],count,avg0,avg1,
    ['不重复服饰',a.targetCount,'件'],['不重复家具',b.targetCount,'件'],absence,['重复获得',all-unique,'件']]
 }
 if(supplyOverview(g,m)){
   const unknown=m.pools.reduce((n,p)=>n+(p.unknownTarget||0),0);
   return [['补给分类',m.pools.filter(p=>p.total).length,'类'],count,['已标记记录',comma(total-unknown),'条'],['未标记记录',comma(unknown),'条'],
     ['角色补给',comma(a.total),'抽'],['装备补给',comma(b.total),'抽'],['其他补给',comma(m.pools[2]?.total||0),'抽'],absence]
 }
 if(g==='bh3')return [['S 级角色',a.count||null,'次'],count,avg0,avg1,
  ['目标武器',b.count||null,'次'],['角色补给',a.total,'抽'],absence,['装备补给',b.total,'抽']];
 return [['活动五星装扮',b.count||null,'次'],count,avg0,avg1,
  ['常驻四星形录',a.count||null,'次'],['常驻颂愿',a.total,'抽'],absence,['活动颂愿',b.total,'抽']]
}
function poolHighlights(g,m){
 const names=genres(g),r=m.pools[state.pool];
 const popular=m.pools.map((p,i)=>({i,total:p.total})).filter(p=>p.total).sort((a,b)=>b.total-a.total).slice(0,2);
 const rows=popular.map(({i,total})=>{
   const label=esc(names[i]||gradeName(g,i));
   const body=`<div class="costIcon">${icon(overviewSetup[g].art[i],23,1.7)}</div>
   <div class="costLabel"><span>${label}</span><small class="costHint">${g==='bh3'?'占总抽数 ':gradeName(g,i)+' · '}${rate(total,m.total)}%</small></div>
   <strong>${comma(total)}<small>抽</small></strong>`;
   return button('pool:'+i,body,'costItem',`title="查看${label}明细"`)
 }).join('');
 const toggle=g==='hyg'&&!hygMaterial(state.pool)&&r.cycles.length?button('real','<span class="switch"></span>新物品抽数','real',
   `role="switch" aria-checked="${state.raw}" title="按当前卡池分别计算获得新物品所用的抽数"`):'';
 return `<div class="sumHead"><h2>${g==='bh3'?'常用补给':'常抽卡池'}</h2>${toggle}</div>
 <div class="costPair"${popular.length===1?' style="grid-template-rows:1fr"':''}>${rows}</div>`
}
function spendLine(g,i,r){
 const opt=overviewSetup[g],label=i?opt.gear:opt.subject;
 const real=state.raw,display=real?mean(r.avg):g==='hyg'?r.targetCount:opt.rate?comma(Math.round(r.avg*opt.rate)):mean(r.avg);
 const unit=real?'抽':g==='hyg'?'件':opt.money||opt.tokens[i];
 const heading=g==='hyg'&&!real?(i?'已收集的新家具':'已收集的新服饰'):(label+(real?'平均抽数':'平均花费'));
 const body=`<div class="costIcon">${icon(opt.art[i],23,1.7)}</div>
 <div class="costLabel"><span>${heading}</span><small class="costHint">${r.avg===null?'完整记录不足':r.sum+' 抽 / '+r.cycles.length+' 次'}</small></div>
 <strong>${r.avg===null?'—':display+'<small>'+unit+'</small>'}</strong>`;
 return button('pool:'+i,body,'costItem',`title="查看${genres(g)[i]}明细" ${!r.total?'disabled':''}`)
}
function overview(m){
 const g=state.record;
 const metrics=overviewMetrics(g,m);
 const desc=window.lacrLedger?.label()??(isExtra(g)?'示例数据 · 来源待接入':state.alt?'部分历史 · 示例数据':'示例数据');
 return `<section class="overview">
 <div class="sumHead"><div><h2>全卡池统计</h2>${glyph('math','info','统计说明','math',18)}</div>
 <span>${desc}</span></div>
 <div class="numberGrid">${metrics.map(([label,v,unit])=>`<div class="scalar"><strong>${v==null?'—':v}${unit&&v!=null?'<small>'+unit+'</small>':''}</strong><span>${label}</span></div>`).join('')}</div>
 </section>
 <section class="costBlock">
 ${hygModern(g,m)||supplyOverview(g,m)?poolHighlights(g,m):`<div class="sumHead"><h2>抽卡总结</h2>
 ${button('real',`<span class="switch"></span>显示真实抽数`,'real',`role="switch" aria-checked="${state.raw}" title="显示获得目标前经历的抽数，包含中途未命中的部分"`)}</div>
 <div class="costPair">${spendLine(g,0,m.pools[0])+spendLine(g,1,m.pools[1])}</div>`}
 </section>`
}
function mathPanel(){
 const s=state,g=s.record,opt=overviewSetup[g],all=summaryFor(),{pools:[a,b],total}=all;
 const paragraph=(name,body)=>`<div class="explainer"><b>${name}</b><p>${body}</p></div>`;
 const formula=(label,r)=>paragraph(label,r.cycles.length?
  r.sum+' 抽 ÷ '+r.cycles.length+' 次 = '+mean(r.avg)+' 抽。'+(r.tail?'最后 '+r.tail+' 抽尚未获得目标，不计入平均值。':''):'记录不足，无法计算平均值。');
 if(supplyOverview(g,all)){
   const marked=[a,b].map((p,i)=>p.total&&!p.unknownTarget?formula(i?opt.gear:opt.subject,p):'').join('');
   return title('统计说明')+`<p class="sectionNote">${drawName()} · UID ${currentUID()}　本地记录</p>`+
    group('补给记录',paragraph('抽数和数量','共 '+comma(total)+' 抽。每条记录计一抽，× 后的数字为获得的物品数量，缺失时显示 —。')+
     paragraph('目标标记','标记来自原始记录。某类补给缺少标记时，仅列出逐抽结果，不推断稀有度或是否获得目标。'))+
    (marked?group('标记完整的补给',marked):'')
 }
 if(hygModern(g,all)){
   const pools=all.pools.slice(0,5).map((r,i)=>r.total?formula(esc(genres(g)[i]),r):'').join('');
   return title('统计说明')+`<p class="sectionNote">${drawName()} · UID ${currentUID()}　本地记录</p>`+
    group('统计范围',paragraph('总抽数与间隔','共 '+comma(total)+' 抽，每条记录计一抽。旧版服饰和家具分别统计。最长间隔为连续未抽取的完整天数。')+
     paragraph('奇造材料','云摇晴空和乌有雨产出小星线，露芽星产出小积木。材料数量不计入抽数，数量缺失时显示 —。'))+
    (pools?group('新物品平均抽数',paragraph('服饰与家具','各卡池按物品名称去重。重复物品的抽数计入下一件新品。起点未知时，第一段不计入平均值。')+pools):'')
 }
 const specials=usesUp(g)?
  paragraph('小保底不歪与连续结果',opt.main+'中有 '+(a.wins+a.losses)+' 次小保底可判定，其中 '+a.wins+' 次获得当期 UP。大保底不计入连胜或连歪，也不中断连续记录。结果未知时中断。')+
  paragraph('首发与复刻','在已标记期次的'+opt.subject+'中，首发 '+a.debut+' 次，复刻 '+a.rerun+' 次。包含必得 UP。'):
  g==='hyg'?paragraph('服饰和家具','按当前记录内的物品名称分别去重。重复获得计入抽数，下次获得新部件时一起计算。两类收集进度独立。'):
  g==='bh3'?paragraph('分开计算补给','角色按获得 S 级角色计算，装备按获得目标武器计算。不同补给规则独立，其他装备不计入目标武器次数。'):
  paragraph('不同的颂愿规则','常驻统计四星套装形录，活动统计五星装扮。两类道具的平均花费分开计算。');
 return title('统计说明')+
 `<p class="sectionNote">${drawName()} · UID ${currentUID()}　${window.lacrLedger?'本地记录':'示例数据'}</p>`+
 group('统计范围',paragraph('总抽数与间隔',(g==='beyond'?'常驻和活动颂愿合计 ':'所有已载入的卡池共 ')+total+' 抽，包含垫抽。最长间隔为两次抽取之间连续未抽取的完整天数。'+(window.lacrLedger?'记录有缺失时，间隔可能偏长。':'缺档时不显示。'))+specials)+
 group('每次获得目标的平均抽数',formula(opt.subject,a)+formula(opt.gear,b))+
 group('数据说明',(g==='hyg'?'':paragraph('当期 UP 标记','按抽取时的当期名单标记 UP，包含必得结果。无法确认期次时不标记。'+(window.lacrLedger?'期次资料更新至 2026 年 12 月，按北京时间匹配。':'示例名单只用于预览。')))+paragraph('显示真实抽数','从上次获得目标后累计，含中途的非目标结果。缺少起点时排除第一段。'+(opt.rate?'平均花费按未取整的平均抽数乘以 '+opt.rate+' 计算，不代表充值金额。':'同一抽取道具独立计数。'))+
 (window.lacrLedger?paragraph('数据范围',window.lacrLedger.scope()):paragraph('示例范围','同批示例记录使用同一日期。'+(isExtra(g)?'仅供预览。':'无法确认的结果显示为 —。'))))
}
