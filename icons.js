'use strict';
const iconNames=Object.freeze({
  settings:'Settings',star:'Album',calendar:'Months',clock:'Recent',signMark:'Tasks',
  tune:'Tune',grid:'GridView',user:'Contacts',out:'Forward',info:'Info',folder:'Folder',
  reload:'Refresh',eye:'Show',hide:'Hide',right:'ChevronForward',left:'ChevronForward',
  up:'ChevronForward',down:'ChevronForward',arrow:'Back',menu:'More',check:'Ok',
  checkCircle:'Ok',import:'Import',list:'ListView',news:'Promotions',
  layers:'Backup',reset:'Reset',close:'Close',qr:'Scan',play:'Play'
});
const lineIcons=Object.freeze({
  gift:'M4 11v8a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-8M3 7h18a1 1 0 0 1 1 1v2a1 1 0 0 1-1 1H3a1 1 0 0 1-1-1V8a1 1 0 0 1 1-1ZM12 7v14M12 7C12 4 10 2 8 2a2.5 2.5 0 0 0 0 5Zm0 0c0-3 2-5 4-5a2.5 2.5 0 0 1 0 5Z',
  photo:'M6 3.5h12a3 3 0 0 1 3 3v11a3 3 0 0 1-3 3H6a3 3 0 0 1-3-3v-11a3 3 0 0 1 3-3Zm-2.8 13 4.5-4.4a2 2 0 0 1 2.8 0l3 3 2.2-2.2a2 2 0 0 1 2.8 0l2.4 2.4M15 8a1.2 1.2 0 1 0 2.4 0A1.2 1.2 0 0 0 15 8Z',
  warning:'M10.05 4.15c.88-1.65 3.02-1.65 3.9 0l7.52 13.26c.87 1.59-.07 3.32-1.96 3.32H4.49c-1.89 0-2.83-1.73-1.96-3.32Z M12 9v4.2m0 3.17v.13',
  garment:'m8 3-6 4 2 5 3-1v10h10V11l3 1 2-5-6-4c-.6 2.3-2 3.4-4 3.4S8.6 5.3 8 3Z',
  chair:'M5 11V7a3 3 0 0 1 3-3h8a3 3 0 0 1 3 3v4M6 19v2m12-2v2M3 17v-5a2 2 0 1 1 4 0v2h10v-2a2 2 0 1 1 4 0v5a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z',
  disc:'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0ZM15 12a3 3 0 1 1-6 0 3 3 0 0 1 6 0ZM5.5 12A6.5 6.5 0 0 1 12 5.5M18.5 12a6.5 6.5 0 0 1-6.5 6.5',
  sword:'m8 14 9-11 4-1-1 5-10 10M4 12l8 8m-4-4-5 5M2 19l3 3',
  mobile:'M8 2h8a2 2 0 0 1 2 2v16a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2ZM11 18h2M10 5h4',
  game:'M8 5h8c3 0 4.3 2.4 5 5.4l1 5.4c.7 3.8-2.6 5.1-4.8 2.8L15 16H9l-2.2 2.6C4.6 21 1.3 19.6 2 15.8l1-5.4C3.7 7.4 5 5 8 5Z M6.3 10.6h4m-2-2v4M15 11.5h.25M17.5 9.5h.25',
  min:'M4 12h16',
  speed:'M3.2 18A10 10 0 1 1 21 18Z M12 14l5-5 M6 13h.2M10 8l.1.3M18 14h.2 M12.8 14a.8.8 0 1 1-1.6 0 .8.8 0 1 1 1.6 0Z',
  phone:'M7 2h10a1.6 1.6 0 0 1 1.6 1.6v16.8A1.6 1.6 0 0 1 17 22H7a1.6 1.6 0 0 1-1.6-1.6V3.6A1.6 1.6 0 0 1 7 2ZM10 18.5h4',
  keyboard:'M3 5h18a1 1 0 0 1 1 1v12a1 1 0 0 1-1 1H3a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1ZM5.5 9h.1M10 9h.1M14 9h.1M18.5 9h.1M5.5 12h.1M10 12h.1M14 12h.1M18.5 12h.1M8.5 15.5h7',
  chart:'M4 4v16h17M9 15v-4m5 4V5m5 10V8'
});
const rotations={menu:90,arrow:180,left:180,up:-90,down:90};
const opticalScale={right:.8,left:.8,up:.8,down:.8,checkCircle:.52};
const symbols=document.createElementNS('http://www.w3.org/2000/svg','svg');
symbols.setAttribute('width','0');
symbols.setAttribute('height','0');
symbols.setAttribute('aria-hidden','true');
symbols.style.cssText='position:absolute;pointer-events:none';
symbols.innerHTML='<defs>'+Object.entries({...miuixPaths,...lineIcons}).map(([id,d])=>`<path id="lacr-${id}" d="${d}"/>`).join('')+'</defs>';
document.body.append(symbols);
function icon(k,s=20,w=1.85){
  const vector=iconNames[k];
  const style=vector?'fill="currentColor"':`fill="none" stroke="currentColor" stroke-width="${w}" stroke-linejoin="round" stroke-linecap="round"`;
  const turn=rotations[k]||0,scale=opticalScale[k]||1;
  const transform=turn||scale!==1?` transform="translate(12 12) rotate(${turn}) scale(${scale}) translate(-12 -12)"`:'';
  const ring=k==='checkCircle'?'<circle cx="12" cy="12" r="9.35" fill="none" stroke="currentColor" stroke-width="1.75"/>':'';
  return `<svg width="${s}" height="${s}" viewBox="0 0 24 24" ${style} focusable="false" aria-hidden="true">${ring}<use href="#lacr-${vector||k}"${transform}/></svg>`
}
