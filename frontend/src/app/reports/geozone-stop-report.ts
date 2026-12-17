import { TagSearchService } from '../home/tag-search.service';
import { DateInput } from '../ui/date-input';
import { TabsModule } from '@openng/optimus-ui/tabs';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { vehicleSelection, ReportTree, ReportItem, ReportMembership } from './report-tree';
import { Component, DestroyRef, inject, signal, computed } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { firstValueFrom, Subject, takeUntil, timeout } from 'rxjs';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { AuthService } from '../auth/auth.service';

interface Item { id: number; name: string }
interface Vehicle extends Item { licenseNo: string | null; brand: string | null; type: string | null; motorcade: string | null }
interface Row { vehicle: Vehicle; zone: Item; begin: string; end: string; durationSeconds: number; latitude: number; longitude: number; openStart: boolean; openEnd: boolean }
interface Report { from: string; to: string; zones: Item[]; rows: Row[]; skippedZoneIds: number[]; totals: { vehicle: Vehicle; zone: Item; stops: number; durationSeconds: number }[]; quality: { vehicle: Vehicle; points: number; invalidPoints: number; gaps: number }[] }
@Component({ selector: 'app-geozone-stop-report', imports: [ButtonDirective, TabsModule, DateInput, ReportTree], templateUrl: './geozone-stop-report.html', styleUrls: ['../vehicles/vehicles.scss', './geozone-report.scss'] })
export class GeozoneStopReportPage {
  readonly auth = inject(AuthService); private readonly http = inject(HttpClient); private readonly destroy = inject(DestroyRef);
 readonly groups=signal<ReportItem[]>([]); readonly memberships=signal<ReportMembership[]>([]);
 readonly vehicles = signal<Item[]>([]); readonly zones = signal<Item[]>([]);
  private readonly tagSearch = inject(TagSearchService);
  readonly filteredVehicles = computed(() => this.vehicles().filter(v => this.tagSearch.matches(v)));
  readonly vehicleIds = vehicleSelection(this.filteredVehicles); readonly zoneIds = signal<number[]>([]);
  readonly mode = signal<'day' | 'period'>('day'); readonly from = signal(this.today()); readonly to = signal(this.today());
  readonly busy = signal(false); readonly error = signal(''); readonly report = signal<Report | null>(null);
  readonly stops = computed(() => this.report()?.totals.reduce((sum, t) => sum + t.stops, 0) ?? 0);
  readonly seconds = computed(() => this.report()?.totals.reduce((sum, t) => sum + t.durationSeconds, 0) ?? 0);
  readonly warning = computed(() => this.report()?.quality.some(t => t.invalidPoints || t.gaps) || !!this.report()?.skippedZoneIds.length);
  private generation = 0; private cancel = new Subject<void>();
  constructor() { void this.options(); this.destroy.onDestroy(() => { this.generation++; this.cancel.next(); this.cancel.complete(); }); }
  private today(): string { const date = new Date(); return `${date.getFullYear()}-${String(date.getMonth()+1).padStart(2,'0')}-${String(date.getDate()).padStart(2,'0')}`; }
  async options(): Promise<void> {
    try {
      const data = await firstValueFrom(this.http.get<{ vehicles: Item[]; groups?:ReportItem[]; memberships?:ReportMembership[]; geozones: Item[] }>('/api/report-jobs/options').pipe(timeout(15000), takeUntilDestroyed(this.destroy)));
      this.vehicles.set(data.vehicles); this.groups.set(data.groups ?? []); this.memberships.set(data.memberships ?? []); this.zones.set(data.geozones);
    } catch { this.error.set('Не вдалося завантажити доступний транспорт і геозони.'); }
  }
  clear(): void { ++this.generation; this.cancel.next(); this.busy.set(false); this.report.set(null); this.error.set(''); }
  toggle(kind: 'vehicle' | 'zone', id: number, checked: boolean): void { this.clear(); const state = kind === 'vehicle' ? this.vehicleIds : this.zoneIds; state.update(ids => checked ? [...ids, id] : ids.filter(v => v !== id)); }
  all(kind: 'vehicle' | 'zone', checked: boolean): void { this.clear(); (kind === 'vehicle' ? this.vehicleIds : this.zoneIds).set(checked ? (kind === 'vehicle' ? this.filteredVehicles() : this.zones()).map(v => v.id) : []); }
  setMode(value: 'day' | 'period'): void { this.clear(); this.mode.set(value); }
  setDate(kind: 'from' | 'to', value: string): void { this.clear(); (kind === 'from' ? this.from : this.to).set(value); }
  async generate(action: 'view' | 'xlsx' | 'print'): Promise<void> {
    this.clear(); const generation = this.generation;
    if (!this.vehicleIds().length || !this.zoneIds().length) { this.error.set('Оберіть транспорт і геозони.'); return; }
    const params = { from: this.from(), to: this.mode() === 'day' ? this.from() : this.to(), vehicles: this.vehicleIds().join(','), zones: this.zoneIds().join(','), format: action === 'xlsx' ? 'xlsx' : 'json' };
    this.busy.set(true);
    try {
      if (action === 'xlsx') {
        const blob = await firstValueFrom(this.http.get('/api/reports/geozone-stops', { params, responseType: 'blob' }).pipe(timeout(130000), takeUntil(this.cancel), takeUntilDestroyed(this.destroy)));
        if (generation !== this.generation) return;
        const url = URL.createObjectURL(blob), a = document.createElement('a'); a.href = url; a.download = `geozone-stops-${params.from}-${params.to}.xlsx`; a.click(); setTimeout(() => URL.revokeObjectURL(url), 1000);
      } else {
        const result = await firstValueFrom(this.http.get<Report>('/api/reports/geozone-stops', { params }).pipe(timeout(130000), takeUntil(this.cancel), takeUntilDestroyed(this.destroy)));
        if (generation !== this.generation) return;
        this.report.set(result);
        if (action === 'print') { await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))); if (generation === this.generation) window.print(); }
      }
    } catch (error) {
      if (generation !== this.generation) return;
      let message = 'Не вдалося сформувати звіт.';
      if (error instanceof HttpErrorResponse) {
        let body = error.error; if (body instanceof Blob) { try { body = JSON.parse(await body.text()); } catch {} }
        if (generation !== this.generation) return;
        message = body?.message ?? (error.status === 403 ? 'Недостатньо прав для звіту.' : error.status === 401 ? 'Сеанс завершено. Увійдіть повторно.' : message);
        if ([401,403,404].includes(error.status)) { this.vehicles.set([]); this.groups.set([]); this.memberships.set([]); this.zones.set([]); this.vehicleIds.set([]); this.zoneIds.set([]); }
      }
      this.error.set(message);
    } finally { if (generation === this.generation) this.busy.set(false); }
  }
  duration(seconds: number): string { return `${Math.floor(seconds / 3600)}:${String(Math.floor(seconds / 60) % 60).padStart(2,'0')}:${String(seconds % 60).padStart(2,'0')}`; }
  bounds(row: Row): string { return row.openStart && row.openEnd ? 'Початок і кінець невідомі' : row.openStart ? 'Початок невідомий' : row.openEnd ? 'Кінець невідомий' : 'За GPS-точками'; }
  time(value: string | null): string { return value?.replace('T', ' ') ?? 'Невідомо'; }
  async logout(): Promise<void> { await this.auth.logout(); }
}
