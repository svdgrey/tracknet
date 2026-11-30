import { monitoringAction } from './monitoring-action.mjs';
import { test, expect } from '@playwright/test';

test('legacy ruler measures, finishes, clears and disappears on map access loss', async ({page}) => {
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,firstname:'Тест',rights:{map:{view:true},vehicles:{},users:{}}}}));
  await page.route('**/api/monitoring/vehicles/*/address',r=>r.fulfill({json:{latitude:null,longitude:null,address:null}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
  let revoked=false;
  await page.route('**/api/monitoring',r=>r.fulfill(revoked?{status:403,json:{}}:{json:{vehicles:[],groups:[],memberships:[],geozones:[]}}));
  await page.goto('/map/monitoring');await expect(page).toHaveURL(/\/monitoring$/);
  const ruler=page.getByRole('button',{name:'Рулетка',exact:true});
  await expect(ruler).toHaveAttribute('aria-pressed','false');
  await ruler.click();await expect(ruler).toHaveAttribute('aria-pressed','true');
  const map=page.getByRole('region',{name:'Карта транспорту'});
  const box=await map.boundingBox(); const x=box.x+box.width/2,y=box.y+box.height/2;
  await page.mouse.click(x-120,y);await page.mouse.move(x,y);
  await expect(page.locator('.leaflet-measure-tooltip-total')).toHaveText(/\d.* (м|км)/);
  await page.mouse.click(x,y);await page.mouse.move(x+100,y);
  await expect(page.locator('.leaflet-measure-tooltip-total')).toHaveCount(2);
  await expect(page.locator('.leaflet-measure-tooltip-difference')).toHaveText(/\(\+.*\)/);
  await page.screenshot({path:'.local/screenshots/ruler-desktop.png',fullPage:true});
  await page.keyboard.press('Escape');await expect(ruler).toHaveAttribute('aria-pressed','true');
  await expect(page.locator('.leaflet-measure-tooltip-total')).toHaveCount(1);
  await page.keyboard.press('Escape');await expect(ruler).toHaveAttribute('aria-pressed','false');
  await expect(page.locator('.leaflet-measure-tooltip')).toHaveCount(0);
  await ruler.focus();await ruler.press('Space');await expect(ruler).toHaveAttribute('aria-pressed','true');
  await page.mouse.click(x-100,y);await page.mouse.dblclick(x,y);await page.mouse.move(x+100,y);
  await expect(page.locator('.leaflet-measure-tooltip-total')).toHaveCount(1);
  await page.keyboard.press('Escape');await expect(ruler).toHaveAttribute('aria-pressed','false');
  await page.setViewportSize({width:375,height:812});await ruler.scrollIntoViewIfNeeded();
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  await page.screenshot({path:'.local/screenshots/ruler-mobile.png',fullPage:true});
  await ruler.click();revoked=true;
  await monitoringAction(page, 'Оновити');
  await expect(ruler).toHaveCount(0);await expect(page.locator('.leaflet-measure-tooltip')).toHaveCount(0);
  await expect(map).not.toHaveCSS('cursor','crosshair');
});

test('legacy map URL cannot expose ruler when map access is denied',async({page})=>{
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{map:{},vehicles:{},users:{}}}}));
  await page.route('**/api/monitoring/vehicles/*/address',r=>r.fulfill({json:{latitude:null,longitude:null,address:null}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({status:403,json:{}}));
  await page.route('**/api/monitoring',r=>r.fulfill({status:403,json:{}}));
  await page.goto('/map/monitoring');
  await expect(page.getByRole('alert')).toContainText('Недостатньо прав');
  await expect(page.getByRole('button',{name:'Рулетка',exact:true})).toHaveCount(0);
});
