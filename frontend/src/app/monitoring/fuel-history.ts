import { FormsModule } from '@angular/forms';
import { DateInput } from '../ui/date-input';
import { Slider } from '@openng/optimus-ui/slider';
import { Select } from '@openng/optimus-ui/select';
import { InputText } from '@openng/optimus-ui/inputtext';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { Component, ElementRef, computed, effect, inject, input, output, signal, untracked, viewChild } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Subscription, timeout } from 'rxjs';

interface Point { time: string; litres: number | null; status: string }
interface FuelEvent { kind: string; begin: string; end: string; confirmedAt: string; beforeLitres: number; afterLitres: number; litres: number }
interface Result { events?: FuelEvent[]; minimumChangeLitres?: number; sensorId: number; name: string; from: string; until: string; sensors: {id:number;name:string}[]; points: Point[] }

@Component({ imports:[ButtonDirective, InputText, Select, Slider, DateInput, FormsModule], selector:'app-fuel-history', template: `
  <section aria-label="Графік пального">
    <h3>Рівень пального, л</h3>
    <form (submit)="load($event)" class="toolbar">
      <label>Період<p-select ariaLabel="Період" [ngModel]="mode()" (ngModelChange)="mode.set($event); clear()" [ngModelOptions]="{standalone:true}" [options]="selectChoices0()" optionLabel="label" optionValue="value" appendTo="body" /></label>
      <label>{{ mode() === 'day' ? 'Дата' : 'З' }}<app-date-input [value]="from()" (changed)="from.set($event); clear()" /></label>
      @if (mode() === 'period') { <label>До<app-date-input [value]="to()" (changed)="to.set($event); clear()" /></label> }
      @if (options().length) { <label>Датчик<p-select ariaLabel="Датчик" [ngModel]="sensor()" (ngModelChange)="sensor.set(+$event); clear()" [ngModelOptions]="{standalone:true}" [options]="selectChoices1(options())" optionLabel="label" optionValue="value" appendTo="body" /></label> }
      <label>Поріг зміни, л<input pInputText aria-label="Поріг зміни, л" type="number" required min="1" max="10000" step="0.001" [value]="minimum()" (input)="minimum.set(+$any($event.target).value); clear()"></label><button pButton type="submit" class="ui-button ui-widget ui-state-default ui-corner-all" [disabled]="loading()"><span class="ui-button-text">Побудувати</span></button>
      <button pButton type="button" (click)="closed.emit()">Закрити графік</button>
    </form>
    <p class="note">До 31 дня включно. Час бази даних. Історичні вимірювання перераховуються за поточним калібруванням. Розриви понад 15 хвилин, відсутні та некоректні дані не з'єднуються.</p>
    @if (loading()) { <p role="status">Завантаження графіка…</p> }
    @if (error()) { <p role="alert">{{ error() }}</p> }
    @if (result(); as data) {
      <h4>{{ data.name }} · {{ data.from.slice(0,10) }} — {{ (mode() === 'day' ? from() : to()) }}</h4>
      <section aria-label="Ймовірні заправки та зливи">
        <h4>Ймовірні заправки та зливи ({{ events().length }})</h4>
        <p class="note">Поріг: {{ data.minimumChangeLitres ?? minimum() }} л. Порівнюються стійкі рівні з трьох вимірювань до та після зміни. Це припущення за рівнем пального, не підтвердження заправки або зливу; перевірте графік і обставини.</p>
        <div class="event-table"><table><thead><tr><th>Подія</th><th>Інтервал</th><th>До → після, л</th><th>Обсяг, л</th><th></th></tr></thead><tbody>
          @for (event of eventRows(); track event.begin) {
            <tr><td>{{ event.kind === 'refuel' ? 'Заправка?' : 'Злив?' }}</td><td>{{ stamp(event.begin) }} — {{ stamp(event.end) }}<small>Підтверджено вимірюваннями: {{ stamp(event.confirmedAt) }}</small></td><td>{{ number(event.beforeLitres) }} → {{ number(event.afterLitres) }}</td><td>{{ number(event.litres) }}</td><td><button pButton type="button" (click)="showEvent(event)">На графіку</button></td></tr>
          } @empty { <tr><td colspan="5">Подій за заданим порогом не виявлено. Це не виключає змін у пропусках або на межах періоду.</td></tr> }
        </tbody></table></div>
        @if (events().length > 25) { <button pButton type="button" [disabled]="eventPage() === 0" (click)="eventPage.set(eventPage()-1)">Попередні</button><span> {{ eventPage()+1 }} </span><button pButton type="button" [disabled]="(eventPage()+1)*25 >= events().length" (click)="eventPage.set(eventPage()+1)">Наступні</button> }
      </section>
      @if (!data.points.length) { <p role="status">За обраний період вимірювань немає.</p> }
      @else {
        <p>Вимірювань: {{ data.points.length }} · без значення в літрах: {{ invalidCount() }}</p>
        @if (validCount()) {
          <div #chart class="chart"><svg [attr.viewBox]="viewBox()" role="img" aria-label="Графік рівня пального в літрах" (click)="choose($event)">
            <rect x="60" y="20" [attr.width]="chartWidth()-80" height="220" fill="white" stroke="#ddd" />
            @for (fraction of [0,0.5,1]; track fraction) {
              <line x1="60" [attr.x2]="chartWidth()-20" [attr.y1]="240-fraction*220" [attr.y2]="240-fraction*220" stroke="#ddd" />
              <text x="55" [attr.y]="244-fraction*220" text-anchor="end">{{ number(maximum()*fraction) }} л</text>
            }
            <path [attr.d]="path()" fill="none" stroke="#5ba7d1" stroke-width="2" stroke-linecap="round" />
            @if (chosen(); as point) { @if (point.litres !== null) { <circle [attr.cx]="x(point)" [attr.cy]="y(point.litres)" r="4" fill="#424242" /> } }
            <text x="60" y="265">{{ data.from.slice(5,16).replace('T',' ') }}</text><text [attr.x]="chartWidth()-20" y="265" text-anchor="end">{{ data.until.slice(5,16).replace('T',' ') }}</text>
          </svg></div>
        } @else { <p role="status">Немає значень у межах калібрування для побудови графіка.</p> }
        <label class="cursor">Вимірювання<p-slider ariaLabel="Вимірювання" [min]="0" [max]="data.points.length-1" [step]="1" [ngModel]="cursor()" (ngModelChange)="cursor.set(+$event)" [ngModelOptions]="{standalone:true}" /></label>
        @if (chosen(); as point) { <p class="reading" aria-live="polite">{{ point.time.replace('T',' ').slice(0,19) }} · {{ point.litres === null ? reason(point.status) : number(point.litres)+' л' }}</p> }
      }
    }
  </section>`, styles:`.event-table { overflow-x:auto; } table { width:100%; border-collapse:collapse; background:white; font-size:12px; } th,td { padding:7px; border:1px solid #ddd; text-align:left; } th { background:#eee; } td small { display:block; color:#757575; } section { border-top:1px solid #ddd; margin-top:12px; padding-top:10px; } h3 { font-size:16px; } h4 { overflow-wrap:anywhere; } .toolbar { display:flex; flex-wrap:wrap; gap:8px; align-items:end; } label { font-size:12px; min-width:0; } input,select { display:block; box-sizing:border-box; max-width:100%; border:1px solid #bbb; padding:5px; background:white; }  .chart { overflow-x:auto; } svg { width:100%; display:block; background:#fafafa; cursor:crosshair; } svg text { fill:#757575; font-size:11px; } .note { font-size:11px; color:#757575; } .cursor { display:block; } .cursor input { width:100%; } .reading { font-size:13px; } button { cursor:pointer; }`
})
export class FuelHistoryPanel {
  selectChoices0():{value:any;label:string}[]{return [{value:'day',label:'День'},{value:'period',label:'Період'}];}
  selectChoices1(rows:any[]):{value:any;label:string}[]{return [...rows.map((item:any)=>({value:item.id,label:String(item.name)}))];}

