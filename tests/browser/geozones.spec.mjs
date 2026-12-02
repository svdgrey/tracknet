import { test, expect } from '@playwright/test';
async function renameZone(page,name){
 await page.getByRole('button',{name:'Редагувати геозону',exact:true}).click();
 await page.locator('#new-zone-name').fill(name);
 await page.getByRole('dialog',{name:'Редагувати геозону'}).getByRole('button',{name:'Зберегти',exact:true}).click();
}

import { randomUUID } from 'node:crypto';

test('geozones draw holes, edit vertices, cancel, reject stale saves and delete safely', async ({ page, context }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME, 'Run scripts/Test-Login.ps1.');
  const name = 'zone-browser-' + randomUUID().slice(0, 10);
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
    await page.getByRole('link', { name: 'Геозони', exact: true }).click();
    await expect(page.locator('.zone-list .p-tree-node-leaf')).toHaveCount(2);
    await page.locator('.zone-list .p-tree-node-leaf > .p-tree-node-content').first().click();
    await expect(page.getByText('Контури: 0', { exact: true })).toBeVisible();
    await page.locator('.zone-list .p-tree-node-leaf > .p-tree-node-content').last().click();
    await expect(page.locator('.zone-map .leaflet-overlay-pane path')).not.toHaveCount(0);
    await page.getByRole('button', { name: 'Нова геозона' }).click();
    await page.locator('#new-zone-name').fill('Нова геозона');await page.getByRole('dialog',{name:'Нова геозона'}).getByRole('button',{name:'Додати',exact:true}).click();
    await expect(page.locator('.editing-zone')).toHaveText('Нова геозона');
    await expect(page.getByRole('button', { name: 'Зберегти' })).toBeEnabled();
    await renameZone(page,name);
    await page.locator('.leaflet-pm-icon-rectangle').click();
    const map = page.getByRole('region', { name: 'Карта геозон' });
    await map.click({ position: { x: 180, y: 140 } });
    await map.click({ position: { x: 500, y: 350 } });
    await expect(page.locator('.zone-map .leaflet-overlay-pane path')).toHaveCount(1);
    const created = page.waitForResponse(r => r.url().endsWith('/api/geozones/0') && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Зберегти' }).click();
    const result = await created; expect(result.status(), await result.text()).toBe(200); id = (await result.json()).id;
    await expect(page.locator('.zone-list .p-tree-node-leaf > .p-tree-node-content').filter({ hasText: name })).toBeVisible();
    const before = await (await context.request.get(`/api/geozones/${id}`)).json();
    expect(JSON.parse(before.shapes).features[0].geometry.coordinates).toHaveLength(1);
    expect((await context.request.put(`/api/geozones/${id}`, { data: before })).status()).toBe(400);
    await page.locator('.leaflet-pm-icon-edit').click();
    const handle = page.locator('.marker-icon:not(.marker-icon-middle)').first();
    await expect(handle).toBeVisible(); const box = await handle.boundingBox();
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2); await page.mouse.down();
    await page.mouse.move(box.x + 25, box.y + 20, { steps: 5 }); await page.mouse.up();
    await expect(page.getByText('Є незбережені зміни', { exact: true })).toBeVisible();
    await page.locator('.marker-icon-middle').first().click();
    await expect(page.locator('.marker-icon:not(.marker-icon-middle)')).toHaveCount(5);
    await renameZone(page,name + '-edited');
    await page.screenshot({ path: '.local/screenshots/geozones-desktop.png', fullPage: true });
    await page.setViewportSize({ width: 375, height: 812 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
    await page.screenshot({ path: '.local/screenshots/geozones-mobile.png', fullPage: true });
    await page.getByRole('button', { name: 'Зберегти' }).click();
    await expect(page.getByText('Є незбережені зміни', { exact: true })).toHaveCount(0);
    const after = await (await context.request.get(`/api/geozones/${id}`)).json();
    expect(after.name).toBe(name + '-edited'); expect(after.shapes).not.toBe(before.shapes);
    expect((await context.request.put(`/api/geozones/${id}`, { data: before, headers: await headers() })).status()).toBe(409);
    expect((await context.request.delete(`/api/geozones/${id}`, { headers: { ...await headers(), 'If-Match': before.version } })).status()).toBe(409);
    await renameZone(page,'discard this');
    page.once('dialog', dialog => dialog.accept());
    await page.getByRole('button', { name: 'Скасувати', exact: true }).click();
    await expect(page.locator('.editing-zone')).toHaveText(name + '-edited');
    await page.getByRole('button', { name: 'Видалити геозону' }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Ні', exact: true }).click();
    expect((await context.request.get(`/api/geozones/${id}`)).status()).toBe(200);
    await page.getByRole('button', { name: 'Видалити геозону' }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Так', exact: true }).click();
    await expect(page.getByRole('dialog')).not.toBeVisible();
    expect((await context.request.get(`/api/geozones/${id}`)).status()).toBe(404);
  } finally {
    page.on('dialog', dialog => dialog.accept());
    const list = await context.request.get('/api/geozones');
    if (list.ok()) for (const row of (await list.json()).filter(g => g.id === id || g.name.startsWith(name))) {
      const card = await (await context.request.get(`/api/geozones/${row.id}`)).json();
      await context.request.delete(`/api/geozones/${row.id}`, { headers: { ...await headers(), 'If-Match': card.version } });
    }
  }
});

test('geozone tree selects zones and exposes map drawing tools only with edit rights',async({page})=>{
 let edit=true;
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'tester',rights:{map:{view:true,edit,delete:edit}}}}));
 await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/geozones',r=>r.fulfill({json:[{id:1,name:'Центр'},{id:2,name:''}]}));
 let stored={id:1,name:'Центр',version:'1',shapes:JSON.stringify({type:'FeatureCollection',features:[]})};
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
 await page.route('**/api/geozones/1',r=>{if(r.request().method()==='PUT'){const body=r.request().postDataJSON();expect(body.version).toBe(stored.version);stored={...stored,...body,version:String(Number(stored.version)+1)};return r.fulfill({json:{id:1}});}return r.fulfill({json:stored});});
 await page.goto('/geozones');await expect(page.getByRole('tree',{name:'Геозони',exact:true})).toBeVisible();
 const splitter=page.getByRole('separator',{name:'Ширина панелі геозон'}),aside=page.getByRole('complementary',{name:'Список геозон'});
 await expect(page.locator('app-geozones .layout-content')).toHaveCSS('padding','0px');await expect(aside).toHaveCSS('padding','0px');
 const before=await aside.boundingBox(),bar=await splitter.boundingBox();await page.mouse.move(bar.x+2,bar.y+60);await page.mouse.down();await page.mouse.move(bar.x+82,bar.y+60);await page.mouse.up();
 await expect.poll(async()=>(await aside.boundingBox()).width).toBeGreaterThan(before.width+70);
 const saved=await splitter.getAttribute('aria-valuenow');await page.reload();await expect(splitter).toHaveAttribute('aria-valuenow',saved);
 await splitter.focus();await splitter.press('ArrowLeft');const keyed=String(Number(saved)-2);await expect(splitter).toHaveAttribute('aria-valuenow',keyed);await page.reload();await expect(splitter).toHaveAttribute('aria-valuenow',keyed);
 await expect(page.getByRole('treeitem',{name:'[Без назви]',exact:true})).toBeVisible();await page.getByRole('treeitem',{name:'Центр',exact:true}).click();
 await expect(page.locator('.editing-zone')).toHaveText('Центр');
 await expect(page.getByRole('treeitem',{name:'Центр',exact:true})).toHaveAttribute('aria-selected','true');
 await page.getByRole('treeitem',{name:'Центр',exact:true}).click();
 await expect(page.getByRole('treeitem',{name:'Центр',exact:true})).toHaveAttribute('aria-selected','true');
 const search=page.getByRole('searchbox',{name:'Пошук геозон'});await search.fill('Центр');
 await expect(page.getByRole('treeitem',{name:'[Без назви]',exact:true})).toHaveCount(0);await search.fill('');
 await expect(page.getByRole('treeitem',{name:'[Без назви]',exact:true})).toBeVisible();
 await page.getByRole('toolbar',{name:'Геозони',exact:true}).getByRole('button',{name:'Видалити геозону',exact:true}).click();
 const confirmation=page.getByRole('dialog',{name:'Підтвердження'});
 await expect(confirmation).toContainText('Центр');await expect(confirmation).toContainText('неможливо скасувати через Undo');
 await confirmation.getByRole('button',{name:'Ні',exact:true}).click();await expect(confirmation).not.toBeVisible();
 await expect(page.locator('.editing-zone')).toHaveText('Центр');
 await expect(page.locator('.leaflet-pm-icon-text')).toHaveCount(0);
 const map=page.getByRole('region',{name:'Карта геозон'});await page.locator('.leaflet-pm-icon-rectangle').click();
 await map.click({position:{x:300,y:240}});await map.click({position:{x:500,y:400}});await expect(page.locator('.zone-map .leaflet-overlay-pane path')).toHaveCount(1);await page.locator('.leaflet-pm-icon-edit').click();await expect(page.locator('.marker-icon:not(.marker-icon-middle)')).toHaveCount(4);
 const vertex=page.locator('.marker-icon:not(.marker-icon-middle)').first(),pos=await vertex.boundingBox();await page.mouse.move(pos.x+pos.width/2,pos.y+pos.height/2);await page.mouse.down();await page.mouse.move(pos.x+30,pos.y+25,{steps:5});await page.mouse.up();
 await page.getByRole('button',{name:'Зберегти',exact:true}).click();await expect.poll(()=>JSON.parse(stored.shapes).features.length).toBe(1);await expect(page.getByText('Є незбережені зміни',{exact:true})).toHaveCount(0);
 await page.locator('.leaflet-pm-icon-delete').click();await page.locator('.zone-map .leaflet-overlay-pane path').first().click();await expect(page.locator('.marker-icon:not(.marker-icon-middle)')).toHaveCount(0);
 const paths=page.locator('.zone-map .leaflet-overlay-pane path');
 await expect(paths).toHaveCount(0);await page.locator('.edit-actions').getByText('Undo',{exact:true}).click();await expect(paths).toHaveCount(1);
 await page.locator('.edit-actions').getByText('Redo',{exact:true}).click();await expect(paths).toHaveCount(0);
 await page.locator('.edit-actions').getByText('Скасувати',{exact:true}).click();await expect(paths).toHaveCount(1);await expect(page.locator('.edit-actions')).toHaveCount(0);await expect(page.getByText('Є незбережені зміни',{exact:true})).toHaveCount(0);
 await page.locator('.leaflet-pm-icon-edit').click();const corner=page.locator('.marker-icon:not(.marker-icon-middle)');await corner.first().click({button:'right'});await expect(corner).toHaveCount(3);
 await page.locator('.edit-actions').getByRole('button',{name:'Undo',exact:true}).click();await expect(corner).toHaveCount(4);await page.locator('.edit-actions').getByRole('button',{name:'Redo',exact:true}).click();await expect(corner).toHaveCount(3);
 await page.locator('.edit-actions').getByRole('button',{name:'Undo',exact:true}).click();await corner.last().click({button:'right'});await expect(page.locator('.edit-actions').getByRole('button',{name:'Redo',exact:true})).toBeDisabled();
 await page.getByRole('button',{name:'Скасувати',exact:true}).click();await expect(paths).toHaveCount(1);
 await page.locator('.leaflet-pm-icon-delete').click();await paths.first().click();
 await page.getByRole('button',{name:'Зберегти',exact:true}).click();await expect.poll(()=>JSON.parse(stored.shapes).features.length).toBe(0);
 edit=false;page.on('dialog',d=>d.accept());await page.reload();await page.getByRole('treeitem',{name:'Центр',exact:true}).click();await expect(page.locator('.leaflet-pm-toolbar')).toHaveCount(0);await expect(page.getByRole('button',{name:'Редагувати геозону',exact:true})).toHaveCount(0);
 await page.setViewportSize({width:375,height:812});expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
});

