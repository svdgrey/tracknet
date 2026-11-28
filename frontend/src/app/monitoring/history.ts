import { Component, DestroyRef, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subject, firstValueFrom, takeUntil, timeout } from 'rxjs';
import * as L from 'leaflet/dist/leaflet-src.esm.js';

interface Coordinate { time: string; latitude: number; longitude: number; speed: number | null }
interface Trip { id: number; begin: string; end: string; endedWithStop: boolean; durationSeconds: number; stopBeforeSeconds: number | null; distanceMeters: number; points: Coordinate[] }
interface Result { pointCount: number; invalidPointCount: number; gapCount: number; distanceMeters: number; trips: Trip[]; tracks: Coordinate[][] }

@Component({ selector: 'app-history', templateUrl: './history.html', styleUrl: './history.scss' })
export class HistoryPanel {
  readonly map = input.required<L.Map>();
  readonly vehicle = input.required<{ id: number; name: string; latestPosTime: string | null }>();
  readonly closed = output<void>();
  readonly accessLost = output<void>();
  readonly loadingStarted = output<void>();
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  private readonly cancel = new Subject<void>();
  private generation = 0;
  private layer?: L.LayerGroup;
  private readonly vehicleId = computed(() => this.vehicle().id);
  readonly mode = signal<'day' | 'period'>('day');
  readonly from = signal('');
  readonly to = signal('');
  readonly loading = signal(false);
  readonly error = signal('');
  readonly result = signal<Result | null>(null);
  readonly full = signal(true);
  readonly checked = signal<number[]>([]);
  readonly days = computed(() => {
    const groups = new Map<string, Trip[]>();
    for (const trip of this.result()?.trips ?? []) { const day = trip.end.slice(0, 10); if (!groups.has(day)) groups.set(day, []); groups.get(day)!.push(trip); }
    return [...groups].reverse().map(([date, trips]) => ({ date, trips: [...trips].reverse() }));
  });
  readonly paths = computed(() => this.full() ? this.result()?.tracks ?? [] : (this.result()?.trips ?? []).filter(t => this.checked().includes(t.id)).map(t => t.points));
  constructor() {
    effect(() => {
      this.vehicleId();
      const vehicle = untracked(this.vehicle), map = this.map();
      this.clear(); this.layer?.remove(); this.layer = L.layerGroup().addTo(map);
      const now = new Date();
      const date = vehicle.latestPosTime?.slice(0, 10) ?? `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
      this.from.set(date); this.to.set(date);
    });
    effect(() => { this.draw(this.paths()); });
    this.destroyRef.onDestroy(() => { ++this.generation; this.cancel.next(); this.cancel.complete(); this.layer?.remove(); });
  }
  clear(): void { ++this.generation; this.cancel.next(); this.loading.set(false); this.result.set(null); this.error.set(''); this.layer?.clearLayers(); }
  changeMode(mode: 'day' | 'period'): void { this.clear(); this.mode.set(mode); }
  changeDate(field: 'from' | 'to', value: string): void { this.clear(); (field === 'from' ? this.from : this.to).set(value); }
  async load(event: Event): Promise<void> {
    this.loadingStarted.emit();
    event.preventDefault(); this.clear(); const generation = this.generation;
    const from = this.from(), to = this.mode() === 'day' ? from : this.to(), id = this.vehicle().id;
    if (!from || !to || to < from) { this.error.set('Перевірте початок і кінець періоду.'); return; }
    this.loading.set(true);
    try {
      const value = await firstValueFrom(this.http.get<Result>(`/api/monitoring/vehicles/${id}/history`, { params: { from, to } }).pipe(timeout(40000), takeUntil(this.cancel), takeUntilDestroyed(this.destroyRef)));
      if (generation !== this.generation) return;
      this.full.set(true); this.checked.set(value.trips.map(t => t.id)); this.result.set(value); this.fitPaths(value.tracks);
    } catch (error) {
      if (generation !== this.generation) return;
      this.error.set(error instanceof HttpErrorResponse ? error.error?.message ?? (error.status === 403 ? 'Недостатньо прав для перегляду історії.' : error.status === 404 ? 'Транспорт більше недоступний.' : 'Не вдалося завантажити історію. Повторіть спробу.') : 'Не вдалося завантажити історію. Повторіть спробу.');
      if (error instanceof HttpErrorResponse && [401, 403, 404].includes(error.status)) this.accessLost.emit();
    } finally { if (generation === this.generation) this.loading.set(false); }
  }
  toggle(trip: Trip): void { this.full.set(false); this.checked.update(ids => ids.includes(trip.id) ? ids.filter(id => id !== trip.id) : [...ids, trip.id]); }
  focus(trip: Trip): void { this.fitPaths([trip.points]); }
  duration(seconds: number | null): string { return seconds === null ? 'невідомо' : `${Math.floor(seconds / 3600)} год ${Math.floor(seconds % 3600 / 60)} хв`; }
  km(metres: number): string { return (metres / 1000).toFixed(2) + ' км'; }
  fit(): void { this.fitPaths(this.paths()); }
  private fitPaths(paths: Coordinate[][]): void {
    const bounds = L.latLngBounds([]);
    for (const points of paths) for (const p of points) bounds.extend([p.latitude, p.longitude]);
    if (bounds.isValid()) this.map().fitBounds(bounds, { padding: [25, 25], maxZoom: 16, animate: false });
  }
  private draw(paths: Coordinate[][]): void {
    this.layer?.clearLayers(); if (!this.layer) return;
    for (const points of paths) {
      if (!points.length) continue;
      L.polyline(points.map(p => [p.latitude, p.longitude]), { color: '#315f9d', weight: 4, className: 'history-track' }).addTo(this.layer);
      for (const [index, label] of [[0, 'Початок'], [points.length - 1, 'Кінець']] as const) {
        const point = points[index], content = document.createElement('span'); content.textContent = `${label}: ${point.time.replace('T', ' ')}`;
        L.circleMarker([point.latitude, point.longitude], { radius: 5, color: index === 0 ? '#2e7d32' : '#a85b00' }).bindPopup(content).addTo(this.layer);
      }
    }
  }
}
