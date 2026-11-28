import { defineConfig } from '@playwright/test';
export default defineConfig({
  testDir: './tests/browser', timeout: 60000, workers: 1,
  outputDir: '.local/playwright', reporter: 'list',
  use: { baseURL: 'http://localhost:4200', trace: 'off', screenshot: 'off', video: 'off' },
});
