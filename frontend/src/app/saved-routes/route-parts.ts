export interface RoutePoint {lat:number;lng:number}
export function nearestRoadPoint(point:RoutePoint,lines:number[][][]):{point:RoutePoint;distance:number}|null {
 const scale=Math.max(1e-6,Math.cos(point.lat*Math.PI/180));let best:{point:RoutePoint;distance:number}|null=null;
 for(const line of lines)for(let i=1;i<line.length;i++){
  const a=line[i-1],b=line[i];
  const ax=(a[0]-point.lng)*scale,ay=a[1]-point.lat,bx=(b[0]-point.lng)*scale,by=b[1]-point.lat;
  const dx=bx-ax,dy=by-ay,length=dx*dx+dy*dy;
  const t=length===0?0:Math.max(0,Math.min(1,-(ax*dx+ay*dy)/length));
  const distance=Math.hypot(ax+t*dx,ay+t*dy)*111320;
  if(best===null||distance<best.distance)best={point:{lng:a[0]+t*(b[0]-a[0]),lat:a[1]+t*(b[1]-a[1])},distance};
 }
 return best;
}
export interface TrackPoint {time:string;latitude:number;longitude:number;speed:number|null}
export interface MatchResult {segments:{coordinates:number[][];confidence:number}[];inputPointCount:number;matchedPointCount:number;unmatchedPointCount:number;geometryPointCount:number;simplifiedPointCount:number;toleranceMeters:number}
export interface GpsTrack {processed?:MatchResult;kind:'gps-track';tracks:TrackPoint[][];source:{vehicleId:number;vehicleName:string;from:string;to:string;fromTime:string;toTime:string};invalidPointCount:number;gapCount:number}
export interface GpsEdge {sourceIndex:number;segmentIndex:number;fromIndex:number;toIndex:number}
export interface SavedRoad {geometryKind?:'gps';coordinates:number[][];distance:number;duration:number;steps:[]}
export interface Waypoint {latLng:RoutePoint|null;trackIndex?:number;name?:string;gpsToNext?:GpsEdge;roadToNext?:SavedRoad;breakAfter?:boolean;manualToNext?:boolean;[key:string]:unknown}
export function releaseEdge(point:Waypoint):Waypoint {const {gpsToNext,roadToNext,...rest}=point;return rest;}
export function gpsEdgePoints(point:Waypoint,sources:GpsTrack[]):RoutePoint[]{
 const edge=point.gpsToNext;if(!edge)return [];
 return sources[edge.sourceIndex].tracks[edge.segmentIndex].slice(edge.fromIndex,edge.toIndex+1).map(p=>({lat:p.latitude,lng:p.longitude}));
}
export function endpoints(track:GpsTrack):[RoutePoint,RoutePoint] {
 const first=track.tracks.find(p=>p.length)?.[0],last=[...track.tracks].reverse().find(p=>p.length)?.at(-1);
 if(!first||!last)throw Error('GPS-трек не містить точок.');
 return [{lat:first.latitude,lng:first.longitude},{lat:last.latitude,lng:last.longitude}];
}
// Original GPS sections remain indivisible. Verified/fallback edges are kept until edited.
export function roadSections(items:Waypoint[],sources:GpsTrack[]):{points:RoutePoint[];indices:(number|null)[]}[]{
 const result:{points:RoutePoint[];indices:(number|null)[]}[]=[];let points:RoutePoint[]=[],indices:(number|null)[]=[];
 const flush=()=>{if(points.length>1)result.push({points,indices});points=[];indices=[];};
 const add=(p:RoutePoint,index:number|null)=>{points.push(p);indices.push(index);if(points.length===100){flush();points=[p];indices=[index];}};
 items.forEach((item,i)=>{
  const previous=items[i-1];if(previous?.manualToNext||previous?.gpsToNext||previous?.roadToNext||previous?.breakAfter)flush();
  if(item.trackIndex!==undefined){const [start,end]=endpoints(sources[item.trackIndex]);add(start,null);flush();add(end,null);}
  else if(item.latLng)add(item.latLng,i);else flush();
 });flush();return result;
}

// Detach converted parts from the GPS archive while preserving unroutable geometry.
export function detachConvertedTracks(items:Waypoint[],sources:GpsTrack[]):{items:Waypoint[];sources:GpsTrack[]} {
 const used=[...new Set(items.flatMap(p=>p.trackIndex===undefined?[]:[p.trackIndex]))];
 const remap=(index:number)=>used.indexOf(index);
 const result=items.flatMap((item):Waypoint[]=>{
  const {originSourceIndex,gpsToNext,...point}=item;
  if(point.trackIndex!==undefined)return [{...point,trackIndex:remap(point.trackIndex)}];
  if(!gpsToNext)return [point];
  const line=sources[gpsToNext.sourceIndex].tracks[gpsToNext.segmentIndex].slice(gpsToNext.fromIndex,gpsToNext.toIndex+1);
  // Every unverified GPS vertex becomes editable; deleting/moving it releases its edges for OSRM.
  return line.slice(0,-1).map((a,i)=>{
   const b=line[i+1],rad=Math.PI/180;
   const h=Math.sin((b.latitude-a.latitude)*rad/2)**2+Math.cos(a.latitude*rad)*Math.cos(b.latitude*rad)*Math.sin((b.longitude-a.longitude)*rad/2)**2;
   const distance=6371000*2*Math.asin(Math.sqrt(Math.min(1,h)));
   return {...(i===0?point:{}),latLng:{lat:a.latitude,lng:a.longitude},roadToNext:{geometryKind:'gps' as const,coordinates:[[a.longitude,a.latitude],[b.longitude,b.latitude]],distance,duration:Math.max(0,(Date.parse(b.time)-Date.parse(a.time))/1000),steps:[] as []}};
  });
 });
 return {items:result,sources:used.map(i=>sources[i])};
}
