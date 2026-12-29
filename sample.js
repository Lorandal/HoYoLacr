const games={
 bh3:{name:'崩坏3',short:'崩坏3',exe:'BH3.exe',uid:'',log:'补给',pools:['角色补给','装备补给']},
 hk4e:{name:'原神',short:'原神',exe:'YuanShen.exe',uid:'',fps:true,touch:true,log:'祈愿',pools:['角色活动祈愿','武器活动祈愿','常驻祈愿']},
 hkrpg:{name:'崩坏：星穹铁道',short:'星穹铁道',exe:'StarRail.exe',uid:'',fps:true,touch:true,log:'跃迁',pools:['角色活动跃迁','光锥活动跃迁','常驻跃迁']},
 nap:{name:'绝区零',short:'绝区零',exe:'ZenlessZoneZero.exe',dx12:true,touch:true,uid:'',log:'调频',pools:['独家频段','音擎频段','常驻频段']},
 hyg:{name:'星布谷地',short:'星布谷地',exe:'PetitPlanet.exe',touch:true,uid:'',fps:true,log:'抽取',pools:['服饰','家具']}
};
const ids=Object.keys(games),recordGames=['hk4e','hkrpg','nap'];
const logGames=['hk4e','beyond','hkrpg','nap','hyg','bh3'];
const detected=[];
const folders={hk4e:'Genshin Impact Game',hkrpg:'Star Rail Game',nap:'ZenlessZoneZero Game',hyg:'PetitPlanet Game',bh3:'Honkai Impact 3'};
const versions=Object.fromEntries(ids.map(key=>[key,'']));
// Empty pools retain the [pending, ...hits] shape used by the standalone view.
const book=Object.fromEntries(logGames.map(key=>[key,
 Array.from({length:key==='beyond'?2:games[key].pools.length},()=>[0])
]));
const fallbackPool=Object.fromEntries(logGames.map(key=>[key,[0]]));
const roles=[];
function initial(){
 return {g:'hk4e',eventGame:'hk4e',pane:'home',tab:0,pic:0,newsOn:true,wall:false,
  fps:new Set(),mobile:new Set(),dx12:new Set(),touchEnabled:false,touch:new Set(),tool:false,available:new Set(),
  logged:false,linked:new Set(),chosen:new Set(),expired:false,masked:true,fail:false,signing:new Set(),signed:new Set(),issues:new Set(),
  record:'hk4e',pool:0,alt:false,history:false,raw:false,imported:new Set(),updated:new Set(),syncFail:false,
  running:new Set(),pending:new Set(),update:new Set(),setup:new Set(),launcher:false,lastGame:true}
}
