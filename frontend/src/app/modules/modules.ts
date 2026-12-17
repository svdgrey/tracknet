import { TagSearchService } from '../home/tag-search.service';
import { InputText } from '@openng/optimus-ui/inputtext';
import { Dialog } from '@openng/optimus-ui/dialog';

import { FormsModule } from '@angular/forms';
import { TableModule } from '@openng/optimus-ui/table';
import { Select } from '@openng/optimus-ui/select';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { AppDialog } from '../ui/app-dialog';
import { Component, DestroyRef, ElementRef, computed, inject, signal, viewChild } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { firstValueFrom, timeout } from 'rxjs';
import { AuthService } from '../auth/auth.service';

interface Option { id: number; name: string }
interface Row { acceptData: boolean; id: number; manufacturer: string | null; deviceName: string | null; serialNo: string | null; imei: string | null; state: boolean; switchTime: string | null; updateTime: string | null; version: string | null; type: number | null; vehicles: Option[] }
interface Fields { acceptData: boolean; manufacturer: string | null; deviceName: string | null; serialNo: string | null; imei: string | null; vehicleId: number | null }
interface Card { data: Fields; version: string; state: boolean; firmware: string | null; type: number | null; updateTime: string | null; switchTime: string | null; assignmentConflict: boolean; vehicles: Option[] }

@Component({ selector: 'app-modules', imports: [InputText, Dialog, ButtonDirective, Select, TableModule, AppDialog, FormsModule], templateUrl: './modules.html', styleUrls: ['../vehicles/vehicles.scss', '../reports/report-wizard.scss', './modules.scss'] })
export class ModulesPage {
  private readonly tags = inject(TagSearchService);
  readonly assignmentOptions = computed(() => [
    {value:'', label:'[Не призначено]'},
    ...(this.card()?.vehicles ?? [])
      .filter(vehicle => vehicle.id === this.card()?.data.vehicleId || this.tags.matches(vehicle))
      .map(vehicle => ({value:vehicle.id, label:vehicle.name}))
  ]);

