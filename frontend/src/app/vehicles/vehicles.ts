import { DeletePositions } from '../ui/delete-positions';

import { FormsModule } from '@angular/forms';
import { TableModule } from '@openng/optimus-ui/table';
import { TabsModule } from '@openng/optimus-ui/tabs';
import { Select } from '@openng/optimus-ui/select';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { AppDialog } from '../ui/app-dialog';
import { TagSearchService } from '../home/tag-search.service';
import { Component, DestroyRef, ElementRef, computed, effect, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, Router } from '@angular/router';
import { firstValueFrom, timeout } from 'rxjs';
import { AuthService } from '../auth/auth.service';

interface VehicleRow {
  id: number; name: string; module: string | null; type: string | null; brand: string | null;
  vincode: string | null; driverFullname: string | null; driverPhone: string | null;
  licenseNo: string | null; motorcade: string | null; dept: string | null; area: string | null;
}
interface VehicleGroup { id: number; name: string }
type Column = Exclude<keyof VehicleRow, 'id' | 'vincode' | 'driverFullname' | 'driverPhone'>;

@Component({ selector: 'app-vehicles', imports: [DeletePositions, ButtonDirective, Select, TabsModule, TableModule, AppDialog, FormsModule], templateUrl: './vehicles.html', styleUrl: './vehicles.scss' })
export class VehiclesPage {
  selectChoices0(rows:any[]):{value:any;label:string}[]{return [{value:'',label:'Усі доступні'},...rows.map((group:any)=>({value:group.id,label:String(group.name)}))];}

  readonly tagSearch = inject(TagSearchService);
  readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private requestVersion = 0;
  readonly loading = signal(false);
  readonly error = signal('');
  readonly vehicles = signal<VehicleRow[]>([]);
  readonly groups = signal<VehicleGroup[]>([]);
  readonly tab = signal<'vehicles' | 'groups'>((inject(ActivatedRoute).snapshot.data['group'] === true || inject(ActivatedRoute).snapshot.queryParamMap.get('tab') === 'groups') ? 'groups' : 'vehicles');
  readonly canEdit = computed(() => (this.auth.user()?.rights['vehicles'] as { edit?: boolean } | undefined)?.edit === true);
  readonly canDelete = computed(() => (this.auth.user()?.rights['vehicles'] as { delete?: boolean } | undefined)?.delete === true);
  readonly deletion = signal<{ id: number; group: boolean; name: string; version: string } | null>(null);
  readonly deleting = signal(false);
  readonly deleteError = signal('');
  private readonly deleteDialog = viewChild.required<AppDialog>('deleteDialog');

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
    return this.vehicles().filter(row => this.tagSearch.matches(row) && terms.every(term => [...this.columns.map(column=>row[column.key]),row.vincode,row.driverFullname,row.driverPhone].some(value =>
      (value ?? '').toLocaleLowerCase().includes(term))))
      .sort((a, b) => ((a[key] ?? '').localeCompare(b[key] ?? '', 'uk', { numeric: true }) || a.id - b.id) * order);
  });
  readonly sortedGroups = computed(() => [...this.groups()].sort((a, b) =>
    (a.name.localeCompare(b.name, 'uk', { numeric: true }) || a.id - b.id) * (this.groupsDescending() ? -1 : 1)));
  readonly selectedGroupName = computed(() => this.groups().find(g => g.id === this.groupId())?.name ?? '');
  constructor() {
    effect(() => { const id=this.selectedVehicle(); if(id !== null && !this.filteredVehicles().some(v => v.id === id)) this.selectedVehicle.set(null); }); this.destroyRef.onDestroy(() => { ++this.requestVersion; }); void this.refresh(); }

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
  async confirmDelete(id: number, group = false): Promise<void> {
    this.deletion.set(null); this.deleteError.set(''); this.deleting.set(true);
    this.deleteDialog().showModal();
    try {
      const result = await firstValueFrom(this.http.get<{ name: string; version: string }>(`/api/${group ? 'vehicle-groups' : 'vehicles'}/${id}/deletion`).pipe(timeout(15000), takeUntilDestroyed(this.destroyRef)));
      this.deletion.set({ ...result, id, group });
    } catch (error) { this.deleteError.set(error instanceof HttpErrorResponse ? error.error?.message ?? 'Не вдалося підготувати видалення.' : 'Не вдалося підготувати видалення.'); }
    finally { this.deleting.set(false); }
  }
  cancelDelete(event?: Event): void {
    if (this.deleting()) { event?.preventDefault(); return; }
    this.deleteDialog().close(); this.deletion.set(null);
  }
  async remove(): Promise<void> {
    const item = this.deletion(); if (!item || this.deleting()) return;
    this.deleting.set(true); this.deleteError.set('');
    try {
      await firstValueFrom(this.http.get('/api/auth/csrf').pipe(timeout(10000), takeUntilDestroyed(this.destroyRef)));
      await firstValueFrom(this.http.delete(`/api/${item.group ? 'vehicle-groups' : 'vehicles'}/${item.id}`, { headers: { 'If-Match': item.version } }).pipe(timeout(20000), takeUntilDestroyed(this.destroyRef)));
      this.deleteDialog().close(); this.deletion.set(null); await this.refresh();
    } catch (error) { this.deleteError.set(error instanceof HttpErrorResponse ? error.error?.message ?? 'Не вдалося видалити запис. Оновіть список і повторіть спробу.' : 'Не вдалося видалити запис.'); }
    finally { this.deleting.set(false); }
  }
  async logout(): Promise<void> { try { await this.auth.logout(); } catch { this.error.set('Не вдалося завершити сеанс. Повторіть спробу.'); } }
}
