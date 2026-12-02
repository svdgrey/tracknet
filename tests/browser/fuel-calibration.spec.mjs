import { test, expect } from '@playwright/test';

test('fuel calibration edits points, refreshes litres, handles conflict and stays within mobile width', async ({ page }) => {
  await page.route('**/api/auth/me', r => r.fulfill({ json:{id:1,firstname:'Тест',rights:{map:{view:true},vehicles:{view:true,edit:true}}} }));
  await page.route('**/api/auth/csrf', r => r.fulfill({ json:{} }));
  await page.route('**/api/monitoring/vehicles/*/address',r=>r.fulfill({json:{latitude:null,longitude:null,address:null}}));
  await page.route('**/api/monitoring/config', r => r.fulfill({ json:{tileUrl:''} }));
  await page.route('**/api/monitoring', r => r.fulfill({json:{vehicles:[{id:1,name:'Паливозаправник',latitude:50,longitude:30,speed:0}],groups:[],memberships:[],geozones:[]}}));
  let card={version:'1:none',moduleId:1,curves:[]}, conflict=false;
  await page.route('**/api/vehicles/1/fuel-calibration', async r => {
    if(r.request().method()==='PUT') {
      if(conflict) return r.fulfill({status:409,json:{message:'Калібрування змінилося. Оновіть форму перед збереженням.'}});
      const input=r.request().postDataJSON(); expect(input.version).toBe(card.version);
      card={...card,version:'1:saved',curves:input.curves};
    }
    return r.fulfill({json:card});
  });
  await page.route('**/api/monitoring/vehicles/1/sensors', r => r.fulfill({json:{time:'2024-06-24T12:00:00',profile:'Teltonika',sensors:[{id:201,name:'Пальне',display:card.curves.length?'30':'Немає профілю',unit:card.curves.length?'л':'',status:card.curves.length?'ok':'unknown',raw:'01F4'}]}}));
  await page.goto('/monitoring'); await page.locator('app-transport-tree .vehicle').click(); await page.locator('.position-details>summary').click();
  await page.getByRole('button',{name:'Калібрування пального',exact:true}).click();
  const editor=page.locator('app-fuel-calibration');
  await editor.getByRole('button',{name:'Додати датчик',exact:true}).click();
  await editor.getByLabel('Сире значення',{exact:true}).nth(1).fill('1000');
  await editor.getByLabel('Літри',{exact:true}).nth(1).fill('60');
  await editor.getByRole('button',{name:'Додати точку',exact:true}).click();
  await editor.getByLabel('Сире значення',{exact:true}).nth(2).fill('2000');
  await editor.getByLabel('Літри',{exact:true}).nth(2).fill('100');
  await editor.scrollIntoViewIfNeeded();
  await page.screenshot({path:'.local/screenshots/fuel-calibration-desktop.png',fullPage:true});
  await page.setViewportSize({width:375,height:812});
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  await page.screenshot({path:'.local/screenshots/fuel-calibration-mobile.png',fullPage:true});
  await editor.getByRole('button',{name:'Зберегти калібрування',exact:true}).click();
  await expect(editor).toHaveCount(0); await expect(page.locator('app-sensors')).toContainText('30 л');
  expect(card.curves[0].points).toEqual([{raw:0,litres:0},{raw:1000,litres:60},{raw:2000,litres:100}]);
  await page.getByRole('button',{name:'Калібрування пального',exact:true}).click();
  conflict=true; await editor.getByRole('button',{name:'Зберегти калібрування',exact:true}).click();
  await expect(editor.getByRole('alert')).toContainText('Калібрування змінилося');
  await expect(editor.getByLabel('Літри',{exact:true}).nth(1)).toHaveValue('60');
  conflict=false; await editor.getByRole('button',{name:'Видалити калібрування датчика'}).click();
  await editor.getByRole('button',{name:'Зберегти калібрування',exact:true}).click();
  await expect(page.locator('app-sensors')).toContainText('Немає профілю');
});
