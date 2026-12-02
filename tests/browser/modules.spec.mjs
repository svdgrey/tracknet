import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';

test('manage GPS modules, assign transport, reject stale saves and occupied deletion', async ({ page, context }) => {
  test.skip(!process.env.TRACKNET_EDIT_VEHICLE_ID || !process.env.TRACKNET_LOGIN_USERNAME, 'Run scripts/Test-Login.ps1.');
  const name = `module-browser-${randomUUID().slice(0, 12)}`, vehicle = process.env.TRACKNET_EDIT_VEHICLE_ID;
  let id;
  const headers = async () => {
    await context.request.get('/api/auth/csrf');
    return { 'X-XSRF-TOKEN': decodeURIComponent((await context.cookies()).find(c => c.name === 'XSRF-TOKEN').value) };
  };
  const save = async (moduleId, value) => context.request.put(`/api/modules/${moduleId}`, { data: value, headers: await headers() });
  await page.goto('/');
  await page.locator('#username').fill(process.env.TRACKNET_LOGIN_USERNAME);
  await page.locator('#password').fill(process.env.TRACKNET_LOGIN_PASSWORD);
  await page.locator('input[type=submit]').click();
  await expect(page).toHaveURL('http://localhost:4200/monitoring');
  try {
    await page.getByRole('link', { name: 'GPS-модулі' }).click();
    await expect(page.getByRole('heading', { name: 'Керування GPS-модулями' })).toBeVisible();
    await expect(page.getByRole('table').locator('tbody tr')).toHaveCount(56);
    await page.getByRole('button', { name: 'Додати', exact: true }).click();
    const draft = await (await context.request.get('/api/modules/0/edit')).json();
    expect((await context.request.put('/api/modules/0', { data: { data: { serialNo: name, imei: null, vehicleId: null }, version: draft.version } })).status()).toBe(400);
    await page.locator('#serialNo').fill(name);
    await page.locator('#vehicleId').selectOption(vehicle);
    const response = page.waitForResponse(r => r.url().endsWith('/api/modules/0') && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Зберегти', exact: true }).click();
    const created = await response; expect(created.status(), await created.text()).toBe(200); id = (await created.json()).id;
    await expect(page).toHaveURL('http://localhost:4200/modules');
    expect((await (await context.request.get(`/api/vehicles/${vehicle}/edit`)).json()).data.moduleId).toBe(id);
    await page.getByRole('searchbox').fill(name);
    await page.getByRole('cell', { name, exact: true }).click();
    await page.getByRole('button', { name: 'Видалити', exact: true }).click();
    const dialog = page.getByRole('dialog');
    await expect(dialog.getByRole('alert')).toContainText('зніміть призначення');
    await dialog.getByRole('button', { name: 'Скасувати' }).click();
    await page.getByRole('button', { name: 'Редагувати', exact: true }).click();
    const before = await (await context.request.get(`/api/modules/${id}/edit`)).json();
    await page.locator('#serialNo').fill(name + '-edited');
    await page.locator('#vehicleId').selectOption('');
    await page.screenshot({ path: '.local/screenshots/module-edit-desktop.png', fullPage: true });
    await page.setViewportSize({ width: 375, height: 812 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
    await page.screenshot({ path: '.local/screenshots/module-edit-mobile.png', fullPage: true });
    await page.getByRole('button', { name: 'Зберегти', exact: true }).click();
    await expect(page).toHaveURL('http://localhost:4200/modules');
    expect((await (await context.request.get(`/api/vehicles/${vehicle}/edit`)).json()).data.moduleId).toBeNull();
    expect((await save(id, before)).status()).toBe(409);
    const duplicate = await save(0, { data: { serialNo: (name + '-edited').toUpperCase(), imei: null, vehicleId: null }, version: draft.version });
    expect(duplicate.status()).toBe(409);
    await page.getByRole('searchbox').fill(name);
    await expect(page.getByRole('table').locator('tbody tr')).toHaveCount(1);
    await page.getByRole('cell', { name: name + '-edited', exact: true }).click();
    await page.screenshot({ path: '.local/screenshots/modules-mobile.png', fullPage: true });
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.screenshot({ path: '.local/screenshots/modules-desktop.png', fullPage: true });
    await page.getByRole('button', { name: 'Видалити', exact: true }).click();
    await expect(dialog).toContainText(name + '-edited');
    await dialog.getByRole('button', { name: 'Скасувати' }).click();
    expect((await context.request.get(`/api/modules/${id}/edit`)).status()).toBe(200);
    await page.getByRole('button', { name: 'Видалити', exact: true }).click();
    await dialog.getByRole('button', { name: 'Видалити', exact: true }).click();
    await expect(dialog).not.toBeVisible();
    expect((await context.request.get(`/api/modules/${id}/edit`)).status()).toBe(404);
  } finally {
    // Recover even if a create completed but its UI assertion failed.
    const list = await context.request.get('/api/modules');
    if (list.ok()) for (const row of (await list.json()).items.filter(m => m.serialNo?.startsWith(name))) {
      const card = await (await context.request.get(`/api/modules/${row.id}/edit`)).json();
      await save(row.id, { ...card, data: { ...card.data, vehicleId: null } });
      const deletion = await context.request.get(`/api/modules/${row.id}/deletion`);
      if (deletion.ok()) await context.request.delete(`/api/modules/${row.id}`, { headers: { ...await headers(), 'If-Match': (await deletion.json()).version } });
    }
  }
});
