// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { copyFileSync, mkdtempSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test, type Locator, type Page } from '@playwright/test';
import { PNG } from 'pngjs';
import { startServer, type RunningServer } from './server';

// Phase 5 end to end: scripted gestures on the real server produce the expected source text. The form is the one the
// server's editing tests use (tests/WpfNT.Designer.Server.Tests/Editing/Form.xaml): a 600x400 Canvas with
//   e1 Rectangle "box" 20,20 100x60   e2 Button "ok" 20,100 80x24   e3 Grid "grid" 200,20 300x200 (columns 100/*, rows 50/*)
//   Border "frame" 20,250 150x100     StackPanel "stack" 200,250 width 150.
// Coordinates below are design units; at zoom 1 they are CSS pixels from the surface's top-left corner.

const here = dirname(fileURLToPath(import.meta.url));
const FORM = resolve(here, '../../../tests/WpfNT.Designer.Server.Tests/Editing/Form.xaml');

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-edit-')), 'Form.xaml');
  copyFileSync(FORM, file);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1000, height: 700 });
  await page.goto(server.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
  await expect(page.locator('#toolbox-items')).toHaveAttribute('data-items', /^[1-9]/);
  await expect(page.locator('#toolbox')).toBeVisible();
});

test.afterEach(async () => {
  await server?.stop();
});

async function origin(page: Page): Promise<{ x: number; y: number }> {
  const box = (await page.locator('#overlay').boundingBox())!;
  return { x: box.x, y: box.y };
}

/** Presses at a design point, moves in steps (one per display frame) and releases. */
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

/** Waits for the edit to land, saves with Ctrl+S and returns the file's text. */
async function saved(page: Page): Promise<string> {
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  return readFileSync(file, 'utf8');
}

async function select(page: Page, x: number, y: number, id: string): Promise<void> {
  const o = await origin(page);
  await page.mouse.click(o.x + x, o.y + y);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', id);
  // The grab handles arrive with glyphs/update, after selection/changed.
  await expect(page.locator('#surface')).toHaveAttribute('data-glyphs-for', id);
}

test('clicking selects a component and draws its glyphs', async ({ page }) => {
  await select(page, 60, 50, 'e1');
  await select(page, 60, 112, 'e2');
  // The left edge of the button's selection border (x = 20, 2 px wide) between two grab handles, in the accent colour.
  const o = await origin(page);
  // glyphs/update follows selection/changed, and the overlay paints on the next animation frame.
  await expect.poll(async () => {
    const pixel = PNG.sync.read(await page.screenshot({ clip: { x: o.x + 20, y: o.y + 104, width: 1, height: 1 } })).data;
    return [pixel[0], pixel[1], pixel[2]];
  }).toEqual([0x0b, 0x74, 0xde]);
  expect(await page.evaluate(() => (window as unknown as { designerStats: { overlayPaints: () => number } }).designerStats.overlayPaints())).toBeGreaterThan(0);
});

