import {test,expect} from '@playwright/test';
const source={kind:'gps-track',tracks:[[{time:'2026-11-28T10:00:00',latitude:50.45,longitude:30.52,speed:20},{time:'2026-11-28T10:10:00',latitude:50.46,longitude:30.53,speed:20}]],source:{vehicleId:135,vehicleName:'Тест авто',from:'2026-11-28',to:'2026-11-28',fromTime:'00:00',toTime:'23:59'},invalidPointCount:0,gapCount:0};
async function setup(page,edit=true,track=source){
 let card={id:1,name:'Змішаний маршрут',data:JSON.stringify({kind:'composed-route',sources:[track],items:[{latLng:{lat:50.44,lng:30.51},name:'Перед треком'},{latLng:null,trackIndex:0,name:'Трек'},{latLng:{lat:50.47,lng:30.54},name:'Після треку'}]}),version:'1'};let fail=false;
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'editor',rights:{map:{view:true,edit,delete:edit}}}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
 await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/saved-routes',r=>r.fulfill({json:[{id:1,name:card.name},{id:2,name:'Інший маршрут'}]}));
 await page.route('**/api/saved-routes/1',r=>{if(r.request().method()==='PUT'){if(fail)return r.fulfill({status:409,json:{message:'Конфлікт версії'}});card={...card,...r.request().postDataJSON(),version:'2'};return r.fulfill({json:{id:1}});}return r.fulfill({json:card});});
 await page.route('**/api/saved-routes/2',r=>r.fulfill({json:{id:2,name:'Інший маршрут',data:'[]',version:'1'}}));
 await page.route('**/api/routing/route',r=>{const p=r.request().postDataJSON().points;return r.fulfill({json:{coordinates:p.map(v=>[v.lng,v.lat]),distance:100,duration:20,steps:[]}});});
 await page.goto('/saved-routes');await page.getByRole('treeitem',{name:'Змішаний маршрут',exact:true}).click();
 return {card:()=>card,fail:value=>fail=value};
}
test('map edits mixed parts with shared undo redo and unchanged source',async({page})=>{
 const state=await setup(page);await expect(page.locator('.gps-route-track')).toHaveCount(1);await expect(page.locator('.route-point')).toHaveCount(2);
 await expect(page.locator('.waypoints')).toHaveCount(0);await expect(page.locator('.point-toolbar')).toHaveCount(0);
 await page.getByRole('treeitem',{name:/2\. GPS — Трек/}).first().click();
 await page.getByRole('button',{name:'Додати точку після',exact:true}).click();
 await page.getByRole('region',{name:'Карта маршрутів'}).click({position:{x:350,y:250}});
 await expect(page.locator('.route-point')).toHaveCount(3);
 await page.getByRole('button',{name:'Undo',exact:true}).click();await expect(page.locator('.route-point')).toHaveCount(2);
 await page.getByRole('button',{name:'Redo',exact:true}).click();await expect(page.locator('.route-point')).toHaveCount(3);
 await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();
 await expect.poll(()=>JSON.parse(state.card().data).items.length).toBe(4);
 const data=JSON.parse(state.card().data);expect(data.items[1].trackIndex).toBe(0);expect(data.items[2].latLng).not.toBeNull();expect(data.sources).toEqual([source]);
 await page.getByRole('treeitem',{name:/Проміжна точка 3/}).click();await page.getByRole('button',{name:'Видалити вибрану частину',exact:true}).click();await expect(page.locator('.route-point')).toHaveCount(2);
 await page.getByRole('button',{name:'Undo',exact:true}).click();await expect(page.locator('.route-point')).toHaveCount(3);
 await page.screenshot({path:'.local/route-map-editor.png'});
});
test('switch and navigation offer stay discard save and block failed saves',async({page})=>{
 const state=await setup(page);
 await page.getByRole('button',{name:'Додати точку після',exact:true}).click();await page.getByRole('region',{name:'Карта маршрутів'}).click({position:{x:350,y:250}});
 await page.getByRole('treeitem',{name:'Інший маршрут',exact:true}).click();await expect(page.getByRole('heading',{name:'Незбережені зміни маршруту'})).toBeVisible();
 await page.getByRole('button',{name:'Залишитися',exact:true}).click();await expect(page.locator('.gps-route-track')).toHaveCount(1);
 state.fail(true);await page.getByRole('treeitem',{name:'Інший маршрут',exact:true}).click();await page.getByRole('button',{name:'Зберегти та перейти',exact:true}).click();
 await expect(page.getByRole('heading',{name:'Незбережені зміни маршруту'})).toBeVisible();await expect(page.getByText('Конфлікт версії').last()).toBeVisible();
 state.fail(false);await page.getByRole('button',{name:'Зберегти та перейти',exact:true}).click();await expect(page.locator('.gps-route-track')).toHaveCount(0);expect(JSON.parse(state.card().data).items).toHaveLength(4);
 await page.getByRole('treeitem',{name:'Змішаний маршрут',exact:true}).click();await page.getByRole('button',{name:'Додати точку після',exact:true}).click();await page.getByRole('region',{name:'Карта маршрутів'}).click({position:{x:350,y:250}});
 await page.getByRole('link',{name:'Геозони',exact:true}).click();await expect(page.getByRole('heading',{name:'Незбережені зміни маршруту'})).toBeVisible();
 await page.getByRole('button',{name:'Залишитися',exact:true}).click();await expect(page).toHaveURL(/saved-routes/);
 await page.getByRole('treeitem',{name:'Інший маршрут',exact:true}).click();await page.getByRole('button',{name:'Відкинути зміни',exact:true}).click();await expect(page.locator('.gps-route-track')).toHaveCount(0);
});
test('read only users can select GPS parts but cannot edit or optimize',async({page})=>{
 await setup(page,false);await page.locator('.gps-route-endpoint').first().click();
 await expect(page.locator('.route-tree-focus')).toHaveCount(1);
 await expect(page.getByRole('button',{name:'Додати точку після',exact:true})).toHaveCount(0);
 await expect(page.getByRole('button',{name:'Оптимізувати маршрут',exact:true})).toHaveCount(0);
 await expect(page.getByRole('button',{name:'Прив’язати точку до OSRM',exact:true})).toHaveCount(0);
 await expect(page.getByRole('group',{name:'Дії редактора маршрутів'})).toHaveCount(0);
});

