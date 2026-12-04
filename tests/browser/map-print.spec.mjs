import { monitoringAction } from './monitoring-action.mjs';
import {test,expect} from '@playwright/test';

const snapshot={vehicles:[],groups:[],memberships:[],geozones:[{id:1,name:'Зона',shapes:JSON.stringify({type:'FeatureCollection',features:[{type:'Feature',properties:{},geometry:{type:'Polygon',coordinates:[[[30.51,50.44],[30.53,50.44],[30.53,50.46],[30.51,50.44]]]}}]})}]};
async function setup(page, reply=()=>({json:snapshot})) {
  await page.route('**/api/monitoring/vehicles/*/history/address?*',r=>r.fulfill({json:{address:null}}));
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{map:{view:true},vehicles:{},users:{}}}}));
  await page.route('**/api/monitoring/vehicles/*/address',r=>r.fulfill({json:{latitude:null,longitude:null,address:null}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
  let calls=0;await page.route('**/api/monitoring',r=>r.fulfill(reply(++calls)));
  await page.addInitScript(()=>{window.prints=[];window.print=()=>{
    const map=document.querySelector('.tracknet-map-print');
    window.prints.push({orientation:map.dataset.orientation,width:map.style.width,height:map.style.height,paths:map.querySelectorAll('.monitoring-geozone').length,controls:map.querySelectorAll('.leaflet-control-zoom,.leaflet-control-browser-print').length,printing:document.body.classList.contains('tracknet-map-printing'),css:[...document.querySelectorAll('head style')].map(s=>s.textContent).find(s=>s.includes('size:A4'))});
    const copy=document.documentElement.cloneNode(true);copy.querySelectorAll('script,link[rel="stylesheet"]').forEach(s=>s.remove());
    const css=document.createElement('style');css.textContent=[...document.styleSheets].map(s=>{try{return [...s.cssRules].map(r=>r.cssText).join('\n');}catch{return '';}}).join('\n');copy.querySelector('head').append(css);window.printDocument=copy.outerHTML;
    window.dispatchEvent(new Event('afterprint'));
  };});
  await page.goto('/monitoring');await expect(page.getByRole('button',{name:'Друк мапи',exact:true})).toBeVisible();
}
async function choose(page,name) {
  await page.getByRole('button',{name:'Друк мапи',exact:true}).click();
  await page.getByRole('button',{name,exact:true}).click();
}
test('legacy print menu, A4 orientations, visible geozones and cleanup',async({page,context})=>{
  await setup(page);
  await page.getByRole('button',{name:'Друк мапи',exact:true}).hover();
  await expect(page.getByRole('button',{name:'Книжкова орієнтація'})).toBeVisible();
  await page.screenshot({path:'.local/screenshots/map-print-menu.png',fullPage:true});
  for(const [name,orientation,width,height] of [['Книжкова орієнтація','Portrait','186mm','273mm'],['Альбомна орієнтація','Landscape','273mm','186mm']]) {
    await choose(page,name);await expect.poll(()=>page.evaluate(()=>window.prints.at(-1)?.orientation)).toBe(orientation);
    const result=await page.evaluate(()=>window.prints.at(-1));
    expect(result).toMatchObject({width,height,paths:1,controls:0,printing:true});expect(result.css).toContain(`size:A4 ${orientation.toLowerCase()}`);
    await expect(page.locator('.tracknet-map-print')).toHaveCount(0);await expect(page.locator('body')).not.toHaveClass(/tracknet-map-printing/);
    await expect(page.locator('.monitoring-geozone')).toHaveCount(1);
  }
  const sheet=await context.newPage();await sheet.emulateMedia({media:'print'});
  await sheet.setContent(await page.evaluate(()=>window.printDocument));
  await expect(sheet.locator('app-root')).toBeHidden();await expect(sheet.locator('.tracknet-map-print')).toBeVisible();
  await sheet.screenshot({path:'.local/screenshots/map-print-sheet.png',fullPage:true});await sheet.close();
  await page.setViewportSize({width:375,height:812});await page.getByRole('button',{name:'Друк мапи',exact:true}).click();
  await expect(page.getByRole('button',{name:'Друк обраної зони'})).toBeVisible();
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  await page.screenshot({path:'.local/screenshots/map-print-mobile.png',fullPage:true});
});
test('selected area uses the legacy rectangle, auto orientation and Escape cancellation',async({page})=>{
  await setup(page);await choose(page,'Друк обраної зони');
  const map=page.getByRole('region',{name:'Карта транспорту'});await expect(map).toHaveClass(/leaflet-browser-print--custom/);
  const box=await map.boundingBox(),x=box.x+box.width/2,y=box.y+box.height/2;
  await page.mouse.move(x,y);await page.mouse.down();await page.mouse.move(x+180,y+60);
  await expect(page.locator('path[stroke="gray"][stroke-dasharray="5, 10"]')).toHaveCount(1);
  await page.screenshot({path:'.local/screenshots/map-print-area.png',fullPage:true});
  await page.mouse.up();await expect.poll(()=>page.evaluate(()=>window.prints.length)).toBe(1);
  expect(await page.evaluate(()=>window.prints[0].orientation)).toBe('Landscape');
  await expect(map).not.toHaveClass(/leaflet-browser-print--custom/);
  await choose(page,'Друк обраної зони');await expect(map).toHaveClass(/leaflet-browser-print--custom/);
  await page.mouse.move(x,y);await page.mouse.down();await page.mouse.move(x+60,y+80);await page.keyboard.press('Escape');await page.mouse.up();
  await expect(map).not.toHaveClass(/leaflet-browser-print--custom/);await expect(page.locator('path[stroke="gray"]')).toHaveCount(0);
  expect(await page.evaluate(()=>window.prints.length)).toBe(1);
});
test('rights revoked before the dialog discard the print map',async({page})=>{
  await setup(page,n=>n>=3?{status:403,json:{}}:{json:snapshot});
  await choose(page,'Книжкова орієнтація');await expect(page.getByRole('alert')).toContainText('Недостатньо прав');
  await expect(page.getByRole('button',{name:'Друк мапи',exact:true})).toHaveCount(0);
  await expect(page.locator('.tracknet-map-print')).toHaveCount(0);expect(await page.evaluate(()=>window.prints.length)).toBe(0);
});
test('changed object visibility cancels an already prepared print map',async({page})=>{
  await setup(page,n=>({json:n>=3?{...snapshot,geozones:[]}:snapshot}));
  await choose(page,'Альбомна орієнтація');await expect(page.getByRole('alert')).toContainText('Доступні дані карти змінилися');
  await expect(page.locator('.tracknet-map-print')).toHaveCount(0);expect(await page.evaluate(()=>window.prints.length)).toBe(0);
});

test('no print control when the map is denied initially',async({page})=>{
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{map:{},vehicles:{},users:{}}}}));
  await page.route('**/api/monitoring/vehicles/*/address',r=>r.fulfill({json:{latitude:null,longitude:null,address:null}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({status:403,json:{}}));
  await page.route('**/api/monitoring',r=>r.fulfill({status:403,json:{}}));
  await page.goto('/monitoring');await expect(page.getByRole('alert')).toContainText('Недостатньо прав');
  await expect(page.getByRole('button',{name:'Друк мапи',exact:true})).toHaveCount(0);
});

