// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 7: the smart-tag panel (built-in layout and StackPanel actions) and the tab order view.
// e0 Canvas; e1 TextBox "a" at 20,20; e2 TextBox "b" at 20,60; e3 TextBox "c" at 20,100; e4 StackPanel "stack" at 200,20.
const VIEW = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="400" Height="300" Background="White">
    <TextBox x:Name="a" Canvas.Left="20" Canvas.Top="20" Width="120" Height="24"/>
    <TextBox x:Name="b" Canvas.Left="20" Canvas.Top="60" Width="120" Height="24"/>
    <TextBox x:Name="c" Canvas.Left="20" Canvas.Top="100" Width="120" Height="24"/>
    <StackPanel x:Name="stack" Canvas.Left="200" Canvas.Top="20" Width="100" Height="80" Background="AliceBlue">
        <Button Content="One"/>
    </StackPanel>
</Canvas>
`;

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-tags-')), 'View.xaml');
  writeFileSync(file, VIEW);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1100, height: 700 });
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', /^[1-9]/);
});

test.afterEach(async () => {
  await server?.stop();
});

async function origin(page: Page): Promise<{ x: number; y: number }> {
  const box = (await page.locator('#overlay').boundingBox())!;
  return { x: box.x, y: box.y };
}

async function saved(page: Page): Promise<string> {
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  return readFileSync(file, 'utf8');
}

/** Selects an element by clicking it, then clicks its smart-tag button (4 px right of its top-right corner). */
async function openSmartTag(page: Page, x: number, y: number, right: number, top: number, id: string): Promise<void> {
  const o = await origin(page);
  await page.mouse.click(o.x + x, o.y + y);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', id);
  await page.waitForTimeout(100); // glyphs/update follows selection/changed
  await page.mouse.click(o.x + right + 4 + 7, o.y + top + 7);
  await expect(page.locator('#smart-tag')).toBeVisible();
  await expect(page.locator('#smart-tag')).toHaveAttribute('data-component', id);
}

test('the smart tag runs a layout action as one edit', async ({ page }) => {
  await openSmartTag(page, 80, 32, 140, 20, 'e1');
  await expect(page.locator('#smart-tag h4').first()).toHaveText('Layout');
  await page.locator('#smart-tag .action-method', { hasText: 'Reset size' }).click();
  await expect(page.locator('#smart-tag')).toBeHidden();
  expect(await saved(page)).toContain('<TextBox x:Name="a" Canvas.Left="20" Canvas.Top="20"/>');
  // Escape closes it without doing anything.
  await openSmartTag(page, 80, 72, 140, 60, 'e2');
  await page.keyboard.press('Escape');
  await expect(page.locator('#smart-tag')).toBeHidden();
});

test('a smart-tag property is set from the panel', async ({ page }) => {
  await openSmartTag(page, 250, 90, 300, 20, 'e4');
  await expect(page.locator('#smart-tag h4')).toHaveText(['Stack panel', 'Layout']);
  const orientation = page.locator('#smart-tag .action-property', { hasText: 'Orientation' }).locator('input');
  await expect(orientation).toHaveValue('Vertical');
  await orientation.fill('Horizontal');
  await orientation.press('Enter');
  expect(await saved(page)).toContain('<StackPanel x:Name="stack" Canvas.Left="200" Canvas.Top="20" Width="100" Height="80" Background="AliceBlue" Orientation="Horizontal">');
});

test('the tab order view sets TabIndex in click order', async ({ page }) => {
  await page.click('#tb-taborder');
  await expect(page.locator('#tb-taborder')).toHaveAttribute('aria-pressed', 'true');
  const badges = page.locator('.tab-badge');
  // The three text boxes (the stack's button too: it is a tab stop).
  await expect(badges).toHaveCount(4);
  await expect(page.locator('.tab-badge[data-id="e1"]')).toHaveText('–');

  for (const id of ['e3', 'e1', 'e2']) {
    await page.locator(`.tab-badge[data-id="${id}"]`).click();
    await expect(page.locator('#tab-layer')).not.toHaveAttribute('data-next', String(['e3', 'e1', 'e2'].indexOf(id)));
  }

  await expect(page.locator('.tab-badge[data-id="e3"]')).toHaveText('0');
  await expect(page.locator('.tab-badge[data-id="e1"]')).toHaveText('1');
  await expect(page.locator('.tab-badge[data-id="e2"]')).toHaveText('2');
  const text = await saved(page);
  expect(text).toContain('<TextBox x:Name="a" Canvas.Left="20" Canvas.Top="20" Width="120" Height="24" TabIndex="1"/>');
  expect(text).toContain('<TextBox x:Name="b" Canvas.Left="20" Canvas.Top="60" Width="120" Height="24" TabIndex="2"/>');
  expect(text).toContain('<TextBox x:Name="c" Canvas.Left="20" Canvas.Top="100" Width="120" Height="24" TabIndex="0"/>');

  // Turning it off hides the badges; on again restarts at 0.
  await page.click('#tb-taborder');
  await expect(badges).toHaveCount(0);
});
