import {test,expect} from '@playwright/test';
test('zone list opens on right, resizes, remembers width and controls visible zones',async({page})=>{
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{map:{view:true}}}}));
 await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 const shapes=JSON.stringify({type:'FeatureCollection',features:[{type:'Feature',properties:{},geometry:{type:'Polygon',coordinates:[[[30.5,50.4],[30.6,50.4],[30.6,50.5],[30.5,50.4]]]}}]});
 await page.route('**/api/monitoring',r=>r.fulfill({json:{vehicles:[],groups:[],memberships:[],geozones:[{id:1,name:'Тестова',shapes}]}}));
 await page.goto('/monitoring');const open=page.getByRole('button',{name:'Геозони',exact:true});await open.click();
 const panel=page.getByRole('region',{name:'Список геозон'}),handle=page.getByRole('separator',{name:'Ширина списку геозон'});await expect(panel).toBeVisible();
 const before=await panel.boundingBox();expect(before.x+before.width).toBeCloseTo(1280,0);
 const bar=await handle.boundingBox();await page.mouse.move(bar.x+3,bar.y+150);await page.mouse.down();await page.mouse.move(bar.x-80,bar.y+150,{steps:8});await page.mouse.up();await expect.poll(async()=>(await panel.boundingBox()).width).toBeGreaterThan(before.width+70);
 const width=await handle.getAttribute('aria-valuenow');await panel.getByRole('checkbox',{name:'Геозона: Тестова'}).uncheck();await expect(page.locator('.monitoring-geozone')).toHaveCount(0);
 await panel.getByRole('checkbox',{name:'Геозона: Тестова'}).check();await expect(page.locator('.monitoring-geozone')).toHaveCount(1);
 await page.getByRole('button',{name:'Закрити список геозон'}).click();await expect(panel).toHaveCount(0);await open.click();await expect(handle).toHaveAttribute('aria-valuenow',width);
 await page.reload();await open.click();await expect(handle).toHaveAttribute('aria-valuenow',width);
 await page.setViewportSize({width:375,height:812});expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);await page.getByRole('button',{name:'Закрити список геозон'}).click();await expect(panel).toHaveCount(0);
});
