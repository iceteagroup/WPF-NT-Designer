// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { copyFileSync, mkdtempSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { PNG } from 'pngjs';
import { startServer, type RunningServer } from './server';

// Phase 9 done-when: crisp from 25% to 800%, identical source from the same edit at 50/100/300%, grab handles constant
// on screen, rulers follow the zoom, the viewport selector works. zoom.input.xaml: a 600x400 white Canvas with a
// SteelBlue Rectangle at 20,20 100x60 and nothing else to snap to.
const here = dirname(fileURLToPath(import.meta.url));
const golden = (name: string): string => readFileSync(resolve(here, 'golden', name), 'utf8');
const STEEL_BLUE = [0x46, 0x82, 0xb4];
const WHITE = [0xff, 0xff, 0xff];

let server: RunningServer | undefined;
let file: string;

async function open(page: Page): Promise<void> {
  file = join(mkdtempSync(join(tmpdir(), 'designer-zoom-')), 'View.xaml');
  copyFileSync(resolve(here, 'golden', 'zoom.input.xaml'), file);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1100, height: 700 });
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', /^[1-9]/);
}

test.afterEach(async () => {
  await server?.stop();
  server = undefined;
});

async function zoomTo(page: Page, zoom: number): Promise<void> {
  await page.selectOption('#zoom-select', String(zoom));
  await expect(page.locator('#surface')).toHaveAttribute('data-zoom', String(zoom));
  // A frame rendered at the new zoom has arrived (not just the scaled old one).
  await expect(page.locator('#surface')).toHaveAttribute('data-frame-zoom', String(zoom));
}

async function origin(page: Page): Promise<{ x: number; y: number }> {
  const box = (await page.locator('#overlay').boundingBox())!;
  return { x: box.x, y: box.y };
}

async function pixel(page: Page, x: number, y: number): Promise<number[]> {
  const data = PNG.sync.read(await page.screenshot({ clip: { x, y, width: 1, height: 1 } })).data;
  return [data[0]!, data[1]!, data[2]!];
}

test('rendering is crisp at 25% and at 800%', async ({ page }) => {
  await open(page);
  const o = await origin(page);

  // 800%: the rectangle's left edge (x 20) is at screen 160, its top (y 20) at 160; neighbours are exact colours.
  await zoomTo(page, 8);
  expect(await pixel(page, o.x + 160, o.y + 300)).toEqual(STEEL_BLUE);
  expect(await pixel(page, o.x + 159, o.y + 300)).toEqual(WHITE);
  expect(await pixel(page, o.x + 300, o.y + 160)).toEqual(STEEL_BLUE);
  expect(await pixel(page, o.x + 300, o.y + 159)).toEqual(WHITE);

  // 25%: the rectangle covers screen 5..30 by 5..20.
  await zoomTo(page, 0.25);
  expect(await pixel(page, o.x + 5, o.y + 10)).toEqual(STEEL_BLUE);
  expect(await pixel(page, o.x + 4, o.y + 10)).toEqual(WHITE);
  expect(await pixel(page, o.x + 29, o.y + 19)).toEqual(STEEL_BLUE);
  expect(await pixel(page, o.x + 30, o.y + 19)).toEqual(WHITE);
});

for (const zoom of [0.5, 1, 3]) {
  test(`the same move at ${zoom * 100}% writes the same source`, async ({ page }) => {
    await open(page);
    if (zoom !== 1) await zoomTo(page, zoom);
    const o = await origin(page);
    // Press on the rectangle's centre (design 70,50) and move it by 130,100 design units.
    const x = o.x + 70 * zoom;
    const y = o.y + 50 * zoom;
    await page.mouse.click(x, y);
    await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e1');
    await page.mouse.move(x, y);
    await page.mouse.down();
    for (let i = 1; i <= 10; i++) {
      await page.mouse.move(x + 13 * zoom * i, y + 10 * zoom * i);
      await page.waitForTimeout(16);
    }

    await page.mouse.up();
    await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
    await page.keyboard.press('Control+S');
    await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
    expect(readFileSync(file, 'utf8')).toBe(golden('zoom.moved.xaml'));
  });
}

