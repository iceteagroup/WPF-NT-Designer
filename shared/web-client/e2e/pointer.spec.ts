// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 16l: selecting what is underneath (Alt+click, the Select submenu), drag modifiers (Alt without snapping, Ctrl
// copies), panning, double-click for the default event's handler, F2 text editing and MaxWidth during a resize. The
// saved file is the spec. Coordinates are design units (CSS pixels from the surface's top-left at zoom 1):
//   e0 UserControl 500x400 > e1 Canvas "root" > e2 Grid "grid" 20,20 200x100 > e3 Button "ok" 20,20 60x24;
//   e4 Button "limited" 260,20 80x30 (MaxWidth 120); e5 Rectangle "box" 20,200 100x60; e6 Rectangle "other"
//   300,200 50x50; e7 TextBlock "label" 260,80.
const VIEW = `<UserControl x:Class="Sample.Views.Pointer"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             Width="500" Height="400">
    <Canvas x:Name="root" Background="White">
        <Grid x:Name="grid" Canvas.Left="20" Canvas.Top="20" Width="200" Height="100" Background="AliceBlue">
            <Button x:Name="ok" Width="60" Height="24" HorizontalAlignment="Left" VerticalAlignment="Top" Content="OK"/>
        </Grid>
        <Button x:Name="limited" Canvas.Left="260" Canvas.Top="20" Width="80" Height="30" MaxWidth="120" Content="Limited"/>
        <Rectangle x:Name="box" Canvas.Left="20" Canvas.Top="200" Width="100" Height="60" Fill="SteelBlue"/>
        <Rectangle x:Name="other" Canvas.Left="300" Canvas.Top="200" Width="50" Height="50" Fill="Orange"/>
        <TextBlock x:Name="label" Canvas.Left="260" Canvas.Top="80" Text="Hello"/>
    </Canvas>
</UserControl>
`;

const CODE = `using System.Windows;
using System.Windows.Controls;

namespace Sample.Views;

public partial class Pointer : UserControl
{
    public Pointer()
    {
        InitializeComponent();
    }
}
`;

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-pointer-')), 'Pointer.xaml');
  writeFileSync(file, VIEW);
  writeFileSync(`${file}.cs`, CODE);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1000, height: 700 });
  await page.goto(server.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', /^[1-9]/);
});

test.afterEach(async () => {
  await server?.stop();
});

const surface = (page: Page) => page.locator('#surface');
const item = (page: Page, label: string) => page.locator('.context-menu-item', { has: page.locator('.context-menu-label', { hasText: new RegExp(`^${label.replace(/[()]/g, '\\$&')}$`) }) });

async function origin(page: Page): Promise<{ x: number; y: number }> {
  const box = (await page.locator('#overlay').boundingBox())!;
  return { x: box.x, y: box.y };
}

async function click(page: Page, x: number, y: number, options: { modifiers?: ('Alt' | 'Control' | 'Shift')[]; button?: 'right' } = {}): Promise<void> {
  const o = await origin(page);
  // page.mouse has no modifiers option: the keys are held as a user does.
  for (const key of options.modifiers ?? []) await page.keyboard.down(key);
  await page.mouse.click(o.x + x, o.y + y, { button: options.button });
  for (const key of options.modifiers ?? []) await page.keyboard.up(key);
}

async function select(page: Page, x: number, y: number, id: string): Promise<void> {
  await click(page, x, y);
  await expect(surface(page)).toHaveAttribute('data-selection', id);
  await expect(surface(page)).toHaveAttribute('data-glyphs-for', id);
}

/** Presses at a design point, moves in steps and releases; `during` runs after the first step (a key held down, say). */
async function drag(page: Page, from: [number, number], to: [number, number], options: { during?: () => Promise<void>; button?: 'left' | 'middle' } = {}): Promise<void> {
  const o = await origin(page);
  await page.mouse.move(o.x + from[0], o.y + from[1]);
  await page.mouse.down({ button: options.button ?? 'left' });
  const steps = 10;
  for (let i = 1; i <= steps; i++) {
    const t = i / steps;
    await page.mouse.move(o.x + from[0] + (to[0] - from[0]) * t, o.y + from[1] + (to[1] - from[1]) * t);
    if (i === 1 && options.during) await options.during();
    await page.waitForTimeout(16);
  }

  await page.mouse.up({ button: options.button ?? 'left' });
}

async function saved(page: Page): Promise<string> {
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  return readFileSync(file, 'utf8');
}

async function scroll(page: Page): Promise<[number, number]> {
  const text = (await surface(page).getAttribute('data-scroll')) ?? '0,0';
  return text.split(',').map(Number) as [number, number];
}

