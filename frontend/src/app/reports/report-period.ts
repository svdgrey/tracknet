/** Date-based reports include every minute of the final day (server end is next midnight, exclusive). */
export function reportPeriod(request:{kind:string;from:string;to:string;at?:string}):string {
  if(request.kind==='module-state')return request.at?.replace('T',' ').slice(0,16)??'—';
  return `${request.from} 00:00 — ${request.to} 23:59`;
}
