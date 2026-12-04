import { MultiSelect } from '@openng/optimus-ui/multiselect';

import { Dialog } from '@openng/optimus-ui/dialog';
import { TableModule } from '@openng/optimus-ui/table';
import { TabsModule } from '@openng/optimus-ui/tabs';
import { Select } from '@openng/optimus-ui/select';
import { ToggleSwitch } from '@openng/optimus-ui/toggleswitch';
import { Checkbox } from '@openng/optimus-ui/checkbox';
import { InputText } from '@openng/optimus-ui/inputtext';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { Component, inject, signal, DestroyRef } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, Router } from '@angular/router';
import { firstValueFrom, timeout } from 'rxjs';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { AuthService } from '../auth/auth.service';

interface ModuleRights { view: boolean; edit: boolean; delete: boolean }
type Rights = Record<'map' | 'vehicles' | 'users', ModuleRights>;
interface User { id: number; username: string; firstname: string; lastname: string; email: string; enabled: boolean; groupId: number | null }
interface Group { id: number; name: string; system: boolean; vehiclePattern: string | null; rights: Rights }
interface Options { groups: Group[]; vehicleGroups: { id: number; name: string }[] }
const emptyRights = (): Rights => ({ map: { view: false, edit: false, delete: false }, vehicles: { view: false, edit: false, delete: false }, users: { view: false, edit: false, delete: false } });

@Component({ selector: 'app-users', imports: [MultiSelect, ButtonDirective, InputText, Checkbox, ToggleSwitch, Select, TabsModule, TableModule, Dialog, FormsModule], templateUrl: './users.html', styleUrls: ['../reports/report-wizard.scss','./users.scss'] })
export class UsersPage {
  formDisabled():boolean{return this.busy() || !this.can('edit') || (this.editor === 'user' ? this.user.id === this.auth.user()?.id : this.group.system || this.group.id === this.auth.user()?.groupId);}
  selectChoices0(rows:any[]):{value:any;label:string}[]{return [{value:null,label:'Не вибрано'},...rows.map((g:any)=>({value:g.id,label:String(g.name)}))];}

  readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  readonly busy = signal(false);
  readonly loaded = signal(false);
  readonly error = signal('');
  readonly users = signal<User[]>([]);
  readonly options = signal<Options>({ groups: [], vehicleGroups: [] });
  readonly editor = this.route.snapshot.data['editor'] as 'user' | 'group' | undefined;