/** Solid white overlay pixels (a grab handle's fill) in a 24x24 CSS-pixel box around a point. */
async function handleFill(page: Page, x: number, y: number): Promise<number> {
  return page.evaluate(({ cx, cy }) => {
    const canvas = document.getElementById('overlay') as HTMLCanvasElement;
    const dpr = window.devicePixelRatio;
    const data = canvas.getContext('2d')!.getImageData(Math.round((cx - 12) * dpr), Math.round((cy - 12) * dpr), Math.round(24 * dpr), Math.round(24 * dpr)).data;
    let fill = 0;
    for (let i = 0; i < data.length; i += 4) if (data[i + 3] === 255 && data[i]! > 240 && data[i + 1]! > 240 && data[i + 2]! > 240) fill++;
    return fill;
  }, { cx: x, cy: y });
}

test('grab handles keep their size on screen at every zoom', async ({ page }) => {
  await open(page);
  const counts: number[] = [];
  for (const zoom of [0.5, 3]) {
    await zoomTo(page, zoom);
    const o = await origin(page);
    await page.mouse.click(o.x + 70 * zoom, o.y + 50 * zoom);
    await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e1');
    await page.waitForTimeout(150);
    // The bottom-right handle (design 120,80): a 7-pixel square with a 1-pixel border, so about 5x5 white inside.
    counts.push(await handleFill(page, 120 * zoom, 80 * zoom));
  }

  expect(counts[0]).toBeGreaterThanOrEqual(16);
  expect(counts[0]).toBeLessThanOrEqual(49);
  expect(Math.abs(counts[1]! - counts[0]!)).toBeLessThanOrEqual(6); // the same size, give or take anti-aliasing at a sub-pixel position
});

test('the rulers follow the zoom', async ({ page }) => {
  await open(page);
  await zoomTo(page, 2);
  const o = await origin(page);
  await page.mouse.click(o.x + 140, o.y + 100);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e1');
  const ruler = (await page.locator('#ruler-top').boundingBox())!;
  const highlight = await pixel(page, ruler.x + 40, ruler.y + 1);
  // The selection (design 20..120) covers screen 40..240 at 200%.
  await expect.poll(() => pixel(page, ruler.x + 40, ruler.y + 1)).not.toEqual(await pixel(page, ruler.x + 39, ruler.y + 1));
  expect(await pixel(page, ruler.x + 239, ruler.y + 1)).toEqual(highlight);
  expect(await pixel(page, ruler.x + 240, ruler.y + 1)).not.toEqual(highlight);
  expect(await pixel(page, ruler.x + 120, ruler.y + 1)).toEqual(highlight);
});

test('the viewport selector, Ctrl+wheel and Ctrl+0 change the zoom', async ({ page }) => {
  await open(page);
  const surface = page.locator('#surface');
  await page.selectOption('#zoom-select', 'fit');
  const fitted = Number(await surface.getAttribute('data-zoom'));
  const box = (await surface.boundingBox())!;
  // The 600x400 root with a 16 px margin, limited by the narrower side.
  expect(fitted).toBeCloseTo(Math.min((box.width - 32) / 600, (box.height - 32) / 400), 2);
  await expect(surface).toHaveAttribute('data-frame-zoom', String(fitted));

  await page.mouse.move(box.x + 100, box.y + 100);
  await page.keyboard.down('Control');
  await page.mouse.wheel(0, -200);
  await page.keyboard.up('Control');
  await expect.poll(async () => Number(await surface.getAttribute('data-zoom'))).toBeGreaterThan(fitted);

  await page.locator('#overlay').click({ position: { x: 500, y: 500 } });
  await page.keyboard.press('Control+0');
  await expect(surface).toHaveAttribute('data-zoom', '1');
  await expect(page.locator('#zoom-select')).toHaveValue('1');
});