test('failed map images prevent incomplete printing and restore the page',async({page})=>{
  await setup(page);
  await page.route('**/api/monitoring/vehicles/*/address',r=>r.fulfill({json:{latitude:null,longitude:null,address:null}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:'http://localhost:4200/test-tiles/{z}/{x}/{y}.png',attribution:'Test'}}));
  await page.route('**/test-tiles/**',r=>r.abort());await page.reload();
  await choose(page,'Книжкова орієнтація');
  await expect(page.getByRole('alert').filter({hasText:'зображення карти для друку'})).toBeVisible();
  await expect(page.locator('.tracknet-map-print')).toHaveCount(0);expect(await page.evaluate(()=>window.prints.length)).toBe(0);
});

test('vehicle and selected history print with legacy track styling, hidden zones stay hidden',async({page})=>{
  const vehicle={id:1,name:'Автомобіль',latitude:50.45,longitude:30.52,speed:0,imageId:1,direction:0,moduleState:true,latestPosTime:'2026-11-28T10:00:00'};
  await setup(page,()=>({json:{...snapshot,vehicles:[vehicle]}}));
  await page.route('**/api/monitoring/vehicles/1/sensors',r=>r.fulfill({json:{sensors:[]}}));
  const points=[{time:'2026-11-28T10:00:00',latitude:50.45,longitude:30.52,speed:10},{time:'2026-11-28T10:10:00',latitude:50.46,longitude:30.53,speed:10}];
  await page.route('**/api/monitoring/vehicles/1/history?*',r=>r.fulfill({json:{pointCount:2,invalidPointCount:0,gapCount:0,distanceMeters:1000,trips:[],tracks:[points]}}));
  await page.getByRole('button',{name:'Геозони',exact:true}).click();await page.getByRole('checkbox',{name:'Геозона: Зона',exact:true}).uncheck();
  await page.getByRole('button',{name:'Закрити список геозон'}).click();await page.getByRole('treeitem',{name:/Без групи/}).locator('.p-tree-node-toggle-button').click();await page.locator('app-transport-tree .vehicle').click();await monitoringAction(page, 'Пройдений шлях');
  await expect(page.locator('.history-track')).toHaveCount(1);
  await choose(page,'Альбомна орієнтація');await expect.poll(()=>page.evaluate(()=>window.prints.length)).toBe(1);
  const printed=await page.evaluate(()=>{
    const doc=new DOMParser().parseFromString(window.printDocument,'text/html'),map=doc.querySelector('.tracknet-map-print');
    return {markers:map.querySelectorAll('.leaflet-marker-icon').length,zones:map.querySelectorAll('.monitoring-geozone').length,blue:map.querySelectorAll('path[stroke="#0000FF"][stroke-width="8"]').length,white:map.querySelectorAll('path[stroke="#FFFFFF"][stroke-dasharray="10,20"]').length};
  });
  expect(printed).toEqual({markers:1,zones:0,blue:1,white:1});await expect(page.locator('.history-track')).toHaveCount(1);
});

