// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { copyFileSync, mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test, type Locator, type Page } from '@playwright/test';
import { PNG } from 'pngjs';
import { startServer, type RunningServer } from './server';

// Phase 5a: the designer shell (themes, rulers, toolbar, document outline) around the editing test form
// (tests/WpfNT.Designer.Server.Tests/Editing/Form.xaml): e1 Rectangle "box" 20,20 100x60; e2 Button "ok" 20,100 80x24;
// e3 Grid "grid" 200,20 300x200; e10 Border "frame" 20,250 150x100; e11 StackPanel "stack" with three TextBlocks.

const here = dirname(fileURLToPath(import.meta.url));
const FORM = resolve(here, '../../../tests/WpfNT.Designer.Server.Tests/Editing/Form.xaml');

// Colour tokens from styles.css.
const LIGHT = { chrome: [0xf5, 0xf5, 0xf5], highlight: [0xcc, 0xe4, 0xf7] };
const DARK = { chrome: [0x2b, 0x2b, 0x2b], highlight: [0x09, 0x47, 0x71] };

// Theme, zoom, toolbox, data, outline, properties, tab order, show hidden, artboard, XAML, split view and the three
// snapping buttons.
const COMMANDS = 14;

let server: RunningServer;

async function open(page: Page, width = 1100, height = 700): Promise<void> {
  const file = join(mkdtempSync(join(tmpdir(), 'designer-shell-')), 'Form.xaml');
  copyFileSync(FORM, file);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width, height });
  await page.goto(server.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '9');
}

test.afterEach(async () => {
  await server?.stop();
});

async function origin(page: Page): Promise<{ x: number; y: number }> {
  const box = (await page.locator('#overlay').boundingBox())!;
  return { x: box.x, y: box.y };
}

async function pixel(page: Page, x: number, y: number): Promise<number[]> {
  const data = PNG.sync.read(await page.screenshot({ clip: { x, y, width: 1, height: 1 } })).data;
  return [data[0]!, data[1]!, data[2]!];
}

/** A pixel of a ruler in its own coordinates (the top row/column, away from ticks and labels). */
async function rulerPixel(page: Page, ruler: Locator, at: number, horizontal: boolean): Promise<number[]> {
  const box = (await ruler.boundingBox())!;
  return horizontal ? pixel(page, box.x + at, box.y + 1) : pixel(page, box.x + 1, box.y + at);
}

async function select(page: Page, x: number, y: number, ids: string, modifiers: ('Shift')[] = []): Promise<void> {
  const o = await origin(page);
  for (const m of modifiers) await page.keyboard.down(m);
  await page.mouse.click(o.x + x, o.y + y);
  for (const m of modifiers) await page.keyboard.up(m);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', ids);
}

/** Checks that a ruler highlights exactly [start, end): the first and last pixels inside, the neighbours outside. */
async function expectHighlight(page: Page, id: 'ruler-top' | 'ruler-left', start: number, end: number, colors = LIGHT): Promise<void> {
  const ruler = page.locator(`#${id}`);
  const horizontal = id === 'ruler-top';
  await expect(ruler).toHaveAttribute('data-highlight', `${start} ${end}`);
  await expect.poll(() => rulerPixel(page, ruler, start, horizontal)).toEqual(colors.highlight);
  expect(await rulerPixel(page, ruler, end - 1, horizontal)).toEqual(colors.highlight);
  expect(await rulerPixel(page, ruler, start - 1, horizontal)).toEqual(colors.chrome);
  expect(await rulerPixel(page, ruler, end, horizontal)).toEqual(colors.chrome);
}

// The theme is an icon in the toolbar with a menu (Phase 9c).
async function chooseTheme(page: Page, theme: string): Promise<void> {
  await page.click('#tb-theme');
  await page.click(`#theme-menu [data-theme="${theme}"]`);
  await expect(page.locator('#theme-menu')).toBeHidden();
}

