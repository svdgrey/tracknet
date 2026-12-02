import {setTransportTags} from './tag-search-helper.mjs';
import {test,expect} from '@playwright/test';
import {monitoringAction} from './monitoring-action.mjs';
async function setup(page){
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,firstname:'Admin',lastname:'Admin',rights:{map:{view:true},vehicles:{},users:{}}}}));
 await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/monitoring',r=>r.fulfill({json:{vehicles:[{id:1,name:'60-41',displayName:'',latitude:50.45,longitude:30.52,speed:0}],groups:[{id:2,name:'2260'}],memberships:[{groupId:2,vehicleId:1}],geozones:[]}}));
 await page.route('**/api/monitoring/vehicles/*/address',r=>r.fulfill({json:{address:null}}));await page.route('**/api/monitoring/vehicles/*/sensors',r=>r.fulfill({json:{sensors:[]}}));
 await page.goto('/monitoring');await expect(page.getByRole('tree')).toBeVisible();
}
test('legacy slim rail stays visible, header search/avatar and inline tree counters match the reference',async({page})=>{
 await page.setViewportSize({width:1280,height:900});await setup(page);
 const rail=page.getByRole('navigation',{name:'Головне меню'});await expect(rail).toBeVisible();expect((await rail.boundingBox()).width).toBe(75);
 await expect(page.locator('.legacy-breadcrumb')).toContainText('Моніторинг');await expect(page.getByRole('button',{name:'Обліковий запис'})).toHaveText('AA');await expect(page.locator('.map-toolbar')).not.toBeVisible();
 const branch=page.locator('.node-label:has(.counters)').first(),counts=await branch.locator('.counters').boundingBox(),label=await branch.locator('.folder-name').boundingBox();expect(Math.abs(counts.y-label.y)).toBeLessThan(4);expect(counts.x).toBeLessThan(label.x);
 await page.getByRole('treeitem',{name:'2260',exact:true}).locator(':scope > [data-pc-section=nodecontent] > button').click();await expect(page.getByRole('treeitem',{name:'60-41',exact:true})).toBeVisible();
 await expect(page.getByRole('link',{name:'Транспорт',exact:true})).toHaveCount(0);await expect(page.getByRole('link',{name:'Користувачі',exact:true})).toHaveCount(0);expect((await rail.boundingBox()).width).toBe(75);
 await setTransportTags(page, ['none']);await expect(page.getByRole('treeitem',{name:'60-41',exact:true})).toHaveCount(0);await setTransportTags(page, []);
 await monitoringAction(page,'Оновити');await expect(page.locator('.map-toolbar')).not.toBeVisible();await page.screenshot({path:'.local/screenshots/monitoring-shell.png'});
 await page.getByRole('button',{name:'Обліковий запис'}).click();await expect(page.getByRole('button',{name:'Вийти',exact:true})).toBeVisible();
});
test('mobile keeps the narrow rail and no document overflow',async({page})=>{
 await page.setViewportSize({width:375,height:812});await setup(page);await expect(page.getByRole('navigation',{name:'Головне меню'})).toBeVisible();expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);await page.screenshot({path:'.local/screenshots/monitoring-shell-mobile.png'});
});

test('transport splitter resizes tree and map with pointer and keyboard',async({page})=>{
 await page.setViewportSize({width:1280,height:900});await setup(page);
 const handle=page.getByRole('separator',{name:'Ширина панелі транспорту'}),tree=page.locator('.enterprise-tree'),map=page.locator('.leaflet-map');
 const before=await tree.boundingBox(),mapBefore=await map.boundingBox(),bar=await handle.boundingBox();
 await page.mouse.move(bar.x+2,bar.y+80);await page.mouse.down();await page.mouse.move(bar.x+102,bar.y+80);await page.mouse.up();
 await expect.poll(async()=> (await tree.boundingBox()).width).toBeGreaterThan(before.width+90);
 expect((await map.boundingBox()).width).toBeLessThan(mapBefore.width-90);
 const saved=await handle.getAttribute('aria-valuenow');await page.reload();await expect(handle).toHaveAttribute('aria-valuenow',saved);
 await handle.focus();await handle.press('ArrowLeft');await handle.press('Home');await expect(handle).toHaveAttribute('aria-valuenow','10');await page.reload();await expect(handle).toHaveAttribute('aria-valuenow','10');
 await page.setViewportSize({width:375,height:812});await expect(handle).toBeHidden();expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
});

test('invalid or unavailable splitter storage falls back to the default width',async({page})=>{
 await setup(page);
 await page.evaluate(()=>localStorage.setItem('tracknet.monitoring.treeWidth','invalid'));await page.reload();
 const handle=page.getByRole('separator',{name:'Ширина панелі транспорту'});await expect(handle).toHaveAttribute('aria-valuenow','30');
 await page.addInitScript(()=>{Storage.prototype.getItem=()=>{throw new Error('blocked');};Storage.prototype.setItem=()=>{throw new Error('blocked');};});
 await page.reload();await expect(handle).toHaveAttribute('aria-valuenow','30');await handle.focus();await handle.press('ArrowRight');await expect(handle).toHaveAttribute('aria-valuenow','32');
});
