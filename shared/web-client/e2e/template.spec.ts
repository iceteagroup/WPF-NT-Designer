// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { copyFileSync, mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 15g end to end: editing a template in place, on the editing form (a 600x400 Canvas: Rectangle "box" 20,20
// 100x60, Button "ok" 20,100 80x24, ...), as Visual Studio's Edit Template does.

const here = dirname(fileURLToPath(import.meta.url));
const FORM = resolve(here, '../../../tests/WpfNT.Designer.Server.Tests/Editing/Form.xaml');

let server: RunningServer;

test.beforeEach(async ({ page }) => {
  const file = join(mkdtempSync(join(tmpdir(), 'designer-tpl-')), 'Form.xaml');
  copyFileSync(FORM, file);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1200, height: 800 });
  await page.goto(server.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
  await expect(page.locator('#outline-tree [role="treeitem"]')).toHaveCount(9);
});

test.afterEach(async () => {
  await server?.stop();
});

async function rightClick(page: Page, x: number, y: number): Promise<void> {
  const box = (await page.locator('#overlay').boundingBox())!;
  await page.mouse.click(box.x + x, box.y + y, { button: 'right' });
  await expect(page.locator('.context-menu')).toBeVisible();
}

async function click(page: Page, x: number, y: number): Promise<void> {
  const box = (await page.locator('#overlay').boundingBox())!;
  await page.mouse.click(box.x + x, box.y + y);
}

const item = (page: Page, label: string) => page.locator('.context-menu-item', { has: page.locator('.context-menu-label', { hasText: new RegExp(`^${label.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`) }) });

test('Edit a Copy enters the template; Return scope and Edit Current go out and in again', async ({ page }) => {
  const scope = page.locator('#scope-bar');
  await expect(scope).toBeHidden();

  // A theme template cannot be edited in place yet: Edit Current says why.
  await rightClick(page, 60, 112);
  await item(page, 'Edit Template').hover();
  await item(page, 'Edit Current').click();
  await expect(page.locator('#status')).toContainText('not in this document');
  await expect(scope).toBeHidden();

  // Edit a Copy writes the template and then edits it in place, as Visual Studio does.
  await rightClick(page, 60, 112);
  await item(page, 'Edit Template').hover();
  await item(page, 'Edit a Copy…').click();
  await page.click('#resource-ok');
  await expect(scope).toBeVisible();
  await expect(page.locator('#scope-control')).toHaveText('ok (Button)');
  const control = await page.locator('body').getAttribute('data-template-scope');
  expect(control).toMatch(/^e\d+$/);

  // The outline is the control and its template's parts; the template's root is selected.
  const rows = page.locator('#outline-tree [role="treeitem"]');
  await expect(rows.first()).toContainText('ok');
  expect(await rows.count()).toBeGreaterThan(1);
  const selection = page.locator('#surface');
  await expect(selection).not.toHaveAttribute('data-selection', '');
  const root = await selection.getAttribute('data-selection');
  expect(root).not.toBe(control);

  // Clicks select parts of the template, and nothing outside it (a click there clears the selection).
  await click(page, 300, 350);
  await expect(selection).toHaveAttribute('data-selection', '');
  await click(page, 60, 112);
  await expect(selection).not.toHaveAttribute('data-selection', '');
  expect(await selection.getAttribute('data-selection')).not.toBe(control);

  // Return scope: back to the document with the control selected.
  await page.click('#scope-return');
  await expect(scope).toBeHidden();
  await expect(selection).toHaveAttribute('data-selection', control!);
  await expect(rows).toHaveCount(9);

  // Edit Current: in again.
  await rightClick(page, 60, 112);
  await item(page, 'Edit Template').hover();
  await item(page, 'Edit Current').click();
  await expect(scope).toBeVisible();
});
