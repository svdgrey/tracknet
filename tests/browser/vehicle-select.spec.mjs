import {test,expect} from '@playwright/test';
async function setup(page,assign=true){
 const state={denied:false,saved:null};
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{vehicles:{view:true,edit:true},users:{},map:{}}}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
 await page.route('**/api/vehicles/1/photo',r=>r.fulfill({status:204}));
 await page.route('**/api/vehicles/1/edit',r=>r.fulfill(state.denied?{status:403,json:{}}:{json:{version:'v',canManageAssignments:assign,data:{name:'Авто',moduleId:7,imageId:1,brandId:99,typeId:null,motorcadeId:null,deptId:null,areaId:null,groupIds:[],driverWorkTime:'',notes:''},groups:[],modules:[{id:7,name:'Teltonika 123'},{id:8,name:'Vitex 456'}],catalogs:[{id:10,name:'Volvo',kind:'brand'},{id:11,name:'MAN',kind:'brand'}]}}));
 await page.route('**/api/vehicles/1',r=>{state.saved=r.request().postDataJSON();return r.fulfill({status:403,json:{message:'Недостатньо прав'}});});
 await page.goto('/vehicle/1');await expect(page.locator('#name')).toHaveValue('Авто');return state;
}
test('legacy searchable dropdowns filter without changing the value and show icon previews',async({page})=>{
 const state=await setup(page);await page.locator('#moduleId').click();await page.getByRole('searchbox',{name:'Пошук: Серійний номер модуля'}).fill('vit');await expect(page.locator('.p-select-overlay').getByRole('option')).toHaveCount(1);await page.getByRole('option',{name:'Vitex 456'}).click();await expect(page.locator('#moduleId')).toHaveText(/Vitex 456/);
 await expect(page.locator('#brandId')).toHaveText(/Поточне значення/);await page.locator('#brandId').click();await page.getByRole('searchbox',{name:'Пошук: Марка авто'}).fill('vol');await page.getByRole('option',{name:'Volvo',exact:true}).click();
 await page.locator('#imageId').click();await expect(page.locator('.p-select-overlay').getByRole('option').locator('img')).toHaveCount(8);await page.getByRole('searchbox',{name:'Пошук: Вигляд на мапі'}).fill('фургон');await page.getByRole('searchbox',{name:'Пошук: Вигляд на мапі'}).press('ArrowDown');await page.getByRole('searchbox',{name:'Пошук: Вигляд на мапі'}).press('Enter');
 await page.getByRole('button',{name:'Зберегти',exact:true}).click();await expect(page.getByRole('alert')).toContainText('Недостатньо прав');expect(state.saved.data).toMatchObject({moduleId:8,brandId:10,imageId:3});
 state.denied=true;await page.getByRole('button',{name:'Оновити форму'}).click();await expect(page.locator('#moduleId')).toHaveCount(0);await expect(page.locator('.p-select-overlay').getByRole('listbox')).toHaveCount(0);
});
test('restricted assignments stay disabled and unknown catalog values survive filtering and Escape',async({page})=>{
 const state=await setup(page,false);await expect(page.locator('#moduleId')).toBeDisabled();await page.locator('#brandId').click();await page.getByRole('searchbox',{name:'Пошук: Марка авто'}).fill('absent');await expect(page.locator('.p-select-overlay')).toContainText('Нічого не знайдено.');await page.getByRole('searchbox',{name:'Пошук: Марка авто'}).press('Escape');await expect(page.locator('.p-select-overlay').getByRole('listbox')).toHaveCount(0);await expect(page.locator('#brandId')).toHaveText(/Поточне значення/);
 await page.setViewportSize({width:375,height:812});await page.locator('#brandId').click();expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);await page.screenshot({path:'.local/screenshots/vehicle-select-mobile.png'});await page.getByRole('option',{name:'[Не вибраний]',exact:true}).click();
 await page.getByRole('button',{name:'Зберегти',exact:true}).click();await expect(page.getByRole('alert')).toBeVisible();expect(state.saved.data).toMatchObject({moduleId:7,brandId:null});
});

test('legacy notes grow with content and shrink back without changing the text',async({page})=>{
 await setup(page);const notes=page.getByLabel('Нотатки',{exact:true}),before=(await notes.boundingBox()).height;
 const text=Array.from({length:25},(_,i)=>'Нотатка '+i).join('\n');await notes.fill(text);expect((await notes.boundingBox()).height).toBeGreaterThan(before);await expect.poll(()=>notes.evaluate(e=>e.scrollHeight<=e.clientHeight+1)).toBe(true);
 await notes.fill('Коротка нотатка');expect((await notes.boundingBox()).height).toBe(before);await expect(notes).toHaveValue('Коротка нотатка');
 await page.locator('#imageId').click();await page.screenshot({path:'.local/screenshots/vehicle-select-desktop.png'});
});
