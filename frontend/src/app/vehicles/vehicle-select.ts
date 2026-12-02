import {Component,computed,input,output} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {Select} from '@openng/optimus-ui/select';
@Component({selector:'app-vehicle-select',imports:[FormsModule,Select],templateUrl:'./vehicle-select.html',styleUrl:'./vehicle-select.scss'})
export class VehicleSelect {
 readonly controlId=input.required<string>();readonly label=input.required<string>();readonly options=input.required<{id:number;name:string}[]>();
 readonly value=input<number|null>(null);readonly disabled=input(false);readonly icons=input(false);readonly nullable=input(true);readonly changed=output<string>();
 readonly choices=computed(()=>{
  const rows:{id:number|null;name:string}[]=[...this.options()];
  if(this.value()!==null && !rows.some(r=>r.id===this.value()))rows.unshift({id:this.value(),name:'Поточне значення (недоступне)'});
  if(this.nullable())rows.unshift({id:null,name:'[Не вибраний]'});return rows;
 });
 choose(id:number|null):void{if(!this.disabled())this.changed.emit(id===null?'':String(id));}
}
