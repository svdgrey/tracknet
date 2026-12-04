import {test,expect} from '@playwright/test';
import {randomUUID} from 'node:crypto';

test('real OSRM conversion persists original and editable edges in test database',async({page,context})=>{
 test.skip(!process.env.TRACKNET_LOGIN_USERNAME,'Requires local development credentials.');
 test.setTimeout(180000);
 await page.goto('/');await page.locator('#username').fill(process.env.TRACKNET_LOGIN_USERNAME);await page.locator('#password').fill(process.env.TRACKNET_LOGIN_PASSWORD);await page.locator('input[type=submit]').click();await expect(page).toHaveURL(/monitoring/);
 await context.request.get('/api/auth/csrf');const headers={'X-XSRF-TOKEN':decodeURIComponent((await context.cookies()).find(c=>c.name==='XSRF-TOKEN').value)};
 const vehicle=(await (await context.request.get('/api/monitoring')).json()).vehicles[0];expect(vehicle).toBeTruthy();
 const road=await context.request.post('/api/routing/route',{headers,data:{points:[{lat:50.4501,lng:30.5234},{lat:50.454,lng:30.516}]}});expect(road.status(),await road.text()).toBe(200);
 const line=(await road.json()).coordinates;
 const track={kind:'gps-track',tracks:[line.map((p,i)=>({time:new Date(Date.UTC(2026,10,28,10,0,i)).toISOString(),latitude:p[1],longitude:p[0],speed:20}))],source:{vehicleId:vehicle.id,vehicleName:vehicle.name,from:'2026-11-28',to:'2026-11-28',fromTime:'00:00',toTime:'23:59'},invalidPointCount:0,gapCount:0};
 const optimized=await context.request.post('/api/routing/optimize-track',{headers,data:{track},timeout:130000});expect(optimized.status(),await optimized.text()).toBe(200);
 const result=await optimized.json();expect(result.points.length).toBeLessThanOrEqual(line.length);expect(result.points.some(p=>p.roadToNext)).toBe(true);
 const draft=await(await context.request.get('/api/saved-routes/0')).json();let id;
 try{
  const data=JSON.stringify({kind:'composed-route',sources:[track],items:result.points});
  const saved=await context.request.put('/api/saved-routes/0',{headers,data:{...draft,name:'gps-conversion-test-'+randomUUID(),data}});expect(saved.status(),await saved.text()).toBe(200);id=(await saved.json()).id;
  const card=await(await context.request.get('/api/saved-routes/'+id)).json();expect(JSON.parse(card.data).sources).toEqual([track]);expect(JSON.parse(card.data).items).toEqual(result.points);
 }finally{if(id){const card=await(await context.request.get('/api/saved-routes/'+id)).json();const deleted=await context.request.delete('/api/saved-routes/'+id,{headers:{...headers,'If-Match':card.version}});expect(deleted.ok()).toBe(true);}}
});
