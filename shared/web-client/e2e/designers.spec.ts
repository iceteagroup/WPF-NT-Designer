// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { copyFileSync, mkdtempSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { PNG } from 'pngjs';
import { startServer, type RunningServer } from './server';

// Phase 8: each per-control designer's main interaction, checked against golden source files (e2e/golden/*.xaml).
const here = dirname(fileURLToPath(import.meta.url));
const golden = (name: string): string => readFileSync(resolve(here, 'golden', name), 'utf8');

let server: RunningServer | undefined;
let file: string;

async function open(page: Page, input: string): Promise<void> {
  file = join(mkdtempSync(join(tmpdir(), 'designer-designers-')), 'View.xaml');
  copyFileSync(resolve(here, 'golden', input), file);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1200, height: 700 });
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', /^[1-9]/);
  await page.click('#tb-outline');
}

test.afterEach(async () => {
  await server?.stop();
  server = undefined;
});

async function origin(page: Page): Promise<{ x: number; y: number }> {
  const box = (await page.locator('#overlay').boundingBox())!;
  return { x: box.x, y: box.y };
}

async function select(page: Page, id: string): Promise<void> {
  await page.locator(`.outline-row[data-id="${id}"]`).click();
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', id);
}

/** Waits for the edit, saves and compares the whole file with a golden file. */
async function expectSaved(page: Page, name: string): Promise<void> {
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  expect(readFileSync(file, 'utf8')).toBe(golden(name));
}

test('Grid rails add, remove and resize rows and columns', async ({ page }) => {
  await open(page, 'grid.input.xaml');
  await select(page, 'e1');
  const columns = page.locator('.rail-columns');
  const rows = page.locator('.rail-rows');
  await expect(columns).toBeVisible();
  await expect(rows).toBeVisible();

  // The column rail spans the grid (x 20..320) above it; click 100 in (x = 120). The row rail: click 50 down (y = 90).
  const o = await origin(page);
  const top = (await columns.boundingBox())!;
  await page.mouse.click(o.x + 120, top.y + 6);
  await expect(columns.locator('.rail-remove')).toHaveCount(2);
  const left = (await rows.boundingBox())!;
  await page.mouse.click(left.x + 6, o.y + 90);
  await expect(rows.locator('.rail-remove')).toHaveCount(2);
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  expect(readFileSync(file, 'utf8')).toBe(golden('grid.tracks-added.xaml'));

  // Remove column 0: one column is the same as none, so the definitions go.
  await columns.locator('.rail-remove[data-index="0"]').click();
  await expect(columns.locator('.rail-remove')).toHaveCount(0);
  await expectSaved(page, 'grid.column-removed.xaml');

  // Drag the marker between the two star rows 20 down: row 0 becomes 70 high and both stay stars (70* and 80*).
  const marker = (await rows.locator('.rail-marker[data-index="1"]').boundingBox())!;
  await page.mouse.move(marker.x + 6, marker.y + 3);
  await page.mouse.down();
  await page.mouse.move(marker.x + 6, marker.y + 13, { steps: 4 });
  await page.mouse.move(marker.x + 6, marker.y + 23, { steps: 4 });
  await page.mouse.up();
  await expectSaved(page, 'grid.row-resized.xaml');
});

test('a StackPanel child is reordered by dragging it past a sibling', async ({ page }) => {
  await open(page, 'stack.input.xaml');
  const o = await origin(page);
  // "one" is 20..50 (centre 35); dragged 65 down its centre is at 100, past "three" (80..110, centre 95).
  await page.mouse.click(o.x + 70, o.y + 35);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e2');
  await page.mouse.move(o.x + 70, o.y + 35);
  await page.mouse.down();
  for (let i = 1; i <= 10; i++) {
    await page.mouse.move(o.x + 70, o.y + 35 + 6.5 * i);
    await page.waitForTimeout(16);
  }

  // The gap it goes to is drawn.
  await expect(page.locator('#surface')).toHaveAttribute('data-drop-indicator', 'insert');
  await page.mouse.up();
  await expectSaved(page, 'stack.reordered.xaml');
});

