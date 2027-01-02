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
// Chart spans are measured in draws, never inferred from the biggest hit.
// Indices match PullCatalog.Pools. A one-off beginner pool uses its entire
// draw allowance, not a promise of another five-star after the first.
const drawScales={
 hk4e:[90,80,90,20,90],
 hkrpg:[90,80,90,50,90,80],
 nap:[90,80,90,80,90,80],
 beyond:[70,70]
};
function pullScale(game,index,adjusted,data){
 const single=drawScales[game]?.[index];
 // A featured-item interval can include one preceding off-banner hit.
 if(single)return adjusted&&index<2&&usesUp(game)?2*single:single;
 // The supply list pools unlike historical rules. Only the explicit
 // modern target format can use the standard character / weapon scale.
 if(game==='bh3'&&index<2&&data.unknownTarget===0&&data.hits.length&&
    data.hits.every(h=>h.day>='2024-02-01'&&h.pulls<=(index===0?90:60)))return index===0?90:60;
 // Planet counts every item or its quantity, not its guaranteed rarity.
 // Also leave mixed and unknown categories on a numeric axis.
 return null
}
function drawBarWidth(value,axis,firstStandard=false){
 // Starter S guarantee is once per account. Only a confirmed beginning can
 // identify it. A complete rank column does not prove the account's first hit.
 const span=firstStandard?50:axis;
 return Math.min(1,Math.max(0,value||0)/span)*100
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
// Both character banners are already merged in draw order. Keep original hit
// identity, including when two identical characters drop in the same second.
function characterOutcomes(pool){
 const outcomes=new Map();
 let next=pool.knownStart?'small':null,losses=0,count=null;
 for(let i=pool.hits.length-1;i>=0;i--){
   const hit=pool.hits[i],{day,up,pulls}=hit;
   const dated=validWishTime(day);
   const known=!pool.missing&&typeof up==='boolean';
   const interrupted=!known||!(pulls>0&&pulls<=90)||next==='guaranteed'&&!up;
   if(interrupted){
     next=null;losses=0
   }
   const pity=known?(up?next:'small'):null;
   let radiance=false;
   if(known&&dated&&day>='2024-08-28 06:00:00'){
     count??=0;
     if(!up)losses++;
     else if(pity!=='guaranteed'){
       radiance=pity==='small'&&losses===3;
       if(radiance)count++;
       losses=0
     }
   }else losses=0;
   outcomes.set(hit,{pity,radiance,interrupted});
   next=known?(up?'small':'guaranteed'):null
 }
 // Preserve the published streak rule even if the community model disagrees.
 if(count!==null)radianceForecast(pool,hit=>{
   const outcome=outcomes.get(hit);
   if(outcome.pity==='small'&&!outcome.radiance){
     outcome.radiance=true;outcome.modelOnly=true;count++
   }
 });
 return {outcomes,radiance:count}
}
// GGanalysis, Character Event Wish, https://onebst.github.io/GGanalysis/games/genshin_impact/gacha_models.html
// These model rates apply to a non-guaranteed 5-star. They are not the published
// base rate per wish.
const radianceRates=[0,0,0,0,0,0,.01,.05,.25,1];
const radianceWait=(()=>{
 // E includes the triggering small pity. Guaranteed pulls do not advance it.
 let e=radianceRates.map(()=>0);
 for(let step=0;step<512;step++){
   const next=radianceRates.map((p,i)=>1+(1-p)/2*(e[Math.max(0,i-2)]+e[Math.min(9,i+3)]));
   if(next.every((v,i)=>Math.abs(v-e[i])<1e-11))return next;
   e=next
 }
 return e
})();
function validWishTime(day){
 if(typeof day!=='string'||!/^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d$/.test(day))return false;
 const iso=day.replace(' ','T'),stamp=Date.parse(iso+'Z');
 return Number.isFinite(stamp)&&new Date(stamp).toISOString().slice(0,19)===iso
}
// A later loss can exclude a possible ordinary win several cycles earlier.
// Trace only feasible paths within each continuous segment, never a rounded %.
function traceRadiance(history,mark){
 let allowed=1023;
 for(let i=history.length-1;i>=0;i--){
   const {hit,edges}=history[i];
   let before=0,ordinary=false;
   for(const [from,to,trigger] of edges)if(allowed & (1<<to)){
     before|=1<<from;
     if(!trigger)ordinary=true
   }
   if(before&&!ordinary)mark(hit);
   allowed=before
 }
 history.length=0
}
function radianceForecast(pool,mark){
 if(!pool?.hits?.length||pool.missing)return null;
 const since='2024-08-28 06:00:00',history=[];
 const point=c=>radianceRates.map((_,i)=>+(i===c));
 let previous='',anchored=!!pool.knownStart,guaranteed=anchored?false:null,states=null,losses=0;
 function reset(){
   states=null;guaranteed=null;anchored=false;losses=0
 }
 for(let i=pool.hits.length-1;i>=0;i--){
   const hit=pool.hits[i],{up,day,pulls}=hit;
   if(!validWishTime(day)||day<previous)return null;
   previous=day;
   if(day<since){anchored=true;guaranteed=typeof up==='boolean'?!up:null;continue}
   if(typeof up!=='boolean'||!Number.isInteger(pulls)||pulls<1||pulls>90||guaranteed&&!up){
     traceRadiance(history,mark);reset();continue
   }
   // Keep separate distributions for possible initial states, without
   // assuming equal prior odds for an import that begins mid-cycle.
   if(!states)states=anchored?[point(3)]:radianceRates.map((_,i)=>point(i));
   const edges=[],updated=[];
   if(up&&guaranteed!==false){
     for(const weights of states){
       updated.push(weights);
       if(mark)weights.forEach((w,c)=>{if(w)edges.push([c,c,false])})
     }
   }
   if(!guaranteed)for(const weights of states){
     const next=Array(weights.length).fill(0);
     for(let c=0;c<weights.length;c++){
       if(!weights[c])continue;
       const p=radianceRates[c],ordinary=weights[c]*(1-p)/2;
       const target=up?Math.max(0,c-2):Math.min(9,c+3);
       next[target]+=ordinary;
       if(mark&&ordinary)edges.push([c,target,false]);
       if(up&&p){
         next[3]+=weights[c]*p;
         if(mark)edges.push([c,3,true])
       }
     }
     const mass=next.reduce((s,v)=>s+v,0);
     if(mass>0)updated.push(next.map(v=>v/mass))
   }
   if(!updated.length){
     // A contradictory model cannot supply historical markers. A third
     // observed loss still takes precedence and needs its own guarantee.
     history.length=0;
     if(!up&&losses===2)updated.push(point(9));
     else{reset();continue}
   }else if(mark)history.push({hit,edges});
   if(!up)losses++;else if(!guaranteed)losses=0;
   states=updated;guaranteed=!up
 }
 traceRadiance(history,mark);
 if(!states||pool.pending>=90)return null;
 const bounds=values=>{
   const means=states.map(w=>w.reduce((s,v,i)=>s+v*values[i],0));
   return [Math.min(...means),Math.max(...means)]
 };
 return {guaranteed,confirmed:losses===3&&!guaranteed,chance:bounds(radianceRates),wait:bounds(radianceWait)}
}
function cycleStats(pool,mode,game,index){
 // Unmarked supplies and the uncategorized group use the complete drop list.
 if(pool.unknownTarget>0||pool.unknownTarget===0&&pool.hits[0]?.pool==='other'){
   const targetCount=pool.hits.filter(h=>h.target===true).length;
   return {total:pool.total??pool.hits.length,unknownTarget:pool.unknownTarget,targetCount,count:targetCount,
     hitDays:pool.hits.map(h=>h.day),cycles:[],sum:0,avg:null,pending:null,tail:null,
     wins:0,losses:0,maxWin:0,maxLoss:0,debut:0,rerun:0}
 }
 // Recorded spend includes the first observed interval. This says nothing
 // about the guarantee carried into that interval from an earlier banner.
 const recorded=usesUp(game);
 let carry=0,eligible=recorded||pool.knownStart,total=pool.pending,guaranteed=pool.knownStart?false:null;
 let hitSum=0,hitCount=0,tailKnown=!pool.missing;
 let wins=0,losses=0,streak=0,last=null,maxWin=0,maxLoss=0,debut=0,rerun=0,targetCount=0;
 const character=game==='hk4e'&&index===0&&mode==='up'?characterOutcomes(pool):null;
 const cycles=[],owned=new Set(),hitDays=pool.pending?[0]:[];
 for(const hit of [...pool.hits].reverse()){
   const {name,pulls,day,up,release}=hit;
   const outcome=character?.outcomes.get(hit);
   total+=pulls;carry+=pulls;hitDays.push(day);
   if(!character||pulls<=90){hitSum+=pulls;hitCount++}
   const target=mode==='new'?!owned.has(name):mode==='up'?up:true;
   owned.add(name);
   if(mode==='up'){
     if(outcome?.interrupted||typeof up!=='boolean'){
       guaranteed=null;eligible=false;last=null;streak=0;carry=0;tailKnown=false;
       if(typeof up!=='boolean')continue
     }
     if(outcome?outcome.pity==='small':(guaranteed===false||guaranteed===null&&!up&&index===0)){
       if(up)wins++;else losses++;
       streak=(last===up?streak:0)+1;last=up;
       if(up)maxWin=Math.max(maxWin,streak);else maxLoss=Math.max(maxLoss,streak)
     }
     guaranteed=!up;
   }
   if(!target)continue;
   if(release==='1')debut++;if(release==='2')rerun++;
   targetCount++;
   if(eligible){
     const cycle={...hit,pulls:carry};
     cycles.push(cycle);
     if(character)character.outcomes.set(cycle,character.outcomes.get(hit))
   }
   eligible=true;carry=0;tailKnown=!pool.missing
 }
 const sum=cycles.reduce((n,r)=>n+r.pulls,0);
 return {...character,total,hitDays,cycles:cycles.reverse(),sum,avg:cycles.length&&!pool.missing?sum/cycles.length:null,
  hitAvg:hitCount&&!pool.missing?hitSum/hitCount:null,tailKnown,
  targetCount,count:pool.hits.length,pending:pool.pending,tail:carry+pool.pending,
  wins,losses,maxWin,maxLoss,debut,rerun}
}
function calculateOverview(g,pools){
 const poolsStats=pools.map((p,i)=>cycleStats(p,g==='hyg'&&!hygMaterial(i)?'new':usesUp(g)&&i<2?'up':'all',g,i));
 const total=poolsStats.reduce((a,x)=>a+x.total,0);
 const days=[...new Set(poolsStats.flatMap(r=>r.hitDays))].sort((a,b)=>a-b);
 const longest=days.length>1&&days.every(Number.isFinite)&&pools.every(p=>p.complete)?Math.max(...days.slice(1).map((d,i)=>d-days[i]-1)):null;
 return {pools:poolsStats,total,longest}
}
const summaryFor=()=>window.lacrLedger?.summary()??calculateOverview(state.record,genres(state.record).map((_,i)=>sample(i)));
const comma=n=>n.toLocaleString('zh-CN');
const mean=n=>n==null?null:n.toFixed(2).replace(/0$/,'');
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
   `role="switch" aria-checked="${state.raw}" title="按卡池统计每次获得新物品所用的抽数"`):'';
 return `<div class="sumHead"><h2>${g==='bh3'?'常用补给':'常抽卡池'}</h2>${toggle}</div>
 <div class="costPair"${popular.length===1?' style="grid-template-rows:1fr"':''}>${rows}</div>`
}
const currencyIcons={
 '原石':'hk4e.png','星琼':'hkrpg.png','菲林':'nap.png',
 '重现晶簇':'beyond-0.png','绮刻之楔':'beyond-1.png',
 '角色补给卡':'bh3-0.png','装备补给卡':'bh3-1.png'
};
function spendAmount(value,unit){
 if(value==null)return '—';
 const file=currencyIcons[unit];
 if(!file)return value+'<small>'+unit+'</small>';
 return '<img class="spendCurrency" src="assets/currency-'+file+'" alt="'+unit+'" title="'+unit+'" draggable="false">'+value
}
function spendLine(g,i,r){
 const opt=overviewSetup[g],label=i?opt.gear:opt.subject;
 const real=state.raw,display=real?mean(r.avg):g==='hyg'?r.targetCount:opt.rate?comma(Math.round(r.avg*opt.rate)):mean(r.avg);
 const unit=real?'抽':g==='hyg'?'件':opt.money||opt.tokens[i];
 const heading=g==='hyg'&&!real?(i?'已收集的新家具':'已收集的新服饰'):(label+(real?'平均抽数':'平均花费'));
 const body=`<div class="costIcon">${icon(opt.art[i],23,1.7)}</div>
 <div class="costLabel"><span>${heading}</span><small class="costHint">${r.avg===null?'记录不足':r.sum+' 抽 / '+r.cycles.length+' 次'}</small></div>
 <strong class="spendAmount">${spendAmount(r.avg===null?null:display,unit)}</strong>`;
 return button('pool:'+i,body,'costItem',`title="查看${genres(g)[i]}明细" ${!r.total?'disabled':''}`)
}
function overview(m,merged=false){
 const g=state.record;
 const metrics=overviewMetrics(g,m);
 const desc=window.lacrLedger?.label()??(isExtra(g)?'仅显示示例数据':state.alt?'示例数据 · 部分记录':'示例数据');
 const highlights=hygModern(g,m)||supplyOverview(g,m);
 const toggle=highlights?'':button('real','<span class="switch"></span>显示真实抽数','real',`role="switch" aria-checked="${state.raw}" title="显示每次抽到目标所用的全部抽数"`);
 return `<section class="overview">
 <div class="sumHead"><div><h2>全卡池统计</h2>${glyph('math','info','统计说明','math',18)}</div>
 <span>${desc}</span>${merged?toggle:''}</div>
 <div class="numberGrid">${metrics.map(([label,v,unit])=>`<div class="scalar"><strong>${v==null?'—':v}${unit&&v!=null?'<small>'+unit+'</small>':''}</strong><span>${label}</span></div>`).join('')}</div>
 </section>
 <section class="costBlock">
 ${highlights?poolHighlights(g,m):`${merged?'':'<div class="sumHead"><h2>抽卡总结</h2>'+toggle+'</div>'}
 <div class="costPair">${spendLine(g,0,m.pools[0])+spendLine(g,1,m.pools[1])}</div>`}
 </section>`
}
function radiancePanel(pool){
 const forecast=radianceForecast(pool);
 const card=body=>group('捕获明光预测','<div class="radianceForecast">'+body+'</div>');
 if(!forecast)return card('<p>暂时无法估算。请检查或补充 5.0 以来的角色活动祈愿记录。</p>');
 const {guaranteed,confirmed,chance:[lo,hi],wait:[short,long]}=forecast;
 const notice=guaranteed?'<p>下一个五星是大保底，必得当期 UP。以下预测从之后的小保底算起。</p>':'';
 if(lo===0&&hi===1)return card(notice+'<p>早期记录不足，暂时无法估算。请补充更早的角色活动祈愿记录。</p>');
 const range=(a,b)=>a===b?a:a+'–'+b;
 const percent=p=>p===1?'100%':p>0.999?'&gt;99.9%':p<0.001?'&lt;0.1%':+(p*100).toFixed(1)+'%';
 const chance=hi===0?'极低':lo===0&&hi>=.001?'≤ '+percent(hi):range(percent(lo),percent(hi));
 const up=range(percent((1+lo)/2),percent((1+hi)/2));
 const count=range(+short.toFixed(1),+long.toFixed(1));
 const details=confirmed?'连续 3 轮都靠大保底获得 UP。按祈愿规则，下一个五星将触发明光。':
   lo===1?'模型预计下次小保底触发明光，仅供参考。':
   '触发明光平均还需 <b>'+count+' 次小保底</b>。';
 return card(notice+
   '<div class="radianceHeading"><b>下次小保底</b><span>GGanalysis 社区模型估算</span></div>'+
   '<div class="radianceMetrics"><div>触发明光<strong>'+chance+'</strong></div>'+
   '<div>获得当期 UP<strong>'+up+'</strong></div></div>'+
   '<p>'+details+'</p>'+
   (lo<1?'<p class="radianceHint">含触发当次，不计大保底。平均次数不是上限。'+
     (hi-lo>1e-8||long-short>1e-8?'早期记录不全，按可能的初始计数显示估算范围。':'')+'</p>':''))
}
function mathPanel(){
 const s=state,g=s.record,opt=overviewSetup[g],all=summaryFor(),{pools:[a,b],total}=all;
 const paragraph=(name,body)=>`<div class="explainer"><b>${name}</b><p>${body}</p></div>`;
 const formula=(label,r)=>paragraph(label,r.cycles.length?
  r.sum+' 抽 ÷ '+r.cycles.length+' 次 = '+mean(r.avg)+' 抽。'+(r.tail&&r.tailKnown!==false?'最近 '+r.tail+' 抽尚未抽到目标，不计入平均值。':''):'记录不足，无法计算平均值。');
 if(supplyOverview(g,all)){
   const marked=[a,b].map((p,i)=>p.total&&!p.unknownTarget?formula(i?opt.gear:opt.subject,p):'').join('');
   return title('统计说明')+`<p class="sectionNote">${drawName()} · UID ${currentUID()}　本地记录</p>`+
    group('补给记录',paragraph('抽数和数量','共 '+comma(total)+' 抽。每条记录计一抽，× 后的数字表示获得的物品数量，数量未知时显示 —。')+
     paragraph('目标标记','标记来自原始记录。某类补给缺少标记时，仅列出逐抽结果，不推断稀有度或是否获得目标。'))+
    (marked?group('标记完整的补给',marked):'')
 }
 if(hygModern(g,all)){
   const pools=all.pools.slice(0,5).map((r,i)=>r.total?formula(esc(genres(g)[i]),r):'').join('');
   return title('统计说明')+`<p class="sectionNote">${drawName()} · UID ${currentUID()}　本地记录</p>`+
    group('统计范围',paragraph('总抽数与间隔','共 '+comma(total)+' 抽，每条记录计一抽。旧版服饰和家具分别统计。最长间隔按两次抽取之间的完整天数计算。')+
     paragraph('奇造材料','云摇晴空和乌有雨产出小星线，露芽星产出小积木。材料数量不计入抽数，数量缺失时显示 —。'))+
    (pools?group('新物品平均抽数',paragraph('服饰与家具','各卡池按物品名称去重。抽到重复物品所用的抽数计入下一件新物品。若无法确定从哪一抽开始统计，首次获得新物品所用的抽数不计入平均值。')+pools):'')
 }
 const specials=usesUp(g)?
  paragraph('小保底、连 UP 和连歪',opt.main+'中有 '+(a.wins+a.losses)+' 次小保底可以确定结果，其中 '+a.wins+' 次获得当期 UP。大保底不计入连 UP 或连歪，也不会打断连续记录。遇到无法确定的结果时，连续记录中断。')+
  (g==='hk4e'?paragraph('捕获明光','5.0 起两个角色活动祈愿一起计算。连续 3 轮都靠大保底获得 UP 后，下一个五星必触发明光。蓝粉底还包括按 GGanalysis 社区模型回溯、能排除普通命中的记录。记录有断档就分段推算。游戏记录未标明实际触发情况，推定次数可能有误。'):'')+
  (g==='hk4e'&&s.pool===0?paragraph('预测怎么算','官方公布的明光基础概率为 0.018%，含明光的综合 UP 概率为 55%。小保底获得 UP 时，记录无法区分普通命中和明光。预测按社区模型计算两种可能，在明光计数较低时将触发概率近似为零。'):'')+
  paragraph('首发与复刻','已确认卡池期次的'+opt.subject+'中，首发 '+a.debut+' 次，复刻 '+a.rerun+' 次，均包含必得 UP。'):
  g==='hyg'?paragraph('服饰和家具','服饰和家具分别按物品名称去重，收集进度分开统计。抽到重复物品所用的抽数计入下一件新物品。'):
  g==='bh3'?paragraph('分开计算补给','角色补给统计获得 S 级角色的次数，装备补给只统计获得目标武器的次数。'):
  paragraph('常驻颂愿与活动颂愿','常驻统计四星套装形录，活动统计五星装扮。因记录无法区分实际消耗的道具，常驻颂愿按重现晶簇折算，活动颂愿按绮刻之楔折算。');
 return title('统计说明')+
 `<p class="sectionNote">${drawName()} · UID ${currentUID()}　${window.lacrLedger?'本地记录':'示例数据'}</p>`+
 (g==='hk4e'&&s.pool===0?radiancePanel(sample(0)):'')+
 group('统计范围',paragraph('总抽数与间隔',(g==='beyond'?'常驻和活动颂愿合计 ':'已加载的卡池共 ')+total+' 抽，包含垫抽。最长间隔按两次抽取之间的完整天数计算。'+(window.lacrLedger?'记录不完整时，间隔可能偏长。':'记录不完整时不显示间隔。'))+specials)+
 group('每次获得目标的平均抽数',(usesUp(g)?paragraph('平均抽数','平均抽数从已导入的第一抽算起，不计入当前垫抽。记录不全时，结果可能偏低。UP 平均抽数包含中途歪掉的抽数，上次获得 UP 后的抽数不计入平均值。遇到无法判断是否为 UP 的记录时，会从下一次确认获得 UP 后重新计算。'):'')+formula(opt.subject,a)+formula(opt.gear,b))+
 group('数据说明',(g==='hyg'?'':paragraph('当期 UP 标记','根据抽取时的卡池名单标记 UP，包括必得 UP。无法确认卡池期次时不标记。'+(window.lacrLedger?'期次资料更新至 2026 年 12 月，按北京时间匹配。':'示例名单只用于预览。')))+paragraph('显示真实抽数','从上次抽到目标后的第一抽开始，直到再次抽到目标。'+(usesUp(g)?'按已导入的记录从第一抽算起。':'若无法确定起点，首次抽到目标所用的抽数不计入平均值。')+(opt.rate?'平均花费按未取整的平均抽数乘以 '+opt.rate+' 计算，不代表充值金额。':'不同道具的用量分开统计。'))+
 (window.lacrLedger?paragraph('数据范围',window.lacrLedger.scope()):paragraph('示例范围','同批示例记录使用同一日期。'+(isExtra(g)?'仅供预览。':'无法确认的结果显示为 —。'))))
}