test('contour color persists, supports undo redo and is used by monitoring',async({page})=>{
 let card={id:1,name:'Кольорова',version:'1',shapes:JSON.stringify({type:'FeatureCollection',features:[{type:'Feature',properties:{},geometry:{type:'Polygon',coordinates:[[[30.5,50.4],[30.6,50.4],[30.6,50.5],[30.5,50.5],[30.5,50.4]]]}}]})};
 const initial=JSON.parse(card.shapes);const second=structuredClone(initial.features[0]);
 second.geometry.coordinates=second.geometry.coordinates.map(ring=>ring.map(([lng,lat])=>[lng+0.2,lat]));
 initial.features.push(second);card.shapes=JSON.stringify(initial);
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'tester',rights:{map:{view:true,edit:true}}}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/geozones',r=>r.fulfill({json:[{id:1,name:card.name}]}));
 await page.route('**/api/geozones/1',r=>{if(r.request().method()==='PUT'){card={...card,...r.request().postDataJSON(),version:'2'};return r.fulfill({json:{id:1}});}return r.fulfill({json:card});});
 await page.route('**/api/monitoring',r=>r.fulfill({json:{vehicles:[],groups:[],memberships:[],geozones:[card]}}));
 await page.goto('/geozones');await page.getByRole('treeitem',{name:card.name,exact:true}).click();
 const actions=page.getByRole('group',{name:'Дії редактора геозон'});
 await expect(actions).toHaveCount(0);
 await renameZone(page,'Тимчасова назва');
 await expect(actions.getByRole('button',{name:'Скасувати',exact:true})).toBeEnabled();
 await expect(actions.getByRole('button',{name:'Зберегти',exact:true})).toBeEnabled();
 await renameZone(page,card.name);
 await expect(actions.getByRole('button',{name:'Скасувати',exact:true})).toBeDisabled();
 await expect(actions.getByRole('button',{name:'Зберегти',exact:true})).toBeDisabled();
 await actions.getByRole('button',{name:'Undo',exact:true}).click();
 await actions.getByRole('button',{name:'Скасувати',exact:true}).click();

 await expect(actions).toHaveCount(0);
 await page.getByRole('button',{name:'Редагувати геозону',exact:true}).click();
 const renameDialog=page.getByRole('dialog',{name:'Редагувати геозону'});
 await expect(page.locator('#new-zone-name')).toHaveValue(card.name);
 await page.locator('#new-zone-name').fill('Не зберігати');await renameDialog.getByRole('button',{name:'Скасувати',exact:true}).click();
 await expect(page.locator('.editing-zone')).toHaveText(card.name);
 await page.getByRole('button',{name:'Редагувати геозону',exact:true}).click();await page.locator('#new-zone-name').fill('Нова назва');
 await renameDialog.getByRole('button',{name:'Зберегти',exact:true}).click();await expect(page.locator('.editing-zone')).toHaveText('Нова назва');
 await actions.getByRole('button',{name:'Undo',exact:true}).click();await expect(page.locator('.editing-zone')).toHaveText(card.name);
 await actions.getByRole('button',{name:'Redo',exact:true}).click();await expect(page.locator('.editing-zone')).toHaveText('Нова назва');
 await actions.getByRole('button',{name:'Скасувати',exact:true}).click();await expect(page.locator('.editing-zone')).toHaveText(card.name);
 const path=page.locator('.zone-map .leaflet-overlay-pane path').first();await expect(page.getByRole('button',{name:'Колір контуру',exact:true})).toHaveAttribute('aria-disabled','false');await page.getByRole('button',{name:'Колір контуру',exact:true}).click();
 await page.locator('.p-colorpicker-hue').click({position:{x:8,y:45}});await expect(page.getByRole('textbox',{name:'HEX кольору'})).not.toHaveValue('3388ff');const hue=await page.getByRole('textbox',{name:'HEX кольору'}).inputValue();await page.locator('.p-colorpicker-color-selector').click({position:{x:110,y:35}});await expect(page.getByRole('textbox',{name:'HEX кольору'})).not.toHaveValue(hue);
 const picker=page.getByRole('dialog',{name:'Колір вибраного контуру'});
 const picked=await page.getByRole('textbox',{name:'HEX кольору'}).inputValue();expect(picked).toMatch(/^[0-9a-f]{6}$/i);expect(picked).not.toBe('3388ff');await expect(path).toHaveAttribute('stroke','#'+picked);
 await expect(actions.getByRole('button',{name:'Undo',exact:true})).toBeDisabled();
 await picker.getByRole('button',{name:'Скасувати',exact:true}).click();await expect(path).toHaveAttribute('stroke','#3388ff');
 await expect(actions).toHaveCount(0);
 await page.getByRole('button',{name:'Колір контуру',exact:true}).click();
 await page.getByRole('textbox',{name:'HEX кольору'}).fill(picked);
 await page.getByRole('textbox',{name:'HEX кольору'}).fill('aabbcc');
 await page.getByRole('textbox',{name:'HEX кольору'}).fill('e63946');await expect(path).toHaveAttribute('stroke','#e63946');
 await expect(actions.getByRole('button',{name:'Зберегти',exact:true})).toBeDisabled();
 await picker.getByRole('button',{name:'Зберегти',exact:true}).click();await expect(picker).toHaveCount(0);
 await actions.getByRole('button',{name:'Undo',exact:true}).click();await expect(path).toHaveAttribute('stroke','#3388ff');
 await expect(actions.getByRole('button',{name:'Undo',exact:true})).toBeDisabled();
 await actions.getByRole('button',{name:'Redo',exact:true}).click();await expect(path).toHaveAttribute('stroke','#e63946');
 await page.getByRole('button',{name:'Колір контуру',exact:true}).click();await page.getByRole('textbox',{name:'HEX кольору'}).fill('112233');
 await picker.getByRole('button',{name:'Скасувати',exact:true}).click();await expect(path).toHaveAttribute('stroke','#e63946');
 await actions.getByRole('button',{name:'Зберегти',exact:true}).click();await expect.poll(()=>JSON.parse(card.shapes).features[0].properties.color).toBe('#e63946');expect(JSON.parse(card.shapes).features[1].properties.color).toBeUndefined();await page.reload();await page.getByRole('treeitem',{name:card.name,exact:true}).click();await expect(path).toHaveAttribute('stroke','#e63946');
 await page.goto('/monitoring');await expect(page.locator('.monitoring-geozone').first()).toHaveAttribute('stroke','#e63946');await expect(page.locator('.monitoring-geozone').first()).toHaveAttribute('fill','#e63946');
 await page.goto('/geozones');await page.getByRole('treeitem',{name:card.name,exact:true}).click();
 await page.getByRole('button',{name:'Редагувати геозону',exact:true}).click();
 const properties=page.getByRole('dialog',{name:'Редагувати геозону'});
 const min=properties.getByRole('spinbutton',{name:'Мінімальний зум карти'}),max=properties.getByRole('spinbutton',{name:'Максимальний зум карти'});
 await expect(min).toHaveValue('');await expect(max).toHaveValue('');
 await min.fill('13');await max.fill('12');await expect(properties.getByRole('button',{name:'Зберегти',exact:true})).toBeDisabled();
 await min.fill('12');await properties.getByRole('button',{name:'Зберегти',exact:true}).click();
 await expect(page.locator('.zone-map .leaflet-overlay-pane path')).toHaveCount(2);
 await actions.getByRole('button',{name:'Undo',exact:true}).click();await page.getByRole('button',{name:'Редагувати геозону',exact:true}).click();await expect(min).toHaveValue('');await properties.getByRole('button',{name:'Скасувати',exact:true}).click();
 await actions.getByRole('button',{name:'Redo',exact:true}).click();await actions.getByRole('button',{name:'Зберегти',exact:true}).click();
 await expect.poll(()=>JSON.parse(card.shapes).visibility).toEqual({minZoom:12,maxZoom:12});
 await page.goto('/monitoring');await expect(page.locator('.monitoring-geozone')).toHaveCount(0);
 await page.locator('.leaflet-control-zoom-in').click();await expect(page.locator('.monitoring-geozone')).toHaveCount(2);
 await page.locator('.leaflet-control-zoom-in').click();await expect(page.locator('.monitoring-geozone')).toHaveCount(0);
 await page.locator('.leaflet-control-zoom-out').click();await expect(page.locator('.monitoring-geozone')).toHaveCount(2);
 await page.goto('/geozones');await page.getByRole('treeitem',{name:card.name,exact:true}).click();await page.getByRole('button',{name:'Редагувати геозону',exact:true}).click();
 await expect(min).toHaveValue('12');await expect(max).toHaveValue('12');await min.fill('');await max.fill('');await properties.getByRole('button',{name:'Зберегти',exact:true}).click();
 await actions.getByRole('button',{name:'Зберегти',exact:true}).click();await expect.poll(()=>JSON.parse(card.shapes).visibility??null).toBeNull();

});


