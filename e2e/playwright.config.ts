import { defineConfig, devices } from '@playwright/test';
import * as dotenv from 'dotenv';
import * as path from 'path';

// Loads e2e/.env if present; real values are expected to already exist as Windows User environment
// variables (the four Bybit_API_*_TEST0{1,2}_DEMO vars), so a missing .env is not an error - dotenv just
// leaves process.env untouched and the OS-level vars are used as-is.
dotenv.config({ path: path.join(__dirname, '.env') });

const baseURL = process.env.E2E_BASE_URL ?? 'https://localhost:7301';

export default defineConfig({
  testDir: './tests',
  // Specs are numbered and share state (one registered user, one Copy Group, real Bybit positions) -
  // must run in file order, one at a time, never in parallel or with retries that could double-place orders.
  fullyParallel: false,
  workers: 1,
  retries: 0,
  forbidOnly: !!process.env.CI,
  reporter: [['html', { open: 'never' }], ['list']],
  // Generous default - Equityguard's own spec overrides this further (its poll interval is 30s).
  timeout: 60_000,
  expect: {
    timeout: 15_000,
  },
  use: {
    baseURL,
    ignoreHTTPSErrors: true, // self-signed cert on the local Runtime instance
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    video: 'retain-on-failure',
  },
  projects: [
    {
      name: 'chromium',
      use: { ...devices['Desktop Chrome'], viewport: { width: 1600, height: 900 } },
    },
  ],
});
