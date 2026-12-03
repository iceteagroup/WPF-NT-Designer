// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { PNG } from 'pngjs';
import { startServer, type RunningServer } from './server';

// The Visibility toolbar toggle: the designer shadows Visibility, so a control whose source says Collapsed is shown on
// the surface by default and hidden when the toggle is off. The source never changes.
const VIEW = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="400" Height="300" Background="White">
    <Rectangle x:Name="box" Canvas.Left="20" Canvas.Top="20" Width="100" Height="60" Fill="SteelBlue" Visibility="Collapsed"/>
</Canvas>
`;
const STEEL_BLUE = [0x46, 0x82, 0xb4];
const WHITE = [0xff, 0xff, 0xff];

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-visibility-')), 'View.xaml');
  writeFileSync(file, VIEW);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1000, height: 600 });
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '2');
});

test.afterEach(async () => {
  await server?.stop();
});

// The colour of the surface at a point in design units (zoom 100%).
async function pixel(page: Page, x: number, y: number): Promise<number[]> {
  const box = (await page.locator('#frame').boundingBox())!;
  const data = PNG.sync.read(await page.screenshot({ clip: { x: box.x + x, y: box.y + y, width: 1, height: 1 } })).data;
  return [data[0]!, data[1]!, data[2]!];
}

test('the Visibility toggle shows (by default) or hides controls hidden in the source', async ({ page }) => {
  const toggle = page.locator('#tb-visibility');
  await expect(toggle).toHaveAttribute('aria-pressed', 'true');
  await expect.poll(() => pixel(page, 70, 50)).toEqual(STEEL_BLUE);

  await toggle.click();
  await expect(toggle).toHaveAttribute('aria-pressed', 'false');
  await expect(page.locator('#surface')).toHaveAttribute('data-show-hidden', 'false');
  await expect.poll(() => pixel(page, 70, 50)).toEqual(WHITE);

  await toggle.click();
  await expect(toggle).toHaveAttribute('aria-pressed', 'true');
  await expect.poll(() => pixel(page, 70, 50)).toEqual(STEEL_BLUE);

  // Only the surface changed.
  await expect(page.locator('body')).not.toHaveAttribute('data-dirty', 'true');
  expect(readFileSync(file, 'utf8')).toBe(VIEW);
});
