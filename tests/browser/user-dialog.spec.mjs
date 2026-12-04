import {test,expect} from '@playwright/test';
async function setup(page,edit=true){
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,groupId:1,rights:{users:{view:true,edit,delete:true}}}}));
 await page.route('**/api/management/users',r=>r.fulfill({json:[{id:2,username:'operator',firstname:'Іван',lastname:'Тест',email:'',enabled:true,groupId:2}]}));
 await page.route('**/api/management/options',r=>r.fulfill({json:{groups:[{id:2,name:'Оператори',system:false,rights:{map:{view:true},vehicles:{},users:{}}}],vehicleGroups:[{id:7,name:'Автоколона'}]}}));
 await page.route('**/api/management/users/2/visibility',r=>r.fulfill({json:[7]}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
}
test('user dialog retains sections and saves existing access with edited profile',async({page})=>{
 await setup(page);let saved;
 await page.route('**/api/management/users/2',async r=>{saved=r.request().postDataJSON();await r.fulfill({json:{}});});
 await page.goto('/user/2');const dialog=page.getByRole('dialog');await expect(dialog).toBeVisible();
 await expect(page.locator('#username')).toHaveValue('operator');
 await dialog.getByRole('button',{name:'Особисті дані'}).click();await page.locator('#firstname').fill('Петро');
 await dialog.getByRole('button',{name:'Доступ',exact:false}).click();await expect(dialog.getByText('Автоколона',{exact:true})).toBeVisible();
 await dialog.getByRole('button',{name:'Обліковий запис'}).click();await expect(page.locator('#password')).toHaveValue('');
 await page.setViewportSize({width:375,height:812});expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
 await page.setViewportSize({width:1280,height:720});await page.screenshot({path:'.local/screenshots/user-dialog.png'});
 await dialog.getByRole('button',{name:'Зберегти',exact:true}).click();await expect(page).toHaveURL(/\/users/);
 expect(saved.firstname).toBe('Петро');expect(saved.vehicleGroupIds).toEqual([7]);expect(saved.password).toBeNull();expect(saved.groupId).toBe(2);
});
test('read-only user dialog blocks changes and closes with Escape',async({page})=>{
 await setup(page,false);await page.goto('/user/2');await expect(page.locator('#username')).toBeDisabled();await expect(page.getByRole('button',{name:'Зберегти',exact:true})).toBeDisabled();await page.keyboard.press('Escape');await expect(page).toHaveURL(/\/users/);
});
test('user table fills remaining height with one scrolling container',async({page})=>{
 await setup(page);await page.route('**/api/management/users',r=>r.fulfill({json:Array.from({length:100},(_,i)=>({id:i+2,username:'user'+i,firstname:'Іван',lastname:'Тест '+i,email:'',enabled:true,groupId:2}))}));
 await page.goto('/users');await expect(page.getByRole('button',{name:'Додати',exact:true})).toBeVisible();
 for(const height of [720,1000]){
 await page.setViewportSize({width:1280,height});
 await expect.poll(async()=>page.locator('.table-scroll').evaluate(e=>Math.round(e.getBoundingClientRect().height))).toBeGreaterThan(height-400);
 expect(await page.evaluate(()=>document.documentElement.scrollHeight)).toBeLessThanOrEqual(height);
 const scrolls=await page.locator('.users-list-page').evaluate(e=>[...e.querySelectorAll('*')].filter(x=>x.scrollHeight>x.clientHeight+1 && ['auto','scroll'].includes(getComputedStyle(x).overflowY)).length);expect(scrolls).toBe(1);
 }
 await page.screenshot({path:'.local/screenshots/users-table-height.png'});
});
test('short user table fits its rows instead of filling the window',async({page})=>{
 await setup(page);await page.goto('/users');await expect(page.getByRole('button',{name:'Додати',exact:true})).toBeVisible();
 const card=page.locator('.users-list-page .card');expect((await card.boundingBox()).height).toBeLessThan(350);
 expect(await page.locator('.table-scroll').evaluate(e=>e.getBoundingClientRect().height)).toBeLessThan(150);
 await page.getByRole('tab',{name:'Групи користувачів'}).click();expect((await card.boundingBox()).height).toBeLessThan(350);
});
for(const path of ['/user/0','/user/2','/usergroup/0','/usergroup/2'])test(`table remains behind editor ${path}`,async({page})=>{
 await setup(page);await page.goto(path);await expect(page.getByRole('dialog')).toBeVisible();
 await expect(page.locator('.users-list-page p-table')).toBeVisible();
 await expect(page.locator('p-table tbody tr')).toHaveCount(1);
 await expect(page.locator('p-tab.active')).toHaveText(path.includes('usergroup')?'Групи користувачів':'Користувачі');
 await page.getByRole('dialog').getByRole('button',{name:'Скасувати',exact:true}).click();await expect(page).toHaveURL(/\/users/);await expect(page.locator('p-table tbody tr')).toHaveCount(1);
});
