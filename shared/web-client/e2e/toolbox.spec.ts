// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 9c: the toolbox has an icon per item, a filter box and folding categories, and an item dragged from a
// separate toolbox (an IDE tool window) with HTML drag and drop lands where it is dropped.
const VIEW = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="400" Height="300">
    <Border x:Name="box" Canvas.Left="200" Canvas.Top="100" Width="150" Height="120" BorderBrush="Black" BorderThickness="1">
        <StackPanel x:Name="stack"/>
    </Border>
</Canvas>
`;

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-toolbox-')), 'View.xaml');
  writeFileSync(file, VIEW);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1100, height: 700 });
  await page.goto(server.url);
  await expect(page.locator('#toolbox-items')).toHaveAttribute('data-items', /^[1-9]/);
});

test.afterEach(async () => {
  await server?.stop();
});

async function panel(page: Page, kind: string): Promise<Page> {
  const documentId = await page.locator('body').getAttribute('data-document-id');
  const url = new URL(server.url);
  url.searchParams.set('panel', kind);
  url.searchParams.set('document', documentId!);
  const p = await page.context().newPage();
  await p.goto(url.toString());
  await expect(p.locator('#status')).toHaveAttribute('data-state', 'initialized');
  return p;
}

test('every item has an icon; the filter and the categories narrow the list', async ({ page }) => {
  const items = page.locator('#toolbox-items .toolbox-item');
  const count = await items.count();
  expect(count).toBeGreaterThanOrEqual(30);
  await expect(page.locator('#toolbox-items .toolbox-item svg.icon')).toHaveCount(count);
  await expect(page.locator('.toolbox-item[data-item="wpf:DockPanel"] svg')).toHaveAttribute('data-icon', 'dockpanel');
  // Categories read as Visual Studio writes them, in title case.
  await expect(page.locator('#toolbox-items h2.toolbox-category').first()).toHaveCSS('text-transform', 'none');

  await page.fill('#toolbox-filter', 'grid');
  await expect(page.locator('#toolbox-items')).toHaveAttribute('data-items', '4');
  // By category (Controls, Items, Containers), then by name.
  await expect(items.locator('span')).toHaveText(['GridSplitter', 'DataGrid', 'Grid', 'UniformGrid']);

  await page.fill('#toolbox-filter', 'nothing like this');
  await expect(page.locator('.toolbox-empty')).toBeVisible();
  await page.fill('#toolbox-filter', '');
  await expect(items).toHaveCount(count);

  // A category folds and unfolds.
  const shapes = page.locator('h2.toolbox-category[data-category="Shapes"]');
  await shapes.click();
  await expect(shapes).toHaveAttribute('aria-expanded', 'false');
  await expect(page.locator('.toolbox-item[data-item="wpf:Ellipse"]')).toHaveCount(0);
  await shapes.press('Enter');
  await expect(page.locator('.toolbox-item[data-item="wpf:Ellipse"]')).toHaveCount(1);
});

test('the toolbar shows names or icons only, refreshes, and items say where they come from', async ({ page }) => {
  const list = page.locator('#toolbox-items');
  const names = page.locator('#toolbox-names');
  const button = page.locator('.toolbox-item[data-item="wpf:Button"]');
  await expect(page.locator('.toolbox-toolbar #toolbox-filter')).toBeVisible();
  await expect(page.locator('.toolbox-toolbar .toolbox-tool svg.tool-icon')).toHaveCount(2);

  // The tooltip: name, description (the control's [Description], else what kind of control it is and what it
  // derives from), type, assembly and version, source.
  const title = (await button.getAttribute('title'))!;
  expect(title).toMatch(/^Button\nShows one piece of content\. Derives from ButtonBase\.\n\nType: System\.Windows\.Controls\.Button\nAssembly: \S+ \d+\.\d+[.\d]*\nSource: WPF NT$/);
  await expect(button).toHaveAttribute('aria-label', 'Button');

  // Icons only: the names go, the icons stay, and the choice is remembered (the toolbox panel page uses it).
  await expect(names).toHaveAttribute('aria-pressed', 'true');
  await expect(list).toHaveAttribute('data-view', 'names');
  const wide = (await button.boundingBox())!.width;
  await names.click();
  await expect(names).toHaveAttribute('aria-pressed', 'false');
  await expect(list).toHaveAttribute('data-view', 'icons');
  await expect(button.locator('span')).toBeHidden();
  await expect(button.locator('svg.icon')).toBeVisible();
  expect((await button.boundingBox())!.width).toBeLessThan(wide / 2);
  const toolbox = await panel(page, 'toolbox');
  await expect(toolbox.locator('#toolbox-items')).toHaveAttribute('data-view', 'icons');
  await toolbox.close();
  await names.click();
  await expect(list).toHaveAttribute('data-view', 'names');

  // Refresh reads the list again and keeps the filter.
  await page.fill('#toolbox-filter', 'grid');
  await page.click('#toolbox-refresh');
  await expect(page.locator('#toolbox-items')).toHaveAttribute('data-refreshed', '1');
  await expect(page.locator('#toolbox-items')).toHaveAttribute('data-items', '4');
});

test('an item dragged from a separate toolbox drops into the container under the point', async ({ page }) => {
  // The toolbox panel page starts an HTML drag with the item's id.
  const toolbox = await panel(page, 'toolbox');
  await expect(toolbox.locator('.toolbox-item[data-item="wpf:Button"] svg.icon')).toHaveCount(1);
  const dragged = await toolbox.locator('.toolbox-item[data-item="wpf:Button"]').evaluate(button => {
    const data = new DataTransfer();
    button.dispatchEvent(new DragEvent('dragstart', { bubbles: true, dataTransfer: data }));
    return data.getData('application/x-wpfnt-toolbox-item');
  });
  expect(dragged).toBe('wpf:Button');

  // The browser carries the drag to the designer (another view of the IDE); the drop lands on the StackPanel.
  const box = (await page.locator('#overlay').boundingBox())!;
  await page.locator('#surface').evaluate((surface, at) => {
    const data = new DataTransfer();
    data.setData('application/x-wpfnt-toolbox-item', 'wpf:Button');
    const over = new DragEvent('dragover', { bubbles: true, cancelable: true, clientX: at.x, clientY: at.y, dataTransfer: data });
    surface.dispatchEvent(over);
    if (!over.defaultPrevented) throw new Error('The surface refused the drag.');
  }, { x: box.x + 260, y: box.y + 140 });
  // While it is over the surface, where it will land shows (F-9): the StackPanel, with its insertion gap.
  await expect(page.locator('#surface')).toHaveAttribute('data-drop-target', 'e2');
  await expect(page.locator('#surface')).toHaveAttribute('data-drop-indicator', 'insert');
  await page.locator('#surface').evaluate((surface, at) => {
    const data = new DataTransfer();
    data.setData('application/x-wpfnt-toolbox-item', 'wpf:Button');
    surface.dispatchEvent(new DragEvent('drop', { bubbles: true, cancelable: true, clientX: at.x, clientY: at.y, dataTransfer: data }));
  }, { x: box.x + 260, y: box.y + 140 });
  await expect(page.locator('#surface')).not.toHaveAttribute('data-drop-target', /./);

  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  const saved = readFileSync(file, 'utf8');
  expect(saved).toMatch(/<StackPanel x:Name="stack">\s*<Button [^>]*Content="Button"[^>]*\/>\s*<\/StackPanel>/);
});

// a double-click in the IDE's toolbox adds one control into the selected container (after a StackPanel's last child),
// not at a fixed point of the root; a single click adds nothing.
test('a double-click in a separate toolbox adds into the selected container', async ({ page }) => {
  await page.click('#tb-outline');
  await page.locator('.outline-row[data-id="e2"]').click();
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e2');
  const toolbox = await panel(page, 'toolbox');
  await toolbox.locator('.toolbox-item[data-item="wpf:Button"]').click();
  await toolbox.waitForTimeout(300);
  await expect(page.locator('body')).not.toHaveAttribute('data-dirty', 'true');
  await toolbox.locator('.toolbox-item[data-item="wpf:Button"]').dblclick();
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  expect(readFileSync(file, 'utf8')).toMatch(/<StackPanel x:Name="stack">\s*<Button [^>]*Content="Button"[^>]*\/>\s*<\/StackPanel>/);
});

// a click on a page toolbox item chooses it and the next press on the surface draws it there; a double-click
// adds an item to the selected container.
test('click-to-draw and double-click add from the page toolbox', async ({ page }) => {
  const item = page.locator('#toolbox-items .toolbox-item[data-item="wpf:Button"]');
  await item.click();
  await expect(item).toHaveAttribute('aria-pressed', 'true');
  const box = (await page.locator('#overlay').boundingBox())!;
  // Escape puts it back; a second click chooses it again.
  await page.keyboard.press('Escape');
  await expect(item).not.toHaveAttribute('aria-pressed', 'true');
  await item.click();
  // A drag on the empty canvas draws the Button's rectangle.
  await page.mouse.move(box.x + 40, box.y + 200);
  await page.mouse.down();
  await page.mouse.move(box.x + 100, box.y + 230, { steps: 4 });
  await page.mouse.up();
  await expect(item).not.toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');

  await page.click('#tb-outline');
  await page.locator('.outline-row[data-id="e2"]').click();
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e2');
  if (!(await page.locator('#toolbox-items .toolbox-item[data-item="wpf:CheckBox"]').isVisible())) await page.click('#tb-toolbox');
  await page.locator('#toolbox-items .toolbox-item[data-item="wpf:CheckBox"]').dblclick();
  await expect.poll(async () => {
    await page.keyboard.press('Control+S');
    return readFileSync(file, 'utf8');
  }).toMatch(/<StackPanel x:Name="stack">\s*<CheckBox [^>]*Content="CheckBox"[^>]*\/>\s*<\/StackPanel>/);
  const saved = readFileSync(file, 'utf8');
  expect(saved).toMatch(/<Button [^>]*Content="Button"[^>]*Width="\d+"[^>]*Height="\d+"/);
});
