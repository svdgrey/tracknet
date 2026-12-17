import {reportPeriod} from './report-period';
import {AuthService} from '../auth/auth.service';
import {inject,Component,computed,input,model,output,signal} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {Dialog} from '@openng/optimus-ui/dialog';
import {ButtonDirective} from '@openng/optimus-ui/button';
import {InputText} from '@openng/optimus-ui/inputtext';
import {DateInput,localDate,dateText} from '../ui/date-input';
import {ReportTree,ReportItem,ReportMembership} from './report-tree';

export interface ReportRequest {kind:string;vehicles:number[];from:string;to:string;zones:number[];at?:string;maxSpeed?:number}
export const reportTypes=[{value:'combined',label:'Поїздки і стоянки'},{value:'stops',label:'По зупинкам'},{value:'daily',label:'За робочим часом'},{value:'summary',label:'Пройденого рейсу'},{value:'geozones',label:'По контрольним зонам'},{value:'geozone-stops',label:'По зупинкам в контрольній зоні'},{value:'module-state',label:'За станом трекерів'},{value:'speeding',label:'Перевищення швидкості'}];
@Component({selector:'app-report-wizard',imports:[FormsModule,Dialog,ButtonDirective,InputText,DateInput,ReportTree],templateUrl:'./report-wizard.html',styleUrl:'./report-wizard.scss'})
export class ReportWizard {
  readonly visible=model(false);
  readonly fleet=input.required<ReportItem[]>();
  readonly items=input<ReportItem[]>([]);readonly groups=input<ReportItem[]>([]);readonly memberships=input<ReportMembership[]>([]);
  readonly busy=input(false);readonly error=input('');readonly loading=input(false);
  readonly submitted=output<ReportRequest>();
  private readonly auth = inject(AuthService, { optional: true });
  private canView(key: string): boolean {
    return (this.auth?.user()?.rights[key] as {view?:boolean})?.view === true;
  }
  readonly types = reportTypes.filter(t => t.value === 'module-state' ? this.canView('modules') && this.canView('geozones') :
    !['geozones','geozone-stops','summary'].includes(t.value) || this.canView('geozones'));
  readonly kind=signal('combined');readonly zones=input<ReportItem[]>([]);readonly zoneIds=signal<number[]>([]);readonly time=signal('12:00');
  readonly needsZones=computed(()=>['geozones','geozone-stops'].includes(this.kind()));
  readonly maxSpeed=signal<number|null>(60);
  readonly title=computed(()=>this.types.find(t=>t.value===this.kind())!.label);
  readonly step=signal(0);readonly search=signal('');readonly selected=signal<number[]>([]);
  readonly mode=signal<'day'|'period'>('day');readonly from=signal(dateText(new Date()));readonly to=signal(dateText(new Date()));
  readonly steps=['Тип звіту','Транспорт','Період','Перевірка'];
  readonly filtered=computed(()=>this.items().filter(v=>(v.displayName||v.name).toLocaleLowerCase().includes(this.search().trim().toLocaleLowerCase())));
  readonly selectedItems=computed(()=>this.items().filter(v=>this.selected().includes(v.id)));
  readonly singleDay=computed(()=>this.mode()==='day'||this.kind()==='daily'||this.kind()==='module-state');
  readonly until=computed(()=>this.mode()==='day'||this.kind()==='daily'||this.kind()==='module-state'?this.from():this.to());
  readonly periodText=computed(()=>reportPeriod({kind:this.kind(),from:this.from(),to:this.until(),at:this.from()+'T'+this.time()}));
  readonly validation=computed(()=>{
    if(this.kind()==='speeding'&&(!Number.isInteger(this.maxSpeed())||this.maxSpeed()!<1||this.maxSpeed()!>300))return 'Вкажіть максимальну швидкість: ціле число від 1 до 300 км/год.';
    if(!this.selectedItems().length)return 'Оберіть хоча б один автомобіль.';
    if(this.selectedItems().length>50)return 'Оберіть не більше 50 автомобілів.';
    if(this.needsZones()&&!this.zoneIds().some(id=>this.zones().some(z=>z.id===id)))return 'Оберіть геозони.';
    if(this.kind()==='module-state'&&!/^([01]\d|2[0-3]):[0-5]\d$/.test(this.time()))return 'Вкажіть коректний час.';
    const from=localDate(this.from()),to=localDate(this.until());
    if(!from||!to)return 'Вкажіть коректні дати.';
    const days=(Date.UTC(to.getFullYear(),to.getMonth(),to.getDate())-Date.UTC(from.getFullYear(),from.getMonth(),from.getDate()))/86400000;
    return days<0?'Кінець періоду не може бути раніше початку.':days>=31?'Період має бути не більше 31 дня.':'';
  });
  submit():void{if(!this.validation()&&!this.busy()&&!this.loading())this.submitted.emit({kind:this.kind(),zones:this.needsZones()?this.zoneIds().filter(id=>this.zones().some(z=>z.id===id)):[],at:this.kind()==='module-state'?this.from()+'T'+this.time():undefined,maxSpeed:this.kind()==='speeding'?this.maxSpeed()!:undefined,vehicles:this.selectedItems().map(v=>v.id),from:this.from(),to:this.until()});}
}
