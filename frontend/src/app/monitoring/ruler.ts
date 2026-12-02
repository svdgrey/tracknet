import * as L from 'leaflet/dist/leaflet-src.esm.js';

// Port of tracknet.old/frontend/src/app/map/monitoring/layers/ruller-control.ts.
// Keep legacy appearance/interaction, but remove every listener when disabled or detached.
export class RulerControl extends L.Control {
  private currentMap?: L.Map;
  private button?: HTMLAnchorElement;
  private measuring = false;
  private oldCursor = '';
  private restoreZoom = false;
  private paint?: L.LayerGroup;
  private last?: L.LatLng;
  private endpoint?: L.CircleMarker;
  private label?: L.Marker;
  private path?: L.Polyline;
  private preview?: L.Polyline;
  private distance = 0;

  constructor() { super({position:'topleft'}); }
  override onAdd(map:L.Map):HTMLElement {
    this.currentMap=map;
    const container=L.DomUtil.create('div','leaflet-control-zoom leaflet-bar leaflet-control');
    const button=L.DomUtil.create('a','leaflet-control-measure leaflet-bar-part leaflet-bar-part-top-and-bottom',container);
    button.href='#'; button.title='Рулетка — вимірювання відстані';
    const icon=document.createElementNS('http://www.w3.org/2000/svg','svg');icon.setAttribute('viewBox','0 0 24 24');icon.setAttribute('width','20');icon.setAttribute('height','20');icon.setAttribute('aria-hidden','true');
    const shape=document.createElementNS('http://www.w3.org/2000/svg','path');shape.setAttribute('d','M3 16 16 3l5 5L8 21z M13 6l3 3 M10 9l2 2 M7 12l3 3 M4 15l2 2');shape.setAttribute('fill','none');shape.setAttribute('stroke','currentColor');shape.setAttribute('stroke-width','1.7');shape.setAttribute('stroke-linejoin','round');icon.append(shape);button.append(icon);
    button.setAttribute('role','button'); button.setAttribute('aria-label','Рулетка'); button.setAttribute('aria-pressed','false');
    this.button=button;
    L.DomEvent.disableClickPropagation(container); L.DomEvent.disableScrollPropagation(container);
    L.DomEvent.on(button,'click',this.toggle,this);
    L.DomEvent.on(button,'keydown',this.buttonKey,this);
    return container;
  }
  override onRemove():void {
    this.stop();
    if(this.button) { L.DomEvent.off(this.button,'click',this.toggle,this);L.DomEvent.off(this.button,'keydown',this.buttonKey,this); }
    this.paint?.remove();this.paint=undefined;this.currentMap=undefined;this.button=undefined;
  }
  private buttonKey=(event:Event):void=>{if((event as KeyboardEvent).key===' ')this.toggle(event);};
  private toggle=(event:Event):void=>{
    L.DomEvent.preventDefault(event);
    if(this.measuring)this.stop();else this.start();
  };
  private start():void {
    const map=this.currentMap;if(!map || this.measuring)return;
    this.measuring=true;this.button?.setAttribute('aria-pressed','true');this.button?.parentElement?.classList.add('leaflet-control-measure-on');
    this.oldCursor=map.getContainer().style.cursor;map.getContainer().style.cursor='crosshair';
    this.restoreZoom=map.doubleClickZoom.enabled();map.doubleClickZoom.disable();
    this.paint??=L.layerGroup().addTo(map);
    map.on('click',this.click);map.on('mousemove',this.move);map.on('dblclick',this.finish);
    document.addEventListener('keydown',this.key);
  }
  private stop():void {
    if(!this.measuring)return;
    this.measuring=false;this.button?.setAttribute('aria-pressed','false');this.button?.parentElement?.classList.remove('leaflet-control-measure-on');
    const map=this.currentMap;
    if(map) {map.getContainer().style.cursor=this.oldCursor;if(this.restoreZoom)map.doubleClickZoom.enable();map.off('click',this.click);map.off('mousemove',this.move);map.off('dblclick',this.finish);}
    document.removeEventListener('keydown',this.key);this.paint?.clearLayers();this.reset();
  }
  private key=(event:KeyboardEvent):void=>{
    if(event.key!=='Escape' || (event.target instanceof HTMLElement && /^(INPUT|TEXTAREA|SELECT)$/.test(event.target.tagName)))return;
    event.preventDefault();if(this.last)this.finish();else this.stop();
  };
  private click=(event:L.LeafletMouseEvent):void=>{
    if(!this.paint)return;
    // Browser emits click twice for a double click; ignore the second identical point.
    if(this.last?.equals(event.latlng))return;
    if(this.last) {
      const leg=this.last.distanceTo(event.latlng);this.distance+=leg;this.updateLabel(event.latlng,this.distance,leg);
      this.path??=L.polyline([this.last],{color:'gray',weight:2,interactive:false}).addTo(this.paint);
      this.path.addLatLng(event.latlng);
    }
    this.label=L.marker(event.latlng,{icon:L.divIcon({className:'leaflet-measure-tooltip',iconAnchor:[-5,-5],html:''}),interactive:false,keyboard:false}).addTo(this.paint);
    this.endpoint?.remove();
    this.endpoint=L.circleMarker(event.latlng,{color:'black',weight:1,fill:true,fillOpacity:1,radius:2,bubblingMouseEvents:false}).addTo(this.paint);
    this.endpoint.on('click',this.finish);this.last=event.latlng;
  };
  private move=(event:L.LeafletMouseEvent):void=>{
    if(!this.last || !this.paint)return;
    if(!this.preview)this.preview=L.polyline([this.last,event.latlng],{color:'gray',weight:1.5,dashArray:'6,3',interactive:false}).addTo(this.paint);
    else this.preview.setLatLngs([this.last,event.latlng]);
    const leg=this.last.distanceTo(event.latlng);this.updateLabel(event.latlng,this.distance+leg,leg);
  };
  private updateLabel(position:L.LatLng,total:number,leg:number):void {
    const text=document.createElement('div');const summary=document.createElement('div');summary.className='leaflet-measure-tooltip-total';summary.textContent=RulerControl.format(total);text.append(summary);
    if(leg>0 && Math.abs(total-leg)>0.001){const part=document.createElement('div');part.className='leaflet-measure-tooltip-difference';part.textContent=`(+${RulerControl.format(leg)})`;text.append(part);}
    this.label?.setLatLng(position).setIcon(L.divIcon({className:'leaflet-measure-tooltip',iconAnchor:[-5,-5],html:text}));
  }
  private finish=():void=>{this.endpoint?.remove();this.label?.remove();this.preview?.remove();this.reset();};
  private reset():void {this.endpoint=undefined;this.label=undefined;this.preview=undefined;this.path=undefined;this.last=undefined;this.distance=0;}
  static format(distance:number):string {return distance<1000?`${Math.round(distance)} м`:`${Math.round(distance/100)/10} км`;}
}
