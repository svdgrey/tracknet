import { FormsModule } from '@angular/forms';
import { ColorPicker } from '@openng/optimus-ui/colorpicker';
import { GeozoneVisibility, geozoneColor } from './geozone-style';
import { Tree } from '@openng/optimus-ui/tree';
import { PrimeTemplate, TreeNode } from '@openng/optimus-ui/api';
import { InputText } from '@openng/optimus-ui/inputtext';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { AppDialog } from '../ui/app-dialog';
import { Component, DestroyRef, ElementRef, afterNextRender, computed, effect, inject, signal, viewChild } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { firstValueFrom, timeout } from 'rxjs';
import * as L from 'leaflet/dist/leaflet-src.esm.js';
import type { FeatureCollection, Polygon, MultiPolygon } from 'geojson';
import { TagSearchService } from '../home/tag-search.service';
import { AuthService } from '../auth/auth.service';

type Shapes = FeatureCollection<Polygon | MultiPolygon> & {visibility?:GeozoneVisibility};
interface EditorState { shapes: Shapes; name: string }
interface Card { id: number; name: string; shapes: string; version: string }
let geomanReady:Promise<unknown>|undefined;
function loadGeoman():Promise<unknown>{
  // Geoman attaches to the same Leaflet constructors used by our ESM maps.
  (window as unknown as {L:unknown}).L ??= {...L};
  return geomanReady??=import('@geoman-io/leaflet-geoman-free');
}
@Component({ selector: 'app-geozones', imports: [PrimeTemplate, FormsModule, ColorPicker, Tree, ButtonDirective, InputText, AppDialog], templateUrl: './geozones.html', styleUrls: ['../vehicles/vehicles.scss', './geozones.scss'] })
export class GeozonesPage {
  readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly canvas = viewChild.required<ElementRef<HTMLDivElement>>('map');
  private readonly dialog = viewChild.required<AppDialog>('deleteDialog');
  private readonly leaveDialog = viewChild.required<AppDialog>('leaveDialog');
  private readonly zoneTree = viewChild<Tree>('zoneTree');
  private leaveDecision?: (allowed:boolean)=>void;
  readonly pendingChanges = computed(()=>this.card()?.id===0 || this.dirty() || this.drawing() || (this.colorOpen() && '#'+this.draftColor()!==this.contourColor()));
  private readonly createDialog = viewChild.required<AppDialog>('createDialog');
  readonly newZoneName = signal('');
  readonly minZoom=signal<number|null>(null);
  readonly maxZoom=signal<number|null>(null);
  readonly validZoomRange=computed(()=>{
    const min=this.minZoom(),max=this.maxZoom();
    return [min,max].every(v=>v===null||(Number.isInteger(v)&&v>=0&&v<=19)) && (min===null||max===null||min<=max);
  });
  readonly renamingZone = signal(false);

