import {Component,computed,input,output} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {DatePicker} from '@openng/optimus-ui/datepicker';
import {localDate,dateText} from '../ui/date-input';
@Component({selector:'app-history-calendar',imports:[FormsModule,DatePicker],templateUrl:'./history-calendar.html',styleUrl:'./history-calendar.scss'})
export class HistoryCalendar {
 readonly timeEnabled=input(true);readonly timeEnabledChange=output<boolean>();
 readonly showTimeToggle=input(true);
 readonly startTime=input('00:00');readonly endTime=input('23:59');readonly timeChanged=output<{start:string;end:string}>();
 readonly range=input(false);readonly from=input('');readonly to=input('');readonly changed=output<{from:string;to:string}>();
 private withTime(value:string,time:string):Date|null {
  const date=localDate(value);
  if(this.timeEnabled()&&date&&/^([01]\d|2[0-3]):[0-5]\d$/.test(time)){const [hours,minutes]=time.split(':').map(Number);date.setHours(hours,minutes);}
  return date;
 }
 readonly dates=computed(()=>this.range()?[this.withTime(this.from(),this.startTime()),this.withTime(this.to(),this.endTime())]:this.withTime(this.from(),this.startTime()));
 changeTime(start:string,end:string):void{this.timeChanged.emit({start,end});}
 select(value:Date|Date[]|null):void{
  if(!value){this.changed.emit({from:'',to:''});return;}
  if(Array.isArray(value)){if(value[0] && value[1])this.changed.emit({from:dateText(value[0]),to:dateText(value[1])});}
  else this.changed.emit({from:dateText(value),to:dateText(value)});
 }
}