test('snap selected point onto OSRM segment preserves original and supports undo redo',async({page})=>{
 const state=await setup(page);let startLat;
 await page.route('**/api/routing/route',r=>{const first=r.request().postDataJSON().points[0];if(first.lat<50.45)startLat=first.lat;return r.fulfill({json:{coordinates:[[30.50,50.4401],[30.54,50.4401]],distance:100,duration:20,steps:[]}});});
 await page.reload();await page.getByRole('treeitem',{name:'Змішаний маршрут',exact:true}).click();
 await page.getByRole('treeitem',{name:/Старт 1/}).click();
 const snap=page.getByRole('button',{name:'Прив’язати точку до OSRM',exact:true});await expect(snap).toBeEnabled();await snap.click();
 await expect(page.getByText(/Точку прив’язано до лінії OSRM/)).toBeVisible();
 await expect.poll(()=>startLat).toBe(50.4401);
 await page.getByRole('button',{name:'Undo',exact:true}).click();await expect.poll(()=>startLat).toBe(50.44);
 await page.getByRole('button',{name:'Redo',exact:true}).click();await expect.poll(()=>startLat).toBe(50.4401);
 await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();await expect.poll(()=>JSON.parse(state.card().data).items[0].latLng.lat).toBe(50.4401);
 const data=JSON.parse(state.card().data);expect(data.items[0].latLng.lng).toBeCloseTo(30.51,8);expect(data.sources).toEqual([source]);
 await page.getByRole('treeitem',{name:/2\. GPS/}).first().click();await expect(snap).toBeDisabled();
});

test('optimization is undoable and preserves GPS sources; failure changes nothing',async({page})=>{
 const state=await setup(page);let fail=false;
 await page.route('**/api/routing/optimize',r=>fail?r.fulfill({status:502,json:{message:'OSRM недоступний'}}):r.fulfill({json:{keptIndices:[0,2],removed:1}}));
 await page.getByRole('treeitem',{name:/Старт 1/}).click();await page.getByRole('button',{name:'Додати точку після',exact:true}).click();
 await page.getByRole('region',{name:'Карта маршрутів'}).click({position:{x:350,y:250}});
 await page.getByRole('button',{name:'Оптимізувати маршрут',exact:true}).click();await expect(page.locator('.route-point')).toHaveCount(2);
 await page.getByRole('button',{name:'Undo',exact:true}).click();await expect(page.locator('.route-point')).toHaveCount(3);
 fail=true;await page.getByRole('button',{name:'Оптимізувати маршрут',exact:true}).click();await expect(page.getByText('Оптимізацію не застосовано.',{exact:true})).toBeVisible();await expect(page.locator('.route-point')).toHaveCount(3);
 await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();await expect.poll(()=>JSON.parse(state.card().data).items.length).toBe(4);expect(JSON.parse(state.card().data).sources).toEqual([source]);
});

