import { monitoringAction } from './monitoring-action.mjs';
import {test,expect} from '@playwright/test';
async function setup(page,address='Київ, <img src=x>') {
  const state={vehicle:{id:1,name:'Авто',displayName:'AA1234 <b>Тест</b>',latitude:50.45,longitude:30.52,speed:12,moduleState:true,latestPosTime:'2026-11-28T10:20:30',imageId:1,imageViewId:10,direction:0},denied:false};
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{map:{view:true},vehicles:{},users:{}}}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
  await page.route('**/api/monitoring',r=>r.fulfill(state.denied?{status:403,json:{}}:{json:{vehicles:[state.vehicle],groups:[{id:10,name:'Доступна група'}],memberships:[{vehicleId:1,groupId:10}],geozones:[]}}));
  await page.route('**/api/monitoring/vehicles/1/sensors',r=>r.fulfill({json:{sensors:[]}}));
  await page.route('**/api/monitoring/vehicles/1/address',r=>r.fulfill({json:{latitude:state.vehicle.latitude,longitude:state.vehicle.longitude,address}}));
  await page.route('**/api/monitoring/vehicles/1/photo',r=>r.fulfill({contentType:'image/png',body:Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jZ1kAAAAASUVORK5CYII=','base64')}));
  await page.goto('/monitoring');await page.locator('.leaflet-marker-icon').click();
  await expect(page.locator('.vehicle-map-window')).toBeVisible();return state;
}
test('GPS anti-spoof warning follows a live episode and clears on recovery',async({page})=>{
  const state=await setup(page,'Київ, Україна');
  await page.getByRole('treeitem',{name:/Доступна група/}).locator('.p-tree-node-toggle-button').click();
  const badge=page.locator('app-transport-tree .gps-warning-badge');
  const marker=page.locator('.gps-warning-marker');
  const panel=page.locator('.vehicle-map-window .gps-warning');
  state.vehicle.speed=null;
  state.vehicle.displayName='Renault Kangoo';
  state.vehicle.imageViewId=null;
  await monitoringAction(page,'Оновити');
  await expect(panel).toContainText('Немає достовірних даних руху');
  await expect(badge).toBeVisible();
  state.vehicle.antiSpoof={startedAt:'2026-11-28T10:21:12',rejectedCount:157};
  await page.evaluate(()=>document.dispatchEvent(new Event('visibilitychange')));
  await expect(badge).toBeVisible();
  await expect(page.locator('.gps-blocked')).toHaveText(['! 1','! 1']);
  await expect(marker).toBeVisible();
  await expect(panel).toContainText('Активний антиспуфінг GPS');
  await expect(panel).toContainText('Пристрій на зв’язку');
  await expect(panel.locator('dd')).toHaveText(['28.11.2026 10:21:12','157','28.11.2026 10:20:30']);
  await page.screenshot({path:'.local/screenshots/anti-spoof.png'});
  state.vehicle.antiSpoof.rejectedCount++;
  await monitoringAction(page,'Оновити');
  await expect(panel).toContainText('158');
  await expect(marker).toHaveAttribute('title',/158/);
  await page.locator('.vehicle-map-window .leaflet-popup-close-button').click();
  await marker.click();
  await expect(panel).toBeVisible();
  state.vehicle.moduleState=false;
  state.vehicle.speed=12;
  await monitoringAction(page,'Оновити');
  await expect(panel).toHaveCount(0);
  await expect(page.locator('.vehicle-map-window')).toContainText('Не в мережі');
  await expect(page.locator('.vehicle-map-window')).not.toContainText('Швидкість');
  await expect(page.locator('.leaflet-marker-icon[src*="/off/"]')).toHaveCount(1);
  await expect(page.locator('.count-box.offline')).toHaveText(['1','1']);
  await expect(page.locator('.gps-blocked')).toHaveCount(0);
  state.vehicle={...state.vehicle,moduleState:true,speed:12,antiSpoof:null};
  await monitoringAction(page,'Оновити');
  await expect(page.locator('.vehicle-map-window')).toContainText('Рухається');
  await expect(panel).toHaveCount(0);
  await expect(badge).toHaveCount(0);
  await expect(marker).toHaveCount(0);
  await expect(page.locator('.gps-blocked')).toHaveCount(0);
});
test('live device clock error supersedes an old anti-spoof episode',async({page})=>{
  const state=await setup(page,'Київ');
  Object.assign(state.vehicle,{displayName:'МАЗ-5334 КА3623АВ',imageViewId:null,speed:null,latestPosTime:'2026-12-25T20:33:27',
    antiSpoof:{startedAt:'2026-12-25T20:33:28',rejectedCount:3},
    gpsIssue:{code:'invalid',reasons:['future-time'],deviceTime:'2028-03-10T06:05:21'}});
  await monitoringAction(page,'Оновити');
  const panel=page.locator('.vehicle-map-window .gps-warning');
  await expect(panel).toContainText('час пристрою випереджає сервер');
  await expect(panel).toContainText('10.03.2028 06:05:21');
  await expect(panel).not.toContainText('антиспуфінг');
  await expect(panel).not.toContainText('Початок аномалії');
  await page.screenshot({path:'.local/screenshots/gps-clock-error.png'});
});
test('GPS diagnostics replace stale movement and clear on a fresh packet',async({page})=>{
  const state=await setup(page,'Київ, Україна');
  const panel=page.locator('.vehicle-map-window .gps-warning');
  const popup=page.locator('.vehicle-map-window');
  state.vehicle.imageViewId=null;
  state.vehicle.displayName='RENAULT Kangoo АА6179ІС';
  state.vehicle.latestPosTime='2026-12-29T20:37:40';
  const issue={intervalSeconds:60,silenceSeconds:83,reasons:[]};
  for(const [data,message] of [
    [{code:'missing'},'Не надходять GPS-пакети'],
    [{code:'invalid',reasons:['satellites','outside-ukraine']},'недостатньо супутників, поза межами України'],
    [{code:'stale'},'застарілі GPS-позиції'],
    [{code:'invalid',reasons:['satellites'],archiveDays:1,deviceTime:'2026-12-29T20:37:40'},'недостатньо супутників. Архівні дані'],
    [{code:'archive',archiveDays:0,deviceTime:'2026-12-30T03:37:40'},'Архівні дані'],
    [{code:'archive',archiveDays:1,deviceTime:'2026-12-29T20:37:40'},'Архівні дані'],
    [{code:'archive',archiveDays:2,deviceTime:'2026-12-28T20:37:40'},'Архівні дані']
  ]){
    state.vehicle.gpsIssue={...issue,...data};
    await monitoringAction(page,'Оновити');
    const archive=data.code==='archive';
    await expect(archive?popup:panel).toContainText(message);
    await expect(popup).not.toContainText('Рухається');
    await expect(popup).not.toContainText('Швидкість');
    if(archive){
      await expect(popup).toContainText(data.deviceTime.slice(0,10).split('-').reverse().join('.'));
      await expect(page.locator('.count-box.gps-blocked')).toHaveCount(0);
      await expect(page.locator('.count-box.stopped')).toHaveText(['1','1']);
      await expect(page.locator('.gps-warning-marker')).toHaveCount(0);
      await expect(panel).toHaveCount(0);
    } else await expect(page.locator('.count-box.gps-blocked').first()).toHaveCSS('background-color','rgb(183, 25, 51)');
    await expect(page.locator('.count-box.moving')).toHaveText(['0','0']);
    await expect(page.locator(archive?'.leaflet-marker-icon[src*="/stay/"]':'.gps-warning-marker')).toHaveAttribute('title',new RegExp(message));
    if(archive && data.archiveDays===1)await page.screenshot({path:'.local/screenshots/gps-archive.png'});
  }
  state.vehicle.gpsIssue=null;
  await monitoringAction(page,'Оновити');
  await expect(popup).toContainText('Рухається');
  await expect(panel).toHaveCount(0);
});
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
