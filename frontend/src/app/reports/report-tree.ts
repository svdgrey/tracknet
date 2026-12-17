import {enterprise,vehicleBranches,vehicleLabel} from '../vehicles/vehicle-tree';
import { Component, computed, input, linkedSignal, output, signal, Signal } from '@angular/core';
import { Tree } from '@openng/optimus-ui/tree';
import { TreeNode } from '@openng/optimus-ui/api';

export interface ReportItem { id:number; name:string; displayName?:string }
export interface ReportMembership { vehicleId:number; groupId:number }

export function vehicleSelection(items: Signal<ReportItem[]>) {
  return linkedSignal<ReportItem[], number[]>({
    source: items,
    computation: (visible, previous) => {
      const ids = new Set(visible.map(v => v.id));
      return previous?.value.filter(id => ids.has(id)) ?? [];
    }
  });
}

@Component({selector:'app-report-tree', imports:[Tree], template:`
  <p-tree [trackBy]="trackNode" [value]="nodes()" selectionMode="checkbox" [selection]="selection()"
    (onNodeSelect)="choose($event.node,true)" (onNodeUnselect)="choose($event.node,false)"
    (onNodeExpand)="expand($event.node,true)" (onNodeCollapse)="expand($event.node,false)"
    [ariaLabel]="label()" emptyMessage="Немає доступних записів" />
`})
export class ReportTree {
  readonly trackNode=(_:number,node:TreeNode)=>node.key;
  readonly items=input<ReportItem[]>([]);
  readonly groups=input<ReportItem[]>([]);
  readonly memberships=input<ReportMembership[]>([]);
  readonly selected=input<number[]>([]);
  readonly label=input(enterprise);
  readonly fleet=input<ReportItem[]>();
  readonly changed=output<number[]>();
  private readonly expanded=signal<Record<string,boolean>>({root:true});
  readonly nodes=computed<TreeNode[]>(()=>{
    const items=this.items(),expanded=this.expanded(),fleet=this.fleet();
    const leaf=(item:ReportItem,key:string):TreeNode=>({key,label:vehicleLabel(item),data:item.id,leaf:true});
    const children:TreeNode[]=fleet
      ? vehicleBranches(fleet,this.groups(),this.memberships(),new Set(items.map(v=>v.id)))
        .map(({key,name,vehicles})=>({key,label:name,expanded:expanded[key] ?? false,
          children:vehicles.map(v=>leaf(v,key+'-vehicle-'+v.id)),selectable:vehicles.length>0}))
      : items.map(v=>leaf(v,'zone:'+v.id));
    return [{key:'root',label:this.label(),expanded:expanded['root'],children,selectable:items.length>0}];
  });
  readonly selection=computed<TreeNode[]>(()=>{
    const selected=new Set(this.selected()), selection:TreeNode[]=[];
    const visit=(node:TreeNode):[number,number]=>{
      const totals:[number,number]=node.leaf?[1,selected.has(node.data)?1:0]: (node.children ?? []).map(visit).reduce<[number,number]>((a,b)=>[a[0]+b[0],a[1]+b[1]],[0,0]);
      node.partialSelected=totals[1]>0 && totals[1]<totals[0];
      if(totals[0]>0 && totals[0]===totals[1])selection.push(node);
      return totals;
    };this.nodes().forEach(visit);return selection;
  });
  expand(node:TreeNode,value:boolean):void{this.expanded.update(state=>({...state,[node.key!]:value}));}
  choose(node:TreeNode,checked:boolean):void{
    const ids=new Set(this.selected()),visible=new Set(this.items().map(v=>v.id));
    const visit=(n:TreeNode)=>{if(n.leaf && visible.has(n.data)){if(checked)ids.add(n.data);else ids.delete(n.data);}n.children?.forEach(visit);};
    visit(node);this.changed.emit([...ids]);
  }
}
