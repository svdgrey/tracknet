import {test,expect} from '@playwright/test';
test('persistent reports generate all existing Excel kinds and enforce CSRF through real login',async({page,context})=>{
 test.skip(!process.env.TRACKNET_LOGIN_USERNAME||!process.env.TRACKNET_LOGIN_PASSWORD,'Requires local test login.');test.setTimeout(180000);
 await page.goto('/');await page.locator('#username').fill(process.env.TRACKNET_LOGIN_USERNAME);await page.locator('#password').fill(process.env.TRACKNET_LOGIN_PASSWORD);await page.locator('input[type=submit]').click();await expect(page).toHaveURL(/\/monitoring$/);
 const vehicle=Number(process.env.TRACKNET_EDIT_VEHICLE_ID);expect(vehicle).toBeGreaterThan(0);
 const monitoring=await (await context.request.get('/api/monitoring')).json();const zones=monitoring.geozones.slice(0,1).map(z=>z.id);expect(zones.length).toBe(1);
 const initial={kind:'combined',vehicles:[vehicle],from:'2001-12-15',to:'2001-12-15',zones:[]};
 expect((await context.request.post('/api/report-jobs',{data:{id:crypto.randomUUID(),request:initial}})).status()).toBe(400);
 await context.request.get('/api/auth/csrf');const xsrf=(await context.cookies()).find(c=>c.name==='XSRF-TOKEN');const headers={'X-XSRF-TOKEN':decodeURIComponent(xsrf.value)};
 for(const kind of ['combined','stops','daily','summary','geozones','geozone-stops','module-state']){
  const id=crypto.randomUUID(),request={...initial,kind,zones:kind.startsWith('geozone')?zones:[],at:kind==='module-state'?'2001-12-15T12:00':undefined};
  const result=await context.request.post('/api/report-jobs',{headers,data:{id,request}});expect(result.status(),await result.text()).toBe(202);
  const repeat=await context.request.post('/api/report-jobs',{headers,data:{id,request}});expect(repeat.status()).toBe(202);
  let job;await expect.poll(async()=>{job=await (await context.request.get('/api/report-jobs/'+id)).json();return ['ready','failed','cancelled'].includes(job.status)?job.status:'waiting';},{timeout:45000,message:kind}).toBe('ready');
  expect(job.completed).toBe(1);expect(job.progress).toBe(100);expect(job.fileSize).toBeGreaterThan(1000);
  const file=await context.request.get('/api/report-jobs/'+id+'/file');expect(file.status()).toBe(200);expect((await file.body()).subarray(0,2).toString()).toBe('PK');
 }
 await page.goto('/reports');await expect(page.getByRole('button',{name:'Скачати Excel'}).first()).toBeVisible();await page.reload();await expect(page.getByRole('button',{name:'Скачати Excel'}).first()).toBeVisible();
 await page.screenshot({path:'.local/screenshots/report-jobs-live.png',fullPage:true});
});
