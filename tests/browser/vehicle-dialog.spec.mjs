import {test,expect} from '@playwright/test';
async function setup(page,edit=true){
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{vehicles:{view:true,edit}}}}));
 await page.route('**/api/vehicle-groups',r=>r.fulfill({json:[{id:1,name:'Група'}]}));await page.route('**/api/vehicles',r=>r.fulfill({json:[{id:2,name:'Авто'}]}));
 await page.route('**/api/vehicles/*/edit',r=>r.fulfill({json:{version:'v1',canManageAssignments:false,data:{name:'Авто',groupIds:[1],imageId:8,driverFullname:'Іван',moduleId:7},groups:[{id:1,name:'Група'}],modules:[{id:7,name:'GPS'}],catalogs:[]}}));
 await page.route('**/api/vehicles/*/photo',r=>r.fulfill({status:204}));await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
 await page.route('**/api/vehicle-groups/*/edit',r=>r.fulfill({json:{name:'Група',version:'v1'}}));
}
test('vehicle modal retains fields and access restrictions over the list',async({page})=>{
 await setup(page);let saved;await page.route('**/api/vehicles/2',async r=>{saved=r.request().postDataJSON();await r.fulfill({json:{}});});await page.goto('/vehicle/2');const dialog=page.getByRole('dialog');await expect(dialog).toBeVisible();await expect(page.locator('app-vehicles p-table')).toBeVisible();
 await dialog.locator('#name').fill('Нове авто');await dialog.getByRole('button',{name:'Водій і режим роботи'}).click();await dialog.locator('#driverFullname').fill('Петро');await dialog.getByRole('button',{name:'Модуль і групи'}).click();await expect(dialog.locator('app-vehicle-select:visible p-select')).toHaveClass(/p-disabled/);
 await dialog.getByRole('button',{name:'Класифікація'}).click();await expect(dialog.locator('app-vehicle-select:visible')).toHaveCount(5);
 await dialog.getByRole('button',{name:'Вигляд і нотатки'}).click();await dialog.locator('#notes').fill('Нотатка');await page.setViewportSize({width:375,height:812});expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
 await dialog.getByRole('button',{name:'Зберегти',exact:true}).click();await expect(page).toHaveURL(/\/vehicles$/);expect(saved.data).toMatchObject({name:'Нове авто',driverFullname:'Петро',notes:'Нотатка',groupIds:[1],moduleId:7});
});
test('creation and group editors keep the list; read-only cannot save',async({page})=>{
 await setup(page,false);for(const path of ['/vehicle/0','/vehiclegroup/0']){await page.goto(path);await expect(page.locator('app-vehicles p-table')).toBeVisible();await expect(page.getByRole('dialog').getByRole('button',{name:'Зберегти'})).toBeDisabled();await page.keyboard.press('Escape');await expect(page).toHaveURL(/\/vehicles/);}
});
