import { detachConvertedTracks, endpoints, roadSections, releaseEdge, gpsEdgePoints, nearestRoadPoint, Waypoint, GpsTrack, TrackPoint, MatchResult } from './route-parts';
import { RouteHistoryDraft } from './route-history-draft';
import { HistoryCalendar } from '../monitoring/history-calendar';
import { FormsModule } from '@angular/forms';
import { Tree } from '@openng/optimus-ui/tree';
import { TreeSelect } from '@openng/optimus-ui/treeselect';
import { PrimeTemplate, TreeNode } from '@openng/optimus-ui/api';
import { TagSearchService } from '../home/tag-search.service';
import { InputText } from '@openng/optimus-ui/inputtext';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { AppDialog } from '../ui/app-dialog';
import { Component, DestroyRef, ElementRef, afterNextRender, computed, inject, signal, viewChild } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { firstValueFrom, timeout, Subscription, forkJoin } from 'rxjs';
import * as L from 'leaflet/dist/leaflet-src.esm.js';

import { AuthService } from '../auth/auth.service';

interface ImportVehicle {id:number;name:string;displayName?:string;licenseNo?:string|null;latestPosTime?:string|null}
interface ImportFleet {vehicles:ImportVehicle[];groups?:{id:number;name:string}[];memberships?:{vehicleId:number;groupId:number}[]}
interface Card { id: number; name: string; data: string; version: string }
interface RoadStep { name: string; type: string; modifier: string | null; exit: number | null; distance: number; duration: number }
interface RoadResult { legs?:number[][][]; coordinates: number[][]; distance: number; duration: number; steps: RoadStep[] }
interface RouteState {edge:number|null;name:string;points:Waypoint[];sources:GpsTrack[];finished:boolean;dirty:boolean;selected:number|null;showOriginal:boolean;showProcessed:boolean}
interface AddressResult { name: string; lat: number; lng: number }

@Component({ selector: 'app-saved-routes', imports: [TreeSelect, HistoryCalendar, FormsModule, Tree, PrimeTemplate, ButtonDirective, InputText, AppDialog], templateUrl: './saved-routes.html', styleUrls: ['../vehicles/vehicles.scss', '../geozones/geozones.scss', './saved-routes.scss'] })
export class SavedRoutesPage {
  private readonly historyDraft=inject(RouteHistoryDraft);
  readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly canvas = viewChild.required<ElementRef<HTMLDivElement>>('map');
  private readonly dialog = viewChild.required<AppDialog>('deleteDialog');

  private readonly treeWidthStorageKey = 'tracknet.savedRoutes.treeWidth';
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
  readonly centralSearch=inject(TagSearchService);
  readonly search=this.centralSearch.routeQuery;
  readonly filtered=computed(()=>{
    const rows=this.rows().filter(row=>row.name.toLocaleLowerCase().includes(this.search().toLocaleLowerCase())).map(row=>row.id===this.card()?.id?{...row,name:this.name()}:row);
    return this.card()?.id===0?[{id:0,name:this.name()},...rows]:rows;
  });
  readonly treeExpanded=signal(true);
  readonly routeExpanded=signal(true);
  readonly selectedTreeKey=signal<string|null>(null);
  readonly trackStops=computed(()=>{
    const stops:{start:TrackPoint;end:TrackPoint}[]=[];
    for(const part of this.track()?.tracks??[]){
      let start:TrackPoint|undefined,last:TrackPoint|undefined;
      const flush=()=>{if(start&&last&&Date.parse(last.time)-Date.parse(start.time)>=300000)stops.push({start,end:last});start=last=undefined;};
      for(const point of part){if(point.speed!==null&&point.speed<=4){start??=point;last=point;}else flush();}flush();
    }
    return stops;
  });
  readonly routePointNodes=computed<TreeNode[]>(()=>this.points().map((point,i)=>{
    const source=point.trackIndex===undefined?null:this.sources()[point.trackIndex];
    const location=source?endpoints(source)[0]:point.latLng;
    const key=`${this.card()?.id}:point-${i}`;
    const children:TreeNode[]=source?[{key:key+':start',label:'Старт',data:{...endpoints(source)[0],index:i},leaf:true},
      ...this.stopsFor(source).map((stop,n)=>({key:key+':stop-'+n,label:`Стоянка ${n+1} — ${this.pointTime(stop.start.time)}`,data:{lat:stop.start.latitude,lng:stop.start.longitude,index:i},leaf:true})),
      {key:key+':finish',label:'Фініш',data:{...endpoints(source)[1],index:i},leaf:true}]:[];
    return {key,label:source?`${i+1}. GPS — ${point.name||source.source.vehicleName} (${source.tracks.reduce((n,p)=>n+p.length,0)} точок)`:
      `${this.pointRole(i)} ${i+1} — ${point.name?.trim()|| (location?location.lat.toFixed(5)+', '+location.lng.toFixed(5):'без координат')}`,
      icon:source?'pi pi-car':'pi pi-map-marker',leaf:!source,children,selectable:!this.busy(),data:location?{...location,index:i}:undefined};
  }));
  private stopsFor(source:GpsTrack):{start:TrackPoint;end:TrackPoint}[]{
    const stops:{start:TrackPoint;end:TrackPoint}[]=[];
    for(const part of source.tracks){let start:TrackPoint|undefined,last:TrackPoint|undefined;
      const flush=()=>{if(start&&last&&Date.parse(last.time)-Date.parse(start.time)>=300000)stops.push({start,end:last});start=last=undefined;};
      for(const p of part){if(p.speed!==null&&p.speed<=4){start??=p;last=p;}else flush();}flush();
    }return stops;
  }
  private pointTime(value:string):string{return value.slice(0,19).replace('T',' ');}
  readonly treeNodes=computed<TreeNode[]>(()=>[{key:'root',label:'Маршрути',icon:'pi pi-folder',expanded:this.treeExpanded(),selectable:false,children:this.filtered().map(row=>({key:String(row.id),label:row.name?.trim()||'[Без назви]',icon:'pi pi-directions',leaf:row.id===this.card()?.id&&!this.routePointNodes().length,expanded:row.id===this.card()?.id&&this.routeExpanded(),children:row.id===this.card()?.id?this.routePointNodes():[],data:row.id,selectable:!this.busy()}))}]);
  readonly treeSelection=computed(()=>this.routePointNodes().find(node=>node.key===this.selectedTreeKey())??this.treeNodes()[0].children?.find(node=>node.data===this.card()?.id));
  private readonly routeTree=viewChild<Tree>('routeTree');
  private pointHighlight?:L.CircleMarker;
  private readonly pointMarkers=new Map<number,L.Marker>();
  private updatePointSelection():void{for(const [index,marker] of this.pointMarkers)marker.getElement()?.classList.toggle('route-point-selected',index===this.selectedPoint());}
  selectNode(node:TreeNode):void{
    if(this.busy()||this.matching())return;
    if(this.selectedEdge()!==null){this.selectedEdge.set(null);this.render();}
    if(typeof node.data==='number'){
      if(node.data!==this.card()?.id)void this.select(node.data).finally(()=>this.routeTree()?.selection.set(this.treeSelection()??null));
      else {this.selectedTreeKey.set(null);this.routeExpanded.set(true);}
    }else if(node.data && Number.isInteger(node.data.index)){
      this.selectedTreeKey.set(`${this.card()?.id}:point-${node.data.index}`);this.selectedPoint.set(node.data.index);this.pointMode.set(null);
      this.updatePointSelection();
      this.pointHighlight?.remove();
      const label=document.createElement('span');label.textContent=node.label??'';
      this.pointHighlight=L.circleMarker([node.data.lat,node.data.lng],{radius:11,color:'#d33',weight:3,fillOpacity:0.2,className:'route-tree-focus',bubblingMouseEvents:false}).bindTooltip(label).addTo(this.map!);
      this.map?.setView([node.data.lat,node.data.lng],Math.max(16,this.map.getZoom()),{animate:false});this.pointHighlight.openTooltip();
    }
  }
  expandNode(node:TreeNode,expanded:boolean):void{
    if(node.key==='root'){this.treeExpanded.set(expanded);return;}
    if(node.data===this.card()?.id)this.routeExpanded.set(expanded);
    else if(expanded)this.selectNode(node);
  }
  private readonly nameDialog=viewChild.required<AppDialog>('nameDialog');
  readonly draftName=signal('');
  openRename():void{if(!this.canEdit()||this.busy()||!this.card())return;this.draftName.set(this.name());this.nameDialog().showModal();}
  applyName():void{const value=this.draftName().trim();if(!this.canEdit()||this.busy()||!value||value.length>200)return;this.rename(value);this.nameDialog().close();}
  closeName():void{this.nameDialog().close();}