test('Tab selects the next element in the outline\'s order and wraps; Shift+Tab goes back (Phase 16l)', async ({ page }) => {
  // Before the surface was clicked, Tab is the browser's: it moves the focus and selects nothing.
  const selection = page.locator('#surface');
  await page.keyboard.press('Tab');
  await page.waitForTimeout(200);
  await expect(selection).not.toHaveAttribute('data-selection', /e/);
  // The outline's order: e0 Canvas, e1 box, e2 ok, e3 grid, e10 frame, e11 stack, e12..e14 its TextBlocks.
  await select(page, 60, 50, 'e1');
  for (const id of ['e2', 'e3', 'e10', 'e11', 'e12', 'e13', 'e14', 'e0', 'e1']) {
    await page.keyboard.press('Tab');
    await expect(selection).toHaveAttribute('data-selection', id);
  }

  for (const id of ['e0', 'e14', 'e13']) {
    await page.keyboard.press('Shift+Tab');
    await expect(selection).toHaveAttribute('data-selection', id);
  }

  // Escape walks up to the root; with the root selected it lets the keyboard go: Tab then moves the focus on, not the
  // selection.
  await page.keyboard.press('Escape');
  await expect(selection).toHaveAttribute('data-selection', 'e11');
  await page.keyboard.press('Escape');
  await expect(selection).toHaveAttribute('data-selection', 'e0');
  await page.keyboard.press('Escape');
  await page.keyboard.press('Tab');
  await page.waitForTimeout(200);
  await expect(selection).toHaveAttribute('data-selection', 'e0');
  await expect(page.locator('#surface')).not.toBeFocused();
  // A click on the surface takes the keys back.
  await select(page, 60, 50, 'e1');
  await page.keyboard.press('Shift+Tab');
  await expect(selection).toHaveAttribute('data-selection', 'e0');
  await page.keyboard.press('Shift+Tab');
  await expect(selection).toHaveAttribute('data-selection', 'e14');
  await page.keyboard.press('Shift+Tab');
  await expect(selection).toHaveAttribute('data-selection', 'e13');

  // With the focus on a toolbar button, Tab is the browser's again (it moves the focus) and selects nothing.
  await page.locator('#tb-outline').focus();
  await page.keyboard.press('Tab');
  await expect(selection).toHaveAttribute('data-selection', 'e13');
});

test('dragging moves a component on a Canvas', async ({ page }) => {
  await select(page, 60, 50, 'e1');
  await drag(page, [60, 50], [163, 80]);
  const text = await saved(page);
  expect(text).toContain('<Rectangle x:Name="box" Canvas.Left="123" Canvas.Top="50" Width="100" Height="60" Fill="SteelBlue"/>');
  // Everything else is untouched.
  expect(text.replace('Canvas.Left="123" Canvas.Top="50"', 'Canvas.Left="20" Canvas.Top="20"')).toBe(readFileSync(FORM, 'utf8'));
});

test('a drag snaps to the margin line of a sibling', async ({ page }) => {
  await select(page, 60, 50, 'e1');
  // Unsnapped the box would end at 95,170 with its right edge at 195: 3 units from the grid's margin line (200 - 8).
  await drag(page, [60, 50], [135, 200]);
  const text = await saved(page);
  expect(text).toContain('<Rectangle x:Name="box" Canvas.Left="92" Canvas.Top="170"');
});

test('a grab handle resizes a component', async ({ page }) => {
  await select(page, 60, 50, 'e1');
  await drag(page, [120, 80], [150, 105]);
  const text = await saved(page);
  expect(text).toContain('<Rectangle x:Name="box" Canvas.Left="20" Canvas.Top="20" Width="130" Height="85" Fill="SteelBlue"/>');
});

test('dropping on a Grid cell re-parents the component', async ({ page }) => {
  await select(page, 60, 112, 'e2');
  // The button's top-left lands at 320,108: column 1 starts at 300, row 1 at 70.
  await drag(page, [60, 112], [360, 120]);
  const text = await saved(page);
  expect(text).not.toContain('<Button x:Name="ok" Canvas.Left');
  const button = /<Button x:Name="ok"[^>]*\/>/.exec(text)![0];
  expect(button).toContain('Grid.Column="1"');
  expect(button).toContain('Grid.Row="1"');
  expect(button).toContain('Margin="20,38,0,0"');
  expect(text.indexOf(button)).toBeGreaterThan(text.indexOf('<Grid x:Name="grid"'));
  expect(text.indexOf(button)).toBeLessThan(text.indexOf('</Grid>'));
});

test('dragging a toolbox item adds a control where it is dropped', async ({ page }) => {
  const item = page.locator('.toolbox-item[data-item="wpf:Button"]');
  const from = (await item.boundingBox())!;
  const o = await origin(page);
  await page.mouse.move(from.x + 10, from.y + from.height / 2);
  await page.mouse.down();
  for (let i = 1; i <= 10; i++) {
    await page.mouse.move(from.x + 10 + (o.x + 450 - from.x - 10) * i / 10, from.y + from.height / 2 + (o.y + 330 - from.y - from.height / 2) * i / 10);
    await page.waitForTimeout(16);
  }

  await page.mouse.up();
  const text = await saved(page);
  expect(text.match(/<Button /g)?.length).toBe(2);
  expect(text).toMatch(/<Button Content="Button" Canvas.Left="450" Canvas.Top="330"[^>]*\/>/);
});

