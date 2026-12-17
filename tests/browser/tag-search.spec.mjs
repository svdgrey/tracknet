import {test,expect} from '@playwright/test';
import {setTransportTags} from './tag-search-helper.mjs';
async function setup(page){
 const state={denied:false,calls:[]};
 const vehicles=[{id:1,name:'Авто 1',brand:'Volvo',driverFullname:'Іван',driverPhone:'+380 (67)',searchValues:['Авто 1','Volvo','Іван','+380 (67)']},{id:2,name:'Авто 2',brand:'Volvo',driverFullname:'Олена',searchValues:['Авто 2','Volvo','Олена']},{id:3,name:'Авто 3',brand:'MAN',searchValues:['Авто 3','MAN']}];
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,firstname:'Admin',rights:{routes:{view:true},geozones:{view:true},reports:{view:true,edit:true},vehicles:{view:true},map:{view:true}}}}));
 await page.route('**/api/report-jobs/options',r=>r.fulfill({json:{vehicles,groups:[],memberships:[],geozones:[{id:7,name:'Центр'}]}}));
 await page.route('**/api/report-jobs?*',r=>r.fulfill({json:[]}));
 await page.route('**/api/vehicles',r=>r.fulfill({json:vehicles}));await page.route('**/api/vehicle-groups',r=>r.fulfill({json:[]}));
 await page.route('**/api/monitoring',r=>r.fulfill({json:{vehicles,groups:[],memberships:[],geozones:[]}}));await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/catalog/search?*',r=>{state.calls.push(new URL(r.request().url()).searchParams.get('q'));return r.fulfill(state.denied?{status:403,json:{}}:{json:[{value:'Volvo',display:'Марка авто: Volvo'},{value:'<b>test</b>',display:'Марка авто: <b>test</b>'}]});});
 await page.goto('/vehicles');return state;
}
test('legacy tags commit on Enter or suggestion, combine with AND, survive routes and filter report selections',async({page})=>{
 const state=await setup(page),input=page.getByRole('combobox',{name:'Пошук транспорту'});
 await input.fill('Vol');await expect(page.locator('.vehicles-table tbody tr')).toHaveCount(3);
 await expect(page.getByRole('option',{name:'Марка авто: Volvo',exact:true})).toBeVisible();expect(state.calls).toEqual(['Vol']);
 await input.press('ArrowDown');await input.press('Enter');await expect(page.locator('app-tag-search [data-pc-section=chipitem] p-chip')).toContainText('Марка авто: Volvo');await expect(page.locator('.vehicles-table tbody tr')).toHaveCount(2);
 await input.fill('Іван');await input.press('Enter');await expect(page.locator('.vehicles-table tbody tr')).toHaveCount(1);
 await input.fill('volvo');await input.press('Enter');await expect(page.locator('app-tag-search [data-pc-section=chipitem] p-chip')).toHaveCount(2);
 await page.getByRole('link',{name:'Звіти',exact:true}).click();await page.getByRole('button',{name:'Створити звіт',exact:true}).click();await page.getByRole('button',{name:'2 Транспорт',exact:true}).click();
 const picker=page.getByRole('dialog').locator('.tree').first();const expandDirect=()=>picker.getByRole('treeitem',{name:'Без групи',exact:true}).locator(':scope > [data-pc-section=nodecontent] > button').click();await expandDirect();await expect(picker.getByRole('checkbox')).toHaveCount(3);await expect(picker).toContainText('Авто 1');
 await page.getByRole('button',{name:'Закрити',exact:true}).click();await page.locator('app-tag-search [data-pc-section=chipitem]').filter({hasText:'Іван'}).locator('span[data-pc-section=chipicon]').click();await page.getByRole('button',{name:'Створити звіт',exact:true}).click();await expandDirect();await expect(picker.getByRole('checkbox')).toHaveCount(4);
 await page.getByRole('button',{name:'Закрити',exact:true}).click();await page.locator('app-tag-search [data-pc-section=chipitem]').filter({hasText:'Марка авто: Volvo'}).locator('span[data-pc-section=chipicon]').click();await page.getByRole('button',{name:'Створити звіт',exact:true}).click();await expandDirect();await expect(picker.getByRole('checkbox')).toHaveCount(5);
 await page.getByRole('button',{name:'Закрити',exact:true}).click();await setTransportTags(page,['+380 (67)']);await page.getByRole('button',{name:'Створити звіт',exact:true}).click();await expandDirect();await expect(picker.getByRole('checkbox')).toHaveCount(3);
 await page.setViewportSize({width:375,height:812});expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
 await page.screenshot({path:'.local/screenshots/tag-search-mobile.png'});
});
test('safe text, dismissal, stale requests and revoked autocomplete cannot leak old suggestions',async({page})=>{
 const state=await setup(page),input=page.getByRole('combobox',{name:'Пошук транспорту'});
 await input.fill('test');await expect(page.getByRole('option',{name:'Марка авто: <b>test</b>',exact:true})).toBeVisible();await expect(page.locator('app-tag-search b')).toHaveCount(0);
 await page.getByRole('option',{name:'Марка авто: <b>test</b>',exact:true}).click();await expect(page.locator('app-tag-search [data-pc-section=chipitem] p-chip')).toContainText('<b>test</b>');await expect(page.locator('app-tag-search b')).toHaveCount(0);
 await setTransportTags(page,[]);
 let release;const gate=new Promise(r=>release=r);let started=false;
 await page.route('**/api/catalog/search?q=old',async r=>{started=true;await gate;await r.fulfill({json:[{value:'secret',display:'STALE'}]}).catch(()=>{});});
 await input.fill('old');await expect.poll(()=>started).toBe(true);await input.fill('new');await expect(page.getByRole('option',{name:'Марка авто: Volvo'})).toBeVisible();release();await expect(page.getByText('STALE',{exact:true})).toHaveCount(0);
 await input.press('Escape');await expect(page.locator('p-autocomplete [data-pc-section=overlay]')).toHaveCount(0);
 state.denied=true;await input.fill('denied');await expect(page.locator('.search-error')).toContainText('Пошук більше недоступний');await expect(page.locator('p-autocomplete [data-pc-section=overlay]').getByRole('option')).toHaveCount(0);
 await setTransportTags(page,['[']);await expect(page.getByText('За вашим запитом нічого не знайдено.')).toBeVisible();
});