test('Alt+click selects the Grid behind the Button, then what is under it; Ctrl+click still toggles multi-select', async ({ page }) => {
  await select(page, 40, 32, 'e3');
  await click(page, 40, 32, { modifiers: ['Alt'] });
  await expect(surface(page)).toHaveAttribute('data-selection', 'e2');
  await click(page, 40, 32, { modifiers: ['Alt'] });
  await expect(surface(page)).toHaveAttribute('data-selection', 'e1');
  await click(page, 40, 32, { modifiers: ['Alt'] });
  await expect(surface(page)).toHaveAttribute('data-selection', 'e0');
  // Wraps to the top again.
  await click(page, 40, 32, { modifiers: ['Alt'] });
  await expect(surface(page)).toHaveAttribute('data-selection', 'e3');

  // Ctrl+click adds and, on a selected element, takes it out again.
  await click(page, 300, 35, { modifiers: ['Control'] });
  await expect(surface(page)).toHaveAttribute('data-selection', 'e3 e4');
  await click(page, 300, 35, { modifiers: ['Control'] });
  await expect(surface(page)).toHaveAttribute('data-selection', 'e3');
  expect(readFileSync(file, 'utf8')).toBe(VIEW);
});

test('the context menu\'s Select submenu lists the Button and everything under it, and selects the Grid', async ({ page }) => {
  await click(page, 40, 32, { button: 'right' });
  await expect(surface(page)).toHaveAttribute('data-selection', 'e3');
  await item(page, 'Select').hover();
  const listed = page.locator('.context-menu').nth(1).locator('.context-menu-label');
  await expect(listed).toHaveText(['ok (Button)', 'grid (Grid)', 'root (Canvas)', 'UserControl']);
  await item(page, 'grid (Grid)').click();
  await expect(surface(page)).toHaveAttribute('data-selection', 'e2');
});

test('a drag snaps to a sibling\'s edge; with Alt held it lands off the snap line', async ({ page }) => {
  // The box's top (200 + 3) is 3 units from the other rectangle's top line (200): snapped there.
  await select(page, 60, 230, 'e5');
  await drag(page, [60, 230], [110, 233]);
  let text = await saved(page);
  expect(text).toContain('<Rectangle x:Name="box" Canvas.Left="70" Canvas.Top="200" Width="100" Height="60" Fill="SteelBlue"/>');

  // Alt held from the press: a drag, not a cycle, and no snapping.
  await page.keyboard.down('Alt');
  await drag(page, [110, 230], [160, 233]);
  await page.keyboard.up('Alt');
  text = await saved(page);
  expect(text).toContain('<Rectangle x:Name="box" Canvas.Left="120" Canvas.Top="203" Width="100" Height="60" Fill="SteelBlue"/>');
  await expect(surface(page)).toHaveAttribute('data-selection', 'e5');
});

test('a drag with Ctrl held at its end leaves the original and writes a copy, one undo step', async ({ page }) => {
  await select(page, 60, 230, 'e5');
  await drag(page, [60, 230], [160, 330], { during: () => page.keyboard.down('Control') });
  await page.keyboard.up('Control');
  const text = await saved(page);
  expect(text).toContain('<Rectangle x:Name="box" Canvas.Left="20" Canvas.Top="200" Width="100" Height="60" Fill="SteelBlue"/>');
  expect(text).toContain(`        <TextBlock x:Name="label" Canvas.Left="260" Canvas.Top="80" Text="Hello"/>
        <Rectangle x:Name="box1" Canvas.Left="120" Canvas.Top="300" Width="100" Height="60" Fill="SteelBlue"/>
    </Canvas>`);
  // The copy is selected; it has a name of its own (box1).
  await expect(surface(page)).toHaveAttribute('data-selection', 'e8');

  // One Ctrl+Z takes the copy away.
  await page.keyboard.press('Control+Z');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect.poll(() => readFileSync(file, 'utf8')).toBe(VIEW);

  // Ctrl held from the press on the selected element: it is not taken out of the selection, the drag copies.
  await select(page, 300, 35, 'e4');
  await page.keyboard.down('Control');
  await drag(page, [300, 35], [300, 135]);
  await page.keyboard.up('Control');
  const twice = await saved(page);
  expect(twice).toContain('<Button x:Name="limited" Canvas.Left="260" Canvas.Top="20" Width="80" Height="30" MaxWidth="120" Content="Limited"/>');
  // 100 units down, then snapped to the margin line 8 below the Grid's bottom (120).
  expect(twice).toContain('<Button x:Name="limited1" Canvas.Left="260" Canvas.Top="128" Width="80" Height="30" MaxWidth="120" Content="Limited"/>');
});