test('light and dark themes restyle the chrome but not the surface', async ({ page }) => {
  await open(page);
  await chooseTheme(page, 'light');
  const toolbar = page.locator('#toolbar');
  const o = await origin(page);
  const surfaceLight = await pixel(page, o.x + 60, o.y + 50);
  const toolbarLight = await toolbar.screenshot();
  const toolboxLight = await page.locator('#toolbox').screenshot();
  const tb = (await toolbar.boundingBox())!;
  expect(await pixel(page, tb.x + tb.width - 2, tb.y + 2)).toEqual(LIGHT.chrome);
  expect(await rulerPixel(page, page.locator('#ruler-top'), 5, true)).toEqual(LIGHT.chrome);

  await chooseTheme(page, 'dark');
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  await expect.poll(() => rulerPixel(page, page.locator('#ruler-top'), 5, true)).toEqual(DARK.chrome);
  expect(await pixel(page, tb.x + tb.width - 2, tb.y + 2)).toEqual(DARK.chrome);
  expect(Buffer.compare(await toolbar.screenshot(), toolbarLight)).not.toBe(0);
  expect(Buffer.compare(await page.locator('#toolbox').screenshot(), toolboxLight)).not.toBe(0);
  // The designed surface renders as the app would, whatever the designer's theme (SteelBlue rectangle).
  expect(await pixel(page, o.x + 60, o.y + 50)).toEqual(surfaceLight);
  expect(surfaceLight).toEqual([0x46, 0x82, 0xb4]);

  // The choice is remembered (the client removes the token from the address bar, so open the server's URL again).
  await page.goto(server.url);
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  await expect(page.locator('#theme-menu [data-theme="dark"]')).toHaveAttribute('aria-checked', 'true');
});

test('"Follow IDE" follows the host theme', async ({ page }) => {
  await open(page);
  await chooseTheme(page, 'ide');
  await page.emulateMedia({ colorScheme: 'dark' });
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  await page.emulateMedia({ colorScheme: 'light' });
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'light');
  await page.emulateMedia({ forcedColors: 'active' });
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'high-contrast');
});

test('the rulers highlight the exact extent of the selection', async ({ page }) => {
  await open(page);
  await expect(page.locator('#ruler-top')).toHaveAttribute('data-highlight', '');
  await select(page, 60, 50, 'e1');
  await expectHighlight(page, 'ruler-top', 20, 120);
  await expectHighlight(page, 'ruler-left', 20, 80);

  // A multi-selection highlights its overall extent.
  await select(page, 60, 112, 'e1 e2', ['Shift']);
  await expectHighlight(page, 'ruler-top', 20, 120);
  await expectHighlight(page, 'ruler-left', 20, 124);

  // In dark, the same pixels in the dark colours.
  await chooseTheme(page, 'dark');
  await expectHighlight(page, 'ruler-left', 20, 124, DARK);
});

test('the rulers follow a drag live', async ({ page }) => {
  await open(page);
  await select(page, 60, 50, 'e1');
  const o = await origin(page);
  await page.mouse.move(o.x + 60, o.y + 50);
  await page.mouse.down();
  // Moved 40 to the right (60..160: no snapline within 8 units), same top.
  for (let i = 1; i <= 8; i++) {
    await page.mouse.move(o.x + 60 + 5 * i, o.y + 50);
    await page.waitForTimeout(16);
  }

  await expectHighlight(page, 'ruler-top', 60, 160);
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', '60 20 100 60');
  await page.mouse.up();
  // After the commit the highlight stays where the component now is.
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await expectHighlight(page, 'ruler-top', 60, 160);
});

test('the selection info shows name, location and size, or the count', async ({ page }) => {
  await open(page);
  const info = page.locator('#selection-info');
  await expect(info).toHaveText('No selection');
  await select(page, 60, 112, 'e2');
  await expect(info).toHaveAttribute('data-bounds', '20 100 80 24');
  await expect(info).toHaveAttribute('data-name', 'ok');
  await expect(info).toContainText('ok (Button)');
  await expect(info).toContainText('X 20');
  await expect(info).toContainText('W 80');
  await select(page, 60, 50, 'e2 e1', ['Shift']);
  await expect(info).toHaveText('2 controls selected');
  await expect(info).toHaveAttribute('data-count', '2');
});

test('the toolbar moves commands into an overflow menu when narrow', async ({ page }) => {
  await open(page, 1100);
  const toolbar = page.locator('#toolbar');
  const more = page.locator('#toolbar-more');
  await expect(toolbar).toHaveAttribute('data-overflow', '0');
  await expect(more).toBeHidden();

  await page.setViewportSize({ width: 400, height: 700 });
  await expect(toolbar).not.toHaveAttribute('data-overflow', '0');
  await expect(more).toBeVisible();
  const overflowed = Number(await toolbar.getAttribute('data-overflow'));
  // No command is lost: each is either in the bar or in the menu.
  await expect(page.locator('#toolbar-commands > .tb-item')).toHaveCount(COMMANDS - overflowed);
  await expect(page.locator('#toolbar-menu > .tb-item')).toHaveCount(overflowed);
  // Everything visible stays inside the toolbar.
  const bar = (await toolbar.boundingBox())!;
  const moreBox = (await more.boundingBox())!;
  expect(moreBox.x + moreBox.width).toBeLessThanOrEqual(bar.x + bar.width);

  // A command in the menu still works.
  await more.click();
  await expect(page.locator('#toolbar-menu')).toBeVisible();
  await page.locator('#toolbar-menu #tb-outline').click();
  await expect(page.locator('#outline')).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(page.locator('#toolbar-menu')).toBeHidden();

  // Wide again (the outline panel is open now, so the bar needs more than the 1100 it started with; 1300 since the
  // three snapping buttons of Phase 16b).
  await page.setViewportSize({ width: 1300, height: 700 });
  await expect(toolbar).toHaveAttribute('data-overflow', '0');
  await expect(page.locator('#toolbar-commands > .tb-item')).toHaveCount(COMMANDS);
});