test('selecting a tab shows it on the surface without changing the source', async ({ page }) => {
  await open(page, 'tabs.input.xaml');
  // Only the selected tab's content is on the surface: "one" (e3) is, "two" (e5) is not.
  await expect(page.locator('.outline-row[data-id="e3"]')).toHaveCount(1);
  await expect(page.locator('.outline-row[data-id="e5"]')).toHaveCount(0);
  await select(page, 'e4');
  await expect(page.locator('.outline-row[data-id="e5"]')).toHaveCount(1);
  await expect(page.locator('.outline-row[data-id="e3"]')).toHaveCount(0);
  expect(readFileSync(file, 'utf8')).toBe(golden('tabs.input.xaml'));
  await expect(page.locator('body')).not.toHaveAttribute('data-dirty', 'true');
});

test('the shown tab stays shown when another control is edited (design-time view state)', async ({ page }) => {
  await open(page, 'tabs-state.input.xaml');
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
  const o = await origin(page);
  const content = { x: o.x + 30, y: o.y + 50, width: 200, height: 40 }; // the tab's content area, under the headers
  const firstTab = await page.screenshot({ clip: content });

  // Click the second tab's header on the surface (headers at y 22..40; "Second" from x 57 to 110).
  await page.mouse.click(o.x + 84, o.y + 31);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e4');
  await expect(page.locator('.outline-row[data-id="e5"]')).toHaveCount(1);
  await expect.poll(async () => (await page.screenshot({ clip: content })).equals(firstTab)).toBe(false);
  const secondTab = await page.screenshot({ clip: content });

  // Edit the Button: its width (the live tree is updated in place), then its name (the document is loaded again).
  await select(page, 'e6');
  await page.click('#tb-properties');
  // The rows the Layout and Text blocks take over are listed with Show all properties on (Phase 16d).
  await page.click('#prop-show-all');
  const width = page.locator('.prop-row[data-name="Width"] input');
  await width.fill('120');
  await width.press('Enter');
  await expect(page.locator('.prop-row[data-name="Width"] input')).toHaveValue('120');
  // The name is the property grid header's Name box (Phase 16n).
  const name = page.locator('#prop-name');
  await name.fill('go');
  await name.press('Enter');
  await expect(page.locator('#prop-name')).toHaveValue('go');

  // Once the outline shows the new name, the document has been loaded again: the second tab is still the one drawn,
  // and the source has only the Button's edits.
  await expect(page.locator('.outline-row[data-id="e6"]')).toContainText('go');
  await expect(page.locator('.outline-row[data-id="e5"]')).toHaveCount(1);
  await expect(page.locator('.outline-row[data-id="e3"]')).toHaveCount(0);
  await expect.poll(async () => (await page.screenshot({ clip: content })).equals(secondTab)).toBe(true);
  await expectSaved(page, 'tabs-state.edited.xaml');
});

test('the Expander smart tag opens it on the surface without changing the source', async ({ page }) => {
  await open(page, 'expander.input.xaml');
  await expect(page.locator('.outline-row[data-id="e2"]')).toHaveCount(0);
  await select(page, 'e1');
  await page.waitForTimeout(100);
  const o = await origin(page);
  // The smart-tag button sits 4 px right of the expander's top-right corner (x 220, y 20).
  await page.mouse.click(o.x + 220 + 4 + 7, o.y + 20 + 7);
  await page.locator('#smart-tag .action-method', { hasText: 'Expanded in designer' }).click();
  await expect(page.locator('.outline-row[data-id="e2"]')).toHaveCount(1);
  expect(readFileSync(file, 'utf8')).toBe(golden('expander.input.xaml'));
});

test('the DataGrid columns editor adds a column', async ({ page }) => {
  await open(page, 'datagrid.input.xaml');
  await select(page, 'e1');
  await page.click('#tb-properties');
  await page.locator('.prop-row[data-name="Columns"] .prop-editor').click();
  const frame = page.locator('#editor-frame');
  await expect(frame).toHaveAttribute('data-frames', /^[1-9]/);
  const box = (await frame.boundingBox())!;
  await page.mouse.click(box.x + 264, box.y + 20); // Add, with the default name
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.click('#editor-close');
  await expectSaved(page, 'datagrid.column-added.xaml');
});

