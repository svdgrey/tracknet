import { FormsModule } from '@angular/forms';
import { Select } from '@openng/optimus-ui/select';
import { InputText } from '@openng/optimus-ui/inputtext';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { Component, DestroyRef, effect, inject, input, output, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom, timeout } from 'rxjs';

interface Point { raw: number; litres: number }
interface Curve { id: number; name: string; encoding: string; points: Point[] }
interface Card { version: string; moduleId: number | null; curves: Curve[] }

@Component({ imports:[ButtonDirective, InputText, Select, FormsModule], selector: 'app-fuel-calibration', template: `
  <section aria-label="Калібрування пального">
    <h3>Калібрування пального</h3>
    <p>Введіть контрольні точки «сире значення → літри» за результатами тарування бака. Значення між точками обчислюються лінійно; за межами таблиці літри не показуються.</p>
    @if (error()) { <p role="alert">{{ error() }}</p> }
    @if (!card() && !error()) { <p role="status">Завантаження…</p> }
    @if (card(); as value) {
      <p>GPS-модуль: {{ value.moduleId ?? 'не призначено' }}. Після заміни модуля калібрування потрібно задати заново.</p>
      <form (submit)="save($event)"><fieldset [disabled]="busy()">
      @for (curve of curves(); track $index; let i = $index) {
        <fieldset class="curve"><legend>Датчик {{ i + 1 }}</legend>
          <label>Назва<input pInputText class="ui-inputtext ui-widget" required maxlength="100" [value]="curve.name" (input)="change(i, 'name', $any($event.target).value)"></label>
          <label>AVL ID<input pInputText class="ui-inputtext ui-widget" required type="number" min="1" max="65535" step="1" [value]="curve.id" (input)="change(i, 'id', $any($event.target).value)"></label>
          <label>Формат<p-select class="ui-inputtext ui-widget" [ngModel]="curve.encoding" (ngModelChange)="change(i, 'encoding', $event)" [ngModelOptions]="{standalone:true}" [options]="selectChoices0()" optionLabel="label" optionValue="value" appendTo="body" /></label>
          <div class="points"><table><thead><tr><th>Сире значення</th><th>Літри</th><th></th></tr></thead><tbody>
          @for (point of curve.points; track $index; let j = $index) {
            <tr><td><input pInputText aria-label="Сире значення" required type="number" min="0" max="4294967295" step="1" [value]="point.raw" (input)="pointChange(i,j,'raw',$any($event.target).value)"></td><td><input pInputText aria-label="Літри" required type="number" min="0" max="100000" step="0.001" [value]="point.litres" (input)="pointChange(i,j,'litres',$any($event.target).value)"></td><td><button pButton type="button" aria-label="Видалити точку" [disabled]="curve.points.length <= 2" (click)="removePoint(i,j)">×</button></td></tr>
          }</tbody></table></div>
          <button pButton type="button" [disabled]="curve.points.length >= 200" (click)="addPoint(i)">Додати точку</button>
          <button pButton type="button" (click)="remove(i)">Видалити калібрування датчика</button>
        </fieldset>
      } @empty { <p>Калібрування не задано.</p> }
      <div class="actions"><button pButton type="button" [disabled]="curves().length >= 16 || value.moduleId === null" (click)="add()">Додати датчик</button><button pButton class="ui-button ui-widget ui-state-default ui-corner-all" type="submit"><span class="ui-button-text">Зберегти калібрування</span></button></div>
      </fieldset></form>
    }
    <button pButton type="button" [disabled]="busy()" (click)="refresh()">Оновити форму</button>
    <button pButton type="button" [disabled]="busy()" (click)="closed.emit()">Закрити</button>
  </section>`, styles: `section { margin-top:12px; border:1px solid #ddd; background:white; padding:12px; } h3 { font-size:16px; } p { font-size:12px; } fieldset { border:0; margin:0; padding:0; min-width:0; } .curve { border:1px solid #ddd; padding:10px; margin-bottom:12px; } label { display:block; margin:6px 0; } label input,select { display:block; width:100%; box-sizing:border-box; } table { width:100%; border-collapse:collapse; } th,td { border:1px solid #ddd; padding:5px; text-align:left; } th { background:#eee; } td input { width:100%; box-sizing:border-box; min-width:0; } button { cursor:pointer; margin:4px 6px 4px 0; } .actions { display:flex; flex-wrap:wrap; gap:6px; }`
})
export class FuelCalibrationEditor {
  selectChoices0():{value:any;label:string}[]{return [{value:'uint8',label:'Без знака, 1 байт (CAN %)'},{value:'uint16',label:'Без знака, 2 байти'},{value:'int16',label:'Зі знаком, 2 байти (LLS)'},{value:'uint32',label:'Без знака, 4 байти'}];}

  readonly vehicleId = input.required<number>();
  readonly closed = output<void>();
  readonly saved = output<void>();
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  readonly card = signal<Card | null>(null);
  readonly curves = signal<Curve[]>([]);
  readonly error = signal(''); readonly busy = signal(false); readonly reload = signal(0);
  constructor() {
    effect(cleanup => {
      const id = this.vehicleId(); this.reload(); this.card.set(null); this.curves.set([]); this.error.set('');
      const request = this.http.get<Card>(`/api/vehicles/${id}/fuel-calibration`).pipe(timeout(15000)).subscribe({ next: card => { this.card.set(card); this.curves.set(card.curves); }, error: e => this.error.set(e.error?.message || 'Калібрування недоступне.') });
      cleanup(() => request.unsubscribe());
    });
  }
  refresh(): void { this.reload.update(x => x + 1); }
  change(i: number, key: 'name' | 'id' | 'encoding', value: string): void { this.curves.update(rows => rows.map((c,n) => n === i ? { ...c, [key]: key === 'id' ? (value === '' ? NaN : +value) : value } : c)); }
  pointChange(i: number, j: number, key: 'raw' | 'litres', value: string): void { this.curves.update(rows => rows.map((c,n) => n === i ? { ...c, points:c.points.map((p,k) => k === j ? { ...p, [key]: value === '' ? NaN : +value } : p) } : c)); }
  add(): void { this.curves.update(rows => [...rows, { id:201, name:'Пальне', encoding:'int16', points:[{raw:0,litres:0},{raw:0,litres:0}] }]); }
  remove(i: number): void { this.curves.update(rows => rows.filter((_,n) => n !== i)); }
  addPoint(i: number): void { this.curves.update(rows => rows.map((c,n) => n === i ? { ...c, points:[...c.points,{raw:0,litres:0}] } : c)); }
  removePoint(i: number,j: number): void { this.curves.update(rows => rows.map((c,n) => n === i ? { ...c, points:c.points.filter((_,k)=>k!==j) } : c)); }
  async save(event: Event): Promise<void> {
    event.preventDefault(); if (this.busy() || !this.card()) return;
    this.busy.set(true); this.error.set('');
    const id = this.vehicleId(), body = {version:this.card()!.version,curves:this.curves()};
    try {
      await firstValueFrom(this.http.get('/api/auth/csrf').pipe(timeout(10000),takeUntilDestroyed(this.destroyRef)));
      const card = await firstValueFrom(this.http.put<Card>(`/api/vehicles/${id}/fuel-calibration`,body).pipe(timeout(20000),takeUntilDestroyed(this.destroyRef)));
      this.card.set(card); this.curves.set(card.curves); this.saved.emit();
    } catch (e: any) { if ([401,403,404].includes(e.status)) { this.card.set(null); this.curves.set([]); } this.error.set(e.error?.message || 'Не вдалося зберегти калібрування.'); }
    finally { this.busy.set(false); }
  }
}

