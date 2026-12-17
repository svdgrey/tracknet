export interface VehicleItem { id:number; name:string; displayName?:string; licenseNo?:string|null }
export interface VehicleMembership { vehicleId:number; groupId:number }
export const enterprise = 'Підприємство';

export function vehicleLabel(v:VehicleItem):string {
  return v.displayName?.trim() || v.name?.trim() || v.licenseNo?.trim() || '[Без назви]';
}

// Build branches before filtering so search never moves a vehicle or changes group totals.
export function vehicleBranches<T extends VehicleItem>(
  vehicles:T[], groups:{id:number;name:string}[], memberships:VehicleMembership[], visible:Set<number>
) {
  const rows = [...new Map(vehicles.map(v => [v.id,v])).values()]
    .sort((a,b) => a.name.localeCompare(b.name) || a.id-b.id);
  const members = new Map(groups.map(g => [g.id, [] as T[]]));
  const links = new Map<number,Set<number>>();
  for (const {vehicleId,groupId} of memberships) {
    if (!members.has(groupId)) continue;
    if (!links.has(vehicleId)) links.set(vehicleId,new Set());
    links.get(vehicleId)!.add(groupId);
  }
  const direct:T[] = [];
  for (const v of rows) {
    const ids = links.get(v.id);
    if (!ids) direct.push(v);
    else for (const id of ids) members.get(id)!.push(v);
  }
  const branch = (key:string,name:string,all:T[]) =>
    ({key,name,all,vehicles:all.filter(v => visible.has(v.id))});
  const branches = groups.map(g => branch('group-'+g.id,g.name,members.get(g.id)!))
    .filter(g => g.all.length)
    .sort((a,b) => a.name.localeCompare(b.name) || a.key.localeCompare(b.key));
  if (direct.length) branches.push(branch('ungrouped','Без групи',direct));
  return branches;
}
