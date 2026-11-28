import {Component,ElementRef,computed,effect,inject,input,output,signal} from '@angular/core';
@Component({selector:'app-history-calendar',templateUrl:'./history-calendar.html',styleUrl:'./history-calendar.scss',host:{'(document:click)':'outside($event)','(keydown.escape)':'close()'}})
export class HistoryCalendar {
  readonly Math=Math;
  readonly range=input(false);readonly from=input('');readonly to=input('');
  readonly changed=output<{from:string;to:string}>();
  readonly opened=signal(false);readonly text=signal('');readonly invalid=signal(false);
  readonly month=signal(0);readonly year=signal(2026);readonly start=signal('');readonly end=signal('');
  readonly view=signal<'days'|'months'|'years'>('days');
  readonly months=['Січ','Лют','Бер','Кві','Тра','Чер','Лип','Сер','Вер','Жов','Лис','Гру'];readonly weekdays=['Пн','Вт','Ср','Чт','Пт','Сб','Нд'];
  private readonly element=inject(ElementRef<HTMLElement>);
  readonly years=computed(()=>Array.from({length:25},(_,i)=>Math.max(1000,Math.min(9975,this.year()-12))+i));
  readonly cells=computed(()=>{
    const first=new Date(Date.UTC(this.year(),this.month(),1));const offset=(first.getUTCDay()+6)%7;
    return Array.from({length:42},(_,i)=>{const d=new Date(Date.UTC(this.year(),this.month(),1-offset+i));return {date:this.iso(d),day:d.getUTCDate(),outside:d.getUTCMonth()!==this.month(),sunday:i%7===6};});
  });
  constructor(){effect(()=>{this.text.set(this.from()?this.format(this.from())+(this.range()?' - '+this.format(this.to()):''):'');this.opened.set(false);this.invalid.set(false);});}
  format(date:string):string{return date?`${date.slice(8,10)}.${date.slice(5,7)}.${date.slice(0,4)}`:'';}
  private iso(d:Date):string{return d.toISOString().slice(0,10);}
  today():string {const d=new Date();return `${d.getFullYear()}-${String(d.getMonth()+1).padStart(2,'0')}-${String(d.getDate()).padStart(2,'0')}`;}
  toggle():void {if(this.opened()){this.close();return;}const date=this.from()||this.today();this.year.set(Number(date.slice(0,4)));this.month.set(Number(date.slice(5,7))-1);this.start.set(this.from());this.end.set(this.range()?this.to():this.from());this.view.set('days');this.opened.set(true);}
  close():void {this.opened.set(false);}
  outside(event:Event):void {if(!this.element.nativeElement.contains(event.target as Node))this.close();}
  move(months:number):void {const date=new Date(Date.UTC(this.year(),this.month()+months,1));if(date.getUTCFullYear()<1000 || date.getUTCFullYear()>9999)return;this.year.set(date.getUTCFullYear());this.month.set(date.getUTCMonth());}
  pick(date:string):void {
    if(!this.range()){this.commit(date,date);return;}
    if(this.end() || !this.start() || date<this.start()){this.start.set(date);this.end.set('');return;}
    this.end.set(date);this.commit(this.start(),date);
  }
  commit(from:string,to:string):void {this.text.set(from?this.format(from)+(this.range()?' - '+this.format(to):''):'');this.invalid.set(false);this.close();this.changed.emit({from,to});}
  clear():void {this.start.set('');this.end.set('');this.commit('','');}
  edit(value:string):void {
    this.text.set(value);if(!value){this.clear();return;}
    const parts=this.range()?value.split(' - '):[value];const dates=parts.map(p=>this.parse(p));
    const valid=dates.length===(this.range()?2:1) && dates.every(Boolean) && (!this.range() || dates[1]!>=dates[0]!);
    this.invalid.set(!valid);if(valid)this.commit(dates[0]!,dates.at(-1)!);
  }
  private parse(text:string):string|null {const match=/^(\d{2})\.(\d{2})\.(\d{4})$/.exec(text);if(!match || Number(match[3])<1000)return null;const iso=`${match[3]}-${match[2]}-${match[1]}`;const d=new Date(iso+'T00:00:00Z');return !isNaN(d.getTime()) && this.iso(d)===iso?iso:null;}
  selectMonth(index:number):void {this.month.set(index);this.view.set('days');}
  selectYear(year:number):void {this.year.set(year);this.view.set('days');}
}
