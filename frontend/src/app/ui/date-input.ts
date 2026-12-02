import {Component, computed, input, output} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {DatePicker} from '@openng/optimus-ui/datepicker';

// Calendar values are local calendar dates, never UTC instants.
export function localDate(value:string):Date|null {
  if(!/^\d{4}-\d{2}-\d{2}$/.test(value))return null;
  const [y,m,d]=value.split('-').map(Number),date=new Date(y,m-1,d);
  return date.getFullYear()===y && date.getMonth()===m-1 && date.getDate()===d?date:null;
}
export function dateText(date:Date|null):string {return date && !isNaN(date.getTime())?`${date.getFullYear()}-${String(date.getMonth()+1).padStart(2,'0')}-${String(date.getDate()).padStart(2,'0')}`:'';}
@Component({selector:'app-date-input',imports:[FormsModule,DatePicker],template:`
  <p-datepicker [ngModel]="date()" (ngModelChange)="changed.emit(dateText($event))" [ngModelOptions]="{standalone:true}"
    dateFormat="dd.mm.yy" [showIcon]="true" [showButtonBar]="true" [minDate]="minimum()" [disabled]="disabled()"
    [inputId]="inputId()" [ariaLabel]="label()" appendTo="body" />
`,styles:':host{display:inline-block;max-width:100%;}'} )
export class DateInput {
  readonly value=input('');readonly min=input('');readonly disabled=input(false);readonly inputId=input<string>();readonly label=input<string>();
  readonly changed=output<string>();readonly date=computed(()=>localDate(this.value()));readonly minimum=computed(()=>localDate(this.min()) ?? undefined);readonly dateText=dateText;
}
