import { test, expect } from '@playwright/test';

async function setup(page, allowed=true) {
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{map:{view:allowed},vehicles:{},users:{}}}}));
  await page.route('**/api/monitoring/vehicles/*/address',r=>r.fulfill({json:{latitude:null,longitude:null,address:null}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
  await page.route('**/api/monitoring',r=>r.fulfill(allowed?{json:{vehicles:[],groups:[],memberships:[],geozones:[]}}:{status:403,json:{}}));
  await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
}
const polygon={type:'Polygon',coordinates:[[[30.52,50.45],[30.5201,50.45],[30.5201,50.4501],[30.52,50.45]]]};

test('legacy address control searches, selects polygon and point, retains text and collapses',async({page})=>{
  await setup(page);
  let requests=[];
  await page.route('**/api/geocoding/search',r=>{requests.push(r.request().postDataJSON());return r.fulfill({json:[{name:'Хрещатик, Київ',lat:50.45,lng:30.52,geometry:polygon},{name:'<img src=x onerror=alert(1)>',lat:50.45,lng:30.52}]});});
  await page.goto('/map/monitoring');
  const open=page.getByRole('button',{name:'Пошук адреси на карті',exact:true});
  await expect(page.locator('.searchbox-collapsed')).toHaveCSS('width','48px');await open.click();
  const input=page.getByRole('textbox',{name:'Адреса на карті'});
  await expect(input).toBeFocused();await expect(page.locator('.searchbox')).toHaveCSS('width','360px');
  await input.fill('Київ');await expect(page.getByRole('button',{name:'Хрещатик, Київ',exact:true})).toBeVisible();
  expect(requests).toEqual([{query:'Київ',includeGeometry:true}]);
  await expect(page.locator('.searchbox-address-list img')).toHaveCount(0);
  await page.screenshot({path:'.local/screenshots/address-search-desktop.png',fullPage:true});
  await page.getByRole('button',{name:'Хрещатик, Київ',exact:true}).click();
  const area=page.locator('.leaflet-overlay-pane path[stroke="blue"]');
  await expect(area).toHaveCount(1);await expect(area).toHaveAttribute('fill-opacity','0.2');await expect(input).toHaveValue('Київ');
  // A 0.0001 degree longitude span is about 75 px at the legacy zoom 20.
  await expect.poll(async()=>(await area.boundingBox()).width).toBeGreaterThan(70);
  expect((await area.boundingBox()).width).toBeLessThan(80);
  await page.getByRole('button',{name:'Згорнути пошук адреси'}).click();await expect(area).toHaveCount(0);
  await open.click();await expect(input).toHaveValue('Київ');await input.press('Enter');
  await page.getByRole('button',{name:'Хрещатик, Київ',exact:true}).press('Enter');await expect(area).toHaveCount(1);
  await page.getByRole('button',{name:'Знайти адресу',exact:true}).click();
  await page.getByRole('button',{name:'<img src=x onerror=alert(1)>',exact:true}).click();await expect(area).toHaveCount(0);
  await input.fill('');await expect(page.locator('.searchbox-address-list')).toBeHidden();
  await page.setViewportSize({width:375,height:812});
  await input.fill('Київ');await expect(page.getByRole('button',{name:'Хрещатик, Київ',exact:true})).toBeVisible();
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  await page.screenshot({path:'.local/screenshots/address-search-mobile.png',fullPage:true});
});

test('search cancels on collapse and removes controls on access loss',async({page})=>{
  await setup(page);let release;let startedResolve;
  const started=new Promise(resolve=>startedResolve=resolve);
  const pending=new Promise(resolve=>release=resolve);
  await page.route('**/api/geocoding/search',async r=>{startedResolve();await pending;await r.fulfill({json:[{name:'Stale result',lat:50,lng:30,geometry:polygon}]}).catch(()=>{});});
  await page.goto('/monitoring');await page.getByRole('button',{name:'Пошук адреси на карті',exact:true}).click();
  await page.getByRole('textbox',{name:'Адреса на карті'}).fill('Київ');await started;
  await page.getByRole('button',{name:'Згорнути пошук адреси'}).click();release();
  await page.getByRole('button',{name:'Пошук адреси на карті',exact:true}).click();
  await expect(page.locator('.searchbox-address-list')).toBeHidden();
  await page.unroute('**/api/geocoding/search');
  await page.route('**/api/geocoding/search',r=>r.fulfill({status:403,json:{}}));
  await page.getByRole('button',{name:'Знайти адресу',exact:true}).click();
  await expect(page.locator('.tracknet-address-search')).toHaveCount(0);
  await expect(page.getByRole('button',{name:'Рулетка',exact:true})).toHaveCount(0);
  await expect(page.getByRole('alert')).toContainText('Недостатньо прав');
});

test('no address control without map access',async({page})=>{
  await setup(page,false);await page.goto('/monitoring');
  await expect(page.getByRole('alert')).toContainText('Недостатньо прав');
  await expect(page.locator('.tracknet-address-search')).toHaveCount(0);
});

test('typing waits 300 ms, empty results and service errors stay in the search box',async({page})=>{
  await setup(page);let calls=0;let fail=false;
  await page.route('**/api/geocoding/search',r=>{calls++;return r.fulfill(fail?{status:503,json:{message:'Сервіс недоступний'}}:{json:[]});});
  await page.goto('/monitoring');await page.getByRole('button',{name:'Пошук адреси на карті',exact:true}).click();
  await page.clock.install();
  const input=page.getByRole('textbox',{name:'Адреса на карті'});
  await input.fill('Київ');await page.clock.runFor(299);expect(calls).toBe(0);
  await page.clock.runFor(1);await expect(page.locator('.searchbox-address-list').getByRole('status')).toHaveText('Адрес не знайдено.');expect(calls).toBe(1);
  fail=true;await input.press('Enter');await expect(page.getByRole('alert')).toHaveText('Сервіс недоступний');
  await input.fill('');await page.clock.runFor(300);expect(calls).toBe(2);
  await input.evaluate(el=>el.blur());await page.keyboard.press('Enter');
  await expect(page.locator('.searchbox-collapsed')).toBeVisible();
});