test('Space plus drag pans the view and selects nothing; so does the middle button', async ({ page }) => {
  await select(page, 450, 350, 'e1');
  const [x0, y0] = await scroll(page);
  await page.keyboard.down(' ');
  await expect(surface(page)).toHaveAttribute('data-space', 'true');
  await expect(page.locator('#overlay')).toHaveCSS('cursor', 'grab');
  await drag(page, [300, 300], [200, 250]);
  await page.keyboard.up(' ');
  const [x1, y1] = await scroll(page);
  expect([x1 - x0, y1 - y0]).toEqual([100, 50]);
  await expect(surface(page)).toHaveAttribute('data-selection', 'e1');

  // The middle button, over a control: it pans and the control is not selected.
  await drag(page, [300, 235], [350, 255], { button: 'middle' });
  const [x2, y2] = await scroll(page);
  expect([x2 - x1, y2 - y1]).toEqual([-50, -20]);
  await expect(surface(page)).toHaveAttribute('data-selection', 'e1');
  expect(readFileSync(file, 'utf8')).toBe(VIEW);
});

test('Space plus drag pans with the pointer over the surface when the zoom button kept the focus', async ({ page }) => {
  await page.locator('#zoom-in').click();
  await page.locator('#zoom-in').click();
  await expect(page.locator('#zoom-in')).toBeFocused();
  const zoom = await surface(page).getAttribute('data-zoom');
  const o = await origin(page);
  await page.mouse.move(o.x + 300, o.y + 300);
  const [x0, y0] = await scroll(page);
  await page.keyboard.down(' ');
  await expect(surface(page)).toHaveAttribute('data-space', 'true');
  await drag(page, [300, 300], [200, 250]);
  await page.keyboard.up(' ');
  const [x1, y1] = await scroll(page);
  expect(x1 - x0).toBeGreaterThan(0);
  expect(y1 - y0).toBeGreaterThan(0);
  // The button did not take the Space: the zoom is where it was.
  await expect(surface(page)).toHaveAttribute('data-zoom', zoom!);
  expect(readFileSync(file, 'utf8')).toBe(VIEW);
});

test('double-clicking a Button writes Click="limited_Click" and shows the handler in the code-behind', async ({ page }) => {
  await page.mouse.dblclick((await origin(page)).x + 300, (await origin(page)).y + 35);
  await expect(page.locator('body')).toHaveAttribute('data-last-handler', 'limited_Click');
  const code = page.locator('#source-dialog');
  await expect(code).toBeVisible();
  await expect(code.locator('.source-line.marked')).toContainText('private void limited_Click(');
  await code.locator('header button').click();
  expect(readFileSync(`${file}.cs`, 'utf8')).toContain('private void limited_Click(object sender, RoutedEventArgs e)');
  expect(await saved(page)).toContain('<Button x:Name="limited" Canvas.Left="260" Canvas.Top="20" Width="80" Height="30" MaxWidth="120" Content="Limited" Click="limited_Click"/>');
});

