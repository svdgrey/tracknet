import { InputText } from '@openng/optimus-ui/inputtext';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { AppDialog } from '../ui/app-dialog';
import { Component, DestroyRef, ElementRef, afterNextRender, computed, inject, signal, viewChild } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { firstValueFrom, timeout, Subscription } from 'rxjs';
import * as L from 'leaflet/dist/leaflet-src.esm.js';

import { AuthService } from '../auth/auth.service';

interface Waypoint { latLng: { lat: number; lng: number } | null; name?: string; [key: string]: unknown }
interface Card { id: number; name: string; data: string; version: string }
interface RoadStep { name: string; type: string; modifier: string | null; exit: number | null; distance: number; duration: number }
interface RoadResult { coordinates: number[][]; distance: number; duration: number; steps: RoadStep[] }
interface AddressResult { name: string; lat: number; lng: number }

@Component({ selector: 'app-saved-routes', imports: [ButtonDirective, InputText, AppDialog], templateUrl: './saved-routes.html', styleUrls: ['../vehicles/vehicles.scss', '../geozones/geozones.scss', './saved-routes.scss'] })
export class SavedRoutesPage {
  readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly canvas = viewChild.required<ElementRef<HTMLDivElement>>('map');
  private readonly dialog = viewChild.required<AppDialog>('deleteDialog');