// Fit stays chosen while the surface changes size (seen in VS Code: after resizing the Properties panel the page stayed
// at its old zoom, cut off, until Fit was chosen again); an explicit zoom is kept.
test('Fit fits again when the surface is resized; an explicit zoom stays', async ({ page }) => {
  await open(page);
  const surface = page.locator('#surface');
  const fits = async (): Promise<void> => {
    // The 600x400 root with its 16 px margin fits the surface as it is now, and a frame at that zoom has arrived.
    await expect.poll(async () => {
      const { width, height } = await surface.evaluate(e => ({ width: e.clientWidth, height: e.clientHeight }));
      const zoom = Number(await surface.getAttribute('data-zoom'));
      return Math.abs(zoom - Math.min((width - 32) / 600, (height - 32) / 400)) < 0.01 && 600 * zoom + 32 <= width + 1 && 400 * zoom + 32 <= height + 1;
    }).toBe(true);
    await expect.poll(async () => await surface.getAttribute('data-frame-zoom')).toBe(await surface.getAttribute('data-zoom'));
  };

  await page.selectOption('#zoom-select', 'fit');
  await expect(surface).toHaveAttribute('data-zoom-mode', 'fit');
  await fits();
  // The zoom box says Fit while it lasts.
  await expect(page.locator('#zoom-select')).toHaveValue('fit');
  const first = Number(await surface.getAttribute('data-zoom'));

  await page.setViewportSize({ width: 800, height: 520 });
  await expect.poll(async () => Number(await surface.getAttribute('data-zoom'))).toBeLessThan(first);
  await fits();
  const smaller = Number(await surface.getAttribute('data-zoom'));

  await page.setViewportSize({ width: 1400, height: 900 });
  await expect.poll(async () => Number(await surface.getAttribute('data-zoom'))).toBeGreaterThan(smaller);
  await fits();
  await expect(surface).toHaveAttribute('data-zoom-mode', 'fit');

  // 100% chosen: resizing keeps it.
  await page.selectOption('#zoom-select', '1');
  await expect(surface).toHaveAttribute('data-zoom-mode', 'manual');
  await expect(surface).toHaveAttribute('data-frame-zoom', '1');
  await page.setViewportSize({ width: 700, height: 480 });
  await expect.poll(async () => surface.evaluate(e => e.clientWidth)).toBeLessThan(700);
  await page.waitForTimeout(300);
  await expect(surface).toHaveAttribute('data-zoom', '1');
  await page.setViewportSize({ width: 1300, height: 850 });
  await page.waitForTimeout(300);
  await expect(surface).toHaveAttribute('data-zoom', '1');

  // Fit again, then a manual zoom (Ctrl+wheel) ends Fit too.
  await page.selectOption('#zoom-select', 'fit');
  await fits();
  const box = (await surface.boundingBox())!;
  await page.mouse.move(box.x + 100, box.y + 100);
  await page.keyboard.down('Control');
  await page.mouse.wheel(0, -200);
  await page.keyboard.up('Control');
  await expect(surface).toHaveAttribute('data-zoom-mode', 'manual');
  const wheeled = await surface.getAttribute('data-zoom');
  await page.setViewportSize({ width: 900, height: 600 });
  await page.waitForTimeout(300);
  await expect(surface).toHaveAttribute('data-zoom', wheeled!);
  await expect(page.locator('#zoom-select')).toHaveValue(wheeled!);

  // Fit again, then a scroll (the wheel) ends Fit too: the user moved the view; a resize keeps it.
  await page.selectOption('#zoom-select', 'fit');
  await fits();
  const fitted = await surface.getAttribute('data-zoom');
  await page.mouse.move(box.x + 100, box.y + 100);
  await page.mouse.wheel(0, 120);
  await expect(surface).toHaveAttribute('data-zoom-mode', 'manual');
  const scrolled = await surface.getAttribute('data-scroll');
  await page.setViewportSize({ width: 1200, height: 800 });
  await page.waitForTimeout(300);
  await expect(surface).toHaveAttribute('data-zoom', fitted!);
  await expect(surface).toHaveAttribute('data-scroll', scrolled!);
});