  readonly section = signal(0);
  readonly sections = ['Пристрій', 'Транспорт', 'Стан і версія ПЗ'];
  readonly passportFields = [{key:'serialNo',label:'Серійний номер'},{key:'imei',label:'IMEI'},{key:'manufacturer',label:'Виробник'},{key:'deviceName',label:'Назва пристрою'}] as const;
  closeEditor(visible:boolean):void{if(!visible&&!this.busy())this.cancel();}
  readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  private generation = 0;

  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly rows = signal<Row[]>([]);
  readonly system = signal(false);
  readonly canEdit = computed(() => (this.auth.user()?.rights['modules'] as { edit?: boolean })?.edit === true);
  readonly canDelete = computed(() => {
    const rights = this.auth.user()?.rights['modules'] as { view?: boolean; delete?: boolean } | undefined;
    return rights?.view === true && rights.delete === true;
  });
  readonly id = signal<number | null>(null);
  readonly card = signal<Card | null>(null);
  readonly data = signal<Fields>({ serialNo: '', imei: '', vehicleId: null, manufacturer: '', deviceName: '', acceptData: true });
  readonly search = signal('');
  readonly descending = signal(false);
  readonly selected = signal<number | null>(null);
  readonly filtered = computed(() => {
    const term = this.search().trim().toLocaleLowerCase();
    return this.rows().filter(r => !term || [r.serialNo, r.imei, r.manufacturer, r.deviceName, ...r.vehicles.map(v => v.name)].some(s => s?.toLocaleLowerCase().includes(term)))
      .sort((a, b) => ((a.serialNo ?? '').localeCompare(b.serialNo ?? '', 'uk', { numeric: true }) || a.id - b.id) * (this.descending() ? -1 : 1));
  });
  private readonly dialog = viewChild.required<AppDialog>('deleteDialog');
  readonly deletion = signal<{ id: number; name: string; version: string } | null>(null);
  readonly deleteError = signal('');
  constructor() {
    this.destroyRef.onDestroy(() => { ++this.generation; });
    this.route.paramMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(params => {
      this.id.set(params.has('id') ? Number(params.get('id')) : null); if(this.id() !== null && this.id()! <= 0){this.cancel();return;} void this.load();
    });
  }
  async load(): Promise<void> {
    const generation = ++this.generation, id = this.id();
    this.loading.set(true); this.error.set(''); this.card.set(null); this.rows.set([]); this.system.set(false); this.selected.set(null);
    try {
      {
        const value = await firstValueFrom(this.http.get<{ canManage: boolean; items: Row[] }>('/api/modules').pipe(timeout(15000), takeUntilDestroyed(this.destroyRef)));
        if (generation === this.generation) { this.rows.set(value.items); this.system.set(value.canManage); }
      }
      if (id !== null) {
        const value = await firstValueFrom(this.http.get<Card>(`/api/modules/${id}/edit`).pipe(timeout(15000), takeUntilDestroyed(this.destroyRef)));
        if (generation === this.generation) { this.card.set(value); this.data.set(value.data); }
      }
    } catch (error) { if (generation === this.generation) this.error.set(this.message(error)); }
    finally { if (generation === this.generation) this.loading.set(false); }
  }
  accept(value:boolean):void{this.data.update(d=>({...d,acceptData:value}));}
  assign(value: string): void { this.data.update(d => ({ ...d, vehicleId: value === '' ? null : Number(value) })); }
  edit(id: number): void { void this.router.navigate(['/module', id]); }
  trace(id: number, event: Event): void {
    event.stopPropagation();
    if (!this.canEdit()) return;
    const popup = window.open(`/modules/${id}/trace`, `tracknet-trace-${id}`, 'popup,width=1100,height=760,resizable=yes,scrollbars=yes');
    if (popup) { popup.opener = null; popup.focus(); }
    else this.error.set('Дозвольте спливні вікна для відкриття трейсу пристрою.');
  }
  cancel(): void { void this.router.navigate(['/modules']); }
  timestamp(value: string | null): string { return value ? value.replace('T', ' ').substring(0, 19) : '—'; }
  async save(event: Event): Promise<void> {
    event.preventDefault(); if (this.busy() || !this.card() || !this.canEdit() || this.id() === null || this.id()! <= 0) return;
    const generation = this.generation, id = this.id(), payload = { data: this.data(), version: this.card()!.version };
    this.busy.set(true); this.error.set('');
    try {
      await this.csrf();
      if (generation !== this.generation) return;
      await firstValueFrom(this.http.put(`/api/modules/${id}`, payload).pipe(timeout(20000), takeUntilDestroyed(this.destroyRef)));
      if (generation === this.generation) this.cancel();
    } catch (error) { if (generation === this.generation) this.error.set(this.message(error)); }
    finally { this.busy.set(false); }
  }
  async confirmDelete(): Promise<void> {
    const id = this.selected(); if (id === null || this.busy()) return;
    this.deletion.set(null); this.deleteError.set(''); this.busy.set(true); this.dialog().showModal();
    try {
      const value = await firstValueFrom(this.http.get<{ name: string; version: string }>(`/api/modules/${id}/deletion`).pipe(timeout(15000), takeUntilDestroyed(this.destroyRef)));
      this.deletion.set({ ...value, id });
    } catch (error) { this.deleteError.set(this.message(error)); }
    finally { this.busy.set(false); }
  }
  close(event?: Event): void { if (this.busy()) { event?.preventDefault(); return; } this.dialog().close(); this.deletion.set(null); }
  async remove(): Promise<void> {
    const item = this.deletion(); if (!item || this.busy()) return;
    this.busy.set(true); this.deleteError.set('');
    try {
      await this.csrf();
      await firstValueFrom(this.http.delete(`/api/modules/${item.id}`, { headers: { 'If-Match': item.version } }).pipe(timeout(20000), takeUntilDestroyed(this.destroyRef)));
      this.dialog().close(); this.deletion.set(null); await this.load();
    } catch (error) { this.deleteError.set(this.message(error)); }
    finally { this.busy.set(false); }
  }
  private csrf(): Promise<unknown> { return firstValueFrom(this.http.get('/api/auth/csrf').pipe(timeout(10000), takeUntilDestroyed(this.destroyRef))); }
  private message(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      if (error.status === 401) void this.router.navigate(['/login']);
      return error.error?.message ?? (error.status === 403 ? 'Недостатньо прав для керування модулями.' : error.status === 404 ? 'Модуль не знайдено або він недоступний.' : 'Не вдалося виконати дію. Оновіть сторінку.');
    }
    return 'Не вдалося виконати дію. Повторіть спробу.';
  }
  async logout(): Promise<void> { try { await this.auth.logout(); } catch (error) { this.error.set(this.message(error)); } }
}