/** The colour on the page at a design point (zoom 1, nothing scrolled), from a screenshot. */
async function colourAt(page: Page, x: number, y: number): Promise<[number, number, number]> {
  const o = await origin(page);
  const data = PNG.sync.read(await page.screenshot({ clip: { x: o.x + x, y: o.y + y, width: 1, height: 1 } })).data;
  return [data[0]!, data[1]!, data[2]!];
}

/** How many dark pixels a design rectangle holds on the page (text, check box borders and check marks). */
async function darkPixels(page: Page, x: number, y: number, width: number, height: number): Promise<number> {
  const o = await origin(page);
  const data = PNG.sync.read(await page.screenshot({ clip: { x: o.x + x, y: o.y + y, width, height } })).data;
  let dark = 0;
  for (let i = 0; i < data.length; i += 4) if (data[i]! + data[i + 1]! + data[i + 2]! < 300) dark++;
  return dark;
}

// Phase 16e: the wheel over a selected ScrollViewer (or over one holding the selection) scrolls its content, not the
// surface; the viewer shows 200 x 100 of red, lime and blue bands 80 high.
test('the wheel over a selected ScrollViewer moves its content and not the surface', async ({ page }) => {
  await open(page, 'scrollviewer.input.xaml');
  const surface = page.locator('#surface');
  const stats = (): Promise<number> =>
    page.evaluate(() => (window as unknown as { designerStats: { editing?: { contentScrolls?: number } } }).designerStats.editing?.contentScrolls ?? 0);
  await expect.poll(() => colourAt(page, 60, 40)).toEqual([255, 0, 0]);
  await select(page, 'e1');
  const o = await origin(page);
  await page.mouse.move(o.x + 60, o.y + 60);
  await page.mouse.wheel(0, 100);
  // y 40 in the viewer now shows content y 120: the lime band. The surface itself did not scroll.
  await expect.poll(() => colourAt(page, 60, 40)).toEqual([0, 255, 0]);
  await expect(surface).toHaveAttribute('data-scroll', '0,0');
  expect(await stats()).toBeGreaterThan(0);

  // With an element inside the viewer selected, the wheel scrolls the viewer too: back up to the red band.
  await select(page, 'e2');
  await page.mouse.move(o.x + 60, o.y + 60);
  await page.mouse.wheel(0, -100);
  await expect.poll(() => colourAt(page, 60, 40)).toEqual([255, 0, 0]);
  await expect(surface).toHaveAttribute('data-scroll', '0,0');

  // The source never changes.
  await expect(page.locator('body')).not.toHaveAttribute('data-dirty', 'true');
  expect(readFileSync(file, 'utf8')).toBe(golden('scrollviewer.input.xaml'));

  // At the top of its range the viewer moves no further: the wheel scrolls the surface, as a browser does.
  await page.mouse.move(o.x + 60, o.y + 60);
  await page.mouse.wheel(0, -100);
  await expect(surface).toHaveAttribute('data-scroll', '0,-100');

  // Outside the viewer the wheel scrolls the surface, as before.
  await page.mouse.move(o.x + 400, o.y + 300);
  await page.mouse.wheel(0, 50);
  await expect(surface).toHaveAttribute('data-scroll', '0,-50');
});

