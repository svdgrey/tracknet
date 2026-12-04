import { FormsModule } from '@angular/forms';
import { DateInput } from '../ui/date-input';
import { TabsModule } from '@openng/optimus-ui/tabs';
import { Select } from '@openng/optimus-ui/select';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { Component, DestroyRef, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subject, firstValueFrom, takeUntil, timeout } from 'rxjs';
import * as L from 'leaflet/dist/leaflet-src.esm.js';

interface ZoneEvent { zoneId: number; zoneName: string; kind: 'enter' | 'exit' | 'observedInside'; time: string; previousTime: string | null; latitude: number; longitude: number }
interface Result { pointCount: number; invalidPointCount: number; gapCount: number; zoneCount: number; skippedZoneIds: number[]; events: ZoneEvent[] }
@Component({ imports:[ButtonDirective, Select, TabsModule, DateInput, FormsModule], selector: 'app-geozone-history', templateUrl: './geozone-history.html', styleUrl: './geozone-history.scss',host:{'[style.width.px]':'width()'} })
export class GeozoneHistoryPanel {
  selectChoices0(rows:any[]):{value:any;label:string}[]{return [{value:'',label:'Усі геозони'},...rows.map((zone:any)=>({value:zone.id,label:String(zone.name || '[Без назви]')}))];}

  private readonly widthStorageKey = 'tracknet.monitoring.geozoneHistoryWidth';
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

  readonly map = input.required<L.Map>();
  readonly vehicle = input.required<{ id: number; name: string; latestPosTime: string | null }>();
  readonly zones = input.required<{ id: number; name: string; shapes: string | null }[]>();
  readonly closed = output<void>(); readonly accessLost = output<void>();
  private readonly http = inject(HttpClient); private readonly destroyRef = inject(DestroyRef);
  private readonly cancel = new Subject<void>(); private generation = 0; private layer?: L.LayerGroup;
  private readonly vehicleId = computed(() => this.vehicle().id);
  private readonly zoneVersion = computed(() => JSON.stringify(this.zones()));
  readonly mode = signal<'day' | 'period'>('day'); readonly from = signal(''); readonly to = signal('');
  readonly zoneId = signal(''); readonly loading = signal(false); readonly error = signal(''); readonly result = signal<Result | null>(null);
  readonly entries = computed(() => this.result()?.events.filter(e => e.kind === 'enter').length ?? 0);
  readonly exits = computed(() => this.result()?.events.filter(e => e.kind === 'exit').length ?? 0);
  readonly days = computed(() => {
    const groups = new Map<string, ZoneEvent[]>();
    for (const event of this.result()?.events ?? []) { const day = event.time.slice(0, 10); if (!groups.has(day)) groups.set(day, []); groups.get(day)!.push(event); }
    return [...groups].reverse().map(([date, events]) => ({ date, events: [...events].reverse() }));
  });
  constructor() {
    effect(() => {
      this.vehicleId(); const vehicle = untracked(this.vehicle), map = this.map();
      this.clear(); this.layer?.remove(); this.layer = L.layerGroup().addTo(map);
      const now = new Date(); const date = vehicle.latestPosTime?.slice(0, 10) ?? `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
      this.from.set(date); this.to.set(date);
    });
    effect(() => { this.zoneVersion(); this.clear(); if (!untracked(this.zones).some(z => String(z.id) === untracked(this.zoneId))) this.zoneId.set(''); });
    this.destroyRef.onDestroy(() => { ++this.generation; this.cancel.next(); this.cancel.complete(); this.layer?.remove(); });
  }
  clear(): void { ++this.generation; this.cancel.next(); this.loading.set(false); this.error.set(''); this.result.set(null); this.layer?.clearLayers(); }
  changeMode(value: 'day' | 'period'): void { this.clear(); this.mode.set(value); }
  changeDate(field: 'from' | 'to', value: string): void { this.clear(); (field === 'from' ? this.from : this.to).set(value); }
  changeZone(value: string): void { this.clear(); this.zoneId.set(value); }
  async load(event: Event): Promise<void> {
    event.preventDefault(); this.clear(); const generation = this.generation;
    const from = this.from(), to = this.mode() === 'day' ? from : this.to();
    if (!from || !to || to < from) { this.error.set('Перевірте початок і кінець періоду.'); return; }
    this.loading.set(true);
    try {
      const params: Record<string, string> = { from, to }; if (this.zoneId()) params['zoneId'] = this.zoneId();
      const result = await firstValueFrom(this.http.get<Result>(`/api/monitoring/vehicles/${this.vehicle().id}/geozone-history`, { params }).pipe(timeout(70000), takeUntil(this.cancel), takeUntilDestroyed(this.destroyRef)));
      if (generation === this.generation) this.result.set(result);
    } catch (error) {
      if (generation !== this.generation) return;
      this.error.set(error instanceof HttpErrorResponse ? error.error?.message ?? (error.status === 403 ? 'Недостатньо прав для перегляду історії.' : error.status === 404 ? 'Транспорт або геозона більше недоступні.' : 'Не вдалося завантажити історію геозон.') : 'Не вдалося завантажити історію геозон.');
      if (error instanceof HttpErrorResponse && [401, 403, 404].includes(error.status)) this.accessLost.emit();
    } finally { if (generation === this.generation) this.loading.set(false); }
  }
  label(event: ZoneEvent): string { return event.kind === 'enter' ? 'В’їзд' : event.kind === 'exit' ? 'Виїзд' : 'В зоні на початку спостереження'; }
  time(value: string): string { return value.replace('T', ' '); }
  focus(event: ZoneEvent): void {
    this.layer?.clearLayers(); if (!this.layer) return;
    const text = document.createElement('span'); text.textContent = `${this.label(event)} · ${event.zoneName || '[Без назви]'} · ${this.time(event.time)}`;
    L.circleMarker([event.latitude, event.longitude], { radius: 8, color: event.kind === 'enter' ? '#2e7d32' : '#a85b00', className: 'geozone-history-event' }).bindPopup(text).addTo(this.layer).openPopup();
    this.map().setView([event.latitude, event.longitude], 16, { animate: false });
  }
}