  readonly canEdit = computed(() => (this.auth.user()?.rights['map'] as { edit?: boolean })?.edit === true);
  readonly canDelete = computed(() => (this.auth.user()?.rights['map'] as { delete?: boolean })?.delete === true);
  readonly card = signal<Card | null>(null);
  readonly name = signal('');
  readonly points = signal<Waypoint[]>([]);
  readonly pointMode=signal<'start'|'via'|'finish'|null>(null);
  readonly finished=signal(false);
  readonly sources=signal<GpsTrack[]>([]);
  readonly track=computed(()=>{const i=this.selectedPoint();const source=i===null?undefined:this.points()[i]?.trackIndex;return source===undefined?null:this.sources()[source];});
  private setTrack(track:GpsTrack):void{const i=this.selectedPoint();const source=i===null?undefined:this.points()[i]?.trackIndex;if(source!==undefined)this.sources.update(items=>items.map((v,n)=>n===source?track:v));}
  readonly pointNameOpen=signal(false);
  readonly toggle=(value:boolean)=>!value;
  readonly toolsOpen=signal(false);readonly searchOpen=signal(false);
  readonly roadParts=signal<RoadResult[]>([]);
  readonly snapTarget=computed(()=>{
    const index=this.selectedPoint();if(index===null)return null;
    const point=this.points()[index];if(!point?.latLng)return null;
    const lines:number[][][]=[];
    if(point.roadToNext && point.roadToNext.geometryKind!=='gps')lines.push(point.roadToNext.coordinates);
    const previous=this.points()[index-1];if(previous?.roadToNext&&previous.roadToNext.geometryKind!=='gps'&&!previous.breakAfter)lines.push(previous.roadToNext.coordinates);
    roadSections(this.points(),this.sources()).forEach((section,i)=>{if(section.indices.includes(index)&&this.roadParts()[i])lines.push(this.roadParts()[i].coordinates);});
    return nearestRoadPoint(point.latLng,lines);
  });
  snapSelected():void{
    const index=this.selectedPoint(),target=this.snapTarget();
    if(!this.canEdit()||this.busy()||this.matching()||this.routing()||index===null||!target)return;
    if(target.distance<.01){this.optimizationMessage.set('Точка вже на лінії OSRM.');return;}
    this.remember();this.points.update(points=>this.releaseAdjacent(points,index).map((point,i)=>i===index?{...point,latLng:target.point}:point));
    this.pointMode.set(null);this.changed();this.optimizationMessage.set('Точку прив’язано до лінії OSRM. Зміщення: '+this.distance(target.distance)+'.');
  }
  readonly displayRoad=computed(()=>{
    const parts=[...this.roadParts(),...this.points().flatMap(p=>p.roadToNext?[p.roadToNext]:[])];
    return parts.length?{distance:parts.reduce((n,p)=>n+p.distance,0),steps:parts.flatMap(p=>p.steps)}:null;
  });
  readonly optimizationMessage=signal('');
  toggleTools():void{this.toolsOpen.update(v=>!v);this.searchOpen.set(false);}
  toggleSearch():void{this.searchOpen.update(v=>!v);this.toolsOpen.set(false);}
  async optimize():Promise<void>{
    if(!this.canEdit()||this.busy()||this.matching())return;
    const sections=roadSections(this.points(),this.sources()).filter(s=>s.points.length>2);
    if(!sections.length){this.optimizationMessage.set('Немає зайвих ручних точок. GPS-трек можна обробити у властивостях його частини.');return;}
    this.busy.set(true);this.optimizationMessage.set('Перевіряємо, чи можна прибрати опорні точки без зміни шляху…');
    try{
      await this.csrf();const remove=new Set<number>();
      for(const section of sections){
        const result=await firstValueFrom(this.http.post<{keptIndices:number[];removed:number}>('/api/routing/optimize',{points:section.points}).pipe(timeout(125000),takeUntilDestroyed(this.destroyRef)));
        section.indices.forEach((index,i)=>{if(index!==null&&!result.keptIndices.includes(i))remove.add(index);});
      }
      if(remove.size){this.remember();this.points.update(items=>items.filter((_,i)=>!remove.has(i)));this.selectedPoint.set(null);this.selectedEdge.set(null);this.changed();}
      this.optimizationMessage.set(remove.size?`Прибрано опорних точок: ${remove.size}. Шлях перевірено через OSRM. Зміну можна скасувати через Undo.`:'Усі опорні точки потрібні для збереження поточного шляху.');
    }catch(error){this.fail(error);this.optimizationMessage.set('Оптимізацію не застосовано.');}
    finally{this.busy.set(false);this.render();}
  }
  readonly selectedLabel=computed(()=>this.selectedPoint()===null?'Маршрут':this.routePointNodes()[this.selectedPoint()!]?.label??'Маршрут');
  readonly insertBefore=signal(false);
  addBefore():void{if(this.canEdit()&&!this.busy()&&!this.matching()){this.insertBefore.set(true);this.pointMode.set('via');}}
  addAfter():void{if(this.canEdit()&&!this.busy()&&!this.matching()){this.insertBefore.set(false);this.pointMode.set(this.pointMode()?null:'via');}}
  async convertTrack():Promise<void>{
    const index=this.selectedPoint(),track=this.track();if(index===null||!track||!this.canEdit()||this.busy()||this.matching())return;
    const sourceIndex=this.points()[index].trackIndex!;this.busy.set(true);this.optimizationMessage.set('Перевіряємо GPS-шлях через OSRM…');
    try{
      await this.csrf();
      const result=await firstValueFrom(this.http.post<{points:Waypoint[];originalPoints:number;rawSections:number}>('/api/routing/optimize-track',{track}).pipe(timeout(125000),takeUntilDestroyed(this.destroyRef)));
      if(this.points().length-1+result.points.length>500)throw Error('Забагато опорних точок; скоротіть GPS-ділянку.');
      const converted=result.points.map(p=>({...p,originSourceIndex:sourceIndex,...(p.gpsToNext?{gpsToNext:{...p.gpsToNext,sourceIndex}}:{})}));
      const points=[...this.points()];points.splice(index,1,...converted);const detached=detachConvertedTracks(points,this.sources());
      if(detached.items.length>500)throw Error('Для збереження точного шляху потрібно більше 500 точок. Скоротіть GPS-ділянку.');
      const convertedCount=detached.items.length-this.points().length+1;
      this.remember();this.points.set(detached.items);this.sources.set(detached.sources);this.selectedPoint.set(index);this.pointMode.set(null);this.showOriginal.set(false);this.changed();
      this.optimizationMessage.set('GPS-точок: '+result.originalPoints+' → опорних: '+convertedCount+'. Ділянок зі збереженими редагованими GPS-точками: '+result.rawSections+'. Допуск порівняння: 20 м.');
    }catch(error){this.fail(error);this.optimizationMessage.set('Перетворення не застосовано. Оригінал збережено.');}
    finally{this.busy.set(false);this.render();}
  }
  private releaseAdjacent(points:Waypoint[],index:number):Waypoint[]{return points.map((p,i)=>i===index||i===index-1?releaseEdge(p):p);}
  readonly selectedGpsEdge=computed(()=>{const i=this.selectedPoint();return i===null?undefined:this.points()[i]?.gpsToNext;});
  expandGpsEdge():void{
    const i=this.selectedPoint(),edge=this.selectedGpsEdge();if(i===null||!edge||!this.canEdit()||this.busy()||this.matching())return;
    const count=edge.toIndex-edge.fromIndex;
    if(this.points().length+count-1>500){this.error.set('Ділянка містить забагато точок для редактора (ліміт 500). Оригінальна геометрія залишається збереженою.');return;}
    const source=this.sources()[edge.sourceIndex].tracks[edge.segmentIndex],next=[...this.points()];this.remember();
    next.splice(i,1,...source.slice(edge.fromIndex,edge.toIndex).map((p,n)=>({latLng:{lat:p.latitude,lng:p.longitude},originSourceIndex:edge.sourceIndex,gpsToNext:{...edge,fromIndex:edge.fromIndex+n,toIndex:edge.fromIndex+n+1}})));
    this.points.set(next);this.changed();
  }

