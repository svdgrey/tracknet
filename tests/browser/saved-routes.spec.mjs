import { test, expect } from '@playwright/test';
async function renameRoute(page,value){
 await page.getByRole('button',{name:'Редагувати маршрут',exact:true}).click();await page.locator('#route-name').fill(value);
 await page.getByRole('dialog',{name:'Редагувати маршрут'}).getByRole('button',{name:'Зберегти',exact:true}).click();
}

import { randomUUID } from 'node:crypto';

test('saved routes edit ordered waypoints, preserve metadata and reject stale writes', async ({ page, context }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME, 'Run scripts/Test-Login.ps1.');
  const name = 'route-browser-' + randomUUID().slice(0, 10);
  const headers = async () => {
    await context.request.get('/api/auth/csrf');
    return { 'X-XSRF-TOKEN': decodeURIComponent((await context.cookies()).find(c => c.name === 'XSRF-TOKEN').value) };
  };
  await page.route('https://tile.openstreetmap.org/**', route => route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256"><rect width="256" height="256" fill="#ecebe7"/><path d="M0 60H256M60 0V256" stroke="white" stroke-width="6"/></svg>' }));
  await page.goto('/');
  await page.locator('#username').fill(process.env.TRACKNET_LOGIN_USERNAME);
  await page.locator('#password').fill(process.env.TRACKNET_LOGIN_PASSWORD);
  await page.locator('input[type=submit]').click();
  await expect(page).toHaveURL('http://localhost:4200/monitoring');
  let id;
  try {
    await page.getByRole('link', { name: 'Маршрути', exact: true }).click();
    await page.getByRole('button', { name: 'Новий маршрут' }).click();
    await expect(page.locator('.editing-zone')).toHaveText('Новий маршрут');
    await expect(page.getByRole('button', { name: 'Зберегти маршрут' })).toBeEnabled();
    await renameRoute(page,name);
    const map = page.getByRole('region', { name: 'Карта маршрутів' });
    await map.click({ position: { x: 180, y: 150 } });
    await map.click({ position: { x: 300, y: 210 } });
    await map.click({ position: { x: 450, y: 280 } });
    await expect(page.locator('.route-point')).toHaveCount(3);
    await page.getByRole('treeitem',{name:/^Старт 1/}).click();await page.getByRole('button',{name:'Властивості частини',exact:true}).click();
    await page.getByRole('textbox',{name:'Назва точки',exact:true}).fill('Start');await page.getByRole('textbox',{name:'Назва точки',exact:true}).blur();await expect(page.getByRole('treeitem',{name:/^Старт 1 — Start/})).toBeVisible();
    await page.getByRole('treeitem',{name:/^Проміжна точка 2/}).click();await expect(page.locator('.route-float-panel > strong')).toContainText('Проміжна точка 2');await page.getByRole('textbox',{name:'Назва точки',exact:true}).fill('Middle');await page.getByRole('textbox',{name:'Назва точки',exact:true}).blur();await expect(page.getByRole('treeitem',{name:/^Проміжна точка 2 — Middle/})).toBeVisible();
    await page.getByRole('button',{name:'Перемістити частину раніше',exact:true}).click();await expect(page.getByRole('textbox',{name:'Назва точки',exact:true})).toHaveValue('Middle');
    await page.getByRole('treeitem',{name:/^Фініш 3/}).click();await page.getByRole('button',{name:'Видалити вибрану частину',exact:true}).click();
    await page.getByRole('button',{name:'Властивості частини',exact:true}).click();
    const handle = await page.locator('.route-point').first().boundingBox();
    await page.mouse.move(handle.x + 12, handle.y + 12); await page.mouse.down();
    await page.mouse.move(handle.x + 40, handle.y + 35, { steps: 5 }); await page.mouse.up();
    const created = page.waitForResponse(r => r.url().endsWith('/api/saved-routes/0') && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Зберегти маршрут' }).click();
    const result = await created; expect(result.status(), await result.text()).toBe(200); id = (await result.json()).id;
    await expect(page.getByRole('treeitem',{name,exact:true})).toBeVisible();
    const before = await (await context.request.get(`/api/saved-routes/${id}`)).json();
    const points = JSON.parse(before.data); expect(points).toHaveLength(2); expect(points.map(p => p.name)).toEqual(['Middle', 'Start']);
    expect((await context.request.put(`/api/saved-routes/${id}`, { data: before })).status()).toBe(400);
    points[0].options = { allowUTurn: true, legacy: 'preserved' };
    expect((await context.request.put(`/api/saved-routes/${id}`, { data: { ...before, data: JSON.stringify(points) }, headers: await headers() })).status()).toBe(200);
    const refreshed = page.waitForResponse(r => r.url().endsWith(`/api/saved-routes/${id}`) && r.request().method() === 'GET');
    await page.reload();await page.getByRole('treeitem',{name,exact:true}).click();
    await refreshed;
    await expect(page.getByRole('button', { name: 'Зберегти маршрут' })).toHaveCount(0);
    await renameRoute(page,name + '-edited');await page.getByRole('button',{name:'Властивості частини',exact:true}).click();
    await page.getByRole('spinbutton', { name: 'Широта', exact: true }).fill('50.45');
    await page.getByRole('spinbutton', { name: 'Широта', exact: true }).blur();await page.getByRole('button',{name:'Властивості частини',exact:true}).click();
    await expect(page.getByText('Є незбережені зміни', { exact: true })).toBeVisible();
    await page.getByRole('button', { name: 'Показати маршрут' }).click();
    await page.screenshot({ path: '.local/screenshots/saved-routes-desktop.png', fullPage: true });
    await page.setViewportSize({ width: 375, height: 812 });
    await page.getByRole('button', { name: 'Показати маршрут' }).click();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
    await page.screenshot({ path: '.local/screenshots/saved-routes-mobile.png', fullPage: true });
    const saved = page.waitForResponse(r => r.url().endsWith(`/api/saved-routes/${id}`) && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Зберегти маршрут' }).click();
    expect((await saved).status()).toBe(200);
    await expect(page.getByText('Є незбережені зміни', { exact: true })).toHaveCount(0);
    const after = await (await context.request.get(`/api/saved-routes/${id}`)).json();
    expect(after.name).toBe(name + '-edited'); expect(JSON.parse(after.data)[0].options).toEqual(points[0].options);
    expect(JSON.parse(after.data)[0].latLng.lat).toBe(50.45);
    expect((await context.request.put(`/api/saved-routes/${id}`, { data: before, headers: await headers() })).status()).toBe(409);
    expect((await context.request.delete(`/api/saved-routes/${id}`, { headers: { ...await headers(), 'If-Match': before.version } })).status()).toBe(409);
    await renameRoute(page,'discard');
    await page.getByRole('button', { name: 'Скасувати зміни' }).click();await page.getByRole('button',{name:'Відкинути зміни',exact:true}).click();
    await expect(page.locator('.editing-zone')).toHaveText(name + '-edited');
    await page.getByRole('button', { name: 'Видалити маршрут', exact: true }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Ні', exact: true }).click();
    expect((await context.request.get(`/api/saved-routes/${id}`)).status()).toBe(200);
    await page.getByRole('button', { name: 'Видалити маршрут', exact: true }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Так', exact: true }).click();
    await expect(page.getByRole('dialog')).not.toBeVisible();
    expect((await context.request.get(`/api/saved-routes/${id}`)).status()).toBe(404);
  } finally {
    page.on('dialog', dialog => dialog.accept());
    const list = await context.request.get('/api/saved-routes');
    if (list.ok()) for (const row of (await list.json()).filter(r => r.id === id || r.name.startsWith(name))) {
      const card = await (await context.request.get(`/api/saved-routes/${row.id}`)).json();
      await context.request.delete(`/api/saved-routes/${row.id}`, { headers: { ...await headers(), 'If-Match': card.version } });
    }
  }
});


test('route tree toolbar resize persistence and permissions',async({page})=>{
 let edit=true,remove=true;
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'tester',rights:{map:{view:true,edit,delete:remove}}}}));
 await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/saved-routes',r=>r.fulfill({json:[{id:1,name:'Центр'},{id:2,name:'Передмістя'}]}));
 await page.route('**/api/saved-routes/1',r=>r.fulfill({json:{id:1,name:'Центр',data:'[]',version:'1'}}));
 await page.route('**/api/saved-routes/0',r=>r.fulfill({json:{id:0,name:'Новий маршрут',data:'[]',version:''}}));
 await page.goto('/saved-routes');
 const tree=page.getByRole('tree',{name:'Маршрути',exact:true}),bar=page.getByRole('toolbar',{name:'Маршрути',exact:true});
 await expect(tree).toBeVisible();await expect(bar.getByRole('button')).toHaveCount(5);
 await expect(page.locator('app-saved-routes .layout-content')).toHaveCSS('padding','0px');
 await page.getByRole('treeitem',{name:'Центр',exact:true}).click();await expect(page.locator('.editing-zone')).toHaveText('Центр');
 await page.getByRole('treeitem',{name:'Центр',exact:true}).click();await expect(page.getByRole('treeitem',{name:'Центр',exact:true})).toHaveAttribute('aria-selected','true');
 const search=page.getByRole('searchbox',{name:'Пошук маршрутів'});await search.fill('Центр');await expect(page.getByRole('treeitem',{name:'Передмістя',exact:true})).toHaveCount(0);await search.fill('');
 const splitter=page.getByRole('separator',{name:'Ширина панелі маршрутів'}),aside=page.getByRole('complementary',{name:'Список маршрутів'});
 const before=await aside.boundingBox(),handle=await splitter.boundingBox();await page.mouse.move(handle.x+2,handle.y+60);await page.mouse.down();await page.mouse.move(handle.x+72,handle.y+60);await page.mouse.up();
 await expect.poll(async()=>(await aside.boundingBox()).width).toBeGreaterThan(before.width+60);
 const width=await splitter.getAttribute('aria-valuenow');await page.reload();await expect(splitter).toHaveAttribute('aria-valuenow',width);
 await splitter.focus();await splitter.press('ArrowLeft');const keyed=String(Number(width)-2);await page.reload();await expect(splitter).toHaveAttribute('aria-valuenow',keyed);
 await page.getByRole('treeitem',{name:'Центр',exact:true}).click();await renameRoute(page,'Змінено');await expect(page.locator('.editing-zone')).toHaveText('Змінено');
 await page.getByRole("treeitem",{name:"Передмістя",exact:true}).click();await page.getByRole("button",{name:"Залишитися",exact:true}).click();await expect(page.getByRole("treeitem",{name:"Змінено",exact:true})).toHaveAttribute("aria-selected","true");
 await page.getByRole('button',{name:'Новий маршрут',exact:true}).click();await page.getByRole('button',{name:'Відкинути зміни',exact:true}).click();await expect(page.getByRole('treeitem',{name:'Новий маршрут',exact:true})).toHaveAttribute('aria-selected','true');
 edit=false;remove=true;await page.reload();await page.getByRole('treeitem',{name:'Центр',exact:true}).click();
 await expect(bar.getByRole('button',{name:'Новий маршрут',exact:true})).toHaveCount(0);await expect(bar.getByRole('button',{name:'Редагувати маршрут',exact:true})).toHaveCount(0);await expect(bar.getByRole('button',{name:'Видалити маршрут',exact:true})).toBeEnabled();
 await expect(page.getByRole('button',{name:'Зберегти маршрут',exact:true})).toHaveCount(0);await page.getByRole('region',{name:'Карта маршрутів'}).click({position:{x:100,y:100}});await expect(page.locator('.route-point')).toHaveCount(0);
 remove=false;await page.reload();await expect(bar.getByRole('button')).toHaveCount(1);
 await page.setViewportSize({width:390,height:844});await expect(splitter).not.toBeVisible();await expect.poll(()=>page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBe(true);
});


test('manual route selects start intermediate finish and only routes explicit clicks',async({page})=>{
 let stored=null,requests=[];
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'tester',rights:{map:{view:true,edit:true}}}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/saved-routes',r=>r.fulfill({json:stored?[{id:1,name:stored.name}]:[]}));
 await page.route('**/api/saved-routes/0',r=>{if(r.request().method()==='PUT'){stored={...r.request().postDataJSON(),id:1,version:'1'};return r.fulfill({json:{id:1}});}return r.fulfill({json:{id:0,name:'Новий маршрут',data:'[]',version:''}});});
 await page.route('**/api/saved-routes/1',r=>r.fulfill({json:stored}));
 await page.route('**/api/routing/route',r=>{const points=r.request().postDataJSON().points;requests.push(points);return r.fulfill({json:{coordinates:points.map(p=>[p.lng,p.lat]),distance:1000,duration:100,steps:[]}});});
 await page.goto('/saved-routes');await page.getByRole('button',{name:'Новий маршрут',exact:true}).click();
 const map=page.getByRole('region',{name:'Карта маршрутів'}),tools=page.getByRole('toolbar',{name:'Додавання точок маршруту'});
 await expect(page.getByRole('button',{name:'Завершити',exact:true})).toBeVisible();
 await map.click({position:{x:180,y:100}});await map.click({position:{x:300,y:150}});
 await map.click({position:{x:420,y:200}});
 await expect(page.locator('.route-point')).toHaveCount(3);await expect.poll(()=>requests.at(-1)?.length).toBe(3);
 await page.getByRole('button',{name:'Завершити',exact:true}).click();await map.click({position:{x:480,y:230}});await expect(page.locator('.route-point')).toHaveCount(3);
 await page.getByRole('button',{name:'Додати точку після',exact:true}).click();await map.click({position:{x:240,y:180}});await expect(page.locator('.route-point')).toHaveCount(4);
 const pointTree=page.getByRole('tree',{name:'Маршрути',exact:true});
 await expect(pointTree.getByRole('treeitem',{name:/^Проміжна точка/})).toHaveCount(2);
 await pointTree.getByRole('treeitem',{name:/^Фініш 4/}).click();await expect(page.locator('.route-tree-focus')).toHaveCount(1);
 await expect(pointTree.getByRole('treeitem',{name:/^Фініш 4/})).toHaveAttribute('aria-selected','true');
 const actions=page.getByRole('group',{name:'Дії редактора маршрутів'});
 await expect(actions).toHaveCSS('flex-direction','column');
 await actions.getByRole('button',{name:'Undo',exact:true}).click();await expect(page.locator('.route-point')).toHaveCount(3);
 await actions.getByRole('button',{name:'Redo',exact:true}).click();await expect(page.locator('.route-point')).toHaveCount(4);
 await expect(pointTree.getByRole('treeitem',{name:/^Фініш 4/})).toBeVisible();await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();
 await expect.poll(()=>JSON.parse(stored?.data??'[]').length).toBe(4);await expect(page.locator('.road-route')).toHaveCount(1);
});

