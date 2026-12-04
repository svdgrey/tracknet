import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';

test('manage users and groups through TrackNet, enforce permissions and revoke sessions', async ({ page, context, browser }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME || !process.env.TRACKNET_LOGIN_PASSWORD, 'Run scripts/Test-Login.ps1 against the restored container.');
  test.setTimeout(180000);
  const suffix = randomUUID().replaceAll('-', '').slice(0, 12);
  const name = `test-${suffix}`;
  const renamed = `${name}-renamed`;
  const password = randomUUID() + 'Aa1!';
  const nextPassword = randomUUID() + 'Bb2!';
  let userId, groupId;
  const member = await browser.newContext({ baseURL: 'http://localhost:4200' });
  const memberPage = await member.newPage();
  async function login(target, username, secret) {
    await target.goto('/');
    await target.locator('#username').fill(username);
    await target.locator('#password').fill(secret);
    await target.locator('input[type=submit]').click();
    await expect(target).toHaveURL('http://localhost:4200/monitoring');
  }
  async function mutate(method, path, data) {
    await context.request.get('/api/auth/csrf');
    const token = (await context.cookies()).find(c => c.name === 'XSRF-TOKEN').value;
    return context.request.fetch(`/api/management/${path}`, { method, data, headers: { 'X-XSRF-TOKEN': decodeURIComponent(token) } });
  }
  async function success(response) { expect(response.ok(), await response.text()).toBeTruthy(); }
  try {
    await login(page, process.env.TRACKNET_LOGIN_USERNAME, process.env.TRACKNET_LOGIN_PASSWORD);
    await page.goto('/users');
    await expect(page.getByRole('heading', { name: 'Керування користувачами' })).toBeVisible();
    await page.getByRole('tab', { name: 'Групи користувачів' }).click();
    await page.getByRole('button', { name: 'Додати', exact: true }).click();
    await page.locator('#group-name').fill(name);
    await page.getByRole('button', { name: 'Права доступу' }).click();
    await page.getByRole('switch', { name: 'Мапа view', exact: true }).check();
    await page.getByRole('button', { name: 'Зберегти', exact: true }).click();
    await expect(page).toHaveURL(/\/users\?tab=groups/);
    const options = await (await context.request.get('/api/management/options')).json();
    groupId = options.groups.find(g => g.name === name).id;
    await page.getByRole('tab', { name: 'Користувачі', exact: true }).click();
    await page.getByRole('button', { name: 'Додати', exact: true }).click();
    await expect(page.locator('#username')).toBeVisible();
    await expect(page.locator('.topbar .logo')).toHaveCSS('background-image', /logo2x/);
    expect((await context.request.get('/assets/layout/images/logo2x.png')).status()).toBe(200);
    await page.setViewportSize({ width: 375, height: 812 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
    await page.screenshot({ path: '.local/screenshots/user-editor-mobile.png', fullPage: true });
    await page.setViewportSize({ width: 1280, height: 720 });
    await page.screenshot({ path: '.local/screenshots/user-editor.png', fullPage: true });
    await page.locator('#username').fill(name);
    await page.locator('#password').fill(password);
    await page.getByRole('button', { name: 'Особисті дані' }).click();
    await page.locator('#firstname').fill('Тест');
    await page.locator('#lastname').fill('Користувач');
    await page.getByRole('button', { name: 'Доступ', exact: false }).click();
    await page.locator('p-select').click();
    await page.getByRole('option', { name, exact: true }).click();
    await page.getByRole('button', { name: 'Зберегти', exact: true }).click();
    await expect(page).toHaveURL(/\/users\?tab=users/);
    const users = await (await context.request.get('/api/management/users')).json();
    const created = users.find(u => u.username === name);
    userId = created.id;
    expect(created.enabled).toBe(true);
    expect(created).not.toHaveProperty('password');
    expect(created).not.toHaveProperty('sessionVersion');
    expect((await context.request.put(`/api/management/users/${userId}`, { data: { ...created, vehicleGroupIds: [], password: null } })).status()).toBe(400);
    expect((await mutate('DELETE', `groups/${groupId}`)).status()).toBe(409);
    await login(memberPage, name, password);
    expect((await member.request.get('/api/management/users')).status()).toBe(403);
    const memberMe = await (await member.request.get('/api/auth/me')).json();
    expect(memberMe).not.toHaveProperty('sessionVersion');
    await page.goto(`/user/${userId}`);
    await expect(page.locator('#password')).toHaveValue('');
    await page.locator('#username').fill(renamed);
    await page.locator('#password').fill(nextPassword);
    await page.getByRole('button', { name: 'Зберегти', exact: true }).click();
    await expect(page).toHaveURL(/\/users/);
    expect((await member.request.get('/api/auth/me')).status()).toBe(401);
    await login(memberPage, renamed, nextPassword);
    const rights = options.groups.find(g => g.id === groupId).rights;
    rights.users.view = true;
    await success(await mutate('PUT', `groups/${groupId}`, { name, vehiclePattern: '', rights }));
    expect((await member.request.get('/api/management/users')).status()).toBe(200);
    expect((await member.request.delete(`/api/management/users/${userId}`)).status()).toBe(403);
    await success(await mutate('PUT', `users/${userId}`, { ...created, username: renamed, enabled: false, vehicleGroupIds: [], password: null }));
    expect((await member.request.get('/api/auth/me')).status()).toBe(401);
    await success(await mutate('DELETE', `users/${userId}`)); userId = null;
    await success(await mutate('DELETE', `groups/${groupId}`)); groupId = null;
  } finally {
    // Only records created by this test are eligible for cleanup, including partially completed creates.
    const response = await context.request.get('/api/management/users');
    if (response.ok()) {
      const users = await response.json();
      for (const user of users.filter(u => u.username === name || u.username === renamed)) await success(await mutate('DELETE', `users/${user.id}`));
    }
    const responseOptions = await context.request.get('/api/management/options');
    if (responseOptions.ok()) {
      const options = await responseOptions.json();
      for (const group of options.groups.filter(g => g.name === name)) await success(await mutate('DELETE', `groups/${group.id}`));
    }
    await member.close();
  }
});
