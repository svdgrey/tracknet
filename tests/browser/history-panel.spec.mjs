import { monitoringAction } from './monitoring-action.mjs';
import {test,expect} from '@playwright/test';
const points=[{time:'2026-11-28T10:00:00',latitude:50.45,longitude:30.52,speed:20},{time:'2026-11-28T10:10:00',latitude:50.46,longitude:30.53,speed:0}];
const result={pointCount:2,invalidPointCount:0,gapCount:0,distanceMeters:1000,tracks:[points],trips:[{id:1,begin:points[0].time,end:points[1].time,endedWithStop:true,stopBeforeSeconds:120,durationSeconds:600,distanceMeters:1000,points}]};
async function setup(page,edit=false) {
  const state={calls:[],denied:false};
  await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{map:{view:true,edit},vehicles:{},users:{}}}}));
  await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
  await page.route('**/api/monitoring',r=>r.fulfill(state.denied?{status:403,json:{}}:{json:{vehicles:[{id:1,name:'Авто',latitude:50.45,longitude:30.52,speed:0,latestPosTime:'2026-11-28T10:00:00'}],groups:[],memberships:[],geozones:[]}}));
  await page.route('**/api/monitoring/vehicles/1/sensors',r=>r.fulfill({json:{sensors:[]}}));
  await page.route('**/api/monitoring/vehicles/1/address',r=>r.fulfill({json:{latitude:50.45,longitude:30.52,address:null}}));
  await page.route('**/api/monitoring/vehicles/1/history/address?*',r=>r.fulfill({json:{address:new URL(r.request().url()).searchParams.get('time')===points[0].time?'Початкова адреса':'Кінцева адреса'}}));
  await page.route('**/api/monitoring/vehicles/1/history?*',r=>{state.calls.push(new URL(r.request().url()).searchParams.toString());return r.fulfill(state.denied?{status:403,json:{}}:{json:result});});
  await page.goto('/monitoring');await page.getByRole('treeitem',{name:'Без групи',exact:true}).locator(':scope > [data-pc-section=nodecontent] > button').click();await page.locator('app-transport-tree .vehicle').click();await monitoringAction(page, 'Пройдений шлях');
  await expect(page.locator('app-history .trip')).toHaveCount(1);await expect(page.locator('.event-text')).toHaveText(['Кінцева адреса','Початкова адреса']);return state;
}
test('legacy overlay and tabs auto-load independent dates; per-day selection and closing clear tracks',async({page})=>{
  const state=await setup(page),panel=page.locator('app-history');
  expect(state.calls).toEqual(['from=2026-11-28&to=2026-11-28']);await expect(panel).toHaveCSS('width','430px');
  await expect(panel).toHaveCSS('position','fixed');await expect(panel.locator('.mileage')).toHaveText('Пробег: 1 км');
  await panel.getByRole('tab',{name:'Период',exact:true}).click();await expect.poll(()=>state.calls.at(-1)).toBe('from=2026-11-21&to=2026-11-28');
  await panel.getByLabel('Період',{exact:true}).press('End');await panel.getByLabel('Період',{exact:true}).fill('22.11.2026 - 28.11.2026');await panel.getByLabel('Період',{exact:true}).press('Escape');await expect.poll(()=>state.calls.at(-1)).toBe('from=2026-11-22&to=2026-11-28');
  await panel.getByRole('tab',{name:'День',exact:true}).click();await expect(panel.getByLabel('Дата',{exact:true})).toHaveValue('28.11.2026');
  await panel.getByLabel('Дата',{exact:true}).press('End');await panel.getByLabel('Дата',{exact:true}).fill('27.11.2026');await panel.getByLabel('Дата',{exact:true}).press('Escape');await expect.poll(()=>state.calls.at(-1)).toBe('from=2026-11-27&to=2026-11-27');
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
  await page.locator('app-history').getByLabel('Дата',{exact:true}).press('End');await page.locator('app-history').getByLabel('Дата',{exact:true}).fill('26.11.2026');await sent;
  await page.getByRole('button',{name:'Закрити історію'}).click();release();await expect(page.locator('app-history')).toHaveCount(0);await expect(page.locator('.history-track')).toHaveCount(0);
});