test('new geozone appears in tree before saving and cancel removes the draft',async({page})=>{
 const empty=JSON.stringify({type:'FeatureCollection',features:[]});
 let saved=null;
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'tester',rights:{map:{view:true,edit:true,delete:true}}}}));
 await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
 await page.route('**/api/geozones',r=>r.fulfill({json:saved?[{id:3,name:saved.name}]:[]}));
 await page.route('**/api/geozones/0',r=>{
   if(r.request().method()==='PUT'){saved={...r.request().postDataJSON(),id:3,version:'1'};return r.fulfill({json:{id:3}});}
   return r.fulfill({json:{id:0,name:'Нова геозона',version:'',shapes:empty}});
 });
 await page.route('**/api/geozones/3',r=>r.fulfill({json:saved}));
 await page.goto('/geozones');
 await page.getByRole('button',{name:'Нова геозона',exact:true}).click();
 await page.locator('#new-zone-name').fill('Не створювати');
 await page.getByRole('dialog',{name:'Нова геозона'}).getByRole('button',{name:'Скасувати',exact:true}).click();
 await expect(page.getByRole('treeitem',{name:'Не створювати',exact:true})).toHaveCount(0);
 await page.getByRole('searchbox',{name:'Пошук геозон'}).fill('відсутня');
 await page.getByRole('button',{name:'Нова геозона',exact:true}).click();
 await expect(page.getByRole('dialog',{name:'Нова геозона'}).getByRole('button',{name:'Додати',exact:true})).toBeDisabled();
 await page.locator('#new-zone-name').fill('Нова геозона');await page.getByRole('dialog',{name:'Нова геозона'}).getByRole('button',{name:'Додати',exact:true}).click();
 await expect(page.getByRole('treeitem',{name:'Нова геозона',exact:true})).toHaveAttribute('aria-selected','true');
 await renameZone(page,'Тестова');
 await expect(page.locator('.editing-zone')).toHaveText('Тестова');
 await page.getByRole('treeitem',{name:'Тестова',exact:true}).click();await expect(page.locator('.editing-zone')).toHaveText('Тестова');
 await page.getByRole('group',{name:'Дії редактора геозон'}).getByRole('button',{name:'Скасувати',exact:true}).click();
 await expect(page.getByRole('treeitem',{name:'Тестова',exact:true})).toHaveCount(0);
 await page.getByRole('searchbox',{name:'Пошук геозон'}).fill('');
 await page.getByRole('button',{name:'Нова геозона',exact:true}).click();
 await expect(page.getByRole('dialog',{name:'Нова геозона'}).getByRole('button',{name:'Додати',exact:true})).toBeDisabled();
 await page.locator('#new-zone-name').fill('Нова геозона');await page.getByRole('dialog',{name:'Нова геозона'}).getByRole('button',{name:'Додати',exact:true}).click();
 await page.getByRole('group',{name:'Дії редактора геозон'}).getByRole('button',{name:'Зберегти',exact:true}).click();
 await expect(page.getByRole('treeitem',{name:'Нова геозона',exact:true})).toHaveCount(1);
 await expect(page.getByRole('treeitem',{name:'Нова геозона',exact:true})).toHaveAttribute('aria-selected','true');
 await expect(page.getByRole('button',{name:'Видалити геозону',exact:true})).toBeEnabled();
});


