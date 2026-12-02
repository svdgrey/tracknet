import { test, expect } from '@playwright/test';

test('fuel graph supports day, period, gaps, exact values and revocation', async ({page}) => {
  await page.route('**/api/auth/me', r=>r.fulfill({json:{id:1,firstname:'Тест',rights:{map:{view:true},vehicles:{},users:{}}}}));
  await page.route('**/api/monitoring/vehicles/*/address',r=>r.fulfill({json:{latitude:null,longitude:null,address:null}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
  await page.route('**/api/monitoring',r=>r.fulfill({json:{vehicles:[{id:1,name:'Автомобіль',latitude:50,longitude:30,speed:0}],groups:[],memberships:[],geozones:[]}}));
  await page.route('**/api/monitoring/vehicles/1/sensors',r=>r.fulfill({json:{time:'2024-06-24T12:00:00',profile:'Teltonika',sensors:[]}}));
  let denied=false,empty=false,last;
  await page.route('**/api/monitoring/vehicles/1/fuel-history?*',r=>{
    last=new URL(r.request().url());
    if(denied)return r.fulfill({status:404,json:{message:'Транспорт недоступний.'}});
    return r.fulfill({json:{minimumChangeLitres:Number(last.searchParams.get('minimumChangeLitres')),events:empty||Number(last.searchParams.get('minimumChangeLitres'))>40?[]:[{kind:'drain',begin:'2024-06-24T12:00:00',end:'2024-06-24T12:10:00',confirmedAt:'2024-06-24T12:12:00',beforeLitres:40,afterLitres:0,litres:40}],sensorId:201,name:'Бак 1',from:'2024-06-24T00:00:00',until:'2024-06-25T00:00:00',sensors:[{id:201,name:'Бак 1'},{id:203,name:'Бак 2'}],points:empty?[]:[
      {time:'2024-06-24T08:00:00',litres:70,status:'ok'},
      {time:'2024-06-24T08:10:00',litres:65,status:'ok'},
      {time:'2024-06-24T08:15:00',litres:null,status:'missing'},
      {time:'2024-06-24T08:20:00',litres:60,status:'ok'},
      {time:'2024-06-24T12:00:00',litres:40,status:'ok'},
      {time:'2024-06-24T12:10:00',litres:0,status:'ok'}
    ]}});
  });
  await page.goto('/monitoring');await page.locator('app-transport-tree .vehicle').click(); await page.locator('.position-details>summary').click();
  await expect(page.locator('app-sensors')).toContainText('Teltonika');
  await page.getByRole('button',{name:'Графік пального',exact:true}).click();
  const chart=page.locator('app-fuel-history');
  await expect(chart.getByLabel('Дата',{exact:true})).toHaveValue('24.06.2024');
  await chart.getByRole('button',{name:'Побудувати'}).click();
  await expect(chart.getByRole('img',{name:'Графік рівня пального в літрах',exact:true})).toBeVisible();
  expect(last.searchParams.get('from')).toBe('2024-06-24');expect(last.searchParams.get('to')).toBe('2024-06-24');
  expect(last.searchParams.get('minimumChangeLitres')).toBe('20');
  const events=chart.getByRole('region',{name:'Ймовірні заправки та зливи'});
  await expect(events).toContainText('Злив?');
  await events.getByRole('button',{name:'На графіку'}).click();await expect(chart.locator('.reading')).toContainText('0 л');
  expect((await chart.getByRole('img',{name:'Графік рівня пального в літрах',exact:true}).locator('path').getAttribute('d')).match(/M/g)).toHaveLength(3);
  await chart.getByRole('slider').press('Home');await chart.getByRole('slider').press('ArrowRight');await chart.getByRole('slider').press('ArrowRight');await expect(chart.locator('.reading')).toContainText('Датчик відсутній');
  await chart.getByRole('slider').press('End');await expect(chart.locator('.reading')).toContainText('0 л');
  await chart.scrollIntoViewIfNeeded();await page.screenshot({path:'.local/screenshots/fuel-history-desktop.png',fullPage:true});
  await page.setViewportSize({width:375,height:812});expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  await page.screenshot({path:'.local/screenshots/fuel-history-mobile.png',fullPage:true});
  await chart.getByLabel('Період',{exact:true}).click();await page.getByRole('option',{name:'Період',exact:true}).click();await chart.getByLabel('До',{exact:true}).press('End');await chart.getByLabel('До',{exact:true}).fill('25.06.2024');await chart.getByLabel('До',{exact:true}).press('Escape');
  await chart.getByLabel('Датчик',{exact:true}).click();await page.getByRole('option',{name:'Бак 2',exact:true}).click();
  await chart.getByRole('button',{name:'Побудувати'}).click();await expect(chart.getByRole('img',{name:'Графік рівня пального в літрах',exact:true})).toBeVisible();
  expect(last.searchParams.get('to')).toBe('2024-06-25');expect(last.searchParams.get('sensor')).toBe('203');
  await chart.getByLabel('Поріг зміни, л',{exact:true}).fill('50');await chart.getByRole('button',{name:'Побудувати'}).click();
  await expect(events).toContainText('Подій за заданим порогом не виявлено.');expect(last.searchParams.get('minimumChangeLitres')).toBe('50');
  empty=true;await chart.getByRole('button',{name:'Побудувати'}).click();await expect(chart).toContainText('За обраний період вимірювань немає.');
  await expect(chart.getByRole('img',{name:'Графік рівня пального в літрах',exact:true})).toHaveCount(0);
  denied=true;await chart.getByRole('button',{name:'Побудувати'}).click();await expect(chart.getByRole('alert')).toHaveText('Транспорт недоступний.');
  await expect(chart.getByRole('img',{name:'Графік рівня пального в літрах',exact:true})).toHaveCount(0);await expect(chart.getByRole('slider')).toHaveCount(0);
  await expect(events).toHaveCount(0);
});
