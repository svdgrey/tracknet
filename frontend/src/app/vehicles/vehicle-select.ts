import {Component,ElementRef,computed,effect,inject,input,output,signal} from '@angular/core';
@Component({selector:'app-vehicle-select',templateUrl:'./vehicle-select.html',styleUrl:'./vehicle-select.scss',host:{'(document:click)':'outside($event)','(keydown.escape)':'close($event)'}})
export class VehicleSelect {
  readonly controlId=input.required<string>();readonly label=input.required<string>();readonly options=input.required<{id:number;name:string}[]>();
  readonly value=input<number|null>(null);readonly disabled=input(false);readonly icons=input(false);readonly nullable=input(true);
  readonly changed=output<string>();readonly above=signal(false);readonly opened=signal(false);readonly query=signal('');
  readonly selectedLabel=computed(()=>this.options().find(o=>o.id===this.value())?.name ?? (this.value()===null?'[Не вибраний]':'Поточне значення (недоступне)'));
  readonly filtered=computed(()=>this.options().filter(o=>o.name.toLocaleLowerCase().includes(this.query().trim().toLocaleLowerCase())));
  private readonly element=inject<ElementRef<HTMLElement>>(ElementRef);
  constructor(){effect(()=>{if(this.disabled())this.opened.set(false);});}
  toggle():void {if(this.disabled())return;const box=this.element.nativeElement.getBoundingClientRect();this.above.set(innerHeight-box.bottom<246 && box.top>246);this.opened.update(v=>!v);this.query.set('');if(this.opened())setTimeout(()=>this.element.nativeElement.querySelector<HTMLInputElement>('input')?.focus());}
  choose(value:number|null):void {if(this.disabled())return;this.changed.emit(value===null?'':String(value));this.opened.set(false);this.focus();}
  close(event:Event):void {event.stopPropagation();event.preventDefault();if(this.opened()){this.opened.set(false);this.focus();}}
  outside(event:Event):void {if(!this.element.nativeElement.contains(event.target as Node))this.opened.set(false);}
  private focus():void {this.element.nativeElement.querySelector<HTMLButtonElement>('.selection')?.focus();}
  move(event:KeyboardEvent):void {
    if(!['ArrowDown','ArrowUp','Home','End'].includes(event.key))return;event.preventDefault();
    const items=Array.from(this.element.nativeElement.querySelectorAll<HTMLButtonElement>('[role=option]'));if(!items.length)return;
    const index=items.indexOf(event.target as HTMLButtonElement);items[event.key==='Home'?0:event.key==='End'?items.length-1:Math.max(0,Math.min(items.length-1,index+(event.key==='ArrowDown'?1:-1)))]?.focus();
  }
}