  selectPart(index:number):void{const node=this.routePointNodes()[index];if(node)this.selectNode(node);}
  removeSelected():void{const i=this.selectedPoint();if(i!==null)this.removePoint(i);}

  readonly trackPointCount=computed(()=>this.track()?.tracks.reduce((n,part)=>n+part.length,0)??0);
  readonly showStops=signal(true);
  readonly showOriginal=signal(true);readonly showProcessed=signal(true);
  readonly matching=signal(false);readonly matchingError=signal('');readonly toleranceMeters=signal(5);
  readonly matchConfidence=computed(()=>{const segments=this.track()?.processed?.segments??[];return segments.length?Math.round(Math.min(...segments.map(s=>s.confidence))*100):0;});
  private matchingRequest?:Subscription;private matchingGeneration=0;
  cancelMatching():void{++this.matchingGeneration;this.matchingRequest?.unsubscribe();this.matching.set(false);}
  async matchTrack():Promise<void>{
    const track=this.track(),tolerance=this.toleranceMeters();
    if(!track||!this.canEdit()||this.busy()||this.matching())return;
    if(!Number.isFinite(tolerance)||tolerance<0||tolerance>100){this.matchingError.set('Точність має бути від 0 до 100 метрів.');return;}
    this.cancelMatching();const generation=this.matchingGeneration;this.matching.set(true);this.matchingError.set('');
    try{
      await this.csrf();if(generation!==this.matchingGeneration||this.disposed)return;
      const {processed,...original}=track;
      this.matchingRequest=this.http.post<MatchResult>('/api/routing/match',{track:original,toleranceMeters:tolerance}).pipe(timeout(135000),takeUntilDestroyed(this.destroyRef)).subscribe({
        next:result=>{if(generation!==this.matchingGeneration||this.track()!==track)return;this.remember();this.setTrack({...track,processed:result});this.showProcessed.set(true);this.dirty.set(true);this.matching.set(false);this.render();},
        error:error=>{if(generation!==this.matchingGeneration)return;this.matching.set(false);if(error instanceof HttpErrorResponse&&[401,403,404].includes(error.status)){this.fail(error);if(error.status===404)this.clear();return;}this.matchingError.set(error instanceof HttpErrorResponse?error.error?.message??'OSRM недоступний. Оригінал не змінено.':'Зіставлення не завершено. Оригінал не змінено.');}
      });
    }catch{if(generation===this.matchingGeneration){this.matching.set(false);this.matchingError.set('Не вдалося почати зіставлення.');}}
  }
  toggleOriginal():void{this.showOriginal.update(v=>!v);this.render();}
  toggleProcessed():void{this.showProcessed.update(v=>!v);this.render();}
  removeProcessed():void{const track=this.track();if(!track?.processed||!this.canEdit()||this.busy()||this.matching())return;this.remember();const {processed,...original}=track;this.setTrack(original);this.dirty.set(true);this.showOriginal.set(true);this.render();}

  private readonly importDialog=viewChild.required<AppDialog>('importDialog');
  readonly importVehicles=signal<ImportVehicle[]>([]);
  readonly importVehicle=signal<number|null>(null);
  readonly importFleet=signal<ImportFleet>({vehicles:[]});

