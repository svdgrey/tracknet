import { TileSources } from '../monitoring/tile-sources';
import { geozoneColor, geozoneVisibleAtZoom } from '../geozones/geozone-style';
import { Menu } from '@openng/optimus-ui/menu';
import { MenuItem } from '@openng/optimus-ui/api';
import { FormsModule } from '@angular/forms';
import { Checkbox } from '@openng/optimus-ui/checkbox';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { TagSearchService } from '../home/tag-search.service';
import { Component, DestroyRef, ElementRef, afterNextRender, computed, effect, inject, signal, viewChild } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { firstValueFrom, timeout } from 'rxjs';
import * as L from 'leaflet/dist/leaflet-src.esm.js';
import { AuthService } from '../auth/auth.service';
import { HistoryPanel } from './history';
import { GeozoneHistoryPanel } from './geozone-history';
import { SensorsPanel } from './sensors';
import { RulerControl } from './ruler';
import { AddressSearchControl } from './address-search';
import { MapPrintControl } from './map-print';
import { TransportTree } from './transport-tree';
import {gpsNotice,vehicleStatus} from './gps-status';
import { VehicleWindow, type WindowVehicle } from './vehicle-window';

interface Vehicle extends WindowVehicle { licenseNo: string | null; direction: number | null; imageId: number; moduleUpdateTime: string | null }
interface Geozone { id: number; name: string; shapes: string | null }
interface Snapshot { vehicles: Vehicle[]; groups: { id: number; name: string }[]; memberships: { vehicleId: number; groupId: number }[]; geozones?: Geozone[] }

@Component({ selector: 'app-monitoring', imports: [TileSources, Menu, ButtonDirective, Checkbox, FormsModule, HistoryPanel, GeozoneHistoryPanel, SensorsPanel, TransportTree], templateUrl: './monitoring.html', styleUrls: ['../vehicles/vehicles.scss', './monitoring.scss', './monitoring-shell.scss'] })
export class MonitoringPage {
  readonly tileMap=signal<L.Map|null>(null);
  readonly tagSearch = inject(TagSearchService);
  readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly canvas = viewChild.required<ElementRef<HTMLDivElement>>('map');
  private readonly transportTree = viewChild(TransportTree);
  private readonly mapTools=viewChild.required<ElementRef<HTMLDivElement>>('mapTools');