// Phases 16e and 16l together: the wheel over a selected ScrollViewer scrolls its content, while a middle-button drag
// over the same viewer pans the surface (and selects nothing); after the pan the wheel still scrolls the viewer.
test('the wheel scrolls a selected ScrollViewer and the middle button over it pans the surface', async ({ page }) => {
  await open(page, 'scrollviewer.input.xaml');
  const surface = page.locator('#surface');
  await expect.poll(() => colourAt(page, 60, 40)).toEqual([255, 0, 0]);
  await select(page, 'e1');
  const o = await origin(page);
  await page.mouse.move(o.x + 60, o.y + 60);
  await page.mouse.wheel(0, 100);
  await expect.poll(() => colourAt(page, 60, 40)).toEqual([0, 255, 0]);
  await expect(surface).toHaveAttribute('data-scroll', '0,0');

  // Middle-drag over the viewer, 40 right and 30 down: the surface pans, the viewer keeps its offset and its selection.
  await page.mouse.move(o.x + 60, o.y + 60);
  await page.mouse.down({ button: 'middle' });
  await page.mouse.move(o.x + 80, o.y + 75, { steps: 4 });
  await page.mouse.move(o.x + 100, o.y + 90, { steps: 4 });
  await page.mouse.up({ button: 'middle' });
  await expect(surface).toHaveAttribute('data-scroll', '-40,-30');
  await expect(surface).toHaveAttribute('data-selection', 'e1');
  await expect.poll(() => colourAt(page, 100, 70)).toEqual([0, 255, 0]);

  // The wheel over the (moved) viewer still scrolls its content, not the surface.
  await page.mouse.move(o.x + 100, o.y + 90);
  await page.mouse.wheel(0, -100);
  await expect.poll(() => colourAt(page, 100, 70)).toEqual([255, 0, 0]);
  await expect(surface).toHaveAttribute('data-scroll', '-40,-30');
  await expect(page.locator('body')).not.toHaveAttribute('data-dirty', 'true');
  expect(readFileSync(file, 'utf8')).toBe(golden('scrollviewer.input.xaml'));
});

// Phase 16e: the columns editor's type list; a check box column added to a DataGrid with design-time sample rows shows
// its check boxes on the surface.
test('adding a CheckBox column in the editor shows a checkbox column on the surface', async ({ page }) => {
  await open(page, 'datagrid-sample.input.xaml');
  // Right of the 100 wide Name column, in the rows under the header: empty before.
  await expect.poll(() => darkPixels(page, 125, 44, 60, 50)).toBe(0);
  await select(page, 'e1');
  await page.click('#tb-properties');
  await page.locator('.prop-row[data-name="Columns"] .prop-editor').click();
  const frame = page.locator('#editor-frame');
  await expect(frame).toHaveAttribute('data-frames', /^[1-9]/);
  const box = (await frame.boundingBox())!;
  await page.mouse.click(box.x + 100, box.y + 20);
  await page.keyboard.type('Done');
  // The type list (320,8): DataGridTextColumn, then DataGridCheckBoxColumn.
  await page.mouse.click(box.x + 416, box.y + 16);
  await page.keyboard.press('ArrowDown');
  await page.mouse.click(box.x + 264, box.y + 20); // Add
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.click('#editor-close');
  await expectSaved(page, 'datagrid-sample.checkbox-added.xaml');
  // The sample rows' flags alternate (true, false, true): check marks in the first and third rows only, which text in
  // the new column would not give.
  await expect.poll(() => darkPixels(page, 125, 44, 60, 14)).toBeGreaterThan(8);
  expect(await darkPixels(page, 125, 61, 60, 14)).toBe(0);
  expect(await darkPixels(page, 125, 78, 60, 14)).toBeGreaterThan(8);
});

test('a control dropped near a DockPanel edge docks to it', async ({ page }) => {
  await open(page, 'dock.input.xaml');
  const item = page.locator('.toolbox-item[data-item="wpf:Button"]');
  const from = (await item.boundingBox())!;
  const o = await origin(page);
  await page.mouse.move(from.x + 10, from.y + from.height / 2);
  await page.mouse.down();
  for (let i = 1; i <= 10; i++) {
    await page.mouse.move(from.x + 10 + (o.x + 300 - from.x - 10) * i / 10, from.y + from.height / 2 + (o.y + 120 - from.y - from.height / 2) * i / 10);
    await page.waitForTimeout(16);
  }

  await page.mouse.up();
  await expectSaved(page, 'dock.dropped.xaml');
});