test('browser reload asks before discarding dirty route',async({page})=>{
 await setup(page);await page.getByRole('button',{name:'Додати точку після',exact:true}).click();await page.getByRole('region',{name:'Карта маршрутів'}).click({position:{x:350,y:250}});
 const dialog=page.waitForEvent('dialog');const reload=page.reload({timeout:5000}).catch(()=>null);const warning=await dialog;expect(warning.type()).toBe('beforeunload');await warning.dismiss();await reload;
 await expect(page.locator('.route-point')).toHaveCount(3);await expect(page.getByRole('button',{name:'Зберегти маршрут',exact:true})).toBeEnabled();
});

test('map toolbar renaming and reordering preserve names',async({page})=>{
 await setup(page);await page.getByRole('treeitem',{name:/Фініш 3/}).click();await page.getByRole('button',{name:'Змінити назву точки',exact:true}).click();
 const name=page.getByRole('textbox',{name:'Назва точки',exact:true});await name.fill('New name');await name.blur();
 await expect(page.getByRole('treeitem',{name:/Фініш 3 — New name/})).toBeVisible();
 await page.getByRole('button',{name:'Перемістити частину раніше',exact:true}).click();await expect(name).toHaveValue('New name');
});

test('insert before first and after GPS connects only track boundaries',async({page})=>{
 const state=await setup(page),calls=[];
 await page.route('**/api/routing/route',r=>{const points=r.request().postDataJSON().points;calls.push(points);return r.fulfill({json:{coordinates:points.map(p=>[p.lng,p.lat]),distance:1,duration:1,steps:[]}});});
 await page.getByRole('treeitem',{name:/Старт 1/}).click();await page.getByRole('button',{name:'Додати точку перед',exact:true}).click();
 await page.getByRole('region',{name:'Карта маршрутів'}).click({position:{x:350,y:250}});await expect(page.locator('.route-point')).toHaveCount(3);
 await expect.poll(()=>calls.length).toBeGreaterThan(0);
 expect(calls.some(p=>p.at(-1).lat===50.45&&p.at(-1).lng===30.52)).toBe(true);
 expect(calls.some(p=>p[0].lat===50.46&&p[0].lng===30.53)).toBe(true);
 await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();await expect.poll(()=>JSON.parse(state.card().data).items.length).toBe(4);
 const saved=JSON.parse(state.card().data);expect(saved.items[1].name).toBe('Перед треком');expect(saved.items[2].trackIndex).toBe(0);expect(saved.sources).toEqual([source]);
});