  closeActions(event:Event):void {if((event.target as HTMLElement).closest('button'))(event.currentTarget as HTMLElement).closest('details')?.removeAttribute('open');}
  private readonly treeWidthStorageKey = 'tracknet.monitoring.treeWidth';
  readonly treeWidth = signal(this.restoreTreeWidth());
  private restoreTreeWidth():number {
    try {
      const stored=localStorage.getItem(this.treeWidthStorageKey);
      const width=stored===null?NaN:Number(stored);
      return Number.isFinite(width)&&width>=10&&width<=60?width:30;
    } catch {return 30;}
  }
  private saveTreeWidth():void {
    try {localStorage.setItem(this.treeWidthStorageKey,String(this.treeWidth()));} catch { /* Storage can be unavailable; resizing still works. */ }
  }
  private treeDrag?:{pointerId:number;left:number;width:number};
  startTreeResize(event:PointerEvent):void {
    if(event.button!==0)return;
    const handle=event.currentTarget as HTMLElement,box=handle.parentElement!.getBoundingClientRect();
    handle.setPointerCapture(event.pointerId);event.preventDefault();
    this.treeDrag={pointerId:event.pointerId,left:box.left,width:box.width};
  }
  moveTreeResize(event:PointerEvent):void {
    if(this.treeDrag?.pointerId!==event.pointerId)return;
    this.treeWidth.set(Math.max(10,Math.min(60,(event.clientX-this.treeDrag.left)/this.treeDrag.width*100)));
  }
  endTreeResize():void {if(this.treeDrag)this.saveTreeWidth();this.treeDrag=undefined;}
  keyTreeResize(event:KeyboardEvent):void {
    const delta=event.key==='ArrowLeft'?-2:event.key==='ArrowRight'?2:0;
    if(!delta&&event.key!=='Home'&&event.key!=='End')return;
    event.preventDefault();this.treeWidth.set(event.key==='Home'?10:event.key==='End'?60:Math.max(10,Math.min(60,this.treeWidth()+delta)));this.saveTreeWidth();
  }
  private readonly zonesWidthStorageKey = 'tracknet.monitoring.zonesWidth';
  readonly zonesWidth = signal(this.restoreZonesWidth());
  private restoreZonesWidth():number {
    try {
      const stored=localStorage.getItem(this.zonesWidthStorageKey);
      const width=stored===null?NaN:Number(stored);
      return Number.isFinite(width)&&width>=300?width:430;
    } catch {return 430;}
  }
  private saveZonesWidth():void {
    try {localStorage.setItem(this.zonesWidthStorageKey,String(this.zonesWidth()));} catch { /* Resizing works even when storage is unavailable. */ }
  }
  private zonesResizeStart?:{x:number;width:number;target:HTMLElement};
  zonesResize(event:PointerEvent):void {
    if(event.button!==0)return;event.preventDefault();
    const target=event.currentTarget as HTMLElement;target.setPointerCapture(event.pointerId);
    this.zonesResizeStart={x:event.clientX,width:Math.min(this.zonesWidth(),innerWidth),target};
  }
  zonesResizeMove(event:PointerEvent):void {if(this.zonesResizeStart)this.setZonesWidth(this.zonesResizeStart.width+this.zonesResizeStart.x-event.clientX);}
  zonesResizeEnd():void {if(this.zonesResizeStart)this.saveZonesWidth();this.zonesResizeStart=undefined;}
  zonesResizeKey(event:KeyboardEvent):void {
    if(!['ArrowLeft','ArrowRight','Home','End'].includes(event.key))return;event.preventDefault();
    this.setZonesWidth(event.key==='Home'?300:event.key==='End'?innerWidth:this.zonesWidth()+(event.key==='ArrowLeft'?20:-20));this.saveZonesWidth();
  }
  private setZonesWidth(width:number):void {this.zonesWidth.set(Math.max(Math.min(300,innerWidth),Math.min(innerWidth,width)));}
  readonly zonesOpen=signal(false);
  toggleZonesPanel():void{const open=!this.zonesOpen();this.historyOpen.set(false);this.zoneHistoryOpen.set(false);this.zonesOpen.set(open);}
  readonly loading = signal(false);
  readonly error = signal('');
  readonly snapshot = signal<Snapshot>({ vehicles: [], groups: [], memberships: [] });
  readonly search = signal('');
  readonly selectedId = signal<number | null>(null);
  readonly followingId = signal<number | null>(null);
  readonly vehicleMenuItems:MenuItem[]=[{label:'Показати',icon:'pi pi-map-marker',command:()=>void this.vehicleMenuAction('show')},{label:'Спостерігати',icon:'pi pi-external-link',command:()=>void this.vehicleMenuAction('follow')},{label:'Пройдений шлях',icon:'pi pi-history',command:()=>void this.vehicleMenuAction('history')}];
  readonly vehicleMenu = signal<{id:number;x:number;y:number}|null>(null);
  readonly historyOpen = signal(false);
  readonly zoneHistoryOpen = signal(false);
  readonly historyMap = signal<L.Map | null>(null);
  readonly showGeozones = signal(true);
  readonly hiddenGeozones = signal<Set<number>>(new Set());
  readonly geozones = computed(() => this.snapshot().geozones ?? []);
  readonly invalidGeozones = signal<Set<number>>(new Set());
  readonly emptyGeozones = signal<Set<number>>(new Set());
  private geozoneLayer?: L.LayerGroup;
  private readonly geozoneLayers = new Map<number, L.GeoJSON>();
  readonly selected = computed(() => this.snapshot().vehicles.find(v => v.id === this.selectedId()) ?? null);
  readonly filtered = computed(() => {
    const term = this.search().trim().toLocaleLowerCase();
    return this.snapshot().vehicles.filter(v => this.tagSearch.matches(v) && (!term || `${v.name} ${v.licenseNo ?? ''}`.toLocaleLowerCase().includes(term)));
  });
  readonly matchingIds=computed(()=>this.filtered().map(v=>v.id));
  readonly located = computed(() => this.filtered().filter(v => this.hasPosition(v)));
  private map?: L.Map;
  private ruler?: RulerControl;
  private addressSearch?: AddressSearchControl;
  private mapPrint?: MapPrintControl;
  private layer?: L.LayerGroup;
  private readonly markers = new Map<number, L.Marker>();
  private readonly windows = new Map<number, VehicleWindow>();
  private disposed = false;
  private fitted = false;
  constructor() {
    effect(()=>{if(this.historyOpen()||this.zoneHistoryOpen())this.zonesOpen.set(false);});
    effect(() => { const id=this.selectedId(); if(id !== null && !this.filtered().some(v => v.id === id)) this.selectedId.set(null); });
    effect(() => { const rows = this.located(); this.paint(rows); });
    effect(() => {
      const id=this.followingId(),rows=this.filtered();
      if(id===null)return;
      const vehicle=rows.find(v=>v.id===id);
      if(!vehicle){this.stopFollowing();return;}
      if(this.hasPosition(vehicle)){
        this.map?.setView([vehicle.latitude!,vehicle.longitude!],this.map.getZoom(),{animate:false});
        this.windows.get(id)?.followMarker();
      }
    });
    effect(()=>{const menu=this.vehicleMenu();if(menu && !this.filtered().some(v=>v.id===menu.id))this.vehicleMenu.set(null);});
    effect(() => { this.paintGeozones(this.geozones(), this.showGeozones(), this.hiddenGeozones()); });
    afterNextRender(() => { void this.initialize(); });
    const timer = setInterval(() => { if (!document.hidden) void this.refresh(); }, 30000);
    const focus = () => { if (!document.hidden) void this.refresh(); };
    document.addEventListener('visibilitychange', focus);
    const dismiss=()=>this.vehicleMenu.set(null);
    const escape=(event:KeyboardEvent)=>{if(event.key==='Escape')this.closeVehicleMenu(true);};
    document.addEventListener('click',dismiss);document.addEventListener('keydown',escape);window.addEventListener('resize',dismiss);document.addEventListener('scroll',dismiss,true);
    this.destroyRef.onDestroy(() => { this.disposed = true; clearInterval(timer); document.removeEventListener('visibilitychange', focus);document.removeEventListener('click',dismiss);document.removeEventListener('keydown',escape);window.removeEventListener('resize',dismiss);document.removeEventListener('scroll',dismiss,true); this.resize?.disconnect(); for(const window of this.windows.values())window.destroy();this.windows.clear(); this.map?.remove(); });
  }
  private resize?: ResizeObserver;
  private async initialize(): Promise<void> {
    this.map = L.map(this.canvas().nativeElement, { zoomControl: true, fadeAnimation: false }).setView([50.45, 30.52], 11);
    L.control.scale({position:'bottomleft',metric:true,imperial:true}).addTo(this.map);
    this.map.on('dragstart',()=>this.stopFollowing());
    this.map.on('zoomend',()=>{
      const id=this.followingId();
      if(id!==null)this.windows.get(id)?.followMarker();
    });
    this.layer = L.layerGroup().addTo(this.map);
    this.map.createPane('geozones').style.zIndex = '350';
    this.geozoneLayer = L.layerGroup().addTo(this.map);
    this.map.on('zoomend',()=>this.paintGeozones(this.geozones(),this.showGeozones(),this.hiddenGeozones()));
    this.historyMap.set(this.map);
    this.resize = new ResizeObserver(() => { this.map?.invalidateSize({ pan: false }); this.markers.get(this.selectedId() ?? -1)?.getPopup()?.update(); }); this.resize.observe(this.canvas().nativeElement);
    this.tileMap.set(this.map);
    if (!this.disposed) await this.refresh();
  }
  private async authorizePrint():Promise<boolean> {
    if(this.loading() || this.disposed)return false;
    const visibility=()=>JSON.stringify([this.snapshot().vehicles.map(v=>v.id).sort((a,b)=>a-b),this.geozones().map(z=>z.id).sort((a,b)=>a-b)]);
    const before=visibility();await this.refresh();
    if(this.disposed || this.error())return false;
    if(before!==visibility()){this.error.set('Доступні дані карти змінилися. Повторіть друк.');return false;}
    return true;
  }
  async refresh(): Promise<void> {
    if (this.loading() || this.disposed) return;
    this.loading.set(true); this.error.set('');
    try {
      const value = await firstValueFrom(this.http.get<Snapshot>('/api/monitoring').pipe(timeout(15000), takeUntilDestroyed(this.destroyRef)));
      if (this.disposed) return;
      this.snapshot.set(value);
      if(this.map && !this.addressSearch) this.addressSearch=new AddressSearchControl(this.http,()=>{
        this.addressSearch?.remove();this.addressSearch=undefined;this.ruler?.remove();this.ruler=undefined;
        this.mapPrint?.remove();this.mapPrint=undefined;
        this.snapshot.set({vehicles:[],groups:[],memberships:[],geozones:[]});this.selectedId.set(null);
        this.error.set('Недостатньо прав для перегляду карти.');
      }).addTo(this.map);
      if(this.map && !this.ruler) this.ruler=new RulerControl().addTo(this.map);
      if(this.map && !this.mapPrint) this.mapPrint=new MapPrintControl(()=>this.authorizePrint(),message=>this.error.set(message)).addTo(this.map);
      for(const control of [this.addressSearch,this.ruler,this.mapPrint]){const element=control?.getContainer();if(element&&element.parentElement!==this.mapTools().nativeElement)this.mapTools().nativeElement.append(element);}
      this.hiddenGeozones.update(hidden => new Set([...hidden].filter(id => value.geozones?.some(g => g.id === id))));
      if (!value.vehicles.some(v => v.id === this.selectedId())) this.selectedId.set(null);
    } catch (error) {
      if (this.disposed) return;
      this.ruler?.remove(); this.ruler=undefined;
      this.addressSearch?.remove(); this.addressSearch=undefined;
      this.mapPrint?.remove(); this.mapPrint=undefined;
      this.snapshot.set({ vehicles: [], groups: [], memberships: [] }); this.selectedId.set(null);
      if (error instanceof HttpErrorResponse && error.status === 401) { void this.router.navigate(['/login']); return; }
      this.error.set(error instanceof HttpErrorResponse && error.status === 403 ? 'Недостатньо прав для перегляду карти.' : 'Не вдалося оновити позиції. Повторіть спробу.');
    } finally { this.loading.set(false); }
  }
  hasPosition(v: Vehicle): boolean { return v.latitude !== null && v.longitude !== null && Number.isFinite(v.latitude) && Number.isFinite(v.longitude) && Math.abs(v.latitude) <= 90 && Math.abs(v.longitude) <= 180; }
  status(v: Vehicle): string { return vehicleStatus(v).text; }
  color(v: Vehicle): string { return vehicleStatus(v).color; }
  currentSpeed(v: Vehicle): number|null {
    const color=this.color(v);
    return v.gpsIssue?.code!=='archive' && (color==='green'||color==='orange') ? v.speed : null;
  }
  timestamp(value: string | null): string { return value ? value.replace('T', ' ').substring(0, 19) : 'відсутнє'; }
  selectTreeVehicle(id:number):void {const vehicle=this.filtered().find(v=>v.id===id);if(vehicle)this.select(vehicle);}
  treeContext(value:{event:MouseEvent|KeyboardEvent;id:number}):void {const vehicle=this.filtered().find(v=>v.id===value.id);if(vehicle)this.openVehicleMenu(value.event,vehicle);}
  private followRequest=0;
  stopFollowing():void {++this.followRequest;this.followingId.set(null);}
  private menuTrigger?:HTMLElement;
  openVehicleMenu(event:MouseEvent|KeyboardEvent,vehicle:Vehicle):void {
    if(event instanceof KeyboardEvent && event.key!=='ContextMenu' && !(event.shiftKey && event.key==='F10'))return;
    event.preventDefault();event.stopPropagation();
    if(!this.filtered().some(v=>v.id===vehicle.id))return;
    this.menuTrigger=event.currentTarget as HTMLElement;
    const rect=this.menuTrigger.getBoundingClientRect();
    this.vehicleMenu.set({id:vehicle.id,x:event instanceof MouseEvent?event.clientX:rect.left,y:event instanceof MouseEvent?event.clientY:rect.bottom});
    requestAnimationFrame(()=>{
      if(this.disposed || this.vehicleMenu()?.id!==vehicle.id)return;
      const menu=document.getElementById('vehicle-context-menu');if(!menu)return;
      const size=menu.getBoundingClientRect(),position=this.vehicleMenu()!;
      this.vehicleMenu.set({...position,x:Math.max(0,Math.min(position.x,window.innerWidth-size.width)),y:Math.max(0,Math.min(position.y,window.innerHeight-size.height))});
      menu.querySelector<HTMLElement>('[role="menu"]')?.focus({preventScroll:true});
    });
  }
  closeVehicleMenu(restoreFocus=false):void {
    if(!this.vehicleMenu())return;
    this.vehicleMenu.set(null);if(restoreFocus)this.menuTrigger?.focus({preventScroll:true});
  }
  async vehicleMenuAction(action:'show'|'follow'|'history',selectedId?:number):Promise<void> {
    const id=selectedId??this.vehicleMenu()?.id,vehicle=this.filtered().find(v=>v.id===id);
    this.closeVehicleMenu(true);
    if(!vehicle)return;
    if(action==='follow') {
      this.stopFollowing();const request=this.followRequest;
      if(this.loading())return;
      await this.refresh();
      if(this.disposed || this.error() || request!==this.followRequest)return;
      const current=this.filtered().find(v=>v.id===vehicle.id);if(!current)return;
      this.followingId.set(current.id);
      if(this.hasPosition(current))this.map?.setView([current.latitude!,current.longitude!],this.map.getZoom(),{animate:false});
      return;
    }
    if(action==='show') {if(this.hasPosition(vehicle))this.map?.setView([vehicle.latitude!,vehicle.longitude!],20,{animate:false});return;}
    this.select(vehicle);
    if(action==='history'){this.zoneHistoryOpen.set(false);this.historyOpen.set(true);}
  }
  async vehicleToolbarAction(action:'show'|'follow'|'history'):Promise<void>{
    const id=this.selectedId();if(id===null||this.loading())return;
    if(action==='follow'&&this.followingId()===id){this.stopFollowing();return;}
    await this.vehicleMenuAction(action,id);
  }
  select(v: Vehicle): void {
    this.transportTree()?.folderSelection.set(null);
    this.stopFollowing();this.vehicleMenu.set(null);
    this.selectedId.set(v.id);
    if (this.hasPosition(v)) { this.map?.setView([v.latitude!, v.longitude!], Math.max(this.map.getZoom(), 15), { animate: false }); this.markers.get(v.id)?.openPopup(); }
  }
  fit(): void {
    const bounds = L.latLngBounds(this.located().map(v => [v.latitude!, v.longitude!] as L.LatLngTuple));
    if (bounds.isValid()) this.map?.fitBounds(bounds, { padding: [30, 30], maxZoom: 15, animate: false });
  }
  private paint(rows: Vehicle[]): void {
    if (!this.map || !this.layer) return;
    const ids=new Set(rows.map(v=>v.id));
    for(const [id,marker] of this.markers)if(!ids.has(id)){this.windows.get(id)?.destroy();this.windows.delete(id);this.layer.removeLayer(marker);this.markers.delete(id);}
    for (const row of rows) {
      const imageId = row.imageId >= 1 && row.imageId <= 8 ? row.imageId : 1;
      const frame = Math.max(1, Math.min(45, Math.round((row.direction ?? 0) / 8)));
      const notice=gpsNotice(row);
      const color=this.color(row);
      const state=color==='green'?'move':color==='orange'?'stay':'off';
      const iconUrl=`/assets/images/cars/${Number(imageId)}/${state}/${frame}.png`;
      const title=notice || row.gpsIssue?.code==='archive' ? `${row.name} — ${this.status(row)}` : row.name;
      const icon=notice
        ? L.divIcon({className:'gps-warning-marker',iconSize:[50,50],iconAnchor:[25,25],
            html:`<img src="${iconUrl}" width="50" height="50" alt=""><span aria-hidden="true">!</span>`})
        : L.icon({iconUrl,iconSize:[50,50],iconAnchor:[25,25]});
      const groups=this.snapshot().groups.filter(g=>this.snapshot().memberships.some(m=>m.vehicleId===row.id && m.groupId===g.id));
      const group=groups[0]?.name;
      let marker=this.markers.get(row.id);
      if(marker){marker.options.title=title;marker.setLatLng([row.latitude!,row.longitude!]);marker.setIcon(icon);this.windows.get(row.id)?.update(row,group);}
      else {
        marker=L.marker([row.latitude!,row.longitude!],{title,alt:row.name,icon}).addTo(this.layer);this.markers.set(row.id,marker);
        this.windows.set(row.id,new VehicleWindow(this.map,marker,row,group,this.http,()=>{this.stopFollowing();this.transportTree()?.folderSelection.set(null);this.selectedId.set(row.id);},()=>{
          this.snapshot.set({vehicles:[],groups:[],memberships:[],geozones:[]});this.selectedId.set(null);this.stopFollowing();this.error.set('Транспорт більше недоступний. Оновіть карту.');
        }));
      }
      // Leaflet reuses the div when only the rejection count changes.
      const element=marker.getElement();
      if(element){element.title=title;element.setAttribute('aria-label',title);}
    }
    if (!this.fitted && rows.length) { this.fit(); this.fitted = true; }
  }
  async logout(): Promise<void> { try { await this.auth.logout(); } catch { this.error.set('Не вдалося завершити сеанс.'); } }
  toggleGeozone(id: number): void { this.hiddenGeozones.update(value => { const next = new Set(value); if (next.has(id)) next.delete(id); else next.add(id); return next; }); }
  focusGeozone(id: number): void {
    const layer = this.geozoneLayers.get(id), bounds = layer?.getBounds();
    if (!bounds?.isValid()) return;
    this.showGeozones.set(true); this.hiddenGeozones.update(value => new Set([...value].filter(v => v !== id)));
    this.map?.fitBounds(bounds, { padding: [30, 30], maxZoom: 16, animate: false });
  }
  private paintGeozones(zones: Geozone[], visible: boolean, hidden: Set<number>): void {
    if (!this.geozoneLayer) return;
    this.geozoneLayer.clearLayers(); this.geozoneLayers.clear();
    const invalid = new Set<number>(), empty = new Set<number>();
    for (const zone of zones) {
      try {
        if (!zone.shapes) throw new Error('Invalid geometry');
        const shapes = JSON.parse(zone.shapes);
        if (shapes.type !== 'FeatureCollection' || !Array.isArray(shapes.features) || shapes.features.some((f: { geometry?: { type: string } }) => !['Polygon', 'MultiPolygon'].includes(f.geometry?.type ?? ''))) throw new Error('Unsupported geometry');
        const layer = L.geoJSON(shapes, { pane: 'geozones', style: feature=>({ color: geozoneColor(feature?.properties), fillColor:geozoneColor(feature?.properties), weight: 3, fillOpacity: 0.2, className: `monitoring-geozone geozone-${zone.id}` }), onEachFeature: (_, feature) => {
          const label = document.createElement('span'); label.textContent = zone.name || '[Без назви]'; feature.bindTooltip(label);
        } });
        this.geozoneLayers.set(zone.id, layer);
        if (!layer.getBounds().isValid()) empty.add(zone.id);
        if (visible && !hidden.has(zone.id) && geozoneVisibleAtZoom(shapes.visibility,this.map!.getZoom())) layer.addTo(this.geozoneLayer);
      } catch { invalid.add(zone.id); }
    }
    this.invalidGeozones.set(invalid); this.emptyGeozones.set(empty);
  }
}