test('Delete removes the selection and Ctrl+Z brings it back', async ({ page }) => {
  await select(page, 60, 50, 'e1');
  await page.keyboard.press('Delete');
  let text = await saved(page);
  expect(text).not.toContain('x:Name="box"');
  await page.keyboard.press('Control+Z');
  text = await saved(page);
  expect(text).toBe(readFileSync(FORM, 'utf8'));
});

test('arrow keys nudge the selection', async ({ page }) => {
  await select(page, 60, 50, 'e1');
  await page.keyboard.press('ArrowRight');
  await page.keyboard.press('Shift+ArrowDown');
  await expect.poll(async () => {
    await page.keyboard.press('Control+S');
    return readFileSync(file, 'utf8');
  }).toContain('Canvas.Left="21" Canvas.Top="28"');
});

test('drag feedback keeps up with the display (60 fps)', async ({ page }) => {
  await select(page, 60, 50, 'e1');
  const o = await origin(page);
  // Playwright's mouse moves arrive about every 30 ms, slower than a display frame. So the press is real, and the
  // moves are dispatched in the page, one per animation frame (the display rate), for 120 frames.
  await page.evaluate(() => document.getElementById('overlay')!.addEventListener('pointerdown', e => { (window as unknown as { pid: number }).pid = e.pointerId; }, { once: true }));
  await page.mouse.move(o.x + 60, o.y + 50);
  await page.mouse.down();
  await page.mouse.move(o.x + 70, o.y + 60);
  await expect.poll(() => page.evaluate(() => (window as unknown as { designerStats: { editing: { drags: number } } }).designerStats.editing.drags)).toBe(1);
  const result = await page.evaluate(({ ox, oy }) => new Promise<{ frames: number; ms: number; paints: number }>(done => {
    const w = window as unknown as { pid: number; designerStats: { overlayPaints: () => number } };
    const overlay = document.getElementById('overlay')!;
    const paints0 = w.designerStats.overlayPaints();
    let frame = 0;
    let t0 = 0;
    const step = (t: number): void => {
      if (frame === 0) t0 = t;
      if (frame === 120) {
        // Let the last move's paint happen, then report.
        requestAnimationFrame(t1 => done({ frames: frame, ms: t1 - t0, paints: w.designerStats.overlayPaints() - paints0 }));
        return;
      }

      overlay.dispatchEvent(new PointerEvent('pointermove', { pointerId: w.pid, clientX: ox + 70 + frame, clientY: oy + 60 + frame, bubbles: true }));
      frame++;
      requestAnimationFrame(step);
    };
    requestAnimationFrame(step);
  }), { ox: o.x, oy: o.y });
  await page.mouse.up();

  const editing = await page.evaluate(() => (window as unknown as { designerStats: { editing: { maxDragMoveMs: number; dragMoves: number } } }).designerStats.editing);
  const fps = result.paints / (result.ms / 1000);
  console.log(`drag: ${result.frames} display frames in ${result.ms.toFixed(0)} ms, ${result.paints} overlay paints (${fps.toFixed(1)} fps), slowest move ${editing.maxDragMoveMs.toFixed(2)} ms`);
  // Every display frame with a pointer move gets a repainted overlay, and each move costs far less than a frame.
  expect(result.paints).toBeGreaterThanOrEqual(result.frames - 2);
  expect(editing.maxDragMoveMs).toBeLessThan(8);
  expect(fps).toBeGreaterThanOrEqual(55);
});

// Phase 16b: snapping and the artboard's snapping buttons.

interface SnapStats {
  editing: { drags: number; dragBaseline?: number; dragSnapLines?: { componentId: string; type: string; offset: number }[] };
  gridLines: () => { spacing: number; vertical: number; horizontal: number };
}

