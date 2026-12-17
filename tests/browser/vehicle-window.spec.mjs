import { monitoringAction } from './monitoring-action.mjs';
import {test,expect} from '@playwright/test';
async function setup(page) {
  const state={vehicle:{id:1,name:'Авто',displayName:'AA1234 <b>Тест</b>',latitude:50.45,longitude:30.52,speed:12,moduleState:true,latestPosTime:'2026-11-28T10:20:30',imageId:1,imageViewId:10,direction:0},denied:false};
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{map:{view:true},vehicles:{},users:{}}}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
  await page.route('**/api/monitoring',r=>r.fulfill(state.denied?{status:403,json:{}}:{json:{vehicles:[state.vehicle],groups:[{id:10,name:'Доступна група'}],memberships:[{vehicleId:1,groupId:10}],geozones:[]}}));
  await page.route('**/api/monitoring/vehicles/1/sensors',r=>r.fulfill({json:{sensors:[]}}));
  await page.route('**/api/monitoring/vehicles/1/address',r=>r.fulfill({json:{latitude:state.vehicle.latitude,longitude:state.vehicle.longitude,address:'Київ, <img src=x>'}}));
  await page.route('**/api/monitoring/vehicles/1/photo',r=>r.fulfill({contentType:'image/png',body:Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jZ1kAAAAASUVORK5CYII=','base64')}));
  await page.goto('/monitoring');await page.locator('.leaflet-marker-icon').click();
  await expect(page.locator('.vehicle-map-window')).toBeVisible();return state;
}
test('legacy content, photo, draggable red connector and persistent updates',async({page})=>{
  const state=await setup(page),popup=page.locator('.vehicle-map-window');
  await expect(popup).toContainText('AA1234 <b>Тест</b>');await expect(popup).toContainText('Група: Доступна група');await expect(popup).toContainText('Швидкість: 12 км/ч');await expect(popup).toContainText('28.11.2026 10:20:30');await expect(popup).toContainText('Київ, <img src=x>');
  await expect(popup.locator('b b')).toHaveCount(0);await expect(popup.locator('img')).toHaveCount(1);await expect(popup.locator('img')).toBeVisible();
  const box=await popup.locator('b').boundingBox();
  await page.mouse.move(box.x+30,box.y+5);await page.mouse.down();await page.mouse.move(box.x+250,box.y+60,{steps:12});await page.mouse.up();
  await expect(page.locator('.vehicle-window-line')).toHaveCount(1);await expect(popup.locator('.leaflet-popup-tip-container')).toBeHidden();
  const before=await popup.boundingBox(),line=await page.locator('.vehicle-window-line').getAttribute('d');
  state.vehicle={...state.vehicle,latitude:50.4505,longitude:30.5205,speed:0,latestPosTime:'2026-11-28T10:21:30'};
  await monitoringAction(page, 'Оновити');await expect(popup).toContainText('Стоїть');await expect(popup).toContainText('10:21:30');
  const after=await popup.boundingBox();expect(Math.abs(after.x-before.x)).toBeLessThan(3);expect(Math.abs(after.y-before.y)).toBeLessThan(3);
  await expect(page.locator('.vehicle-window-line')).not.toHaveAttribute('d',line);
  await page.screenshot({path:'.local/screenshots/vehicle-window.png'});
  await popup.locator('.leaflet-popup-close-button').click();await expect(page.locator('.vehicle-window-line')).toHaveCount(0);
  await page.locator('.leaflet-marker-icon').click();await expect(popup).toBeVisible();await expect(popup.locator('.leaflet-popup-tip-container')).toBeVisible();
  state.denied=true;await monitoringAction(page, 'Оновити');await expect(popup).toHaveCount(0);await expect(page.locator('.vehicle-window-line')).toHaveCount(0);
});
test('follow preserves the dragged window offset across movement, zoom and a second drag',async({page})=>{
  await page.setViewportSize({width:1440,height:1200});
  const state=await setup(page),popup=page.locator('.vehicle-map-window');
  const marker=page.locator('.leaflet-marker-icon'),follow=page.getByRole('button',{name:'Спостерігати',exact:true});
  await expect(popup).toContainText('Київ');
  await expect(popup.locator('img')).toBeVisible();
  const offset=async()=>{
    const p=await popup.boundingBox(),m=await marker.boundingBox();
    return [Math.round(p.x+p.width/2-m.x-m.width/2),Math.round(p.y+p.height-m.y-m.height/2)];
  };
  const drag=async(dx,dy)=>{
    const box=await popup.locator('b').boundingBox();
    await page.mouse.move(box.x+10,box.y+5);await page.mouse.down();
    await page.mouse.move(box.x+10+dx,box.y+5+dy,{steps:10});await page.mouse.up();
  };
  const move=async(expected,time)=>{
    state.vehicle={...state.vehicle,latitude:state.vehicle.latitude+0.003,longitude:state.vehicle.longitude+0.006,latestPosTime:'2026-11-28T'+time};
    await monitoringAction(page,'Оновити');await expect(popup).toContainText(time);
    await expect.poll(offset).toEqual(expected);
    await expect(page.locator('.vehicle-window-line')).toHaveCount(1);
  };
  await drag(40,-90);
  const first=await offset();
  expect(first[1]).toBeLessThan(-60);
  await follow.click();await expect(follow).toHaveAttribute('aria-pressed','true');
  await move(first,'10:21:30');
  const scale=page.locator('.leaflet-control-scale-line').first();
  const previousScale=await scale.innerText();
  await page.locator('.leaflet-control-zoom-in').click();
  await expect(scale).not.toHaveText(previousScale);
  await expect(page.locator('.leaflet-zoom-anim')).toHaveCount(0);
  await expect.poll(offset).toEqual(first);
  await drag(80,40);
  const second=await offset();expect(second).not.toEqual(first);
  await move(second,'10:22:30');
  await follow.click();await expect(follow).toHaveAttribute('aria-pressed','false');
  const fixed=await popup.boundingBox();
  state.vehicle={...state.vehicle,longitude:state.vehicle.longitude+0.001,speed:24};
  await monitoringAction(page,'Оновити');await expect(popup).toContainText('24 км');
  expect((await popup.boundingBox()).x).toBeCloseTo(fixed.x,0);
});
test('late address responses cannot reopen a closed window; mobile width and denied detail',async({page})=>{
  await page.setViewportSize({width:375,height:812});await setup(page);const popup=page.locator('.vehicle-map-window');
  await expect(popup).toContainText('Київ');expect((await popup.boundingBox()).width).toBeLessThanOrEqual((await page.getByRole('region',{name:'Карта транспорту'}).boundingBox()).width);
  await expect.poll(async()=>{const p=await popup.boundingBox(),m=await page.getByRole('region',{name:'Карта транспорту'}).boundingBox();return p.y>=m.y && p.y+p.height<=m.y+m.height;}).toBe(true);
  await page.screenshot({path:'.local/screenshots/vehicle-window-mobile.png',timeout:5000});
  await popup.locator('.leaflet-popup-close-button').click();let release,startedRequest=false;const wait=new Promise(r=>release=r);
  await page.route('**/api/monitoring/vehicles/1/address',async r=>{startedRequest=true;await wait;await r.fulfill({json:{latitude:50.45,longitude:30.52,address:'Late'}}).catch(()=>{});});
  await page.locator('.leaflet-marker-icon').click();await expect.poll(()=>!!startedRequest).toBe(true);await popup.locator('.leaflet-popup-close-button').click();release();await expect(popup).toHaveCount(0);
  await page.route('**/api/monitoring/vehicles/1/address',r=>r.fulfill({status:404,json:{}}));await page.locator('.leaflet-marker-icon').click();await expect(page.getByRole('alert')).toContainText('Транспорт більше недоступний');await expect(popup).toHaveCount(0);
});
