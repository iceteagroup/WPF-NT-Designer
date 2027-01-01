// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// The user's own snap lines: placed, moved and removed on the rulers, kept in the XAML.
const VIEW = `<UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             Width="400" Height="300">
    <Canvas x:Name="panel">
        <Border x:Name="moved" Canvas.Left="100" Canvas.Top="20" Width="80" Height="30"/>
        <Border x:Name="sized" Canvas.Left="40" Canvas.Top="60" Width="60" Height="30"/>
        <Border x:Name="free" Canvas.Left="120" Canvas.Top="100" Width="50" Height="30"/>
        <Canvas x:Name="box" Canvas.Left="100" Canvas.Top="140" Width="90" Height="60">
            <Border x:Name="inner" Canvas.Left="0" Canvas.Top="10" Width="20" Height="20"/>
        </Canvas>
    </Canvas>
</UserControl>
`;

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-snaplines-')), 'MainView.xaml');
  writeFileSync(file, VIEW);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1400, height: 800 });
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', /^[1-9]/);
});

test.afterEach(async () => {
  await server?.stop();
});

const surface = (page: Page) => page.locator('#surface');

// The page point of a design point.
async function at(page: Page, x: number, y: number): Promise<{ x: number; y: number }> {
  const box = (await surface(page).boundingBox())!;
  const zoom = Number(await surface(page).getAttribute('data-zoom'));
  const [scrollX, scrollY] = (await surface(page).getAttribute('data-scroll'))!.split(',').map(Number);
  return { x: box.x + (x - scrollX!) * zoom, y: box.y + (y - scrollY!) * zoom };
}

async function onRuler(page: Page, ruler: 'top' | 'left', position: number): Promise<{ x: number; y: number }> {
  const box = (await page.locator(`#ruler-${ruler}`).boundingBox())!;
  const point = await at(page, position, position);
  return ruler === 'top' ? { x: point.x, y: box.y + 10 } : { x: box.x + 10, y: point.y };
}

async function click(page: Page, ruler: 'top' | 'left', position: number): Promise<void> {
  const p = await onRuler(page, ruler, position);
  await page.mouse.click(p.x, p.y);
}

// Saves with Ctrl+S and waits until the file says it.
async function saved(page: Page, text: RegExp): Promise<void> {
  await page.locator('#surface').focus();
  await page.keyboard.press('Control+s');
  await expect.poll(() => readFileSync(file, 'utf8')).toMatch(text);
}

async function drag(page: Page, from: { x: number; y: number }, to: { x: number; y: number }): Promise<void> {
  await page.mouse.move(from.x, from.y);
  await page.mouse.down();
  await page.mouse.move((from.x + to.x) / 2, (from.y + to.y) / 2, { steps: 4 });
  await page.mouse.move(to.x, to.y, { steps: 4 });
}

test('a click on a ruler adds a snap line, its marker moves it with the controls on it, a click on the marker removes it', async ({ page }) => {
  await click(page, 'top', 100);
  await expect(surface(page)).toHaveAttribute('data-user-snap-lines', 'v100');
  await click(page, 'left', 250);
  await expect(surface(page)).toHaveAttribute('data-user-snap-lines', 'v100 h250');
  await saved(page, /d:SnapLines="V100;H250"/);

  await drag(page, await onRuler(page, 'top', 100), await onRuler(page, 'top', 110));
  await expect(surface(page)).toHaveAttribute('data-user-snap-lines', 'v110 h250');
  await page.mouse.up();
  await saved(page, /d:SnapLines="V110;H250"/);
  expect(readFileSync(file, 'utf8')).toMatch(/x:Name="moved" (Canvas\.Left="110"|AbsoluteLayout\.LayoutBounds="110,)/);

  await click(page, 'top', 110);
  await expect(surface(page)).toHaveAttribute('data-user-snap-lines', 'h250');
  await page.keyboard.press('Control+z');
  await expect(surface(page)).toHaveAttribute('data-user-snap-lines', 'v110 h250');
});

test('a line is dragged on the design surface, under a cursor of its own, with the controls on it; a click on it selects what is there', async ({ page }) => {
  await click(page, 'top', 100);
  await click(page, 'left', 250);
  await saved(page, /d:SnapLines="V100;H250"/);
  const cursor = () => page.locator('#overlay').evaluate(e => (e as HTMLElement).style.cursor);
  const hover = async (x: number, y: number): Promise<void> => {
    const p = await at(page, x, y);
    await page.mouse.move(p.x, p.y);
  };
  await hover(300, 250);
  await expect.poll(cursor).toBe('row-resize');
  await hover(300, 220);
  await expect.poll(cursor).toBe('default');
  await hover(100, 230);
  await expect.poll(cursor).toBe('col-resize');

  await drag(page, await at(page, 100, 230), await at(page, 115, 230));
  await expect(surface(page)).toHaveAttribute('data-user-snap-lines', 'v115 h250');
  expect(await cursor()).toBe('col-resize');
  await page.mouse.up();
  await saved(page, /d:SnapLines="V115;H250"/);
  // On the line by its left edge: moved. By its right edge, the left one free: moved too.
  expect(readFileSync(file, 'utf8')).toMatch(/x:Name="moved" (Canvas\.Left="115"|AbsoluteLayout\.LayoutBounds="115,)/);
  expect(readFileSync(file, 'utf8')).toMatch(/x:Name="sized" (Canvas\.Left="55"|AbsoluteLayout\.LayoutBounds="55,)/);

  const p = await at(page, 116, 35);
  await page.mouse.click(p.x, p.y);
  await expect(page.locator('#selection-info')).toHaveAttribute('data-name', 'moved');
  await expect(surface(page)).toHaveAttribute('data-user-snap-lines', 'v115 h250');
});

test('Escape while a marker is dragged leaves the line where it was', async ({ page }) => {
  await click(page, 'top', 200);
  await saved(page, /d:SnapLines="V200"/);
  await drag(page, await onRuler(page, 'top', 200), await onRuler(page, 'top', 260));
  await expect(surface(page)).toHaveAttribute('data-user-snap-lines', 'v260');
  await page.keyboard.press('Escape');
  await expect(surface(page)).toHaveAttribute('data-user-snap-lines', 'v200');
  await page.mouse.up();
  await expect(surface(page)).toHaveAttribute('data-user-snap-lines', 'v200');
});

test('two quick clicks add two lines, at another zoom too', async ({ page }) => {
  await page.selectOption('#zoom-select', '2');
  await expect(surface(page)).toHaveAttribute('data-zoom', '2');
  const first = await onRuler(page, 'top', 60);
  const second = await onRuler(page, 'top', 90);
  await page.mouse.click(first.x, first.y);
  await page.mouse.click(second.x, second.y);
  await expect(surface(page)).toHaveAttribute('data-user-snap-lines', 'v60 v90');
  await saved(page, /d:SnapLines="V60;V90"/);
});

test('a dragged control snaps to the line', async ({ page }) => {
  await click(page, 'top', 260);
  await saved(page, /d:SnapLines="V260"/);
  // "free" is at 120,100 and 50 wide: moved by 86 its right edge comes 4 short of the line.
  await page.mouse.click((await at(page, 145, 115)).x, (await at(page, 145, 115)).y);
  await expect(page.locator('#selection-info')).toHaveAttribute('data-name', 'free');
  await drag(page, await at(page, 145, 115), await at(page, 231, 115));
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', /^210 /);
  await page.mouse.up();
  await saved(page, /x:Name="free" (Canvas\.Left="210"|AbsoluteLayout\.LayoutBounds="210,)/);
});