  readonly importNodes=computed<TreeNode[]>(()=>{
    const fleet=this.importFleet();

    const leaf=(v:ImportVehicle,prefix:string):TreeNode & {searchText:string}=>({key:prefix+v.id,label:v.displayName?.trim()||v.name?.trim()||v.licenseNo?.trim()||'[Без назви]',searchText:[v.displayName,v.name,v.licenseNo].filter(Boolean).join(' '),icon:'pi pi-car',data:v.id,leaf:true});
    const assigned=new Set<number>(),nodes:TreeNode[]=[];
    for(const group of fleet.groups??[]){
      const ids=new Set((fleet.memberships??[]).filter(m=>m.groupId===group.id).map(m=>m.vehicleId));
      const members=this.importVehicles().filter(v=>ids.has(v.id));members.forEach(v=>assigned.add(v.id));
      const children=members.map(v=>leaf(v,'g'+group.id+':'));
      if(children.length)nodes.push({key:'g'+group.id,label:group.name,icon:'pi pi-folder',selectable:false,expanded:false,children});
    }
    const direct=this.importVehicles().filter(v=>!assigned.has(v.id)).map(v=>leaf(v,'direct:'));
    if(direct.length)nodes.push({key:'direct',label:'Без групи',icon:'pi pi-folder',selectable:false,expanded:false,children:direct});
    return nodes;
  });
  readonly importSelection=computed(()=>this.importNodes().flatMap(n=>n.children??[]).find(n=>n.data===this.importVehicle())??null);
  chooseImportNode(node:TreeNode):void{if(!this.importBusy()&&typeof node.data==='number')this.changeImportVehicle(node.data);}

  readonly importName=signal('');
  readonly importFrom=signal('');readonly importTo=signal('');
  readonly importTimes=signal({start:'00:00',end:'23:59'});
  readonly importBusy=signal(false);readonly importError=signal('');
  changeImportVehicle(id:number|null):void{
    if(id===null){this.importVehicle.set(null);return;}
    if(!this.importVehicles().some(v=>v.id===id))return;
    this.importVehicle.set(id);const vehicle=this.importVehicles().find(v=>v.id===id);
    const date=(vehicle?.latestPosTime??new Date().toISOString()).slice(0,10);
    this.importFrom.set(date);this.importTo.set(date);this.importName.set(vehicle?.name??'');
  }
  async openImport():Promise<void>{
    if(!this.canEdit()||this.busy()||this.matching())return;
    this.importError.set('');this.importFleet.set({vehicles:[]});this.importVehicle.set(null);this.importVehicles.set([]);this.importDialog().showModal();this.importBusy.set(true);
    try{const result=await firstValueFrom(this.http.get<ImportFleet>('/api/monitoring').pipe(timeout(20000),takeUntilDestroyed(this.destroyRef)));this.importVehicles.set(result.vehicles);this.importFleet.set(result);}
    catch{this.importError.set('Не вдалося отримати доступний транспорт.');}
    finally{this.importBusy.set(false);}
  }
  closeImport(event?:Event):void{if(this.importBusy()){event?.preventDefault();return;}this.importDialog().close();}
  async importTrack():Promise<void>{
    const id=this.importVehicle(),name=this.importName().trim(),from=this.importFrom(),to=this.importTo(),times=this.importTimes();
    if(!this.canEdit()||this.busy()||this.importBusy()||id===null||!name||name.length>200)return;
    if(!from||!to||from>to||(from===to&&times.start>times.end)){this.importError.set('Перевірте початок і кінець періоду.');return;}
    if(!this.card()&&!await this.confirmLeave())return;
    this.importBusy.set(true);this.busy.set(true);this.importError.set('');
    try{
      const history=await firstValueFrom(this.http.get<{tracks:TrackPoint[][];invalidPointCount:number;gapCount:number}>(`/api/monitoring/vehicles/${id}/history`,{params:{from,to,fromTime:times.start,toTime:times.end}}).pipe(timeout(45000),takeUntilDestroyed(this.destroyRef)));
      if(!history.tracks.some(part=>part.length)){this.importError.set('За цей період немає придатних GPS-точок.');return;}
      if(this.points().length>=500||this.sources().length>=50||[...this.sources().flatMap(source=>source.tracks),...history.tracks].reduce((total,part)=>total+part.length,0)>100000){this.importError.set('Маршрут підтримує до 500 частин, 50 GPS-ділянок і 100 000 вихідних GPS-точок.');return;}
      const draft=this.card()??await this.read(0);
      const track:GpsTrack={kind:'gps-track',tracks:history.tracks,invalidPointCount:history.invalidPointCount,gapCount:history.gapCount,source:{vehicleId:id,vehicleName:this.importVehicles().find(v=>v.id===id)?.name??'',from,to,fromTime:times.start,toTime:times.end}};
      if(!this.card())this.parse({...draft,name,data:'[]'});
      this.remember();const sourceIndex=this.sources().length;this.sources.update(items=>[...items,track]);
      const index=this.selectedPoint()===null?this.points().length:this.selectedPoint()!+1;
      const next=[...this.points()];if(index>0)next[index-1]=releaseEdge(next[index-1]);next.splice(index,0,{latLng:null,trackIndex:sourceIndex,name});this.points.set(next);this.selectedPoint.set(index);
      this.pointMode.set(null);this.changed();this.treeExpanded.set(true);this.importDialog().close();this.fit();
    }catch(error){this.importError.set(error instanceof HttpErrorResponse?error.error?.message??'Не вдалося завантажити історію.':'Не вдалося створити маршрут із треку.');}
    finally{this.importBusy.set(false);this.busy.set(false);this.render();}
  }
  choosePoint(mode:'start'|'via'|'finish'):void{if(this.canEdit()&&!this.busy())this.pointMode.set(mode);}
  private placePoint(lat:number,lng:number,name='',manual=false):void{
    if(!this.canEdit()||this.busy()||this.matching()||!this.card())return;
    if(this.points().length>=500){this.error.set('Підтримується до 500 частин маршруту.');return;}
    this.remember();const next=[...this.points()],index=this.selectedPoint()===null?(this.insertBefore()?0:next.length):this.selectedPoint()!+(this.insertBefore()?0:1);
    if(index>0)next[index-1]={...releaseEdge(next[index-1]),manualToNext:manual};next.splice(index,0,{latLng:{lat,lng},name,options:{},...(index===0&&next.length?{manualToNext:manual}:{})});this.insertBefore.set(false);this.selectedEdge.set(null);this.points.set(next);this.selectedPoint.set(index);this.finished.set(next.length>1);this.changed();
  }
  pointRole(index:number):string{return index===0?'Старт':index===this.points().length-1?'Фініш':'Проміжна точка';}
  toggleStops():void{this.showStops.update(v=>!v);this.render();}

