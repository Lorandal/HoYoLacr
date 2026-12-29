'use strict';
(() => {
  const fixed=.643, circle=.5522847498307936, extra=.15;
  const clamp=x=>Math.max(0,Math.min(1,x));
  const fmt=n=>Math.round(n*1e5)/1e5;
  const point=(c,t)=>{
    const u=1-t;
    return [3*u*u*t*c+3*u*t*t+t*t*t,3*u*t*t*(1-c)+t*t*t];
  };
  const velocity=(c,t)=>{
    const u=1-t;
    return [3*(u*u*c+2*u*t*(1-c)),3*(2*u*t*(1-c)+t*t*c)];
  };
  function shoulder(c,s){
    if(c===null){
      const angle=Math.PI/12*s,h=Math.tan(angle/2),x=Math.sin(angle);
      return [h-1.5*h*h/x,h,x,2*Math.sin(angle/2)**2];
    }
    const t=.12*s,[x,y]=point(c,t),[vx,vy]=velocity(c,t);
    const ax=6*((1-t)*(1-2*c)+t*(c-1)),ay=6*((1-t)*(1-c)+t*(2*c-1));
    const k=(vx*ay-vy*ax)/(vx*vx+vy*vy)**1.5;
    const b=x-vx*y/vy;
    return [b-1.5*k*Math.hypot(x-b,y)**3/y,b,x,y];
  }
  function body(c,s,t){
    const lo=.12*s,hi=1-.12*t,d=(hi-lo)/3;
    const [x,y]=point(c,lo),[vx,vy]=velocity(c,lo);
    const [z,w]=point(c,hi),[vz,vw]=velocity(c,hi);
    return [x+vx*d,y+vy*d,z-vz*d,w-vw*d,z,w];
  }
  const full=shoulder(fixed,1),round=shoulder(null,1),middle=body(fixed,1,1);
  const join=(c,s)=>s<=0?null:s===1&&c===fixed?full:s===1&&c===null?round:shoulder(c,s);
  function contour(w,h,radii,pill=false,shadow=false){
    if(!(w>0&&h>0&&Number.isFinite(w+h)))return null;
    const half=Math.min(w,h)/2;
    const extents=radii.map(r=>pill?half:Number.isFinite(r)?Math.max(0,Math.min(half,1.1*r)):0);
    const [a,b,c,d]=extents;
    const budget=(l,n)=>n===0?0:clamp((l-n)/(extra*n));
    const top=budget(w,a+b),right=budget(h,b+c),bottom=budget(w,c+d),left=budget(h,d+a);
    const blend=e=>clamp((e/half-.7853982)/(1-.7853982));
    const optical=extents.map(e=>fmt(e===half?half:e*(.883+.115*blend(e))));
    const reach=(r,s)=>fmt(r*(1+extra*s));
    let path='M'+reach(a,top)+' 0';
    function corner(x,y,r,u,v,s,t){
      if(!r)return;
      const put=(i,j)=>fmt(x+(u*i-v*j)*r)+' '+fmt(y+(v*i+u*j)*r);
      const cubic=(i,j,k,l,m,n)=>{path+='C'+put(i,j)+' '+put(k,l)+' '+put(m,n)};
      const ctrl=r===half?null:fixed+(circle-fixed)*blend(r);
      const first=join(ctrl,s),last=s===t?first:join(ctrl,t);
      if(first)cubic(first[0],0,first[1],0,first[2],first[3]);
      if(ctrl===null){
        path+='A'+fmt(r)+' '+fmt(r)+' 0 0 1 '+(last?put(1-last[3],1-last[2]):put(1,1));
      }else cubic(...(ctrl===fixed&&s===1&&t===1?middle:body(ctrl,s,t)));
      if(last)cubic(1,1-last[1],1,1-last[0],1,1+extra*t);
    }
    path+='H'+fmt(w-reach(b,top));
    corner(w-b,0,b,1,0,top,right);
    path+='V'+fmt(h-reach(c,right));
    corner(w,h-c,c,0,1,right,bottom);
    path+='H'+reach(d,bottom);
    corner(d,h,d,-1,0,bottom,left);
    path+='V'+reach(a,left);
    corner(0,a,a,0,-1,left,top);
    path+='Z';
    const border=optical.map(r=>r+'px').join(' ');
    const mask=shadow?'M-160 -160H'+fmt(w+160)+'V'+fmt(h+160)+'H-160Z'+enclosure(w,h,optical):'';
    return {path,border,clip:'path('+(shadow?'evenodd, ':'')+'"'+mask+path+'")'};
  }
  function enclosure(w,h,[a,b,c,d]){
    const arc=(r,x,y)=>r?'A'+r+' '+r+' 0 0 1 '+fmt(x)+' '+fmt(y):'';
    return 'M'+a+' 0H'+fmt(w-b)+arc(b,w,b)+'V'+fmt(h-c)+arc(c,w-c,h)+
      'H'+d+arc(d,0,h-d)+'V'+a+arc(a,a,0)+'Z';
  }

  if(typeof document==='undefined'){
    module.exports={contour,body,shoulder,point,velocity};
    return;
  }
  const shapes=[
    '#page','#toast','.glyph:not(.startOpts,.panelTop .glyph,.math)','.preview','.game-img','.pick .all','.railSelection','.railAccent','.tip',
    '.wallThumb','.wallSample','.wallChoice','.scanMount','.scanLink','.official','.glassBtn','.modes','.startGroup','.banner','.dotInk','.newsBody','.newsTab',
    '.primary','.secondary','.whiteBtn','.backGame','.drawer','.popover','.popover .row','.popover .idBlock',
    '.modal','.chooser','.first','.modalIcon','.file','.card','.switch','.box','.eventBanner','.dataHero','.heroActions button',
    '.uid','.pool','.segments','.segments button','.stats','.note','.logGroup','.column .bar','.portrait','.track','.track i',
    '.empty','.empty>span','.roleList','.checkSummary','.signOne','.timeline','.dates .today','.eventName img','.runBar',
    '.guide .start','.guide .open','.guide .tile figure','.guide nav','.guide nav a','.guide .table','.guide article code',
    '.qrcode','.mergeList','.ledgerStats','.overview','.costBlock','.poolSummary','.costItem','.costIcon','.upMark','.pullLine em'
  ].join(',');
  const shadows='#toast,.railSelection,.pick .game-img,.pick .all,.official,.glass,.glassBtn,.modes,.startGroup,.whiteBtn,.drawer,.popover,.modal,.chooser,.first,.pool,.segments button,.costIcon,.upMark,.guide .preview,.guide .tile figure';
  const rules=new WeakMap(),paths=new Map();
  function rule(el){
    if(rules.has(el))return rules.get(el);
    const css=getComputedStyle(el);
    const radii=[css.borderTopLeftRadius,css.borderTopRightRadius,css.borderBottomRightRadius,css.borderBottomLeftRadius].map(parseFloat);
    const pill=radii[0]===999,shadow=el.matches(shadows);
    const value={radii,pill,shadow,key:radii.join(',')+(shadow?'s:':':')};
    rules.set(el,value);
    return value;
  }
  const observer=new ResizeObserver(entries=>{
    const batch=[];
    for(const e of entries){
      const size=e.borderBoxSize[0],el=e.target;
      if(!size||!el.isConnected||!size.inlineSize||!size.blockSize)continue;
      const {inlineSize:w,blockSize:h}=size;
      const item=rule(el);
      if(!item.radii.some(Boolean))continue;
      const key=item.key+w+','+h;
      let shape=paths.get(key);
      if(!shape){
        shape=contour(w,h,item.radii,item.pill,item.shadow);
        if(paths.size>=320)paths.delete(paths.keys().next().value);
        paths.set(key,shape);
      }
      if(shape)batch.push([el,shape]);
    }
    for(const [el,shape] of batch){
      el.style.borderRadius=shape.border;
      el.style.clipPath=shape.clip;
    }
  });
  function observe(el){observer.observe(el,{box:'border-box'})}
  function attach(node){
    if(node.nodeType!==1||!node.isConnected)return;
    if(node.matches(shapes))observe(node);
    if(node.childElementCount)node.querySelectorAll(shapes).forEach(observe);
  }
  if(document.body.classList.contains('guide')){
    matchMedia('(max-width:700px)').addEventListener('change',()=>{
      for(const el of document.querySelectorAll('.start,.preview,.tile figure')){
        rules.delete(el);
        el.style.removeProperty('border-radius');
        observer.unobserve(el);
        observe(el);
      }
    });
  }
  attach(document.body);
  new MutationObserver(records=>{
    for(const record of records)for(const node of record.addedNodes)attach(node);
  }).observe(document.body,{childList:true,subtree:true});
})();
