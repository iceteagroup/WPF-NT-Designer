// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 11: the client as Rider's JCEF loads it, from the server with host and theme in the URL. Messages
// to the host wait in designerHostQueue until the IDE installs designerHostBridge; theme changes come through
// designerHostApi.setTheme; undo, redo and save go to the IDE as command messages.
const VIEW = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="400" Height="300">
    <Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK"/>
</Canvas>
`;

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-rider-')), 'View.xaml');
  writeFileSync(file, VIEW);
  server = await startServer();
  const url = new URL(server.url);
  url.searchParams.set('host', 'rider');
  url.searchParams.set('theme', 'dark');
  url.searchParams.set('file', file);
  await page.setViewportSize({ width: 1000, height: 600 });
  await page.goto(url.toString());
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '2');
});

test.afterEach(async () => {
  await server?.stop();
});

test('takes the host and theme from the URL and queues its messages for the IDE bridge', async ({ page }) => {
  await expect(page.locator('body')).toHaveAttribute('data-host', 'rider');
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  const documentId = Number(await page.locator('body').getAttribute('data-document-id'));

  // What DesignerBrowser installs after the page loaded: the bridge, then it drains the queue.
  const drained = await page.evaluate(() => {
    const w = window as unknown as { designerHostQueue?: unknown[]; designerHostBridge?: (m: unknown) => void; received: unknown[] };
    w.received = [];
    w.designerHostBridge = m => w.received.push(m);
    return (w.designerHostQueue ?? []).splice(0);
  });
  expect(drained).toContainEqual({ type: 'opened', documentId, path: file });
});

test('follows theme changes from the IDE', async ({ page }) => {
  await page.evaluate(() => (window as unknown as { designerHostApi: { setTheme(t: string): void } }).designerHostApi.setTheme('light'));
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'light');
  await page.evaluate(() => (window as unknown as { designerHostApi: { setTheme(t: string): void } }).designerHostApi.setTheme('highContrast'));
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'high-contrast');
});

test('lays the IDE theme\'s colours from the URL and from theme changes over its tokens, keeping contrast (Phase 16j)', async ({ page }) => {
  const token = (name: string): Promise<string> => page.evaluate(n => getComputedStyle(document.documentElement).getPropertyValue(n).trim(), name);
  const url = new URL(server.url);
  url.searchParams.set('host', 'rider');
  url.searchParams.set('theme', 'dark');
  url.searchParams.set('file', file);
  // A tinted dark theme; its text colour is too dim on its background (below 4.5:1), so the base foreground stays.
  url.searchParams.set('colors', JSON.stringify({ background: '#2d2640', foreground: '#4a4060', accent: '#b180d7', selectionBackground: '#5b3e8a', selectionForeground: '#ffffff', border: '#3c3456' }));
  await page.goto(url.toString());
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '2');
  expect(await token('--background')).toBe('#2d2640');
  expect(await token('--chrome-background')).toBe('#2d2640');
  expect(await token('--foreground')).toBe('#f1f1f1');
  expect(await token('--glyph')).toBe('#b180d7');
  expect(await token('--selected-background')).toBe('#5b3e8a');
  expect(await token('--chrome-border')).toBe('#3c3456');
  // The chrome paints with them: the status line, and a pressed toolbar button (Snap to snaplines, on by default) on the
  // selection, whose ordinary text reads on it.
  expect(await page.evaluate(() => getComputedStyle(document.querySelector('header')!).backgroundColor)).toBe('rgb(45, 38, 64)');
  const pressed = (): Promise<string> => page.evaluate(() => getComputedStyle(document.getElementById('tb-snap-lines')!).backgroundColor);
  await expect(page.locator('#tb-snap-lines')).toHaveAttribute('aria-pressed', 'true');
  expect(await token('--pressed')).toBe('#5b3e8a');
  expect(await pressed()).toBe('rgb(91, 62, 138)');

  // A theme change from the IDE brings its own colours; one without colours clears them.
  await page.evaluate(() => (window as unknown as { designerHostApi: { setTheme(t: string, c?: object): void } }).designerHostApi.setTheme('light', { background: '#e9eef6', foreground: '#1b1b1b' }));
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'light');
  expect(await token('--background')).toBe('#e9eef6');
  expect(await token('--foreground')).toBe('#1b1b1b');
  expect(await token('--glyph')).toBe('#0b74de');
  // A strong blue selection with white text: the selection takes it, but a pressed button keeps the base colour, since
  // the ordinary dark text would not read on the blue.
  await page.evaluate(() => (window as unknown as { designerHostApi: { setTheme(t: string, c?: object): void } }).designerHostApi.setTheme('light', { background: '#f3f3f3', foreground: '#1e1e1e', selectionBackground: '#0060c0', selectionForeground: '#ffffff' }));
  expect(await token('--selected-background')).toBe('#0060c0');
  expect(await pressed()).toBe('rgb(204, 228, 247)');
  await page.evaluate(() => (window as unknown as { designerHostApi: { setTheme(t: string, c?: object): void } }).designerHostApi.setTheme('light'));
  expect(await token('--background')).toBe('#ffffff');

  // High contrast keeps the system colours.
  await page.evaluate(() => (window as unknown as { designerHostApi: { setTheme(t: string, c?: object): void } }).designerHostApi.setTheme('highContrast', { background: '#2d2640', foreground: '#ffffff' }));
  expect(await token('--background')).toBe('Canvas');
});

test('sends undo, redo and save to the IDE instead of doing them', async ({ page }) => {
  // The button on the surface (Rider's page has no outline of its own: the Outline tool window is Rider's).
  const box = (await page.locator('#overlay').boundingBox())!;
  await page.mouse.click(box.x + 60, box.y + 32);
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', '20 20 80 24');
  await page.keyboard.press('ArrowDown');
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', '20 21 80 24');
  await page.evaluate(() => {
    const w = window as unknown as { designerHostQueue?: unknown[]; designerHostBridge?: (m: unknown) => void; received: unknown[] };
    w.received = [];
    w.designerHostBridge = m => w.received.push(m);
  });
  for (const key of ['Control+Z', 'Control+Y', 'Control+Shift+Z', 'Control+S']) await page.keyboard.press(key);
  // The toolbar's XAML button asks the IDE to show its text editor (from the overflow menu when the window is narrow).
  if (await page.locator('#toolbar-menu #tb-source').count() > 0) await page.click('#toolbar-more');
  await page.click('#tb-source');
  await expect.poll(() => page.evaluate(() => (window as unknown as { received: { type: string }[] }).received.filter(m => m.type === 'command')))
    .toEqual([{ type: 'command', name: 'undo' }, { type: 'command', name: 'redo' }, { type: 'command', name: 'redo' }, { type: 'command', name: 'save' }, { type: 'command', name: 'showSource' }]);
  await expect(page.locator('#source-dialog')).toHaveCount(0);
  // The client did not undo or save itself.
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', '20 21 80 24');
  expect(readFileSync(file, 'utf8')).toBe(VIEW);
});

test('undo and redo in the XAML pane are the IDE\'s too', async ({ page }) => {
  // The pane's own undo would be a new edit of the IDE's buffer, leaving it dirty at its saved text.
  await page.click('#tb-split');
  const pane = page.locator('#xaml-text');
  await expect(pane).toHaveValue(/Button/);
  await pane.evaluate((t: HTMLTextAreaElement) => {
    const at = t.value.indexOf('Button');
    t.focus();
    t.setSelectionRange(at, at);
  });
  await page.keyboard.type('X');
  await expect(pane).toHaveValue(/XButton/);
  await page.evaluate(() => {
    const w = window as unknown as { designerHostBridge?: (m: unknown) => void; received: unknown[] };
    w.received = [];
    w.designerHostBridge = m => w.received.push(m);
  });
  for (const key of ['Control+Z', 'Control+Y']) await page.keyboard.press(key);
  await expect.poll(() => page.evaluate(() => (window as unknown as { received: { type: string }[] }).received.filter(m => m.type === 'command')))
    .toEqual([{ type: 'command', name: 'undo' }, { type: 'command', name: 'redo' }]);
  await expect(pane).toHaveValue(/XButton/);
});