  readonly rows = signal<{ id: number; name: string }[]>([]);
  readonly search = signal('');
  readonly filtered = computed(() => this.rows().filter(g => g.name.toLocaleLowerCase().includes(this.search().toLocaleLowerCase())));
  readonly canEdit = computed(() => (this.auth.user()?.rights['map'] as { edit?: boolean })?.edit === true);
  readonly canDelete = computed(() => (this.auth.user()?.rights['map'] as { delete?: boolean })?.delete === true);
  readonly card = signal<Card | null>(null);
  readonly name = signal('');
  readonly points = signal<Waypoint[]>([]);
  readonly selectedPoint = signal<number | null>(null);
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
    afterNextRender(() => { void this.initialize(); });
    const unload = (event: BeforeUnloadEvent) => { if (this.dirty()) { event.preventDefault(); event.returnValue = ''; } };
    window.addEventListener('beforeunload', unload);
    this.destroyRef.onDestroy(() => { this.disposed = true; this.resetRoad(); this.resetAddresses(); window.removeEventListener('beforeunload', unload); this.resize?.disconnect(); this.map?.remove(); });
  }
  confirmLeave(): boolean { return !this.busy() && ((!this.dirty()) || window.confirm('Відкинути незбережені зміни маршруту?')); }
  private async initialize(): Promise<void> {
    this.map = L.map(this.canvas().nativeElement, { fadeAnimation: false }).setView([50.45, 30.52], 12);
    this.layer = L.featureGroup().addTo(this.map);
    this.map.on('click', e => {
      if (!this.canEdit() || !this.card() || this.busy()) return;
      if (this.points().length >= 500) { this.error.set('Дозволено не більше 500 точок.'); return; }
      const p = e.latlng.wrap();
      this.points.update(points => [...points, { latLng: { lat: p.lat, lng: p.lng }, name: '', options: {} }]);
      this.selectedPoint.set(this.points().length - 1); this.changed();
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
    if (!this.disposed) await this.refresh();
  }
  private clear(): void { this.resetRoad(); this.resetAddresses(); this.addressQuery.set(''); this.card.set(null); this.dirty.set(false); this.points.set([]); this.selectedPoint.set(null); this.render(); }
  private parse(card: Card): void {
    this.resetAddresses(); this.addressQuery.set('');
    const points = card.data === '' ? [] : JSON.parse(card.data) as Waypoint[];
    if (!Array.isArray(points) || points.some(p => !p || !('latLng' in p) || (p.latLng !== null && (!Number.isFinite(p.latLng?.lat) || !Number.isFinite(p.latLng?.lng) || Math.abs(p.latLng.lat) > 90 || Math.abs(p.latLng.lng) > 180)))) throw new Error('Непідтримуваний формат маршруту. Дані не змінено.');
    this.card.set(card); this.name.set(card.name); this.points.set(points); this.dirty.set(false); this.selectedPoint.set(null); this.queueRouting(); this.render(); this.fit();
  }
  async refresh(): Promise<void> {
    if (!this.confirmLeave()) return;
    const id = this.card()?.id; this.busy.set(true); this.error.set(''); this.clear();
    try {
      this.rows.set(await firstValueFrom(this.http.get<{ id: number; name: string }[]>('/api/saved-routes').pipe(timeout(15000), takeUntilDestroyed(this.destroyRef))));
      if (id && this.rows().some(g => g.id === id)) this.parse(await this.read(id));
    } catch (error) { this.fail(error); }
    finally { this.busy.set(false); this.render(); }
  }
  async select(id: number): Promise<void> {
    if (!this.confirmLeave()) return;
    this.busy.set(true); this.error.set(''); this.clear();
    try { this.parse(await this.read(id)); } catch (error) { this.fail(error); }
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
    if (!this.card() || !this.canEdit() || this.busy()) return;
    if (this.points().length >= 500) { this.addressError.set('Дозволено не більше 500 точок.'); return; }
    this.points.update(points => [...points, { latLng: { lat: address.lat, lng: address.lng }, name: address.name, options: {} }]);
    this.selectedPoint.set(this.points().length - 1); this.resetAddresses(); this.addressQuery.set(''); this.changed(); this.fit();
  }
  rename(value: string): void { if (!this.busy() && this.canEdit()) { this.name.set(value); this.dirty.set(true); } }
  private changed(): void { this.dirty.set(true); this.error.set(''); this.queueRouting(); this.render(); }
  setPointName(index: number, name: string): void {
    if (!this.canEdit() || this.busy()) return;
    this.points.update(points => points.map((p, i) => i === index ? { ...p, name } : p)); this.dirty.set(true); this.render();
  }
  setCoordinate(index: number, key: 'lat' | 'lng', input: HTMLInputElement): void {
    const value = input.valueAsNumber, limit = key === 'lat' ? 90 : 180;
    if (!this.canEdit() || this.busy()) return;
    if (!Number.isFinite(value) || Math.abs(value) > limit) {
      input.value = String(this.points()[index].latLng?.[key] ?? ''); this.error.set('Некоректна координата. Попереднє значення збережено.'); return;
    }
    this.points.update(points => points.map((p, i) => i === index ? { ...p, latLng: { ...(p.latLng ?? { lat: 0, lng: 0 }), [key]: value } } : p)); this.changed();
  }
  movePoint(index: number, delta: number): void {
    if (!this.canEdit() || this.busy() || index + delta < 0 || index + delta >= this.points().length) return;
    const points = [...this.points()]; [points[index], points[index + delta]] = [points[index + delta], points[index]];
    this.points.set(points); this.selectedPoint.set(index + delta); this.changed();
  }
  removePoint(index: number): void {
    if (!this.canEdit() || this.busy()) return;
    this.points.update(points => points.filter((_, i) => i !== index)); this.selectedPoint.set(null); this.changed();
  }
  private render(): void {
    this.layer?.clearLayers(); if (!this.layer) return;
    const road = this.road();
    if (road) L.polyline(road.coordinates.map(p => [p[1], p[0]]), { color: '#315f9d', weight: 5, interactive: false, className: 'road-route' }).addTo(this.layer);
    // Do not connect across legacy placeholders with no coordinates.
    let segment: L.LatLngExpression[] = [];
    const line = () => { if (!road && segment.length > 1) L.polyline(segment, { color: '#315f9d', weight: 3, dashArray: '6 6', interactive: false }).addTo(this.layer!); segment = []; };
    this.points().forEach((point, index) => {
      if (!point.latLng) { line(); return; }
      const { lat, lng } = point.latLng; segment.push([lat, lng]);
      const marker = L.marker([lat, lng], { draggable: this.canEdit() && !this.busy(), title: `Точка ${index + 1}`, icon: L.divIcon({ className: 'route-point', html: String(index + 1), iconSize: [24, 24], iconAnchor: [12, 12] }) }).addTo(this.layer!);
      const label = document.createElement('span'); label.textContent = point.name || `Точка ${index + 1}`; marker.bindTooltip(label);
      marker.on('click', () => this.selectedPoint.set(index));
      marker.on('dragend', () => {
        if (!this.canEdit() || this.busy()) { this.render(); return; }
        const p = marker.getLatLng().wrap();
        this.points.update(points => points.map((v, i) => i === index ? { ...v, latLng: { ...v.latLng, lat: p.lat, lng: p.lng } } : v)); this.changed();
      });
    }); line();
  }
  fit(): void { const bounds = this.layer?.getBounds(); if (bounds?.isValid()) this.map?.fitBounds(bounds, { padding: [30, 30], maxZoom: 16, animate: false }); }
  private resetRoad(): void {
    ++this.routingVersion; clearTimeout(this.routingTimer); this.routingRequest?.unsubscribe();
    this.road.set(null); this.routing.set(false); this.routingError.set('');
  }
  private queueRouting(): void {
    this.resetRoad();
    if (this.points().length >= 2) this.routingTimer = setTimeout(() => void this.calculate(), 400);
  }
  async calculate(): Promise<void> {
    this.resetRoad(); this.render();
    const points = this.points().map(p => p.latLng);
    if (points.length < 2 || points.length > 100 || points.some(p => !p)) { this.routingError.set('Для розрахунку потрібно від 2 до 100 заповнених точок.'); return; }
    const version = this.routingVersion; this.routing.set(true);
    try {
      await this.csrf();
      if (this.disposed || version !== this.routingVersion) return;
      this.routingRequest = this.http.post<RoadResult>('/api/routing/route', { points }).pipe(timeout(20000), takeUntilDestroyed(this.destroyRef)).subscribe({
        next: road => { if (version !== this.routingVersion) return; this.road.set(road); this.routing.set(false); this.render(); },
        error: error => this.routingFailed(error, version)
      });
    } catch (error) { this.routingFailed(error, version); }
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
  async save(): Promise<void> {
    const card = this.card(); if (!card || this.busy()) return;
    this.busy.set(true); this.error.set(''); this.render();
    try {
      await this.csrf();
      const result = await firstValueFrom(this.http.put<{ id: number }>(`/api/saved-routes/${card.id}`, { name: this.name(), data: JSON.stringify(this.points()), version: card.version }).pipe(timeout(20000), takeUntilDestroyed(this.destroyRef)));
      this.dirty.set(false); this.parse(await this.read(result.id));
      this.rows.set(await firstValueFrom(this.http.get<{ id: number; name: string }[]>('/api/saved-routes').pipe(timeout(15000), takeUntilDestroyed(this.destroyRef))));
    } catch (error) { this.fail(error); }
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
  async logout(): Promise<void> { if (this.confirmLeave()) { this.dirty.set(false); try { await this.auth.logout(); } catch (error) { this.fail(error); } } }
}
