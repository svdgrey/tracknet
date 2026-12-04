import * as L from 'leaflet/dist/leaflet-src.esm.js';
import { HttpClient } from '@angular/common/http';
import { Subscription, switchMap, timeout } from 'rxjs';

interface Address { name:string; lat:number; lng:number; geometry?:GeoJSON.Polygon|null }

// Legacy source: map/monitoring/layers/search-address-control.ts and monitoring.component.ts.
export class AddressSearchControl extends L.Control {
  private currentMap?:L.Map;
  private root?:HTMLElement;
  private expanded?:HTMLElement;
  private collapsed?:HTMLElement;
  private list?:HTMLElement;
  private input?:HTMLInputElement;
  private timer?:ReturnType<typeof setTimeout>;
  private request?:Subscription;
  private polygon?:L.GeoJSON;
  private open=false;
  private generation=0;
  private resize?:ResizeObserver;
  constructor(private readonly http:HttpClient,private readonly accessLost:()=>void) {super({position:'topleft'});}
  override onAdd(map:L.Map):HTMLElement {
    this.currentMap=map;this.root=L.DomUtil.create('div','leaflet-control-layers tracknet-address-search');
    L.DomEvent.disableClickPropagation(this.root);L.DomEvent.disableScrollPropagation(this.root);
    this.collapsed=L.DomUtil.create('div','searchbox-collapsed');this.expanded=L.DomUtil.create('div','searchbox');
    for(const parent of [this.collapsed]) {
      const box=L.DomUtil.create('div','searchbox-menu-container',parent);
      const button=L.DomUtil.create('button','searchbox-menubutton',box);button.type='button';button.setAttribute('aria-label',parent===this.collapsed?'Пошук адреси на карті':'Згорнути пошук адреси');button.title=button.getAttribute('aria-label')!;
      button.onclick=()=>this.toggle();
    }
    const inputBox=L.DomUtil.create('div','',this.expanded);const label=L.DomUtil.create('label','',inputBox);label.htmlFor='searchboxinput';label.textContent='Адреса';this.input=L.DomUtil.create('input','',inputBox);this.input.id='searchboxinput';this.input.type='text';this.input.maxLength=200;this.input.setAttribute('aria-label','Адреса на карті');this.input.autocomplete='off';this.input.placeholder='Вулиця, номер будинку, місто';
    this.input.oninput=()=>{this.cancel();this.hideList();this.timer=setTimeout(()=>this.search(),300);};
    this.input.onkeydown=e=>{if(e.key==='Enter'){e.preventDefault();this.search();}};
    const searchBox=L.DomUtil.create('div','searchbox-searchbutton-container',this.expanded);
    const search=L.DomUtil.create('button','searchbox-searchbutton',searchBox);search.type='button';search.setAttribute('aria-label','Знайти адресу');search.textContent='Знайти адресу';search.onclick=()=>this.search();
    this.list=L.DomUtil.create('div','searchbox-address-list');this.hideList();this.root.append(this.collapsed);
    this.resize=new ResizeObserver(()=>this.root?.style.setProperty('--address-search-width',`${Math.min(360,Math.max(160,map.getContainer().clientWidth-76))}px`));this.resize.observe(map.getContainer());
    document.addEventListener('keydown',this.key);
    return this.root;
  }
  override onRemove():void {
    this.cancel();this.resize?.disconnect();document.removeEventListener('keydown',this.key);this.polygon?.remove();this.polygon=undefined;this.currentMap=undefined;this.root=undefined;
  }
  private key=(event:KeyboardEvent):void=>{
    if(event.key!=='Enter' || event.repeat || (event.target instanceof HTMLElement && (event.target.closest('input,select,button,textarea,a,[contenteditable="true"]') || event.target.closest('dialog'))))return;
    event.preventDefault();this.toggle();
  };
  private cancel():void {clearTimeout(this.timer);this.timer=undefined;this.request?.unsubscribe();this.request=undefined;++this.generation;}
  private hideList():void {if(this.list){this.list.replaceChildren();this.list.style.display='none';}}
  private toggle():void {
    this.cancel();this.hideList();this.open=!this.open;
    if(!this.root || !this.expanded || !this.collapsed || !this.list)return;
    this.root.replaceChildren(...(this.open?[this.collapsed,this.expanded,this.list]:[this.collapsed]));
    const toggle=this.collapsed.querySelector('button')!;toggle.setAttribute('aria-pressed',String(this.open));toggle.setAttribute('aria-label',this.open?'Згорнути пошук адреси':'Пошук адреси на карті');toggle.title=toggle.getAttribute('aria-label')!;
    if(this.open)this.input?.focus();else{this.polygon?.remove();this.polygon=undefined;}
  }
  private message(message:string,error=false):void {
    if(!this.list)return;this.list.replaceChildren();this.list.style.display='block';const text=document.createElement('p');text.textContent=message;text.setAttribute('role',error?'alert':'status');text.style.padding='12px';this.list.append(text);
  }
  private search():void {
    this.cancel();this.hideList();const query=this.input?.value.trim()??'';
    if(!query || !this.open)return;
    if(query.length<2){this.message('Вкажіть щонайменше 2 символи.');return;}
    const generation=this.generation;this.message('Пошук…');
    this.request=this.http.get('/api/auth/csrf').pipe(timeout(10000),switchMap(()=>this.http.post<Address[]>('/api/geocoding/search',{query,includeGeometry:true}).pipe(timeout(20000)))).subscribe({
      next:addresses=>{if(generation!==this.generation)return;this.hideList();if(!addresses.length){this.message('Адрес не знайдено.');return;}
        const ul=document.createElement('ul');ul.setAttribute('aria-label','Знайдені адреси');
        for(const address of addresses){const li=document.createElement('li');li.textContent=address.name;li.tabIndex=0;li.setAttribute('role','button');li.onclick=()=>this.choose(address);li.onkeydown=e=>{if(e.key==='Enter'||e.key===' '){e.preventDefault();e.stopPropagation();this.choose(address);}};ul.append(li);}
        this.list!.append(ul);this.list!.style.display='block';
      },error:error=>{if(generation!==this.generation)return;this.polygon?.remove();this.polygon=undefined;
        if([401,403].includes(error.status)){this.hideList();this.accessLost();return;}
        this.message(error.error?.message||'Не вдалося знайти адресу. Повторіть спробу.',true);
      }
    });
  }
  private choose(address:Address):void {
    if(!this.currentMap)return;this.hideList();this.polygon?.remove();this.polygon=undefined;
    if(address.geometry?.type==='Polygon')this.polygon=L.geoJSON(address.geometry,{style:{color:'blue',fillOpacity:.2},interactive:false}).addTo(this.currentMap);
    this.currentMap.setView([address.lat,address.lng],20);
  }
}
