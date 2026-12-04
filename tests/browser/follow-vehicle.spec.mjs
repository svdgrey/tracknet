import { monitoringAction } from './monitoring-action.mjs';
import {test,expect} from '@playwright/test';
const vehicle=(id,latitude,longitude)=>({id,name:`Авто ${id}`,latitude,longitude,speed:10,imageId:1,direction:0,moduleState:true,latestPosTime:'2026-11-28T10:00:00'});
async function setup(page) {
  const state={rows:[vehicle(1,50.45,30.52),vehicle(2,50.46,30.53)],denied:false};
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{map:{view:true},vehicles:{},users:{}}}}));
  await page.route('**/api/monitoring/vehicles/*/address',r=>r.fulfill({json:{latitude:null,longitude:null,address:null}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
  await page.route('**/api/monitoring',r=>r.fulfill(state.denied?{status:403,json:{}}:{json:{vehicles:state.rows,groups:[],memberships:[],geozones:[]}}));
  await page.route('**/api/monitoring/vehicles/*/sensors',r=>r.fulfill({json:{sensors:[]}}));
  await page.goto('/monitoring');await page.getByRole('treeitem',{name:/Без групи/}).locator('.p-tree-node-toggle-button').click();await expect(page.locator('app-transport-tree .vehicle')).toHaveCount(2);return state;
}
const row=(page,id)=>page.locator('app-transport-tree .vehicle').filter({hasText:`Авто ${id}`});
async function follow(page,id=1) {await row(page,id).click({button:'right'});await page.getByRole('menuitem',{name:'Спостерігати',exact:true}).click();await expect(page.getByRole('button',{name:'Оновити',exact:true,includeHidden:true})).toBeEnabled();}
async function offset(page,id=1) {
  return page.evaluate(id=>{
    const map=document.querySelector('[aria-label="Карта транспорту"]').getBoundingClientRect(),marker=document.querySelector(`.leaflet-marker-icon[alt="Авто ${id}"]`)?.getBoundingClientRect();
    return marker?Math.hypot(marker.x+marker.width/2-map.x-map.width/2,marker.y+marker.height/2-map.y-map.height/2):NaN;
  },id);
}
async function markerDistance(page) {
  const a=await page.locator('.leaflet-marker-icon[alt="Авто 1"]').boundingBox(),b=await page.locator('.leaflet-marker-icon[alt="Авто 2"]').boundingBox();return Math.hypot(a.x-b.x,a.y-b.y);
}
test('legacy context menu follows only the chosen vehicle and retains zoom on updates',async({page})=>{
  const state=await setup(page),distance=await markerDistance(page);
  await row(page,1).click({button:'right'});await expect(page.getByRole('menuitem')).toHaveText(['Показати','Спостерігати','Пройдений шлях']);
  await page.screenshot({path:'.local/screenshots/follow-menu.png'});
  await page.getByRole('menuitem',{name:'Спостерігати'}).click();await expect.poll(()=>offset(page)).toBeLessThan(2);
  expect(Math.abs(await markerDistance(page)-distance)).toBeLessThan(2);
  state.rows=[vehicle(1,50.47,30.54),vehicle(2,51,31)];await monitoringAction(page, 'Оновити');
  await expect.poll(()=>offset(page)).toBeLessThan(2);
  await follow(page,2);await expect.poll(()=>offset(page,2)).toBeLessThan(2);
  await page.screenshot({path:'.local/screenshots/follow-position.png',fullPage:true});
});
test('manual map drag cancels follow, normal row selection cancels it too',async({page})=>{
  const state=await setup(page);await follow(page);await expect.poll(()=>offset(page)).toBeLessThan(2);
  const box=await page.getByRole('region',{name:'Карта транспорту'}).boundingBox(),x=box.x+box.width/2,y=box.y+box.height/2+80;
  await page.mouse.move(x,y);await page.mouse.down();await page.mouse.move(x+120,y,{steps:8});await page.mouse.up();
  await expect.poll(()=>offset(page)).toBeGreaterThan(80);
  await monitoringAction(page, 'Оновити');await expect.poll(()=>offset(page)).toBeGreaterThan(80);
  await follow(page);await expect.poll(()=>offset(page)).toBeLessThan(2);await row(page,2).click();
  state.rows=[vehicle(1,51,31),state.rows[1]];await monitoringAction(page, 'Оновити');await expect.poll(()=>offset(page,2)).toBeLessThan(2);
});
test('visibility revocation clears following and stale context menus',async({page})=>{
  const state=await setup(page);await follow(page);await row(page,1).click({button:'right'});
  state.rows=[state.rows[1]];await monitoringAction(page, 'Оновити');
  await expect(page.getByRole('menu')).toHaveCount(0);await expect(page.locator('.leaflet-marker-icon[alt="Авто 1"]')).toHaveCount(0);
  state.rows=[vehicle(1,51,31),state.rows[0]];await monitoringAction(page, 'Оновити');await expect.poll(()=>offset(page)).toBeGreaterThan(50);
  await row(page,1).click({button:'right'});state.denied=true;await page.getByRole('menuitem',{name:'Спостерігати'}).click();
  await expect(page.getByRole('alert')).toContainText('Недостатньо прав');await expect(page.locator('.leaflet-marker-icon')).toHaveCount(0);await expect(page.getByRole('menu')).toHaveCount(0);
});
test('keyboard menu and missing coordinates recover safely, history stops following',async({page})=>{
  const state=await setup(page);state.rows=[vehicle(1,null,null),state.rows[1]];await monitoringAction(page, 'Оновити');
  await row(page,1).focus();await row(page,1).press('Shift+F10');await expect(page.getByRole('menu')).toBeFocused();await expect(page.getByRole('menu')).toHaveAttribute('aria-activedescendant',await page.getByRole('menuitem',{name:'Показати',exact:true}).getAttribute('id'));
  await page.keyboard.press('ArrowDown');await page.keyboard.press('Enter');
  await expect(page.getByRole('button',{name:'Оновити',exact:true,includeHidden:true})).toBeEnabled();
  state.rows=[vehicle(1,50.48,30.55),state.rows[1]];await monitoringAction(page, 'Оновити');await expect.poll(()=>offset(page)).toBeLessThan(2);
  await row(page,1).click({button:'right'});await page.getByRole('menuitem',{name:'Пройдений шлях'}).click();await expect(page.locator('app-history')).toBeVisible();
  state.rows=[vehicle(1,51,31),state.rows[1]];await monitoringAction(page, 'Оновити');await expect.poll(()=>offset(page)).toBeGreaterThan(50);
  await row(page,1).focus();await row(page,1).press('Shift+F10');await page.keyboard.press('Escape');await expect(page.getByRole('menu')).toHaveCount(0);await expect(row(page,1)).toBeFocused();
});

test('automatic refresh follows positions and zoom stays usable',async({page})=>{
  await page.clock.install();const state=await setup(page);await follow(page);await expect.poll(()=>offset(page)).toBeLessThan(2);
  await page.getByRole('button',{name:'Zoom in',exact:true}).click();
  state.rows=[vehicle(1,50.49,30.56),state.rows[1]];await page.clock.runFor(30000);await expect.poll(()=>offset(page)).toBeLessThan(2);
});
test('mobile context menu fits the viewport',async({page})=>{
  await page.setViewportSize({width:375,height:812});await setup(page);await row(page,1).click({button:'right'});
  const menu=page.getByRole('menu');await expect(menu).toBeVisible();
  await expect.poll(async()=>{const box=await menu.boundingBox();return box.x>=0 && box.y>=0 && box.x+box.width<=375 && box.y+box.height<=812;}).toBe(true);
  await page.screenshot({path:'.local/screenshots/follow-menu-mobile.png'});
  await expect(menu).toBeVisible();
});

test('toolbar duplicates selected vehicle actions and disables them without selection',async({page})=>{
 await setup(page);const followButton=page.getByRole('button',{name:'Спостерігати',exact:true});await expect(followButton).toBeDisabled();
 await row(page,1).click();await followButton.click();await expect(followButton).toHaveAttribute('aria-pressed','true');await expect.poll(()=>offset(page)).toBeLessThan(2);
 await followButton.click();await expect(followButton).toHaveAttribute('aria-pressed','false');
 await page.getByRole('button',{name:'Показати транспорт',exact:true}).click();await expect.poll(()=>offset(page)).toBeLessThan(2);
 await page.getByRole('button',{name:'Пройдений шлях',exact:true}).click();await expect(page.locator('app-history')).toBeVisible();
});
