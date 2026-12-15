import { Component, inject, input, signal, OnInit } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { firstValueFrom, timeout } from 'rxjs';
import { Dialog } from '@openng/optimus-ui/dialog';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { InputText } from '@openng/optimus-ui/inputtext';
import { Checkbox } from '@openng/optimus-ui/checkbox';

import { MultiSelect } from '@openng/optimus-ui/multiselect';
import { AccessRights, Rights, emptyRights, sections } from './access-rights';

interface KeyInfo {
  rights: Rights;
  vehicleGroupIds: number[];
  id: string;
  name: string;
  readOnly: boolean;
  createdAt: string;
  expiresAt: string;
  lastUsedAt: string | null;
  revokedAt: string | null;
}

@Component({
  selector: 'app-user-api-keys',
  imports: [AccessRights, MultiSelect, DatePipe, FormsModule, Dialog, ButtonDirective, InputText, Checkbox],
  templateUrl: './user-api-keys.html',
  styleUrls: ['../reports/report-wizard.scss', './user-api-keys.scss']
})
export class UserApiKeys implements OnInit {
  readonly vehicleGroups = input.required<{ id: number; name: string }[]>();
  readonly canCreate = input.required<boolean>();
  readonly canRevoke = input.required<boolean>();

  private readonly http = inject(HttpClient);
  private readonly url = '/api/management/api-keys';
  readonly keys = signal<KeyInfo[]>([]);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly secret = signal('');
  readonly copied = signal(false);
  readonly pending = signal<KeyInfo | null>(null);
  name = '';
  days = 90;
  readOnly = true;

  editing = false;
  id = '';
  rights = emptyRights();
  groupIds: number[] = [];

  readonly steps = ['Основні дані', 'Права доступу', 'Групи ТС', 'Перевірка'];
  step = 0;

  validDetails(): boolean {
    return !!this.name.trim() && this.name.length <= 100 && Number.isInteger(this.days) && this.days >= 1 && this.days <= 365;
  }

  goTo(index: number): void {
    if (this.busy() || (index > 0 && !this.validDetails())) return;
    this.error.set('');
    this.step = index;
  }

  selectedGroups(): string {
    return this.vehicleGroups().filter(group => this.groupIds.includes(group.id)).map(group => group.name).join(', ');
  }

  grants(): string[] {
    return sections.flatMap(([key, title]) => {
      const rights = this.rights[key];
      if (key === 'users' || !rights.view) return [];
      const actions = ['перегляд'];
      if (rights.edit) actions.push(key === 'reports' ? 'формування' : 'редагування');
      if (rights.delete) actions.push('видалення');
      return [title + ' — ' + actions.join(', ')];
    });
  }

  open(key?: KeyInfo): void {
    this.step = 0;
    this.error.set('');
    this.id = key?.id ?? '';
    this.name = key?.name ?? '';
    this.days = 90;
    this.readOnly = key?.readOnly ?? true;
    this.rights = key ? structuredClone(key.rights) : emptyRights();
    this.groupIds = [...(key?.vehicleGroupIds ?? [])];
    this.editing = true;
  }

  close(): void {
    this.editing = false;
    this.pending.set(null);
    this.secret.set('');
    this.error.set('');
  }

  ngOnInit(): void { this.load(); }

  load(): void {
    this.run(async () => this.keys.set(await firstValueFrom(this.http.get<KeyInfo[]>(this.url).pipe(timeout(15000)))));
  }

  expired(key: KeyInfo): boolean { return Date.parse(key.expiresAt) <= Date.now(); }

  private async csrf(): Promise<void> {
    await firstValueFrom(this.http.get('/api/auth/csrf').pipe(timeout(10000)));
  }

  submit(): void {
    if (this.busy() || !this.validDetails()) return;
    if (!this.id && this.step < this.steps.length - 1) {
      this.goTo(this.step + 1);
      return;
    }
    this.run(async () => {
      await this.csrf();
      const input = { name: this.name.trim(), readOnly: this.readOnly, rights: this.rights, vehicleGroupIds: this.groupIds };
      if (this.id) {
        await firstValueFrom(this.http.put(this.url + '/' + this.id, input).pipe(timeout(15000)));
        this.keys.update(keys => keys.map(k => k.id === this.id ? {...k, ...input} : k));
        this.editing = false;
        return;
      }
      const response = await firstValueFrom(this.http.post<{ key: KeyInfo; secret: string }>(this.url,
        { ...input, validDays: this.days }).pipe(timeout(15000)));
      this.keys.update(keys => [response.key, ...keys]);
      this.copied.set(false);
      this.secret.set(response.secret);
      this.name = '';
      this.readOnly = true;
    });
  }

  async copy(): Promise<void> {
    try {
      await navigator.clipboard.writeText(this.secret());
      this.copied.set(true);
    } catch {
      this.error.set('Виділіть ключ і скопіюйте його вручну.');
    }
  }

  revoke(key: KeyInfo): void {
    this.run(async () => {
      await this.csrf();
      await firstValueFrom(this.http.delete(this.url + '/' + key.id).pipe(timeout(15000)));
      this.pending.set(null);
      this.keys.update(keys => keys.map(k => k.id === key.id ? { ...k, revokedAt: new Date().toISOString() } : k));
    });
  }

  private async run(action: () => Promise<void>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try { await action(); }
    catch (e) {
      this.error.set(e instanceof HttpErrorResponse && e.error?.message ||
        'Не вдалося виконати дію. Оновіть список ключів перед повторною спробою.');
    } finally { this.busy.set(false); }
  }
}