  readonly selectedEdge=signal<number|null>(null);
  edgeEnds(index:number):[{lat:number;lng:number},{lat:number;lng:number}]|null{
    const a=this.points()[index],b=this.points()[index+1];if(!a||!b||a.breakAfter)return null;
    const start=a.trackIndex===undefined?a.latLng:endpoints(this.sources()[a.trackIndex])[1];
    const end=b.trackIndex===undefined?b.latLng:endpoints(this.sources()[b.trackIndex])[0];
    return start&&end?[start,end]:null;
  }
  closeEdge():void{this.selectedEdge.set(null);this.render();}
  selectEdge(index:number):void{
    if(this.busy()||this.matching()||!this.edgeEnds(index))return;
    this.selectedEdge.set(index);this.selectedPoint.set(index);this.pointMode.set(null);this.render();
  }
  setEdgeMode(manual:boolean):void{
    const i=this.selectedEdge();if(i===null||!this.edgeEnds(i)||!this.canEdit()||this.busy()||this.matching()||!!this.points()[i].manualToNext===manual)return;
    this.remember();this.points.update(points=>points.map((p,n)=>n===i?{...releaseEdge(p),manualToNext:manual}:p));this.changed();
  }
  insertEdgePoint(index:number,lat:number,lng:number):void{
    if(!this.canEdit()||this.busy()||this.matching()||!this.edgeEnds(index)||this.points().length>=500){this.render();return;}
    this.remember();const next=[...this.points()],manual=!!next[index].manualToNext;
    next[index]=releaseEdge(next[index]);next.splice(index+1,0,{latLng:{lat,lng},manualToNext:manual});
    this.points.set(next);this.selectedPoint.set(index+1);this.selectedEdge.set(index);this.changed();
  }
  private drawEdge(index:number,coordinates:number[][],className:string,manual=false):void{
    if(!this.layer||coordinates.length<2)return;
    const selected=this.selectedEdge()===index;
    L.polyline(coordinates.map(p=>[p[1],p[0]]),{color:selected?'#d36b16':'#315f9d',weight:selected?6:5,dashArray:manual?'8 6':undefined,bubblingMouseEvents:false,className}).on('click',()=>this.selectEdge(index)).addTo(this.layer);
    if(selected&&this.canEdit()&&!this.busy()&&!this.matching()&&this.points().length<500){
      const lengths=coordinates.slice(1).map((p,i)=>L.latLng(p[1],p[0]).distanceTo(L.latLng(coordinates[i][1],coordinates[i][0])));
      let remaining=lengths.reduce((a,b)=>a+b,0)/2,k=0;while(k<lengths.length-1&&remaining>lengths[k])remaining-=lengths[k++];
      const a=coordinates[k],b=coordinates[k+1],t=lengths[k]?remaining/lengths[k]:0;
      const marker=L.marker([a[1]+t*(b[1]-a[1]),a[0]+t*(b[0]-a[0])],{draggable:true,bubblingMouseEvents:false,title:'Перетягніть, щоб додати точку',icon:L.divIcon({className:'route-edge-insert',html:'+',iconSize:[24,24],iconAnchor:[12,12]})}).addTo(this.layer);
      marker.on('dragend',()=>{const p=marker.getLatLng().wrap();this.insertEdgePoint(index,p.lat,p.lng);});
    }
  }
  readonly selectedPoint = signal<number | null>(null);
  readonly undoStack=signal<RouteState[]>([]);
  readonly redoStack=signal<RouteState[]>([]);
  readonly showEditActions=computed(()=>this.dirty()||this.undoStack().length>0||this.redoStack().length>0);
  private snapshot():RouteState{return {edge:this.selectedEdge(),name:this.name(),points:this.points(),sources:this.sources(),finished:this.finished(),dirty:this.dirty(),selected:this.selectedPoint(),showOriginal:this.showOriginal(),showProcessed:this.showProcessed()};}
  private remember():void{this.undoStack.update(stack=>[...stack.slice(-99),this.snapshot()]);this.redoStack.set([]);}
  private restore(state:RouteState):void{
    this.cancelMatching();this.matchingError.set('');this.resetAddresses();this.pointHighlight?.remove();
    this.showOriginal.set(state.showOriginal);this.showProcessed.set(state.showProcessed);this.name.set(state.name);this.points.set(state.points);this.sources.set(state.sources);this.finished.set(state.finished);this.dirty.set(state.dirty);
    this.selectedEdge.set(state.edge);this.pointMode.set(null);this.selectedPoint.set(state.selected);this.selectedTreeKey.set(state.selected===null?null:`${this.card()?.id}:point-${state.selected}`);this.error.set('');
    this.queueRouting();this.render();
  }
  undo():void{
    if(!this.canEdit()||this.busy()||this.matching())return;
    const previous=this.undoStack().at(-1);if(!previous)return;
    this.redoStack.update(stack=>[...stack,this.snapshot()]);this.undoStack.update(stack=>stack.slice(0,-1));this.restore(previous);
  }
  redo():void{
    if(!this.canEdit()||this.busy()||this.matching())return;
    const next=this.redoStack().at(-1);if(!next)return;
    this.undoStack.update(stack=>[...stack,this.snapshot()]);this.redoStack.update(stack=>stack.slice(0,-1));this.restore(next);
  }
  async cancelEdits():Promise<void>{
    if(!this.canEdit()||this.busy()||this.matching()||!this.dirty()||!await this.confirmLeave())return;
    const card=this.card();if(card?.id)this.parse(await this.read(card.id));else this.clear();
  }
  readonly dirty = signal(false);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly tileError = signal(false);
  readonly road = signal<RoadResult | null>(null);
  readonly routing = signal(false);
  readonly routingError = signal('');
  readonly addressQuery = signal('');
  readonly addresses = signal<AddressResult[]>([]);
  readonly addressSearching = signal(false);
  readonly addressSearched = signal(false);
  readonly addressError = signal('');
  private addressVersion = 0;
  private addressRequest?: Subscription;
  private addressPreview?: L.CircleMarker;
  private routingVersion = 0;
  private routingTimer?: ReturnType<typeof setTimeout>;
  private routingRequest?: Subscription;
  private map?: L.Map;
  private layer?: L.FeatureGroup;


