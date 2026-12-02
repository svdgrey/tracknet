import {setTransportTags} from './tag-search-helper.mjs';
import {test,expect} from '@playwright/test';

async function setup(page, rights={map:{view:true,edit:true},vehicles:{view:true},users:{view:true}}, username='admin') {
  await page.route('**/api/**',r=>r.fulfill({status:403,json:{}}));
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username,firstname:'Admin',lastname:'Admin',rights}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
  await page.route('**/api/saved-routes/0',r=>r.fulfill({json:{id:0,name:'Новий маршрут',data:'[]',version:'new'}}));
  await page.route('**/api/saved-routes',r=>r.fulfill({json:[]}));
  await page.route('**/api/vehicle-groups',r=>r.fulfill({json:[]}));
  await page.route('**/api/vehicles',r=>r.fulfill({json:[{id:1,name:'Авто 1',licenseNo:'AA1234'},{id:2,name:'Авто 2',licenseNo:'BB5678'}]}));
}

test('all authenticated screens share one header, rail and breadcrumb; login is outside Home',async({page})=>{
  await setup(page);
  for(const path of ['/', '/users','/user/1','/usergroup/1','/vehicles','/vehicle/1','/vehiclegroup/1','/modules','/module/1','/catalog/brand','/geozones','/saved-routes','/reports/module-state','/reports/geozones','/reports/geozone-stops','/reports/vehicles-trip-report','/reports/vehicles-period-trip-report','/reports/vehicles-period-trip-stops','/reports/vehicles-period-trip-sadm']) {
    await page.goto(path);
    await expect(page.locator('.legacy-topbar')).toHaveCount(1);
    await expect(page.locator('.legacy-breadcrumb')).toBeVisible();
    expect((await page.locator('.legacy-rail').boundingBox()).width).toBe(75);
    expect((await page.locator('.layout-main').boundingBox()).x).toBe(75);
    await expect(page.locator('#menu-button')).toHaveCount(0);
  }
  await page.goto('/login');await expect(page.locator('app-home')).toHaveCount(0);
});

test('shell persists across navigation, search filters vehicles, print hides chrome, mobile rail stays narrow',async({page})=>{
  await setup(page);await page.goto('/vehicles');
  await page.locator('app-home').evaluate(e=>e.dataset.testIdentity='persistent');
  await setTransportTags(page, ['BB5678']);
  await expect(page.locator('.vehicles-table tbody tr')).toHaveCount(1);await expect(page.locator('.vehicles-table tbody')).toContainText('Авто 2');
  await page.screenshot({path:'.local/screenshots/home-vehicles.png'});
  await page.getByRole('link',{name:'Користувачі',exact:true}).click();await expect(page).toHaveURL(/\/users$/);
  await expect(page.locator('app-home')).toHaveAttribute('data-test-identity','persistent');
  await expect(page.locator('.legacy-flyout')).toHaveCount(0);
  await page.getByRole('link',{name:'Звіти',exact:true}).click();
  await expect(page.locator('.legacy-breadcrumb')).toContainText('Звіти');
  await page.emulateMedia({media:'print'});await expect(page.locator('.legacy-rail')).toBeHidden();await expect(page.locator('.legacy-topbar')).toBeHidden();await expect.poll(async()=>(await page.locator('.layout-main').boundingBox()).x).toBe(0);
  await page.emulateMedia({media:'screen'});await page.goto('/vehicles');
  await page.setViewportSize({width:375,height:812});expect((await page.locator('.legacy-rail').boundingBox()).width).toBe(48);expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  await page.screenshot({path:'.local/screenshots/home-vehicles-mobile.png'});
});

test('restricted and guest menus cannot expose management links; unauthenticated routes redirect',async({page})=>{
  await setup(page,{vehicles:{view:true}});await page.goto('/vehicles');
  await expect(page.getByRole('link',{name:'Звіти',exact:true})).toHaveCount(0);
  await expect(page.getByRole('link',{name:'Моніторинг',exact:true})).toHaveCount(0);
  await expect(page.getByRole('link',{name:'Користувачі',exact:true})).toHaveCount(0);
  await expect(page.getByRole('link',{name:'Геозони',exact:true})).toHaveCount(0);
  await page.keyboard.press('Escape');await expect(page.locator('.legacy-flyout')).toHaveCount(0);
  await setup(page,{map:{view:true}},'guest');await page.goto('/monitoring');
  await expect(page.getByRole('button',{name:'Керування',exact:true})).toHaveCount(0);await expect(page.getByRole('link',{name:'Звіти',exact:true})).toHaveCount(0);
  await page.route('**/api/auth/me',r=>r.fulfill({status:401,json:{}}));await page.goto('/vehicles');await expect(page).toHaveURL(/\/login$/);await expect(page.locator('app-home')).toHaveCount(0);
});

test('rail navigation and avatar logout preserve editor unsaved changes cancellation',async({page})=>{
  await setup(page);await page.goto('/saved-routes');await page.getByRole('button',{name:'Новий маршрут'}).click();
  await page.locator('#zone-name').fill('Незбережений маршрут');
  page.on('dialog',dialog=>dialog.dismiss());
  await page.getByRole('link',{name:'Моніторинг',exact:true}).click();await expect(page).toHaveURL(/\/saved-routes$/);
  await page.getByRole('button',{name:'Обліковий запис'}).click();await page.getByRole('button',{name:'Вийти',exact:true}).click();
  await expect(page).toHaveURL(/\/saved-routes$/);await expect(page.locator('#zone-name')).toHaveValue('Незбережений маршрут');
});

test('default entry opens the map without a Home button and preserves map permissions',async({page})=>{
  await setup(page);
  await page.route('**/api/monitoring',r=>r.fulfill({json:{vehicles:[],groups:[],memberships:[],geozones:[]}}));
  await page.goto('/');
  await expect(page).toHaveURL(/\/monitoring$/);
  await expect(page.getByRole('region',{name:'Карта транспорту'})).toBeVisible();
  await expect(page.getByRole('link',{name:'Головна панель',exact:true})).toHaveCount(0);
  await expect(page.locator('.legacy-rail a').first()).toHaveAttribute('href','/monitoring');
  await setup(page,{vehicles:{view:true}});
  let mapRequests=0;
  await page.route('**/api/monitoring',r=>{mapRequests++;return r.fulfill({status:403,json:{}});});
  await page.goto('/');
  await expect(page).toHaveURL(/\/monitoring$/);
  await expect(page.getByRole('alert')).toContainText('Недостатньо прав');
  expect(mapRequests).toBeGreaterThan(0);
  await expect(page.locator('app-transport-tree .vehicle')).toHaveCount(0);
});
