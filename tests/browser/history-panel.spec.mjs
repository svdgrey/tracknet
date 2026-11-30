import { monitoringAction } from './monitoring-action.mjs';
import {test,expect} from '@playwright/test';
const points=[{time:'2026-11-28T10:00:00',latitude:50.45,longitude:30.52,speed:20},{time:'2026-11-28T10:10:00',latitude:50.46,longitude:30.53,speed:0}];
const result={pointCount:2,invalidPointCount:0,gapCount:0,distanceMeters:1000,tracks:[points],trips:[{id:1,begin:points[0].time,end:points[1].time,endedWithStop:true,stopBeforeSeconds:120,durationSeconds:600,distanceMeters:1000,points}]};
async function setup(page) {
  const state={calls:[],denied:false};
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{map:{view:true},vehicles:{},users:{}}}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
  await page.route('**/api/monitoring',r=>r.fulfill(state.denied?{status:403,json:{}}:{json:{vehicles:[{id:1,name:'Авто',latitude:50.45,longitude:30.52,speed:0,latestPosTime:'2026-11-28T10:00:00'}],groups:[],memberships:[],geozones:[]}}));
  await page.route('**/api/monitoring/vehicles/1/sensors',r=>r.fulfill({json:{sensors:[]}}));
  await page.route('**/api/monitoring/vehicles/1/address',r=>r.fulfill({json:{latitude:50.45,longitude:30.52,address:null}}));
  await page.route('**/api/monitoring/vehicles/1/history/address?*',r=>r.fulfill({json:{address:new URL(r.request().url()).searchParams.get('time')===points[0].time?'Початкова адреса':'Кінцева адреса'}}));
  await page.route('**/api/monitoring/vehicles/1/history?*',r=>{state.calls.push(new URL(r.request().url()).searchParams.toString());return r.fulfill(state.denied?{status:403,json:{}}:{json:result});});
  await page.goto('/monitoring');await page.locator('.vehicle-tree button').click();await monitoringAction(page, 'Історія поїздок');
  await expect(page.locator('app-history .trip')).toHaveCount(1);await expect(page.locator('.event-text')).toHaveText(['Кінцева адреса','Початкова адреса']);return state;
}
test('legacy overlay and tabs auto-load independent dates; per-day selection and closing clear tracks',async({page})=>{
  const state=await setup(page),panel=page.locator('app-history');
  expect(state.calls).toEqual(['from=2026-11-28&to=2026-11-28']);await expect(panel).toHaveCSS('width','430px');
  await expect(panel).toHaveCSS('position','fixed');await expect(panel.locator('.mileage')).toHaveText('Пробег: 1 км');
  await panel.getByRole('tab',{name:'Период',exact:true}).click();await expect.poll(()=>state.calls.at(-1)).toBe('from=2026-11-21&to=2026-11-28');
  await panel.getByLabel('Період',{exact:true}).fill('22.11.2026 - 28.11.2026');await expect.poll(()=>state.calls.at(-1)).toBe('from=2026-11-22&to=2026-11-28');
  await panel.getByRole('tab',{name:'День',exact:true}).click();await expect(panel.getByLabel('Дата',{exact:true})).toHaveValue('28.11.2026');
  await panel.getByLabel('Дата',{exact:true}).fill('27.11.2026');await expect.poll(()=>state.calls.at(-1)).toBe('from=2026-11-27&to=2026-11-27');
  await expect(page.locator('.history-track')).toHaveCount(1);await panel.getByRole('checkbox',{name:'Усі поїздки 2026-11-28'}).uncheck();await expect(page.locator('.history-track')).toHaveCount(0);
  await panel.getByRole('checkbox',{name:'Усі поїздки 2026-11-28'}).check();await expect(page.locator('.history-track')).toHaveCount(1);
  await page.screenshot({path:'.local/screenshots/history-panel.png'});
  await panel.getByRole('button',{name:'Закрити історію'}).click();await expect(panel).toHaveCount(0);await expect(page.locator('.history-track')).toHaveCount(0);
});
test('resize with pointer and keyboard, mobile bounds, and access revocation',async({page})=>{
  const state=await setup(page),panel=page.locator('app-history'),handle=panel.getByRole('separator');
  const box=await handle.boundingBox();await page.mouse.move(box.x+2,box.y+100);await page.mouse.down();await page.mouse.move(box.x-98,box.y+100,{steps:5});await page.mouse.up();
  await expect(panel).toHaveCSS('width','530px');await handle.press('ArrowRight');await expect(panel).toHaveCSS('width','510px');
  await page.setViewportSize({width:375,height:812});await expect(panel).toHaveCSS('width','327px');expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  await page.screenshot({path:'.local/screenshots/history-panel-mobile.png'});
  state.denied=true;await panel.getByRole('tab',{name:'Период',exact:true}).click();await expect(panel).toHaveCount(0);await expect(page.locator('.history-track')).toHaveCount(0);
});
test('late history response cannot repopulate a closed panel',async({page})=>{
  await setup(page);let release,started;const wait=new Promise(r=>release=r),sent=new Promise(r=>started=r);
  await page.route('**/api/monitoring/vehicles/1/history?*',async r=>{started();await wait;await r.fulfill({json:result}).catch(()=>{});});
  await page.locator('app-history').getByLabel('Дата',{exact:true}).fill('26.11.2026');await sent;
  await page.getByRole('button',{name:'Закрити історію'}).click();release();await expect(page.locator('app-history')).toHaveCount(0);await expect(page.locator('.history-track')).toHaveCount(0);
});

