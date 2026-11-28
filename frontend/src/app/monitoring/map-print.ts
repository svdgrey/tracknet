import * as L from 'leaflet/dist/leaflet-src.esm.js';

type Orientation = 'Portrait'|'Landscape';
// UI and A4 dimensions follow leaflet.browser.print 0.7.0 used by the legacy app.
export class MapPrintControl extends L.Control {
  private map?:L.Map;
  private root?:HTMLElement;
  private button?:HTMLButtonElement;
  private selection?:L.Rectangle;
  private start?:L.LatLng;
  private dragging=false;
  private selecting=false;
  private busy=false;
  private generation=0;
  private overlay?:HTMLElement;
  private printMap?:L.Map;
  private style?:HTMLStyleElement;
  constructor(private readonly authorize:()=>Promise<boolean>,private readonly report:(message:string)=>void) { super({position:'topleft'}); }
  override onAdd(map:L.Map):HTMLElement {
    this.map=map;
    const root=this.root=L.DomUtil.create('div','leaflet-control-browser-print leaflet-bar');
    L.DomEvent.disableClickPropagation(root);L.DomEvent.disableScrollPropagation(root);
    const button=this.button=L.DomUtil.create('button','leaflet-browser-print',root);
    button.type='button';button.title='Друк мапи';button.setAttribute('aria-label','Друк мапи');button.setAttribute('aria-expanded','false');
    const menu=L.DomUtil.create('ul','browser-print-holder',root);menu.hidden=true;
    const expand=(open:boolean)=>{menu.hidden=!open;button.setAttribute('aria-expanded',String(open));};
    root.onmouseenter=()=>expand(true);root.onmouseleave=()=>{if(!root.contains(document.activeElement))expand(false);};
    root.addEventListener('focusout',e=>{if(!root.contains(e.relatedTarget as Node))expand(false);});
    button.onclick=()=>expand(true);
    for(const [mode,title] of [['Portrait','Книжкова орієнтація'],['Landscape','Альбомна орієнтація'],['Custom','Друк обраної зони']] as const) {
      const li=L.DomUtil.create('li','',menu),item=L.DomUtil.create('button','browser-print-mode',li);
      item.type='button';item.textContent=title;item.onclick=()=>{expand(false);if(mode==='Custom')void this.select();else void this.print(mode);};
    }
    document.addEventListener('keydown',this.key);
    window.addEventListener('afterprint',this.cleanup);
    return root;
  }
  override onRemove():void {
    ++this.generation;this.stopSelection();this.cleanup();this.map=undefined;
    document.removeEventListener('keydown',this.key);window.removeEventListener('afterprint',this.cleanup);
  }
  private key=(event:KeyboardEvent):void=>{if(event.key==='Escape'){++this.generation;this.stopSelection();this.cleanup();}};
  private async select():Promise<void> {
    if(this.busy || !this.map)return;
    this.stopSelection();this.busy=true;const generation=++this.generation;
    try {if(!await this.authorize() || generation!==this.generation || !this.map)return;
      this.selecting=true;this.dragging=this.map.dragging.enabled();this.map.dragging.disable();
      this.map.getContainer().classList.add('leaflet-browser-print--custom');
      this.map.on('mousedown',this.down).on('mousemove',this.move);
      document.addEventListener('mouseup',this.up);
    } finally {if(generation===this.generation)this.busy=false;}
  }
  private down=(e:L.LeafletMouseEvent):void=>{
    if(e.originalEvent.button!==0)return;
    this.start=e.latlng;this.selection?.remove();this.selection=L.rectangle(L.latLngBounds(e.latlng,e.latlng),{color:'gray',dashArray:'5, 10',interactive:false}).addTo(this.map!);
    e.originalEvent.preventDefault();
  };
  private move=(e:L.LeafletMouseEvent):void=>{if(this.start)this.selection?.setBounds(L.latLngBounds(this.start,e.latlng));};
  private up=(e:MouseEvent):void=>{
    if(!this.start || !this.map)return;
    const end=this.map.mouseEventToLatLng(e),bounds=L.latLngBounds(this.start,end);
    const pixels=this.map.latLngToContainerPoint(this.start).distanceTo(this.map.latLngToContainerPoint(end));
    this.stopSelection();if(pixels<5)return;
    const orientation=bounds.getNorth()-bounds.getSouth()>bounds.getEast()-bounds.getWest()?'Portrait':'Landscape';
    void this.print(orientation,bounds);
  };
  private stopSelection():void {
    if(this.selecting && this.dragging)this.map?.dragging.enable();
    this.selecting=false;this.start=undefined;this.selection?.remove();this.selection=undefined;
    this.map?.off('mousedown',this.down).off('mousemove',this.move);
    this.map?.getContainer().classList.remove('leaflet-browser-print--custom');document.removeEventListener('mouseup',this.up);
  }
  private async print(orientation:Orientation,bounds?:L.LatLngBounds):Promise<void> {
    if(this.busy || !this.map)return;
    this.stopSelection();this.busy=true;const generation=++this.generation;
    try {
      if(!await this.authorize() || generation!==this.generation || !this.map)return;
      const source=this.map;
      this.overlay=document.createElement('div');this.overlay.className='tracknet-map-print';this.overlay.dataset['orientation']=orientation;
      this.overlay.style.width=orientation==='Portrait'?'186mm':'273mm';this.overlay.style.height=orientation==='Portrait'?'273mm':'186mm';
      document.body.append(this.overlay);
      this.style=document.createElement('style');this.style.textContent=`@media print { @page { size:A4 ${orientation.toLowerCase()}; margin:12mm; } }`;document.head.append(this.style);
      const output=this.printMap=L.map(this.overlay,{zoomControl:false,attributionControl:true,zoomAnimation:false,fadeAnimation:false,markerZoomAnimation:false,maxZoom:source.getMaxZoom()});
      for(const [name,pane] of Object.entries(source.getPanes()))(output.getPane(name)??output.createPane(name)).style.zIndex=pane.style.zIndex;
      source.eachLayer(layer=>this.clone(layer,output));
      if(bounds)output.fitBounds(bounds,{animate:false});else output.setView(source.getCenter(),source.getZoom(),{animate:false});
      // Wait for tiles and icons, fail closed rather than printing a partially loaded map.
      const deadline=Date.now()+15000;
      while(generation===this.generation && this.overlay && Array.from(this.overlay.querySelectorAll('img')).some(img=>!img.complete)) {
        if(Date.now()>deadline)throw new Error('Карта не завантажилась для друку. Повторіть спробу.');
        await new Promise(resolve=>setTimeout(resolve,50));
      }
      if(generation!==this.generation || !this.overlay)return;
      if(Array.from(this.overlay.querySelectorAll('img')).some(img=>!img.naturalWidth))throw new Error('Не вдалося завантажити зображення карти для друку.');
      if(!await this.authorize() || generation!==this.generation || !this.overlay)return;
      document.body.classList.add('tracknet-map-printing');
      window.print();
    } catch(error) {if(generation===this.generation)this.report(error instanceof Error?error.message:'Не вдалося надрукувати карту.');}
    finally {if(generation===this.generation)this.cleanup();}
  }
  private clone(layer:L.Layer,output:L.Map):void {
    // eachLayer already enumerates children: cloning groups would duplicate them.
    if(layer instanceof L.TileLayer) {
      const template=(layer as L.TileLayer & {_url:string})._url;
      L.tileLayer(template,{...layer.options}).addTo(output);
    } else if(layer instanceof L.Marker) L.marker(layer.getLatLng(),{...layer.options,interactive:false,draggable:false}).addTo(output);
    else if(layer instanceof L.Circle) L.circle(layer.getLatLng(),{...layer.options,interactive:false}).addTo(output);
    else if(layer instanceof L.CircleMarker) L.circleMarker(layer.getLatLng(),{...layer.options,interactive:false}).addTo(output);
    else if(layer instanceof L.Polygon) L.polygon(layer.getLatLngs() as L.LatLng[][],{...layer.options,interactive:false}).addTo(output);
    else if(layer instanceof L.Polyline) {
      const points=layer.getLatLngs() as L.LatLng[];
      if(layer.options.className==='history-track') {
        L.polyline(points,{color:'#0000FF',opacity:.5,weight:8}).addTo(output);
        L.polyline(points,{color:'#FFFFFF',opacity:.5,weight:8,dashArray:'10,20'}).addTo(output);
      } else L.polyline(points,{...layer.options,interactive:false}).addTo(output);
    }
  }
  private cleanup=():void=>{
    this.printMap?.remove();this.printMap=undefined;this.overlay?.remove();this.overlay=undefined;
    this.style?.remove();this.style=undefined;document.body.classList.remove('tracknet-map-printing');this.busy=false;
  };
}
