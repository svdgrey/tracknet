import {test,expect} from '@playwright/test';
async function setup(page,manage=true,count=60){
  const state={denied:false};
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{vehicles:{view:true,edit:manage,delete:manage},map:{},users:{}}}}));
  await page.route('**/api/catalogs',r=>r.fulfill(state.denied?{status:403,json:{}}:{json:{canManage:manage,items:[{id:1,name:'brand',locale:'uk',localizedName:'Марка авто'}]}}));
  await page.route('**/api/catalogs/1',r=>r.fulfill({json:Array.from({length:count},(_,i)=>({id:i+1,value:`Марка ${i+1}`,version:'v'}))}));
  await page.goto('/catalog/brand');await expect(page.locator('.row-choice')).toHaveCount(count);return state;
}
test('legacy one-third column and 400px body scroll keep header and actions in place',async({page})=>{
  await page.setViewportSize({width:1280,height:900});const state=await setup(page);
  const column=await page.locator('.catalog-column').boundingBox(),grid=await page.locator('.catalog-grid').boundingBox();expect(column.width/grid.width).toBeCloseTo(1/3,4);
  const body=page.locator('.catalog-list .p-datatable-table-container');expect((await body.boundingBox()).height-(await page.locator('thead').boundingBox()).height).toBeCloseTo(400,0);
  const header=await page.getByRole('columnheader').boundingBox(),actions=await page.locator('.catalog-actions').boundingBox();
  await body.focus();await body.press('End');await expect.poll(()=>body.evaluate(e=>e.scrollTop)).toBeGreaterThan(0);
  await expect(page.getByRole('columnheader')).toBeVisible();expect((await page.getByRole('columnheader').boundingBox()).y).toBe(header.y);expect((await page.locator('.catalog-actions').boundingBox()).y).toBe(actions.y);
  await page.getByRole('button',{name:'Марка 60',exact:true}).click();await expect(page.getByRole('button',{name:'Змінити',exact:true})).toBeEnabled();await page.getByRole('button',{name:'Змінити',exact:true}).click();await expect(page.getByLabel('Значення',{exact:true})).toHaveValue('Марка 60');await page.getByRole('button',{name:'Скасувати',exact:true}).click();
  await page.screenshot({path:'.local/screenshots/catalog-scroll-desktop.png'});
  state.denied=true;await page.getByRole('button',{name:'Оновити',exact:true}).click();await expect(page.locator('.row-choice')).toHaveCount(0);await expect(page.locator('.catalog-actions')).toHaveCount(0);
});
test('mobile table spans its row, scrolls without horizontal overflow, and hides forbidden actions',async({page})=>{
  await page.setViewportSize({width:375,height:812});await setup(page,false);
  const column=await page.locator('.catalog-column').boundingBox(),grid=await page.locator('.catalog-grid').boundingBox();expect(column.width).toBe(grid.width);
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);await expect(page.locator('.catalog-actions')).toHaveCount(0);
  await page.locator('.catalog-list .p-datatable-table-container').hover();await page.mouse.wheel(0,500);await expect.poll(()=>page.locator('.catalog-list .p-datatable-table-container').evaluate(e=>e.scrollTop)).toBeGreaterThan(0);
  await page.screenshot({path:'.local/screenshots/catalog-scroll-mobile.png'});
});
test('short lists shrink below the legacy maximum height',async({page})=>{
  await setup(page,false,2);expect((await page.locator('.catalog-list .p-datatable-table-container').boundingBox()).height).toBeLessThan(400);
  expect(await page.locator('.catalog-list .p-datatable-table-container').evaluate(e=>e.scrollHeight===e.clientHeight)).toBe(true);
});