test('a double-click on a Button that is wired already opens its handler, whatever it is called', async ({ page }) => {
  await page.mouse.dblclick((await origin(page)).x + 300, (await origin(page)).y + 35);
  await expect(page.locator('body')).toHaveAttribute('data-last-handler', 'limited_Click');
  await page.locator('#source-dialog header button').click();
  await server.stop();
  writeFileSync(file, readFileSync(file, 'utf8').replace(/(<Button x:Name="limited"[^>]*?)( Click="[^"]*")?\/>/, '$1 Click="Buy"/>'));
  writeFileSync(`${file}.cs`, readFileSync(`${file}.cs`, 'utf8').replace('limited_Click', 'Buy'));
  const code = readFileSync(`${file}.cs`, 'utf8');
  server = await startServer(['--file', file]);
  await page.goto(server.url);
  await expect(surface(page)).toHaveAttribute('data-frames', /^[1-9]/);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', /^[1-9]/);
  await page.mouse.dblclick((await origin(page)).x + 300, (await origin(page)).y + 35);
  await expect(page.locator('body')).toHaveAttribute('data-last-handler', 'Buy');
  expect(readFileSync(`${file}.cs`, 'utf8')).toBe(code);
});

test('F2 on a Button edits its text in place: Enter writes Content, Escape leaves it unchanged; a Grid is refused', async ({ page }) => {
  await select(page, 300, 35, 'e4');
  await page.keyboard.press('F2');
  const box = page.locator('#text-edit');
  await expect(box).toBeVisible();
  await expect(box).toHaveValue('Limited');
  await expect(box).toBeFocused();
  // Over the Button's text, inside its bounds.
  const o = await origin(page);
  const b = (await box.boundingBox())!;
  expect(b.x - o.x).toBeGreaterThan(256);
  expect(b.y - o.y).toBeGreaterThan(16);
  expect(b.y - o.y).toBeLessThan(40);
  await box.fill('Changed');
  await page.keyboard.press('Enter');
  await expect(box).toHaveCount(0);
  expect(await saved(page)).toContain('<Button x:Name="limited" Canvas.Left="260" Canvas.Top="20" Width="80" Height="30" MaxWidth="120" Content="Changed"/>');

  // A text that starts with a brace is text, not a markup extension: written with the attribute escape {}.
  await page.keyboard.press('F2');
  await box.fill('{Binding}');
  await page.keyboard.press('Enter');
  await expect(box).toHaveCount(0);
  expect(await saved(page)).toContain('Content="{}{Binding}"/>');
  await page.keyboard.press('F2');
  await expect(box).toHaveValue('{Binding}');
  await box.fill('Changed');
  await page.keyboard.press('Enter');
  await expect(box).toHaveCount(0);
  expect(await saved(page)).toContain('Content="Changed"/>');

  // Escape: nothing is written.
  await page.keyboard.press('F2');
  await expect(box).toHaveValue('Changed');
  await box.fill('Never');
  await page.keyboard.press('Escape');
  await expect(box).toHaveCount(0);
  // Escape in the box does not reach the surface (it would select the parent).
  await expect(surface(page)).toHaveAttribute('data-selection', 'e4');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');

  // The context menu's Edit Text on a Grid: refused with a message, no box.
  await click(page, 150, 90, { button: 'right' });
  await expect(surface(page)).toHaveAttribute('data-selection', 'e2');
  await item(page, 'Edit Text').click();
  await expect(page.locator('#status')).toHaveText('Grid has no text to edit on the surface.');
  await expect(box).toHaveCount(0);
});

test('a resize stops at MaxWidth', async ({ page }) => {
  await select(page, 300, 35, 'e4');
  // The right handle (340, 35) dragged 100 units: the Button stops at its MaxWidth of 120.
  await drag(page, [340, 35], [440, 35]);
  expect(await saved(page)).toContain('<Button x:Name="limited" Canvas.Left="260" Canvas.Top="20" Width="120" Height="30" MaxWidth="120" Content="Limited"/>');
});

const HEADERS = `<UserControl x:Class="Sample.Views.Pointer"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             Width="500" Height="400">
    <Canvas Background="White">
        <Expander x:Name="more" Canvas.Left="20" Canvas.Top="20" Width="150" Header="More">
            <TextBlock Text="Inside" Height="80"/>
        </Expander>
        <TabControl x:Name="tabs" Canvas.Left="200" Canvas.Top="20" Width="250" Height="150">
            <TabItem x:Name="one" Header="One"/>
            <TabItem x:Name="two" Header="Two"/>
        </TabControl>
    </Canvas>
</UserControl>
`;

test('double-clicking an Expander header opens it and a TabItem header selects the tab: no handler is created', async ({ page }) => {
  // Its own document: e2 Expander "more" (20,20, closed), e4 TabControl "tabs" with e5 "one" and e6 "two".
  await server.stop();
  writeFileSync(file, HEADERS);
  server = await startServer(['--file', file]);
  await page.goto(server.url);
  await expect(surface(page)).toHaveAttribute('data-frames', /^[1-9]/);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', /^[1-9]/);

  await select(page, 60, 30, 'e2');
  const height = async (): Promise<number> => Number(((await page.locator('#selection-info').getAttribute('data-bounds')) ?? '0 0 0 0').split(' ')[3]);
  const closed = await height();
  await page.mouse.dblclick((await origin(page)).x + 60, (await origin(page)).y + 30);
  await expect.poll(height).toBeGreaterThan(closed + 50);

  // The second tab's header (where the outline's row puts it): the TabItem is selected, nothing is written.
  await page.click('#tb-outline');
  await page.locator('.outline-row[data-id="e6"]').click();
  await expect(surface(page)).toHaveAttribute('data-selection', 'e6');
  const [x, y, w, h] = ((await page.locator('#selection-info').getAttribute('data-bounds')) ?? '').split(' ').map(Number) as [number, number, number, number];
  await page.locator('.outline-row[data-id="e1"]').click();
  await expect(surface(page)).toHaveAttribute('data-selection', 'e1');
  await page.mouse.dblclick((await origin(page)).x + x + w / 2, (await origin(page)).y + y + h / 2);
  await expect(surface(page)).toHaveAttribute('data-selection', 'e6');
  await page.waitForTimeout(500);
  await expect(page.locator('body')).not.toHaveAttribute('data-last-handler', /.*/);
  await expect(page.locator('body')).not.toHaveAttribute('data-dirty', 'true');
  expect(readFileSync(file, 'utf8')).toBe(HEADERS);
});
