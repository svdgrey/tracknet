import {Component,computed,effect,input,output,signal} from '@angular/core';
import {Tree} from '@openng/optimus-ui/tree';
import {PrimeTemplate,TreeNode} from '@openng/optimus-ui/api';

export interface TreeVehicle {id:number;name:string;displayName?:string;licenseNo:string|null;speed:number|null;moduleState:boolean|null}
interface Counts {moving:number;stopped:number;offline:number;total:number}
interface Branch {key:string;name:string;counts:Counts;children:Branch[];vehicles:TreeVehicle[]}
const counts=(rows:TreeVehicle[]):Counts=>{
  const result={moving:0,stopped:0,offline:0,total:rows.length};
  for(const row of rows) {if(row.moduleState!==true)result.offline++;else if((row.speed??0)>1)result.moving++;else result.stopped++;}
  return result;
};

@Component({selector:'app-transport-tree',imports:[Tree,PrimeTemplate],templateUrl:'./transport-tree.html',styleUrl:'./transport-tree.scss'})
export class TransportTree {
  readonly trackNode=(_:number,node:TreeNode)=>node.key;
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
    if(direct.length)groups.push({key:'ungrouped',name:'Без групи',counts:counts(direct),children:[],vehicles:direct.filter(v=>visible.has(v.id))});
    return {key:'root',name:'Підприємство',counts:total,children:groups,vehicles:[]};
  });
  readonly nodes=computed<TreeNode[]>(()=>{
    const branch=(b:Branch):TreeNode=>({key:b.key,label:b.name,expanded:this.expanded().has(b.key),data:{counts:b.counts},
      children:[...b.children.map(branch),...b.vehicles.map(v=>({key:b.key+'-vehicle-'+v.id,label:v.displayName?.trim() || v.name?.trim() || v.licenseNo?.trim() || '[Без назви]',leaf:true,data:{vehicle:v}}))]});
    return [branch(this.root())];
  });
  readonly selection=computed(()=>{
    let found:TreeNode|undefined;
    const visit=(n:TreeNode)=>{if(this.folderSelection()?n.key===this.folderSelection():n.data?.vehicle?.id===this.selectedId())found=n;n.children?.forEach(visit);};this.nodes().forEach(visit);return found;
  });
  expand(node:TreeNode,open:boolean):void{this.expanded.update(previous=>{const next=new Set(previous);if(open)next.add(node.key!);else next.delete(node.key!);return next;});}
  choose(node:TreeNode):void{if(node.data?.vehicle){this.folderSelection.set(null);this.selected.emit(node.data.vehicle.id);}else this.folderSelection.set(node.key!);}
  color(v:TreeVehicle):string {return v.moduleState!==true?'grey':(v.speed??0)>1?'green':'orange';}
  open(event:MouseEvent|KeyboardEvent,id:number):void {this.context.emit({event,id});}
}
