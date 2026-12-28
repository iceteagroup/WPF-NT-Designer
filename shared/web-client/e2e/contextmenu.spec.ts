// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { copyFileSync, mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 15a end to end: the surface's context menu, marquee selection and the keyboard commands of Visual Studio's
// designer, on the editing form (a 600x400 Canvas):
//   e1 Rectangle "box" 20,20 100x60   e2 Button "ok" 20,100 80x24   e3 Grid "grid" 200,20 300x200
//   Border "frame" 20,250 150x100     StackPanel "stack" 200,250 width 150.

const here = dirname(fileURLToPath(import.meta.url));
const FORM = resolve(here, '../../../tests/WpfNT.Designer.Server.Tests/Editing/Form.xaml');

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-menu-')), 'Form.xaml');
  copyFileSync(FORM, file);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1000, height: 700 });
  await page.goto(server.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
  // The outline (hidden by default) has the elements' bounds that marquees and Select Parent use.
  await expect(page.locator('#outline-tree [role="treeitem"]')).toHaveCount(9);
});

test.afterEach(async () => {
  await server?.stop();
});

async function origin(page: Page): Promise<{ x: number; y: number }> {
  const box = (await page.locator('#overlay').boundingBox())!;
  return { x: box.x, y: box.y };
}

async function click(page: Page, x: number, y: number, options: { modifiers?: ('Shift' | 'Control')[]; button?: 'right' } = {}): Promise<void> {
  const o = await origin(page);
  await page.mouse.move(o.x + x, o.y + y);
  for (const m of options.modifiers ?? []) await page.keyboard.down(m);
  await page.mouse.click(o.x + x, o.y + y, { button: options.button ?? 'left' });
  for (const m of options.modifiers ?? []) await page.keyboard.up(m);
}

