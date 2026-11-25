/** Preserves a resizable recording workspace using pointer and keyboard accessible dividers. */
export class WorkspaceLayout {

  /** Loads saved dimensions and installs independent dividers for each viewing zone. */
  constructor() {
    try { this.values = JSON.parse(localStorage.getItem('mm-workspace-layout') || '{}'); } catch { this.values = {}; }
    this.items=[];
    const grid=document.querySelector('.player-grid'),aside=document.querySelector('.context-card');
    this.add(grid,'contextWidth','vertical',value=>grid.style.setProperty('--context-width',value+'px'),310,260,640,aside,true);
    this.add(document.getElementById('mediaGrid'),'videoHeight','horizontal',value=>document.getElementById('mediaGrid').style.height=value+'px',360,160,1000);
    for(const id of ['wave','spectrum','spectrogram'])this.add(document.getElementById(id),id+'Height','horizontal',value=>document.getElementById(id).style.height=value+'px',id==='spectrogram'?140:112,80,600);
    const events=document.querySelector('.event-scroll');
    this.add(events,'eventsHeight','horizontal',value=>{events.style.height=value+'px';events.style.maxHeight='none';},300,120,1000);
  }

  /** Installs a bounded divider, including keyboard movement and double-click reset. */
  add(target,key,orientation,apply,defaultValue,min,max,before,reverse=false) {
    const handle=document.createElement('div');handle.className='splitter '+orientation;
    handle.setAttribute('role','separator');handle.setAttribute('aria-orientation',orientation);handle.setAttribute('aria-label',orientation==='vertical'?'Ajustar largura do painel':'Ajustar altura da visualização');handle.tabIndex=0;
    handle.setAttribute('aria-valuemin',String(min));handle.setAttribute('aria-valuemax',String(max));
    if(before)before.before(handle);else target.after(handle);
    const item={key,apply,defaultValue,handle};this.items.push(item);
    const set=value=>{const next=Math.max(min,Math.min(max,value));this.values[key]=next;apply(next);handle.setAttribute('aria-valuenow',String(Math.round(next)));};
    set(this.values[key]||defaultValue);
    handle.addEventListener('pointerdown',event=>{
      const origin=orientation==='vertical'?event.clientX:event.clientY,start=this.values[key];handle.setPointerCapture(event.pointerId);event.preventDefault();
      const move=current=>set(start+((orientation==='vertical'?current.clientX:current.clientY)-origin)*(reverse?-1:1));
      const finish=()=>{handle.removeEventListener('pointermove',move);this.save();};
      handle.addEventListener('pointermove',move);handle.addEventListener('pointerup',finish,{once:true});handle.addEventListener('pointercancel',finish,{once:true});
    });
    handle.addEventListener('keydown',event=>{const direction=['ArrowRight','ArrowDown'].includes(event.key)?1:['ArrowLeft','ArrowUp'].includes(event.key)?-1:0;if(direction){event.preventDefault();set(this.values[key]+direction*10);this.save();}});
    handle.addEventListener('dblclick',()=>{set(defaultValue);this.save();});
  }

  /** Saves the current dimensions for the next visit in this browser. */
  save(){localStorage.setItem('mm-workspace-layout',JSON.stringify(this.values));}

  /** Restores every viewing zone to its default size without changing recording data. */
  reset(){for(const item of this.items){this.values[item.key]=item.defaultValue;item.apply(item.defaultValue);item.handle.setAttribute('aria-valuenow',String(item.defaultValue));}this.save();}
}
