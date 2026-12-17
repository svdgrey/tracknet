import { InputText } from '@openng/optimus-ui/inputtext';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { vehicleSelection, ReportTree, ReportItem, ReportMembership } from './report-tree';
import { TagSearchService } from '../home/tag-search.service';
import { Component, DestroyRef, inject, signal, computed } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { firstValueFrom, Subject, takeUntil, timeout } from 'rxjs';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { AuthService } from '../auth/auth.service';

interface Item { id: number; name: string }
interface Vehicle extends Item { licenseNo: string | null; brand: string | null; type: string | null; motorcade: string | null }
interface Row { vehicle: Vehicle; module: { id: number | null; serialNo: string | null; imei: string | null }; lastTime: string | null; ageSeconds: number | null; status: string; speed: number | null; satellites: number | null; latitude: number | null; longitude: number | null; battery: number | null; onboard: number | null; zones: string[] }
interface Report { at: string; rows: Row[]; skippedZoneIds: number[] }
@Component({ selector: 'app-module-state-report', imports: [ButtonDirective, InputText, ReportTree], templateUrl: './module-state-report.html', styleUrls: ['../vehicles/vehicles.scss', './geozone-report.scss'] })
export class ModuleStateReportPage {
  readonly tagSearch = inject(TagSearchService);
  readonly auth = inject(AuthService); private readonly http = inject(HttpClient); private readonly destroy = inject(DestroyRef);
 readonly groups=signal<ReportItem[]>([]); readonly memberships=signal<ReportMembership[]>([]);
 readonly vehicles = signal<Item[]>([]);
  readonly filteredVehicles = computed(() => this.vehicles().filter(v => this.tagSearch.matches(v)));
  readonly vehicleIds = vehicleSelection(this.filteredVehicles);
  readonly at = signal(this.now());
  readonly busy = signal(false); readonly error = signal(''); readonly report = signal<Report | null>(null);
  private generation = 0; private cancel = new Subject<void>();
  constructor() { void this.options(); this.destroy.onDestroy(() => { this.generation++; this.cancel.next(); this.cancel.complete(); }); }
  private now(): string { const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth()+1).padStart(2,'0')}-${String(d.getDate()).padStart(2,'0')}T${String(d.getHours()).padStart(2,'0')}:${String(d.getMinutes()).padStart(2,'0')}`; }
  async options(): Promise<void> {
    try {
      const data = await firstValueFrom(this.http.get<{ vehicles: Item[]; groups?:ReportItem[]; memberships?:ReportMembership[] }>('/api/report-jobs/options').pipe(timeout(15000), takeUntilDestroyed(this.destroy)));
      this.vehicles.set(data.vehicles); this.groups.set(data.groups ?? []); this.memberships.set(data.memberships ?? []);
    } catch { this.error.set('Не вдалося завантажити доступний транспорт.'); }
  }
  clear(): void { ++this.generation; this.cancel.next(); this.busy.set(false); this.report.set(null); this.error.set(''); }
  toggle(id: number, checked: boolean): void { this.clear(); this.vehicleIds.update(ids => checked ? [...ids, id] : ids.filter(v => v !== id)); }
  all(checked: boolean): void { this.clear(); this.vehicleIds.set(checked ? this.filteredVehicles().map(v => v.id) : []); }
  setTime(value: string): void { this.clear(); this.at.set(value); }
  async generate(action: 'view' | 'xlsx' | 'print'): Promise<void> {
    this.clear(); const generation = this.generation;
    if (!this.vehicleIds().length) { this.error.set('Оберіть транспорт.'); return; }
    const params = { at: this.at(), vehicles: this.vehicleIds().join(','), format: action === 'xlsx' ? 'xlsx' : 'json' };
    this.busy.set(true);
    try {
      if (action === 'xlsx') {
        const blob = await firstValueFrom(this.http.get('/api/reports/module-state', { params, responseType: 'blob' }).pipe(timeout(130000), takeUntil(this.cancel), takeUntilDestroyed(this.destroy)));
        if (generation !== this.generation) return;
        const url = URL.createObjectURL(blob), a = document.createElement('a'); a.href = url; a.download = `module-state-${params.at.replaceAll(':','-')}.xlsx`; a.click(); setTimeout(() => URL.revokeObjectURL(url), 1000);
      } else {
        const result = await firstValueFrom(this.http.get<Report>('/api/reports/module-state', { params }).pipe(timeout(130000), takeUntil(this.cancel), takeUntilDestroyed(this.destroy)));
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
  duration(seconds: number | null): string { return seconds === null ? 'Немає даних' : `${Math.floor(seconds / 3600)}:${String(Math.floor(seconds / 60) % 60).padStart(2,'0')}:${String(seconds % 60).padStart(2,'0')}`; }
  time(value: string | null): string { return value?.replace('T', ' ') ?? 'Невідомо'; }
  async logout(): Promise<void> { await this.auth.logout(); }
}
