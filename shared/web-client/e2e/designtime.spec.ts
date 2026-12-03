// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { PNG } from 'pngjs';
import { startServer, type RunningServer } from './server';

// Phase 16p: d: property overrides on the surface, Set Design-Time Value in the Properties window, and the artboard
// toolbar (checkerboard background, orientation swap, Reload designer, Disable project code without a project).
const DESIGN = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
        mc:Ignorable="d" Width="400" Height="300" Background="White">
    <TextBlock Canvas.Left="20" Canvas.Top="20" FontSize="24" Foreground="Black" Text="{Binding Name}" d:Text="Design text"/>
    <Rectangle Canvas.Left="20" Canvas.Top="120" Width="100" Height="60" Fill="White" d:Fill="SteelBlue"/>
</Canvas>
`;
const SIZED = `<UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
        mc:Ignorable="d" d:DesignWidth="400" d:DesignHeight="300">
    <Grid/>
</UserControl>
`;
// No background: the root is transparent, so the artboard background shows everywhere.
const TRANSPARENT = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="200" Height="150"/>
`;
const STEEL_BLUE = [0x46, 0x82, 0xb4];

let server: RunningServer | undefined;
let file: string;

async function open(page: Page, text: string, nodes: string): Promise<void> {
  file = join(mkdtempSync(join(tmpdir(), 'designer-designtime-')), 'View.xaml');
  writeFileSync(file, text);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1100, height: 700 });
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', nodes);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
}

test.afterEach(async () => {
  await server?.stop();
  server = undefined;
});

// The colours of a rectangle of the screen.
async function pixels(page: Page, x: number, y: number, width: number, height: number): Promise<number[][]> {
  const data = PNG.sync.read(await page.screenshot({ clip: { x, y, width, height } })).data;
  const result: number[][] = [];
  for (let i = 0; i < data.length; i += 4) result.push([data[i]!, data[i + 1]!, data[i + 2]!]);
  return result;
}

async function frameOrigin(page: Page): Promise<{ x: number; y: number }> {
  const box = (await page.locator('#frame').boundingBox())!;
  return { x: box.x, y: box.y };
}

test('an element with d:Text shows the design-time text, and d:Fill the design-time fill', async ({ page }) => {
  await open(page, DESIGN, '3');
  const o = await frameOrigin(page);
  // Text="{Binding Name}" has no data: without d:Text the TextBlock would be empty. The design-time text is drawn.
  await expect.poll(async () => (await pixels(page, o.x + 20, o.y + 20, 120, 30)).filter(([r, g, b]) => r! < 96 && g! < 96 && b! < 96).length).toBeGreaterThan(30);
  await expect.poll(async () => (await pixels(page, o.x + 70, o.y + 150, 1, 1))[0]).toEqual(STEEL_BLUE);
  // Only the surface: the source is unchanged.
  expect(readFileSync(file, 'utf8')).toBe(DESIGN);
});

test('the Properties window marks a design-time value and Set Design-Time Value writes d:Name', async ({ page }) => {
  await open(page, DESIGN, '3');
  await page.click('#tb-properties');
  const o = await frameOrigin(page);
  await page.mouse.click(o.x + 30, o.y + 32);
  await expect(page.locator('#selection-info')).toHaveAttribute('data-count', '1');
  const text = page.locator('#properties .prop-row[data-name="Text"]');
  await expect(text).toHaveAttribute('data-design-time', 'true');
  await expect(text.locator('.prop-design-time')).toHaveText('d: Design text');

  // The rows the Layout and Text blocks take over are listed with Show all properties on (Phase 16d).
  await page.click('#prop-show-all');
  // Right-click a property: Set Design-Time Value… writes d:FontSize; the row then shows it.
  const fontSize = page.locator('#properties .prop-row[data-name="FontSize"]');
  await expect(fontSize).not.toHaveAttribute('data-design-time', 'true');
  await fontSize.locator('label').click({ button: 'right' });
  await page.locator('.context-menu-item[data-command="design-time"]').click();
  await expect(page.locator('#design-time-value')).toHaveValue('24');
  await page.fill('#design-time-value', '40');
  await page.click('#design-time-ok');
  await expect(fontSize.locator('.prop-design-time')).toHaveText('d: 40');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');

  // Clear Design-Time Value removes it.
  await fontSize.locator('label').click({ button: 'right' });
  await page.locator('.context-menu-item[data-command="clear-design-time"]').click();
  await expect(fontSize).not.toHaveAttribute('data-design-time', 'true');
});

