import { Component, input } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ToggleSwitch } from '@openng/optimus-ui/toggleswitch';

export const sections = [
  ['map', 'Мапа'], ['vehicles', 'Транспорт'], ['modules', 'GPS-модулі'],
  ['geozones', 'Геозони'], ['routes', 'Маршрути'], ['reports', 'Звіти'], ['users', 'Користувачі']
] as const;
export interface ModuleRights { view: boolean; edit: boolean; delete: boolean }
export type Rights = Record<typeof sections[number][0], ModuleRights>;
export const emptyRights = (): Rights => Object.fromEntries(sections.map(([key]) =>
  [key, { view: false, edit: false, delete: false }])) as Rights;

@Component({
  selector: 'app-access-rights',
  imports: [FormsModule, ToggleSwitch],
  styles: [`
    :host { display:block; min-width:0; }
    .row { display:grid; grid-template-columns:minmax(0,1.35fr) repeat(3,minmax(0,1fr)); align-items:center; min-height:39px;
      border-bottom:1px solid #94a3b833; gap:4px; text-align:center; font-size:14px; }
    .row span:first-child { text-align:left; }
    .permission { display:flex; justify-content:center; align-items:center; color:var(--p-text-muted-color,#64748b); }
    .head, small { color:var(--p-text-muted-color,#64748b); font-size:12px; }
    small { display:block; margin:10px 0; }
    @media(max-width:540px){.row {font-size:12px; overflow-wrap:anywhere} .head {font-size:10px}}
  `],
  template: `
    <div class="row head"><span>Розділ</span><span>Перегляд</span><span>Редагування</span><span>Видалення</span></div>
    @for (item of sections; track item[0]) {
      @if (!integration() || item[0] !== 'users') {
        <div class="row"><span>{{item[1]}}</span>
        @for (action of actions; track action[0]) {
          <div class="permission">
            <p-toggleswitch [disabled]="disabled()" [ariaLabel]="item[1]+' '+action[1]"
              [ngModel]="rights()[item[0]][action[0]]" (ngModelChange)="change(rights()[item[0]],action[0],$event)" />
          </div>
        }</div>
      }
    }
    <small>Для звітів редагування дозволяє формувати та скасовувати звіти.</small>
  `
})
export class AccessRights {
  readonly sections = sections;
  readonly actions = [['view','перегляд'],['edit','редагування'],['delete','видалення']] as const;
  readonly rights = input.required<Rights>();
  readonly disabled = input(false);
  readonly integration = input(false);
  change(row: ModuleRights, action: keyof ModuleRights, value: boolean): void {
    row[action] = value;
    if (value) row.view = true;
    if (action === 'view' && !value) row.edit = row.delete = false;
  }
}
