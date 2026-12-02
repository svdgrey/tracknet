import {setTransportTags} from './tag-search-helper.mjs';
import {test,expect} from '@playwright/test';
async function setup(page){
 const rows=[{id:1,name:'Авто А',vincode:'VIN-AbC-123',driverFullname:'Іван Петренко',driverPhone:'+380 (67) 123-45-67'},{id:2,name:'Авто Б',vincode:null,driverFullname:'Олена Коваль',driverPhone:null}];
 const state={rows,denied:false};
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{vehicles:{view:true},users:{},map:{}}}}));
 await page.route('**/api/vehicle-groups',r=>r.fulfill({json:[{id:10,name:'Група Б'}]}));
 await page.route('**/api/vehicles',r=>r.fulfill(state.denied?{status:403,json:{}}:{json:state.rows}));
 await page.route('**/api/vehicles?groupId=10',r=>r.fulfill({json:state.rows.filter(v=>v.id===2)}));
 await page.goto('/vehicles');await expect(page.getByRole('cell',{name:'Авто А',exact:true})).toBeVisible();return state;
}
test('search matches VIN, driver and phone without adding columns or interpreting phone punctuation',async({page})=>{
 await setup(page);
 await expect(page.getByRole('columnheader')).toHaveCount(8);
 for(const term of ['vin-abc','пЕТРЕНКО','+380','(67)','123-45','Іван 123-45','Авто петренко']){
  await setTransportTags(page, (term).split(/\s+/));await expect(page.getByRole('cell',{name:'Авто А',exact:true})).toBeVisible();await expect(page.getByRole('cell',{name:'Авто Б',exact:true})).toHaveCount(0);
 }
 await setTransportTags(page, ('Коваль').split(/\s+/));await expect(page.getByRole('cell',{name:'Авто Б',exact:true})).toBeVisible();await setTransportTags(page, ('Петренко Коваль').split(/\s+/));await expect(page.getByText('За вашим запитом нічого не знайдено.')).toBeVisible();
 await setTransportTags(page, ('[').split(/\s+/));await expect(page.getByText('За вашим запитом нічого не знайдено.')).toBeVisible();await setTransportTags(page, []);await expect(page.getByRole('cell',{name:/Авто [АБ]/})).toHaveCount(2);await expect(page.getByRole('button',{name:'Редагувати',exact:true})).toHaveCount(0);
});
test('group scope and refreshed visibility limit searches and clear selections',async({page})=>{
 const state=await setup(page);await setTransportTags(page, ('VIN-AbC').split(/\s+/));await page.getByRole('cell',{name:'Авто А',exact:true}).click();
 await page.getByLabel('Група транспорту',{exact:true}).click();await page.getByRole('option',{name:'Група Б',exact:true}).click();await expect(page.getByRole('cell',{name:'Авто А',exact:true})).toHaveCount(0);
 await page.getByLabel('Група транспорту',{exact:true}).click();await page.getByRole('option',{name:'Усі доступні',exact:true}).click();await setTransportTags(page, ('VIN-AbC').split(/\s+/));await expect(page.getByRole('cell',{name:'Авто А',exact:true})).toBeVisible();state.rows=state.rows.filter(v=>v.id!==1);
 await page.getByRole('button',{name:'Оновити',exact:true}).click();await expect(page.getByRole('cell',{name:'Авто А',exact:true})).toHaveCount(0);await expect(page.locator('tr[aria-selected=true]')).toHaveCount(0);
 state.denied=true;await page.getByRole('button',{name:'Оновити',exact:true}).click();await expect(page.getByRole('alert')).toBeVisible();await expect(page.getByRole('table')).toHaveCount(0);
});
