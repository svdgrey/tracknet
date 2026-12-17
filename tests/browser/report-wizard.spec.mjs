import {test,expect} from '@playwright/test';
test('speeding report validates the limit and retains it in the queued request',async({page})=>{
 await setup(page);
 const dialog=page.getByRole('dialog',{name:'Створити звіт'}),steps=dialog.getByRole('navigation');
 await dialog.getByRole('button',{name:'Перевищення швидкості',exact:true}).click();
 await steps.getByRole('button',{name:'2 Транспорт'}).click();
 await dialog.getByRole('treeitem',{name:'Без групи',exact:true}).locator(':scope > [data-pc-section=nodecontent] > button').click();
 await dialog.getByRole('treeitem',{name:'Авто 1',exact:true}).getByRole('checkbox').click();
 await steps.getByRole('button',{name:'3 Період'}).click();
 const limit=dialog.getByRole('spinbutton',{name:'Максимальна швидкість, км/год'});
 await expect(limit).toHaveValue('60');
 for(const invalid of ['0','301','60.5','']){
  await limit.fill(invalid);
  await steps.getByRole('button',{name:'4 Перевірка'}).click();
  await expect(dialog.getByRole('button',{name:'Запустити звіт'})).toBeDisabled();
  await steps.getByRole('button',{name:'3 Період'}).click();
 }
 await limit.fill('80');
 await page.screenshot({path:'.local/screenshots/report-speeding-period.png'});
 await steps.getByRole('button',{name:'4 Перевірка'}).click();
 await expect(dialog.locator('dl')).toContainText('80 км/год');
 let request;
 await page.route('**/api/report-jobs',r=>{
  request=r.request().postDataJSON().request;
  return r.fulfill({status:503,json:{message:'Тестове повідомлення'}});
 });
 await dialog.getByRole('button',{name:'Запустити звіт'}).click();
 await expect.poll(()=>request).toMatchObject({kind:'speeding',maxSpeed:80,vehicles:[1]});
 await expect(dialog.getByRole('alert')).toBeVisible();
 await steps.getByRole('button',{name:'1 Тип звіту'}).click();
 await dialog.getByRole('button',{name:'По зупинкам',exact:true}).click();
 await steps.getByRole('button',{name:'3 Період'}).click();
 await expect(limit).toHaveCount(0);
 await steps.getByRole('button',{name:'4 Перевірка'}).click();
 await expect(dialog.locator('dl')).not.toContainText('Максимальна швидкість');
 await dialog.getByRole('button',{name:'Запустити звіт'}).click();
 await expect.poll(()=>request?.kind).toBe('stops');
 expect(request).not.toHaveProperty('maxSpeed');
});
async function setup(page,allowed=true){
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'admin',rights:{geozones:{view:allowed},modules:{view:allowed},reports:{view:allowed,edit:allowed},map:{view:allowed}}}}));
 await page.route('**/api/report-jobs/options',r=>r.fulfill({json:{vehicles:[{id:1,name:'Авто 1'},{id:2,name:'Авто 2'}],groups:[],memberships:[]}}));
 await page.route('**/api/report-jobs?*',r=>r.fulfill({json:[]}));await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));await page.goto('/reports/new');
}
test('report overlay keeps choices across steps, validates period and sends existing Excel request',async({page})=>{
 await setup(page);const dialog=page.getByRole('dialog',{name:'Створити звіт'}),steps=dialog.getByRole('navigation',{name:'Кроки створення звіту'});
 await expect(dialog).toBeVisible();await steps.getByRole('button',{name:'4 Перевірка'}).click();
 await expect(dialog.getByRole('button',{name:'Запустити звіт'})).toBeDisabled();
 await steps.getByRole('button',{name:'2 Транспорт'}).click();
 await dialog.getByRole('treeitem',{name:'Без групи',exact:true}).locator(':scope > [data-pc-section=nodecontent] > button').click();
 await dialog.getByRole('treeitem',{name:'Авто 1',exact:true}).getByRole('checkbox').click();
 await steps.getByRole('button',{name:'3 Період'}).click();
 await dialog.getByRole('button',{name:'Період',exact:true}).click();
 const from=dialog.getByRole('combobox',{name:'Початок',exact:true}),to=dialog.getByRole('combobox',{name:'Кінець',exact:true});
 await from.press('End');await from.fill('01.11.2026');await from.press('Tab');
 await to.press('End');await to.fill('30.12.2026');await to.press('Tab');
 await steps.getByRole('button',{name:'4 Перевірка'}).click();await expect(dialog).toContainText('Період має бути не більше 31 дня.');
 await steps.getByRole('button',{name:'3 Період'}).click();await to.press('End');await to.fill('02.11.2026');await to.press('Tab');
 await steps.getByRole('button',{name:'4 Перевірка'}).click();await expect(dialog).toContainText('Авто 1');await expect(dialog.locator('dl')).toContainText('2026-11-01 00:00 — 2026-11-02 23:59');
 await page.screenshot({path:'.local/screenshots/report-wizard-review.png'});
 let params;await page.route('**/api/report-jobs',r=>{params=r.request().postDataJSON().request;return r.fulfill({status:403,json:{message:'Недостатньо прав для звіту.'}});});
 await dialog.getByRole('button',{name:'Запустити звіт'}).click();await expect.poll(()=>params).toMatchObject({kind:'combined',from:'2026-11-01',to:'2026-11-02',vehicles:[1]});
 await expect(dialog.getByRole('alert')).toContainText('Недостатньо прав');await expect(dialog.getByRole('button',{name:'Запустити звіт'})).toBeDisabled();
});
test('report overlay fits mobile and denies creation without report rights',async({page})=>{
 await page.setViewportSize({width:375,height:812});await setup(page);
 const dialog=page.getByRole('dialog',{name:'Створити звіт'});await expect(dialog).toBeVisible();
 await dialog.evaluate(el=>Promise.all(el.getAnimations({subtree:true}).map(a=>a.finished.catch(()=>{}))));
 const box=await dialog.boundingBox();expect(box.x).toBeGreaterThanOrEqual(0);expect(box.x+box.width).toBeLessThanOrEqual(375);
 await page.screenshot({path:'.local/screenshots/report-wizard-mobile.png'});
 await dialog.getByRole('button',{name:'Закрити',exact:true}).click();await expect(dialog).toHaveCount(0);
 await setup(page,false);await expect(page.getByRole('dialog')).toHaveCount(0);await expect(page.getByRole('button',{name:'Створити звіт'})).toHaveCount(0);
});

 test('review shows full day bounds and exact tracker snapshot time',async({page})=>{
 await setup(page);const dialog=page.getByRole('dialog',{name:'Створити звіт'}),steps=dialog.getByRole('navigation');
 await steps.getByRole('button',{name:'3 Період'}).click();
 const date=dialog.getByRole('combobox',{name:'Дата',exact:true});await date.press('End');await date.fill('20.11.2026');await date.press('Tab');
 await steps.getByRole('button',{name:'4 Перевірка'}).click();await expect(dialog.locator('dl')).toContainText('2026-11-20 00:00 — 2026-11-20 23:59');
 await steps.getByRole('button',{name:'1 Тип звіту'}).click();await dialog.getByRole('button',{name:'За станом трекерів',exact:true}).click();
 await steps.getByRole('button',{name:'3 Період'}).click();await dialog.getByLabel('Час',{exact:true}).fill('15:45');
 await steps.getByRole('button',{name:'4 Перевірка'}).click();await expect(dialog.locator('dl')).toContainText('Станом на');await expect(dialog.locator('dl')).toContainText('2026-11-20 15:45');await expect(dialog.locator('dl')).not.toContainText('23:59');
 });