test('GPS import preserves all points gaps stops and never calls OSRM',async({page})=>{
 let stored=null,roadRequests=0,historyRequests=0;
 const part=Array.from({length:601},(_,i)=>({time:new Date(Date.UTC(2020,2,28,8,0,i)).toISOString(),latitude:50.4+(i>300?i/100000:0),longitude:30.5,speed:i<=300?0:20}));
 const tracks=[part,[{time:'2020-03-28T09:00:00Z',latitude:50.6,longitude:30.6,speed:5}]];
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'tester',rights:{map:{view:true,edit:true}}}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/monitoring',r=>r.fulfill({json:{vehicles:[{id:7,name:'Доступна машина',latestPosTime:'2020-03-28T09:00:00'}]}}));
 await page.route('**/api/monitoring/vehicles/7/history?*',r=>{historyRequests++;expect(new URL(r.request().url()).searchParams.get('from')).toBe('2020-03-28');return r.fulfill({json:{tracks,invalidPointCount:2,gapCount:1}});});
 await page.route('**/api/routing/route',r=>{roadRequests++;return r.fulfill({status:500});});
 await page.route('**/api/saved-routes',r=>r.fulfill({json:stored?[{id:1,name:stored.name}]:[]}));
 await page.route('**/api/saved-routes/0',r=>{if(r.request().method()==='PUT'){stored={...r.request().postDataJSON(),id:1,version:'1'};return r.fulfill({json:{id:1}});}return r.fulfill({json:{id:0,name:'Новий маршрут',data:'[]',version:''}});});
 await page.route('**/api/saved-routes/1',r=>r.fulfill({json:stored}));
 await page.goto('/saved-routes');await page.getByRole('button',{name:'Маршрут із транспорту',exact:true}).click();
 const dialog=page.getByRole('dialog',{name:'Маршрут із транспорту'});
 await expect(page.locator('.import-route-form')).toHaveCSS('row-gap','16px');
 await expect(page.locator('.p-treeselect-overlay')).toHaveCount(0);await dialog.getByRole('button',{name:'treeselect trigger',exact:true}).click();await expect(page.locator('.p-treeselect-overlay')).toBeVisible();await expect(dialog.getByRole('button',{name:'Ураховувати час'})).toHaveCount(0);
 await page.getByPlaceholder('Назва, номер або група').fill('недоступна');await expect(page.getByRole('treeitem',{name:'Доступна машина',exact:true})).toHaveCount(0);
 await page.getByPlaceholder('Назва, номер або група').fill('доступна');await page.getByRole('treeitem',{name:'Доступна машина',exact:true}).click();await expect(page.locator('.p-treeselect-overlay')).toHaveCount(0);await dialog.getByRole('button',{name:'Додати трек',exact:true}).click();
 await page.getByRole('button',{name:'Властивості частини',exact:true}).click();await expect(page.locator('.track-summary')).toContainText('602');await expect(page.locator('.gps-route-track')).toHaveCount(1);await expect(page.locator('.gps-route-stop')).toHaveCount(1);
 const pointTree=page.getByRole('tree',{name:'Маршрути',exact:true});
 await pointTree.getByRole('treeitem',{name:/1\. GPS/}).first().focus();await page.keyboard.press('ArrowRight');await expect(pointTree.getByRole('treeitem',{name:/^(Старт|Фініш)$|^Стоянка 1/})).toHaveCount(3);
 await pointTree.getByRole('treeitem',{name:/^Стоянка 1/}).click();await expect(page.locator('.route-tree-focus')).toHaveCount(1);
 await expect(pointTree.getByRole('treeitem',{name:/1\. GPS/}).first()).toHaveAttribute('aria-selected','true');
 await pointTree.getByRole('treeitem',{name:'Фініш',exact:true}).click();await expect(page.locator('.leaflet-tooltip')).toContainText('Фініш');
 await page.getByRole('checkbox',{name:'Показувати стоянки (від 5 хв)'}).uncheck();await expect(page.locator('.gps-route-stop')).toHaveCount(0);
 await expect(page.getByRole('toolbar',{name:'Додавання точок маршруту'})).toHaveCount(0);
 await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();await expect.poll(()=>stored!==null).toBe(true);
 expect(JSON.parse(stored.data).sources[0].tracks).toEqual(tracks);expect(historyRequests).toBe(1);expect(roadRequests).toBe(0);
 await page.reload();await page.getByRole('treeitem',{name:'Доступна машина',exact:true}).click();await page.getByRole('button',{name:'Властивості частини',exact:true}).click();await expect(page.locator('.track-summary')).toContainText('602');expect(roadRequests).toBe(0);
});


