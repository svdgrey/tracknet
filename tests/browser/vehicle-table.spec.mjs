import {test,expect} from '@playwright/test';
async function setup(page,edit=true,count=60){
 const state={denied:false};
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{vehicles:{view:true,edit,delete:edit},map:{},users:{}}}}));
 await page.route('**/api/vehicle-groups',r=>r.fulfill({json:[]}));
 await page.route('**/api/vehicles',r=>r.fulfill(state.denied?{status:403,json:{}}:{json:Array.from({length:count},(_,i)=>({id:i+1,name:`Авто ${String(i+1).padStart(2,'0')}`,module:'123',brand:'Марка',area:'Район',vincode:null,driverFullname:null,driverPhone:null}))}));
 await page.goto('/vehicles');await expect(page.locator('.vehicles-table tbody tr')).toHaveCount(count);return state;
}
test('400px belongs to rows; header, aligned columns and actions survive vertical scrolling',async({page})=>{
 await page.setViewportSize({width:1280,height:900});const state=await setup(page);const rows=page.locator('.vehicles-scroll .p-datatable-table-container');
 expect((await rows.boundingBox()).height-(await page.locator('thead').boundingBox()).height).toBeCloseTo(400,0);const header=page.locator('.vehicles-table thead'),footer=page.locator('.ui-datatable-footer');const headY=(await header.boundingBox()).y,footY=(await footer.boundingBox()).y;
 await rows.focus();await rows.press('End');await expect.poll(()=>rows.evaluate(e=>e.scrollTop)).toBeGreaterThan(0);
 expect((await header.boundingBox()).y).toBe(headY);expect((await footer.boundingBox()).y).toBe(footY);
 for(let i=0;i<8;i++){const a=await page.locator('.vehicles-table th').nth(i).boundingBox(),b=await rows.locator('tbody tr').last().locator('td').nth(i).boundingBox();expect(Math.abs(a.x-b.x)).toBeLessThan(1);expect(Math.abs(a.width-b.width)).toBeLessThan(1);}
 await page.getByRole('cell',{name:'Авто 60',exact:true}).click();await expect(page.getByRole('button',{name:'Редагувати',exact:true})).toBeEnabled();await expect(page.locator('tr[aria-selected=true]')).toContainText('Авто 60');
 await page.getByRole('columnheader').first().getByRole('button').click();await expect(rows.locator('tbody tr').first()).toContainText('Авто 60');await page.screenshot({path:'.local/screenshots/vehicle-table-scroll.png'});
 state.denied=true;await page.getByRole('button',{name:'Оновити',exact:true}).click();await expect(page.getByRole('table')).toHaveCount(0);await expect(page.getByRole('alert')).toBeVisible();
});
test('mobile horizontal scroll moves header and rows together; short lists shrink',async({page})=>{
 await page.setViewportSize({width:375,height:812});await setup(page,false,2);const rows=page.locator('.vehicles-scroll .p-datatable-table-container'),outer=page.locator('.vehicles-scroll .p-datatable-table-container');
 expect((await rows.boundingBox()).height).toBeLessThan(400);expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
 await outer.evaluate(e=>e.scrollLeft=400);expect(await outer.evaluate(e=>e.scrollLeft)).toBeGreaterThan(0);
 const head=await page.locator('.vehicles-table th').last().boundingBox(),cell=await rows.locator('tbody tr').first().locator('td').last().boundingBox();expect(Math.abs(head.x-cell.x)).toBeLessThan(1);
 await expect(page.getByRole('button',{name:'Редагувати',exact:true})).toHaveCount(0);await page.screenshot({path:'.local/screenshots/vehicle-table-mobile.png'});
});