  private resize?: ResizeObserver;
  private disposed = false;
  constructor() {
    this.centralSearch.routeMode.set(true);
    this.destroyRef.onDestroy(()=>{this.centralSearch.routeMode.set(false);this.centralSearch.routeQuery.set('');});
    afterNextRender(() => { void this.initialize(); });
    const unload = (event: BeforeUnloadEvent) => { if (this.dirty()) { event.preventDefault(); event.returnValue = ''; } };
    window.addEventListener('beforeunload', unload);
    this.destroyRef.onDestroy(() => { this.disposed = true; this.cancelMatching();this.resetRoad(); this.resetAddresses(); window.removeEventListener('beforeunload', unload); this.resize?.disconnect(); this.map?.remove(); });
  }
  private readonly leaveDialog=viewChild.required<AppDialog>('leaveDialog');
  private leaveDecision?: (allowed:boolean)=>void;
  async confirmLeave():Promise<boolean>{
    if(this.busy()||this.matching()||this.leaveDecision)return false;
    if(!this.dirty())return true;
    this.leaveDialog().showModal();return new Promise(resolve=>this.leaveDecision=resolve);
  }
  resolveLeave(allowed:boolean,event?:Event):void{if(this.busy()){event?.preventDefault();return;}this.leaveDialog().close();const resolve=this.leaveDecision;this.leaveDecision=undefined;resolve?.(allowed);}
  discardAndLeave():void{if(this.busy())return;this.dirty.set(false);this.resolveLeave(true);}
  async saveAndLeave():Promise<void>{if(await this.save())this.resolveLeave(true);}
  private async initialize(): Promise<void> {
    this.map = L.map(this.canvas().nativeElement, { fadeAnimation: false }).setView([50.45, 30.52], 12);
    this.layer = L.featureGroup().addTo(this.map);
    this.map.on('click', e => {
      if(!this.pointMode())return;
      const p=e.latlng.wrap();this.placePoint(p.lat,p.lng,'',!!e.originalEvent.shiftKey);
    });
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
    if (!this.disposed) {
      await this.refresh();
      const track=this.historyDraft.track;
      this.historyDraft.track=null;
      if(track&&this.canEdit()&&!this.disposed){
        this.busy.set(true);
        try{
          const draft=await this.read(0);
          this.parse({...draft,name:track.source.vehicleName.slice(0,200),data:JSON.stringify({kind:'composed-route',sources:[track],items:[{latLng:null,trackIndex:0,name:track.source.vehicleName}]})});
          this.pointMode.set(null);this.dirty.set(true);this.treeExpanded.set(true);
        }catch(error){this.fail(error);}
        finally{this.busy.set(false);this.render();}
      }
    }
  }
  private clear(): void {this.selectedEdge.set(null);this.undoStack.set([]);this.redoStack.set([]);this.selectedTreeKey.set(null);this.pointHighlight?.remove();this.cancelMatching();this.matchingError.set(''); this.sources.set([]);this.pointMode.set(null);this.finished.set(false); this.resetRoad(); this.resetAddresses(); this.addressQuery.set(''); this.card.set(null); this.dirty.set(false); this.points.set([]); this.selectedPoint.set(null); this.render(); }
  private parse(card: Card): void {
    this.undoStack.set([]);this.redoStack.set([]);
    this.selectedTreeKey.set(null);this.selectedPoint.set(null);this.pointHighlight?.remove();this.routeExpanded.set(true);
    this.cancelMatching();this.matchingError.set('');this.showOriginal.set(true);this.showProcessed.set(true);
    this.resetAddresses(); this.addressQuery.set('');
    const parsed=card.data===''?[]:JSON.parse(card.data);
    const sources:GpsTrack[]=parsed?.kind==='gps-track'?[parsed]:parsed?.kind==='composed-route'?parsed.sources:[];
    const points:Waypoint[]=parsed?.kind==='gps-track'?[{latLng:null,trackIndex:0}]:parsed?.kind==='composed-route'?parsed.items:parsed;
    if(!Array.isArray(points)||!Array.isArray(sources)||points.some(p=>!p||p.trackIndex!==undefined&&(!Number.isInteger(p.trackIndex)||!sources[p.trackIndex])||p.latLng!==null&&(!Number.isFinite(p.latLng?.lat)||!Number.isFinite(p.latLng?.lng))))throw Error('Непідтримуваний формат маршруту.');
    sources.forEach(source=>endpoints(source));
    this.sources.set(sources);this.finished.set(points.length>=2);this.pointMode.set(card.id===0?'via':null);this.card.set(card);this.name.set(card.name);this.points.set(points);this.dirty.set(false);this.selectedPoint.set(points.length?0:null);this.queueRouting();this.render();this.fit();
  }
  async refresh(): Promise<void> {
    if (!await this.confirmLeave()) return;
    const id = this.card()?.id; this.busy.set(true); this.error.set(''); this.clear();
    try {
      this.rows.set(await firstValueFrom(this.http.get<{ id: number; name: string }[]>('/api/saved-routes').pipe(timeout(15000), takeUntilDestroyed(this.destroyRef))));
      if (id && this.rows().some(g => g.id === id)) this.parse(await this.read(id));
    } catch (error) { this.fail(error); }
    finally { this.busy.set(false); this.render(); }
  }
  async select(id: number): Promise<void> {
    if (!await this.confirmLeave()) return;
    this.busy.set(true); this.error.set(''); this.clear();
    try { this.parse(await this.read(id));if(id===0){this.treeExpanded.set(true);this.dirty.set(true);} } catch (error) { this.fail(error); }
    finally { this.busy.set(false); this.render(); }
  }
  private read(id: number): Promise<Card> { return firstValueFrom(this.http.get<Card>(`/api/saved-routes/${id}`).pipe(timeout(15000), takeUntilDestroyed(this.destroyRef))); }
  private resetAddresses(): void {
    ++this.addressVersion; this.addressRequest?.unsubscribe(); this.addresses.set([]); this.addressSearching.set(false);
    this.addressSearched.set(false); this.addressError.set(''); this.addressPreview?.remove(); this.addressPreview = undefined;
  }
  updateAddressQuery(value: string): void { this.resetAddresses(); this.addressQuery.set(value); }
  async findAddresses(): Promise<void> {
    if (!this.card() || this.busy()) return;
    this.resetAddresses();
    const query = this.addressQuery().trim();
    if (query.length < 2 || query.length > 200) { this.addressError.set('Вкажіть адресу від 2 до 200 символів.'); return; }
    const version = this.addressVersion; this.addressSearching.set(true);
    try {
      await this.csrf();
      if (this.disposed || version !== this.addressVersion) return;
      this.addressRequest = this.http.post<AddressResult[]>('/api/geocoding/search', { query }).pipe(timeout(20000), takeUntilDestroyed(this.destroyRef)).subscribe({
        next: results => { if (version !== this.addressVersion) return; this.addresses.set(results); this.addressSearching.set(false); this.addressSearched.set(true); },
        error: error => this.addressFailed(error, version)
      });
    } catch (error) { this.addressFailed(error, version); }
  }
  private addressFailed(error: unknown, version: number): void {
    if (this.disposed || version !== this.addressVersion) return;
    this.addressSearching.set(false);
    if (error instanceof HttpErrorResponse && [401, 403].includes(error.status)) { this.fail(error); return; }
    this.addressError.set(error instanceof HttpErrorResponse ? error.error?.message ?? 'Не вдалося знайти адресу. Спробуйте ще раз.' : 'Пошук не завершено. Спробуйте ще раз.');
  }
  showAddress(address: AddressResult): void {
    if (!this.map || this.busy()) return;
    this.addressPreview?.remove();
    const label = document.createElement('span'); label.textContent = address.name;
    this.addressPreview = L.circleMarker([address.lat, address.lng], { radius: 9, color: '#c47800', fillOpacity: 0.5 }).bindTooltip(label).addTo(this.map);
    this.map.setView([address.lat, address.lng], 16, { animate: false });
  }
  addAddress(address: AddressResult): void {
    this.placePoint(address.lat,address.lng,address.name);this.resetAddresses();this.addressQuery.set('');this.fit();
  }
  rename(value: string): void { if (!this.busy() && this.canEdit() && value!==this.name()) { this.remember();this.name.set(value); this.dirty.set(true); } }
  private changed(): void { this.selectedTreeKey.set(this.selectedPoint()===null?null:`${this.card()?.id}:point-${this.selectedPoint()}`);this.pointHighlight?.remove(); this.dirty.set(true); this.error.set(''); this.queueRouting(); this.render(); }
  setPointName(index: number, name: string): void {
    if (!this.canEdit() || this.busy() || this.matching()) return;
    if(this.points()[index]?.name===name)return;
    this.remember();
    this.points.update(points => points.map((p, i) => i === index ? { ...p, name } : p)); this.dirty.set(true); this.render();
  }
  setCoordinate(index: number, key: 'lat' | 'lng', input: HTMLInputElement): void {
    const value = input.valueAsNumber, limit = key === 'lat' ? 90 : 180;
    if (!this.canEdit() || this.busy() || this.matching()) return;
    if (!Number.isFinite(value) || Math.abs(value) > limit) {
      input.value = String(this.points()[index].latLng?.[key] ?? ''); this.error.set('Некоректна координата. Попереднє значення збережено.'); return;
    }
    if(this.points()[index].latLng?.[key]===value)return;
    this.remember();
    this.points.update(points => this.releaseAdjacent(points,index).map((p, i) => i === index ? { ...p, latLng: { ...(p.latLng ?? { lat: 0, lng: 0 }), [key]: value } } : p)); this.changed();
  }
  movePoint(index: number, delta: number): void {
    if (!this.canEdit() || this.busy() || this.matching() || !this.points()[index] || index + delta < 0 || index + delta >= this.points().length) return;
    this.remember();
    const points = this.releaseAdjacent(this.releaseAdjacent(this.points(),index),index+delta); [points[index], points[index + delta]] = [points[index + delta], points[index]];
    if(points.length)points[points.length-1]={...points[points.length-1],manualToNext:false};this.selectedEdge.set(null);this.points.set(points); this.selectedPoint.set(index + delta); this.changed();
  }
  removePoint(index: number): void {
    if (!this.canEdit() || this.busy() || this.matching() || !this.points()[index]) return;
    this.remember();
    if(index===this.points().length-1)this.finished.set(false);
    this.points.update(points => {const next=this.releaseAdjacent(points,index);if(index>0&&points[index].breakAfter)next[index-1]={...next[index-1],breakAfter:true};const result=next.filter((_,i)=>i!==index);if(result.length)result[result.length-1]={...result[result.length-1],manualToNext:false};return result;}); this.selectedPoint.set(null);this.selectedEdge.set(null); this.changed();
  }
  private render(): void {
    this.layer?.clearLayers();this.pointMarkers.clear(); if (!this.layer) return;
    this.points().forEach((item,index)=>{
      if(item.trackIndex===undefined)return;const track=this.sources()[item.trackIndex];
      const select=()=>this.selectPart(index);
      for(const part of track.tracks)if(part.length>1)L.polyline(part.map(p=>[p.latitude,p.longitude]),{color:'#315f9d',weight:4,className:'gps-route-track',smoothFactor:0,bubblingMouseEvents:false}).on('click',select).addTo(this.layer!);
      if(this.showProcessed()&&track.processed)for(const segment of track.processed.segments)L.polyline(segment.coordinates.map(p=>[p[1],p[0]]),{color:'#e96b10',weight:4,dashArray:'8 5',className:'matched-route-track',smoothFactor:0,bubblingMouseEvents:false}).on('click',select).addTo(this.layer!);
      for(const [n,point] of endpoints(track).entries())L.circleMarker([point.lat,point.lng],{radius:8,color:n===0?'#238636':'#d33',bubblingMouseEvents:false,className:'gps-route-endpoint'}).bindTooltip(`${index+1}. GPS — ${n===0?'Старт':'Фініш'}`).on('click',select).addTo(this.layer!);
      if(this.showStops())for(const stop of this.stopsFor(track))L.circleMarker([stop.start.latitude,stop.start.longitude],{radius:6,color:'#c47800',bubblingMouseEvents:false,className:'gps-route-stop'}).bindTooltip(`Стоянка: ${stop.start.time}`).on('click',select).addTo(this.layer!);
    });
    this.points().forEach((point,index)=>{
      const raw=gpsEdgePoints(point,this.sources());
      if(raw.length>1)L.polyline(raw.map(p=>[p.lat,p.lng]),{color:'#315f9d',weight:4,className:'retained-gps-edge',bubblingMouseEvents:false}).on('click',()=>this.selectPart(index)).addTo(this.layer!);
      if(point.roadToNext)this.drawEdge(index,point.roadToNext.coordinates,point.roadToNext.geometryKind==='gps'?'retained-gps-edge':'verified-road-edge');
      const ends=this.edgeEnds(index);if(point.manualToNext&&ends)this.drawEdge(index,ends.map(p=>[p.lng,p.lat]),'manual-route-edge',true);
    });
    if(this.showOriginal())this.sources().forEach((source,index)=>{
      if(this.points().some(p=>p.trackIndex===index)||!this.points().some(p=>p['originSourceIndex']===index))return;
      for(const part of source.tracks)if(part.length>1)L.polyline(part.map(p=>[p.latitude,p.longitude]),{color:'#888',weight:3,dashArray:'4 6',interactive:false,className:'archived-gps-track'}).addTo(this.layer!);
    });
    const road = this.road();
    roadSections(this.points(),this.sources()).forEach((section,n)=>{
      const part=this.roadParts()[n];if(!part)return;
      // Resolve whole GPS part boundaries to the connecting edge index.
      const edgeIndex=(j:number)=>section.indices[j]??this.points().findIndex(p=>p.trackIndex!==undefined&&endpoints(this.sources()[p.trackIndex])[1].lat===section.points[j].lat&&endpoints(this.sources()[p.trackIndex])[1].lng===section.points[j].lng);
      if(part.legs?.length===section.points.length-1)part.legs.forEach((line,j)=>this.drawEdge(edgeIndex(j),line,'road-route'));
      else L.polyline(part.coordinates.map(p=>[p[1],p[0]]),{color:'#315f9d',weight:5,bubblingMouseEvents:false,className:'road-route'}).on('click',e=>{
        let best=Infinity,index=-1;
        for(let j=0;j<section.points.length-1;j++){const a=section.points[j],b=section.points[j+1];const distance=nearestRoadPoint(e.latlng,[[[a.lng,a.lat],[b.lng,b.lat]]])?.distance??Infinity;if(distance<best){best=distance;index=edgeIndex(j);}}
        this.selectEdge(index);
      }).addTo(this.layer!);
    });
    // Do not connect across legacy placeholders with no coordinates.
    let segment: L.LatLngExpression[] = [];
    const line = () => { if (!road && segment.length > 1) L.polyline(segment, { color: '#315f9d', weight: 3, dashArray: '6 6', interactive: false }).addTo(this.layer!); segment = []; };
    this.points().forEach((point, index) => {
      if(index>0&&(this.points()[index-1].manualToNext||this.points()[index-1].gpsToNext||this.points()[index-1].roadToNext||this.points()[index-1].breakAfter))line();
      if (!point.latLng) { line(); return; }
      const { lat, lng } = point.latLng; segment.push([lat, lng]);
      const marker = L.marker([lat, lng], { bubblingMouseEvents:false, draggable: this.canEdit() && !this.busy() && !this.matching(), title: `${this.pointRole(index)} ${index + 1}`, icon: L.divIcon({ className: 'route-point'+(this.selectedPoint()===index?' route-point-selected':''), html: String(index + 1), iconSize: [24, 24], iconAnchor: [12, 12] }) }).addTo(this.layer!);
      const label = document.createElement('span'); label.textContent = point.name || `${this.pointRole(index)} ${index + 1}`; marker.bindTooltip(label);
      this.pointMarkers.set(index,marker);
      marker.on('click', () => this.selectPart(index));
      marker.on('dragend', () => {
        if (!this.canEdit() || this.busy()) { this.render(); return; }
        const p = marker.getLatLng().wrap();
        this.remember();
        this.selectedPoint.set(index);
        this.points.update(points => this.releaseAdjacent(points,index).map((v, i) => i === index ? { ...v, latLng: { ...v.latLng, lat: p.lat, lng: p.lng } } : v)); this.changed();
      });
    }); line();
  }
  fit(): void { const bounds = this.layer?.getBounds(); if (bounds?.isValid()) this.map?.fitBounds(bounds, { padding: [30, 30], maxZoom: 16, animate: false }); }
  private resetRoad(): void {
    ++this.routingVersion; clearTimeout(this.routingTimer); this.routingRequest?.unsubscribe();
    this.road.set(null);this.roadParts.set([]); this.routing.set(false); this.routingError.set('');
  }
  private queueRouting(): void {
    this.resetRoad();
    if (roadSections(this.points(),this.sources()).length) this.routingTimer = setTimeout(() => void this.calculate(), 400);
  }
  async calculate(): Promise<void> {
    this.resetRoad();this.render();const sections=roadSections(this.points(),this.sources());if(!sections.length)return;
    const version=this.routingVersion;this.routing.set(true);
    try{
      await this.csrf();if(this.disposed||version!==this.routingVersion)return;
      this.routingRequest=forkJoin(sections.map(s=>this.http.post<RoadResult>('/api/routing/route',{points:s.points}))).pipe(timeout(45000),takeUntilDestroyed(this.destroyRef)).subscribe({
        next:parts=>{if(version!==this.routingVersion)return;this.roadParts.set(parts);this.road.set({coordinates:[],distance:parts.reduce((n,p)=>n+p.distance,0),duration:parts.reduce((n,p)=>n+p.duration,0),steps:parts.flatMap(p=>p.steps)});this.routing.set(false);this.render();},
        error:error=>this.routingFailed(error,version)
      });
    }catch(error){this.routingFailed(error,version);}
  }
  private routingFailed(error: unknown, version: number): void {
    if (version !== this.routingVersion || this.disposed) return;
    this.routing.set(false); this.road.set(null);
    if (error instanceof HttpErrorResponse && [401, 403].includes(error.status)) { this.fail(error); return; }
    this.routingError.set(error instanceof HttpErrorResponse ? error.error?.message ?? 'Не вдалося розрахувати маршрут. Спробуйте ще раз.' : 'Розрахунок не завершено. Спробуйте ще раз.');
    this.render();
  }
  distance(meters: number): string { return meters >= 1000 ? (meters / 1000).toLocaleString('uk-UA', { maximumFractionDigits: 1 }) + ' км' : Math.round(meters) + ' м'; }
  duration(seconds: number): string { const minutes = Math.max(1, Math.round(seconds / 60)); return minutes >= 60 ? Math.floor(minutes / 60) + ' год ' + minutes % 60 + ' хв' : minutes + ' хв'; }
  instruction(step: RoadStep): string {
    const types: Record<string, string> = { depart: 'Початок руху', arrive: 'Прибуття', turn: 'Поворот', 'new name': 'Продовжуйте рух', continue: 'Продовжуйте рух', merge: 'Приєднання до дороги', 'on ramp': 'Виїзд на дорогу', 'off ramp': 'З’їзд', fork: 'Розгалуження', 'end of road': 'Кінець дороги', roundabout: 'Круговий рух', rotary: 'Круговий рух', 'exit roundabout': 'Виїзд із кола', 'exit rotary': 'Виїзд із кола', 'roundabout turn': 'Поворот на колі', 'use lane': 'Оберіть смугу', notification: 'Продовжуйте рух' };
    const modifiers: Record<string, string> = { left: 'ліворуч', right: 'праворуч', 'slight left': 'плавно ліворуч', 'slight right': 'плавно праворуч', 'sharp left': 'різко ліворуч', 'sharp right': 'різко праворуч', straight: 'прямо', uturn: 'розворот' };
    return [types[step.type] ?? 'Продовжуйте рух', modifiers[step.modifier ?? ''], step.exit ? `виїзд ${step.exit}` : '', step.name].filter(Boolean).join(' — ');
  }
  async save(): Promise<boolean> {
    const card = this.card(); if (!card || !this.canEdit() || this.busy() || this.matching()) return false;
    this.busy.set(true); this.error.set(''); this.render();
    try {
      await this.csrf();
      const result = await firstValueFrom(this.http.put<{ id: number }>(`/api/saved-routes/${card.id}`, { name: this.name(), data: JSON.stringify((this.sources().length||this.points().some(p=>p.roadToNext||p.gpsToNext||p.breakAfter||p.manualToNext))?{kind:'composed-route',items:this.points(),sources:this.sources()}:this.points()), version: card.version }).pipe(timeout(20000), takeUntilDestroyed(this.destroyRef)));
      this.dirty.set(false); this.parse(await this.read(result.id));
      this.rows.set(await firstValueFrom(this.http.get<{ id: number; name: string }[]>('/api/saved-routes').pipe(timeout(15000), takeUntilDestroyed(this.destroyRef))));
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
      await firstValueFrom(this.http.delete(`/api/saved-routes/${card.id}`, { headers: { 'If-Match': card.version } }).pipe(timeout(20000), takeUntilDestroyed(this.destroyRef)));
      this.rows.update(rows => rows.filter(g => g.id !== card.id)); this.clear(); this.dialog().close();
    } catch (error) { this.fail(error); }
    finally { this.busy.set(false); }
  }
  private csrf(): Promise<unknown> { return firstValueFrom(this.http.get('/api/auth/csrf').pipe(timeout(10000), takeUntilDestroyed(this.destroyRef))); }
  private fail(error: unknown): void {
    if (error instanceof HttpErrorResponse && [401, 403].includes(error.status)) { this.clear(); this.rows.set([]); this.busy.set(false); if (error.status === 401) void this.router.navigate(['/login']); }
    this.error.set(error instanceof HttpErrorResponse ? error.error?.message ?? (error.status === 403 ? 'Недостатньо прав для маршрутів.' : 'Не вдалося виконати дію. Оновіть маршрут.') : error instanceof Error ? error.message : 'Не вдалося виконати дію.');
  }
  async logout(): Promise<void> { if (await this.confirmLeave()) { this.dirty.set(false); try { await this.auth.logout(); } catch (error) { this.fail(error); } } }
}