  private readonly treeWidthStorageKey = 'tracknet.geozones.treeWidth';
  readonly treeWidth = signal(this.restoreTreeWidth());
  private restoreTreeWidth():number {
    try {
      const stored=localStorage.getItem(this.treeWidthStorageKey);
      const width=stored===null?NaN:Number(stored);
      return Number.isFinite(width)&&width>=10&&width<=60?width:20;
    } catch {return 20;}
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

  readonly rows = signal<{ id: number; name: string }[]>([]);
  readonly centralSearch = inject(TagSearchService);
  readonly search = this.centralSearch.geozoneQuery;
  readonly filtered = computed(() => {
    const rows=this.rows().filter(g => g.name.toLocaleLowerCase().includes(this.search().toLocaleLowerCase()));
    // Unsaved zones must stay visible even when the central search filters saved rows.
    return this.card()?.id===0 ? [{id:0,name:this.name()},...rows] : rows.map(row=>row.id===this.card()?.id?{...row,name:this.name()}:row);
  });
  readonly treeExpanded=signal(true);
  readonly treeNodes=computed<TreeNode[]>(()=>[{key:'root',label:'Геозони',icon:'pi pi-folder',expanded:this.treeExpanded(),selectable:false,children:this.filtered().map(row=>({key:String(row.id),label:row.name?.trim()||'[Без назви]',icon:'pi pi-expand',leaf:true,data:row.id,selectable:!this.busy()}))}]);
  readonly treeSelection=computed(()=>this.treeNodes()[0].children?.find(node=>node.data===this.card()?.id));
  selectNode(node:TreeNode):void{if(typeof node.data==='number'&&node.data!==this.card()?.id)void this.select(node.data).finally(()=>this.zoneTree()?.selection.set(this.treeSelection()??null));}
  readonly canEdit = computed(() => (this.auth.user()?.rights['map'] as { edit?: boolean })?.edit === true);
  readonly canDelete = computed(() => (this.auth.user()?.rights['map'] as { delete?: boolean })?.delete === true);
  readonly card = signal<Card | null>(null);
  readonly name = signal('');
  readonly shapes = signal<Shapes>({ type: 'FeatureCollection', features: [] });
  readonly drawing=signal(false);
  readonly selectedContour=signal<number|null>(null);
  readonly colorOpen=signal(false);
  readonly draftColor=signal('3388ff');
  readonly validDraftColor=computed(()=>/^[0-9a-f]{6}$/i.test(this.draftColor()));
  readonly contourColor=computed(()=>geozoneColor(this.shapes().features[this.selectedContour()??-1]?.properties));
  openColor():void{if(this.selectedContour()===null||!this.canEdit()||this.busy()||this.drawing())return;this.draftColor.set(this.contourColor().slice(1));this.colorOpen.update(v=>!v);}
  setDraftColor(value:string):void{this.draftColor.set(value.replace(/^#/,''));}
  applyColor():void{
    const index=this.selectedContour(),value='#'+this.draftColor();
    if(index===null||!this.canEdit()||this.busy()||this.drawing()||!/^#[0-9a-f]{6}$/i.test(value))return;
    const next=structuredClone(this.shapes()),feature=next.features[index];if(!feature)return;
    this.colorOpen.set(false);if(geozoneColor(feature.properties)===value)return;
    this.undoStack.update(stack=>[...stack.slice(-99),this.snapshot()]);this.redoStack.set([]);
    feature.properties={...feature.properties,color:value};this.shapes.set(next);this.updateDirty();this.render();
  }
  readonly undoStack=signal<EditorState[]>([]);
  readonly redoStack=signal<EditorState[]>([]);
  readonly showEditActions=computed(()=>!this.busy() && (this.pendingChanges() || (!this.drawing() && (this.undoStack().length>0 || this.redoStack().length>0))));
  private rebuilding=false;
  readonly dirty = signal(false);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly tileError = signal(false);
  private map?: L.Map;
  private layer?: L.FeatureGroup;
  private resize?: ResizeObserver;
  private disposed = false;
  constructor() {
    this.centralSearch.geozoneMode.set(true);
    this.destroyRef.onDestroy(()=>{this.centralSearch.geozoneMode.set(false);this.centralSearch.geozoneQuery.set('');});
    effect(()=>{
      const shapes=this.shapes(),selected=this.selectedContour(),preview=this.colorOpen()?'#'+this.draftColor():null;
      this.layer?.getLayers().forEach((layer,index)=>{
        if(!(layer instanceof L.Path))return;
        const color=index===selected&&preview&&/^#[0-9a-f]{6}$/i.test(preview)?preview:geozoneColor(shapes.features[index]?.properties);
        layer.setStyle({color,fillColor:color,weight:index===selected?5:3});
      });
    });
    effect(()=>this.updateColorControl());
    afterNextRender(() => { void this.initialize(); });
    const unload = (event: BeforeUnloadEvent) => { if (this.pendingChanges()) { event.preventDefault(); event.returnValue = ''; } };
    window.addEventListener('beforeunload', unload);
    this.destroyRef.onDestroy(() => { this.disposed = true; this.leaveDecision?.(false);this.leaveDecision=undefined; window.removeEventListener('beforeunload', unload); this.resize?.disconnect(); this.map?.remove(); });
  }
  private updateColorControl():void {
    const disabled=this.selectedContour()===null||this.busy()||this.drawing(),color=this.colorOpen()?'#'+this.draftColor():this.contourColor();
    const icon=this.canvas()?.nativeElement.querySelector<HTMLElement>('.geozone-color-icon');
    icon?.style.setProperty('--contour-color',color);
    const button=icon?.parentElement;
    button?.setAttribute('title',this.selectedContour()===null?'Оберіть контур на карті, щоб змінити колір':'Колір контуру');
    button?.classList.toggle('pm-disabled',disabled);button?.setAttribute('aria-disabled',String(disabled));button?.setAttribute('aria-label','Колір контуру');button?.setAttribute('role','button');
  }
  async confirmLeave():Promise<boolean> {
    if(this.busy()||this.leaveDecision)return false;
    if(!this.pendingChanges())return true;
    this.error.set('');this.leaveDialog().showModal();
    return new Promise<boolean>(resolve=>{this.leaveDecision=resolve;});
  }
  resolveLeave(allowed:boolean,event?:Event):void {
    if(this.busy()){event?.preventDefault();return;}
    this.leaveDialog().close();
    const resolve=this.leaveDecision;this.leaveDecision=undefined;resolve?.(allowed);
  }
  discardAndLeave():void {
    if(this.busy())return;
    this.cancelEdits();this.resolveLeave(true);
  }
  async saveAndLeave():Promise<void> {
    if(await this.save())this.resolveLeave(true);
  }
  private async initialize(): Promise<void> {
    try {await loadGeoman();} catch {this.error.set('Не вдалося завантажити редактор геозон. Оновіть сторінку.');return;}
    if(this.disposed)return;
    this.map = L.map(this.canvas().nativeElement, { fadeAnimation: false }).setView([50.45, 30.52], 12);
    this.layer = L.featureGroup().addTo(this.map);
    this.map.pm.setLang('ua');
    this.map.pm.Toolbar.createCustomControl({name:'contourColor',block:'edit',title:'Колір контуру',className:'geozone-color-icon',toggle:false,disableOtherButtons:false,disabled:false,onClick:()=>this.openColor()});
    this.map.pm.removeControls();
    this.map.pm.setGlobalOptions({layerGroup:this.layer,allowSelfIntersection:false});
    this.map.on('pm:create',event=>{
      if(!this.canEdit()||!this.card()||this.busy()||!(event.layer instanceof L.Polygon)){this.layer?.removeLayer(event.layer);event.layer.remove();return;}
      this.layer!.addLayer(event.layer);this.watchLayer(event.layer);this.syncShapes();this.selectedContour.set(this.shapes().features.length-1);
    });
    this.map.on('pm:remove',()=>{this.selectedContour.set(null);this.colorOpen.set(false);this.syncShapes();});
    this.map.on('pm:drawstart',()=>this.drawing.set(true));
    this.map.on('pm:drawend',()=>this.drawing.set(false));
    this.resize = new ResizeObserver(() => this.map?.invalidateSize({ pan: false })); this.resize.observe(this.canvas().nativeElement);
    try {
      const config = await firstValueFrom(this.http.get<{ tileUrl: string; attribution: string; attributionUrl: string }>('/api/monitoring/config').pipe(timeout(10000), takeUntilDestroyed(this.destroyRef)));
      if (this.disposed) return;
      if (config.tileUrl) {
        const link = document.createElement('a'); link.textContent = config.attribution;
        if (/^https?:\/\//.test(config.attributionUrl)) { link.href = config.attributionUrl; link.target = '_blank'; link.rel = 'noopener'; }
        L.tileLayer(config.tileUrl, { maxZoom: 19, attribution: link.outerHTML }).on('tileerror', () => this.tileError.set(true)).addTo(this.map);
      }
    } catch { this.tileError.set(true); }
    if (!this.disposed) await this.refresh();
  }
  private clear(): void { this.selectedContour.set(null);this.colorOpen.set(false); this.undoStack.set([]);this.redoStack.set([]); this.card.set(null); this.dirty.set(false); this.shapes.set({ type: 'FeatureCollection', features: [] }); this.cancelDrawing(); this.render(); }
  private parse(card: Card): void {
    const shapes = JSON.parse(card.shapes) as Shapes;
    if (shapes.type !== 'FeatureCollection' || !Array.isArray(shapes.features) || shapes.features.some(f => !['Polygon', 'MultiPolygon'].includes(f.geometry?.type))) throw new Error('Непідтримуваний формат геозони. Дані не змінено.');
    L.geoJSON(shapes); // Check Leaflet can read it before replacing the current editor state.
    this.selectedContour.set(null);this.colorOpen.set(false);this.undoStack.set([]);this.redoStack.set([]);this.card.set(card); this.name.set(card.name); this.shapes.set(shapes);this.selectedContour.set(shapes.features.length?0:null); this.dirty.set(false); this.cancelDrawing(); this.render(); this.fit();
  }
  async refresh(): Promise<void> {
    if (!await this.confirmLeave()) return;
    const id = this.card()?.id; this.busy.set(true); this.error.set(''); this.clear();
    try {
      this.rows.set(await firstValueFrom(this.http.get<{ id: number; name: string }[]>('/api/geozones').pipe(timeout(15000), takeUntilDestroyed(this.destroyRef))));
      if (id && this.rows().some(g => g.id === id)) this.parse(await this.read(id));
    } catch (error) { this.fail(error); }
    finally { this.busy.set(false); this.render(); }
  }
  openCreate():void {
    if(!this.canEdit()||this.busy())return;
    this.renamingZone.set(false);this.minZoom.set(null);this.maxZoom.set(null);this.newZoneName.set('');this.error.set('');this.createDialog().showModal();
  }
  openRename():void {
    if(!this.canEdit()||this.busy()||!this.card())return;
    this.renamingZone.set(true);this.minZoom.set(this.shapes().visibility?.minZoom??null);this.maxZoom.set(this.shapes().visibility?.maxZoom??null);this.newZoneName.set(this.name());this.error.set('');this.createDialog().showModal();
  }
  closeCreate(event?:Event):void {
    if(this.busy()){event?.preventDefault();return;}
    this.createDialog().close();
  }
  async createZone():Promise<void> {
    const name=this.newZoneName().trim();
    if(!this.canEdit()||this.busy()||!name||name.length>200||!this.validZoomRange())return;
    if(this.renamingZone()){
      if(!this.card())return;
      const next=this.withVisibility(this.shapes());
      if(name!==this.name()||JSON.stringify(next)!==JSON.stringify(this.shapes())){
        this.undoStack.update(stack=>[...stack.slice(-99),this.snapshot()]);this.redoStack.set([]);
        this.name.set(name);this.shapes.set(next);this.updateDirty();
      }
      this.createDialog().close();return;
    }
    if(!await this.confirmLeave())return;
    this.busy.set(true);this.error.set('');
    try {
      const draft=await this.read(0);
      this.parse({...draft,name,shapes:JSON.stringify(this.withVisibility(JSON.parse(draft.shapes)))});this.dirty.set(true);this.treeExpanded.set(true);this.createDialog().close();
    } catch(error){this.fail(error);}
    finally{this.busy.set(false);this.render();}
  }
  async select(id: number): Promise<void> {
    if (!await this.confirmLeave()) return;
    this.busy.set(true); this.error.set(''); this.clear();
    try { this.parse(await this.read(id));if(id===0)this.treeExpanded.set(true); } catch (error) { this.fail(error); }
    finally { this.busy.set(false); this.render(); }
  }
  private read(id: number): Promise<Card> { return firstValueFrom(this.http.get<Card>(`/api/geozones/${id}`).pipe(timeout(15000), takeUntilDestroyed(this.destroyRef))); }
  private withVisibility(shapes:Shapes):Shapes {
    const next=structuredClone(shapes);
    if(this.minZoom()===null&&this.maxZoom()===null)delete next.visibility;
    else next.visibility={minZoom:this.minZoom(),maxZoom:this.maxZoom()};
    return next;
  }
  private updateDirty():void {
    const card=this.card();
    this.dirty.set(!!card && (card.id===0 || this.name()!==card.name || JSON.stringify(this.shapes())!==JSON.stringify(JSON.parse(card.shapes))));
  }
  private snapshot():EditorState { return {shapes:structuredClone(this.shapes()),name:this.name()}; }
  rename(value: string): void {
    if(!this.canEdit()||this.busy()||value===this.name())return;
    this.undoStack.update(stack=>[...stack.slice(-99),this.snapshot()]);this.redoStack.set([]);
    this.name.set(value);this.updateDirty();
  }
  cancelDrawing():void {
    this.map?.pm.disableDraw();this.map?.pm.disableGlobalEditMode();this.map?.pm.disableGlobalRemovalMode();this.drawing.set(false);
  }
  private watchLayer(layer:L.Layer):void {
    layer.on('pm:edit',()=>this.syncShapes());
    layer.on('click',()=>{if(this.busy()||this.drawing()||this.map?.pm.globalRemovalModeEnabled())return;const index=this.layer?.getLayers().indexOf(layer)??-1;this.selectedContour.set(index>=0?index:null);this.colorOpen.set(false);});
  }
  private syncShapes():void {
    if(this.rebuilding||!this.layer||!this.canEdit()||!this.card()||this.busy())return;
    const next={...this.shapes(),features:(this.layer.toGeoJSON() as Shapes).features};
    if(JSON.stringify(next)===JSON.stringify(this.shapes()))return;
    this.redoStack.set([]);
    this.undoStack.update(stack=>[...stack.slice(-99),this.snapshot()]);
    this.shapes.set(next);this.updateDirty();
  }
  undo():void {
    if(!this.canEdit()||this.busy()||this.drawing())return;
    const previous=this.undoStack().at(-1);if(!previous)return;this.colorOpen.set(false);
    this.redoStack.update(stack=>[...stack,this.snapshot()]);
    const editing=this.map?.pm.globalEditModeEnabled(),removing=this.map?.pm.globalRemovalModeEnabled();
    this.undoStack.update(stack=>stack.slice(0,-1));this.shapes.set(previous.shapes);this.name.set(previous.name);this.render();
    this.dirty.set(this.name()!==this.card()?.name||JSON.stringify(previous.shapes)!==JSON.stringify(JSON.parse(this.card()!.shapes)));
    if(editing)this.map?.pm.enableGlobalEditMode();else if(removing)this.map?.pm.enableGlobalRemovalMode();
  }
  redo():void {
    if(!this.canEdit()||this.busy()||this.drawing())return;
    const next=this.redoStack().at(-1);if(!next)return;this.colorOpen.set(false);
    const editing=this.map?.pm.globalEditModeEnabled(),removing=this.map?.pm.globalRemovalModeEnabled();
    this.undoStack.update(stack=>[...stack,this.snapshot()]);this.redoStack.update(stack=>stack.slice(0,-1));this.shapes.set(next.shapes);this.name.set(next.name);this.render();
    this.dirty.set(this.name()!==this.card()?.name||JSON.stringify(next.shapes)!==JSON.stringify(JSON.parse(this.card()!.shapes)));
    if(editing)this.map?.pm.enableGlobalEditMode();else if(removing)this.map?.pm.enableGlobalRemovalMode();
  }
  cancelEdits():void {
    if(!this.canEdit()||this.busy()||!this.card())return;
    if(this.card()!.id===0)this.clear();else this.parse(this.card()!);
  }
  private render():void {
    if(!this.map||!this.layer)return;
    this.rebuilding=true;
    const selected=this.selectedContour();
    if(selected===null||!this.shapes().features[selected])this.selectedContour.set(this.shapes().features.length?0:null);
    this.cancelDrawing();this.map.pm.removeControls();this.layer.clearLayers();
    L.geoJSON(this.shapes(),{style:feature=>({color:geozoneColor(feature?.properties),fillColor:geozoneColor(feature?.properties),fillOpacity:0.2,weight:3}),onEachFeature:(_,layer)=>{this.watchLayer(layer);this.layer!.addLayer(layer);}});
    if(this.card()&&this.canEdit()&&!this.busy()){this.map.pm.addControls({
      position:'topleft',oneBlock:true,drawMarker:false,drawCircleMarker:false,drawPolyline:false,drawCircle:false,
      drawRectangle:true,drawPolygon:true,drawText:false,editMode:true,removalMode:true,dragMode:false,cutPolygon:false,rotateMode:false
    });
    for(const control of ['editMode','removalMode'])this.map.pm.Toolbar.changeActionsOfControl(control,[]);
    this.map.pm.Toolbar.changeActionsOfControl('drawPolygon',['finish','removeLastVertex']);
    this.map.pm.Toolbar.changeActionsOfControl('drawRectangle',[]);
    }
    this.rebuilding=false;this.updateColorControl();
  }
  fit(): void { const bounds = this.layer?.getBounds(); if (bounds?.isValid()) this.map?.fitBounds(bounds, { padding: [30, 30], maxZoom: 16, animate: false }); }
  async save(): Promise<boolean> {
    const card = this.card(); if (!card || !this.canEdit() || this.busy() || this.drawing() || this.colorOpen()) return false;
    this.busy.set(true); this.error.set(''); this.render();
    try {
      await this.csrf();
      const result = await firstValueFrom(this.http.put<{ id: number }>(`/api/geozones/${card.id}`, { name: this.name(), shapes: JSON.stringify(this.shapes()), version: card.version }).pipe(timeout(20000), takeUntilDestroyed(this.destroyRef)));
      this.dirty.set(false); this.parse(await this.read(result.id));
      this.rows.set(await firstValueFrom(this.http.get<{ id: number; name: string }[]>('/api/geozones').pipe(timeout(15000), takeUntilDestroyed(this.destroyRef))));
      return true;
    } catch (error) { this.fail(error);return false; }
    finally { this.busy.set(false); this.render(); }
  }
  confirmDelete(): void { if (this.card()?.id && !this.busy()) { this.error.set(''); this.dialog().showModal(); } }
  closeDelete(event?: Event): void { if (this.busy()) { event?.preventDefault(); return; } this.dialog().close(); }
  async remove(): Promise<void> {
    const card = this.card(); if (!card?.id || this.busy()) return;
    this.busy.set(true); this.error.set('');
    try {
      await this.csrf();
      await firstValueFrom(this.http.delete(`/api/geozones/${card.id}`, { headers: { 'If-Match': card.version } }).pipe(timeout(20000), takeUntilDestroyed(this.destroyRef)));
      this.rows.update(rows => rows.filter(g => g.id !== card.id)); this.clear(); this.dialog().close();
    } catch (error) { this.fail(error); }
    finally { this.busy.set(false); }
  }
  private csrf(): Promise<unknown> { return firstValueFrom(this.http.get('/api/auth/csrf').pipe(timeout(10000), takeUntilDestroyed(this.destroyRef))); }
  private fail(error: unknown): void {
    if (error instanceof HttpErrorResponse && [401, 403].includes(error.status)) { this.clear(); this.rows.set([]); this.busy.set(false); if (error.status === 401) void this.router.navigate(['/login']); }
    this.error.set(error instanceof HttpErrorResponse ? error.error?.message ?? (error.status === 403 ? 'Недостатньо прав для геозон.' : 'Не вдалося виконати дію. Оновіть геозону.') : error instanceof Error ? error.message : 'Не вдалося виконати дію.');
  }
  async logout(): Promise<void> { if (await this.confirmLeave()) { this.dirty.set(false); try { await this.auth.logout(); } catch (error) { this.fail(error); } } }
}
