import {Component,computed,effect,input,output,signal} from '@angular/core';
import {NgTemplateOutlet} from '@angular/common';

export interface TreeVehicle {id:number;name:string;displayName?:string;licenseNo:string|null;speed:number|null;moduleState:boolean|null}
interface Counts {moving:number;stopped:number;offline:number;total:number}
interface Branch {key:string;name:string;counts:Counts;children:Branch[];vehicles:TreeVehicle[]}
const counts=(rows:TreeVehicle[]):Counts=>{
  const result={moving:0,stopped:0,offline:0,total:rows.length};
  for(const row of rows) {if(row.moduleState!==true)result.offline++;else if((row.speed??0)>1)result.moving++;else result.stopped++;}
  return result;
};

@Component({selector:'app-transport-tree',imports:[NgTemplateOutlet],templateUrl:'./transport-tree.html',styleUrl:'./transport-tree.scss'})
export class TransportTree {
  readonly vehicles=input.required<TreeVehicle[]>();
  readonly groups=input.required<{id:number;name:string}[]>();
  readonly memberships=input.required<{vehicleId:number;groupId:number}[]>();
  readonly matching=input.required<number[]>();
  readonly selectedId=input<number|null>(null);
  readonly selected=output<number>();
  readonly context=output<{event:MouseEvent|KeyboardEvent;id:number}>();
  readonly expanded=signal(new Set(['root']));
  readonly folderSelection=signal<string|null>(null);
  constructor(){effect(()=>{this.selectedId();this.folderSelection.set(null);});}
  readonly root=computed<Branch>(()=>{
    const rows=[...new Map(this.vehicles().map(v=>[v.id,v])).values()].sort((a,b)=>a.name.localeCompare(b.name)||a.id-b.id);
    const visible=new Set(this.matching()),assigned=new Set<number>();
    const groups=this.groups().map(group=>{
      const ids=new Set(this.memberships().filter(m=>m.groupId===group.id).map(m=>m.vehicleId));
      const members=rows.filter(v=>ids.has(v.id));members.forEach(v=>assigned.add(v.id));
      return {key:`group-${group.id}`,name:group.name,counts:counts(members),children:[],vehicles:members.filter(v=>visible.has(v.id))};
    }).filter(g=>g.counts.total>0).sort((a,b)=>a.name.localeCompare(b.name)||a.key.localeCompare(b.key));
    // Direct grants outside visible groups must not disappear from the new protected API.
    const direct=rows.filter(v=>!assigned.has(v.id)),total=counts(direct);
    for(const group of groups)for(const key of ['moving','stopped','offline','total'] as const)total[key]+=group.counts[key];
    return {key:'root',name:'Підприємство',counts:total,children:groups,vehicles:direct.filter(v=>visible.has(v.id))};
  });
  toggle(key:string):void {this.expanded.update(old=>{const next=new Set(old);if(next.has(key))next.delete(key);else next.add(key);return next;});}
  choose(id:number):void {this.folderSelection.set(null);this.selected.emit(id);}
  color(v:TreeVehicle):string {return v.moduleState!==true?'grey':(v.speed??0)>1?'green':'orange';}
  open(event:MouseEvent|KeyboardEvent,id:number):void {this.context.emit({event,id});}
  key(event:KeyboardEvent):void {
    if(!['ArrowDown','ArrowUp','ArrowLeft','ArrowRight','Home','End'].includes(event.key))return;
    const target=event.target as HTMLElement,key=target.dataset['node'];if(!key)return;
    event.preventDefault();const tree=event.currentTarget as HTMLElement;
    const nodes=Array.from(tree.querySelectorAll<HTMLElement>('[data-node]'));
    const index=nodes.indexOf(target),branch=target.dataset['branch'];
    if(event.key==='ArrowRight' && branch && !this.expanded().has(key)){this.toggle(key);return;}
    if(event.key==='ArrowRight') {
      if(branch)requestAnimationFrame(()=>{if(tree.isConnected)Array.from(tree.querySelectorAll<HTMLElement>('[data-node]')).find(n=>n.dataset['parent']===key)?.focus();});
      return;
    }
    if(event.key==='ArrowLeft') {
      if(branch && this.expanded().has(key))this.toggle(key);
      else nodes.find(n=>n.dataset['node']===target.dataset['parent'])?.focus();
      return;
    }
    nodes[event.key==='Home'?0:event.key==='End'?nodes.length-1:Math.max(0,Math.min(nodes.length-1,index+(event.key==='ArrowUp'?-1:1)))]?.focus();
  }
}
