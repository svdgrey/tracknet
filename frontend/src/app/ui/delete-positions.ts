import {Component, inject, input, signal} from '@angular/core';
import {HttpClient,HttpErrorResponse} from '@angular/common/http';
import {firstValueFrom,timeout} from 'rxjs';
import {Dialog} from '@openng/optimus-ui/dialog';
import {ButtonDirective} from '@openng/optimus-ui/button';
import {InputText} from '@openng/optimus-ui/inputtext';
interface Preview{vehicleId:number;name:string;token:string}
@Component({selector:'app-delete-positions',imports:[Dialog,ButtonDirective,InputText],template:`
<button pButton type="button" [disabled]="id()===null || busy()" (click)="open()">Видалити позиції</button>
<p-dialog header="Видалення історії GPS" [visible]="visible()" (visibleChange)="close()" [modal]="true" [closable]="!busy()" [closeOnEscape]="!busy()" [draggable]="false" [resizable]="false" [style]="{width:'min(640px,96vw)'}" appendTo="body">
@if(busy()){<p role="status">{{deleting()?'Видалення… Не закривайте сторінку.':'Перевірка історії…'}}</p>}
@if(result()!==null){<p role="status">Видалено позицій: {{result()}}.</p>}
@else if(preview();as value){
<p>Транспорт: <strong>{{value.name}}</strong> (ID {{value.vehicleId}})</p>
@if(module()){<p class="warning">Модуль зараз прив’язаний до цього транспорту. Буде видалено всю історію транспорту, зокрема отриману від інших модулів раніше.</p>}
<p><strong>Період: уся збережена історія транспорту.</strong></p>
<p class="warning">Історію позицій і показань датчиків буде видалено без можливості відновлення в застосунку. Поточну позицію транспорту буде очищено. Інший транспорт і сам пристрій залишаться.</p>
<p>Готові файли звітів і збережені маршрути залишаться. Якщо приймання даних увімкнено, нові позиції надходитимуть далі.</p>
@if(step()===0){<button pButton type="button" [disabled]="busy()" (click)="step.set(1)">Продовжити</button>}
@else{<div class="confirmation"><label><input type="checkbox" [checked]="ack()" [disabled]="busy()" (change)="ack.set($any($event.target).checked)"> Розумію, що видаляю всю історію цього транспорту</label><label for="delete-positions-text">Для підтвердження введіть DELETE</label><input pInputText id="delete-positions-text" autocomplete="off" [disabled]="busy()" [value]="confirmation()" (input)="confirmation.set($any($event.target).value)"></div>}
}
@if(error()){<p class="warning" role="alert">{{error()}}</p>}
<ng-template #footer><button pButton type="button" [disabled]="busy()" (click)="close()">{{result()!==null?'Закрити':'Скасувати'}}</button>@if(step()===1 && result()===null){<button pButton type="button" class="danger" [disabled]="busy() || !ack() || confirmation()!=='DELETE' || !preview()" (click)="remove()">Видалити назавжди</button>}</ng-template>
</p-dialog>`,styles:[`.confirmation{display:flex;flex-direction:column;gap:12px;margin-top:20px}.confirmation label:first-child{display:flex;align-items:flex-start;gap:8px}.warning{color:#b42318}.danger{background:#b42318;border-color:#b42318}p{line-height:1.5;overflow-wrap:anywhere}`]})
export class DeletePositions {
 readonly id=input<number|null>(null);readonly module=input(false);
 private readonly http=inject(HttpClient);private path='';
 readonly visible=signal(false);readonly busy=signal(false);readonly deleting=signal(false);readonly preview=signal<Preview|null>(null);readonly step=signal(0);readonly confirmation=signal('');readonly ack=signal(false);readonly error=signal('');readonly result=signal<number|null>(null);
 async open(){if(this.id()===null||this.busy())return;this.path='/api/'+(this.module()?'modules':'vehicles')+'/'+this.id()+'/positions';this.visible.set(true);this.preview.set(null);this.step.set(0);this.confirmation.set('');this.ack.set(false);this.error.set('');this.result.set(null);this.busy.set(true);
 try{this.preview.set(await firstValueFrom(this.http.get<Preview>(this.path+'/deletion').pipe(timeout(125000))));}catch(e){this.fail(e);}finally{this.busy.set(false);}}
 close(){if(!this.busy())this.visible.set(false);}
 async remove(){if(this.busy()||!this.ack()||this.confirmation()!=='DELETE'||!this.preview())return;this.busy.set(true);this.deleting.set(true);this.error.set('');
 try{await firstValueFrom(this.http.get('/api/auth/csrf'));const result=await firstValueFrom(this.http.delete<{deleted:number}>(this.path,{body:{token:this.preview()!.token,confirmation:this.confirmation(),acknowledge:this.ack()}}).pipe(timeout(630000)));this.result.set(result.deleted);}catch(e){this.fail(e);}finally{this.deleting.set(false);this.busy.set(false);}}
 private fail(e:unknown){this.error.set(e instanceof HttpErrorResponse ? e.error?.message ?? 'Не вдалося виконати дію. Перевірте стан історії перед повторною спробою.' : 'Не вдалося виконати дію.');}
}
