import { RowsViewport } from '../ui/rows-viewport';
import { FormsModule } from '@angular/forms';
import { TableModule } from '@openng/optimus-ui/table';
import { InputText } from '@openng/optimus-ui/inputtext';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { AppDialog } from '../ui/app-dialog';
import { Component, DestroyRef, ElementRef, computed, inject, signal, viewChild } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { combineLatest, firstValueFrom, timeout } from 'rxjs';
import { AuthService } from '../auth/auth.service';

interface Catalog { id: number; name: string; locale: string; localizedName: string | null }
interface Item { id: number; value: string; version: string }
@Component({ selector: 'app-catalogs', imports: [RouterLink, RowsViewport, ButtonDirective, InputText, TableModule, AppDialog, FormsModule], templateUrl: './catalogs.html', styleUrls: ['../vehicles/vehicles.scss', '../vehicles/vehicle-editor.scss', './catalogs.scss'] })
export class CatalogsPage {
  hasLanguages(name:string):boolean{return this.catalogs().filter(c=>c.name===name).length>1;}
  private readonly route = inject(ActivatedRoute);
  readonly routeName = signal<string | null>(null);
  readonly auth = inject(AuthService); private readonly http = inject(HttpClient); private readonly destroy = inject(DestroyRef);
 readonly catalogs = signal<Catalog[]>([]); readonly catalog = signal(0); readonly rows = signal<Item[]>([]);
  readonly selected = signal<Item | null>(null); readonly busy = signal(false); readonly loading = signal(false); readonly error = signal(''); readonly system = signal(false);
  readonly title = computed(() => { const c = this.catalogs().find(c => c.id === this.catalog()); return c?.localizedName || c?.name || 'Довідники'; });
  readonly canEdit = computed(() => this.system() && (this.auth.user()?.rights['vehicles'] as { edit?: boolean })?.edit === true);
  readonly canDelete = computed(() => this.system() && (this.auth.user()?.rights['vehicles'] as { delete?: boolean })?.delete === true);
  readonly action = signal<'edit' | 'delete'>('edit'); readonly item = signal<Item | null>(null); readonly value = signal(''); readonly dialogError = signal('');
  private readonly dialog = viewChild<AppDialog>('dialog'); private generation = 0;
  constructor() {
    combineLatest([this.route.paramMap,this.route.queryParamMap]).pipe(takeUntilDestroyed()).subscribe(([params,query]) => {
      this.dialog()?.close(); this.item.set(null); this.value.set('');
      this.routeName.set(params.get('name')); this.catalog.set(Number(query.get('catalog')) || 0); void this.load();
    });
    this.destroy.onDestroy(() => ++this.generation);
  }
  async load(): Promise<void> {
    const generation = ++this.generation; this.loading.set(true); this.error.set(''); this.rows.set([]); this.selected.set(null);
    try {
      const names = await this.request(this.http.get<{ canManage: boolean; items: Catalog[] }>('/api/catalogs'));
      if (generation !== this.generation) return;
      this.catalogs.set(names.items); this.system.set(names.canManage);
      if (this.routeName()) {
        const matches = names.items.filter(c => c.name === this.routeName());
        if (!matches.length) { this.catalog.set(0); this.error.set('Довідник не знайдено.'); return; }
        this.catalog.set((matches.find(c=>c.id===this.catalog())??matches[0]).id);
      }
      if (!names.items.some(c => c.id === this.catalog())) this.catalog.set(names.items[0]?.id ?? 0);
      if (this.catalog()) { const rows = await this.request(this.http.get<Item[]>(`/api/catalogs/${this.catalog()}`)); if (generation === this.generation) this.rows.set(rows); }
    } catch (error) { if (generation === this.generation) this.error.set(this.message(error)); }
    finally { if (generation === this.generation) this.loading.set(false); }
  }
  open(action: 'edit' | 'delete', item: Item | null): void {
    if (this.busy()) return; this.action.set(action); this.item.set(item); this.value.set(item?.value ?? ''); this.dialogError.set(''); this.dialog()?.showModal();
  }
  close(event?: Event): void { if (this.busy()) { event?.preventDefault(); return; } this.dialog()?.close(); this.item.set(null); }
  async submit(event: Event): Promise<void> {
    event.preventDefault(); if (this.busy()) return;
    this.busy.set(true); this.dialogError.set(''); const item = this.item(), catalog = this.catalog();
    try {
      await this.request(this.http.get('/api/auth/csrf'));
      if (this.action() === 'delete' && item) await this.request(this.http.delete(`/api/catalogs/${catalog}/${item.id}`, { headers: { 'If-Match': item.version } }));
      else await this.request(this.http.put(`/api/catalogs/${catalog}/${item?.id ?? 0}`, { value: this.value(), version: item?.version ?? null }));
      this.dialog()?.close(); this.item.set(null); await this.load();
    } catch (error) { this.dialogError.set(this.message(error)); }
    finally { this.busy.set(false); }
  }
  private request<T>(request: import('rxjs').Observable<T>): Promise<T> { return firstValueFrom(request.pipe(timeout(20000), takeUntilDestroyed(this.destroy))); }
  private message(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      if ([401,403].includes(error.status)) { ++this.generation; this.loading.set(false); this.rows.set([]); this.catalogs.set([]); this.selected.set(null); this.system.set(false); this.item.set(null); this.value.set(''); this.dialog()?.close(); this.error.set('Недостатньо прав або сеанс завершено.'); }
      return error.error?.message ?? (error.status === 403 ? 'Недостатньо прав.' : 'Не вдалося виконати дію. Оновіть довідник.');
    }
    return 'Не вдалося виконати дію. Повторіть спробу.';
  }
  async logout(): Promise<void> { await this.auth.logout(); }
}
