// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 16r: dropping into a parent that has text. A ContentControl's text is replaced only after the in-page
// question; a Hyperlink dropped into a TextBlock follows its text, kept as a Run. The saved source is the spec.
const VIEW = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="500" Height="400">
    <Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="160" Height="80">OK</Button>
    <TextBlock x:Name="caption" Canvas.Left="20" Canvas.Top="200" Width="200" Height="30">Read</TextBlock>
</Canvas>
`;

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-16r-')), 'View.xaml');
  writeFileSync(file, VIEW);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1300, height: 820 });
  await page.goto(server.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
  await expect(page.locator('#toolbox-items')).toHaveAttribute('data-items', /^[1-9]/);
});

test.afterEach(async () => {
  await server?.stop();
});

async function dragItem(page: Page, id: string, x: number, y: number): Promise<void> {
  const item = page.locator(`.toolbox-item[data-item="${id}"]`);
  await item.scrollIntoViewIfNeeded();
  const from = (await item.boundingBox())!;
  const o = (await page.locator('#overlay').boundingBox())!;
  await page.mouse.move(from.x + 10, from.y + from.height / 2);
  await page.mouse.down();
  for (let i = 1; i <= 10; i++) {
    await page.mouse.move(from.x + 10 + (o.x + x - from.x - 10) * i / 10, from.y + from.height / 2 + (o.y + y - from.y - from.height / 2) * i / 10);
    await page.waitForTimeout(16);
  }

  await page.mouse.up();
}

async function saved(page: Page): Promise<string> {
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  return readFileSync(file, 'utf8');
}

test('a drop onto a Button with text asks first, and replaces the text only on Yes', async ({ page }) => {
  await dragItem(page, 'wpf:Border', 100, 60);
  const dialog = page.locator('dialog.confirm-dialog');
  await expect(dialog).toBeVisible();
  await expect(dialog).toContainText('The content of this Button is text.');
  await page.click('#confirm-no');
  await expect(dialog).toHaveCount(0);
  expect(readFileSync(file, 'utf8')).toBe(VIEW);

  await dragItem(page, 'wpf:Border', 100, 60);
  await expect(dialog).toBeVisible();
  await page.click('#confirm-yes');
  const text = await saved(page);
  expect(text).toMatch(/<Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="160" Height="80">\n        <Border [^\n]*\/>\n    <\/Button>/);
});

test('a Hyperlink dropped onto a TextBlock follows its text, kept as a Run', async ({ page }) => {
  await dragItem(page, 'wpf:Hyperlink', 60, 212);
  const text = await saved(page);
  expect(text).toContain('<TextBlock x:Name="caption" Canvas.Left="20" Canvas.Top="200" Width="200" Height="30"><Run>Read</Run><Hyperlink>');
});
