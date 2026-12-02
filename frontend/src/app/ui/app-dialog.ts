import {Component,input,output,signal} from '@angular/core';
import {Dialog} from '@openng/optimus-ui/dialog';
@Component({selector:'app-dialog',imports:[Dialog],template:`
  <p-dialog [visible]="visible()" (visibleChange)="requestClose($event)" [modal]="true" [draggable]="false" [resizable]="false"
    [pt]="{root:{'aria-labelledby':labelledBy()}}" [showHeader]="false" [style]="{width:'min(640px, 94vw)'}" appendTo="body">
    <ng-content />
  </p-dialog>
`})
export class AppDialog {
  readonly labelledBy=input<string>();readonly cancel=output<Event>();readonly visible=signal(false);
  showModal():void{this.visible.set(true);}
  close():void{this.visible.set(false);}
  requestClose(visible:boolean):void{if(visible)return;const event=new Event('cancel',{cancelable:true});this.cancel.emit(event);if(!event.defaultPrevented)this.close();}
}