test('map matching comparison preserves raw track on save failure and cancellation',async({page})=>{
 const original=[[{time:'2020-03-28T08:00:00Z',latitude:50.4,longitude:30.5,speed:20},{time:'2020-03-28T08:00:10Z',latitude:50.4001,longitude:30.5001,speed:20},{time:'2020-03-28T08:00:20Z',latitude:50.4002,longitude:30.5002,speed:20}]];
 const source={vehicleId:7,vehicleName:'Машина',from:'2020-03-28',to:'2020-03-28',fromTime:'00:00',toTime:'23:59'};
 let card={id:1,name:'Трек',version:'1',data:JSON.stringify({kind:'gps-track',tracks:original,source,invalidPointCount:0,gapCount:0})};
 const processed={segments:[{coordinates:[[30.5,50.4],[30.5002,50.4002]],confidence:0.8}],inputPointCount:3,matchedPointCount:2,unmatchedPointCount:1,geometryPointCount:3,simplifiedPointCount:2,toleranceMeters:5};
 let mode='ok';let release;let entered=false;
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'tester',rights:{map:{view:true,edit:true}}}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/saved-routes',r=>r.fulfill({json:[{id:1,name:card.name}]}));
 await page.route('**/api/saved-routes/1',r=>{if(r.request().method()==='PUT'){const body=r.request().postDataJSON();expect(JSON.parse(body.data).sources[0].tracks).toEqual(original);card={...card,...body,version:'2'};return r.fulfill({json:{id:1}});}return r.fulfill({json:card});});
 await page.route('**/api/routing/match',async r=>{expect(r.request().postDataJSON().track.tracks).toEqual(original);entered=true;if(mode==='wait'){await new Promise(resolve=>release=resolve);try{await r.fulfill({json:processed});}catch{}return;}return mode==='error'?r.fulfill({status:502,json:{message:'OSRM недоступний'}}):r.fulfill({json:processed});});
 await page.goto('/saved-routes');await page.getByRole('treeitem',{name:'Трек',exact:true}).click();await page.getByRole('button',{name:'Властивості частини',exact:true}).click();
 const run=page.getByRole('button',{name:'Зіставити з дорогами й прорідити',exact:true});await run.click();
 await expect(page.locator('.matched-route-track')).toHaveCount(1);await expect(page.locator('.gps-route-track')).toHaveCount(1);
 await page.getByRole('button',{name:'Undo',exact:true}).click();await expect(page.locator('.matched-route-track')).toHaveCount(0);await expect(page.locator('.gps-route-track')).toHaveCount(1);
 await expect(page.getByRole('button',{name:'Зберегти маршрут',exact:true})).toBeDisabled();
 await page.getByRole('button',{name:'Redo',exact:true}).click();await expect(page.locator('.matched-route-track')).toHaveCount(1);

 await expect(page.getByRole('group',{name:'Порівняння треків'})).toContainText('3 → 2');
 await page.getByRole('checkbox',{name:'Оригінал — синій'}).uncheck();await expect(page.locator('.gps-route-track')).toHaveCount(0);await page.getByRole('checkbox',{name:'Оригінал — синій'}).check();
 await page.getByRole('checkbox',{name:'OSRM — помаранчевий пунктир'}).uncheck();await expect(page.locator('.matched-route-track')).toHaveCount(0);await page.getByRole('checkbox',{name:'OSRM — помаранчевий пунктир'}).check();
 await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();await expect.poll(()=>JSON.parse(card.data).sources?.[0]?.processed).toEqual(processed);
 await page.reload();await page.getByRole('treeitem',{name:'Трек',exact:true}).click();await page.getByRole('button',{name:'Властивості частини',exact:true}).click();await expect(page.locator('.matched-route-track')).toHaveCount(1);
 mode='error';await run.click();await expect(page.getByRole('alert')).toContainText('OSRM недоступний');await expect(page.locator('.matched-route-track')).toHaveCount(1);
 mode='wait';entered=false;await run.click();await expect.poll(()=>entered).toBe(true);await page.getByRole('button',{name:'Скасувати обробку',exact:true}).click();release();await expect(run).toBeEnabled();
 await page.getByRole('button',{name:'Прибрати результат обробки',exact:true}).click();await expect(page.locator('.matched-route-track')).toHaveCount(0);await expect(page.locator('.gps-route-track')).toHaveCount(1);
 await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();await expect.poll(()=>JSON.parse(card.data).sources?.[0]?.processed??null).toBeNull();expect(JSON.parse(card.data).sources[0].tracks).toEqual(original);
});

