import { FormsModule } from '@angular/forms';
import { DateInput } from '../ui/date-input';
import { TabsModule } from '@openng/optimus-ui/tabs';
import { Select } from '@openng/optimus-ui/select';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { vehicleSelection, ReportTree, ReportItem, ReportMembership } from './report-tree';
import { TagSearchService } from '../home/tag-search.service';
import { Component, DestroyRef, inject, signal, computed } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute } from '@angular/router';
import { firstValueFrom, Subject, takeUntil, timeout } from 'rxjs';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { AuthService } from '../auth/auth.service';

interface Item { id: number; name: string }
interface Vehicle extends Item { licenseNo: string | null; brand: string | null; type: string | null; motorcade: string | null; workTime: string | null; dept: string | null }
interface Row { vehicle: Vehicle; kind: string; begin: string; end: string; durationSeconds: number; distanceMeters: number; latitude: number; longitude: number; openStart: boolean; openEnd: boolean; location: string | null }
interface Summary { vehicle: Vehicle; windowFrom: string; windowUntil: string; begin: string | null; end: string | null; beginLocation: string; endLocation: string; distanceMeters: number }
interface Report { view: string; summary: Summary[]; from: string; to: string; rows: Row[]; totals: { vehicle: Vehicle; trips: number; stops: number; tripSeconds: number; stopSeconds: number; distanceMeters: number; points: number; invalidPoints: number; gaps: number; averageSpeed: number | null; maxSpeed: number | null }[] }
@Component({ selector: 'app-trip-report', imports: [ ButtonDirective, Select, TabsModule, DateInput, FormsModule, ReportTree], templateUrl: './trip-report.html', styleUrls: ['../vehicles/vehicles.scss', './geozone-report.scss'] })
export class TripReportPage {
  selectChoices0():{value:any;label:string}[]{return [{value:'combined',label:'Поїздки і стоянки'},{value:'daily',label:'Добовий звіт по транспорту'},{value:'summary',label:'Зведений звіт по транспорту'},{value:'stops',label:'Стоянки'}];}

  readonly tagSearch = inject(TagSearchService);
  readonly auth = inject(AuthService); private readonly http = inject(HttpClient); private readonly destroy = inject(DestroyRef);
  readonly view = signal<string>(inject(ActivatedRoute).snapshot.data['view'] ?? 'combined');
  readonly title = computed(() => ({ daily: 'Добовий звіт по транспорту', summary: 'Зведений звіт по транспорту', stops: 'Звіт по стоянках', combined: 'Звіт по поїздках і стоянках' }[this.view()] ?? 'Звіт'));
  readonly isSummary = computed(() => ['daily', 'summary'].includes(this.view()));
  setView(value: string): void { this.clear(); this.view.set(value); if (value === 'daily') this.mode.set('day'); }
 readonly groups=signal<ReportItem[]>([]); readonly memberships=signal<ReportMembership[]>([]);
 readonly vehicles = signal<Item[]>([]);
  readonly filteredVehicles = computed(() => this.vehicles().filter(v => this.tagSearch.matches(v)));
  readonly vehicleIds = vehicleSelection(this.filteredVehicles);
  readonly mode = signal<'day' | 'period'>('day'); readonly from = signal(this.today()); readonly to = signal(this.today());
  readonly busy = signal(false); readonly error = signal(''); readonly report = signal<Report | null>(null);
  readonly trips = computed(() => this.report()?.totals.reduce((sum, t) => sum + t.trips, 0) ?? 0);
  readonly stops = computed(() => this.report()?.totals.reduce((sum, t) => sum + t.stops, 0) ?? 0);
  readonly warning = computed(() => this.report()?.totals.some(t => t.invalidPoints || t.gaps));
  private generation = 0; private cancel = new Subject<void>();
  constructor() { void this.options(); this.destroy.onDestroy(() => { this.generation++; this.cancel.next(); this.cancel.complete(); }); }
  private today(): string { const date = new Date(); return `${date.getFullYear()}-${String(date.getMonth()+1).padStart(2,'0')}-${String(date.getDate()).padStart(2,'0')}`; }
  async options(): Promise<void> {
    try {
      const data = await firstValueFrom(this.http.get<{ vehicles: Item[]; groups?:ReportItem[]; memberships?:ReportMembership[] }>('/api/report-jobs/options').pipe(timeout(15000), takeUntilDestroyed(this.destroy)));
      this.vehicles.set(data.vehicles); this.groups.set(data.groups ?? []); this.memberships.set(data.memberships ?? []);
    } catch { this.error.set('Не вдалося завантажити доступний транспорт.'); }
  }
  clear(): void { ++this.generation; this.cancel.next(); this.busy.set(false); this.report.set(null); this.error.set(''); }
  toggle(id: number, checked: boolean): void { this.clear(); this.vehicleIds.update(ids => checked ? [...ids, id] : ids.filter(v => v !== id)); }
  all(checked: boolean): void { this.clear(); this.vehicleIds.set(checked ? this.filteredVehicles().map(v => v.id) : []); }
  setMode(value: 'day' | 'period'): void { this.clear(); this.mode.set(value); }
  setDate(kind: 'from' | 'to', value: string): void { this.clear(); (kind === 'from' ? this.from : this.to).set(value); }
  async generate(action: 'view' | 'xlsx' | 'print'): Promise<void> {
    this.clear(); const generation = this.generation;
    if (!this.vehicleIds().length) { this.error.set('Оберіть транспорт.'); return; }
    const params = { view: this.view(), from: this.from(), to: this.view() === 'daily' || this.mode() === 'day' ? this.from() : this.to(), vehicles: this.vehicleIds().join(','), format: action === 'xlsx' ? 'xlsx' : 'json' };
    this.busy.set(true);
    try {
      if (action === 'xlsx') {
        const blob = await firstValueFrom(this.http.get('/api/reports/trips', { params, responseType: 'blob' }).pipe(timeout(130000), takeUntil(this.cancel), takeUntilDestroyed(this.destroy)));
        if (generation !== this.generation) return;
        const url = URL.createObjectURL(blob), a = document.createElement('a'); a.href = url; a.download = `trips-${params.from}-${params.to}.xlsx`; a.click(); setTimeout(() => URL.revokeObjectURL(url), 1000);
      } else {
        const result = await firstValueFrom(this.http.get<Report>('/api/reports/trips', { params }).pipe(timeout(130000), takeUntil(this.cancel), takeUntilDestroyed(this.destroy)));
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
        if ([401,403,404].includes(error.status)) { this.vehicles.set([]); this.groups.set([]); this.memberships.set([]); this.vehicleIds.set([]); }
      }
      this.error.set(message);
    } finally { if (generation === this.generation) this.busy.set(false); }
  }
  label(kind: string): string { return kind === 'trip' ? 'Поїздка' : 'Стоянка'; }
  duration(seconds: number): string { return `${Math.floor(seconds / 3600)}:${String(Math.floor(seconds / 60) % 60).padStart(2,'0')}:${String(seconds % 60).padStart(2,'0')}`; }
  km(meters: number): string { return (meters / 1000).toFixed(3); }
  bounds(row: Row): string { return row.openStart && row.openEnd ? 'Початок і кінець невідомі' : row.openStart ? 'Початок невідомий' : row.openEnd ? 'Кінець невідомий' : 'За GPS-точками'; }
  time(value: string | null): string { return value?.replace('T', ' ') ?? 'Невідомо'; }
  async logout(): Promise<void> { await this.auth.logout(); }
}