  readonly vehicleId=input.required<number>(); readonly initialDate=input(''); readonly closed=output<void>();
  private readonly http=inject(HttpClient); private request?:Subscription;
  private readonly chart = viewChild<ElementRef<HTMLElement>>('chart');
  readonly chartWidth = signal(800);
  readonly viewBox = computed(() => `0 0 ${this.chartWidth()} 280`);
  readonly minimum=signal(20); readonly eventPage=signal(0);
  readonly events=computed(()=>this.result()?.events??[]);
  readonly eventRows=computed(()=>this.events().slice(this.eventPage()*25,this.eventPage()*25+25));
  readonly mode=signal<'day'|'period'>('day'); readonly from=signal(''); readonly to=signal(''); readonly sensor=signal<number|null>(null);
  readonly options=signal<{id:number;name:string}[]>([]); readonly loading=signal(false); readonly error=signal(''); readonly result=signal<Result|null>(null); readonly cursor=signal(0);
  readonly chosen=computed(()=>this.result()?.points[this.cursor()]??null);
  readonly validCount=computed(()=>this.result()?.points.filter(p=>p.litres!==null).length??0);
  readonly invalidCount=computed(()=>(this.result()?.points.length??0)-this.validCount());
  readonly maximum=computed(()=>Math.max(1,this.result()?.points.reduce((m,p)=>Math.max(m,p.litres??0),0)??0));
  readonly path=computed(()=>{
    let path='',previous:Point|null=null;
    for(const point of this.result()?.points??[]) {
      if(point.litres===null) { previous=null; continue; }
      const separate=!previous || this.time(point.time)-this.time(previous.time)>900000;
      path+=`${separate?'M':'L'}${this.x(point).toFixed(2)},${this.y(point.litres).toFixed(2)}${separate?'l0.01,0':''} `; previous=point;
    }
    return path;
  });
  constructor() {
    effect(cleanup => {
      const chart = this.chart(); if (!chart) return;
      const observer = new ResizeObserver(entries => this.chartWidth.set(Math.max(240, entries[0].contentRect.width)));
      observer.observe(chart.nativeElement); cleanup(() => observer.disconnect());
    });
    effect(cleanup=>{
    this.vehicleId(); untracked(()=>{ this.clear(); this.options.set([]); this.sensor.set(null); const now=new Date(); const day=this.initialDate()||`${now.getFullYear()}-${String(now.getMonth()+1).padStart(2,'0')}-${String(now.getDate()).padStart(2,'0')}`; this.from.set(day); this.to.set(day); });
    cleanup(()=>this.request?.unsubscribe());
  }); }
  clear():void { this.request?.unsubscribe(); this.result.set(null); this.error.set(''); this.loading.set(false); this.cursor.set(0); this.eventPage.set(0); }
  load(event:Event):void {
    event.preventDefault(); this.clear(); this.loading.set(true);
    const params:Record<string,string>={minimumChangeLitres:String(this.minimum()),from:this.from(),to:this.mode()==='day'?this.from():this.to()}; if(this.sensor()!==null) params['sensor']=String(this.sensor());
    this.request=this.http.get<Result>(`/api/monitoring/vehicles/${this.vehicleId()}/fuel-history`,{params}).pipe(timeout(35000)).subscribe({next:data=>{this.result.set(data);this.options.set(data.sensors);this.sensor.set(data.sensorId);this.loading.set(false);},error:e=>{this.loading.set(false);if([401,403,404].includes(e.status)) {this.options.set([]);this.sensor.set(null);} this.error.set(e.error?.message||'Не вдалося завантажити графік. Перевірте доступ і повторіть спробу.');}});
  }
  time(value:string):number { return Date.parse(value+'Z'); } // Treat database wall-clock timestamps uniformly, without browser DST conversion.
  stamp(value:string):string { return value.replace('T',' ').slice(0,19); }
  showEvent(event:FuelEvent):void { const index=this.result()?.points.findIndex(p=>p.time===event.end)??-1;if(index>=0)this.cursor.set(index);this.chart()?.nativeElement.scrollIntoView({block:'center',behavior:'smooth'}); }
  x(point:Point):number { const r=this.result()!; return 60+(this.chartWidth()-80)*(this.time(point.time)-this.time(r.from))/(this.time(r.until)-this.time(r.from)); }
  y(litres:number):number { return 240-220*litres/this.maximum(); }
  number(value:number):string { return value.toLocaleString('uk-UA',{maximumFractionDigits:3}); }
  reason(status:string):string { return status==='missing'?'Датчик відсутній у пакеті':status==='out-of-range'?'Поза межами калібрування':'Некоректне значення'; }
  choose(event:MouseEvent):void { const r=this.result();if(!r?.points.length)return; const rect=(event.currentTarget as SVGElement).getBoundingClientRect(); const target=(event.clientX-rect.left)/rect.width*this.chartWidth(); let nearest=0;for(let i=1;i<r.points.length;i++)if(Math.abs(this.x(r.points[i])-target)<Math.abs(this.x(r.points[nearest])-target))nearest=i;this.cursor.set(nearest); }
}