test('route tree point navigation works read only and centers the map',async({page})=>{
 const points=[{latLng:{lat:50.4,lng:30.5},name:'Початкова адреса'},{latLng:{lat:50.6,lng:30.7},name:'Кінцева адреса'}];
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'viewer',rights:{map:{view:true,edit:false,delete:false}}}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
 await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/saved-routes',r=>r.fulfill({json:[{id:1,name:'Перегляд'}]}));
 await page.route('**/api/saved-routes/1',r=>r.fulfill({json:{id:1,name:'Перегляд',data:JSON.stringify(points),version:'1'}}));
 await page.route('**/api/routing/route',r=>r.fulfill({json:{coordinates:points.map(p=>[p.latLng.lng,p.latLng.lat]),distance:1000,duration:100,steps:[]}}));
 await page.goto('/saved-routes');await page.getByRole('treeitem',{name:'Перегляд',exact:true}).click();
 await page.getByRole('treeitem',{name:'Фініш 2 — Кінцева адреса',exact:true}).click();
 await expect(page.locator('.route-tree-focus')).toHaveCount(1);
 const map=await page.getByRole('region',{name:'Карта маршрутів'}).boundingBox(),point=await page.locator('.route-tree-focus').boundingBox();
 expect(Math.abs(point.x+point.width/2-map.x-map.width/2)).toBeLessThan(2);
 expect(Math.abs(point.y+point.height/2-map.y-map.height/2)).toBeLessThan(2);
 await expect(page.getByRole('button',{name:'Зберегти маршрут',exact:true})).toHaveCount(0);
 await expect(page.getByText('Є незбережені зміни',{exact:true})).toHaveCount(0);
});


