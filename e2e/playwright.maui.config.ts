import { defineConfig } from '@playwright/test';
import * as path from 'path';

// CoinMonsterMaui.Net smoke tests (Windows only) - start with tools/e2e/Run-E2E.ps1 -Maui.
const reportDir = process.env.E2E_REPORT_DIR;

export default defineConfig({
  testDir: './maui',
  // One app instance per run, shared by all tests in file order.
  fullyParallel: false,
  workers: 1,
  retries: 0,
  forbidOnly: !!process.env.CI,
  // Acceptance runs (@abnahme) write into the real bots.db and take long - only on request.
  grepInvert: process.env.E2E_MAUI_ACCEPTANCE ? undefined : /@abnahme/,
  reporter: reportDir
    ? [
        ['list'],
        ['html', { open: 'never', outputFolder: path.join(reportDir, 'html') }],
        ['junit', { outputFile: path.join(reportDir, 'junit.xml') }],
        ['json', { outputFile: path.join(reportDir, 'results.json') }],
      ]
    : [['html', { open: 'never' }], ['list']],
  outputDir: reportDir ? path.join(reportDir, 'test-results') : undefined,
  timeout: 120_000,
  expect: { timeout: 15_000 },
  // A click on a hidden/covered element would otherwise wait until the test times out - and say nothing.
  use: { actionTimeout: 30_000 },
});
