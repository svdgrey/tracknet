import {currentAntiSpoof,gpsNotice,vehicleStatus,type GpsIssue} from './gps-status';
import * as L from 'leaflet/dist/leaflet-src.esm.js';
import {HttpClient} from '@angular/common/http';
import {Subscription,timeout} from 'rxjs';

export interface AntiSpoofStatus {startedAt:string;rejectedCount:number}
export interface WindowVehicle {id:number;name:string;displayName?:string;latitude:number|null;longitude:number|null;speed:number|null;moduleState:boolean|null;latestPosTime:string|null;imageViewId?:number|null;antiSpoof?:AntiSpoofStatus|null;gpsIssue?:GpsIssue|null}

function displayTime(raw:string|null):string {
  return raw ? raw.slice(0,19).replace(/^(\d{4})-(\d{2})-(\d{2})T?/,'$3.$2.$1 ').trim() : 'немає даних';
}

// Port of legacy VehicleMarker: keep the popup alive when the marker position updates.
export class VehicleWindow {
  private vehicle:WindowVehicle;
  private group?:string;
  private readonly popup=L.popup({minWidth:300,maxWidth:300,autoPan:true,className:'vehicle-map-window'});
  private readonly content=document.createElement('div');
  private readonly photo=document.createElement('img');
  private readonly info=document.createElement('div');
  private readonly state=document.createElement('div');
  private readonly address=document.createElement('div');
  private readonly line=L.polyline([],{color:'red',interactive:false,className:'vehicle-window-line'});
  private drag?:L.Draggable;
  private dragOrigin?:L.Point;
  private dragElementOrigin?:L.Point;
  private dragOffset?:L.Point;
  private dragging=false;
  private detached=false;
  private opened=false;
  private addressRequest?:Subscription;
  private photoRequest?:Subscription;
  private photoUrl?:string;
  private resize?:ResizeObserver;
  constructor(private readonly map:L.Map,private readonly marker:L.Marker,vehicle:WindowVehicle,group:string|undefined,private readonly http:HttpClient,private readonly selected:()=>void,private readonly denied:()=>void) {
    this.vehicle=vehicle;this.group=group;this.photo.alt='';this.photo.draggable=false;this.photo.hidden=true;this.photo.style.cssText='width:100%;height:auto;max-height:30vh;object-fit:contain';
    this.content.append(this.photo,this.info,this.state,this.address);this.popup.setContent(this.content);marker.bindPopup(this.popup);
    this.popup.on('add',this.open).on('remove',this.close);
    this.marker.on('click',this.selected);
    this.map.on('zoomend moveend',this.updateLine);
    this.map.on('resize',this.size);this.size();
    this.photo.onload=()=>{if(this.opened){this.popup.update();this.updateLine();}};
    this.photo.onerror=()=>{this.photo.hidden=true;if(this.opened)this.popup.update();};
  }
  update(vehicle:WindowVehicle,group:string|undefined):void {
    const moved=vehicle.latitude!==this.vehicle.latitude || vehicle.longitude!==this.vehicle.longitude;
    const photo=vehicle.imageViewId!==this.vehicle.imageViewId;
    this.vehicle=vehicle;this.group=group;
    if(!this.opened)return;
    this.render();
    if(!this.detached)this.popup.setLatLng(this.marker.getLatLng());
    if(moved)this.loadAddress();if(photo)this.loadPhoto();this.updateLine();
  }
  destroy():void {this.popup.remove();this.close();this.marker.unbindPopup();this.marker.off('click',this.selected);this.popup.off();this.map.off('zoomend moveend',this.updateLine);this.map.off('resize',this.size);}
  private size=():void=>{
    const width=Math.max(100,Math.min(300,this.map.getContainer().clientWidth-60));
    // Leave room for the map source button above the popup's close control.
    this.popup.options.autoPanPaddingTopLeft=L.point(5,this.map.getContainer().clientWidth<440?50:5);
    this.popup.options.minWidth=width;this.popup.options.maxWidth=width;
    this.popup.getElement()?.style.setProperty('--vehicle-popup-width',`${width}px`);
    this.popup.getElement()?.style.setProperty('--gps-window-height',`${Math.max(140,this.map.getContainer().clientHeight-115)}px`);
    this.photo.style.maxHeight=`${Math.max(40,Math.min(innerHeight*.3,this.map.getContainer().clientHeight-190))}px`;
    if(this.opened)this.popup.update();
  };
  private open=():void=>{
    this.opened=true;this.detached=false;this.size();this.render();this.selected();
    const element=this.popup.getElement()!,wrapper=element.querySelector<HTMLElement>('.leaflet-popup-content-wrapper')!;
    this.drag=new L.Draggable(element,wrapper);this.drag.enable();this.drag.on('dragstart',this.startDrag).on('drag',this.dragged).on('dragend',this.endDrag);
    this.resize=new ResizeObserver(this.updateLine);this.resize.observe(element);
    this.loadAddress();this.loadPhoto();
  };
  private close=():void=>{
    this.dragging=false;this.dragOffset=undefined;
    this.opened=false;this.drag?.disable();this.drag?.off();this.drag=undefined;this.resize?.disconnect();this.resize=undefined;
    this.addressRequest?.unsubscribe();this.photoRequest?.unsubscribe();this.releasePhoto();this.line.remove();if(this.detached)this.marker.bindPopup(this.popup);this.detached=false;this.popup.options.autoPan=true;
    this.popup.getElement()?.classList.remove('vehicle-window-detached');
  };
  private startDrag=():void=>{
    this.dragging=true;
    this.marker.unbindPopup();this.popup.options.autoPan=false;
    this.detached=true;this.popup.getElement()?.classList.add('vehicle-window-detached');
    this.dragOrigin=this.map.latLngToLayerPoint(this.popup.getLatLng()!);
    this.dragElementOrigin=L.DomUtil.getPosition(this.popup.getElement()!).clone();
    this.line.addTo(this.map);
  };
  private dragged=():void=>{
    if(!this.dragOrigin || !this.dragElementOrigin || !this.opened)return;
    const delta=L.DomUtil.getPosition(this.popup.getElement()!).subtract(this.dragElementOrigin);
    this.popup.setLatLng(this.map.layerPointToLatLng(this.dragOrigin.add(delta)));this.updateLine();
  };
  private endDrag=():void=>{
    this.dragging=false;
    if(!this.opened)return;
    this.dragged();
    this.dragOffset=this.map.latLngToLayerPoint(this.popup.getLatLng()!)
      .subtract(this.map.latLngToLayerPoint(this.marker.getLatLng()));
  };
  // Leaflet no longer moves the popup after unbindPopup. Keep the user's screen offset.
  followMarker=():void=>{
    if(!this.opened || this.dragging || !this.dragOffset)return;
    const point=this.map.latLngToLayerPoint(this.marker.getLatLng()).add(this.dragOffset);
    this.popup.setLatLng(this.map.layerPointToLatLng(point));
    this.updateLine();
  };
  private updateLine=():void=>{
    if(!this.opened || !this.detached)return;
    const box=this.popup.getElement()!.getBoundingClientRect(),map=this.map.getContainer().getBoundingClientRect();
    this.line.setLatLngs([this.marker.getLatLng(),this.map.containerPointToLatLng([box.x+box.width/2-map.x,box.y+box.height/2-map.y])]);
  };
  private render():void {
    const v=this.vehicle;this.info.replaceChildren();const name=document.createElement('b');name.textContent=v.displayName??v.name;this.info.append(name);
    if(this.group){const group=document.createElement('div');group.textContent=`Група: ${this.group}`;this.info.append(group);}
    this.state.replaceChildren();
    const notice=gpsNotice(v);
    if(notice){
      const panel=document.createElement('section');
      panel.className='gps-warning';
      panel.setAttribute('role','status');
      const heading=document.createElement('strong');
      heading.textContent=notice;
      const icon=document.createElement('i');
      icon.className='pi pi-exclamation-triangle';
      icon.setAttribute('aria-hidden','true');
      heading.prepend(icon);
      const link=document.createElement('div');
      link.textContent='Пристрій на зв’язку';
      const spoof=currentAntiSpoof(v);
      const details=document.createElement('dl');
      for(const [label,text] of [
        ...(spoof ? [['Початок аномалії',displayTime(spoof.startedAt)],
        ['Відхилено позицій',spoof.rejectedCount.toLocaleString('uk-UA')]] : []),
        ...(v.gpsIssue?.deviceTime ? [['Час GPS у пакеті',displayTime(v.gpsIssue.deviceTime)]] : []),
        ['Остання достовірна позиція',displayTime(v.latestPosTime)]
      ]){
        const term=document.createElement('dt'),data=document.createElement('dd');
        term.textContent=label;data.textContent=text;details.append(term,data);
      }
      panel.append(heading,link,details);this.state.append(panel);this.popup.update();return;
    }
    const status=document.createElement('div');status.append('Статус: ');const value=document.createElement('span');
    const current=vehicleStatus(v);
    value.textContent=current.text;value.style.color=current.color;status.append(value);this.state.append(status);
    const archive=v.gpsIssue?.code==='archive' && v.moduleState===true;
    if(current.color==='grey' && v.latitude!==null && v.longitude!==null){const location=document.createElement('div');location.textContent='Останні відомі координати. Актуальне положення не підтверджено.';this.state.append(location);}
    if(!archive && (current.color==='green'||current.color==='orange')){const speed=document.createElement('div');speed.textContent=`Швидкість: ${v.speed} км/ч`;this.state.append(speed);}
    const time=document.createElement('div');
    time.textContent=archive?'Час GPS у пакеті: '+displayTime(v.gpsIssue?.deviceTime??null):'Остання телеметрія: '+displayTime(v.latestPosTime);this.state.append(time);this.popup.update();
  }
  private loadAddress():void {
    this.addressRequest?.unsubscribe();this.address.replaceChildren(document.createElement('br'),document.createTextNode('Адрес: визначається'));
    const {id,latitude,longitude}=this.vehicle;
    this.addressRequest=this.http.get<{latitude:number;longitude:number;address:string|null}>(`/api/monitoring/vehicles/${id}/address`).pipe(timeout(10000)).subscribe({
      next:result=>{if(!this.opened || this.vehicle.latitude!==latitude || this.vehicle.longitude!==longitude)return;
        this.address.replaceChildren(document.createElement('br'),document.createTextNode('Адрес: '+(result.latitude===latitude && result.longitude===longitude?(result.address??'відсутній'):'визначається')));this.popup.update();this.updateLine();},
      error:error=>{if([401,403,404].includes(error.status)){this.denied();return;}this.address.replaceChildren(document.createElement('br'),document.createTextNode('Адрес: недоступний'));this.popup.update();}
    });
  }
  private releasePhoto():void {if(this.photoUrl)URL.revokeObjectURL(this.photoUrl);this.photoUrl=undefined;this.photo.hidden=true;this.photo.removeAttribute('src');}
  private loadPhoto():void {
    this.photoRequest?.unsubscribe();this.releasePhoto();if(!this.vehicle.imageViewId)return;
    this.photoRequest=this.http.get(`/api/monitoring/vehicles/${this.vehicle.id}/photo`,{responseType:'blob'}).pipe(timeout(15000)).subscribe({
      next:blob=>{if(!this.opened || !blob?.size)return;this.photoUrl=URL.createObjectURL(blob);this.photo.src=this.photoUrl;this.photo.hidden=false;},
      error:error=>{if([401,403,404].includes(error.status))this.denied();}
    });
  }
}
