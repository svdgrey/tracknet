import { Component, DestroyRef, ElementRef, effect, inject, input, signal, viewChild } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { timeout } from 'rxjs';
import * as L from 'leaflet/dist/leaflet-src.esm.js';

interface Source {id:string;name:string;url:string;attribution:string;attributionUrl?:string;minZoom:number;maxZoom:number;maxNativeZoom?:number|null;main:boolean;opacity:number}
interface Config {defaultSource:string|null;sources?:Source[];tileUrl?:string;attribution?:string;attributionUrl?:string}
interface Selection {base:string|null;overlays:string[];opacity:Record<string,number>}
const key='tracknet.map.sources.v1',widthKey='tracknet.map.sources.width';
@Component({selector:'app-tile-sources',templateUrl:'./tile-sources.html',styleUrl:'./tile-sources.scss'})
export class TileSources {
  readonly map=input<L.Map|null>(null);
  readonly sources=signal<Source[]>([]);
  readonly state=signal<Selection>({base:null,overlays:[],opacity:{}});
  readonly open=signal(false);
  readonly loading=signal(false);
  readonly error=signal('');
  readonly failures=signal<string[]>([]);
  readonly width=signal(this.savedWidth());
  private readonly http=inject(HttpClient);
  private readonly destroy=inject(DestroyRef);
  private readonly trigger=viewChild<ElementRef<HTMLButtonElement>>('trigger');
  private layers=new Map<string,L.TileLayer>();
  private activeMap?:L.Map;
  private ready=false;
  private drag?:{id:number;x:number;width:number};
  constructor(){
    this.reload();
    effect(()=>{const map=this.map(),sources=this.sources(),state=this.state();if(map && this.ready)this.paint(map,sources,state);});
    this.destroy.onDestroy(()=>this.clear());
  }
  reload():void {
    if(this.loading())return;
    this.loading.set(true);this.error.set('');
    this.http.get<Config>('/api/monitoring/config').pipe(timeout(10000),takeUntilDestroyed(this.destroy)).subscribe({
      next:config=>{
        // Compatibility with the previous single-source response during rolling updates.
        const sources=config.sources??(config.tileUrl?[{id:'osm',name:'OpenStreetMap',url:config.tileUrl,attribution:config.attribution??'',attributionUrl:config.attributionUrl,minZoom:0,maxZoom:19,main:true,opacity:1}]:[]);
        const fallback=sources.find(s=>s.main && s.id===config.defaultSource)?.id??sources.find(s=>s.main)?.id??null;
        let state:Selection={base:fallback,overlays:[],opacity:{}};
        try {
          const saved=JSON.parse(localStorage.getItem(key)??'null');
          if(saved && (saved.base===null || typeof saved.base==='string') && Array.isArray(saved.overlays)){
            state.base=saved.base===null?null:sources.some(s=>s.main && s.id===saved.base)?saved.base:fallback;
            state.overlays=sources.filter(s=>!s.main && saved.overlays.includes(s.id)).map(s=>s.id);
            for(const source of sources){const value=saved.opacity?.[source.id];if(typeof value==='number' && Number.isFinite(value) && value>=0 && value<=1)state.opacity[source.id]=value;}
          }
        }catch{}
        this.ready=true;this.sources.set(sources);this.state.set(state);this.loading.set(false);
      },error:()=>{this.loading.set(false);this.error.set('Не вдалося завантажити джерела карти.');}
    });
  }
  enabled(source:Source):boolean{return !source.main?this.state().overlays.includes(source.id):this.state().base===source.id;}
  opacity(source:Source):number{return this.state().opacity[source.id]??source.opacity??(!source.main ? .5 : 1);}
  toggle(source:Source,on:boolean):void{
    this.state.update(s=>!source.main?{...s,overlays:on?[...new Set([...s.overlays,source.id])]:s.overlays.filter(id=>id!==source.id)}:{...s,base:on?source.id:null});this.save();
  }
  setOpacity(source:Source,value:string):void{this.state.update(s=>({...s,opacity:{...s.opacity,[source.id]:Math.max(0,Math.min(1,Number(value)/100))}}));this.save();}
  private save():void{try{localStorage.setItem(key,JSON.stringify(this.state()));}catch{}}
  close():void{this.open.set(false);this.trigger()?.nativeElement.focus();}
  private clear():void{for(const layer of this.layers.values()){layer.off();layer.remove();}this.layers.clear();}
  private paint(map:L.Map,sources:Source[],state:Selection):void {
    if(this.activeMap!==map){this.clear();this.activeMap=map;}
    const active=sources.filter(s=>!s.main?state.overlays.includes(s.id):state.base===s.id);
    for(const [id,layer] of this.layers)if(!active.some(s=>s.id===id)){layer.off();layer.remove();this.layers.delete(id);this.failures.update(ids=>ids.filter(x=>x!==id));}
    const base=active.find(s=>s.main);
    map.setMinZoom(base?.minZoom??0);map.setMaxZoom(base?.maxZoom??24);
    for(const [index,source] of sources.entries()){
      if(!active.includes(source))continue;
      let layer=this.layers.get(source.id);
      if(!layer){
        const link=document.createElement('a');link.textContent=source.attribution??'';
        if(source.attributionUrl && /^https?:\/\//.test(source.attributionUrl)){link.href=source.attributionUrl;link.target='_blank';link.rel='noopener';}
        layer=L.tileLayer(source.url,{attribution:link.outerHTML,minZoom:source.minZoom??0,maxZoom:source.maxZoom??19,maxNativeZoom:source.maxNativeZoom??undefined,zIndex:!source.main?210+index:200,opacity:this.opacity(source)});
        layer.on('tileerror',()=>this.failures.update(ids=>ids.includes(source.id)?ids:[...ids,source.id]));
        this.layers.set(source.id,layer);layer.addTo(map);
      } else layer.setOpacity(this.opacity(source));
    }
  }
  private savedWidth():number{try{const n=Number(localStorage.getItem(widthKey));return n>=240 && n<=900?n:340;}catch{return 340;}}
  private setWidth(n:number):void{const value=Math.max(220,Math.min(Math.max(220,window.innerWidth-80),n));this.width.set(value);try{localStorage.setItem(widthKey,String(value));}catch{}}
  start(event:PointerEvent):void{if(event.button!==0)return;event.preventDefault();const el=event.currentTarget as HTMLElement;el.setPointerCapture(event.pointerId);this.drag={id:event.pointerId,x:event.clientX,width:el.parentElement!.getBoundingClientRect().width};}
  move(event:PointerEvent):void{if(this.drag?.id===event.pointerId)this.setWidth(this.drag.width+this.drag.x-event.clientX);}
  end():void{this.drag=undefined;}
  keyResize(event:KeyboardEvent):void{if(event.key==='ArrowLeft'||event.key==='ArrowRight'){event.preventDefault();this.setWidth(this.width()+(event.key==='ArrowLeft'?20:-20));}}
}
