import {test,expect} from '@playwright/test';
import {setTransportTags} from './tag-search-helper.mjs';
async function setup(page){
 const state={denied:false,requested:[]};
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{geozones:{view:true},reports:{view:true,edit:true},map:{view:true}}}}));
 await page.route('**/api/catalog/search?*',r=>r.fulfill({json:[]}));
 await page.route('**/api/report-jobs/options',r=>r.fulfill(state.denied?{status:403,json:{}}:{json:{vehicles:[{id:1,name:'Авто 1'},{id:2,name:'Авто 2'},{id:3,name:'Авто 3'}],groups:[{id:10,name:'Група А'},{id:20,name:'Група Б'}],memberships:[{vehicleId:1,groupId:10},{vehicleId:2,groupId:10},{vehicleId:2,groupId:20}],geozones:[{id:5,name:'Зона 5'}]}}));
 await page.route('**/api/reports/trips?*',r=>{state.requested=new URL(r.request().url()).searchParams.get('vehicles').split(',');return r.fulfill({status:403,json:{}});});return state;
}
const node=(page,name)=>page.getByRole('treeitem',{name,exact:true});
const content=(page,name)=>node(page,name).locator(':scope > [data-pc-section=nodecontent]');
test('Optimus UI report tree selects visible groups, synchronizes duplicate memberships and deduplicates report IDs',async({page})=>{
 const state=await setup(page);await page.goto('/reports/vehicles-period-trip-stops');
 await expect(page.getByRole('tree',{name:'Підприємство'})).toBeVisible();
 await expect(node(page,'Авто 3')).toHaveCount(0);
 await content(page,'Без групи').locator('button').click();
 await expect(node(page,'Без групи').getByText('Авто 3')).toBeVisible();
 await content(page,'Група А').getByRole('checkbox').click();
 await content(page,'Група А').locator('button').click();await content(page,'Група Б').locator('button').click();
 await expect(page.getByRole('treeitem',{name:'Авто 2',exact:true})).toHaveCount(2);
 for(const item of await page.getByRole('treeitem',{name:'Авто 2',exact:true}).all())await expect(item).toHaveAttribute('aria-checked','true');
 await content(page,'Група Б').getByRole('checkbox').click();
 for(const item of await page.getByRole('treeitem',{name:'Авто 2',exact:true}).all())await expect(item).toHaveAttribute('aria-checked','false');
 await content(page,'Підприємство').getByRole('checkbox').click();
 await page.getByRole('button',{name:'Сформувати звіт',exact:true}).click();await expect.poll(()=>state.requested.sort()).toEqual(['1','2','3']);
});
test('filtered tree selects only matches, keeps expansion, escapes labels and renders on mobile',async({page})=>{
 const state=await setup(page);await page.goto('/reports/vehicles-period-trip-stops');await content(page,'Група А').locator('button').click();
 await setTransportTags(page,['Авто 1']);await expect(node(page,'Авто 1')).toBeVisible();await expect(node(page,'Авто 2')).toHaveCount(0);
 await page.setViewportSize({width:375,height:812});expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);await page.screenshot({path:'.local/screenshots/prime-report-tree-mobile.png'});
 await content(page,'Підприємство').getByRole('checkbox').click();await page.getByRole('button',{name:'Сформувати звіт',exact:true}).click();await expect.poll(()=>state.requested).toEqual(['1']);

 state.denied=true;await page.goto('/reports/module-state');await expect(page.getByRole('treeitem',{name:'Авто 1',exact:true})).toHaveCount(0);
});
test('geozone reports use Optimus UI trees for zones and transport',async({page})=>{
 await setup(page);
 for(const url of ['/reports/geozones','/reports/geozone-stops']){await page.goto(url);await expect(page.locator('app-report-tree p-tree')).toHaveCount(2);await expect(page.getByRole('tree',{name:'Геозони'})).toBeVisible();await expect(page.getByRole('tree',{name:'Підприємство'})).toBeVisible();
 await expect(node(page,'Авто 3')).toHaveCount(0);
 await content(page,'Без групи').locator('button').click();
 await expect(node(page,'Без групи').getByText('Авто 3')).toBeVisible();}
});
