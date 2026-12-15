import { Dialog } from '@openng/optimus-ui/dialog';
import { VehiclesPage } from './vehicles';
import { FormsModule } from '@angular/forms';
import { Checkbox } from '@openng/optimus-ui/checkbox';
import { Textarea } from '@openng/optimus-ui/textarea';
import { InputText } from '@openng/optimus-ui/inputtext';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, Router } from '@angular/router';
import { firstValueFrom, timeout } from 'rxjs';
import { AuthService } from '../auth/auth.service';
import { VehicleSelect } from './vehicle-select';
import { PhotoChange, PhotoEditor } from './photo-editor';

type TextField = 'name' | 'itNo' | 'vincode' | 'licenseNo' | 'assembleYear' | 'driverFullname' | 'driverPhone' | 'driverWorkTime' | 'notes';
type IdField = 'moduleId' | 'brandId' | 'typeId' | 'motorcadeId' | 'deptId' | 'areaId' | 'imageId';
type VehicleData = Record<TextField, string | null> & Record<IdField, number | null> & { groupIds: number[] };
interface Option { id: number; name: string }
interface Card { data: VehicleData; version: string; canManageAssignments: boolean; groups: Option[]; modules: Option[]; catalogs: (Option & { kind: string })[] }

@Component({ selector: 'app-vehicle-editor', imports: [Dialog, VehiclesPage, ButtonDirective, InputText, Textarea, Checkbox, FormsModule, PhotoEditor, VehicleSelect], templateUrl: './vehicle-editor.html', styleUrls: ['../reports/report-wizard.scss', './vehicle-editor.scss'] })
export class VehicleEditorPage {
  readonly section = signal(0);
  readonly canEdit = computed(() => (this.auth.user()?.rights['vehicles'] as {edit?:boolean}|undefined)?.edit === true);
  sections():string[]{return this.isGroup ? ['Основні дані'] : ['Основні дані','Водій і режим роботи','Модуль і групи','Класифікація','Вигляд і нотатки'];}
  closeEditor(visible:boolean):void{if(!visible&&!this.busy())this.cancel();}
  readonly auth = inject(AuthService);
  moduleRights() { return this.auth.user()?.rights['modules'] as {view?:boolean;edit?:boolean} | undefined; }
  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  readonly isGroup = this.route.snapshot.data['group'] === true;
  readonly id = signal(0);
  private requestVersion = 0;
  readonly menuOpen = signal(false);
  readonly card = signal<Card | null>(null);
  readonly data = signal<VehicleData | null>(null);
  readonly groupName = signal('');
  readonly version = signal('');
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly since = signal('');
  readonly till = signal('');
  readonly nextDay = signal(false);
  readonly groupSearch = signal('');
  readonly photoUrl = signal<string | null>(null);
  readonly photoChange = signal<PhotoChange | null>(null);
  readonly visibleGroups = computed(() => this.card()?.groups.filter(g => g.name.toLocaleLowerCase().includes(this.groupSearch().toLocaleLowerCase())) ?? []);
  readonly fields: { key: TextField; label: string }[] = [
    { key: 'name', label: 'Найменування' }, { key: 'itNo', label: 'Технологічний номер' },
    { key: 'vincode', label: 'vin код' }, { key: 'licenseNo', label: 'Держ. номер' }, { key: 'assembleYear', label: 'Рік' },
    { key: 'driverFullname', label: 'ПІБ водія' }, { key: 'driverPhone', label: 'Номер мобільного телефону водія' },
  ];
  readonly catalogs: { key: IdField; kind: string; label: string }[] = [
    { key: 'brandId', kind: 'brand', label: 'Марка авто' }, { key: 'typeId', kind: 'autotype', label: 'Тип авто' },
    { key: 'motorcadeId', kind: 'motorcade', label: 'Автоколона' }, { key: 'deptId', kind: 'department', label: 'Змінність' },
    { key: 'areaId', kind: 'area', label: 'Район експлуатації' },
  ];
  readonly icons = [{ id: 8, name: 'Значок' }, { id: 1, name: 'Седан' }, { id: 2, name: 'Машина для прибирання' },
    { id: 3, name: 'Вантажна машина фургон' }, { id: 4, name: 'Автобус' }, { id: 5, name: 'Фура' }, { id: 6, name: 'Вантажна машина кузов' }, { id: 7, name: 'Міксер' }];
  constructor() {
    this.destroyRef.onDestroy(() => { ++this.requestVersion; this.releasePhoto(); });
    this.route.paramMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(params => { this.id.set(Number(params.get('id'))); void this.load(); });
  }
  options(kind: string): Option[] { return this.card()?.catalogs.filter(c => c.kind === kind) ?? []; }
  hasOption(key: IdField, options: Option[]): boolean { return this.data()?.[key] == null || options.some(o => o.id === this.data()?.[key]); }
  setText(key: TextField, value: string): void { this.data.update(data => data ? { ...data, [key]: value } : data); }
  setId(key: IdField, value: string): void { this.data.update(data => data ? { ...data, [key]: value === '' ? null : Number(value) } : data); }
  toggleGroup(id: number): void { this.data.update(data => data ? { ...data, groupIds: data.groupIds.includes(id) ? data.groupIds.filter(g => g !== id) : [...data.groupIds, id] } : data); }
  workTime(): void { this.setText('driverWorkTime', this.since() || this.till() ? `${this.since() || '00:00'}-${this.till() || '00:00'}${this.nextDay() ? '+1' : ''}` : ''); }
  async load(): Promise<void> {
    const request = ++this.requestVersion, id = this.id();
    this.loading.set(true); this.busy.set(false); this.error.set(''); this.data.set(null); this.card.set(null); this.version.set('');
    this.releasePhoto(); this.photoChange.set(null);
    try {
      if (this.isGroup) {
        const group = await firstValueFrom(this.http.get<{ name: string; version: string }>(`/api/vehicle-groups/${id}/edit`).pipe(timeout(15000), takeUntilDestroyed(this.destroyRef)));
        if (request !== this.requestVersion) return;
        this.groupName.set(group.name); this.version.set(group.version);
      } else {
        const card = await firstValueFrom(this.http.get<Card>(`/api/vehicles/${id}/edit`).pipe(timeout(15000), takeUntilDestroyed(this.destroyRef)));
        if (request !== this.requestVersion) return;
        this.card.set(card); this.data.set(card.data); this.version.set(card.version);
        const time = card.data.driverWorkTime?.match(/^(\d{2}:\d{2})-(\d{2}:\d{2})(\+1)?$/);
        this.since.set(time?.[1] ?? ''); this.till.set(time?.[2] ?? ''); this.nextDay.set(Boolean(time?.[3]));
        if (id !== 0) {
          const image = await firstValueFrom(this.http.get(`/api/vehicles/${id}/photo`, { responseType: 'blob' }).pipe(timeout(15000), takeUntilDestroyed(this.destroyRef)));
          if (request !== this.requestVersion) return;
          if (image?.size > 0) this.photoUrl.set(URL.createObjectURL(image));
        }
      }
    } catch (error) { if (request === this.requestVersion) this.handleError(error); }
    finally { if (request === this.requestVersion) this.loading.set(false); }
  }
  async save(event: Event): Promise<void> {
    event.preventDefault(); if (this.busy() || !this.canEdit()) return;
    const request = this.requestVersion, id = this.id();
    const payload = this.isGroup ? { name: this.groupName(), version: this.version() } : { data: this.data(), version: this.version(), photo: this.photoChange() };
    this.busy.set(true); this.error.set('');
    try {
      await firstValueFrom(this.http.get('/api/auth/csrf').pipe(timeout(10000), takeUntilDestroyed(this.destroyRef)));
      if (request !== this.requestVersion) return;
      await firstValueFrom(this.http.put(`/api/${this.isGroup ? 'vehicle-groups' : 'vehicles'}/${id}`, payload).pipe(timeout(20000), takeUntilDestroyed(this.destroyRef)));
      if (request === this.requestVersion) this.cancel();
    } catch (error) { if (request === this.requestVersion) this.handleError(error); }
    finally { if (request === this.requestVersion) this.busy.set(false); }
  }
  cancel(): void { void this.router.navigate(['/vehicles'], { queryParams: this.isGroup ? { tab: 'groups' } : {} }); }
  private releasePhoto(): void { const url = this.photoUrl(); if (url) URL.revokeObjectURL(url); this.photoUrl.set(null); }
  async logout(): Promise<void> { try { await this.auth.logout(); } catch (error) { this.handleError(error); } }
  private handleError(error: unknown): void {
    if (error instanceof HttpErrorResponse && error.status === 401) { void this.router.navigate(['/login']); return; }
    this.error.set(error instanceof HttpErrorResponse ? error.error?.message ?? (error.status === 403 ? 'Недостатньо прав для редагування.' : error.status === 404 ? 'Запис не знайдено або він недоступний.' : 'Не вдалося виконати дію. Повторіть спробу.') : 'Не вдалося виконати дію.');
  }
}