// during a toolbox drag the DockPanel edge the control will dock to is drawn, and a drop 4 px from the left
// edge docks Left (the default, so nothing is written) whatever the control's default size.
test('a toolbox drag shows the DockPanel edge, and a drop near the left edge docks Left', async ({ page }) => {
  await open(page, 'dock.input.xaml');
  const item = page.locator('.toolbox-item[data-item="wpf:Button"]');
  const from = (await item.boundingBox())!;
  const o = await origin(page);
  await page.mouse.move(from.x + 10, from.y + from.height / 2);
  await page.mouse.down();
  for (let i = 1; i <= 10; i++) {
    await page.mouse.move(from.x + 10 + (o.x + 24 - from.x - 10) * i / 10, from.y + from.height / 2 + (o.y + 100 - from.y - from.height / 2) * i / 10);
    await page.waitForTimeout(16);
  }

  await expect(page.locator('#surface')).toHaveAttribute('data-drop-indicator', 'dock Left');
  await page.mouse.up();
  await expect(page.locator('#surface')).not.toHaveAttribute('data-drop-indicator');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  expect(readFileSync(file, 'utf8')).toBe(golden('dock.input.xaml').replace('        <TextBlock x:Name="fill"', '        <Button Content="Button" Width="75" Height="24"/>\n        <TextBlock x:Name="fill"'));
});

// while a control is dragged over a Grid its columns and rows are drawn, as Visual Studio shows the cells.
test('a toolbox drag over a Grid draws its columns and rows', async ({ page }) => {
  await open(page, 'grid-cells.input.xaml');
  const item = page.locator('.toolbox-item[data-item="wpf:Button"]');
  const from = (await item.boundingBox())!;
  const o = await origin(page);
  await page.mouse.move(from.x + 10, from.y + from.height / 2);
  await page.mouse.down();
  for (let i = 1; i <= 10; i++) {
    await page.mouse.move(from.x + 10 + (o.x + 60 - from.x - 10) * i / 10, from.y + from.height / 2 + (o.y + 70 - from.y - from.height / 2) * i / 10);
    await page.waitForTimeout(16);
  }

  await expect(page.locator('#surface')).toHaveAttribute('data-drop-grid-lines', '1 1');
  // Over the Canvas, away from the Grid, there are none.
  await page.mouse.move(o.x + 450, o.y + 350, { steps: 5 });
  await expect(page.locator('#surface')).toHaveAttribute('data-drop-grid-lines', '');
  await page.keyboard.press('Escape');
  await page.mouse.up();
  await expect(page.locator('#surface')).not.toHaveAttribute('data-drop-grid-lines');
});

test('the Menu items editor adds a menu item', async ({ page }) => {
  await open(page, 'menu.input.xaml');
  await select(page, 'e1');
  await page.click('#tb-properties');
  await page.locator('.prop-row[data-name="Items"] .prop-editor').click();
  const frame = page.locator('#editor-frame');
  await expect(frame).toHaveAttribute('data-frames', /^[1-9]/);
  const box = (await frame.boundingBox())!;
  await page.mouse.click(box.x + 100, box.y + 20);
  await page.keyboard.type('File');
  await page.mouse.click(box.x + 264, box.y + 20);
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.click('#editor-close');
  await expectSaved(page, 'menu.item-added.xaml');
});

test('the pinned sides of a Grid child show their margins', async ({ page }) => {
  await open(page, 'margins.input.xaml');
  const o = await origin(page);
  // The button: 32,70 80x24 (Margin 12,30 in the grid at 20,40), pinned left and top.
  await page.mouse.click(o.x + 70, o.y + 82);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e2');
  const labels = () => page.evaluate(() => (window as unknown as { designerStats: { marginLabels: () => string[] } }).designerStats.marginLabels());
  await expect.poll(async () => (await labels()).sort()).toEqual(['12', '30']);
});

test('alignment pins switch to stretching and keep the element in place', async ({ page }) => {
  await open(page, 'grid.input.xaml');
  const o = await origin(page);
  // The button: 20,40 80x24 in the grid's single cell (20,40 300x150), aligned left and top.
  await page.mouse.click(o.x + 60, o.y + 52);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e2');
  await page.waitForTimeout(100);
  // The right pin sits 9 px right of the button's right edge, on its middle line.
  await page.mouse.click(o.x + 100 + 9, o.y + 52);
  await expectSaved(page, 'pins.horizontal.xaml');
  // The bottom pin sits 9 px below its bottom edge, on its centre line.
  await page.waitForTimeout(150);
  await page.mouse.click(o.x + 60, o.y + 64 + 9);
  await expectSaved(page, 'pins.both.xaml');
});
