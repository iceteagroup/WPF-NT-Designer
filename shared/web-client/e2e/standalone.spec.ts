// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { expect, test } from '@playwright/test';
import { startServer, type RunningServer } from './server';

let server: RunningServer;

test.beforeAll(async () => {
  server = await startServer();
});

test.afterAll(async () => {
  await server?.stop();
});

test('the startup line has the port and a 127.0.0.1 URL with a token', () => {
  const url = new URL(server.url);
  expect(url.hostname).toBe('127.0.0.1');
  expect(Number(url.port)).toBe(server.port);
  expect(url.searchParams.get('token')?.length).toBeGreaterThanOrEqual(32);
});

test('the client completes session/initialize', async ({ page }) => {
  await page.goto(server.url);
  const status = page.locator('#status');
  await expect(status).toHaveAttribute('data-state', 'initialized');
  await expect(status).toHaveAttribute('title', /protocol 1/);
  expect(await page.locator('body').getAttribute('data-session-id')).toMatch(/^[0-9a-f]{12}$/);

  // The token is removed from the address bar.
  expect(new URL(page.url()).search).toBe('');
});

test('a wrong token is refused', async ({ page }) => {
  const url = new URL(server.url);
  url.searchParams.set('token', 'wrong-token-wrong-token');
  await page.goto(url.toString());
  await expect(page.locator('#status')).toHaveAttribute('data-state', 'error');
  await expect(page.locator('#status')).toContainText('Could not connect');
});

test('a missing token is reported', async ({ page }) => {
  await page.goto(`http://127.0.0.1:${server.port}/`);
  await expect(page.locator('#status')).toHaveAttribute('data-state', 'error');
  await expect(page.locator('#status')).toContainText('No session token');
});

test('the page is served with a restrictive content security policy', async ({ request }) => {
  const response = await request.get(`http://127.0.0.1:${server.port}/`);
  expect(response.status()).toBe(200);
  expect(response.headers()['content-security-policy']).toContain("default-src 'self'");
});
