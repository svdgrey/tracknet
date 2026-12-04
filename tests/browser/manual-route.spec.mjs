import {test,expect} from '@playwright/test';
async function setup(page,edit=true){
 let card={id:1,name:'Ручні ділянки',version:'1',data:JSON.stringify([{latLng:{lat:50.45,lng:30.52}},{latLng:{lat:50.455,lng:30.525}},{latLng:{lat:50.46,lng:30.53}}])};let optimizations=0;
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'editor',rights:{map:{view:true,edit,delete:edit}}}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/saved-routes',r=>r.fulfill({json:[{id:1,name:card.name}]}));
 await page.route('**/api/saved-routes/1',r=>{if(r.request().method()==='PUT'){card={...card,...r.request().postDataJSON(),version:'2'};return r.fulfill({json:{id:1}});}return r.fulfill({json:card});});
 await page.route('**/api/routing/route',r=>{const points=r.request().postDataJSON().points.map(p=>[p.lng,p.lat]);return r.fulfill({json:{coordinates:points,legs:points.slice(1).map((p,i)=>[points[i],p]),distance:100,duration:10,steps:[]}});});
 await page.route('**/api/routing/optimize',r=>{optimizations++;const points=r.request().postDataJSON().points;return r.fulfill({json:{keptIndices:[0,points.length-1],removed:points.length-2}});});
 await page.goto('/saved-routes');await page.getByRole('treeitem',{name:card.name,exact:true}).click();await expect(page.locator('.road-route')).toHaveCount(2);
 return {card:()=>card,optimizations:()=>optimizations};
}
test('manual edge splits by dragging, survives reload and is excluded from optimization',async({page})=>{
 const state=await setup(page);await page.locator('.road-route').first().click({force:true});
 await expect(page.getByRole('group',{name:'Режим ділянки'})).toContainText('Ділянка 1 → 2');
 await page.getByRole('button',{name:'Вручну',exact:true}).click();await expect(page.locator('.manual-route-edge')).toHaveCount(1);
 const handle=page.locator('.route-edge-insert');await expect(handle).toHaveCount(1);await page.waitForTimeout(500);const box=await handle.boundingBox();
 await page.mouse.move(box.x+12,box.y+12);await page.mouse.down();await page.mouse.move(box.x+65,box.y+15,{steps:8});await page.mouse.up();
 await expect(page.locator('.manual-route-edge')).toHaveCount(2);await expect(page.locator('.route-point')).toHaveCount(4);
 await page.getByRole('button',{name:'Undo',exact:true}).click();await expect(page.locator('.manual-route-edge')).toHaveCount(1);
 await page.getByRole('button',{name:'Redo',exact:true}).click();await expect(page.locator('.manual-route-edge')).toHaveCount(2);
 await page.getByRole('button',{name:'Оптимізувати маршрут',exact:true}).click();await expect(page.locator('.route-point')).toHaveCount(4);expect(state.optimizations()).toBe(0);
 await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();await expect.poll(()=>JSON.parse(state.card().data).items?.filter(p=>p.manualToNext).length).toBe(2);
 await page.reload();await page.getByRole('treeitem',{name:'Ручні ділянки',exact:true}).click();await expect(page.locator('.manual-route-edge')).toHaveCount(2);
 await page.locator('.manual-route-edge').first().click({force:true});await page.getByRole('button',{name:'По дорогах',exact:true}).click();await expect(page.locator('.manual-route-edge')).toHaveCount(1);
 await page.getByRole('button',{name:'Undo',exact:true}).click();await expect(page.locator('.manual-route-edge')).toHaveCount(2);
});
test('Shift click creates a manual connection; read-only cannot change modes',async({page})=>{
 await setup(page);await page.getByRole('treeitem',{name:/Фініш 3/}).click();await page.getByRole('button',{name:'Додати точку після',exact:true}).click();
 await page.getByRole('region',{name:'Карта маршрутів'}).click({position:{x:400,y:300},modifiers:['Shift']});await expect(page.locator('.manual-route-edge')).toHaveCount(1);
});
test('read-only can inspect edges but cannot edit or insert',async({page})=>{
 await setup(page,false);await page.locator('.road-route').first().click({force:true});await expect(page.getByRole('button',{name:'Вручну',exact:true})).toBeDisabled();await expect(page.locator('.route-edge-insert')).toHaveCount(0);
});