test('the toolbox and outline toggles show and hide their panels', async ({ page }) => {
  await open(page);
  await expect(page.locator('#toolbox')).toBeVisible();
  await expect(page.locator('#outline')).toBeHidden();
  await page.click('#tb-toolbox');
  await expect(page.locator('#toolbox')).toBeHidden();
  await expect(page.locator('#tb-toolbox')).toHaveAttribute('aria-pressed', 'false');
  await page.click('#tb-outline');
  await expect(page.locator('#outline')).toBeVisible();
  await expect(page.locator('#tb-outline')).toHaveAttribute('aria-pressed', 'true');
  // The surface keeps working after the layout change: the overlay sits on the new surface origin.
  await select(page, 60, 50, 'e1');
});

test('the document outline and the surface share the selection', async ({ page }) => {
  await open(page);
  await page.click('#tb-outline');
  const rows = page.locator('#outline-tree .outline-row');
  await expect(rows).toHaveCount(9);
  await expect(rows.nth(3)).toHaveText('Grid grid');

  // Outline to surface.
  await page.locator('.outline-row[data-id="e3"]').click();
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e3');
  await expect(page.locator('.outline-row[data-id="e3"]')).toHaveAttribute('aria-selected', 'true');
  await page.locator('.outline-row[data-id="e12"]').click({ modifiers: ['Shift'] });
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e3 e12');

  // Surface to outline.
  await select(page, 60, 50, 'e1');
  await expect(page.locator('.outline-row[data-id="e1"]')).toHaveAttribute('aria-selected', 'true');
  await expect(page.locator('.outline-row[aria-selected="true"]')).toHaveCount(1);

  // The outline follows edits.
  await page.keyboard.press('Delete');
  await expect(rows).toHaveCount(8);
  await expect(page.locator('.outline-row[data-id="e1"]')).toHaveText('Button ok');
});

test('the toolbar sits below the surface and shows icons with names for screen readers', async ({ page }) => {
  await open(page, 1100);
  const surface = (await page.locator('#surface').boundingBox())!;
  const bar = (await page.locator('#toolbar').boundingBox())!;
  expect(bar.y).toBeGreaterThanOrEqual(surface.y + surface.height - 1);
  for (const button of await page.locator('#toolbar-commands > button.tb-item').all()) {
    await expect(button.locator('svg')).toHaveCount(1);
    expect((await button.textContent())!.trim()).toBe('');
    expect(await button.getAttribute('aria-label')).toBeTruthy();
  }
});

test('the zoom slider and buttons follow and set the zoom', async ({ page }) => {
  await open(page, 1100);
  const slider = page.locator('#zoom-slider');
  await expect(slider).toHaveValue('0');
  await page.click('#zoom-in');
  await expect(page.locator('#surface')).toHaveAttribute('data-zoom', '1.25');
  expect(Number(await slider.inputValue())).toBeCloseTo(Math.log2(1.25), 2);
  await slider.fill('1');
  await expect(page.locator('#surface')).toHaveAttribute('data-zoom', '2');
  await expect(page.locator('#zoom-select')).toHaveValue('2');
  await page.click('#zoom-out');
  await expect(page.locator('#surface')).toHaveAttribute('data-zoom', '1.5');
});

test('the XAML button shows the source with the unsaved edits', async ({ page }) => {
  await open(page, 1100);
  await select(page, 60, 50, 'e1');
  await page.keyboard.press('ArrowRight');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.click('#tb-source');
  const dialog = page.locator('#source-dialog');
  await expect(dialog).toBeVisible();
  await expect(page.locator('#source-text')).toContainText('<Rectangle x:Name="box" Canvas.Left="21"');
  await dialog.locator('button').click();
  await expect(dialog).toBeHidden();
});