async function drag(page: Page, from: [number, number], to: [number, number], steps = 10): Promise<void> {
  const o = await origin(page);
  await page.mouse.move(o.x + from[0], o.y + from[1]);
  await page.mouse.down();
  for (let i = 1; i <= steps; i++) {
    const t = i / steps;
    await page.mouse.move(o.x + from[0] + (to[0] - from[0]) * t, o.y + from[1] + (to[1] - from[1]) * t);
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

const selection = (page: Page) => page.locator('#surface');
const item = (page: Page, label: string) => page.locator('.context-menu-item', { has: page.locator('.context-menu-label', { hasText: new RegExp(`^${label}$`) }) });

test('right-clicking selects what is under the pointer and opens the menu', async ({ page }) => {
  await click(page, 60, 50, { button: 'right' });
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1');
  await expect(page.locator('.context-menu')).toBeVisible();
  // One element: no Align; Ungroup needs a container with children; Paste needs a copy.
  await expect(item(page, 'Align')).toHaveAttribute('aria-disabled', 'true');
  await expect(item(page, 'Ungroup')).toHaveAttribute('aria-disabled', 'true');
  await expect(item(page, 'Paste')).toHaveAttribute('aria-disabled', 'true');
  await expect(item(page, 'Cut')).not.toHaveAttribute('aria-disabled', 'true');

  // Escape closes the menu without changing anything; a click outside closes it too.
  await page.keyboard.press('Escape');
  await expect(page.locator('.context-menu')).toHaveCount(0);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1');
  await click(page, 60, 50, { button: 'right' });
  await expect(page.locator('.context-menu')).toBeVisible();
  await page.mouse.click(5, 5);
  await expect(page.locator('.context-menu')).toHaveCount(0);
});

test('Align Rights from the menu aligns to the primary selection', async ({ page }) => {
  await click(page, 60, 50);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1');
  await click(page, 60, 112, { modifiers: ['Shift'] });
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1 e2');

  // Right-clicking a selected element keeps the selection.
  await click(page, 60, 112, { button: 'right' });
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1 e2');
  await item(page, 'Align').hover();
  await item(page, 'Rights').click();
  const text = await saved(page);
  // The box's right edge is 120: the 80-wide button moves to 40.
  expect(text).toContain('<Button x:Name="ok" Canvas.Left="40" Canvas.Top="100"');
  expect(text).toContain('<Rectangle x:Name="box" Canvas.Left="20" Canvas.Top="20" Width="100" Height="60"');
});

test('the menu works from the keyboard', async ({ page }) => {
  await click(page, 60, 50);
  await click(page, 60, 112, { modifiers: ['Shift'] });
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1 e2');
  await click(page, 60, 112, { button: 'right' });
  // Down to Make Same Size (Cut has the focus; disabled Paste is skipped), into it, Both.
  await expect(item(page, 'Cut')).toBeFocused();
  const labels = ['Copy', 'Delete', 'Select Parent', 'Select All', 'Select', 'Order', 'Align', 'Make Same Size'];
  for (let i = 0; i < labels.length; i++) await page.keyboard.press('ArrowDown');
  await expect(item(page, 'Make Same Size')).toBeFocused();
  await page.keyboard.press('ArrowRight');
  await expect(item(page, 'Width')).toBeFocused();
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');
  const text = await saved(page);
  expect(text).toContain('<Button x:Name="ok" Canvas.Left="20" Canvas.Top="100" Width="100" Height="60"');
});

test('a marquee from empty space selects the elements inside it', async ({ page }) => {
  await drag(page, [8, 8], [140, 140]);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1 e2');
  await expect(page.locator('#selection-info')).toHaveText('2 controls selected');

  // Shift adds what a second marquee covers.
  await page.keyboard.down('Shift');
  await drag(page, [8, 240], [190, 380]);
  await page.keyboard.up('Shift');
  const ids = (await selection(page).getAttribute('data-selection'))!.split(' ');
  expect(ids.slice(0, 2)).toEqual(['e1', 'e2']);
  expect(ids).toHaveLength(3);

  // Selected elements still move as before.
  await page.mouse.click(5, 5);
});

// a GroupBox around a StackPanel. A drag from the GroupBox's empty area (below the panel) draws a marquee
// inside it instead of moving the GroupBox.
const GROUP = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="600" Height="400" Background="White">
    <GroupBox x:Name="group" Canvas.Left="40" Canvas.Top="40" Width="300" Height="250" Header="Group">
        <StackPanel x:Name="inner" VerticalAlignment="Top">
            <Button x:Name="one" Content="One" Width="80" HorizontalAlignment="Left"/>
            <Button x:Name="two" Content="Two" Width="80" HorizontalAlignment="Left"/>
        </StackPanel>
    </GroupBox>
</Canvas>
`;

test('a drag from the empty area of an unselected GroupBox draws a marquee inside it, not a move', async ({ page }) => {
  await server.stop();
  file = join(mkdtempSync(join(tmpdir(), 'designer-group-')), 'Group.xaml');
  writeFileSync(file, GROUP);
  server = await startServer(['--file', file]);
  await page.goto(server.url);
  await expect(page.locator('#outline-tree [role="treeitem"]')).toHaveCount(5);
  await drag(page, [330, 280], [20, 20]);
  // The marquee covers the two buttons inside the GroupBox: they are selected, and nothing moved.
  await expect(page.locator('#selection-info')).toHaveText('2 controls selected');
  await page.waitForTimeout(300);
  await expect(page.locator('body')).not.toHaveAttribute('data-dirty', 'true');
  expect(readFileSync(file, 'utf8')).toBe(GROUP);
});

test('a drag just outside a corner rotates the element around its centre, outside an edge skews it', async ({ page }) => {
  await click(page, 70, 50);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1');
  // "box" is 20,20 100x60 (centre 70,50); 10 px outside its top-left corner is the rotate zone.
  const o = await origin(page);
  await page.mouse.move(o.x + 10, o.y + 10);
  await expect(selection(page)).toHaveAttribute('data-transform-zone', 'rotate');
  // A quarter turn back: (10,10) is (-60,-40) from the centre, (30,110) is (-40,60).
  await drag(page, [10, 10], [30, 110]);
  let text = await saved(page);
  expect(text).toContain('RenderTransformOrigin="0.5,0.5"');
  expect(text).toMatch(/<RotateTransform Angle="-90"\/>/);

  // Below the middle of the bottom edge of "ok" (20,100 80x24) a drag along it skews: 12 against half the height, 45.
  // (Escape first: next to the turned box the press would start its own skew.)
  await page.keyboard.press('Escape');
  await expect(selection(page)).toHaveAttribute('data-selection', 'e0');
  await click(page, 60, 112);
  // (Its id moved on: the transform's elements now come before it in the document.)
  await expect(page.locator('#selection-info')).toHaveText(/^ok \(Button\)/);
  await page.mouse.move(o.x + 60, o.y + 134);
  await expect(selection(page)).toHaveAttribute('data-transform-zone', 'skewX');
  await drag(page, [60, 134], [72, 134]);
  text = await saved(page);
  expect(text).toMatch(/<SkewTransform AngleX="45"\/>/);
  expect(text).toMatch(/<RotateTransform Angle="-90"\/>/);
});

test('a click where the rotate and skew zones or a handle of the selection lie over another element selects that element', async ({ page }) => {
  // "box" is 20,20 100x60, "ok" right under it at 20,100 80x24: its bottom handles and zones reach over the gap and into "ok".
  await click(page, 60, 112);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e2');
  // 10 px above the middle of the top edge of "ok" is its skew zone, and nothing but the root is there: the root.
  const o = await origin(page);
  await page.mouse.move(o.x + 60, o.y + 90);
  await expect(selection(page)).toHaveAttribute('data-transform-zone', 'skewX');
  await click(page, 60, 90);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e0');
  await click(page, 60, 112);
  // over "box", 21 px above "ok": out of reach; its top right corner's rotate zone is not over "box" either, so "ok" is moved next to it
  await expect(selection(page)).toHaveAttribute('data-selection', 'e2');
  await drag(page, [60, 112], [60, 93]);
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.mouse.move(o.x + 60, o.y + 72);
  await expect(selection(page)).toHaveAttribute('data-transform-zone', 'skewX');
  await click(page, 60, 72);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1');
});

test('Group Into a Grid, Escape selects the parent, Ungroup puts them back', async ({ page }) => {
  await drag(page, [8, 8], [140, 140]);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1 e2');
  await click(page, 60, 50, { button: 'right' });
  await item(page, 'Group Into').hover();
  await item(page, 'Grid').click();
  let text = await saved(page);
  // The element at the Grid's corner gets no Margin="0,0,0,0".
  expect(text).toMatch(/<Grid Canvas\.Left="20" Canvas\.Top="20" Width="100" Height="104">\s*<Rectangle x:Name="box"(?![^>]*Margin)[^>]*\/>\s*<Button x:Name="ok"[^>]*Margin="0,80,0,0"/);

  // The new Grid is selected; Escape selects its parent, the root.
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1');
  await page.keyboard.press('Escape');
  await expect(selection(page)).toHaveAttribute('data-selection', 'e0');

  // Undo brings the form back exactly.
  await page.keyboard.press('Control+Z');
  text = await saved(page);
  expect(text).toBe(readFileSync(FORM, 'utf8'));
});

test('a rail\'s size drop-down makes a column Auto and a row pixels', async ({ page }) => {
  // The grid (200,20 300x200; columns 100 and *, rows 50 and *) is a container: a click selects it.
  await click(page, 400, 150);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e3');
  const column = page.locator('.rail-columns .rail-size[data-index="1"]');
  await expect(column).toHaveAttribute('data-kind', 'star');
  await column.click();
  await expect(page.locator('.context-menu-item[data-command="star"]')).toHaveAttribute('aria-checked', 'true');
  await page.locator('.context-menu-item[data-command="auto"]').click();
  await expect(page.locator('.rail-columns .rail-size[data-index="1"]')).toHaveAttribute('data-kind', 'auto');

  await page.locator('.rail-rows .rail-size[data-index="1"]').click();
  await page.locator('.context-menu-item[data-command="pixel"]').click();
  const text = await saved(page);
  expect(text).toContain('<ColumnDefinition Width="100"/>\n            <ColumnDefinition Width="Auto"/>');
  // The second row is 200 - 50 = 150 high.
  expect(text).toContain('<RowDefinition Height="50"/>\n            <RowDefinition Height="150"/>');
});

test('scroll bars appear when zoomed in, and their thumb and track scroll the view', async ({ page }) => {
  const horizontal = page.locator('.scrollbar-horizontal');
  const vertical = page.locator('.scrollbar-vertical');
  // At 100% the 600x400 root fits.
  await expect(horizontal).toBeHidden();
  await expect(vertical).toBeHidden();

  await page.locator('#zoom-select').selectOption('4');
  await expect(horizontal).toBeVisible();
  await expect(vertical).toBeVisible();
  const before = Number(await horizontal.getAttribute('aria-valuenow'));

  // Drag the horizontal thumb 100 pixels right.
  const thumb = (await horizontal.locator('.scrollbar-thumb').boundingBox())!;
  await page.mouse.move(thumb.x + thumb.width / 2, thumb.y + 3);
  await page.mouse.down();
  await page.mouse.move(thumb.x + thumb.width / 2 + 50, thumb.y + 3, { steps: 3 });
  await page.mouse.move(thumb.x + thumb.width / 2 + 100, thumb.y + 3, { steps: 3 });
  await page.mouse.up();
  const dragged = Number(await horizontal.getAttribute('aria-valuenow'));
  expect(dragged).toBeGreaterThan(before + 50);

  // A click on the track below the thumb pages down; the rulers and the surface follow (one view).
  const track = (await vertical.boundingBox())!;
  const top = Number(await vertical.getAttribute('aria-valuenow'));
  await page.mouse.click(track.x + 6, track.y + track.height - 4);
  await expect.poll(async () => Number(await vertical.getAttribute('aria-valuenow'))).toBeGreaterThan(top + 50);

  // Nothing in the source changed.
  await expect(page.locator('body')).not.toHaveAttribute('data-dirty', 'true');
});

test('the document outline has the same menu', async ({ page }) => {
  await page.locator('#tb-outline').click();
  await page.locator('#outline-tree [role="treeitem"][data-id="e2"]').click({ button: 'right' });
  await expect(selection(page)).toHaveAttribute('data-selection', 'e2');
  await item(page, 'Layout').hover();
  await item(page, 'Reset Size').click();
  const text = await saved(page);
  expect(text).toContain('<Button x:Name="ok" Canvas.Left="20" Canvas.Top="100" Content="OK"/>');
});

test('Ctrl+A selects all and Ctrl+Shift+] brings to front', async ({ page }) => {
  await click(page, 60, 50);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1');
  await page.keyboard.press('Control+A');
  // The root's five children.
  await expect(page.locator('#selection-info')).toHaveText('5 controls selected');
  await click(page, 60, 50);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1');
  await page.keyboard.press('Control+Shift+BracketRight');
  const text = await saved(page);
  // The box is now the last child of the Canvas.
  expect(text).toMatch(/<Rectangle x:Name="box"[^>]*\/>\s*<\/Canvas>\s*$/);
});

test('Select All widens on a second press: first the siblings, then every element', async ({ page }) => {
  const info = page.locator('#selection-info');
  // The StackPanel's first TextBlock ("One", 200,250): its siblings are the three TextBlocks.
  await click(page, 220, 256);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e12');
  await page.keyboard.press('Control+A');
  await expect(info).toHaveText('3 controls selected');
  await expect(selection(page)).toHaveAttribute('data-selection', 'e12 e13 e14');
  // Again, the selection unchanged: every element of the document but the root (the outline's 9 rows less the Canvas).
  await page.keyboard.press('Control+A');
  await expect(info).toHaveText('8 controls selected');
  expect((await selection(page).getAttribute('data-selection'))!.split(' ').sort()).toEqual(['e1', 'e10', 'e11', 'e12', 'e13', 'e14', 'e2', 'e3']);

  // The context menu does the same: a new selection starts again from the siblings.
  await click(page, 220, 256);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e12');
  await click(page, 220, 256, { button: 'right' });
  await item(page, 'Select All').click();
  await expect(info).toHaveText('3 controls selected');
  await click(page, 220, 256, { button: 'right' });
  await expect(info).toHaveText('3 controls selected'); // right-clicking a selected element keeps the selection
  await item(page, 'Select All').click();
  await expect(info).toHaveText('8 controls selected');
});

test('the outline\'s Select All selects every row but the root', async ({ page }) => {
  await page.locator('#tb-outline').click();
  await page.locator('#outline-tree [role="treeitem"][data-id="e13"]').click({ button: 'right' });
  await expect(selection(page)).toHaveAttribute('data-selection', 'e13');
  await item(page, 'Select All').click();
  await expect(page.locator('#selection-info')).toHaveText('8 controls selected');
  await expect(page.locator('#outline-tree [role="treeitem"][aria-selected="true"]')).toHaveCount(8);
});

test('a Select All ends with any other selection: the same set chosen again widens only on a second press', async ({ page }) => {
  const info = page.locator('#selection-info');
  await click(page, 220, 256);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e12');
  await page.keyboard.press('Control+A');
  await expect(selection(page)).toHaveAttribute('data-selection', 'e12 e13 e14');
  // Something else is selected, then the same three TextBlocks again, by clicks.
  await click(page, 60, 50);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e1');
  await click(page, 220, 256);
  await expect(selection(page)).toHaveAttribute('data-selection', 'e12');
  await click(page, 220, 272, { modifiers: ['Shift'] });
  await expect(selection(page)).toHaveAttribute('data-selection', 'e12 e13');
  await click(page, 220, 288, { modifiers: ['Shift'] });
  await expect(selection(page)).toHaveAttribute('data-selection', 'e12 e13 e14');
  // Ctrl+A is a first press again: the siblings (the same three), not every element.
  await page.keyboard.press('Control+A');
  await expect(info).toHaveText('3 controls selected');
  await page.waitForTimeout(300);
  await expect(info).toHaveText('3 controls selected');
  // Pressed once more, it widens.
  await page.keyboard.press('Control+A');
  await expect(info).toHaveText('8 controls selected');
});

// Phase 16m: the rest of Visual Studio's rail menu, and the element menu's Grid Layout, on a Grid with children.
const ROWS = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="600" Height="400" Background="White">
    <Grid x:Name="grid" Canvas.Left="100" Canvas.Top="60" Width="300" Height="240" Background="AliceBlue">
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width="100"/>
            <ColumnDefinition/>
        </Grid.ColumnDefinitions>
        <Grid.RowDefinitions>
            <RowDefinition Height="60"/>
            <RowDefinition Height="2*"/>
            <RowDefinition/>
        </Grid.RowDefinitions>
        <Button x:Name="top" Content="Top"/>
        <Button x:Name="mid" Grid.Row="1" Content="Mid"/>
        <Button x:Name="low" Grid.Row="2" Grid.Column="1" Content="Low"/>
    </Grid>
</Canvas>
`;

test('the rail menu inserts, moves, deletes and selects rows, and Grid Layout moves to a cell', async ({ page }) => {
  await server.stop();
  file = join(mkdtempSync(join(tmpdir(), 'designer-rails-')), 'Rows.xaml');
  writeFileSync(file, ROWS);
  server = await startServer(['--file', file]);
  await page.goto(server.url);
  await expect(page.locator('#outline-tree [role="treeitem"]')).toHaveCount(5);
  await page.locator('#tb-outline').click();
  const outlineRow = (name: string) => page.locator(`#outline-tree .outline-row:has(.outline-name:text-is("${name}"))`);
  const rows = page.locator('.rail-rows .rail-size');
  // Each step waits for the rows the server sends back: a move keeps the count, so the count alone would let the
  // next click land on the rails of the step before.
  const run = async (index: number, label: string, sizes: string): Promise<void> => {
    await page.locator(`.rail-rows .rail-size[data-index="${index}"]`).click();
    await item(page, label).click();
    await expect.poll(() => rows.evaluateAll(els => els.map(e => (e as HTMLElement).dataset.size).join(' '))).toBe(sizes);
  };

  // Select Row: the children in row 1.
  await outlineRow('grid').click();
  await expect(rows).toHaveCount(3);
  await page.locator('.rail-rows .rail-size[data-index="1"]').click();
  await expect(item(page, 'Move Row Before')).not.toHaveAttribute('aria-disabled', 'true');
  await item(page, 'Select Row').click();
  await expect(page.locator('#selection-info')).toHaveAttribute('data-name', 'mid');
  await outlineRow('grid').click();
  await expect(rows).toHaveCount(3);

  await run(1, 'Insert Row Before', '60 2* 2* *'); // 60, 2*, 2*, *: mid and low move on
  await run(3, 'Insert Row After', '60 2* 2* * *'); // a row without a size at the end
  await run(0, 'Move Row After', '2* 60 2* * *'); // 2*, 60, …: top goes to row 1
  await run(2, 'Move Row Before', '2* 2* 60 * *'); // 2*, 2*, 60, …: mid back to row 1, top to row 2
  await page.locator('.rail-rows .rail-size[data-index="0"]').click();
  await expect(item(page, 'Move Row Before')).toHaveAttribute('aria-disabled', 'true');
  await page.keyboard.press('Escape');
  // The short last row's × stays clear of its drop-down (they overlapped, and a click on the drop-down removed the row).
  const size4 = (await page.locator('.rail-rows .rail-size[data-index="4"]').boundingBox())!;
  const remove4 = await page.locator('.rail-rows .rail-remove[data-index="4"]').boundingBox();
  expect(remove4 === null || remove4.y >= size4.y + size4.height).toBe(true);
  await run(4, 'Delete Row', '2* 2* 60 *');

  // Grid Layout > Move to Row and Column, from the outline's menu: low to the first cell.
  await outlineRow('low').click({ button: 'right' });
  await item(page, 'Grid Layout').hover();
  await item(page, 'Move to Row and Column').hover();
  await expect(item(page, 'Row 3, Column 1')).toHaveAttribute('aria-checked', 'true');
  await item(page, 'Row 0, Column 0').click();

  const text = await saved(page);
  expect(text).toBe(ROWS
    .replace('            <RowDefinition Height="60"/>\n            <RowDefinition Height="2*"/>\n            <RowDefinition/>\n',
      '            <RowDefinition Height="2*"/>\n            <RowDefinition Height="2*"/>\n            <RowDefinition Height="60"/>\n            <RowDefinition/>\n')
    .replace('<Button x:Name="top" Content="Top"/>', '<Button x:Name="top" Content="Top" Grid.Row="2"/>')
    .replace('<Button x:Name="low" Grid.Row="2" Grid.Column="1" Content="Low"/>', '<Button x:Name="low" Content="Low"/>'));

  // A locked Grid keeps its rows and columns: no rails.
  await outlineRow('grid').click();
  await expect(rows).toHaveCount(4);
  await outlineRow('grid').locator('.outline-lock').click();
  await expect(page.locator('#rail-layer')).toBeHidden();
  await outlineRow('grid').locator('.outline-lock').click();
  await expect(rows).toHaveCount(4);
});
