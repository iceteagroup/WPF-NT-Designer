// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { defineConfig, devices } from '@playwright/test';

// End-to-end tests start the designer server themselves (DESIGNER_SERVER, see e2e/server.ts), because it picks
// a free port and a fresh token for every run.
export default defineConfig({
  testDir: './e2e',
  timeout: 60_000,
  fullyParallel: false,
  workers: 1,
  reporter: [['list']],
  use: {
    ...devices['Desktop Chrome'],
    trace: 'off',
  },
});
