import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom, timeout } from 'rxjs';
import { AuthService } from '../auth/auth.service';

interface VehicleRow {
  id: number; name: string; module: string | null; type: string | null; brand: string | null;
  licenseNo: string | null; motorcade: string | null; dept: string | null; area: string | null;
}
interface VehicleGroup { id: number; name: string }
type Column = Exclude<keyof VehicleRow, 'id'>;

@Component({ selector: 'app-vehicles', imports: [RouterLink], templateUrl: './vehicles.html', styleUrl: './vehicles.scss' })
export class VehiclesPage {
  readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private requestVersion = 0;
  readonly loading = signal(false);
  readonly error = signal('');
  readonly vehicles = signal<VehicleRow[]>([]);
  readonly groups = signal<VehicleGroup[]>([]);
  readonly tab = signal<'vehicles' | 'groups'>(inject(ActivatedRoute).snapshot.queryParamMap.get('tab') === 'groups' ? 'groups' : 'vehicles');
  readonly canEdit = computed(() => (this.auth.user()?.rights['vehicles'] as { edit?: boolean } | undefined)?.edit === true);
  readonly menuOpen = signal(false);
  readonly search = signal('');
  readonly groupId = signal<number | null>(null);
  readonly selectedVehicle = signal<number | null>(null);
  readonly selectedGroup = signal<number | null>(null);
  readonly sortColumn = signal<Column>('name');
  readonly descending = signal(false);
  readonly groupsDescending = signal(false);
  readonly columns: { key: Column; label: string }[] = [
    { key: 'name', label: 'Найменування' }, { key: 'module', label: 'Модуль' }, { key: 'type', label: 'Тип' },
    { key: 'brand', label: 'Марка авто' }, { key: 'licenseNo', label: 'Держ. номер' }, { key: 'motorcade', label: 'Автоколона' },
    { key: 'dept', label: 'Змінність' }, { key: 'area', label: 'Район експлуатації' },
  ];
  readonly filteredVehicles = computed(() => {
    const terms = this.search().trim().toLocaleLowerCase().split(/\s+/).filter(Boolean);
    const key = this.sortColumn(), order = this.descending() ? -1 : 1;
    return this.vehicles().filter(row => terms.every(term => this.columns.some(column =>
      (row[column.key] ?? '').toLocaleLowerCase().includes(term))))
      .sort((a, b) => ((a[key] ?? '').localeCompare(b[key] ?? '', 'uk', { numeric: true }) || a.id - b.id) * order);
  });
  readonly sortedGroups = computed(() => [...this.groups()].sort((a, b) =>
    (a.name.localeCompare(b.name, 'uk', { numeric: true }) || a.id - b.id) * (this.groupsDescending() ? -1 : 1)));
  readonly selectedGroupName = computed(() => this.groups().find(g => g.id === this.groupId())?.name ?? '');
  constructor() { this.destroyRef.onDestroy(() => { ++this.requestVersion; }); void this.refresh(); }

  sort(column: Column): void {
    this.descending.set(this.sortColumn() === column ? !this.descending() : false);
    this.sortColumn.set(column);
  }
  async refresh(): Promise<void> {
    const version = ++this.requestVersion;
    this.loading.set(true); this.error.set('');
    // Never leave previously visible records on screen after a permission or group change.
    this.vehicles.set([]); this.groups.set([]); this.selectedVehicle.set(null); this.selectedGroup.set(null);
    try {
      const groups = await firstValueFrom(this.http.get<VehicleGroup[]>('/api/vehicle-groups').pipe(timeout(15000), takeUntilDestroyed(this.destroyRef)));
      if (version !== this.requestVersion) return;
      this.groups.set(groups);
      if (this.groupId() !== null && !groups.some(g => g.id === this.groupId())) this.groupId.set(null);
      const id = this.groupId();
      const rows = await firstValueFrom(this.http.get<VehicleRow[]>('/api/vehicles', { params: id === null ? {} : { groupId: id } }).pipe(timeout(15000), takeUntilDestroyed(this.destroyRef)));
      if (version === this.requestVersion) this.vehicles.set(rows);
    } catch (error) {
      if (version !== this.requestVersion) return;
      this.vehicles.set([]); this.groups.set([]);
      if (error instanceof HttpErrorResponse && error.status === 401) { void this.router.navigate(['/login']); return; }
      this.error.set(error instanceof HttpErrorResponse && error.status === 403 ? 'Недостатньо прав для перегляду транспорту.' :
        error instanceof HttpErrorResponse && error.status === 404 ? 'Група більше не доступна. Оновіть список.' : 'Не вдалося завантажити транспорт. Повторіть спробу.');
    } finally { if (version === this.requestVersion) this.loading.set(false); }
  }
  selectGroup(id: number | null): void { this.groupId.set(id); this.tab.set('vehicles'); void this.refresh(); }
  edit(id: number, group = false): void { void this.router.navigate([group ? '/vehiclegroup' : '/vehicle', id]); }
  async logout(): Promise<void> { try { await this.auth.logout(); } catch { this.error.set('Не вдалося завершити сеанс. Повторіть спробу.'); } }
}