test('address failures preserve trips; text is escaped and old address responses are discarded',async({page})=>{
  await setup(page);
  let release,started;const gate=new Promise(r=>release=r),sent=new Promise(r=>started=r);
  await page.route('**/api/monitoring/vehicles/1/history/address?*',async r=>{started();await gate;await r.fulfill({json:{address:'OLD ADDRESS'}}).catch(()=>{});});
  const date=page.locator('app-history').getByLabel('Дата',{exact:true});await date.press('End');await date.fill('26.11.2026');await sent;
  await page.unroute('**/api/monitoring/vehicles/1/history/address?*');
  await page.route('**/api/monitoring/vehicles/1/history/address?*',r=>r.fulfill({json:{address:'<img src=x onerror=alert(1)>'}}));
  await date.press('End');await date.fill('25.11.2026');await expect(page.locator('.event-text').first()).toHaveText('<img src=x onerror=alert(1)>');release();
  await expect(page.locator('.event-text img')).toHaveCount(0);await expect(page.getByText('OLD ADDRESS')).toHaveCount(0);
  await page.route('**/api/monitoring/vehicles/1/history/address?*',r=>r.fulfill({status:503,json:{}}));
  await date.press('End');await date.fill('24.11.2026');await expect(page.locator('app-history .trip')).toHaveCount(1);await expect(page.locator('.event-text')).toHaveText(['','']);await expect(page.locator('.history-track')).toHaveCount(1);
});
test('denied address request clears both the history and previously loaded addresses',async({page})=>{
  const state=await setup(page);
  await page.route('**/api/monitoring/vehicles/1/history/address?*',r=>{state.denied=true;return r.fulfill({status:403,json:{}});});
  await page.locator('app-history').getByLabel('Дата',{exact:true}).press('End');await page.locator('app-history').getByLabel('Дата',{exact:true}).fill('23.11.2026');
  await expect(page.locator('app-history')).toHaveCount(0);await expect(page.locator('.history-track')).toHaveCount(0);
});

