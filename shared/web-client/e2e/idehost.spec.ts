// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 10: the client as an IDE host page starts it (web-client/src/host.ts). The page carries the configuration
// as JSON instead of the URL, VS Code's body classes set the theme, undo, redo and save keys are left to the IDE,
// and the client tells the host which document it opened.
const VIEW = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="400" Height="300">
    <Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK"/>
</Canvas>
`;

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-ide-')), 'View.xaml');
  writeFileSync(file, VIEW);
  server = await startServer();
  const token = new URL(server.url).searchParams.get('token')!;
  const config = { url: `ws://127.0.0.1:${server.port}`, token, host: 'vscode', file };

  // What a VS Code webview page has: acquireVsCodeApi, the theme as body classes and the host configuration (added
  // once the document is parsed, before the client's module script runs).
  await page.addInitScript(json => {
    const messages: unknown[] = [];
    (window as unknown as { hostMessages: unknown[] }).hostMessages = messages;
    (window as unknown as { acquireVsCodeApi: () => unknown }).acquireVsCodeApi = () => ({ postMessage: (m: unknown) => messages.push(m) });
    document.addEventListener('readystatechange', () => {
      if (document.readyState !== 'interactive') return;
      const element = document.createElement('script');
      element.type = 'application/json';
      element.id = 'designer-host';
      element.textContent = json;
      document.head.append(element);
      document.body.classList.add('vscode-dark');
    });
  }, JSON.stringify(config));
  await page.setViewportSize({ width: 1000, height: 600 });
  await page.goto(`http://127.0.0.1:${server.port}/`);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '2');
});

test.afterEach(async () => {
  await server?.stop();
});

test('opens the file named by the host page and tells the host its document id', async ({ page }) => {
  await expect(page.locator('body')).toHaveAttribute('data-host', 'vscode');
  const documentId = Number(await page.locator('body').getAttribute('data-document-id'));
  const messages = await page.evaluate(() => (window as unknown as { hostMessages: unknown[] }).hostMessages);
  expect(messages).toContainEqual({ type: 'opened', documentId, path: file });
});

test('follows the VS Code theme from the body classes', async ({ page }) => {
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  await page.evaluate(() => document.body.classList.replace('vscode-dark', 'vscode-light'));
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'light');
  await page.evaluate(() => document.body.classList.replace('vscode-light', 'vscode-high-contrast'));
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'high-contrast');
});

test('leaves undo, redo and save to the IDE', async ({ page }) => {
  await page.click('#tb-outline');
  await page.locator('#outline .outline-row[data-id="e1"]').click();
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', '20 20 80 24');
  await page.locator('#outline .outline-row[data-id="e1"]').press('ArrowRight');
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', '21 20 80 24');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');

  // The client does not undo or save itself: the keys go to the IDE's keybindings.
  for (const key of ['Control+Z', 'Control+Y', 'Control+S']) await page.keyboard.press(key);
  await page.waitForTimeout(500);
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', '21 20 80 24');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  expect(readFileSync(file, 'utf8')).toBe(VIEW);
});

test('has the snapping buttons, which follow the options the host sets on the server (Phase 16b)', async ({ page }) => {
  for (const id of ['#tb-snap-grid', '#tb-snap-lines', '#tb-show-grid']) await expect(page.locator(id)).toBeVisible();
  await expect(page.locator('#tb-snap-grid')).toHaveAttribute('aria-pressed', 'false');

  // The host (VS Code's settings, Visual Studio's options page) sets the options over its own connection.
  const token = new URL(server.url).searchParams.get('token')!;
  await page.evaluate(async ({ port, token }) => {
    const socket = new WebSocket(`ws://127.0.0.1:${port}/ws?token=${encodeURIComponent(token)}`);
    await new Promise(resolve => socket.addEventListener('open', resolve, { once: true }));
    const request = (id: number, method: string, params: unknown) => new Promise(resolve => {
      socket.addEventListener('message', function answer(e) {
        if (JSON.parse(e.data as string).id !== id) return;
        socket.removeEventListener('message', answer);
        resolve(undefined);
      });
      socket.send(JSON.stringify({ jsonrpc: '2.0', id, method, params }));
    });
    await request(1, 'session/initialize', { protocolVersion: 1, dpr: 1, theme: 'dark', host: 'vscode' });
    await request(2, 'designer/options', { snapToGrid: true, showGrid: true, gridSize: 10 });
    socket.close();
  }, { port: server.port, token });
  await expect(page.locator('#tb-snap-grid')).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('#tb-show-grid')).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('#surface')).toHaveAttribute('data-grid-size', '10');

  // And a button changes them again, for every connection of the server (the host's too).
  await page.locator('#tb-snap-grid').click();
  await expect(page.locator('#tb-snap-grid')).toHaveAttribute('aria-pressed', 'false');
});
