// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { execFileSync } from 'node:child_process';
import { copyFileSync, mkdirSync, readFileSync, rmSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 16r: a third-party design assembly's ContextMenuProvider adds entries to the surface's context menu, after
// the designer's own under a separator; choosing one runs it on the server as one undo step. The vendor sample
// (samples/ThirdPartyControl) comes from a package-shaped folder, as in ThirdPartyTests.
const repo = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
const root = join(repo, 'artifacts', 'test-projects', `e2e-vendor-${process.pid}`);
const consumer = join(root, 'consumer');
const project = join(consumer, 'Consumer.csproj');
const file = join(consumer, 'GaugeView.xaml');
const samples = join(repo, 'samples', 'ThirdPartyControl');
let server: RunningServer;

test.beforeAll(() => {
  rmSync(root, { recursive: true, force: true });
  const lib = join(root, 'package', 'lib', 'net10.0');
  const design = join(root, 'package', 'design');
  for (const dir of [lib, design, consumer]) mkdirSync(dir, { recursive: true });
  copyFileSync(join(samples, 'Vendor.Gauge', 'bin', 'Release', 'net10.0', 'Vendor.Gauge.dll'), join(lib, 'Vendor.Gauge.dll'));
  copyFileSync(join(samples, 'Vendor.Gauge.Design', 'bin', 'Release', 'net10.0', 'Vendor.Gauge.Design.dll'), join(design, 'Vendor.Gauge.Design.dll'));
  for (const name of ['Consumer.csproj', 'GaugeView.xaml']) copyFileSync(join(samples, 'Consumer', name), join(consumer, name));
  execFileSync('dotnet', ['build', project, '-c', 'Debug', '-nologo', '-v:q'], { stdio: 'inherit' });
});

test.afterAll(() => {
  rmSync(root, { recursive: true, force: true });
});

test.beforeEach(async ({ page }) => {
  test.setTimeout(120_000);
  copyFileSync(join(samples, 'Consumer', 'GaugeView.xaml'), file);
  server = await startServer(['--project', project, '--file', file]);
  await page.setViewportSize({ width: 1300, height: 820 });
  await page.goto(server.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '4');
});

test.afterEach(async () => {
  await server?.stop();
});

const item = (page: Page, label: string) => page.locator('.context-menu-item', { has: page.locator('.context-menu-label', { hasText: new RegExp(`^${label}$`) }) });

async function rightClick(page: Page, x: number, y: number): Promise<void> {
  const box = (await page.locator('#overlay').boundingBox())!;
  await page.mouse.click(box.x + x, box.y + y, { button: 'right' });
  await expect(page.locator('.context-menu')).toBeVisible();
}

test('the vendor\'s "Reset needle" is appended under a separator and runs as one undo step', async ({ page }) => {
  // The gauge (e1) at 20,20 200x16.
  await rightClick(page, 100, 28);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e1');
  const labels = await page.locator('.context-menu[data-depth="0"] > *').evaluateAll(items =>
    items.map(i => (i.classList.contains('context-menu-separator') ? '---' : i.querySelector('.context-menu-label')?.textContent ?? '')));
  expect(labels.slice(-3)).toEqual(['View Source', '---', 'Reset needle']);
  // The built-in Edit Additional Templates stays in its place, disabled for a gauge.
  await expect(item(page, 'Edit Additional Templates')).toHaveAttribute('aria-disabled', 'true');

  await item(page, 'Reset needle').click();
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  expect(readFileSync(file, 'utf8')).toContain('<v:Gauge x:Name="gauge" Canvas.Left="20" Canvas.Top="20" Width="200" Height="16"/>');

  // Nothing left to reset: disabled.
  await rightClick(page, 100, 28);
  await expect(item(page, 'Reset needle')).toHaveAttribute('aria-disabled', 'true');
  await page.keyboard.press('Escape');

  // One undo step brings the value back.
  await page.locator('#overlay').click({ position: { x: 380, y: 280 } });
  await page.keyboard.press('Control+Z');
  await page.keyboard.press('Control+S');
  await expect.poll(() => readFileSync(file, 'utf8')).toContain('Height="16" Value="30"/>');
});

test('the vendor\'s Value editor opens beside its row and its slider writes the value', async ({ page }) => {
  // P2: the editor opened in the middle of the page, far from its row.
  const overlay = (await page.locator('#overlay').boundingBox())!;
  await page.mouse.click(overlay.x + 100, overlay.y + 28);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e1');
  await page.getByRole('button', { name: 'Properties', exact: true }).click();
  await page.getByText('MISCELLANEOUS', { exact: false }).last().click();
  const row = page.locator('.prop-row[data-name="Value"]');
  await row.evaluate(r => r.scrollIntoView());
  await row.locator('.prop-editor').click();
  const dialog = page.locator('#editor-dialog');
  await expect(dialog).toBeVisible();
  const r = (await row.boundingBox())!;
  const d = (await dialog.boundingBox())!;
  // Next to the row: just above or below it, its right edge at the row's button.
  expect(Math.min(Math.abs(d.y - (r.y + r.height)), Math.abs(d.y + d.height - r.y))).toBeLessThan(8);
  expect(d.x + d.width).toBeGreaterThan(r.x + r.width - 40);

  // Dragging the slider's thumb (at 30) to the right end writes a larger value: the editor gets the pointer's moves.
  const frame = (await page.locator('#editor-frame').boundingBox())!;
  await page.mouse.move(frame.x + 48, frame.y + frame.height / 2);
  await page.mouse.down();
  await page.mouse.move(frame.x + frame.width - 2, frame.y + frame.height / 2, { steps: 8 });
  await page.mouse.up();
  await expect.poll(async () => Number(await row.locator('input').inputValue())).toBeGreaterThan(60);
});
