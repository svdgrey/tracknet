import { monitoringAction } from './monitoring-action.mjs';
import {test,expect} from '@playwright/test';
const vehicle=(id,speed,moduleState)=>({id,name:`Авто ${id}`,licenseNo:`AA000${id}`,latitude:50.45+id/1000,longitude:30.52,speed,moduleState,imageId:1,direction:0});
async function setup(page) {
  const state={denied:false,vehicles:[vehicle(1,2,true),vehicle(2,1,true),vehicle(3,20,false),vehicle(4,null,null),vehicle(5,null,true)],groups:[{id:10,name:'Група А'},{id:20,name:'Група Б'},{id:30,name:'Порожня'}],memberships:[{groupId:10,vehicleId:1},{groupId:10,vehicleId:1},{groupId:10,vehicleId:2},{groupId:10,vehicleId:3},{groupId:20,vehicleId:1},{groupId:20,vehicleId:4},{groupId:10,vehicleId:999}]};
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{map:{view:true},vehicles:{},users:{}}}}));
  await page.route('**/api/monitoring/vehicles/*/address',r=>r.fulfill({json:{latitude:null,longitude:null,address:null}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
  await page.route('**/api/monitoring',r=>r.fulfill(state.denied?{status:403,json:{}}:{json:{...state,geozones:[]}}));
  await page.route('**/api/monitoring/vehicles/*/sensors',r=>r.fulfill({json:{sensors:[]}}));
  await page.goto('/monitoring');await expect(page.getByRole('tree')).toBeVisible();return state;
}
const counter=(page,name)=>page.getByLabel(`Лічильники ${name}`,{exact:true}).locator('.count-box');
const leaf=(page,id)=>page.locator('.vehicle-tree button').filter({hasText:`Авто ${id}`});
test('legacy hierarchy, collapsed groups, threshold and duplicate membership counters',async({page})=>{
  await setup(page);await expect(counter(page,'Підприємство')).toHaveText(['2','2','2','6']);
  await expect(counter(page,'Група А')).toHaveText(['1','1','1','3']);await expect(counter(page,'Група Б')).toHaveText(['1','0','1','2']);
  await expect(page.getByRole('button',{name:'Порожня',exact:true})).toHaveCount(0);
  await expect(leaf(page,1)).toHaveCount(0);await expect(leaf(page,5)).toHaveCount(1);
  await page.getByRole('button',{name:'Розгорнути Група А',exact:true}).click();await expect(leaf(page,1)).toHaveCount(1);
  await page.getByRole('button',{name:'Розгорнути Група Б',exact:true}).click();await expect(leaf(page,1)).toHaveCount(2);
  await expect(page.locator('.vehicle-tree .ui-green-treenode-icon')).toHaveCount(2);await expect(page.locator('.vehicle-tree .ui-orange-treenode-icon')).toHaveCount(2);await expect(page.locator('.vehicle-tree .ui-grey-treenode-icon')).toHaveCount(2);
  await page.screenshot({path:'.local/screenshots/transport-tree.png',fullPage:true});
  await leaf(page,1).first().click();await expect(page.locator('.vehicle-tree[aria-selected="true"]')).toHaveCount(2);
  await page.getByRole('button',{name:'Група А',exact:true}).click();await expect(page.locator('.vehicle-tree[aria-selected="true"]')).toHaveCount(0);
  await page.locator('.leaflet-marker-icon[alt="Авто 1"]').click();await expect(page.locator('.vehicle-tree[aria-selected="true"]')).toHaveCount(2);
  await page.getByRole('button',{name:'Згорнути Група А',exact:true}).click();await expect(page.locator('.leaflet-marker-icon')).toHaveCount(5);
});
test('search retains group counters and expansion, refresh updates them and removes revoked rows',async({page})=>{
  const state=await setup(page);await page.getByRole('button',{name:'Розгорнути Група А',exact:true}).click();
  await page.getByRole('searchbox',{name:'Пошук транспорту',exact:true}).fill('AA0002');await expect(leaf(page,2)).toHaveCount(1);await expect(leaf(page,1)).toHaveCount(0);await expect(counter(page,'Група А')).toHaveText(['1','1','1','3']);
  state.vehicles[1].speed=2;await monitoringAction(page, 'Оновити');await expect(counter(page,'Група А')).toHaveText(['2','0','1','3']);
  await page.getByRole('searchbox',{name:'Пошук транспорту',exact:true}).fill('');await expect(leaf(page,1)).toHaveCount(1);
  await leaf(page,1).click({button:'right'});state.vehicles=state.vehicles.filter(v=>v.id!==1);state.groups=state.groups.filter(g=>g.id!==20);
  await monitoringAction(page, 'Оновити');await expect(leaf(page,1)).toHaveCount(0);await expect(page.getByRole('menu')).toHaveCount(0);
  await expect(page.getByRole('button',{name:'Група Б',exact:true})).toHaveCount(0);await expect(counter(page,'Підприємство')).toHaveText(['1','1','2','4']);
  state.denied=true;await monitoringAction(page, 'Оновити');await expect(page.getByRole('alert')).toContainText('Недостатньо прав');await expect(page.locator('.vehicle-tree')).toHaveCount(0);await expect(counter(page,'Підприємство')).toHaveText(['0','0','0','0']);
});
test('keyboard expansion, contextual follow and narrow layout',async({page})=>{
  await page.setViewportSize({width:375,height:812});await setup(page);
  const group=page.getByRole('button',{name:'Група А',exact:true});await group.focus();await group.press('ArrowRight');await group.press('ArrowRight');await expect(leaf(page,1)).toBeFocused();
  await leaf(page,1).press('Shift+F10');await page.getByRole('menuitem',{name:'Спостерігати',exact:true}).click();
  await expect(page.getByRole('menu')).toHaveCount(0);await expect(leaf(page,1)).toBeFocused();
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  await page.screenshot({path:'.local/screenshots/transport-tree-mobile.png',fullPage:true});
  await leaf(page,1).press('ArrowLeft');await expect(group).toBeFocused();await group.press('ArrowLeft');await expect(leaf(page,1)).toHaveCount(0);
});
test('configured vehicle labels are safe text and root expansion is independent of search',async({page})=>{
  const state=await setup(page);state.vehicles[4].displayName='<img src=x> AA0005';
  await monitoringAction(page, 'Оновити');
  await expect(page.locator('.vehicle-tree button').filter({hasText:'<img src=x> AA0005'})).toHaveCount(1);
  await expect(page.locator('.vehicle-tree img')).toHaveCount(0);
  await page.getByRole('button',{name:'Згорнути Підприємство',exact:true}).click();await page.getByRole('searchbox',{name:'Пошук транспорту',exact:true}).fill('AA0005');
  await expect(page.getByRole('button',{name:'Розгорнути Підприємство',exact:true})).toBeVisible();
  await page.getByRole('button',{name:'Розгорнути Підприємство',exact:true}).click();await expect(page.locator('.vehicle-tree button')).toHaveCount(1);
});