test('route undo redo rename branching cancel and save reset history',async({page})=>{
 let card={id:1,name:'Маршрут',data:'[]',version:'1'};
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'editor',rights:{map:{view:true,edit:true}}}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
 await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/saved-routes',r=>r.fulfill({json:[{id:1,name:card.name}]}));
 await page.route('**/api/saved-routes/1',r=>{if(r.request().method()==='PUT'){card={...card,...r.request().postDataJSON(),version:'2'};return r.fulfill({json:{id:1}});}return r.fulfill({json:card});});
 await page.goto('/saved-routes');await page.getByRole('treeitem',{name:'Маршрут',exact:true}).click();
 const actions=page.getByRole('group',{name:'Дії редактора маршрутів'});
 await expect(actions).toHaveCount(0);
 await renameRoute(page,'Назва 1');await page.getByRole('button',{name:'Undo',exact:true}).click();
 await expect(page.locator('.editing-zone')).toHaveText('Маршрут');
 await expect(page.getByRole('button',{name:'Зберегти маршрут',exact:true})).toBeDisabled();
 await expect(page.getByRole('button',{name:'Скасувати зміни',exact:true})).toBeDisabled();
 await page.getByRole('button',{name:'Redo',exact:true}).click();await expect(page.locator('.editing-zone')).toHaveText('Назва 1');
 await page.getByRole('button',{name:'Undo',exact:true}).click();await renameRoute(page,'Назва 2');
 await expect(page.getByRole('button',{name:'Redo',exact:true})).toBeDisabled();
 await page.getByRole('button',{name:'Скасувати зміни',exact:true}).click();await page.getByRole('button',{name:'Відкинути зміни',exact:true}).click();
 await expect(actions).toHaveCount(0);await expect(page.locator('.editing-zone')).toHaveText('Маршрут');
 await renameRoute(page,'Збережено');await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();
 await expect(actions).toHaveCount(0);expect(card.name).toBe('Збережено');
});
