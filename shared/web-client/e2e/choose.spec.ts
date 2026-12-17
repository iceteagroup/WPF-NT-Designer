// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 16o: the rest of "All WPF Controls" in the toolbox (GridSplitter's drop into a Grid writes Visual Studio's
// attributes) and Choose Items from the toolbox's context menu.
const VIEW = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="400" Height="300">
    <Grid x:Name="grid" Canvas.Left="40" Canvas.Top="40" Width="200" Height="150" Background="AliceBlue">
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width="100"/>
            <ColumnDefinition Width="100"/>
        </Grid.ColumnDefinitions>
    </Grid>
</Canvas>
`;

let server: RunningServer;
let file: string;
let settings: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-choose-')), 'View.xaml');
  writeFileSync(file, VIEW);
  // The designer's settings (Choose Items) in a folder of the test's own, never the user's.
  settings = mkdtempSync(join(tmpdir(), 'designer-settings-'));
  server = await startServer(['--file', file, '--settings-dir', settings]);
  await page.setViewportSize({ width: 1100, height: 700 });
  await page.goto(server.url);
  await expect(page.locator('#toolbox-items')).toHaveAttribute('data-items', /^[1-9]/);
});

test.afterEach(async () => {
  await server?.stop();
  rmSync(settings, { recursive: true, force: true });
});

async function saved(page: Page): Promise<string> {
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  return readFileSync(file, 'utf8');
}

test('the toolbox lists the new controls, the filter finds DatePicker, and a GridSplitter drops into a Grid cell', async ({ page }) => {
  for (const id of ['DatePicker', 'Calendar', 'RichTextBox', 'GridSplitter', 'ToolBarTray', 'DocumentViewer', 'Viewport3D', 'Polygon', 'Path']) {
    await expect(page.locator(`.toolbox-item[data-item="wpf:${id}"] svg.icon`)).toHaveAttribute('data-icon', id.toLowerCase());
  }
  await expect(page.locator('.toolbox-item[data-item="wpf:WebBrowser"]')).toHaveCount(0);

  await page.fill('#toolbox-filter', 'datep');
  await expect(page.locator('#toolbox-items')).toHaveAttribute('data-items', '1');
  await expect(page.locator('#toolbox-items .toolbox-item span')).toHaveText(['DatePicker']);

  // Drag GridSplitter into the Grid's second column: Visual Studio's width and alignment, and the cell.
  await page.fill('#toolbox-filter', 'GridSplitter');
  const item = page.locator('.toolbox-item[data-item="wpf:GridSplitter"]');
  const from = (await item.boundingBox())!;
  const o = (await page.locator('#overlay').boundingBox())!;
  const to = { x: o.x + 190, y: o.y + 80 };
  await page.mouse.move(from.x + 10, from.y + from.height / 2);
  await page.mouse.down();
  for (let i = 1; i <= 10; i++) {
    await page.mouse.move(from.x + 10 + (to.x - from.x - 10) * i / 10, from.y + from.height / 2 + (to.y - from.y - from.height / 2) * i / 10);
    await page.waitForTimeout(16);
  }

  await page.mouse.up();
  const text = await saved(page);
  // The initializer's Width and HorizontalAlignment come first, then the cell the drop put it in.
  expect(text).toContain('        </Grid.ColumnDefinitions>\n        <GridSplitter Width="5" HorizontalAlignment="Center" Grid.Column="1"/>\n    </Grid>');
});

test('Choose Items from the toolbox\'s context menu takes a built-in out and puts it back', async ({ page }) => {
  await page.locator('.toolbox-item[data-item="wpf:Button"]').click({ button: 'right' });
  await page.locator('.context-menu-item', { hasText: 'Choose Items...' }).click();
  const dialog = page.locator('#choose-dialog');
  await expect(dialog).toBeVisible();

  // Every WPF NT control the toolbox offers is listed by default and checked; what WPF NT hides ([ToolboxItem(false)]:
  // AccessText) or the designer cannot host (WebBrowser) is not offered. The filter narrows the list.
  await expect(dialog.locator('tr[data-choice="wpf:Button"] input')).toBeChecked();
  await expect(dialog.locator('tr[data-choice="wpf:AccessText"]')).toHaveCount(0);
  await expect(dialog.locator('tr[data-choice="wpf:WebBrowser"]')).toHaveCount(0);
  await page.fill('#choose-filter', 'DatePicker');
  await expect(dialog.locator('table')).toHaveAttribute('data-shown', '1');
  await page.fill('#choose-filter', '');
  await dialog.locator('tr[data-choice="wpf:Button"] input').uncheck();
  await page.click('#choose-ok');
  await expect(dialog).toHaveCount(0);
  await expect(page.locator('.toolbox-item[data-item="wpf:Button"]')).toHaveCount(0);

  // Cancel changes nothing.
  await page.locator('.toolbox-item[data-item="wpf:CheckBox"]').click({ button: 'right' });
  await page.locator('.context-menu-item', { hasText: 'Choose Items...' }).click();
  await expect(dialog.locator('tr[data-choice="wpf:Button"] input')).not.toBeChecked();
  await dialog.locator('tr[data-choice="wpf:Button"] input').check();
  await page.click('#choose-cancel');
  await expect(page.locator('.toolbox-item[data-item="wpf:Button"]')).toHaveCount(0);

  // Checked again, the built-in is back in its category.
  await page.locator('.toolbox-item[data-item="wpf:CheckBox"]').click({ button: 'right' });
  await page.locator('.context-menu-item', { hasText: 'Choose Items...' }).click();
  await dialog.locator('tr[data-choice="wpf:Button"] input').check();
  await page.click('#choose-ok');
  await expect(page.locator('.toolbox-item[data-item="wpf:Button"]')).toHaveCount(1);
});
