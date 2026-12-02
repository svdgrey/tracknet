import { InputText } from '@openng/optimus-ui/inputtext';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { AppDialog } from '../ui/app-dialog';
import { Component, DestroyRef, ElementRef, afterNextRender, computed, inject, signal, viewChild } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { firstValueFrom, timeout } from 'rxjs';
import * as L from 'leaflet/dist/leaflet-src.esm.js';
import type { FeatureCollection, Polygon, MultiPolygon, Position } from 'geojson';
import { AuthService } from '../auth/auth.service';

type Shapes = FeatureCollection<Polygon | MultiPolygon>;
interface Card { id: number; name: string; shapes: string; version: string }
interface Vertex { feature: number; polygon: number; ring: number; index: number }
@Component({ selector: 'app-geozones', imports: [ButtonDirective, InputText, AppDialog], templateUrl: './geozones.html', styleUrls: ['../vehicles/vehicles.scss', './geozones.scss'] })
export class GeozonesPage {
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
  readonly shapes = signal<Shapes>({ type: 'FeatureCollection', features: [] });
  readonly selectedShape = signal<number | null>(null);
  readonly selectedVertex = signal<Vertex | null>(null);
  readonly drawing = signal<'polygon' | 'rectangle' | 'hole' | null>(null);
  readonly points = signal<Position[]>([]);
  readonly dirty = signal(false);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly tileError = signal(false);
  private map?: L.Map;
  private layer?: L.FeatureGroup;
  private handles?: L.LayerGroup;
  private preview?: L.LayerGroup;
  private resize?: ResizeObserver;
  private disposed = false;
  constructor() {
    afterNextRender(() => { void this.initialize(); });
    const unload = (event: BeforeUnloadEvent) => { if (this.dirty() || this.points().length) { event.preventDefault(); event.returnValue = ''; } };
    window.addEventListener('beforeunload', unload);
    this.destroyRef.onDestroy(() => { this.disposed = true; window.removeEventListener('beforeunload', unload); this.resize?.disconnect(); this.map?.remove(); });
  }
  confirmLeave(): boolean { return !this.busy() && ((!this.dirty() && !this.points().length) || window.confirm('Відкинути незбережені зміни геозони?')); }
  private async initialize(): Promise<void> {
    this.map = L.map(this.canvas().nativeElement, { fadeAnimation: false }).setView([50.45, 30.52], 12);
    this.layer = L.featureGroup().addTo(this.map); this.handles = L.layerGroup().addTo(this.map); this.preview = L.layerGroup().addTo(this.map);
    this.map.on('click', e => {
      if (!this.drawing() || this.busy()) return;
      const p = e.latlng.wrap(); this.points.update(points => [...points, [p.lng, p.lat]]);
      if (this.drawing() === 'rectangle' && this.points().length === 2) this.finish(); else this.drawPreview();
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
  private clear(): void { this.card.set(null); this.dirty.set(false); this.shapes.set({ type: 'FeatureCollection', features: [] }); this.selectedShape.set(null); this.selectedVertex.set(null); this.cancelDrawing(); this.render(); }
  private parse(card: Card): void {
    const shapes = JSON.parse(card.shapes) as Shapes;
    if (shapes.type !== 'FeatureCollection' || !Array.isArray(shapes.features) || shapes.features.some(f => !['Polygon', 'MultiPolygon'].includes(f.geometry?.type))) throw new Error('Непідтримуваний формат геозони. Дані не змінено.');
    L.geoJSON(shapes); // Check Leaflet can read it before replacing the current editor state.
    this.card.set(card); this.name.set(card.name); this.shapes.set(shapes); this.dirty.set(false); this.selectedShape.set(null); this.selectedVertex.set(null); this.cancelDrawing(); this.render(); this.fit();
  }
  async refresh(): Promise<void> {
    if (!this.confirmLeave()) return;
    const id = this.card()?.id; this.busy.set(true); this.error.set(''); this.clear();
    try {
      this.rows.set(await firstValueFrom(this.http.get<{ id: number; name: string }[]>('/api/geozones').pipe(timeout(15000), takeUntilDestroyed(this.destroyRef))));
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
  private read(id: number): Promise<Card> { return firstValueFrom(this.http.get<Card>(`/api/geozones/${id}`).pipe(timeout(15000), takeUntilDestroyed(this.destroyRef))); }
  rename(value: string): void { this.name.set(value); this.dirty.set(true); }
  start(mode: 'polygon' | 'rectangle' | 'hole'): void { if (!this.canEdit() || this.busy()) return; this.cancelDrawing(); this.drawing.set(mode); this.selectedVertex.set(null); this.handles?.clearLayers(); this.map?.doubleClickZoom.disable(); }
  cancelDrawing(): void { this.drawing.set(null); this.points.set([]); this.preview?.clearLayers(); this.map?.doubleClickZoom.enable(); }
  undoPoint(): void { this.points.update(p => p.slice(0, -1)); this.drawPreview(); }
  finish(): void {
    const mode = this.drawing(); let points = this.points();
    if (mode === 'rectangle' && points.length === 2) { const [a, b] = points; points = [a, [b[0], a[1]], b, [a[0], b[1]]]; }
    if (!mode || points.length < 3) return;
    const ring = [...points.map(p => [...p]), [...points[0]]];
    const shapes = structuredClone(this.shapes());
    if (mode === 'hole') {
      const geometry = shapes.features[this.selectedShape()!]?.geometry;
      if (geometry?.type !== 'Polygon') return;
      geometry.coordinates.push(ring);
    } else {
      shapes.features.push({ type: 'Feature', properties: {}, geometry: { type: 'Polygon', coordinates: [ring] } });
      this.selectedShape.set(shapes.features.length - 1);
    }
    this.shapes.set(shapes); this.dirty.set(true); this.cancelDrawing(); this.render();
  }
  chooseShape(index: number): void { if (this.drawing()) return; this.selectedShape.set(index >= 0 && index < this.shapes().features.length ? index : null); this.selectedVertex.set(null); this.render(); }
  removeShape(): void { const index = this.selectedShape(); if (index === null) return; this.shapes.update(s => ({ ...s, features: s.features.filter((_, i) => i !== index) })); this.selectedShape.set(null); this.selectedVertex.set(null); this.dirty.set(true); this.render(); }
  private ring(shapes: Shapes, vertex: Vertex): Position[] { const geometry = shapes.features[vertex.feature].geometry; return geometry.type === 'Polygon' ? geometry.coordinates[vertex.ring] : geometry.coordinates[vertex.polygon][vertex.ring]; }
  removeVertex(): void {
    const vertex = this.selectedVertex(); if (!vertex) return;
    const shapes = structuredClone(this.shapes()), ring = this.ring(shapes, vertex);
    if (ring.length <= 4) { this.error.set('Для полігона потрібно щонайменше три вершини.'); return; }
    ring.splice(vertex.index, 1); ring[ring.length - 1] = [...ring[0]];
    this.shapes.set(shapes); this.dirty.set(true); this.selectedVertex.set(null); this.render();
  }
  removeHole(): void {
    const vertex = this.selectedVertex(); if (!vertex || vertex.ring === 0) return;
    const shapes = structuredClone(this.shapes()), geometry = shapes.features[vertex.feature].geometry;
    (geometry.type === 'Polygon' ? geometry.coordinates : geometry.coordinates[vertex.polygon]).splice(vertex.ring, 1);
    this.shapes.set(shapes); this.dirty.set(true); this.selectedVertex.set(null); this.render();
  }
  private drawPreview(): void { this.preview?.clearLayers(); if (this.preview && this.points().length) L.polyline(this.points().map(p => [p[1], p[0]]), { color: '#a85b00', dashArray: '5 5' }).addTo(this.preview); }
  private render(): void {
    this.layer?.clearLayers(); this.handles?.clearLayers(); if (!this.layer || !this.handles) return;
    this.shapes().features.forEach((feature, featureIndex) => {
      L.geoJSON(feature, { style: { color: this.selectedShape() === featureIndex ? '#ef8c00' : '#315f9d', weight: 3 }, onEachFeature: (_, layer) => layer.on('click', e => { if (this.drawing()) return; L.DomEvent.stopPropagation(e.originalEvent); if (!this.busy()) this.chooseShape(featureIndex); }) }).addTo(this.layer!);
      if (!this.canEdit() || this.busy() || this.drawing() || this.selectedShape() !== featureIndex) return;
      const polygons = feature.geometry.type === 'Polygon' ? [feature.geometry.coordinates] : feature.geometry.coordinates;
      polygons.forEach((polygon, polygonIndex) => polygon.forEach((ring, ringIndex) => ring.slice(0, -1).forEach((point, index) => {
        const vertex = { feature: featureIndex, polygon: polygonIndex, ring: ringIndex, index };
        const marker = L.marker([point[1], point[0]], { draggable: true, title: `Вершина ${index + 1}`, icon: L.divIcon({ className: 'zone-vertex', iconSize: [12, 12] }) }).addTo(this.handles!);
        marker.on('click', () => this.selectedVertex.set(vertex));
        marker.on('dragend', () => {
          const shapes = structuredClone(this.shapes()), target = this.ring(shapes, vertex), p = marker.getLatLng().wrap();
          target[index] = [p.lng, p.lat]; if (index === 0) target[target.length - 1] = [...target[0]];
          this.shapes.set(shapes); this.dirty.set(true); this.render();
        });
        const next = ring[index + 1];
        L.marker([(point[1] + next[1]) / 2, (point[0] + next[0]) / 2], { title: 'Додати вершину', icon: L.divIcon({ className: 'zone-midpoint', iconSize: [8, 8] }) }).on('click', () => {
          const shapes = structuredClone(this.shapes()); this.ring(shapes, vertex).splice(index + 1, 0, [(point[0] + next[0]) / 2, (point[1] + next[1]) / 2]);
          this.shapes.set(shapes); this.dirty.set(true); this.render();
        }).addTo(this.handles!);
      })));
    });
  }
  fit(): void { const bounds = this.layer?.getBounds(); if (bounds?.isValid()) this.map?.fitBounds(bounds, { padding: [30, 30], maxZoom: 16, animate: false }); }
  async save(): Promise<void> {
    const card = this.card(); if (!card || this.busy() || this.drawing()) return;
    this.busy.set(true); this.error.set(''); this.render();
    try {
      await this.csrf();
      const result = await firstValueFrom(this.http.put<{ id: number }>(`/api/geozones/${card.id}`, { name: this.name(), shapes: JSON.stringify(this.shapes()), version: card.version }).pipe(timeout(20000), takeUntilDestroyed(this.destroyRef)));
      this.dirty.set(false); this.parse(await this.read(result.id));
      this.rows.set(await firstValueFrom(this.http.get<{ id: number; name: string }[]>('/api/geozones').pipe(timeout(15000), takeUntilDestroyed(this.destroyRef))));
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
  async logout(): Promise<void> { if (this.confirmLeave()) { this.dirty.set(false); try { await this.auth.logout(); } catch (error) { this.fail(error); } } }
}
