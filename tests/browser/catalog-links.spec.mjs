import {test,expect} from '@playwright/test';
const names=['brand','autotype','motorcade','department','area'];
const labels=['Марка авто','Тип авто','Автоколона','Зміни','Район експлуатації'];
async function setup(page){
  const state={denied:false,calls:[]};
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{vehicles:{view:true},users:{},map:{}}}}));
  await page.route('**/api/catalogs',r=>r.fulfill(state.denied?{status:403,json:{}}:{json:{canManage:false,items:names.map((name,i)=>({id:i+1,name,locale:'uk',localizedName:labels[i]}))}}));
  await page.route(/\/api\/catalogs\/\d+$/,r=>{const id=Number(r.request().url().split('/').at(-1));state.calls.push(id);return r.fulfill({json:[{id:id*10,value:'Значення '+labels[id-1],version:'v'}]});});
  return state;
}
test('all active legacy catalog links select the matching list, preserving read-only controls',async({page})=>{
  const state=await setup(page);
  for(let i=0;i<names.length;i++){
    await page.goto('/catalog/'+names[i]);await expect(page.getByRole('columnheader')).toHaveText(labels[i]);await expect(page.getByRole('navigation',{name:'Розділи довідників'}).getByRole('link',{name:labels[i],exact:true})).toHaveAttribute('aria-current','page');await expect(page.getByRole('combobox',{name:'Довідник',exact:true})).toHaveCount(0);
    await expect(page.getByRole('button',{name:'Значення '+labels[i],exact:true})).toBeVisible();
    await expect(page.getByRole('button',{name:'Додати',exact:true})).toHaveCount(0);expect(state.calls.at(-1)).toBe(i+1);
  }
  await page.screenshot({path:'.local/screenshots/catalog-legacy.png'});
});
test('catalog navigation updates the URL, Back restores the previous catalog',async({page})=>{
  await setup(page);await page.goto('/catalog/brand');await expect(page.getByRole('columnheader')).toHaveText(labels[0]);
  await page.getByRole('link',{name:'Зміни',exact:true}).click();
  await expect(page).toHaveURL(/\/catalog\/department\?catalog=4$/);await expect(page.getByRole('columnheader')).toHaveText(labels[3]);
  await page.getByRole('link',{name:'Район експлуатації',exact:true}).click();await expect(page).toHaveURL(/\/catalog\/area\?catalog=5$/);await expect(page.getByRole('columnheader')).toHaveText(labels[4]);
  await page.goBack();await expect(page.getByRole('columnheader')).toHaveText(labels[3]);
});
test('unknown catalog never falls back to another list; denied navigation clears data',async({page})=>{
  const state=await setup(page);await page.goto('/catalog/not-a-catalog');await expect(page.getByRole('alert')).toHaveText('Довідник не знайдено.');expect(state.calls).toEqual([]);
  await page.goto('/catalog/brand');await expect(page.getByRole('button',{name:'Значення Марка авто',exact:true})).toBeVisible();state.denied=true;
  await expect(page.getByRole('button',{name:'Оновити',exact:true})).toHaveCount(0);await page.getByRole('link',{name:'Зміни',exact:true}).click();await expect(page.getByRole('alert')).toContainText('Недостатньо прав');await expect(page.locator('.row-choice')).toHaveCount(0);
});
test('a late catalog response cannot replace the list selected by a new route',async({page})=>{
  await setup(page);let release,started;const gate=new Promise(r=>release=r),sent=new Promise(r=>started=r);
  await page.route('**/api/catalogs/1',async r=>{started();await gate;await r.fulfill({json:[{id:10,value:'STALE',version:'v'}]}).catch(()=>{});});
  await page.goto('/catalog/brand');await sent;await page.getByRole('link',{name:'Зміни',exact:true}).click();
  await expect(page.getByRole('button',{name:'Значення Зміни',exact:true})).toBeVisible();release();await expect(page.getByText('STALE',{exact:true})).toHaveCount(0);
});
