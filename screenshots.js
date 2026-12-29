'use strict';
(() => {
  const choices=['hk4e','hkrpg','nap','hyg','bh3'];
  const selected=new Set(), pad=n=>String(n).padStart(2,'0');
  const gameKey=()=>choices.includes(state.shotGame)?state.shotGame:choices.includes(state.g)?state.g:'hk4e';
  const active=()=>state.pane==='screenshots'&&game===gameKey();
  const onPage=()=>page.querySelector('.shotPage');
  const current=()=>album?.items[index];
  let game='',album=null,pending=null,deadline=0,index=-1,selecting=false,scroll=0;
  let rangeStart=-1,retrying=false;
  let scroller=null,list=null,observer=null,frame=0,days=[],rows=[],lookup=null,width=0;
  const art={
    folderAdd:'M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7Zm9 3.4v6.2M8.9 13.5h6.2',
    photo:'M6 3.5h12a3 3 0 0 1 3 3v11a3 3 0 0 1-3 3H6a3 3 0 0 1-3-3v-11a3 3 0 0 1 3-3Zm-2.8 13 4.5-4.4a2 2 0 0 1 2.8 0l3 3 2.2-2.2a2 2 0 0 1 2.8 0l2.4 2.4M15 8a1.2 1.2 0 1 0 2.4 0A1.2 1.2 0 0 0 15 8Z',
    select:'M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0Zm-13.2 0 2.9 2.9 5.6-5.7'
  };
  const mark=(k,n=19)=>art[k]?'<svg aria-hidden="true" width="'+n+'" height="'+n+'" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="'+art[k]+'"/></svg>':icon(k,n);
  const tool=(a,k,t,cls='',disabled=false)=>button(a,(k?mark(k):'')+'<span>'+t+'</span>','shotTool '+cls,
    'title="'+t+'" aria-label="'+t+'" '+(disabled?'disabled':''));
  const size=b=>b>=1048576?(b/1048576).toFixed(1)+' MB':Math.ceil(b/1024)+' KB';
  const date=d=>d.getFullYear()+' 年 '+(d.getMonth()+1)+' 月 '+d.getDate()+' 日';
  const time=d=>pad(d.getHours())+':'+pad(d.getMinutes());
  const source=(item,large=false)=>'/gallery/'+(large?'image':'thumb')+'/'+item.id;
  function clearSelection(){
    selected.clear();selecting=false;rangeStart=-1;retrying=false;
  }
  function close(){
    clearTimeout(deadline);
    resetList();game='';album=pending=null;index=-1;clearSelection();
  }
  function chooser(){
    return title('选择游戏')+group('',choices.map(g=>button('shotGame:'+g,
      gameImg(g)+'<span class="rText">'+games[g].name+'</span>'+(game===g?icon('check',19):''),
      'row gameChoice'+(game===g?' on':''),'aria-pressed="'+(game===g)+'"')).join(''));
  }
  function toolbar(){
    const total=album?.total||0, n=selected.size;
    const all=n>0&&n===album.items.length, available=album?.state==='ok'||album?.state==='empty';
    const tools=album?.state==='preview'?'':selecting?
      tool('shotRefresh','reload','刷新','shotIcon')+
      tool('shotAll','',all?'取消全选':album.truncated?'全选已显示的截图':'全选')+
      tool('shotExport','out',retrying?'重试导出':'导出副本','shotAccent',!n)+
      tool('shotSelect','','取消'):
      tool('shotFolder','folder','打开文件夹','',!available)+
      (total?tool('shotChoose','folderAdd','更改截图文件夹','shotIcon'):'')+
      (album?.custom?tool('shotReset','reset','恢复自动识别','shotIcon'):'')+
      tool('shotRefresh','reload','刷新',pending?.action==='scan'?'spin':'')+
      tool('shotSelect','select','选择','shotAccent',!total);
    const count=selecting?(retrying?'待重试 ':'已选 ')+n+' 张':(album?.custom?'手动关联　':'')+(album?.truncated?'仅显示最新 30,000 张':available?'共 '+total.toLocaleString('zh-CN')+' 张':'');
    return '<div class="shotTitle">'+gameHeading('游戏截图',games[game].name,'shotChooser')+
      '<span role="status">'+count+'</span></div><div class="shotTools">'+tools+'</div>';
  }
  function empty(){
    const locate=album?.state==='uninstalled'&&!album.custom&&!(window.lacrGames?.hasChina?.(game)??state.available.has(game));
    const other=locate&&window.lacrGames?.isChina?.(game)===false;
    const [label,note]=({
      preview:['请在桌面版查看截图','预览版不读取本机图片。'],
      empty:['还没有游戏截图','在游戏内保存截图后，点击「刷新」。'],
      missing:album?.custom?['原截图文件夹不存在','请选择其他文件夹，或恢复自动识别。']:
        ['未找到截图文件夹','在游戏内保存截图后，点击「刷新」。'],
      uninstalled:locate?[other?'未找到《'+games[game].name+'》国服':'未找到'+games[game].name+'正式服','也可直接选择截图文件夹。']:
        ['无法确认游戏位置',state.update.has(game)?'请在米哈游启动器中更新游戏，或直接选择截图文件夹。':'请选择截图文件夹，或在「启动设置」中更改游戏位置。'],
      denied:['无法读取截图文件夹','请检查文件夹的读取权限，再点击「刷新」。'],
      error:['截图加载失败','点击「刷新」重试。']
    })[album?.state]||['正在读取截图',''];
    return '<div class="shotEmpty" role="status"><div class="shotArt">'+mark('photo',46)+'</div><h2>'+label+'</h2><p>'+note+'</p>'+
      (album&&album.state!=='preview'?'<div class="shotTools">'+
        (locate?tool('locateGame:'+game,'folder',other?'定位国服游戏':'定位游戏','shotAccent',window.lacrGames?.playDisabled(game)||state.running?.has(game)):'')+
        tool('shotChoose','folderAdd',album.custom?'更改截图文件夹':'选择截图文件夹',locate?'':'shotAccent')+'</div>':'')+'</div>';
  }
  function grid(){
    return album?.items.length?'<div class="shotList"></div>':empty();
  }
  function thumbnail(item,i){
    const name=esc(item.name),clock=time(new Date(item.time)),pressed=selected.has(item.id);
    const busy=pending?' disabled data-shot-busy="1"':'';
    return '<div class="shotCell">'+button('shotOpen:'+i,
      '<img src="'+source(item)+'" alt="" decoding="async" draggable="false">'+
      '<span class="shotBroken">'+mark('photo',24)+'预览不可用</span><time>'+clock+'</time>',
      'shotThumb','aria-label="'+(selecting?'选择 ':'查看 ')+name+'" title="'+name+' · '+clock+' · '+size(item.bytes)+'"'+
      (selecting?' aria-pressed="'+pressed+'"':'')+busy)+
      button('shotPick:'+i,'<i>'+icon('check',16,2.5)+'</i>','shotPick',
        'aria-label="选择 '+name+'" aria-pressed="'+pressed+'" title="选择截图 · 按住 Shift 连选"'+busy)+
      button('shotView:'+i,'预览','shotView','aria-label="预览 '+name+'"'+busy)+'</div>';
  }
  // The scan is newest first. Group once, without allocating an image or DOM node per file.
  function groupDays(items){
    const days=[];
    let key=-1,day;
    items.forEach((item,i)=>{
      const d=new Date(item.time),value=d.getFullYear()*10000+d.getMonth()*100+d.getDate();
      if(value!==key){
        key=value;day={start:i,end:i,label:date(d)};days.push(day);
      }
      day.end++;
    });
    return days;
  }
  function detachList(){
    observer?.disconnect();observer=null;
    cancelAnimationFrame(frame);frame=0;
    if(scroller)scroller.onscroll=null;
    scroller=list=null;
  }
  function resetList(){
    detachList();rows=[];lookup=null;days=[];scroll=width=0;
  }
  function rowAt(y){
    let lo=0,hi=rows.length;
    while(lo<hi){
      const mid=(lo+hi)>>>1;
      if(rows[mid].bottom<=y)lo=mid+1;else hi=mid;
    }
    return Math.min(lo,rows.length-1);
  }
  function rowHTML(r){
    const row=rows[r];
    let content='';
    for(let i=row.start;i<row.end;i++)content+=thumbnail(album.items[i],i);
    return '<section class="shotDay" data-row="'+r+'" style="top:'+row.top+'px">'+
      (row.title?'<h2>'+row.title+'</h2>':'')+'<div class="shotGrid">'+content+'</div></section>';
  }
  function paint(){
    cancelAnimationFrame(frame);frame=0;
    if(!list?.isConnected||!rows.length)return;
    const h=scroller.clientHeight,buffer=Math.min(420,h*.55);
    const first=rowAt(scroller.scrollTop-buffer),last=rowAt(scroller.scrollTop+h+buffer);
    // Keep overlapping rows alive while scrolling so loaded thumbnails never flash.
    while(list.firstChild&&+list.firstChild.dataset.row<first)list.firstChild.remove();
    while(list.lastChild&&+list.lastChild.dataset.row>last)list.lastChild.remove();
    const start=list.firstChild?+list.firstChild.dataset.row:first;
    const end=list.lastChild?+list.lastChild.dataset.row:first-1;
    let before='',after='';
    for(let r=first;r<start;r++)before+=rowHTML(r);
    for(let r=end+1;r<=last;r++)after+=rowHTML(r);
    if(before)list.insertAdjacentHTML('afterbegin',before);
    if(after)list.insertAdjacentHTML('beforeend',after);
  }
  function layout(){
    if(!list?.isConnected||!list.clientWidth)return;
    const w=list.clientWidth;
    if(w!==width){
      const anchor=rows[rowAt(scroll)],fraction=anchor?(scroll-anchor.top)/(anchor.bottom-anchor.top):0;
      const focused=list.contains(document.activeElement)?document.activeElement.dataset.do:'';
      width=w;
      const gap=Math.round(Math.max(10,Math.min(20,w*.011)));
      const min=Math.max(210,Math.min(336,w*.203));
      const cols=Math.max(1,Math.floor((w+gap)/(min+gap)));
      const height=(w-gap*(cols-1))/cols*9/16;
      const heading=Math.round(Math.max(35,Math.min(44,w*.028)));
      const regroup=Number(list.style.getPropertyValue('--shot-cols'))!==cols;
      list.style.setProperty('--shot-cols',cols);
      list.style.setProperty('--shot-gap',gap+'px');
      list.style.setProperty('--shot-height',height+'px');
      list.style.setProperty('--shot-heading',heading+'px');
      rows=[];lookup=new Uint32Array(album.items.length);
      let y=0;
      for(const day of days){
        if(y)y+=gap;
        for(let i=day.start;i<day.end;i+=cols){
          const title=i===day.start?day.label:'',end=Math.min(day.end,i+cols);
          const bottom=y+height+(title?heading:0);
          lookup.fill(rows.length,i,end);
          rows.push({start:i,end,title,top:y,bottom});
          y=bottom+gap;
        }
      }
      list.style.height=(y-gap)+'px';
      if(regroup)list.replaceChildren();
      else for(const section of list.children)section.style.top=rows[Number(section.dataset.row)].top+'px';
      if(anchor){
        const next=rows[lookup[anchor.start]];
        scroll=next.top+fraction*(next.bottom-next.top);
      }
      scroller.scrollTop=scroll;
      scroll=scroller.scrollTop;
      paint();
      if(regroup&&focused)list.querySelector('[data-do="'+CSS.escape(focused)+'"]')?.focus({preventScroll:true});
      return;
    }
    paint();
  }
  function locate(i,focus=false){
    if(!list?.isConnected||!lookup||!album?.items[i])return;
    const row=rows[lookup[i]];
    if(row.top<scroller.scrollTop)scroller.scrollTop=row.top;
    else if(row.bottom>scroller.scrollTop+scroller.clientHeight)
      scroller.scrollTop=Math.ceil(row.bottom-scroller.clientHeight);
    scroll=scroller.scrollTop;paint();
    if(focus)list.querySelector('[data-do="shotOpen:'+i+'"]')?.focus({preventScroll:true});
  }
  function view(){
    if(game!==gameKey()){close();game=gameKey()}
    if(!album&&typeof gallerySend!=='function')album={state:'preview',items:[]};
    return '<div class="shotPage'+(selecting?' selecting':'')+'"><div class="pageHead">'+toolbar()+'</div>'+
      '<div class="shotScroll" tabindex="0" aria-label="按日期浏览截图">'+grid()+'</div></div>';
  }
  function photoInfo(item){
    const stamp=new Date(item.time);
    return date(stamp)+'　'+time(stamp)+'　·　'+size(item.bytes)+'<span class="shotResolution"></span>';
  }
  function photoBody(item){
    return '<img src="'+source(item,true)+'" alt="'+esc(item.name)+'" draggable="false">'+
      '<span class="shotLoading" role="status">正在读取原图…</span>'+
      '<span class="shotBroken">无法打开原图，请返回截图列表，点击「刷新」。</span>';
  }
  function preview(){
    const item=current();
    if(!item)return '';
    const pos=index+1;
    return '<div class="shotViewer"><header><div aria-live="polite" aria-atomic="true"><strong title="'+esc(item.name)+'">'+esc(item.name)+'</strong>'+
      '<span>'+pos+' / '+album.total+'</span></div>'+glyph('shotClose','close','关闭预览 · Esc','',23)+'</header>'+
      '<div class="shotCanvas"><div class="shotStage" tabindex="-1">'+
      button('shotZoom',photoBody(item),'shotImage','aria-busy="true" aria-pressed="false"')+
      '</div>'+button('shotPrev',icon('left',26),'shotStep','aria-label="上一张" '+(pos<=1?'disabled':''))+
      button('shotNext',icon('right',26),'shotStep','aria-label="下一张" '+(pos>=album.total?'disabled':''))+
      '</div><footer><span>'+photoInfo(item)+'</span>'+
      '<div class="shotTools">'+button('shotToggle',mark('select')+'<span>'+(selected.has(item.id)?'取消选中':'选中此图')+'</span>',
        'shotTool shotToggle','aria-pressed="'+selected.has(item.id)+'"')+
      tool('shotReveal','folder','定位文件')+tool('shotExport','out',selecting?'导出此图':'导出副本')+'</div></footer></div>';
  }
  function panelFor(type){
    if(type==='shotChooser')return chooser();
    if(type==='shotPreview')return preview();
    return null;
  }
  function controls(){
    if(!active())return;
    for(const el of document.querySelectorAll('#page .shotPage,#layer .shotViewer')){
      el.setAttribute('aria-busy',String(!!pending));
      for(const btn of el.querySelectorAll('button')){
        if(btn.dataset.do==='shotExport'){
          const label=pending?.action==='export'?'正在导出…':
            el.classList.contains('shotViewer')?(selecting?'导出此图':'导出副本'):retrying?'重试导出':'导出副本';
          btn.querySelector('span').textContent=btn.title=btn.ariaLabel=label;
        }
        if(pending&&!btn.disabled&&(pending.action==='export'||!['shotClose','shotChooser'].includes(btn.dataset.do))){
          btn.disabled=true;btn.dataset.shotBusy='1';
        }else if(!pending&&btn.dataset.shotBusy){btn.disabled=false;delete btn.dataset.shotBusy}
      }
    }
  }
  function update(){
    if(!active()||!onPage())return;
    const next=onPage().querySelector('.shotList');
    if(next!==list){
      detachList();
      if(next){
        list=next;scroller=list.parentElement;width=0;
        layout();
        scroller.onscroll=()=>{
          scroll=scroller.scrollTop;
          if(!frame)frame=requestAnimationFrame(paint);
        };
        observer=new ResizeObserver(layout);
        observer.observe(scroller);
      }
    }
    if(!album&&!pending)request('scan');
    controls();
  }
  function draw(){
    if(!active())return;
    const focus=page.contains(document.activeElement)?document.activeElement.dataset.do:'';
    page.innerHTML=view();update();
    if(focus)page.querySelector('[data-do="'+CSS.escape(focus)+'"]')?.focus({preventScroll:true});
  }
  function request(action,options={}){
    if(!active()||pending)return;
    const op=pending={action,ids:options.ids||[],single:panel==='shotPreview'};
    controls();
    function fail(){
      if(pending!==op)return;
      pending=null;clearTimeout(deadline);
      if(!album||action==='scan'){resetList();clearSelection();album={state:'error',items:[],custom:album?.custom===true}}
      controls();
      draw();notify('操作失败，请刷新后重试');
    }
    if(action!=='export'&&action!=='choose')deadline=setTimeout(fail,action==='scan'?30000:120000);
    try{if(gallerySend(action,game,options)===false)fail()}catch{fail()}
  }
  function located(key){
    if(key===game&&active()&&album?.state==='uninstalled'&&!album.custom)request('scan');
  }
  function exportBusy(){
    notify('正在导出截图，请稍后再关闭启动器');
    return true;
  }
  function exportResult(op,m){
    if(m.state==='ok'&&m.count===op.ids.length){
      if(!op.single){clearSelection();repaintSelection()}
      notify('已导出 '+m.count+' 张截图副本');return;
    }
    if(!op.single&&m.state==='error'&&Array.isArray(m.retry)&&m.retry.length>0&&
      m.retry.length+m.count===op.ids.length&&m.retry.every((i,n)=>Number.isInteger(i)&&i>=0&&
        i<op.ids.length&&(n===0||i>m.retry[n-1]))){
      clearSelection();
      for(const i of m.retry)selected.add(op.ids[i]);
      selecting=retrying=true;
      repaintSelection();
      notify('已导出 '+m.count+' 张，'+selected.size+' 张失败，请点击「重试导出」');
      return;
    }
    notify('导出失败，请检查原图和目标文件夹');
  }
  function applyScan(m){
    const valid=m.state==='ok'&&Array.isArray(m.items)&&m.items.length>0&&m.items.length<=30000&&
      m.total===m.items.length&&
      m.items.every(x=>/^[a-f0-9]{32}$/.test(x?.id)&&typeof x.name==='string'&&Number.isFinite(x.time)&&Number.isFinite(x.bytes));
    const retained=[],oldCount=selected.size,anchor=album?.items[rangeStart]?.id;
    const top=rows[rowAt(scroll)],visible=album?.items[top?.start]?.id,offset=top?scroll-top.top:0;
    let nextAnchor=-1,nextTop=-1;
    if(valid&&album?.state==='ok'&&album.custom===m.custom){
      m.items.forEach((item,i)=>{
        if(!item.previous)return;
        if(selected.has(item.previous))retained.push(item.id);
        if(item.previous===anchor)nextAnchor=i;
        if(item.previous===visible)nextTop=i;
      });
    }
    if(retained.length){
      selected.clear();
      for(const id of retained)selected.add(id);
      rangeStart=nextAnchor;
    }else clearSelection();
    album=valid?m:{state:m.state==='ok'?'error':m.state,items:[],custom:m.custom===true};
    index=-1;resetList();
    if(valid)days=groupDays(album.items);
    if(panel==='shotPreview')hide();
    draw();
    if(nextTop>=0&&scroller&&lookup){
      scroller.scrollTop=rows[lookup[nextTop]].top+offset;
      scroll=scroller.scrollTop;paint();
    }
    if(valid&&oldCount>selected.size)notify('有 '+(oldCount-selected.size)+' 张截图已更改或移出列表，已取消选中');
  }
  function receive(m){
    if(!active()||!pending||m?.game!==game)return;
    const op=pending;
    if(m.type==='galleryAction'&&m.action===op.action&&op.action!=='scan'){
      if(op.action==='export'&&m.state==='busy')return exportBusy();
      clearTimeout(deadline);pending=null;controls();
      if(m.state==='cancel')return;
      if(op.action==='export'){exportResult(op,m);return}
      if(m.state!=='ok')notify('操作失败，请检查截图和文件夹后重试');
      if(['choose','reset'].includes(op.action)&&m.state==='ok'){
        index=-1;clearSelection();resetList();album=null;draw();
      }
      return;
    }
    if(m.type!=='gallery'||op.action!=='scan')return;
    clearTimeout(deadline);pending=null;
    applyScan(m);
  }
  function openImage(i){
    if(!album?.items[i])return;
    index=i;locate(i);show('shotPreview');
    const modal=layer.querySelector('.shotViewer');
    modal.parentElement.setAttribute('aria-label','预览截图');
    showThumbnail(modal.querySelector('.shotImage'));
  }
  // The host serves no-store images. Reuse the visible tile (up to 640 px)
  // instead of requesting another thumbnail or showing the preceding photo.
  function showThumbnail(button){
    if(!button||button.ariaBusy!=='true'||button.querySelector('canvas'))return;
    const tile=list?.querySelector('[data-do="shotOpen:'+index+'"] img');
    if(!tile?.complete||!tile.naturalWidth||!tile.naturalHeight)return;
    const canvas=document.createElement('canvas');
    canvas.width=tile.naturalWidth;canvas.height=tile.naturalHeight;
    canvas.setAttribute('aria-hidden','true');
    const ctx=canvas.getContext('2d');
    if(!ctx)return;
    ctx.drawImage(tile,0,0);
    button.prepend(canvas);
  }
  function syncToggle(){
    const toggle=layer.querySelector('.shotToggle'),pressed=selected.has(current().id);
    toggle.ariaPressed=String(pressed);
    toggle.querySelector('span').textContent=pressed?'取消选中':'选中此图';
  }
  function move(delta){
    if(panel!=='shotPreview'||!current()||pending)return;
    const item=album.items[index+delta];
    if(!item)return;
    index+=delta;locate(index);
    const viewer=layer.querySelector('.shotViewer'),image=viewer.querySelector('.shotImage');
    const name=viewer.querySelector('header strong');
    name.textContent=name.title=item.name;
    name.nextElementSibling.textContent=(index+1)+' / '+album.total;
    viewer.querySelector('footer>span').innerHTML=photoInfo(item);
    syncToggle();
    const prev=viewer.querySelector('[data-do=shotPrev]'),next=viewer.querySelector('[data-do=shotNext]');
    const focused=document.activeElement;
    prev.disabled=index===0;next.disabled=index===album.items.length-1;
    // Holding Enter at an end must not start running in the opposite direction.
    if((focused===prev&&prev.disabled)||(focused===next&&next.disabled))
      image.parentElement.focus({preventScroll:true});
    image.parentElement.classList.remove('zoomed');
    image.classList.remove('failed');image.removeAttribute('title');
    image.ariaPressed='false';image.ariaBusy='true';
    image.innerHTML=photoBody(item);
    showThumbnail(image);
    const moving=image.getAnimations?.().find(a=>a.id==='shotStep');
    if(typeof motion==='undefined'||motion.keyboard||motion.reduce.matches){moving?.cancel();return}
    if(!moving){
      const slide=motion.move(image,[{transform:'translateX('+(delta*12)+'px)',opacity:.83},{transform:'none',opacity:1}],155);
      if(slide)slide.id='shotStep';
    }
  }
  function repaintSelection(){
    const focused=document.activeElement?.dataset.do;
    const root=onPage();
    root.classList.toggle('selecting',selecting);
    root.querySelector('.pageHead').innerHTML=toolbar();
    root.querySelectorAll('.shotThumb').forEach(b=>{
      const i=Number(b.dataset.do.split(':')[1]);
      b.ariaLabel=(selecting?'选择 ':'查看 ')+album.items[i].name;
      const pressed=String(selected.has(album.items[i].id));
      b.nextElementSibling.ariaPressed=pressed;
      if(selecting)b.ariaPressed=pressed;else b.removeAttribute('aria-pressed');
    });
    if(panel==='shotPreview'){
      syncToggle();controls();return;
    }
    if(focused)root.querySelector('[data-do="'+CSS.escape(focused)+'"]')?.focus({preventScroll:true});
  }
  function pick(i,extend=false){
    if(!Number.isInteger(i)||!album?.items[i])return;
    selecting=true;retrying=false;
    if(extend&&rangeStart>=0){
      const end=Math.max(i,rangeStart);
      for(let n=Math.min(i,rangeStart);n<=end;n++)selected.add(album.items[n].id);
    }else{
      flip(selected,album.items[i].id);rangeStart=i;
    }
    repaintSelection();
  }
  function zoom(){
    const el=layer.querySelector('.shotImage'),stage=el.parentElement;
    if(el.ariaBusy==='true'||!el.querySelector('img').naturalWidth)return;
    const zoomed=stage.classList.toggle('zoomed');
    el.ariaPressed=String(zoomed);el.title=zoomed?'适应窗口':'查看原始大小';
    stage.scrollLeft=(stage.scrollWidth-stage.clientWidth)/2;
    stage.scrollTop=(stage.scrollHeight-stage.clientHeight)/2;
  }
  function action(a,v,trusted){
    if(a==='closeApp'&&pending?.action==='export')return exportBusy();
    if(!a.startsWith('shot'))return false;
    if(!active()||(!trusted&&!window.lacrDesktop?.inspect))return true;
    if(pending?.action==='export'){
      if(a==='shotClose'||a==='shotSelect')notify('正在导出截图');
      return true;
    }
    if(a==='shotChooser'&&!panel){show('shotChooser');return true}
    if(a==='shotGame'&&panel==='shotChooser'&&choices.includes(v)){
      changePage('screenshots',v);return true;
    }
    if(a==='shotClose'&&panel==='shotPreview'){
      hide();locate(index,true);return true;
    }
    if(pending)return true;
    if(panel&&panel!=='shotPreview')return true;
    const fromImage=panel==='shotPreview';
    if(fromImage&&a==='shotPrev')move(-1);
    if(fromImage&&a==='shotNext')move(1);
    if(fromImage&&a==='shotZoom')zoom();
    if(fromImage&&a==='shotToggle')pick(index);
    if(fromImage&&a==='shotReveal'&&current())request('reveal',{id:current().id});
    if(a==='shotExport'){
      const items=fromImage?[current()].filter(Boolean):album?.items.filter(x=>selected.has(x.id));
      if(!items?.length)return true;
      request('export',{ids:items.map(x=>x.id)});
      return true;
    }
    if(fromImage)return true;
    const i=Number(v);
    if(a==='shotRefresh')request('scan');
    if(a==='shotChoose'&&album&&!selecting)request('choose');
    if(a==='shotReset'&&album?.custom&&!selecting)request('reset');
    if(a==='shotFolder'&&['empty','ok'].includes(album?.state))request('folder');
    if(!album?.items.length)return true;
    if(a==='shotSelect'){if(selecting)clearSelection();else selecting=true;repaintSelection()}
    if(a==='shotAll'&&selecting){
      rangeStart=-1;retrying=false;
      if(selected.size===album.items.length)selected.clear();
      else album.items.forEach(x=>selected.add(x.id));
      repaintSelection();
    }
    if(a==='shotPick'||a==='shotRange'||(a==='shotOpen'&&selecting))pick(i,a==='shotRange');
    else if((a==='shotOpen'||a==='shotView')&&Number.isInteger(i))openImage(i);
    return true;
  }
  document.addEventListener('click',e=>{
    if(!active()||panel||pending||(!e.shiftKey&&!e.ctrlKey))return;
    const button=e.target.closest?.('.shotThumb,.shotPick');
    if(!button||!list?.contains(button)||button.disabled)return;
    e.preventDefault();e.stopImmediatePropagation();
    action(e.shiftKey?'shotRange':'shotPick',button.dataset.do.split(':')[1],e.isTrusted);
  },true);
  document.addEventListener('keydown',e=>{
    if(!active()||e.altKey||e.ctrlKey||e.metaKey)return;
    const a=panel==='shotPreview'?({ArrowLeft:'shotPrev',ArrowRight:'shotNext',Escape:'shotClose'})[e.key]:
      e.key==='Escape'&&!panel&&selecting?'shotSelect':'';
    if(a){e.preventDefault();e.stopImmediatePropagation();action(a,'',e.isTrusted);return}
    if(panel||pending||!e.target.matches?.('.shotThumb,.shotPick,.shotView'))return;
    const i=Number(e.target.dataset.do.split(':')[1]),r=lookup[i],col=i-rows[r].start;
    if(e.key==='Enter'&&selecting&&e.target.matches('.shotThumb')){
      e.preventDefault();e.stopImmediatePropagation();action('shotView',String(i),e.isTrusted);return;
    }
    const adjacent=n=>rows[n]?Math.min(rows[n].end-1,rows[n].start+col):i;
    const next=({ArrowLeft:i-1,ArrowRight:i+1,ArrowUp:adjacent(r-1),ArrowDown:adjacent(r+1),Home:0,End:album.items.length-1})[e.key];
    if(Number.isInteger(next)){e.preventDefault();e.stopImmediatePropagation();locate(next,true)}
  },true);
  function imageStatus(e){
    const img=e.target;
    if(!active()||!(img instanceof HTMLImageElement)||!img.matches('.shotThumb img,.shotImage img'))return;
    const button=img.parentElement;
    button.classList.toggle('failed',!img.naturalWidth);
    if(button.classList.contains('shotThumb')){
      if(panel==='shotPreview'&&button.dataset.do==='shotOpen:'+index)showThumbnail(layer.querySelector('.shotImage'));
      return;
    }
    if(panel!=='shotPreview'||!layer.contains(img))return;
    button.ariaBusy='false';
    button.querySelector('canvas')?.remove();
    if(!img.naturalWidth)return;
    button.title='查看原始大小';
    const detail=layer.querySelector('.shotResolution');
    if(detail)detail.textContent='　·　'+img.naturalWidth+' × '+img.naturalHeight;
  }
  document.addEventListener('load',imageStatus,true);
  document.addEventListener('error',imageStatus,true);
  window.lacrShots={view,update,action,panelFor,receive,close,located,get exporting(){return pending?.action==='export'}};
})();