test('numbered endpoints follow the checked trips across days in both directions',async({page})=>{
  await setup(page);
  const older=structuredClone(result.trips[0]);
  older.id=7;
  older.points.forEach(p=>{p.time=p.time.replace('28T','27T');p.latitude-=0.01;p.longitude-=0.01;});
  older.begin=older.points[0].time;older.end=older.points[1].time;
  await page.route('**/api/monitoring/vehicles/1/history?*',r=>r.fulfill({json:{
    ...result,trips:[older,result.trips[0]],tracks:[older.points,points]
  }}));
  await page.getByRole('tab',{name:'Период',exact:true}).click();
  const panel=page.locator('app-history'), markers=page.locator('.history-endpoint .history-number');
  await expect(markers).toHaveText(['1','2','3','4']);
  await expect(panel.locator('.history-number')).toHaveText(['4','3','2','1']);
  await markers.nth(1).click();
  await expect(panel.locator('details').last()).toHaveAttribute('open','');
  const selected=panel.locator('.timeline-row.selected .history-number');
  await expect(selected).toHaveText('2');
  await panel.getByRole('button',{name:/^3\. Початок/}).click();
  await expect(page.locator('.history-endpoint.selected')).toHaveText('3');
  const checkCenter=async()=>{
    const map=await page.locator('.leaflet-map').boundingBox(), edge=await panel.boundingBox();
    const pin=await page.locator('.history-endpoint.selected').boundingBox();
    return Math.abs(pin.x+pin.width/2-(map.x+edge.x)/2);
  };
  await expect.poll(checkCenter).toBeLessThan(2);
  await panel.getByRole('separator').press('ArrowLeft');
  await expect(panel).toHaveCSS('width','450px');
  await expect.poll(checkCenter).toBeLessThan(2);
  const earlier=panel.getByRole('checkbox',{name:'Поїздка 7',exact:true});
  await earlier.uncheck();
  await expect(markers).toHaveText(['1','2']);
  await expect(selected).toHaveText('1');
  await expect(page.locator('.history-endpoint.selected')).toHaveText('1');
  await earlier.check();
  await expect(selected).toHaveText('3');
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

test('Optimus UI calendar selects a day and a complete range, navigates years and rejects invalid dates',async({page})=>{
 const state=await setup(page),panel=page.locator('app-history');
 const open=()=>panel.locator('.p-datepicker-dropdown').click();const calendar=page.locator('.p-datepicker-panel');
 await open();await calendar.locator('[data-date="2026-10-27"]').click();await expect.poll(()=>state.calls.at(-1)).toBe('from=2026-11-27&to=2026-11-27');
 await panel.getByRole('tab',{name:'Период',exact:true}).click();await expect.poll(()=>state.calls.at(-1)).toBe('from=2026-11-21&to=2026-11-28');
 await open();const before=state.calls.length;await calendar.locator('[data-date="2026-10-25"]').click();expect(state.calls.length).toBe(before);
 await calendar.locator('[data-date="2026-10-27"]').click();await expect.poll(()=>state.calls.at(-1)).toBe('from=2026-11-25&to=2026-11-27');
 await panel.getByLabel('Період',{exact:true}).press('Escape');await panel.getByRole('tab',{name:'День',exact:true}).click();
 await open();await calendar.locator('.p-datepicker-select-year').click();await calendar.getByText('2024',{exact:true}).click();await calendar.getByText('Лют',{exact:true}).click();
 await calendar.locator('[data-date="2024-1-29"]').click();await expect.poll(()=>state.calls.at(-1)).toBe('from=2024-02-29&to=2024-02-29');
 const count=state.calls.length;const input=panel.getByLabel('Дата',{exact:true});await input.press('End');await input.fill('31.02.2024');expect(state.calls.length).toBe(count);
 await input.press('Escape');await expect(page.locator('.history-track')).toHaveCount(0);
});
test('Optimus UI calendar fits mobile, dismisses without committing and disappears with revoked access',async({page})=>{
 const state=await setup(page);await page.setViewportSize({width:375,height:812});const open=page.locator('app-history .p-datepicker-dropdown'),calendar=page.locator('.p-datepicker-panel');
 await open.click();await expect(calendar).toBeVisible();await calendar.evaluate(el=>Promise.all(el.getAnimations({subtree:true}).map(animation=>animation.finished.catch(()=>{}))));await expect(calendar).toBeVisible();const box=await calendar.boundingBox();expect(box.x).toBeGreaterThanOrEqual(0);expect(box.x+box.width).toBeLessThanOrEqual(375);
 await page.screenshot({path:'.local/screenshots/history-calendar-mobile.png'});const count=state.calls.length;
 await calendar.getByRole('button',{name:'Наступний місяць',exact:true}).click();await expect(calendar.locator('.p-datepicker-select-month')).toContainText('Грудень');await page.getByLabel('Дата',{exact:true}).press('Escape');await expect(calendar).toHaveCount(0);expect(state.calls.length).toBe(count);
 await open.click();await expect(calendar).toBeVisible();await calendar.evaluate(el=>Promise.all(el.getAnimations({subtree:true}).map(animation=>animation.finished.catch(()=>{}))));await page.locator('.legacy-topbar').click({position:{x:10,y:5}});await expect(calendar).toHaveCount(0);expect(state.calls.length).toBe(count);
 await open.click();await expect(calendar).toBeVisible();await calendar.evaluate(el=>Promise.all(el.getAnimations({subtree:true}).map(animation=>animation.finished.catch(()=>{}))));state.denied=true;await calendar.locator('[data-date="2026-10-27"]').click();await expect(page.locator('app-history')).toHaveCount(0);await expect(calendar).toHaveCount(0);
});

test('history width persists after closing and reloading with safe storage fallback',async({page})=>{
 await setup(page);const panel=page.locator('app-history'),handle=panel.getByRole('separator');
 const box=await handle.boundingBox();await page.mouse.move(box.x+2,box.y+100);await page.mouse.down();await page.mouse.move(box.x-98,box.y+100);await page.mouse.up();
 await page.keyboard.press('Escape');await panel.getByRole('button',{name:'Закрити історію'}).click();await monitoringAction(page,'Пройдений шлях');await expect(panel).toHaveCSS('width','530px');
 await handle.press('ArrowRight');await page.reload();await page.getByRole('treeitem',{name:'Без групи',exact:true}).locator(':scope > [data-pc-section=nodecontent] > button').click();await page.locator('app-transport-tree .vehicle').click();await monitoringAction(page,'Пройдений шлях');await expect(panel).toHaveCSS('width','510px');
 await page.keyboard.press('Escape');await panel.getByRole('button',{name:'Закрити історію'}).click();await page.evaluate(()=>localStorage.setItem('tracknet.monitoring.historyWidth','invalid'));await monitoringAction(page,'Пройдений шлях');await expect(panel).toHaveCSS('width','430px');
});

test('calendar time bounds apply to day and period independently and reject reversed day times',async({page})=>{
 const state=await setup(page),panel=page.locator('app-history');
 await panel.getByRole('button',{name:'Відкрити календар'}).click();
 await page.getByLabel('Час початку',{exact:true}).fill('08:15');await page.getByLabel('Час кінця',{exact:true}).fill('10:30');
 await expect.poll(()=>new URLSearchParams(state.calls.at(-1)).get('fromTime')).toBe('08:15');await expect.poll(()=>new URLSearchParams(state.calls.at(-1)).get('toTime')).toBe('10:30');
 await page.getByLabel('Час кінця',{exact:true}).fill('07:00');await expect(panel.getByRole('alert')).toContainText('Перевірте');
 await page.getByLabel('Час кінця',{exact:true}).fill('10:30');await page.keyboard.press('Escape');
 await panel.getByRole('tab',{name:'Период',exact:true}).click();await expect.poll(()=>new URLSearchParams(state.calls.at(-1)).get('fromTime')).toBe(null);
 await panel.getByRole('button',{name:'Відкрити календар'}).click();await page.getByLabel('Час початку',{exact:true}).fill('12:00');await page.getByLabel('Час кінця',{exact:true}).fill('09:00');
 await expect.poll(()=>new URLSearchParams(state.calls.at(-1)).get('toTime')).toBe('09:00');await expect(panel.getByRole('alert')).toHaveCount(0);
 await page.keyboard.press('Escape');await panel.getByRole('tab',{name:'День',exact:true}).click();await expect(panel.locator('.time-summary')).toHaveText('08:15 — 10:30');
});

test('date field stretches with history panel and period shows two calendars with 24-hour times',async({page})=>{
 await page.setViewportSize({width:1280,height:900});await setup(page);
 const panel=page.locator('app-history'),input=panel.getByRole('combobox',{name:'Дата',exact:true});
 const before=await input.boundingBox();await panel.getByRole('separator').press('ArrowLeft');await panel.getByRole('separator').press('ArrowLeft');
 await expect.poll(async()=>(await input.boundingBox()).width).toBeGreaterThan(before.width+35);
 await panel.getByRole('tab',{name:'Период',exact:true}).click();await panel.getByRole('button',{name:'Відкрити календар'}).click();
 await expect(page.locator('.p-datepicker-panel:visible [role="grid"]')).toHaveCount(2);
 const start=page.getByLabel('Час початку',{exact:true}),end=page.getByLabel('Час кінця',{exact:true});await expect(start).toHaveValue('00:00');await expect(end).toHaveValue('23:59');await end.fill('18:45');await expect(panel.locator('.time-summary')).toHaveText('00:00 — 18:45');
 await page.screenshot({path:'.local/screenshots/history-period-time.png'});
});

test('clock toggle hides time, uses whole days and persists across tabs and reload',async({page})=>{
 const state=await setup(page),panel=page.locator('app-history'),toggle=panel.getByRole('button',{name:'Ураховувати час',exact:true});
 await panel.getByRole('button',{name:'Відкрити календар'}).click();await page.getByLabel('Час початку',{exact:true}).fill('08:15');await page.keyboard.press('Escape');
 await toggle.click();await expect(toggle).toHaveAttribute('aria-pressed','false');await expect(panel.locator('.time-summary')).toHaveCount(0);
 await expect.poll(()=>new URLSearchParams(state.calls.at(-1)).get('fromTime')).toBe(null);
 await panel.getByRole('button',{name:'Відкрити календар'}).click();await expect(page.getByLabel('Час початку',{exact:true})).toHaveCount(0);await page.keyboard.press('Escape');
 await panel.getByRole('tab',{name:'Период',exact:true}).click();await expect(toggle).toHaveAttribute('aria-pressed','false');
 await panel.getByRole('tab',{name:'День',exact:true}).click();await toggle.click();await expect(panel.locator('.time-summary')).toHaveText('08:15 — 23:59');await expect.poll(()=>new URLSearchParams(state.calls.at(-1)).get('fromTime')).toBe('08:15');
 await toggle.click();await page.reload();await page.getByRole('treeitem',{name:'Без групи',exact:true}).locator(':scope > [data-pc-section=nodecontent] > button').click();await page.locator('app-transport-tree .vehicle').click();await monitoringAction(page,'Пройдений шлях');await expect(toggle).toHaveAttribute('aria-pressed','false');
 await toggle.click();await expect.poll(()=>page.evaluate(()=>localStorage.getItem('tracknet.monitoring.historyTimeEnabled'))).toBe('true');
});

test('clock toggle displays hours and minutes inside date and period fields',async({page})=>{
 await setup(page);const panel=page.locator('app-history'),toggle=panel.getByRole('button',{name:'Ураховувати час',exact:true});
 await expect(panel.getByRole('combobox',{name:'Дата',exact:true})).toHaveValue('28.11.2026 00:00');
 await panel.getByRole('button',{name:'Відкрити календар'}).click();await page.getByLabel('Час початку',{exact:true}).fill('08:15');await page.keyboard.press('Escape');await expect(panel.getByRole('combobox',{name:'Дата',exact:true})).toHaveValue('28.11.2026 08:15');
 await toggle.click();await expect(panel.getByRole('combobox',{name:'Дата',exact:true})).toHaveValue('28.11.2026');
 await panel.getByRole('tab',{name:'Период',exact:true}).click();await toggle.click();await expect(panel.getByRole('combobox',{name:'Період',exact:true})).toHaveValue('21.11.2026 00:00 - 28.11.2026 23:59');
 await panel.getByRole('button',{name:'Відкрити календар'}).click();await page.getByLabel('Час кінця',{exact:true}).fill('18:45');await page.keyboard.press('Escape');await expect(panel.getByRole('combobox',{name:'Період',exact:true})).toHaveValue('21.11.2026 00:00 - 28.11.2026 18:45');
 await toggle.click();await expect(panel.getByRole('combobox',{name:'Період',exact:true})).toHaveValue('21.11.2026 - 28.11.2026');
});

for(const selectedOnly of [false,true])test('create route from '+(selectedOnly?'selected trips':'full displayed history'),async({page})=>{
 await setup(page,true);const second=points.map(p=>({...p,time:p.time.replace('10:','11:'),latitude:p.latitude+0.01}));
 const history={...result,pointCount:4,tracks:[points,second],trips:[...result.trips,{...result.trips[0],id:2,begin:second[0].time,end:second[1].time,points:second}]};
 await page.route('**/api/monitoring/vehicles/1/history?*',r=>r.fulfill({json:history}));
 let stored=null;
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
 await page.route('**/api/saved-routes',r=>r.fulfill({json:stored?[{id:12,name:stored.name}]:[]}));
 await page.route('**/api/saved-routes/0',r=>{if(r.request().method()==='PUT'){stored={...r.request().postDataJSON(),id:12,version:'1'};return r.fulfill({json:{id:12}});}return r.fulfill({json:{id:0,name:'Новий маршрут',data:'[]',version:''}});});
 await page.route('**/api/saved-routes/12',r=>r.fulfill({json:stored}));
 const panel=page.locator('app-history');await panel.getByRole('tab',{name:'Период',exact:true}).click();await expect(panel.locator('.trip')).toHaveCount(2);
 if(selectedOnly)await panel.getByRole('checkbox',{name:'Поїздка 1',exact:true}).uncheck();
 await panel.getByRole('button',{name:'Створити маршрут',exact:true}).click();await expect(page).toHaveURL(/saved-routes/);
 await expect(page.locator('.gps-route-track')).toHaveCount(selectedOnly?1:2);await expect(page.getByText('Є незбережені зміни',{exact:true})).toBeVisible();expect(stored).toBeNull();
 await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();await expect.poll(()=>stored!==null).toBe(true);
 const track=JSON.parse(stored.data).sources[0];expect(track.tracks).toEqual(selectedOnly?[second]:[points,second]);expect(track.source).toMatchObject({vehicleId:1,from:'2026-11-21',to:'2026-11-28',fromTime:'00:00',toTime:'23:59'});
});
test('read only history cannot create routes',async({page})=>{await setup(page);await expect(page.getByRole('button',{name:'Створити маршрут',exact:true})).toHaveCount(0);});
