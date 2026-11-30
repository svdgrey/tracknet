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
 const branch=page.locator('.node-label[data-branch]').first(),counts=await branch.locator('.counters').boundingBox(),label=await branch.locator('.folder-name').boundingBox();expect(Math.abs(counts.y-label.y)).toBeLessThan(4);expect(counts.x).toBeLessThan(label.x);
 await page.getByRole('button',{name:'Розгорнути 2260',exact:true}).click();await expect(page.getByRole('button',{name:'60-41',exact:true})).toBeVisible();
 await page.getByRole('button',{name:'Керування',exact:true}).click();await expect(page.getByRole('link',{name:'Транспорт',exact:true})).toHaveCount(0);await expect(page.getByRole('link',{name:'Користувачі',exact:true})).toHaveCount(0);expect((await rail.boundingBox()).width).toBe(75);await page.getByRole('button',{name:'Керування',exact:true}).click();
 await page.getByRole('searchbox',{name:'Пошук транспорту'}).fill('none');await expect(page.getByRole('button',{name:'60-41',exact:true})).toHaveCount(0);await page.getByRole('searchbox',{name:'Пошук транспорту'}).fill('');
 await monitoringAction(page,'Оновити');await expect(page.locator('.map-toolbar')).not.toBeVisible();await page.screenshot({path:'.local/screenshots/monitoring-shell.png'});
 await page.getByRole('button',{name:'Обліковий запис'}).click();await expect(page.getByRole('button',{name:'Вийти',exact:true})).toBeVisible();
});
test('mobile keeps the narrow rail and no document overflow',async({page})=>{
 await page.setViewportSize({width:375,height:812});await setup(page);await expect(page.getByRole('navigation',{name:'Головне меню'})).toBeVisible();expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);await page.screenshot({path:'.local/screenshots/monitoring-shell-mobile.png'});
});
