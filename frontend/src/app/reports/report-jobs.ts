import {reportPeriod} from './report-period';
import {Component,DestroyRef,computed,inject,signal} from '@angular/core';
import {HttpClient,HttpErrorResponse} from '@angular/common/http';
import {ActivatedRoute} from '@angular/router';
import {Dialog} from '@openng/optimus-ui/dialog';
import {TableModule} from '@openng/optimus-ui/table';
import {DatePipe} from '@angular/common';
import {ButtonDirective} from '@openng/optimus-ui/button';
import {firstValueFrom,timeout} from 'rxjs';
import {takeUntilDestroyed} from '@angular/core/rxjs-interop';
import {TagSearchService} from '../home/tag-search.service';
import {AuthService} from '../auth/auth.service';
import {ReportWizard,ReportRequest,reportTypes} from './report-wizard';
import {ReportItem,ReportMembership} from './report-tree';
// randomUUID is unavailable on HTTP LAN origins. Keep UUID v4 idempotency keys.
function reportRequestId(): string {
  if (typeof crypto.randomUUID === 'function') return crypto.randomUUID();
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, b => b.toString(16).padStart(2, '0')).join('');
  return [hex.slice(0,8), hex.slice(8,12), hex.slice(12,16), hex.slice(16,20), hex.slice(20)].join('-');
}