const snapStats = (page: Page): Promise<SnapStats['editing']> =>
  page.evaluate(() => (window as unknown as { designerStats: SnapStats }).designerStats.editing);

/** Whether a row of the overlay canvas (device pixels) is painted at a column in a green-dominant colour. */
function greenAt(page: Page, x: number, rows: number[]): Promise<boolean> {
  return page.evaluate(({ x, rows }) => {
    const canvas = document.getElementById('overlay') as HTMLCanvasElement;
    return rows.some(y => {
      const [r, g, b, a] = canvas.getContext('2d')!.getImageData(x, y, 1, 1).data;
      return a! > 128 && g! > r! + 40 && g! > b! + 20;
    });
  }, { x, rows });
}

/**
 * The distances between the vertical grid lines in a row of the overlay canvas: the first of the rows that is not a
 * horizontal grid line. Nothing is selected, so the overlay holds only the grid.
 */
function verticalLineGaps(page: Page, rows: number[]): Promise<number[]> {
  return page.evaluate(rows => {
    const canvas = document.getElementById('overlay') as HTMLCanvasElement;
    for (const y of rows) {
      const data = canvas.getContext('2d')!.getImageData(0, y, canvas.width, 1).data;
      const columns: number[] = [];
      let painted = 0;
      for (let x = 0; x < canvas.width; x++) {
        if (data[x * 4 + 3]! === 0) continue;
        painted++;
        if (x === 0 || data[(x - 1) * 4 + 3]! === 0) columns.push(x); // the first column of a line
      }

      if (columns.length >= 3 && painted < canvas.width / 2) return columns.slice(1).map((x, i) => x - columns[i]!);
    }

    return [];
  }, rows);
}

