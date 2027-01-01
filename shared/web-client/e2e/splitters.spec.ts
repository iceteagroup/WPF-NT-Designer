// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// The side panels of the designer page are resized with a splitter on their edge toward the design area.
const VIEW = `<UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             Width="400" Height="300">
    <Grid x:Name="grid">
        <Button x:Name="ok" Content="OK" Width="80" Height="24"/>
    </Grid>
</UserControl>
`;

// The panels, and the direction that widens each: those before the design area to the right, those after it to the left.
const PANELS = [['toolbox', 1], ['side', 1], ['outline', -1], ['properties', -1]] as const;

let server: RunningServer;

test.beforeEach(async ({ page }) => {
  const file = join(mkdtempSync(join(tmpdir(), 'designer-splitters-')), 'MainView.xaml');
  writeFileSync(file, VIEW);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1600, height: 700 });
  await open(page);
});

test.afterEach(async () => {
  await server?.stop();
});

async function open(page: Page): Promise<void> {
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', /^[1-9]/);
  for (const button of ['#tb-data', '#tb-outline', '#tb-properties']) await page.click(button);
}

const splitter = (page: Page, id: string) => page.locator(`.panel-splitter[data-panel="${id}"]`);

async function width(page: Page, id: string): Promise<number> {
  return Math.round((await page.locator(`#${id}`).boundingBox())!.width);
}

async function drag(page: Page, id: string, dx: number): Promise<void> {
  const box = (await splitter(page, id).boundingBox())!;
  const x = box.x + box.width / 2;
  // Low in the panel, where a list or a scroll bar would take the pointer if it lay over the splitter.
  const y = box.y + box.height * 0.7;
  await page.mouse.move(x, y);
  await page.mouse.down();
  await page.mouse.move(x + dx, y, { steps: 4 });
  await page.mouse.up();
}

test('each side panel is resized by dragging its splitter, keeps its width after a reload, and a double-click restores the default', async ({ page }) => {
  const defaults = new Map<string, number>();
  for (const [id, sign] of PANELS) {
    const before = await width(page, id);
    defaults.set(id, before);
    await drag(page, id, 60 * sign);
    await expect.poll(() => width(page, id)).toBe(before + 60);
    await expect(splitter(page, id)).toHaveAttribute('aria-valuenow', String(before + 60));
  }

  await open(page);
  for (const [id] of PANELS) {
    await expect.poll(() => width(page, id)).toBe(defaults.get(id)! + 60);
    await splitter(page, id).dblclick();
    await expect.poll(() => width(page, id)).toBe(defaults.get(id)!);
  }

  await open(page);
  for (const [id] of PANELS) await expect.poll(() => width(page, id)).toBe(defaults.get(id)!);
});

test('a panel stays between its narrowest width and what leaves room for the design', async ({ page }) => {
  for (const [id, sign] of PANELS) {
    await drag(page, id, -1000 * sign);
    await expect.poll(() => width(page, id)).toBe(120);
    await drag(page, id, 1500 * sign);
    await expect.poll(async () => Math.round((await page.locator('#center').boundingBox())!.width)).toBeGreaterThanOrEqual(120);
    await splitter(page, id).dblclick();
  }
});

test('the arrow keys move a splitter and leave the selected element where it is', async ({ page }) => {
  await page.locator('#outline .outline-row').last().click();
  for (const [id, sign] of PANELS) {
    const before = await width(page, id);
    await splitter(page, id).focus();
    await page.keyboard.press(sign > 0 ? 'ArrowRight' : 'ArrowLeft');
    await expect.poll(() => width(page, id)).toBe(before + 10);
    await page.keyboard.press(sign > 0 ? 'Shift+ArrowRight' : 'Shift+ArrowLeft');
    await expect.poll(() => width(page, id)).toBe(before + 60);
  }
  await expect(page.locator('body')).not.toHaveAttribute('data-dirty', 'true');
});

test('a hidden panel hides its splitter, and a panel page has none', async ({ page }) => {
  await drag(page, 'outline', -60);
  await page.click('#tb-outline');
  await expect(splitter(page, 'outline')).toBeHidden();
  await page.click('#tb-outline');
  await expect(splitter(page, 'outline')).toBeVisible();

  const url = new URL(server.url);
  url.searchParams.delete('file');
  url.searchParams.set('panel', 'outline');
  url.searchParams.set('document', (await page.locator('body').getAttribute('data-document-id'))!);
  const panel = await page.context().newPage();
  await panel.setViewportSize({ width: 320, height: 600 });
  await panel.goto(url.toString());
  await expect(panel.locator('#outline')).toBeVisible();
  // The IDE's tool window has the size: the width kept for the designer page does not apply.
  expect(await width(panel, 'outline')).toBe(320);
  await expect(panel.locator('.panel-splitter')).toHaveCount(0);
});