interface Job{id:string;request:ReportRequest;status:string;createdAt:string;updatedAt:string;completed:number;total:number;stage:string;error:string|null;fileName:string|null;fileSize:number;progress:number}
@Component({selector:'app-report-jobs',imports:[TableModule,Dialog,ButtonDirective,ReportWizard,DatePipe],templateUrl:'./report-jobs.html',styleUrl:'./report-jobs.scss'})
export class ReportJobsPage {
 readonly tags=inject(TagSearchService);readonly matching=computed(()=>this.vehicles().filter(v=>this.tags.matches(v)));
 readonly auth=inject(AuthService);private readonly http=inject(HttpClient);private readonly destroy=inject(DestroyRef);
 readonly allowed=computed(()=>(this.auth.user()?.rights['reports'] as {view?:boolean}|undefined)?.view===true&&this.auth.user()?.username!=='guest');
 readonly canGenerate=computed(()=>this.allowed() && (this.auth.user()?.rights['reports'] as {edit?:boolean})?.edit===true);
 readonly canDelete=computed(()=>this.allowed() && (this.auth.user()?.rights['reports'] as {delete?:boolean})?.delete===true);
 readonly jobs=signal<Job[]>([]);readonly error=signal('');readonly formError=signal('');readonly busy=signal(false);readonly loading=signal(true);readonly optionsLoading=signal(false);readonly acting=signal<string|null>(null);
 readonly deleting=signal<Job|null>(null);readonly deleteError=signal('');
 readonly open=signal(inject(ActivatedRoute).snapshot.data['create']===true);readonly offset=signal(0);readonly hasNext=signal(false);
 readonly vehicles=signal<ReportItem[]>([]);readonly groups=signal<ReportItem[]>([]);readonly memberships=signal<ReportMembership[]>([]);readonly zones=signal<ReportItem[]>([]);
 private listVersion=0;private disposed=false;private timer?:ReturnType<typeof setTimeout>;private pending?:{id:string;request:ReportRequest};
 readonly periodText=reportPeriod;
 constructor(){if(!this.canGenerate())this.open.set(false);this.destroy.onDestroy(()=>{this.disposed=true;clearTimeout(this.timer);});void this.refresh();if(this.allowed())void this.options();}
 readonly vehicleNames=computed(()=>new Map(this.vehicles().map(v=>[v.id,v.displayName||v.name||'[Без назви]'])));
 vehicleList(job:Job):string{return (job.request.vehicles??[]).map(id=>this.vehicleNames().get(id)??(this.optionsLoading()?'Завантаження…':'Недоступний автомобіль')).join(', ')||'—';}
 shortVehicleList(job:Job):string{const text=this.vehicleList(job);return text.length>100?text.slice(0,92).trimEnd()+'… та ін.':text;}
 title(kind:string):string{return reportTypes.find(t=>t.value===kind)?.label??kind;}
 status(job:Job):string{return ({queued:'У черзі',running:job.stage==='excel'?'Створення Excel':'Формується',ready:'Готовий',cancelled:'Скасований',failed:'Помилка'} as Record<string,string>)[job.status]??job.status;}
 async refresh():Promise<void>{
  const version=++this.listVersion;clearTimeout(this.timer);if(!this.allowed()){this.jobs.set([]);this.loading.set(false);return;}
  try{const jobs=await firstValueFrom(this.http.get<Job[]>('/api/report-jobs',{params:{offset:this.offset()}}).pipe(timeout(15000),takeUntilDestroyed(this.destroy)));if(!this.disposed&&version===this.listVersion){this.hasNext.set(jobs.length>50);this.jobs.set(jobs.slice(0,50));this.error.set('');}}
  catch(error){if(!this.disposed&&version===this.listVersion){this.handle(error);}}
  finally{if(version===this.listVersion){this.loading.set(false);if(!this.disposed&&this.allowed())this.timer=setTimeout(()=>void this.refresh(),3000);}}
 }
 async options():Promise<void>{
  this.optionsLoading.set(true);this.formError.set('');
  try{const data=await firstValueFrom(this.http.get<{vehicles:ReportItem[];groups:ReportItem[];memberships:ReportMembership[];geozones:ReportItem[]}>('/api/report-jobs/options').pipe(timeout(15000),takeUntilDestroyed(this.destroy)));this.vehicles.set(data.vehicles);this.groups.set(data.groups??[]);this.memberships.set(data.memberships??[]);this.zones.set(data.geozones??[]);}
  catch{this.vehicles.set([]);this.zones.set([]);this.groups.set([]);this.memberships.set([]);this.formError.set('Не вдалося завантажити доступні об’єкти. Закрийте форму і спробуйте ще раз.');}finally{this.optionsLoading.set(false);}
 }
 create():void{if(!this.canGenerate())return;this.open.set(true);void this.options();}
 async submit(request:ReportRequest):Promise<void>{
  if(this.busy()||!this.canGenerate())return;this.busy.set(true);this.formError.set('');
  if(!this.pending||JSON.stringify(this.pending.request)!==JSON.stringify(request))this.pending={id:reportRequestId(),request};
  try{await firstValueFrom(this.http.get('/api/auth/csrf').pipe(timeout(10000)));await firstValueFrom(this.http.post('/api/report-jobs',this.pending).pipe(timeout(20000),takeUntilDestroyed(this.destroy)));this.pending=undefined;this.open.set(false);this.offset.set(0);await this.refresh();}
  catch(error){this.formError.set(this.message(error));if(error instanceof HttpErrorResponse&&[401,403,404].includes(error.status)){this.vehicles.set([]);this.zones.set([]);this.groups.set([]);this.memberships.set([]);}}
  finally{this.busy.set(false);}
 }
 askDelete(job:Job):void{if(this.acting())return;this.deleteError.set('');this.deleting.set(job);}
 closeDelete():void{if(!this.acting())this.deleting.set(null);}
 async deleteReport():Promise<void>{
  const job=this.deleting();if(!job||this.acting())return;this.acting.set(job.id);this.deleteError.set('');
  try{
   await firstValueFrom(this.http.get('/api/auth/csrf').pipe(timeout(10000)));
   await firstValueFrom(this.http.delete('/api/report-jobs/'+job.id).pipe(timeout(15000),takeUntilDestroyed(this.destroy)));
   ++this.listVersion;clearTimeout(this.timer);this.jobs.update(jobs=>jobs.filter(item=>item.id!==job.id));this.deleting.set(null);
   if(!this.jobs().length&&this.offset()>0)this.offset.update(offset=>Math.max(0,offset-50));
   await this.refresh();
  }catch(error){this.deleteError.set(this.message(error));}finally{this.acting.set(null);}
 }
 async cancel(job:Job):Promise<void>{if(this.acting())return;this.acting.set(job.id);try{await firstValueFrom(this.http.get('/api/auth/csrf').pipe(timeout(10000)));await firstValueFrom(this.http.post('/api/report-jobs/'+job.id+'/cancel',{}).pipe(timeout(15000),takeUntilDestroyed(this.destroy)));await this.refresh();}catch(error){this.handle(error);}finally{this.acting.set(null);}}
 async download(job:Job):Promise<void>{if(this.acting())return;this.acting.set(job.id);try{const blob=await firstValueFrom(this.http.get('/api/report-jobs/'+job.id+'/file',{responseType:'blob'}).pipe(timeout(60000),takeUntilDestroyed(this.destroy)));const url=URL.createObjectURL(blob),a=document.createElement('a');a.href=url;a.download=job.fileName??'report.xlsx';a.click();setTimeout(()=>URL.revokeObjectURL(url),1000);}catch(error){if(error instanceof HttpErrorResponse&&error.error instanceof Blob){try{this.error.set(JSON.parse(await error.error.text()).message??'Не вдалося завантажити звіт.');}catch{this.handle(error);}}else this.handle(error);}finally{this.acting.set(null);}}
 page(delta:number):void{this.offset.update(n=>Math.max(0,n+delta));this.loading.set(true);void this.refresh();}
 private message(error:unknown):string{return error instanceof HttpErrorResponse?(error.error?.message??(error.status===403?'Недостатньо прав для звіту.':error.status===401?'Сеанс завершено. Увійдіть повторно.':'Не вдалося виконати дію. Повторіть спробу.')):'Не вдалося виконати дію. Повторіть спробу.';}
 private handle(error:unknown):void{this.error.set(this.message(error));if(error instanceof HttpErrorResponse&&[401,403].includes(error.status)){this.jobs.set([]);this.open.set(false);}}
}
