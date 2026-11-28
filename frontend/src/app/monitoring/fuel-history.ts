import { Component, ElementRef, computed, effect, inject, input, output, signal, untracked, viewChild } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Subscription, timeout } from 'rxjs';

interface Point { time: string; litres: number | null; status: string }
interface Result { sensorId: number; name: string; from: string; until: string; sensors: {id:number;name:string}[]; points: Point[] }

@Component({ selector:'app-fuel-history', template: `
  <section aria-label="Графік пального">
    <h3>Рівень пального, л</h3>
    <form (submit)="load($event)" class="toolbar">
      <label>Період<select aria-label="Період" [value]="mode()" (change)="mode.set($any($event.target).value); clear()"><option value="day">День</option><option value="period">Період</option></select></label>
      <label>{{ mode() === 'day' ? 'Дата' : 'З' }}<input type="date" required [value]="from()" (change)="from.set($any($event.target).value); clear()"></label>
      @if (mode() === 'period') { <label>До<input type="date" required [value]="to()" (change)="to.set($any($event.target).value); clear()"></label> }
      @if (options().length) { <label>Датчик<select aria-label="Датчик" [value]="sensor()" (change)="sensor.set(+$any($event.target).value); clear()">@for (item of options(); track item.id) { <option [value]="item.id">{{ item.name }}</option> }</select></label> }
      <button type="submit" class="ui-button ui-widget ui-state-default ui-corner-all" [disabled]="loading()"><span class="ui-button-text">Побудувати</span></button>
      <button type="button" (click)="closed.emit()">Закрити графік</button>
    </form>
    <p class="note">До 31 дня включно. Час бази даних. Історичні вимірювання перераховуються за поточним калібруванням. Розриви понад 15 хвилин, відсутні та некоректні дані не з'єднуються.</p>
    @if (loading()) { <p role="status">Завантаження графіка…</p> }
    @if (error()) { <p role="alert">{{ error() }}</p> }
    @if (result(); as data) {
      <h4>{{ data.name }} · {{ data.from.slice(0,10) }} — {{ (mode() === 'day' ? from() : to()) }}</h4>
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
        <label class="cursor">Вимірювання<input type="range" min="0" [max]="data.points.length-1" step="1" [value]="cursor()" (input)="cursor.set(+$any($event.target).value)"></label>
        @if (chosen(); as point) { <p class="reading" aria-live="polite">{{ point.time.replace('T',' ').slice(0,19) }} · {{ point.litres === null ? reason(point.status) : number(point.litres)+' л' }}</p> }
      }
    }
  </section>`, styles:`section { border-top:1px solid #ddd; margin-top:12px; padding-top:10px; } h3 { font-size:16px; } h4 { overflow-wrap:anywhere; } .toolbar { display:flex; flex-wrap:wrap; gap:8px; align-items:end; } label { font-size:12px; min-width:0; } input,select { display:block; box-sizing:border-box; max-width:100%; border:1px solid #bbb; padding:5px; background:white; }  .chart { overflow-x:auto; } svg { width:100%; display:block; background:#fafafa; cursor:crosshair; } svg text { fill:#757575; font-size:11px; } .note { font-size:11px; color:#757575; } .cursor { display:block; } .cursor input { width:100%; } .reading { font-size:13px; } button { cursor:pointer; }`
})
export class FuelHistoryPanel {
  readonly vehicleId=input.required<number>(); readonly initialDate=input(''); readonly closed=output<void>();
  private readonly http=inject(HttpClient); private request?:Subscription;
  private readonly chart = viewChild<ElementRef<HTMLElement>>('chart');
  readonly chartWidth = signal(800);
  readonly viewBox = computed(() => `0 0 ${this.chartWidth()} 280`);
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
  clear():void { this.request?.unsubscribe(); this.result.set(null); this.error.set(''); this.loading.set(false); this.cursor.set(0); }
  load(event:Event):void {
    event.preventDefault(); this.clear(); this.loading.set(true);
    const params:Record<string,string>={from:this.from(),to:this.mode()==='day'?this.from():this.to()}; if(this.sensor()!==null) params['sensor']=String(this.sensor());
    this.request=this.http.get<Result>(`/api/monitoring/vehicles/${this.vehicleId()}/fuel-history`,{params}).pipe(timeout(35000)).subscribe({next:data=>{this.result.set(data);this.options.set(data.sensors);this.sensor.set(data.sensorId);this.loading.set(false);},error:e=>{this.loading.set(false);if([401,403,404].includes(e.status)) {this.options.set([]);this.sensor.set(null);} this.error.set(e.error?.message||'Не вдалося завантажити графік. Перевірте доступ і повторіть спробу.');}});
  }
  time(value:string):number { return Date.parse(value+'Z'); } // Treat database wall-clock timestamps uniformly, without browser DST conversion.
  x(point:Point):number { const r=this.result()!; return 60+(this.chartWidth()-80)*(this.time(point.time)-this.time(r.from))/(this.time(r.until)-this.time(r.from)); }
  y(litres:number):number { return 240-220*litres/this.maximum(); }
  number(value:number):string { return value.toLocaleString('uk-UA',{maximumFractionDigits:3}); }
  reason(status:string):string { return status==='missing'?'Датчик відсутній у пакеті':status==='out-of-range'?'Поза межами калібрування':'Некоректне значення'; }
  choose(event:MouseEvent):void { const r=this.result();if(!r?.points.length)return; const rect=(event.currentTarget as SVGElement).getBoundingClientRect(); const target=(event.clientX-rect.left)/rect.width*this.chartWidth(); let nearest=0;for(let i=1;i<r.points.length;i++)if(Math.abs(this.x(r.points[i])-target)<Math.abs(this.x(r.points[nearest])-target))nearest=i;this.cursor.set(nearest); }
}
