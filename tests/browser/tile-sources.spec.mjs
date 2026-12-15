import {test,expect} from '@playwright/test';
const sources=[{id:'osm',name:'Основна OSM',url:'/test-tiles/base/{z}/{x}/{y}.png',main:true,minZoom:0,maxZoom:19,opacity:1,attribution:'© Test'},
{id:'local',name:'Локальний шар',url:'/test-tiles/local/{z}/{x}/{y}.png',main:false,minZoom:0,maxZoom:19,opacity:.5,attribution:'© Local'}];
async function setup(page, layers = sources){
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{map:{view:true,edit:true,delete:true}}}}));
 await page.route('**/api/monitoring/config',r=>r.fulfill({json:{defaultSource:'osm',sources:layers}}));
 await page.route('**/api/monitoring',r=>r.fulfill({json:{vehicles:[],groups:[],memberships:[],geozones:[]}}));
 await page.route('**/api/geozones',r=>r.fulfill({json:[]}));await page.route('**/api/saved-routes',r=>r.fulfill({json:[]}));
 await page.route('**/test-tiles/**',r=>r.fulfill({contentType:'image/svg+xml',body:'<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256"><rect width="256" height="256" fill="#eef2f5"/></svg>'}));
}
test('null native zoom requests detailed tiles and follows zoom changes',async({page})=>{
 const errors=[];
 page.on('pageerror',error=>errors.push(error.message));
 page.on('console',msg=>{if(msg.type()==='error' && msg.text().includes('TypeError'))errors.push(msg.text());});
 await setup(page,[{...sources[0],maxNativeZoom:null}]);
 let release;
 const ready=new Promise(resolve=>{release=resolve;});
 await page.route('**/api/monitoring',async route=>{
   await ready;
   await route.fulfill({json:{vehicles:[{id:1,name:'Авто',latitude:50.45,longitude:30.52,speed:0}],groups:[],memberships:[],geozones:[]}});
 });
 await page.goto('/monitoring');
 const tile=page.locator('img.leaflet-tile[src*="/base/"]').first();
 await expect(tile).toBeVisible();
 const zoom=Number((await tile.getAttribute('src')).split('/').at(-3));
 release();
 await expect(page.locator('.leaflet-marker-icon').first()).toBeVisible();
 await expect(page.locator('img.leaflet-tile[src*="/base/15/"]').first()).toBeVisible();
 expect(zoom).toBe(11);
 await page.locator('.leaflet-control-zoom-in').click();
 await expect(page.locator('img.leaflet-tile[src*="/base/16/"]').first()).toBeVisible();
 expect(errors).toEqual([]);
});
for(const path of ['monitoring','geozones','saved-routes'])test(`tile source panel, layers and persistence on ${path}`,async({page})=>{
 await setup(page);await page.goto('/'+path);
 await expect(page.locator('img.leaflet-tile[src*="/base/"]').first()).toBeVisible();
 await page.getByRole('button',{name:'Джерела карти',exact:true}).click();
 const panel=page.getByRole('region',{name:'Джерела карти',exact:true});await expect(panel).toBeVisible();
 await expect(panel.getByRole('checkbox',{name:'Основна OSM'})).toBeChecked();
 await panel.getByRole('checkbox',{name:'Локальний шар'}).check();
 await expect(page.locator('img.leaflet-tile[src*="/local/"]').first()).toBeAttached();
 const slider=panel.getByRole('slider',{name:'Непрозорість Локальний шар'});await slider.fill('30');
 await expect.poll(()=>page.locator('img.leaflet-tile[src*="/local/"]').first().evaluate(e=>e.closest('.leaflet-layer').style.opacity)).toBe('0.3');
 if(path==='monitoring')await page.screenshot({path:'outputs/tile-sources-panel.png'});
 const splitter=panel.getByRole('separator');await splitter.focus();await page.keyboard.press('ArrowLeft');
 await expect.poll(()=>panel.evaluate(e=>Math.round(e.getBoundingClientRect().width))).toBe(360);
 await panel.getByRole('checkbox',{name:'Основна OSM'}).uncheck();
 await expect(page.locator('img.leaflet-tile[src*="/base/"]')).toHaveCount(0);
 await panel.getByRole('button',{name:'Закрити джерела карти'}).click();await expect(panel).not.toBeVisible();
 await page.reload();await page.getByRole('button',{name:'Джерела карти',exact:true}).click();
 await expect(panel.getByRole('checkbox',{name:'Основна OSM'})).not.toBeChecked();await expect(panel.getByRole('checkbox',{name:'Локальний шар'})).toBeChecked();await expect(slider).toHaveValue('30');
 await expect.poll(()=>panel.evaluate(e=>Math.round(e.getBoundingClientRect().width))).toBe(360);
 await page.setViewportSize({width:390,height:844});await expect.poll(()=>panel.evaluate(e=>e.getBoundingClientRect().right)).toBeLessThanOrEqual(390);
});
test('stored selection is shared across all three maps; removed source falls back safely',async({page})=>{
 await setup(page);await page.goto('/monitoring');await page.getByRole('button',{name:'Джерела карти',exact:true}).click();await page.getByRole('checkbox',{name:'Локальний шар'}).check();
 for(const path of ['geozones','saved-routes']){await page.goto('/'+path);await page.getByRole('button',{name:'Джерела карти',exact:true}).click();await expect(page.getByRole('checkbox',{name:'Локальний шар'})).toBeChecked();}
 await page.evaluate(()=>localStorage.setItem('tracknet.map.sources.v1',JSON.stringify({base:'removed',overlays:['gone'],opacity:{}})));
 await page.reload();await page.getByRole('button',{name:'Джерела карти',exact:true}).click();await expect(page.getByRole('checkbox',{name:'Основна OSM'})).toBeChecked();await expect(page.getByRole('checkbox',{name:'Локальний шар'})).not.toBeChecked();
});

test('tile failure is visible and disabling the layer clears it; pointer resize works',async({page})=>{
 await setup(page);await page.route('**/test-tiles/local/**',r=>r.fulfill({status:404,body:''}));
 await page.goto('/monitoring');await page.getByRole('button',{name:'Джерела карти',exact:true}).click();
 await page.getByRole('checkbox',{name:'Локальний шар'}).check();await expect(page.getByText('Тайли джерела недоступні.')).toBeVisible();
 await page.getByRole('checkbox',{name:'Локальний шар'}).uncheck();await expect(page.getByText('Тайли джерела недоступні.')).toHaveCount(0);
 const grip=await page.getByRole('separator',{name:'Ширина джерел карти'}).boundingBox();await page.mouse.move(grip.x+4,grip.y+80);await page.mouse.down();await page.mouse.move(grip.x-76,grip.y+80);await page.mouse.up();
 await expect.poll(()=>page.evaluate(()=>Number(localStorage.getItem('tracknet.map.sources.width')))).toBe(420);
});
test('configuration error allows retry without breaking the map',async({page})=>{
 await setup(page);let failed=true;await page.route('**/api/monitoring/config',r=>failed?r.fulfill({status:503,json:{}}):r.fulfill({json:{defaultSource:'osm',sources}}));
 await page.goto('/monitoring');await page.getByRole('button',{name:'Джерела карти',exact:true}).click();await expect(page.getByRole('alert')).toContainText('Не вдалося завантажити джерела');
 failed=false;await page.getByRole('button',{name:'Повторити',exact:true}).click();await expect(page.getByRole('checkbox',{name:'Основна OSM'})).toBeChecked();
});