test('unsaved geozone guards tree and page navigation with save discard and cancel',async({page})=>{
 const shapes=JSON.stringify({type:'FeatureCollection',features:[]});
 let card={id:1,name:'Перша',version:'1',shapes},failSave=false;
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'tester',rights:{map:{view:true,edit:true}}}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
 await page.route('**/api/monitoring/config',r=>r.fulfill({json:{tileUrl:''}}));
 await page.route('**/api/monitoring',r=>r.fulfill({json:{vehicles:[],groups:[],memberships:[],geozones:[]}}));
 await page.route('**/api/geozones',r=>r.fulfill({json:[{id:1,name:card.name},{id:2,name:'Друга'}]}));
 await page.route('**/api/geozones/1',r=>{
  if(r.request().method()==='PUT'){
   if(failSave)return r.fulfill({status:500,json:{message:'Помилка збереження'}});
   card={...card,...r.request().postDataJSON(),version:'2'};return r.fulfill({json:{id:1}});
  }return r.fulfill({json:card});
 });
 await page.route('**/api/geozones/2',r=>r.fulfill({json:{id:2,name:'Друга',version:'1',shapes}}));
 await page.goto('/geozones');await page.getByRole('treeitem',{name:'Перша',exact:true}).click();
 await renameZone(page,'Зміна');await page.getByRole('treeitem',{name:'Друга',exact:true}).click();
 const warning=page.getByRole('dialog',{name:'Незбережені зміни'});
 await expect(warning).toBeVisible();await warning.getByRole('button',{name:'Скасувати перехід',exact:true}).click();
 await expect(page.locator('.editing-zone')).toHaveText('Зміна');await expect(page.getByRole('treeitem',{name:'Зміна',exact:true})).toHaveAttribute('aria-selected','true');
 await page.getByRole('treeitem',{name:'Друга',exact:true}).click();failSave=true;
 await warning.getByRole('button',{name:'Зберегти й перейти',exact:true}).click();await expect(warning.getByRole('alert')).toContainText('Помилка збереження');
 await expect(page.locator('.editing-zone')).toHaveText('Зміна');failSave=false;
 await warning.getByRole('button',{name:'Зберегти й перейти',exact:true}).click();await expect(page.locator('.editing-zone')).toHaveText('Друга');expect(card.name).toBe('Зміна');
 await renameZone(page,'Відкинути');await page.getByRole('treeitem',{name:'Зміна',exact:true}).click();
 await warning.getByRole('button',{name:'Відкинути зміни й перейти',exact:true}).click();await expect(page.locator('.editing-zone')).toHaveText('Зміна');
 await renameZone(page,'Перед переходом');await page.locator('.legacy-rail a[href="/monitoring"]').click();
 await expect(warning).toBeVisible();await warning.getByRole('button',{name:'Скасувати перехід',exact:true}).click();await expect(page).toHaveURL(/geozones$/);
 await page.locator('.legacy-rail a[href="/monitoring"]').click();await warning.getByRole('button',{name:'Зберегти й перейти',exact:true}).click();await expect(page).toHaveURL(/monitoring$/);expect(card.name).toBe('Перед переходом');
});