test('standard Optimus UI chips stay inside the centered input on desktop and mobile',async({page})=>{
 await setup(page);await page.setViewportSize({width:1280,height:900});
 await setTransportTags(page,['Volvo','Іван','+380','67','Тег пʼять']);
 await expect(page.locator('.tag-overlay')).toHaveCount(0);
 await expect(page.locator('app-tag-search [data-pc-section=chipitem]')).toHaveCount(5);
 await page.screenshot({path:'.local/screenshots/prime-tags-inline.png'});
 const input=page.getByRole('combobox',{name:'Пошук транспорту'});
 await input.press('Backspace');await expect(page.locator('app-tag-search [data-pc-section=chipitem]')).toHaveCount(4);
 await page.setViewportSize({width:375,height:812});expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
 await page.screenshot({path:'.local/screenshots/prime-tags-inline-mobile.png'});
});

test('vehicle tags filter report vehicle trees independently of geozones',async({page})=>{
 await setup(page);
 await setTransportTags(page,['Volvo']);
 for(const form of ['geozones','geozone-stops','module-state','trips']){
  await page.goto('/reports/'+form);
  const tree=page.locator('app-report-tree').last();
  await tree.getByRole('treeitem',{name:'Без групи',exact:true}).locator(':scope > [data-pc-section=nodecontent] > button').click();
  await expect(tree).toContainText('Авто 1');
  await expect(tree).not.toContainText('Авто 3');
  if(form.startsWith('geozone'))await expect(page.locator('app-report-tree').first()).toContainText('Центр');
 }
});

test('local geozone and route searches keep the top vehicle filter intact',async({page})=>{
 await setup(page);
 await setTransportTags(page,['Volvo']);
 for(const [path,label] of [['geozones','Пошук геозон'],['saved-routes','Пошук маршрутів']]){
  await page.route('**/api/'+path,r=>r.fulfill({json:[{id:1,name:'Центр'},{id:2,name:'Південь'}]}));
  await page.getByRole('link',{name:path==='geozones'?'Геозони':'Маршрути',exact:true}).click();
  const search=page.locator('aside').getByRole('searchbox',{name:label});
  await expect(search).toHaveValue('');
  await expect(page.getByRole('tree')).toContainText('Південь');
  await search.fill('Центр');
  await expect(page.getByRole('tree')).not.toContainText('Південь');
  await expect(page.locator('app-tag-search')).toContainText('Volvo');
 }
});
test('filtering clears hidden vehicles from a report selection',async({page})=>{
 await setup(page);
 await page.goto('/reports/geozones');
 const picker=page.locator('.vehicle-options');
 await picker.getByRole('treeitem',{name:'Без групи',exact:true}).locator(':scope > [data-pc-section=nodecontent] > button').click();
 await picker.getByText('Авто 3',{exact:true}).click();
 await expect(page.locator('summary')).toContainText('(1)');
 await setTransportTags(page,['Volvo']);
 await expect(page.locator('summary')).toContainText('(0)');
 await picker.getByText('Підприємство',{exact:true}).click();
 await expect(page.locator('summary')).toContainText('(2)');
});
