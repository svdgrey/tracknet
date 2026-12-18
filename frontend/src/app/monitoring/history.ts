import { FormsModule } from '@angular/forms';
import { TabsModule } from '@openng/optimus-ui/tabs';
import { Checkbox } from '@openng/optimus-ui/checkbox';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { Component, DestroyRef, ElementRef, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subject, firstValueFrom, takeUntil, timeout } from 'rxjs';
import { HistoryCalendar } from './history-calendar';
import { Router } from '@angular/router';
import { AuthService } from '../auth/auth.service';
import { RouteHistoryDraft } from '../saved-routes/route-history-draft';
import * as L from 'leaflet/dist/leaflet-src.esm.js';

interface Coordinate { time: string; latitude: number; longitude: number; speed: number | null }
interface Trip { id: number; begin: string; end: string; endedWithStop: boolean; durationSeconds: number; stopBeforeSeconds: number | null; estimatedStopBeforeSeconds?: number | null; distanceMeters: number; points: Coordinate[] }
interface Result { pointCount: number; invalidPointCount: number; gapCount: number; distanceMeters: number; trips: Trip[]; tracks: Coordinate[][] }

@Component({ selector: 'app-history', imports:[ButtonDirective, Checkbox, TabsModule, FormsModule, HistoryCalendar], templateUrl: './history.html', styleUrl: './history.scss',host:{'[style.width.px]':'width()'} })
export class HistoryPanel {
  private readonly auth=inject(AuthService);
  private readonly router=inject(Router);
  private readonly routeDraft=inject(RouteHistoryDraft);
  readonly canCreateRoute=computed(()=>(this.auth.user()?.rights['routes'] as {edit?:boolean})?.edit===true);
  readonly openingRoute=signal(false);
  async createRoute():Promise<void>{
    const result=this.result(),tracks=this.paths().filter(part=>part.length);
    if(!this.canCreateRoute()||this.loading()||this.openingRoute()||!result||!tracks.length)return;
    if(tracks.reduce((count,part)=>count+part.length,0)>100000){this.error.set('Для маршруту оберіть не більше 100 000 GPS-точок. Скоротіть період або виберіть окремі поїздки.');return;}
    const from=this.mode()==='day'?this.day():this.from(),to=this.mode()==='day'?from:this.to();
    const times=this.timeEnabled()?(this.mode()==='day'?this.dayTimes():this.periodTimes()):{start:'00:00',end:'23:59'};
    this.routeDraft.track={kind:'gps-track',tracks:structuredClone(tracks),source:{vehicleId:this.vehicle().id,vehicleName:this.vehicle().displayName?.trim()||this.vehicle().name,from,to,fromTime:times.start,toTime:times.end},invalidPointCount:this.full()?result.invalidPointCount:0,gapCount:this.full()?result.gapCount:0};
    this.openingRoute.set(true);
    try{if(!await this.router.navigate(['/saved-routes']))this.routeDraft.track=null;}
    catch{this.routeDraft.track=null;this.error.set('Не вдалося відкрити редактор маршруту.');}
    finally{this.openingRoute.set(false);}
  }
  readonly map = input.required<L.Map>();
  readonly vehicle = input.required<{ id: number; name: string; displayName?:string; latestPosTime: string | null }>();
  readonly closed = output<void>();
  readonly accessLost = output<void>();
  readonly loadingStarted = output<void>();
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  private readonly cancel = new Subject<void>();
  private generation = 0;
  private layer?: L.LayerGroup;
  private readonly endpoints = new Map<number, L.Marker>();
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly selectedEndpoint = signal<number | null>(null);
  private readonly vehicleId = computed(() => this.vehicle().id);
  readonly mode = signal<'day' | 'period'>('day');
  readonly day = signal('');
  readonly timeEnabled=signal(this.restoreTimeEnabled());
  private restoreTimeEnabled():boolean {
    try {return localStorage.getItem('tracknet.monitoring.historyTimeEnabled')!=='false';} catch {return true;}
  }
  toggleTime(enabled:boolean):void {
    this.timeEnabled.set(enabled);
    try {localStorage.setItem('tracknet.monitoring.historyTimeEnabled',String(enabled));} catch { /* Optional browser preference. */ }
    void this.load();
  }
  readonly dayTimes=signal({start:'00:00',end:'23:59'});
  readonly periodTimes=signal({start:'00:00',end:'23:59'});
  changeTimes(value:{start:string;end:string}):void{(this.mode()==='day'?this.dayTimes:this.periodTimes).set(value);void this.load();}
  private readonly widthStorageKey = 'tracknet.monitoring.historyWidth';
  readonly width = signal(this.restoreWidth());
  private restoreWidth():number {
    try {
      const stored=localStorage.getItem(this.widthStorageKey);
      const width=stored===null?NaN:Number(stored);
      return Number.isFinite(width)&&width>=300?width:430;
    } catch {return 430;}
  }
  private saveWidth():void {
    try {localStorage.setItem(this.widthStorageKey,String(this.width()));} catch { /* Resizing works even when storage is unavailable. */ }
  }
  private resizeStart?:{x:number;width:number;target:HTMLElement};
  resize(event:PointerEvent):void {
    if(event.button!==0)return;event.preventDefault();
    const target=event.currentTarget as HTMLElement;target.setPointerCapture(event.pointerId);
    this.resizeStart={x:event.clientX,width:Math.min(this.width(),innerWidth),target};
  }
  resizeMove(event:PointerEvent):void {if(this.resizeStart)this.setWidth(this.resizeStart.width+this.resizeStart.x-event.clientX);}
  resizeEnd():void {if(this.resizeStart)this.saveWidth();this.resizeStart=undefined;}
  resizeKey(event:KeyboardEvent):void {
    if(!['ArrowLeft','ArrowRight','Home','End'].includes(event.key))return;event.preventDefault();
    this.setWidth(event.key==='Home'?300:event.key==='End'?innerWidth:this.width()+(event.key==='ArrowLeft'?20:-20));this.saveWidth();
  }
  private setWidth(width:number):void {this.width.set(Math.max(Math.min(300,innerWidth),Math.min(innerWidth,width)));}
  readonly from = signal('');
  readonly to = signal('');
  readonly loading = signal(false);
  readonly error = signal('');
  readonly result = signal<Result | null>(null);
  readonly expandedDays = signal<string[]>([]);
  private addressQueue = { generation: 0, times: [] as string[], pending: new Set<string>(), active: 0 };
  private readonly weekday = new Intl.DateTimeFormat('ru', { weekday: 'long', timeZone: 'UTC' });
  dayLabel(date: string): string { return `${date.slice(8,10)}.${date.slice(5,7)}.${date.slice(0,4)} (${this.weekday.format(new Date(date+'T00:00:00Z'))})`; }
  dayKey(event: KeyboardEvent, date: string): void {
    if(event.target===event.currentTarget && ['Enter',' '].includes(event.key)) {
      event.preventDefault();this.expandDay(date,!this.expandedDays().includes(date));
    }
  }
  expandDay(date: string, open: boolean): void {
    if(this.expandedDays().includes(date)===open)return;
    this.expandedDays.update(days => open ? [...new Set([...days,date])] : days.filter(day=>day!==date));
    if(open) this.loadAddresses(this.days().find(day=>day.date===date)?.trips ?? []);
  }
  readonly addresses = signal<Record<string,string | null>>({});
  readonly full = signal(true);
  readonly checked = signal<number[]>([]);
  readonly days = computed(() => {
    const groups = new Map<string, Trip[]>();
    for (const trip of this.result()?.trips ?? []) { const day = trip.end.slice(0, 10); if (!groups.has(day)) groups.set(day, []); groups.get(day)!.push(trip); }
    return [...groups].reverse().map(([date, trips]) => ({ date, trips: [...trips].reverse() }));
  });
  private readonly visibleTrips = computed(() => {
    const ids = new Set(this.checked());
    return (this.result()?.trips ?? []).filter(t => ids.has(t.id));
  });
  // Number in API time order, independently of the reverse day grouping in the panel.
  readonly endpointNumbers = computed(() => {
    const numbers = new Map<number, number>();
    for (const trip of this.visibleTrips()) {
      numbers.set(this.endpointKey(trip, false), numbers.size + 1);
      numbers.set(this.endpointKey(trip, true), numbers.size + 1);
    }
    return numbers;
  });
  readonly paths = computed(() => this.full() ? this.result()?.tracks ?? [] : this.visibleTrips().map(t => t.points));
  constructor() {
    effect(() => {
      this.vehicleId();
      const vehicle = untracked(this.vehicle), map = this.map();
      this.clear(); this.layer?.remove(); this.layer = L.layerGroup().addTo(map);
      const now = new Date();
      const date = vehicle.latestPosTime?.slice(0, 10) ?? `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
      this.day.set(date);this.to.set(date);
      const start=new Date(date+'T00:00:00Z');start.setUTCDate(start.getUTCDate()-7);this.from.set(start.toISOString().slice(0,10));
      untracked(()=>{void this.load();});
    });
    effect(onCleanup => {
      const map = this.map();
      this.draw(this.paths(), this.visibleTrips());
      untracked(() => {
        const selected = this.selectedEndpoint();
        if (selected != null) this.selectEndpoint(this.endpoints.has(selected) ? selected : null);
      });
      const layout = () => this.layoutEndpoints(map);
      layout();
      map.on('zoomend', layout);
      const resize = new ResizeObserver(() => {
        const key = this.selectedEndpoint();
        if (key != null) this.centerEndpoint(key);
      });
      resize.observe(this.host.nativeElement);
      resize.observe(map.getContainer());
      onCleanup(() => { map.off('zoomend', layout); resize.disconnect(); });
    });
    this.destroyRef.onDestroy(() => { ++this.generation; this.cancel.next(); this.cancel.complete(); this.layer?.remove(); });
  }
  clear(): void { ++this.generation; this.cancel.next(); this.loading.set(false); this.result.set(null); this.addresses.set({}); this.expandedDays.set([]); this.addressQueue={generation:this.generation,times:[],pending:new Set<string>(),active:0}; this.error.set(''); this.layer?.clearLayers(); }
  changeMode(mode: 'day' | 'period'): void { if(this.mode()===mode)return;this.mode.set(mode);void this.load(); }
  changeRange(value:{from:string;to:string}):void {this.from.set(value.from);this.to.set(value.to);void this.load();}
  changeDate(field: 'day'|'from' | 'to', value: string): void { this[field].set(value);void this.load(); }
  tabKey(event:KeyboardEvent):void {if(['ArrowLeft','ArrowRight','Home','End'].includes(event.key)){event.preventDefault();this.changeMode(event.key==='Home'?'day':event.key==='End'?'period':this.mode()==='day'?'period':'day');(event.currentTarget as HTMLElement).parentElement?.querySelector<HTMLElement>(`[data-mode="${this.mode()}"]`)?.focus();}}
  async load(event?: Event): Promise<void> {
    this.loadingStarted.emit();
    event?.preventDefault(); this.clear(); this.selectedEndpoint.set(null); const generation = this.generation;
    const from = this.mode()==='day'?this.day():this.from(), to = this.mode() === 'day' ? from : this.to(), id = this.vehicle().id;
    const times=this.timeEnabled()?(this.mode()==='day'?this.dayTimes:this.periodTimes)():{start:'00:00',end:'23:59'};
    const validTime=(value:string)=>/^([01]\d|2[0-3]):[0-5]\d$/.test(value);
    if (!from || !to || to < from || !validTime(times.start)||!validTime(times.end)||(from===to&&times.end<times.start)) { this.error.set('Перевірте початок і кінець періоду.'); return; }
    this.loading.set(true);
    try {
      const value = await firstValueFrom(this.http.get<Result>(`/api/monitoring/vehicles/${id}/history`, { params: { from, to, ...(times.start==='00:00'&&times.end==='23:59'?{}:{fromTime:times.start,toTime:times.end}) } }).pipe(timeout(40000), takeUntil(this.cancel), takeUntilDestroyed(this.destroyRef)));
      if (generation !== this.generation) return;
      this.full.set(true); this.checked.set(value.trips.map(t => t.id)); this.result.set(value); this.fitPaths(value.tracks);
      const first=this.days()[0]; if(first) this.expandDay(first.date,true);
    } catch (error) {
      if (generation !== this.generation) return;
      this.error.set(error instanceof HttpErrorResponse ? error.error?.message ?? (error.status === 403 ? 'Недостатньо прав для перегляду історії.' : error.status === 404 ? 'Транспорт більше недоступний.' : 'Не вдалося завантажити історію. Повторіть спробу.') : 'Не вдалося завантажити історію. Повторіть спробу.');
      if (error instanceof HttpErrorResponse && [401, 403, 404].includes(error.status)) this.accessLost.emit();
    } finally { if (generation === this.generation) this.loading.set(false); }
  }
  toggle(trip: Trip): void { this.full.set(false); this.checked.update(ids => ids.includes(trip.id) ? ids.filter(id => id !== trip.id) : [...ids, trip.id]); }
  private loadAddresses(trips:Trip[]):void {
    const queue=this.addressQueue;
    for(const trip of trips) for(const point of [trip.points[0],trip.points.at(-1)]) {
      if(!point || this.addresses()[point.time] != null || queue.pending.has(point.time))continue;
      queue.pending.add(point.time);queue.times.push(point.time);
    }
    const id=this.vehicle().id;
    const worker=async()=>{
      queue.active++;
      try {
        while(queue.generation===this.generation && queue.times.length){
          const time=queue.times.shift()!;
          const visible=this.days().some(day=>this.expandedDays().includes(day.date) && day.trips.some(trip=>trip.points[0]?.time===time || trip.points.at(-1)?.time===time));
          if(!visible){queue.pending.delete(time);continue;}
          try {
            const value=await firstValueFrom(this.http.get<{address:string|null}>(`/api/monitoring/vehicles/${id}/history/address`,{params:{time}}).pipe(timeout(40000),takeUntil(this.cancel),takeUntilDestroyed(this.destroyRef)));
            if(queue.generation!==this.generation)return;
            this.addresses.update(values=>({...values,[time]:value.address}));
          } catch(error) {
            if(queue.generation!==this.generation)return;
            if(error instanceof HttpErrorResponse && [401,403,404].includes(error.status)){
              this.clear();this.error.set('Транспорт або історія більше недоступні.');this.accessLost.emit();return;
            }
            this.addresses.update(values=>({...values,[time]:null}));
          } finally {queue.pending.delete(time);}
        }
      } finally {queue.active--;}
    };
    while(queue.active<2 && queue.times.length)void worker();
  }
  dayChecked(trips:Trip[]):boolean {return trips.length>0 && trips.every(t=>this.checked().includes(t.id));}
  toggleDay(trips:Trip[]):void {const remove=this.dayChecked(trips);this.full.set(false);this.checked.update(ids=>{const next=new Set(ids);for(const trip of trips)if(remove)next.delete(trip.id);else next.add(trip.id);return [...next];});}
  // The key stays with the selected event when earlier trips are unchecked.
  endpointKey(trip: Trip, end: boolean): number { return trip.id * 2 - (end ? 0 : 1); }
  private selectEndpoint(key: number | null): void {
    const old = this.selectedEndpoint();
    if (old != null) {
      const marker = this.endpoints.get(old);
      marker?.getElement()?.classList.remove('selected');
      marker?.setZIndexOffset(1000);
    }
    this.selectedEndpoint.set(key);
    if (key != null) {
      const marker = this.endpoints.get(key);
      marker?.getElement()?.classList.add('selected');
      marker?.setZIndexOffset(3000);
    }
  }
  focusEndpoint(trip: Trip, end: boolean): void {
    const key = this.endpointKey(trip, end);
    this.selectEndpoint(key);
    this.centerEndpoint(key);
    this.endpoints.get(key)?.openPopup();
  }
  private visibleMap(): L.Bounds {
    const rect = this.map().getContainer().getBoundingClientRect();
    const panel = this.host.nativeElement.getBoundingClientRect();
    const left = Math.max(0, rect.left), top = Math.max(0, rect.top);
    const right = Math.min(innerWidth, rect.right), bottom = Math.min(innerHeight, rect.bottom);
    const edge = panel.top < bottom && panel.bottom > top ? Math.min(panel.left, right) : right;
    return L.bounds([left - rect.left, top - rect.top], [Math.max(left, edge) - rect.left, bottom - rect.top]);
  }
  private centerEndpoint(key: number): void {
    const marker = this.endpoints.get(key);
    const visible = this.visibleMap();
    if (!marker || visible.getSize().x <= 0) return;
    const map = this.map();
    map.panBy(map.latLngToContainerPoint(marker.getLatLng()).subtract(visible.getCenter()), { animate: false });
  }
  mileage(metres:number):string {return metres<1000?`${metres} м`:`${Number((metres/1000).toFixed(1))} км`;}
  focus(trip: Trip): void { this.fitPaths([trip.points]); }
  duration(seconds: number | null): string { return seconds === null ? 'невідомо' : `${Math.floor(seconds / 3600)} год ${Math.floor(seconds % 3600 / 60)} хв`; }
  km(metres: number): string { return (metres / 1000).toFixed(2) + ' км'; }
  fit(): void { this.fitPaths(this.paths()); }
  private fitPaths(paths: Coordinate[][]): void {
    const bounds = L.latLngBounds([]);
    for (const points of paths) for (const p of points) bounds.extend([p.latitude, p.longitude]);
    if (!bounds.isValid()) return;
    const map = this.map(), visible = this.visibleMap(), size = visible.getSize();
    if (size.x < 80 || size.y < 80) {
      map.fitBounds(bounds, { padding: [25, 25], maxZoom: 16, animate: false });
      return;
    }
    map.fitBounds(bounds, {
      paddingTopLeft: visible.min!.add([38, 38]), paddingBottomRight: map.getSize().subtract(visible.max!).add([38, 38]),
      maxZoom: 16, animate: false
    });
  }
  private draw(paths: Coordinate[][], trips: Trip[]): void {
    this.endpoints.clear();
    this.layer?.clearLayers(); if (!this.layer) return;
    const numbered = new Set<string>();
    for (const trip of trips) {
      for (const end of [false, true]) {
        const point = end ? trip.points.at(-1) : trip.points[0];
        if (!point) continue;
        numbered.add(point.time);
        const key = this.endpointKey(trip, end);
        const number = this.endpointNumbers().get(key)!;
        const label = end ? (trip.endedWithStop ? 'Зупинка' : 'Остання точка руху') : 'Початок руху';
        const title = `${number}. ${label} · ${point.time.replace('T', ' ')}`;
        const badge = document.createElement('span');
        badge.className = 'history-number ' + (end ? 'history-end' : 'history-start');
        badge.textContent = String(number);
        const popup = document.createElement('span');
        popup.textContent = title;
        const icon = L.divIcon({ className: 'history-endpoint', html: badge, iconSize: [28, 28] });
        const marker = L.marker([point.latitude, point.longitude], { icon, title, riseOnHover: true, zIndexOffset: 1000 })
          .bindPopup(popup, { offset: [0, -14], autoPan: false }).addTo(this.layer);
        marker.on('click', () => {
          this.selectEndpoint(key);
          this.centerEndpoint(key);
          this.expandDay(trip.end.slice(0, 10), true);
          requestAnimationFrame(() => {
            this.host.nativeElement.querySelector(`[data-endpoint="${key}"]`)?.scrollIntoView({ block: 'nearest' });
          });
        });
        this.endpoints.set(key, marker);
      }
    }
    for (const points of paths) {
      if (!points.length) continue;
      L.polyline(points.map(p => [p.latitude, p.longitude]), { color: '#315f9d', weight: 4, className: 'history-track' }).addTo(this.layer);
      // Keep unnumbered fixes visible when a raw track extends beyond the detected trips.
      for (const [index, label] of [[0, 'Початок'], [points.length - 1, 'Кінець']] as const) {
        if (numbered.has(points[index].time)) continue;
        const point = points[index], content = document.createElement('span'); content.textContent = `${label}: ${point.time.replace('T', ' ')}`;
        L.circleMarker([point.latitude, point.longitude], { radius: 5, color: index === 0 ? '#2e7d32' : '#a85b00' }).bindPopup(content).addTo(this.layer);
      }
    }
  }

  private layoutEndpoints(map: L.Map): void {
    let previous: { pixel: L.Point; badge: HTMLElement } | undefined;
    for (const marker of this.endpoints.values()) {
      const badge = marker.getElement()?.querySelector<HTMLElement>('.history-number');
      if (!badge) continue;
      badge.style.translate = '';
      const pixel = map.latLngToLayerPoint(marker.getLatLng());
      // A stop and departure often share a parking spot. Offset only the labels.
      if (previous && pixel.distanceTo(previous.pixel) < 30) {
        const shift = (pixel.x >= previous.pixel.x ? 1 : -1) * (30 - Math.abs(pixel.x - previous.pixel.x)) / 2;
        previous.badge.style.translate = `${-shift}px`;
        badge.style.translate = `${shift}px`;
        previous = undefined;
      } else previous = { pixel, badge };
    }
  }
}