test('the checkerboard artboard background is drawn, and kept for the user', async ({ page }) => {
  await open(page, TRANSPARENT, '1');
  const surface = page.locator('#surface');
  await expect(surface).toHaveAttribute('data-artboard', 'plain');
  const box = (await surface.boundingBox())!;
  // Two neighbouring squares of the checkerboard (16 px tiles), away from the root and the scroll bars.
  const x = box.x + Math.floor((box.width - 60) / 16) * 16;
  const y = box.y + Math.floor((box.height - 60) / 16) * 16;
  const squares = async (): Promise<string> => {
    const [a] = await pixels(page, x + 4, y + 4, 1, 1);
    const [b] = await pixels(page, x + 12, y + 4, 1, 1);
    return `${a!.join(',')} ${b!.join(',')}`;
  };
  const plain = await squares();
  expect(plain.split(' ')[0]).toBe(plain.split(' ')[1]);

  await page.click('#tb-artboard');
  const item = page.locator('.context-menu-item[data-command="checkerboard"]');
  await expect(item).toHaveAttribute('aria-checked', 'false');
  // No project: Disable project code is not available.
  await expect(page.locator('.context-menu-item[data-command="project-code"]')).toHaveAttribute('aria-disabled', 'true');
  await item.click();
  await expect(surface).toHaveAttribute('data-artboard', 'checkerboard');
  await expect.poll(squares).toBe('255,255,255 204,204,204');

  // Kept: the page loads again with the checkerboard (the server's settings folder).
  await page.goto(server!.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-artboard', 'checkerboard');
  await expect.poll(squares).toBe('255,255,255 204,204,204');

  await page.click('#tb-artboard');
  await page.locator('.context-menu-item[data-command="checkerboard"]').click();
  await expect(surface).toHaveAttribute('data-artboard', 'plain');
  await expect.poll(squares).toBe(plain);
});

test('the orientation button swaps the design width and height', async ({ page }) => {
  await open(page, SIZED, '2');
  const size = page.locator('#size-select');
  await expect(size).toHaveAttribute('data-value', '400x300');
  await page.click('#size-swap');
  await expect(size).toHaveAttribute('data-value', '300x400');
  await expect.poll(() => readFileSync(file, 'utf8')).toBe(SIZED); // unsaved: the buffer changed, not the file
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.click('#size-swap');
  await expect(size).toHaveAttribute('data-value', '400x300');
});

test('Reload designer loads the document again in a new surface host', async ({ page }) => {
  await open(page, DESIGN, '3');
  const surface = page.locator('#surface');
  const frames = Number(await surface.getAttribute('data-frames'));
  await page.click('#tb-artboard');
  await page.locator('.context-menu-item[data-command="reload"]').click();
  await expect.poll(async () => Number(await surface.getAttribute('data-frames')), { timeout: 30_000 }).toBeGreaterThan(frames);
  await expect(page.locator('body')).not.toHaveAttribute('data-reloading', 'true');
  const o = await frameOrigin(page);
  await expect.poll(async () => (await pixels(page, o.x + 70, o.y + 150, 1, 1))[0]).toEqual(STEEL_BLUE);
});

// The Visibility toggle (show hidden controls) works from the value the surface uses: d:Visibility over Visibility.
test('the show-hidden toggle follows d:Visibility over the real Visibility', async ({ page }) => {
  await open(page, `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
        mc:Ignorable="d" Width="400" Height="300" Background="White">
    <Rectangle Canvas.Left="20" Canvas.Top="20" Width="100" Height="60" Fill="SteelBlue" Visibility="Collapsed" d:Visibility="Visible"/>
    <Rectangle Canvas.Left="200" Canvas.Top="20" Width="100" Height="60" Fill="SteelBlue" d:Visibility="Collapsed"/>
</Canvas>
`, '3');
  const o = await frameOrigin(page);
  const at = async (x: number): Promise<number[]> => (await pixels(page, o.x + x, o.y + 50, 1, 1))[0]!;
  // Shown by default: both (the second is hidden at design time, and the toggle shows hidden controls).
  await expect.poll(() => at(70)).toEqual(STEEL_BLUE);
  await expect.poll(() => at(250)).toEqual(STEEL_BLUE);
  await page.click('#tb-visibility');
  await expect(page.locator('#tb-visibility')).toHaveAttribute('aria-pressed', 'false');
  // Hidden controls hidden: the design-time value decides, not the real one.
  await expect.poll(() => at(250)).toEqual([0xff, 0xff, 0xff]);
  await expect.poll(() => at(70)).toEqual(STEEL_BLUE);
});

// Effects rendering (Phase 16p): the Artboard menu draws the surface with or without its effects; kept per user, and
// another page of the server follows the change at once.
test('the Effects rendering toggle draws the surface without and with its effects', async ({ page, context }) => {
  await open(page, `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="200" Height="120" Background="White">
    <Border Canvas.Left="20" Canvas.Top="20" Width="80" Height="40" Background="SteelBlue">
        <Border.Effect><DropShadowEffect Color="Black" ShadowDepth="12" BlurRadius="0" Opacity="1"/></Border.Effect>
    </Border>
</Canvas>
`, '2');
  const o = await frameOrigin(page);
  const shadow = async (): Promise<number> => (await pixels(page, o.x + 104, o.y + 64, 1, 1))[0]![0]!;
  await expect.poll(shadow).toBeLessThan(100);

  // A second page of the same server.
  const other = await context.newPage();
  await other.setViewportSize({ width: 1100, height: 700 });
  await other.goto(server!.url);
  await expect(other.locator('#tb-artboard')).toHaveAttribute('data-effects', 'on');

  await page.click('#tb-artboard');
  const item = page.locator('.context-menu-item[data-command="effects"]');
  await expect(item).toHaveAttribute('aria-checked', 'true');
  await item.click();
  await expect(page.locator('#tb-artboard')).toHaveAttribute('data-effects', 'off');
  await expect.poll(shadow).toBeGreaterThan(240);
  await expect(other.locator('#tb-artboard')).toHaveAttribute('data-effects', 'off');

  await page.click('#tb-artboard');
  await expect(item).toHaveAttribute('aria-checked', 'false');
  await item.click();
  await expect.poll(shadow).toBeLessThan(100);
  await expect(other.locator('#tb-artboard')).toHaveAttribute('data-effects', 'on');
  await other.close();
});

test('a checkerboard chosen on one page shows on another page of the server', async ({ page, context }) => {
  await open(page, TRANSPARENT, '1');
  const other = await context.newPage();
  await other.setViewportSize({ width: 1100, height: 700 });
  await other.goto(server!.url);
  await expect(other.locator('#surface')).toHaveAttribute('data-artboard', 'plain');
  await page.click('#tb-artboard');
  await page.locator('.context-menu-item[data-command="checkerboard"]').click();
  await expect(other.locator('#surface')).toHaveAttribute('data-artboard', 'checkerboard');
  await other.close();
});
