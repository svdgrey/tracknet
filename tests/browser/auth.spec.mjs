import { test, expect } from '@playwright/test';
import { readFileSync, mkdirSync } from 'node:fs';

test('OIDC code + PKCE, legacy login design, cookie session and logout', async ({ page, context }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME || !process.env.TRACKNET_LOGIN_PASSWORD, 'Run scripts/Test-Login.ps1.');
  expect((await context.request.get('/api/auth/me')).status()).toBe(401);
  let authorizationUrl;
  page.on('request', request => {
    if (request.url().includes('/protocol/openid-connect/auth?')) authorizationUrl = request.url();
  });
  await page.goto('/');
  await expect(page.locator('#username')).toBeVisible();
  const provider = new URL(authorizationUrl);
  expect(provider.origin).toBe('http://localhost:18080');
  // .NET uses pushed authorization requests when advertised by Keycloak; parameters then travel server-to-server.
  if (provider.searchParams.has('request_uri')) expect(provider.searchParams.get('request_uri')).toBeTruthy();
  else {
    expect(provider.searchParams.get('response_type')).toBe('code');
    expect(provider.searchParams.get('code_challenge_method')).toBe('S256');
    expect(provider.searchParams.get('code_challenge')).toBeTruthy();
  }

  mkdirSync('.local/screenshots', { recursive: true });
  await page.locator('#username').blur();
  await page.screenshot({ path: '.local/screenshots/login-desktop.png', fullPage: true });
  const styles = await page.locator('link[rel=stylesheet]').evaluateAll(links => links.map(link => link.href).filter(href => !href.endsWith('/login.css')));
  const logo = await page.locator('.login-panel img').evaluate(image => image.src);
  const fixture = readFileSync('tests/browser/legacy-login.html', 'utf8').replace('LOGO_URL', logo);
  const reference = await context.newPage();
  // Same origin as the theme: otherwise browser CORS blocks the original web fonts in about:blank.
  await reference.goto(page.url());
  await reference.setContent(`<!doctype html><html><head>${styles.map(href => `<link rel="stylesheet" href="${href}">`).join('')}</head><body>${fixture}</body></html>`);
  await reference.evaluate(() => document.fonts.ready);
  await reference.screenshot({ path: '.local/screenshots/login-legacy-reference.png', fullPage: true });
  for (const selector of ['.login-panel', '.login-panel img', '#username', '#password', 'input[type=submit]']) {
    const actual = await page.locator(selector).boundingBox();
    const expected = await reference.locator(selector).boundingBox();
    for (const dimension of ['x', 'y', 'width', 'height'])
      expect(Math.abs(actual[dimension] - expected[dimension]), `${selector} ${dimension}`).toBeLessThanOrEqual(1);
  }
  await reference.close();

  await page.locator('#username').fill('nonexistent-test-account');
  await page.locator('#password').fill('invalid-test-password');
  await page.locator('input[type=submit]').click();
  await expect(page.getByRole('alert')).toBeVisible();
  expect((await context.request.get('/api/auth/me')).status()).toBe(401);

  await page.locator('#username').fill(process.env.TRACKNET_LOGIN_USERNAME);
  await page.locator('#password').fill(process.env.TRACKNET_LOGIN_PASSWORD);
  await page.locator('input[type=submit]').click();
  await expect(page).toHaveURL('http://localhost:4200/monitoring');
  await page.getByRole('button', { name: 'Обліковий запис' }).click();
  await expect(page.getByRole('button', { name: 'Вийти' })).toBeVisible();
  const me = await context.request.get('/api/auth/me');
  expect(me.status()).toBe(200);
  const user = await me.json();
  expect(user.id).toBeGreaterThan(0);
  expect(user).not.toHaveProperty('password');
  expect(user).not.toHaveProperty('access_token');
  const session = (await context.cookies()).find(cookie => cookie.name === 'tracknet-session' || cookie.name === 'tracknet-sessionC1');
  expect(session?.httpOnly).toBe(true);
  expect(await page.evaluate(() => Object.keys(localStorage).filter(key => /token/i.test(key)))).toEqual([]);
  expect((await context.request.post('/api/auth/logout')).status()).toBe(400);
  expect((await context.request.get('/api/auth/me')).status()).toBe(200);
  await page.reload();
  await page.getByRole('button', { name: 'Обліковий запис' }).click();
  await expect(page.getByRole('button', { name: 'Вийти' })).toBeVisible();
  await page.getByRole('button', { name: 'Вийти' }).click();
  await expect(page.locator('#username')).toBeVisible();
  expect((await context.request.get('http://localhost:4200/api/auth/me')).status()).toBe(401);
});

test('legacy login remains usable on a narrow screen', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await page.goto('/login');
  await expect(page.locator('#username')).toBeVisible();
  await expect(page.locator('.login-panel')).toHaveCSS('width', '300px');
  const panel = await page.locator('.login-panel').boundingBox();
  expect(panel.width).toBe(300);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  await expect(page.getByRole('button', { name: 'Увійти як гість' })).toBeVisible();
  mkdirSync('.local/screenshots', { recursive: true });
  await page.screenshot({ path: '.local/screenshots/login-mobile.png', fullPage: true });
});

test('forged OAuth callback cannot create a session', async ({ page, context }) => {
  await page.goto('/signin-oidc?code=forged&state=forged');
  await expect(page).toHaveURL(/\/login\?error=authentication/);
  await expect(page.getByRole('alert')).toBeVisible();
  expect((await context.request.get('/api/auth/me')).status()).toBe(401);
});