test('address failures preserve trips; text is escaped and old address responses are discarded',async({page})=>{
  await setup(page);
  let release,started;const gate=new Promise(r=>release=r),sent=new Promise(r=>started=r);
  await page.route('**/api/monitoring/vehicles/1/history/address?*',async r=>{started();await gate;await r.fulfill({json:{address:'OLD ADDRESS'}}).catch(()=>{});});
  const date=page.locator('app-history').getByLabel('Дата',{exact:true});await date.fill('26.11.2026');await sent;
  await page.unroute('**/api/monitoring/vehicles/1/history/address?*');
  await page.route('**/api/monitoring/vehicles/1/history/address?*',r=>r.fulfill({json:{address:'<img src=x onerror=alert(1)>'}}));
  await date.fill('25.11.2026');await expect(page.locator('.event-text').first()).toHaveText('<img src=x onerror=alert(1)>');release();
  await expect(page.locator('.event-text img')).toHaveCount(0);await expect(page.getByText('OLD ADDRESS')).toHaveCount(0);
  await page.route('**/api/monitoring/vehicles/1/history/address?*',r=>r.fulfill({status:503,json:{}}));
  await date.fill('24.11.2026');await expect(page.locator('app-history .trip')).toHaveCount(1);await expect(page.locator('.event-text')).toHaveText(['','']);await expect(page.locator('.history-track')).toHaveCount(1);
});
test('denied address request clears both the history and previously loaded addresses',async({page})=>{
  const state=await setup(page);
  await page.route('**/api/monitoring/vehicles/1/history/address?*',r=>{state.denied=true;return r.fulfill({status:403,json:{}});});
  await page.locator('app-history').getByLabel('Дата',{exact:true}).fill('23.11.2026');
  await expect(page.locator('app-history')).toHaveCount(0);await expect(page.locator('.history-track')).toHaveCount(0);
});

test('only newest day starts open; expanding loads addresses once and preserves track selection',async({page})=>{
  await setup(page);const calls=[];
  const older=structuredClone(result.trips[0]);older.id=2;older.begin=older.begin.replace('28T','27T');older.end=older.end.replace('28T','27T');older.points.forEach(p=>p.time=p.time.replace('28T','27T'));
  await page.route('**/api/monitoring/vehicles/1/history?*',r=>r.fulfill({json:{...result,trips:[older,result.trips[0]]}}));
  await page.route('**/api/monitoring/vehicles/1/history/address?*',r=>{const time=new URL(r.request().url()).searchParams.get('time');calls.push(time);return r.fulfill({json:{address:'Адреса '+time}});});
  await page.getByRole('tab',{name:'Период',exact:true}).click();
  const days=page.locator('app-history details');await expect(days).toHaveCount(2);
  await expect(days.nth(0).locator('summary')).toContainText('28.11.2026 (суббота)');await expect(days.nth(1).locator('summary')).toContainText('27.11.2026 (пятница)');
  await expect(days.nth(0)).toHaveAttribute('open','');await expect(days.nth(1)).not.toHaveAttribute('open');await expect.poll(()=>calls.length).toBe(2);expect(calls.every(t=>t.startsWith('2026-11-28'))).toBe(true);
  await days.nth(1).locator('summary').click();await expect(days.nth(1).locator('.event-text').first()).toContainText('Адреса 2026-11-27');expect(calls.length).toBe(4);
  await days.nth(1).locator('summary').click();await expect(days.nth(1)).not.toHaveAttribute('open');await days.nth(1).locator('summary').press('Enter');await expect(days.nth(1)).toHaveAttribute('open','');expect(calls.length).toBe(4);
  await expect(days.nth(1).getByRole('checkbox',{name:'Поїздка 2',exact:true})).toBeChecked();await expect(page.locator('.history-track')).toHaveCount(1);
  await page.screenshot({path:'.local/screenshots/history-days.png'});
});