test('wizard uses monitoring labels, group order and direct grants',async({page})=>{
 await setup(page);
 await page.route('**/api/report-jobs/options',r=>r.fulfill({json:{
  vehicles:[{id:2,name:'B'},{id:1,name:'A',displayName:'Z 123'},{id:3,name:'C'},{id:2,name:'B'}],
  groups:[{id:2,name:'Beta'},{id:3,name:'Empty'},{id:1,name:'Alpha'}],
  memberships:[{vehicleId:2,groupId:1},{vehicleId:1,groupId:1},{vehicleId:1,groupId:1},{vehicleId:1,groupId:2},{vehicleId:3,groupId:99}],
  geozones:[]
 }}));
 await page.reload();
 const dialog=page.getByRole('dialog',{name:'Створити звіт'});
 await dialog.getByRole('button',{name:'2 Транспорт'}).click();
 const labels=dialog.locator('[role=treeitem]');
 await expect(labels).toHaveCount(4);
 for(const group of ['Alpha','Beta','Без групи'])
  await dialog.getByRole('treeitem',{name:group,exact:true}).locator(':scope > [data-pc-section=nodecontent] > button').click();
 await expect.poll(()=>labels.evaluateAll(nodes=>nodes.map(n=>n.getAttribute('aria-label'))))
  .toEqual(['Підприємство','Alpha','Z 123','B','Beta','Z 123','Без групи','C']);
});
