import { defineConfig, devices } from '@playwright/test';

const PORT = 5091;
const BASE_URL = `http://127.0.0.1:${PORT}`;

export default defineConfig({
  testDir: './e2e',
  fullyParallel: false,
  workers: 1,
  retries: process.env.CI ? 1 : 0,
  timeout: 60_000,
  expect: { timeout: 10_000 },
  reporter: [['list']],
  outputDir: 'test-results',
  use: {
    baseURL: BASE_URL,
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    video: 'off',
    locale: 'en-US',
    timezoneId: 'Europe/Stockholm',
    colorScheme: 'light',
    // Exercise the reduced-motion preference for every browser test. The console collapses
    // animations/transitions under prefers-reduced-motion, which also keeps axe scans from
    // sampling mid-transition button colors (Fluent enables buttons after data loads).
    reducedMotion: 'reduce',
    channel: 'chrome',
    permissions: ['clipboard-read', 'clipboard-write'],
  },
  projects: [
    {
      name: 'chromium',
      use: {
        ...devices['Desktop Chrome'],
        channel: 'chrome',
        viewport: { width: 1440, height: 1000 },
        reducedMotion: 'reduce',
      },
    },
  ],
  webServer: {
    command: 'node e2e-server.mjs',
    url: `${BASE_URL}/health/ready`,
    reuseExistingServer: false,
    timeout: 60_000,
    stdout: 'pipe',
    stderr: 'pipe',
  },
});
