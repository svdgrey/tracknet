import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';

test('legacy vehicle list and groups enforce visibility on every API and refresh', async ({ page, context, browser }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME || !process.env.TRACKNET_LOGIN_PASSWORD, 'Run scripts/Test-Login.ps1.');
  test.setTimeout(120000);
  const name = `vehicles-${randomUUID().replaceAll('-', '').slice(0, 12)}`;
  const password = randomUUID() + 'Aa1!';
  const member = await browser.newContext({ baseURL: 'http://localhost:4200' });
  const memberPage = await member.newPage();
  let id, groupId;
  async function login(target, username, secret) {
    await target.goto('/');
    await target.locator('#username').fill(username);
    await target.locator('#password').fill(secret);
    await target.locator('input[type=submit]').click();
    await expect(target).toHaveURL('http://localhost:4200/');
  }
  async function mutate(method, path, data) {
    await context.request.get('/api/auth/csrf');
    const token = (await context.cookies()).find(c => c.name === 'XSRF-TOKEN').value;
    const response = await context.request.fetch(`/api/management/${path}`, { method, data, headers: { 'X-XSRF-TOKEN': decodeURIComponent(token) } });
    expect(response.ok(), await response.text()).toBeTruthy();
    return response.status() === 204 ? null : response.json();
  }
  try {
    await login(page, process.env.TRACKNET_LOGIN_USERNAME, process.env.TRACKNET_LOGIN_PASSWORD);
    const all = await (await context.request.get('/api/vehicles')).json();
    expect(all.length).toBeGreaterThan(1);
    expect(Object.keys(all[0]).sort()).toEqual(['id', 'name', 'module', 'type', 'brand', 'licenseNo', 'motorcade', 'dept', 'area'].sort());
    const groups = await (await context.request.get('/api/vehicle-groups')).json();
    let visibleGroup, expected;
    for (const group of groups) {
      const vehicles = await (await context.request.get(`/api/vehicle-groups/${group.id}/vehicles`)).json();
      if (vehicles.length > 0 && vehicles.length < all.length) { visibleGroup = group; expected = vehicles; break; }
    }
    expect(visibleGroup).toBeTruthy();
    const hiddenVehicle = all.find(v => !expected.some(visible => visible.id === v.id));
    const hiddenGroup = groups.find(g => g.id !== visibleGroup.id);
    expect(hiddenGroup).toBeTruthy();
    await page.goto('/vehicles');
    await expect(page.getByRole('heading', { name: 'Керування транспортом' })).toBeVisible();
    await expect(page.getByRole('table', { name: 'Транспорт', exact: true }).locator('tbody tr')).toHaveCount(all.length);
    await expect(page.getByRole('columnheader')).toHaveText(['Найменування ▴', 'Модуль', 'Тип', 'Марка авто', 'Держ. номер', 'Автоколона', 'Змінність', 'Район експлуатації']);
    await page.screenshot({ path: '.local/screenshots/vehicles-desktop.png', fullPage: true });
    await page.getByRole('searchbox').fill('no-such-vehicle-' + name);
    await expect(page.getByText('За вашим запитом нічого не знайдено.')).toBeVisible();
    await page.getByRole('searchbox').fill('');
    await page.getByRole('tab', { name: 'Групи транспорту', exact: true }).click();
    await page.getByRole('row').filter({ has: page.getByRole('cell', { name: visibleGroup.name, exact: true }) }).click();
    await page.getByRole('button', { name: 'Переглянути транспорт' }).click();
    await expect(page.getByRole('table', { name: 'Транспорт', exact: true }).locator('tbody tr')).toHaveCount(expected.length);
    await expect(page.getByRole('combobox', { name: 'Група транспорту' })).toHaveValue(String(visibleGroup.id));
    await page.getByRole('button', { name: 'Оновити', exact: true }).click();
    await expect(page.getByRole('table', { name: 'Транспорт', exact: true }).locator('tbody tr')).toHaveCount(expected.length);
    await expect(page.getByRole('combobox', { name: 'Група транспорту' })).toHaveValue(String(visibleGroup.id));
    await page.setViewportSize({ width: 375, height: 812 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
    await page.screenshot({ path: '.local/screenshots/vehicles-mobile.png', fullPage: true });

    const rights = { map: { view: false, edit: false, delete: false }, vehicles: { view: true, edit: false, delete: false }, users: { view: false, edit: false, delete: false } };
    groupId = (await mutate('PUT', 'groups/0', { name, vehiclePattern: '', rights })).id;
    const user = { username: name, firstname: 'Test', lastname: 'Visibility', email: '', enabled: true, groupId, vehicleGroupIds: [], password };
    id = (await mutate('PUT', 'users/0', user)).id;
    await login(memberPage, name, password);
    await memberPage.goto('/vehicles');
    await expect(memberPage.getByText('Немає доступного транспорту.', { exact: true })).toBeVisible();
    expect(await (await member.request.get('/api/vehicles')).json()).toEqual([]);
    expect((await (await member.request.get('/api/modules')).json()).items).toEqual([]);
    expect(await (await member.request.get('/api/vehicle-groups')).json()).toEqual([]);
    await mutate('PUT', `users/${id}`, { ...user, password: null, vehicleGroupIds: [visibleGroup.id] });
    expect((await member.request.get('/api/auth/me')).status()).toBe(401);
    await login(memberPage, name, password);
    const response = await member.request.get('/api/vehicles?userId=1');
    expect(response.headers()['cache-control']).toBe('no-store');
    expect((await response.json()).map(v => v.id).sort()).toEqual(expected.map(v => v.id).sort());
    expect(await (await member.request.get('/api/vehicle-groups')).json()).toEqual([visibleGroup]);
    expect((await member.request.get(`/api/vehicles/${hiddenVehicle.id}`)).status()).toBe(404);
    expect((await member.request.get('/api/vehicles/2147483647')).status()).toBe(404);
    expect((await member.request.get(`/api/vehicles/${expected[0].id}`)).status()).toBe(200);
    expect((await member.request.get(`/api/vehicle-groups/${hiddenGroup.id}/vehicles`)).status()).toBe(404);
    expect((await member.request.get(`/api/vehicles?groupId=${hiddenGroup.id}`)).status()).toBe(404);
    expect((await member.request.get('/api/vehicles?groupId=2147483647')).status()).toBe(404);
    await memberPage.goto('/vehicles');
    await expect(memberPage.getByRole('table', { name: 'Транспорт', exact: true }).locator('tbody tr')).toHaveCount(expected.length);
    await expect(memberPage.getByRole('button', { name: 'Редагувати', exact: true })).toHaveCount(0);
    expect((await member.request.get(`/api/vehicles/${expected[0].id}/edit`)).status()).toBe(403);
    rights.vehicles.edit = true;
    await mutate('PUT', `groups/${groupId}`, { name, vehiclePattern: '', rights });
    const editable = await (await member.request.get(`/api/vehicles/${expected[0].id}/edit`)).json();
    expect(editable.canManageAssignments).toBe(false);
    const moduleList = await (await member.request.get('/api/modules')).json();
    expect(moduleList.canManage).toBe(false);
    for (const module of moduleList.items) {
      expect(module.vehicles.length).toBeGreaterThan(0);
      for (const vehicle of module.vehicles) expect(expected.some(v => v.id === vehicle.id)).toBe(true);
    }
    expect((await member.request.get('/api/modules/0/edit')).status()).toBe(403);
    expect(editable.groups).toEqual([visibleGroup]);
    expect((await member.request.get(`/api/vehicles/${hiddenVehicle.id}/edit`)).status()).toBe(404);
    expect((await member.request.get(`/api/vehicle-groups/${hiddenGroup.id}/edit`)).status()).toBe(404);
    await member.request.get('/api/auth/csrf');
    const memberToken = (await member.cookies()).find(c => c.name === 'XSRF-TOKEN').value;
    const editHeaders = { 'X-XSRF-TOKEN': decodeURIComponent(memberToken) };
    expect((await member.request.put('/api/modules/0', { data: { data: { serialNo: 'forbidden', imei: null, vehicleId: null }, version: '' }, headers: editHeaders })).status()).toBe(403);
    expect((await member.request.put(`/api/vehicles/${hiddenVehicle.id}`, { data: { data: editable.data, version: editable.version }, headers: editHeaders })).status()).toBe(404);
    expect((await member.request.put(`/api/vehicles/${expected[0].id}`, { data: { data: { ...editable.data, groupIds: [hiddenGroup.id] }, version: editable.version }, headers: editHeaders })).status()).toBe(403);
    rights.vehicles.edit = false;
    await mutate('PUT', `groups/${groupId}`, { name, vehiclePattern: '', rights });
    expect((await member.request.put(`/api/vehicles/${expected[0].id}`, { data: { data: editable.data, version: editable.version }, headers: editHeaders })).status()).toBe(403);
    rights.vehicles.view = false;
    await mutate('PUT', `groups/${groupId}`, { name, vehiclePattern: '', rights });
    await memberPage.getByRole('button', { name: 'Оновити', exact: true }).click();
    await expect(memberPage.getByRole('alert')).toHaveText('Недостатньо прав для перегляду транспорту.');
    await expect(memberPage.getByRole('table')).toHaveCount(0);
    expect((await member.request.get(`/api/vehicles/${expected[0].id}`)).status()).toBe(403);
    expect((await member.request.get('/api/modules')).status()).toBe(403);
    rights.map.view = true;
    await mutate('PUT', `groups/${groupId}`, { name, vehiclePattern: '', rights });
    const map = await (await member.request.get('/api/monitoring')).json();
    expect(map.vehicles.map(v => v.id).sort()).toEqual(expected.map(v => v.id).sort());
    expect(map.groups).toEqual([visibleGroup]);
    const globalZones = await (await context.request.get('/api/geozones')).json();
    expect(map.geozones.map(g => g.id).sort()).toEqual(globalZones.map(g => g.id).sort());
    expect(map.memberships.every(m => m.groupId === visibleGroup.id)).toBe(true);
    expect((await member.request.get('/api/monitoring/config')).status()).toBe(200);
    const zoneDraft = await (await member.request.get('/api/geozones/0')).json();
    expect((await member.request.get('/api/geozones')).status()).toBe(200);
    expect((await member.request.put('/api/geozones/0', { data: zoneDraft, headers: editHeaders })).status()).toBe(403);
    expect((await member.request.delete('/api/geozones/1', { headers: editHeaders })).status()).toBe(403);
    rights.map.edit = true;
    await mutate('PUT', `groups/${groupId}`, { name, vehiclePattern: '', rights });
    const zoneCreated = await member.request.put('/api/geozones/0', { data: { ...zoneDraft, name }, headers: editHeaders });
    expect(zoneCreated.status()).toBe(200);
    const zoneId = (await zoneCreated.json()).id;
    await memberPage.route('https://tile.openstreetmap.org/**', route => route.fulfill({ status: 204 }));
    await memberPage.goto('/geozones');
    await memberPage.locator('.zone-list button').filter({ hasText: name }).click();
    await expect(memberPage.locator('#zone-name')).toHaveValue(name);
    await memberPage.locator('#zone-name').fill(name + '-denied');
    rights.map.edit = false;
    await mutate('PUT', `groups/${groupId}`, { name, vehiclePattern: '', rights });
    await memberPage.getByRole('button', { name: 'Зберегти геозону' }).click();
    await expect(memberPage.getByRole('alert')).toHaveText('Недостатньо прав для геозон.');
    await expect(memberPage.locator('#zone-name')).toHaveCount(0);
    const zoneUnchanged = await (await member.request.get(`/api/geozones/${zoneId}`)).json();
    expect(zoneUnchanged.name).toBe(name);
    rights.map.delete = true;
    await mutate('PUT', `groups/${groupId}`, { name, vehiclePattern: '', rights });
    expect((await member.request.put(`/api/geozones/${zoneId}`, { data: zoneUnchanged, headers: editHeaders })).status()).toBe(403);
    expect((await member.request.delete(`/api/geozones/${zoneId}`, { headers: { ...editHeaders, 'If-Match': zoneUnchanged.version } })).status()).toBe(204);
    rights.map.delete = false;
    await mutate('PUT', `groups/${groupId}`, { name, vehiclePattern: '', rights });
    const routeDraft = await (await member.request.get('/api/saved-routes/0')).json();
    expect((await member.request.get('/api/saved-routes')).status()).toBe(200);
    expect((await member.request.put('/api/saved-routes/0', { data: routeDraft, headers: editHeaders })).status()).toBe(403);
    expect((await member.request.delete('/api/saved-routes/1', { headers: editHeaders })).status()).toBe(403);
    rights.map.edit = true;
    await mutate('PUT', `groups/${groupId}`, { name, vehiclePattern: '', rights });
    const routeCreated = await member.request.put('/api/saved-routes/0', { data: { ...routeDraft, name }, headers: editHeaders });
    expect(routeCreated.status()).toBe(200);
    const routeId = (await routeCreated.json()).id;
    await memberPage.route('https://tile.openstreetmap.org/**', route => route.fulfill({ status: 204 }));
    await memberPage.goto('/saved-routes');
    await memberPage.locator('.zone-list button').filter({ hasText: name }).click();
    await expect(memberPage.locator('#zone-name')).toHaveValue(name);
    await memberPage.locator('#zone-name').fill(name + '-denied');
    rights.map.edit = false;
    await mutate('PUT', `groups/${groupId}`, { name, vehiclePattern: '', rights });
    await memberPage.getByRole('button', { name: 'Зберегти маршрут' }).click();
    await expect(memberPage.getByRole('alert')).toHaveText('Недостатньо прав для маршрутів.');
    await expect(memberPage.locator('#zone-name')).toHaveCount(0);
    const routeUnchanged = await (await member.request.get(`/api/saved-routes/${routeId}`)).json();
    expect(routeUnchanged.name).toBe(name);
    await memberPage.route('**/api/geocoding/search', route => route.fulfill({ json: [{ name: 'Хрещатик, Київ', lat: 50.45, lng: 30.52 }] }));
    await memberPage.goto('/saved-routes');
    await memberPage.locator('.zone-list button').filter({ hasText: name }).click();
    await expect(memberPage.locator('#zone-name')).toHaveValue(name);
    await memberPage.locator('#address-query').fill('Хрещатик');
    await memberPage.locator('#address-query').press('Enter');
    await expect(memberPage.getByRole('button', { name: 'Показати на карті', exact: true })).toBeVisible();
    await expect(memberPage.getByRole('button', { name: 'Додати точку', exact: true })).toHaveCount(0);
    await memberPage.getByRole('button', { name: 'Показати на карті', exact: true }).click();
    await expect(memberPage.locator('.route-point')).toHaveCount(0);
    rights.map.delete = true;
    await mutate('PUT', `groups/${groupId}`, { name, vehiclePattern: '', rights });
    expect((await member.request.put(`/api/saved-routes/${routeId}`, { data: routeUnchanged, headers: editHeaders })).status()).toBe(403);
    expect((await member.request.delete(`/api/saved-routes/${routeId}`, { headers: { ...editHeaders, 'If-Match': routeUnchanged.version } })).status()).toBe(204);
    expect((await member.request.get(`/api/monitoring/vehicles/${hiddenVehicle.id}/history?from=2001-12-15&to=2001-12-15`)).status()).toBe(404);
    expect((await member.request.get(`/api/monitoring/vehicles/${hiddenVehicle.id}/geozone-history?from=2001-12-15&to=2001-12-15`)).status()).toBe(404);
    for (const format of ['json', 'xlsx']) {
      expect((await member.request.get(`/api/reports/geozones?from=2001-12-15&to=2001-12-15&vehicles=${hiddenVehicle.id}&zones=2&format=${format}`)).status()).toBe(404);
      expect((await member.request.get(`/api/reports/geozones?from=2001-12-15&to=2001-12-15&vehicles=${expected[0].id}&zones=2&format=${format}`)).status()).toBe(200);
    }
    expect((await member.request.get(`/api/monitoring/vehicles/${expected[0].id}/geozone-history?from=2001-12-15&to=2001-12-15`)).status()).toBe(200);
    expect((await member.request.get(`/api/monitoring/vehicles/${expected[0].id}/history?from=2001-12-15&to=2001-12-15`)).status()).toBe(200);
    rights.map.view = false;
    await mutate('PUT', `groups/${groupId}`, { name, vehiclePattern: '', rights });
    expect((await member.request.get('/api/monitoring')).status()).toBe(403);
    expect((await member.request.get('/api/geozones')).status()).toBe(403);
    expect((await member.request.get('/api/saved-routes')).status()).toBe(403);
    expect((await member.request.post('/api/geocoding/search', { data: { query: 'Київ' }, headers: editHeaders })).status()).toBe(403);
    expect((await member.request.get(`/api/monitoring/vehicles/${expected[0].id}/history?from=2001-12-15&to=2001-12-15`)).status()).toBe(403);
    expect((await member.request.get(`/api/monitoring/vehicles/${expected[0].id}/geozone-history?from=2001-12-15&to=2001-12-15`)).status()).toBe(403);
    for (const format of ['json', 'xlsx']) expect((await member.request.get(`/api/reports/geozones?from=2001-12-15&to=2001-12-15&vehicles=${expected[0].id}&zones=2&format=${format}`)).status()).toBe(403);
  } finally {
    const zones = await context.request.get('/api/geozones');
    if (zones.ok()) for (const zone of (await zones.json()).filter(g => g.name === name || g.name === name + '-denied')) {
      const card = await (await context.request.get(`/api/geozones/${zone.id}`)).json();
      await context.request.get('/api/auth/csrf');
      const token = (await context.cookies()).find(c => c.name === 'XSRF-TOKEN').value;
      await context.request.delete(`/api/geozones/${zone.id}`, { headers: { 'X-XSRF-TOKEN': decodeURIComponent(token), 'If-Match': card.version } });
    }
    const savedRoutes = await context.request.get('/api/saved-routes');
    if (savedRoutes.ok()) for (const route of (await savedRoutes.json()).filter(g => g.name === name || g.name === name + '-denied')) {
      const card = await (await context.request.get(`/api/saved-routes/${route.id}`)).json();
      await context.request.get('/api/auth/csrf');
      const token = (await context.cookies()).find(c => c.name === 'XSRF-TOKEN').value;
      await context.request.delete(`/api/saved-routes/${route.id}`, { headers: { 'X-XSRF-TOKEN': decodeURIComponent(token), 'If-Match': card.version } });
    }
    // Clean up only this test's uniquely named profile and group, even after a partial create.
    const response = await context.request.get('/api/management/users');
    if (response.ok()) for (const user of (await response.json()).filter(u => u.username === name)) await mutate('DELETE', `users/${user.id}`);
    const options = await context.request.get('/api/management/options');
    if (options.ok()) for (const group of (await options.json()).groups.filter(g => g.name === name)) await mutate('DELETE', `groups/${group.id}`);
    await member.close();
  }
});