test('legacy calendar selects day and complete period, supports month/year navigation and invalid text',async({page})=>{
  const state=await setup(page),panel=page.locator('app-history');
  await panel.getByRole('button',{name:'Відкрити календар',exact:true}).click();const calendar=panel.getByRole('dialog',{name:'Календар',exact:true});
  await expect(calendar).toHaveCSS('width','252px');await expect(calendar).toHaveCSS('height','232px');await expect(calendar.locator('.weekdays')).toHaveText('ПнВтСрЧтПтСбНд');
  await calendar.getByRole('button',{name:'27.11.2026',exact:true}).click();await expect.poll(()=>state.calls.at(-1)).toBe('from=2026-11-27&to=2026-11-27');await expect(calendar).toHaveCount(0);
  await panel.getByRole('tab',{name:'Период',exact:true}).click();await expect.poll(()=>state.calls.at(-1)).toBe('from=2026-11-21&to=2026-11-28');
  await panel.getByRole('button',{name:'Відкрити календар',exact:true}).click();const before=state.calls.length;
  await calendar.getByRole('button',{name:'25.11.2026',exact:true}).click();await expect(calendar.locator('.range-title')).toHaveText('25.11.2026 - Виберіть кінцеву дату');expect(state.calls.length).toBe(before);
  await expect(calendar.getByRole('button',{name:'Застосувати період'})).toBeDisabled();
  await page.screenshot({path:'.local/screenshots/history-calendar-period.png'});
  await calendar.getByRole('button',{name:'27.11.2026',exact:true}).click();await expect.poll(()=>state.calls.at(-1)).toBe('from=2026-11-25&to=2026-11-27');expect(state.calls.length).toBe(before+1);
  await panel.getByRole('tab',{name:'День',exact:true}).click();await expect(panel.getByLabel('Дата',{exact:true})).toHaveValue('27.11.2026');
  await panel.getByRole('button',{name:'Відкрити календар',exact:true}).click();await calendar.getByRole('button',{name:'Вибрати рік',exact:true}).click();await calendar.getByRole('button',{name:'2024',exact:true}).click();await calendar.getByRole('button',{name:'Вибрати місяць',exact:true}).click();await calendar.getByRole('button',{name:'Лют',exact:true}).click();await calendar.getByRole('button',{name:'29.02.2024',exact:true}).click();await expect.poll(()=>state.calls.at(-1)).toBe('from=2024-02-29&to=2024-02-29');
  await expect(panel.getByLabel('Дата',{exact:true})).toHaveValue('29.02.2024');
  const count=state.calls.length;await panel.getByLabel('Дата',{exact:true}).fill('31.02.2024');await expect(panel.getByLabel('Дата',{exact:true})).toHaveAttribute('aria-invalid','true');expect(state.calls.length).toBe(count);
  await panel.getByRole('button',{name:'Очистити дату',exact:true}).click();await expect(page.locator('.history-track')).toHaveCount(0);expect(state.calls.length).toBe(count);
});
test('calendar fits mobile, dismisses without committing and disappears with revoked access',async({page})=>{
  const state=await setup(page);await page.setViewportSize({width:375,height:812});
  const open=page.getByRole('button',{name:'Відкрити календар',exact:true});await open.click();const calendar=page.getByRole('dialog',{name:'Календар',exact:true});
  const box=await calendar.boundingBox();expect(box.x).toBeGreaterThanOrEqual(0);expect(box.x+box.width).toBeLessThanOrEqual(375);
  await page.screenshot({path:'.local/screenshots/history-calendar-mobile.png'});
  const count=state.calls.length;await calendar.getByRole('button',{name:'Наступний місяць',exact:true}).press('Enter');await expect(calendar.getByRole('button',{name:'Вибрати місяць',exact:true})).toHaveText('Гру');await calendar.press('Escape');await expect(calendar).toHaveCount(0);expect(state.calls.length).toBe(count);
  await open.click();await page.locator('.mileage').click({position:{x:10,y:5}});await expect(calendar).toHaveCount(0);expect(state.calls.length).toBe(count);
  await open.click();state.denied=true;await calendar.getByRole('button',{name:'27.11.2026',exact:true}).click();await expect(page.locator('app-history')).toHaveCount(0);await expect(calendar).toHaveCount(0);
});