for(const raw of [true,false])test('converted '+(raw?'GPS':'road')+' edges survive save; editing releases edge for OSRM',async({page})=>{
 const state=await setup(page);
 const edge=raw?{gpsToNext:{sourceIndex:0,segmentIndex:0,fromIndex:0,toIndex:1}}:{roadToNext:{coordinates:[[30.52,50.45],[30.53,50.46]],distance:100,duration:20,steps:[]}};
 await page.route('**/api/routing/optimize-track',r=>r.fulfill({json:{points:[{latLng:{lat:50.45,lng:30.52},...edge},{latLng:{lat:50.46,lng:30.53}}],originalPoints:2,rawSections:raw?1:0}}));
 await page.getByRole('treeitem',{name:/2\. GPS/}).first().click();await page.getByRole('button',{name:'Обробка GPS-треку',exact:true}).click();
 await page.getByRole('button',{name:'Перетворити на опорні точки',exact:true}).click();await expect(page.locator('.route-point')).toHaveCount(4);
 const line=page.locator(raw?'.retained-gps-edge':'.verified-road-edge');await expect(line).toHaveCount(1);
 await page.getByRole('button',{name:'Undo',exact:true}).click();await expect(page.locator('.gps-route-track')).toHaveCount(1);
 await page.getByRole('button',{name:'Redo',exact:true}).click();await expect(line).toHaveCount(1);
 await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();await expect.poll(()=>JSON.parse(state.card().data).items.length).toBe(4);expect(JSON.parse(state.card().data).sources??[]).toEqual([]);
 expect(state.card().data).not.toContain('originSourceIndex');expect(state.card().data).not.toContain('gpsToNext');expect(state.card().data).not.toContain('vehicleId');
 await page.reload();await page.getByRole('treeitem',{name:'Змішаний маршрут',exact:true}).click();await expect(line).toHaveCount(1);
 await page.getByRole('treeitem',{name:/Проміжна точка 2/}).click();await expect(page.locator('.road-route')).toHaveCount(2);await page.waitForTimeout(500);const marker=await page.locator('.route-point').nth(1).boundingBox();
 await page.mouse.move(marker.x+12,marker.y+12);await page.mouse.down();await page.mouse.move(marker.x+50,marker.y+40,{steps:5});await page.mouse.up();
 await expect(line).toHaveCount(0);await expect(page.locator('.road-route')).toHaveCount(1);
 await page.getByRole('button',{name:'Undo',exact:true}).click();await expect(line).toHaveCount(1);
 await page.getByRole('treeitem',{name:/Проміжна точка 2/}).click();await page.getByRole('button',{name:'Видалити вибрану частину',exact:true}).click();await expect(line).toHaveCount(0);await expect(page.locator('.route-point')).toHaveCount(3);await expect(page.locator('.road-route')).toHaveCount(1);
 await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();await expect.poll(()=>(JSON.parse(state.card().data).items??JSON.parse(state.card().data)).length).toBe(3);expect(JSON.parse(state.card().data).sources??[]).toEqual([]);
});

 test('unroutable interior GPS points remain editable after archive removal',async({page})=>{
 const middle={time:'2026-11-28T10:05:00',latitude:50.455,longitude:30.529,speed:10};
 const track={...source,tracks:[[source.tracks[0][0],middle,source.tracks[0][1]]]};
 const state=await setup(page,true,track);
 await page.route('**/api/routing/optimize-track',r=>r.fulfill({json:{points:[{latLng:{lat:50.45,lng:30.52},gpsToNext:{sourceIndex:0,segmentIndex:0,fromIndex:0,toIndex:2}},{latLng:{lat:50.46,lng:30.53}}],originalPoints:3,rawSections:1}}));
 await page.getByRole('treeitem',{name:/2\. GPS/}).first().click();await page.getByRole('button',{name:'Обробка GPS-треку',exact:true}).click();
 await page.getByRole('button',{name:'Перетворити на опорні точки',exact:true}).click();
 await expect(page.locator('.route-point')).toHaveCount(5);await expect(page.locator('.retained-gps-edge')).toHaveCount(2);
 await page.getByRole('button',{name:'Зберегти маршрут',exact:true}).click();
 await expect.poll(()=>JSON.parse(state.card().data).sources).toEqual([]);
 expect(JSON.parse(state.card().data).items[2].latLng).toEqual({lat:middle.latitude,lng:middle.longitude});
 await page.reload();await page.getByRole('treeitem',{name:'Змішаний маршрут',exact:true}).click();
 await expect(page.locator('.route-point')).toHaveCount(5);
 await page.getByRole('treeitem',{name:/Проміжна точка 3/}).click();await page.getByRole('button',{name:'Видалити вибрану частину',exact:true}).click();
 await expect(page.locator('.retained-gps-edge')).toHaveCount(0);await expect(page.locator('.route-point')).toHaveCount(4);
 });

 test('unconverted GPS stays visible when another track is converted',async({page})=>{
 await setup(page);
 await page.route('**/api/saved-routes/1',r=>r.fulfill({json:{id:1,name:'Змішаний маршрут',version:'1',data:JSON.stringify({kind:'composed-route',sources:[source,{...source,source:{...source.source,vehicleId:136}}],items:[{latLng:null,trackIndex:0},{latLng:null,trackIndex:1}]})}}));
 await page.reload();await page.getByRole('treeitem',{name:'Змішаний маршрут',exact:true}).click();
 await page.route('**/api/routing/optimize-track',r=>r.fulfill({json:{points:[{latLng:{lat:50.45,lng:30.52}},{latLng:{lat:50.46,lng:30.53}}],originalPoints:2,rawSections:0}}));
 await page.getByRole('treeitem',{name:/1\. GPS/}).first().click();await page.getByRole('button',{name:'Обробка GPS-треку',exact:true}).click();
 await page.getByRole('button',{name:'Перетворити на опорні точки',exact:true}).click();
 await expect(page.locator('.gps-route-track')).toHaveCount(1);
 await page.getByRole('treeitem',{name:/3\. GPS/}).first().click();
 await expect(page.getByRole('checkbox',{name:/Оригінал|оригінальний GPS/})).toHaveCount(0);
 });