test('dragging a Label next to a TextBox snaps its text baseline to the TextBox\'s', async ({ page }) => {
  // Editing/Baseline.xaml: e1 Label "caption" at 20,150; e2 TextBox "input" at 120,40, width 160; e3 Border.
  await server.stop();
  file = join(mkdtempSync(join(tmpdir(), 'designer-baseline-')), 'Baseline.xaml');
  copyFileSync(resolve(here, '../../../tests/WpfNT.Designer.Server.Tests/Editing/Baseline.xaml'), file);
  server = await startServer(['--file', file]);
  await page.goto(server.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
  await select(page, 30, 160, 'e1');

  // Left of the TextBox, the Label's top at 37: its baseline is a unit or so from the TextBox's, closer than any
  // edge or margin line (the TextBox's top edge is at 40, its margin line above it at 32).
  const o = await origin(page);
  await page.mouse.move(o.x + 30, o.y + 160);
  await page.mouse.down();
  for (let i = 1; i <= 10; i++) {
    await page.mouse.move(o.x + 30 + 4 * i, o.y + 160 - 11.3 * i);
    await page.waitForTimeout(16);
  }

  await expect.poll(async () => (await snapStats(page)).dragSnapLines?.some(l => l.type === 'baseline' && l.componentId === 'e2') ?? false).toBe(true);
  const { dragBaseline, dragSnapLines } = await snapStats(page);
  expect(dragBaseline).toBeGreaterThan(5); // the Label's padding is above its text
  const line = dragSnapLines!.find(l => l.type === 'baseline')!;
  // The baseline snap line is drawn in its own colour (--snap-baseline, green), from the Label to just past the TextBox
  // (it ends 4 units after the TextBox's right edge at 280), not across the view.
  const rows: [number, number] = [Math.floor(line.offset), Math.floor(line.offset) + 1];
  await expect.poll(() => greenAt(page, 282, rows)).toBe(true);
  expect(await greenAt(page, 450, rows)).toBe(false);
  await page.mouse.up();

  const text = await saved(page);
  const top = Number(/<Label x:Name="caption"[^>]*Canvas\.Top="([\d.]+)"/.exec(text)![1]);
  // The committed position puts the Label's baseline on the TextBox's (to the whole design unit the drag rounds to).
  expect(Math.abs(top + dragBaseline! - line.offset)).toBeLessThanOrEqual(0.5);
  expect(top).not.toBe(37);
});

/**
 * Clicks a toolbar command: on the bar, or through the overflow menu when the bar is too narrow for it (at this
 * spec's 1000 px the last commands overflow since Phase 16p's Artboard menu and orientation button), closing the menu
 * again afterwards.
 */
async function clickCommand(page: Page, command: Locator): Promise<void> {
  if (await command.isVisible()) {
    await command.click();
    return;
  }
  await page.click('#toolbar-more');
  await expect(page.locator('#toolbar-menu')).toBeVisible();
  await command.click();
  await page.keyboard.press('Escape');
  await expect(page.locator('#toolbar-menu')).toBeHidden();
}

test('the snapping buttons: with grid snapping on a move lands on multiples of 8, with it off anywhere', async ({ page }) => {
  const snapGrid = page.locator('#tb-snap-grid');
  const snapLines = page.locator('#tb-snap-lines');
  // Visual Studio's defaults: no grid snapping, snap lines on.
  await expect(snapGrid).toHaveAttribute('aria-pressed', 'false');
  await expect(snapLines).toHaveAttribute('aria-pressed', 'true');
  // Snap lines off, so only the grid decides (the form's lines at 8, 12, 20 and 92 would otherwise win).
  await clickCommand(page, snapLines);
  await expect(snapLines).toHaveAttribute('aria-pressed', 'false');
  await clickCommand(page, snapGrid);
  await expect(snapGrid).toHaveAttribute('aria-pressed', 'true');

  // Unsnapped this move ends at 123,50 (see 'dragging moves a component on a Canvas').
  await select(page, 60, 50, 'e1');
  await drag(page, [60, 50], [163, 80]);
  let text = await saved(page);
  expect(text).toContain('<Rectangle x:Name="box" Canvas.Left="120" Canvas.Top="48" Width="100"');
  expect(await snapStats(page).then(s => s.dragSnapLines)).toEqual([]);

  // Grid snapping off: the same kind of move lands where the pointer puts it.
  await clickCommand(page, snapGrid);
  await expect(snapGrid).toHaveAttribute('aria-pressed', 'false');
  await select(page, 160, 78, 'e1');
  await drag(page, [160, 78], [173, 85]);
  text = await saved(page);
  expect(text).toContain('<Rectangle x:Name="box" Canvas.Left="133" Canvas.Top="55" Width="100"');
});

test('Show snapping grid draws the grid lines on the artboard, and they follow the zoom', async ({ page }) => {
  const show = page.locator('#tb-show-grid');
  await expect(show).toHaveAttribute('aria-pressed', 'false');
  const gridLines = () => page.evaluate(() => (window as unknown as { designerStats: SnapStats }).designerStats.gridLines());
  expect((await gridLines()).vertical).toBe(0);

  await clickCommand(page, show);
  await expect(show).toHaveAttribute('aria-pressed', 'true');
  // Lines every 8 design units over the 600x400 artboard: 76 vertical (0..600) and 51 horizontal (0..400).
  await expect.poll(gridLines).toEqual({ spacing: 8, vertical: 76, horizontal: 51 });
  // On screen at 100%, 8 pixels apart. Nothing is selected, so the overlay holds only the grid.
  await expect.poll(async () => (await verticalLineGaps(page, [100, 103, 106, 109])).slice(0, 20)).toEqual(Array(20).fill(8));

  // At 200% they are 16 pixels apart: the grid stays on the same design units.
  await page.selectOption('#zoom-select', '2');
  await expect(page.locator('#surface')).toHaveAttribute('data-zoom', '2');
  await expect.poll(async () => (await verticalLineGaps(page, [100, 103, 106, 109])).slice(0, 10)).toEqual(Array(10).fill(16));
  expect((await gridLines()).spacing).toBe(8);

  // Off again: no lines.
  await clickCommand(page, show);
  await expect(show).toHaveAttribute('aria-pressed', 'false');
  await expect.poll(async () => (await gridLines()).vertical).toBe(0);
});
