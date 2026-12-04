import {test,expect} from '@playwright/test';
for(const screen of ['vehicles','modules','catalogs','reports'])test(`${screen} table fits short lists and scrolls long lists`,async({page})=>{
 let count=1;const rows=()=>Array.from({length:count},(_,i)=>({id:i+1,name:'Транспорт '+i,value:'Значення '+i,serialNo:'GPS '+i,vehicles:[],state:true,request:{kind:'stops',vehicles:[],from:'2026-11-01',to:'2026-11-02'},createdAt:'2026-12-01T10:00:00Z',status:'ready',fileSize:100}));
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'admin',rights:{map:{view:true},vehicles:{view:true,edit:true,delete:true},users:{view:true}}}}));
 await page.route('**/api/vehicle-groups',r=>r.fulfill({json:rows()}));await page.route('**/api/vehicles',r=>r.fulfill({json:rows()}));
 await page.route('**/api/modules',r=>r.fulfill({json:{canManage:true,items:rows()}}));
 await page.route('**/api/catalogs',r=>r.fulfill({json:{canManage:true,items:[{id:1,name:'test',localizedName:'Тест'}]}}));await page.route('**/api/catalogs/1',r=>r.fulfill({json:rows()}));
 await page.route('**/api/report-jobs?*',r=>r.fulfill({json:rows()}));await page.route('**/api/monitoring',r=>r.fulfill({json:{vehicles:[],groups:[],memberships:[],geozones:[]}}));
 await page.goto('/'+screen);await expect(page.locator('p-table tbody tr')).toHaveCount(1);const short=(await page.locator('p-table').boundingBox()).height;expect(short).toBeLessThan(220);
 count=100;await page.reload();await expect(page.locator('p-table tbody tr')).toHaveCount(screen==='reports'?50:100);
 for(const height of [720,1000]){await page.setViewportSize({width:1280,height});await expect.poll(async()=>(await page.locator('p-table').boundingBox()).height).toBeGreaterThan(short+100);expect(await page.evaluate(()=>document.documentElement.scrollHeight)).toBeLessThanOrEqual(height);const scrolls=await page.locator('.adaptive-table-page').evaluate(e=>[...e.querySelectorAll('*')].filter(x=>x.scrollHeight>x.clientHeight+1&&['auto','scroll'].includes(getComputedStyle(x).overflowY)).length);expect(scrolls).toBe(1);}
});
