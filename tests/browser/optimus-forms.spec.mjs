import {test,expect} from '@playwright/test';
const rights={map:{view:false,edit:false,delete:false},vehicles:{view:false,edit:false,delete:false},users:{view:false,edit:false,delete:false}};
async function setup(page){
 const state={saved:null};
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,groupId:1,rights:{users:{view:true,edit:true,delete:true},vehicles:{view:true,edit:true},map:{view:true}}}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
 await page.route('**/api/management/options',r=>r.fulfill({json:{groups:[{id:2,name:'Оператори',system:false,vehiclePattern:'',rights},{id:3,name:'Захищена',system:true,vehiclePattern:'',rights}],vehicleGroups:[{id:10,name:'Група 10'}]}}));
 await page.route('**/api/management/users',r=>r.request().method()==='GET'?r.fulfill({json:[]}):(state.saved=r.request().postDataJSON(),r.fulfill({status:403,json:{message:'Недостатньо прав'}})));
 await page.route('**/api/management/users/0',r=>{state.saved=r.request().postDataJSON();return r.fulfill({status:403,json:{message:'Недостатньо прав'}});});
 return state;
}
test('Optimus UI user fields serialize group, visibility and enabled state and respect denial',async({page})=>{
 const state=await setup(page);await page.goto('/user/0');
 await page.getByLabel("Ім'я користувача",{exact:true}).fill('new.operator');await page.getByLabel('Пароль',{exact:true}).fill('Long-test-password-123');
 await page.locator('#group').click();await page.getByRole('option',{name:'Оператори',exact:true}).click();
 await page.locator('.p-multiselect-dropdown').click();await page.getByRole('option',{name:'Група 10',exact:true}).click();await page.keyboard.press('Escape');
 await page.getByRole('checkbox',{name:'Обліковий запис увімкнено'}).uncheck();
 await page.getByRole('button',{name:'Зберегти',exact:true}).click();await expect.poll(()=>state.saved).toMatchObject({groupId:2,enabled:false,vehicleGroupIds:[10]});await expect(page.getByRole('alert')).toBeVisible();
});
test('Optimus UI permission switches cannot modify a protected group',async({page})=>{
 await setup(page);await page.goto('/usergroup/3');await expect(page.getByRole('switch')).toHaveCount(9);
 for(const control of await page.getByRole('switch').all())await expect(control).toBeDisabled();await expect(page.getByRole('button',{name:'Зберегти',exact:true})).toBeDisabled();
 await page.goto('/usergroup/2');await page.getByRole('switch',{name:'Мапа view',exact:true}).check();await expect(page.getByRole('switch',{name:'Мапа view',exact:true})).toBeChecked();
});