test('a new device pixel ratio is rendered at once (moving to another monitor)', async ({ page }) => {
  await open(page);
  const frameWidth = async (): Promise<number> =>
    page.evaluate(() => (window as unknown as { designerStats: { lastFrame?: { width: number } } }).designerStats.lastFrame?.width ?? 0);
  const surfaceWidth = async (): Promise<number> => page.locator('#surface').evaluate(e => e.clientWidth);
  await expect.poll(frameWidth).toBe(await surfaceWidth());

  // What the browser reports when the window moves to a 200% monitor. Headless Chromium raises no media-query change
  // for an emulated scale alone, so the window also changes size here (the client listens to both).
  const cdp = await page.context().newCDPSession(page);
  await cdp.send('Emulation.setDeviceMetricsOverride', { width: 1000, height: 700, deviceScaleFactor: 2, mobile: false });
  await expect(page.locator('#surface')).toHaveAttribute('data-dpr', '2');
  await expect.poll(async () => (await frameWidth()) === (await surfaceWidth()) * 2).toBe(true);
  await expect(page.locator('#surface')).toHaveAttribute('data-frame-zoom', '1');
});

test.describe('design size', () => {
  test('presets, a custom size and Auto write d:DesignWidth and d:DesignHeight on a root sized by its container', async ({ page }) => {
    const { writeFileSync: write, readFileSync: read, mkdtempSync: temp } = await import('node:fs');
    const { join: joinPath } = await import('node:path');
    const { tmpdir: tmp } = await import('node:os');
    await server?.stop();
    const view = joinPath(temp(joinPath(tmp(), 'designer-size-')), 'View.xaml');
    write(view, `<UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <Grid x:Name="grid" Background="White"/>
</UserControl>
`);
    server = await startServer(['--file', view]);
    await page.goto(server.url);
    const size = page.locator('#size-select');
    await expect(size).toHaveValue('auto');
    await expect(size).toBeEnabled();
    expect(await size.locator('option').allTextContents()).toEqual(['Auto', '640 × 480', '800 × 600', '1024 × 768', '1280 × 720', '1280 × 800', '1366 × 768', '1600 × 900', '1920 × 1080', 'Custom…']);

    const saved = async (): Promise<string> => {
      await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
      await page.keyboard.press('Control+S');
      await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
      return read(view, 'utf8');
    };

    await size.selectOption('1280x720');
    await expect(size).toHaveValue('1280x720');
    let text = await saved();
    expect(text).toContain('d:DesignWidth="1280"');
    expect(text).toContain('d:DesignHeight="720"');
    expect(text).toContain('mc:Ignorable="d"');

    // Custom: a small form; the new size shows in the list.
    await size.selectOption('custom');
    await page.fill('#size-width', '500');
    await page.fill('#size-height', '350');
    await page.locator('#size-custom button[type="submit"]').click();
    await expect(size).toHaveValue('500x350');
    await expect(size.locator('option[value="500x350"]')).toHaveText('500 × 350');
    text = await saved();
    expect(text).toContain('d:DesignWidth="500"');

    // Auto removes the design size.
    await size.selectOption('auto');
    await expect(size).toHaveValue('auto');
    text = await saved();
    expect(text).not.toContain('d:Design');

    // Undo goes back through the sizes, and the list follows the source.
    await page.keyboard.press('Control+Z');
    await expect(size).toHaveValue('500x350');
    await page.keyboard.press('Control+Z');
    await expect(size).toHaveValue('1280x720');
  });
});