  readonly editorSection=signal(0);
  editorSections():string[]{return this.editor==='user'?['Обліковий запис','Особисті дані','Доступ']:['Основні дані','Права доступу'];}
  closeEditor(visible:boolean):void{if(!visible&&!this.busy())this.cancel();}
  readonly modules = [{ key: 'map', label: 'Мапа' }, { key: 'vehicles', label: 'Транспорт' }, { key: 'users', label: 'Користувачі' }] as const;
  readonly actions = ['view', 'edit', 'delete'] as const;
  tab: 'users' | 'groups' = this.editor === 'group' || this.route.snapshot.queryParamMap.get('tab') === 'groups' ? 'groups' : 'users';
  selected: number | null = null;
  confirmDelete = false;
  user: User = { id: 0, username: '', firstname: '', lastname: '', email: '', enabled: true, groupId: null };
  password = '';
  vehicleGroupIds: number[] = [];
  group: Group = { id: 0, name: '', system: false, vehiclePattern: '', rights: emptyRights() };
  sortKey: 'username' | 'lastname' | 'email' = 'username';
  descending = false;
  constructor() { this.route.paramMap.pipe(takeUntilDestroyed(inject(DestroyRef))).subscribe(() => { void this.load(); }); }
  can(action: keyof ModuleRights): boolean { return (this.auth.user()?.rights['users'] as ModuleRights | undefined)?.[action] === true; }
  groupName(id: number | null): string { return this.options().groups.find(g => g.id === id)?.name ?? ''; }
  toggleVisibility(id: number): void { this.vehicleGroupIds = this.vehicleGroupIds.includes(id) ? this.vehicleGroupIds.filter(value => value !== id) : [...this.vehicleGroupIds, id]; }
  protectedSelection(): boolean {
    return this.tab === 'users' ? this.selected === this.auth.user()?.id :
      this.options().groups.some(g => g.id === this.selected && (g.system || g.id === this.auth.user()?.groupId));
  }
  async load(): Promise<void> {
    this.loaded.set(false); this.error.set(''); this.selected = null;
    try {
      const [users, options] = await Promise.all([
        firstValueFrom(this.http.get<User[]>('/api/management/users').pipe(timeout(15000))),
        firstValueFrom(this.http.get<Options>('/api/management/options').pipe(timeout(15000))),
      ]);
      this.users.set(users); this.options.set(options);
      const id = Number(this.route.snapshot.paramMap.get('id') ?? '0');
      if (this.editor === 'user' && id !== 0) {
        const user = users.find(u => u.id === id);
        if (!user) throw new Error('Користувача не знайдено.');
        this.user = { ...user }; this.password = '';
        this.vehicleGroupIds = await firstValueFrom(this.http.get<number[]>(`/api/management/users/${id}/visibility`));
      }
      if (this.editor === 'group' && id !== 0) {
        const group = options.groups.find(g => g.id === id);
        if (!group) throw new Error('Групу не знайдено.');
        this.group = structuredClone(group);
      }
      this.loaded.set(true);
    } catch (error) { this.handleError(error); }
  }
  sortedUsers(): User[] {
    return [...this.users()].sort((a, b) => a[this.sortKey].localeCompare(b[this.sortKey]) * (this.descending ? -1 : 1));
  }
  sort(key: typeof this.sortKey): void { this.descending = this.sortKey === key ? !this.descending : false; this.sortKey = key; }
  changeTab(tab: 'users' | 'groups'): void { this.tab = tab; this.selected = null; this.error.set(''); }
  edit(id: number): void { void this.router.navigate([this.tab === 'users' ? '/user' : '/usergroup', id]); }
  cancel(): void { void this.router.navigate(['/users'], { queryParams: { tab: this.editor === 'group' ? 'groups' : this.tab } }); }
  private async csrf(): Promise<void> { await firstValueFrom(this.http.get('/api/auth/csrf').pipe(timeout(10000))); }
  async save(): Promise<void> {
    if (this.formDisabled()) return;
    this.busy.set(true); this.error.set('');
    try {
      await this.csrf();
      const path = this.editor === 'user' ? `users/${this.user.id}` : `groups/${this.group.id}`;
      const payload = this.editor === 'user' ? { ...this.user, password: this.password || null, vehicleGroupIds: this.vehicleGroupIds } : this.group;
      await firstValueFrom(this.http.put(`/api/management/${path}`, payload).pipe(timeout(120000)));
      this.password = ''; this.cancel();
    } catch (error) {
      // Keep the persisted id after an incomplete provider operation: retry must never create another account.
      if (error instanceof HttpErrorResponse && error.error?.userId) this.user.id = error.error.userId;
      this.password = ''; this.handleError(error);
    } finally { this.busy.set(false); }
  }
  async remove(): Promise<void> {
    if (this.selected === null || this.busy()) return;
    this.busy.set(true); this.error.set(''); this.confirmDelete = false;
    try {
      await this.csrf();
      await firstValueFrom(this.http.delete(`/api/management/${this.tab}/${this.selected}`).pipe(timeout(120000)));
      await this.load();
    } catch (error) { this.handleError(error); }
    finally { this.busy.set(false); }
  }
  async logout(): Promise<void> { try { await this.auth.logout(); } catch (error) { this.handleError(error); } }
  private handleError(error: unknown): void {
    if (error instanceof HttpErrorResponse) {
      if (error.status === 401) { void this.router.navigate(['/login']); return; }
      this.error.set(error.status === 403 ? 'Недостатньо прав.' : error.error?.message ?? 'Не вдалося виконати дію. Оновіть список і перевірте стан запису.');
    } else this.error.set(error instanceof Error ? error.message : 'Не вдалося виконати дію.');
  }
}
