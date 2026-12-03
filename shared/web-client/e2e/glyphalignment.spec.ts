// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { PNG } from 'pngjs';
import { startServer, type RunningServer } from './server';

// The selection border and grab handles stay on the rendered element whatever the zoom, the split view and the
// scroll position: at 150% the split view made the surface scroll, and the glyphs were then drawn above the element.

/** A tall form: a UserControl with a Grid of rows and columns; "target" (magenta) is low down in the second column. */
const TALL_FORM = `<UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="500" Height="900" Background="White">
  <Grid Margin="10">
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width="120" />
      <ColumnDefinition Width="*" />
    </Grid.ColumnDefinitions>
    <Grid.RowDefinitions>
      <RowDefinition Height="80" />
      <RowDefinition Height="80" />
      <RowDefinition Height="80" />
      <RowDefinition Height="80" />
      <RowDefinition Height="80" />
      <RowDefinition Height="80" />
      <RowDefinition Height="80" />
      <RowDefinition Height="*" />
    </Grid.RowDefinitions>
    <TextBlock Text="Name" />
    <TextBox Grid.Column="1" />
    <TextBlock Grid.Row="1" Text="Street" />
    <TextBox Grid.Row="1" Grid.Column="1" />
    <TextBlock Grid.Row="2" Text="City" />
    <TextBox Grid.Row="2" Grid.Column="1" />
    <TextBlock Grid.Row="3" Text="Country" />
    <TextBox Grid.Row="3" Grid.Column="1" />
    <TextBlock Grid.Row="4" Text="Phone" />
    <Border x:Name="target" Grid.Row="4" Grid.Column="1" Margin="20,10" Background="#FF00FF" />
    <TextBlock Grid.Row="5" Text="Mail" />
    <TextBox Grid.Row="5" Grid.Column="1" />
  </Grid>
</UserControl>
`;

let server: RunningServer | undefined;
/** The magenta Border's component id, read when it is first selected. */
let targetId = '';

test.afterEach(async () => {
  await server?.stop();
  server = undefined;
});

async function open(page: Page): Promise<void> {
  const file = join(mkdtempSync(join(tmpdir(), 'designer-glyphs-')), 'Tall.xaml');
  writeFileSync(file, TALL_FORM);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1200, height: 800 });
  await page.goto(server.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
}

async function zoomTo(page: Page, zoom: number): Promise<void> {
  await page.selectOption('#zoom-select', String(zoom));
  await expect(page.locator('#surface')).toHaveAttribute('data-zoom', String(zoom));
  await expect(page.locator('#surface')).toHaveAttribute('data-frame-zoom', String(zoom));
}

async function setSplit(page: Page, open: boolean): Promise<void> {
  if ((await page.locator('#tb-split').getAttribute('aria-pressed')) !== String(open)) await page.click('#tb-split');
  await expect(page.locator('#xaml-pane')).toBeVisible({ visible: open });
}

interface Box { left: number; top: number; right: number; bottom: number }

/** The magenta element as rendered on screen (page CSS pixels), with the overlay hidden; undefined when not in view. */
async function renderedTarget(page: Page): Promise<Box | undefined> {
  await page.locator('#overlay').evaluate((o: HTMLElement) => { o.style.visibility = 'hidden'; });
  const shot = await page.screenshot();
  await page.locator('#overlay').evaluate((o: HTMLElement) => { o.style.visibility = ''; });
  const png = PNG.sync.read(shot);
  const surface = (await page.locator('#surface').boundingBox())!;
  let box: Box | undefined;
  for (let y = Math.ceil(surface.y); y < surface.y + surface.height; y++) {
    for (let x = Math.ceil(surface.x); x < surface.x + surface.width; x++) {
      const i = (y * png.width + x) * 4;
      if (png.data[i]! > 245 && png.data[i + 1]! < 10 && png.data[i + 2]! > 245) {
        box = box
          ? { left: Math.min(box.left, x), top: Math.min(box.top, y), right: Math.max(box.right, x + 1), bottom: Math.max(box.bottom, y + 1) }
          : { left: x, top: y, right: x + 1, bottom: y + 1 };
      }
    }
  }

  return box;
}

/**
 * The primary selection border as shown on screen (page CSS pixels): the overlay's rows and columns that are mostly
 * accent-coloured, mapped from the overlay's bitmap to where the browser shows it (its CSS box).
 */
async function drawnSelection(page: Page): Promise<Box | undefined> {
  return page.evaluate(() => {
    const canvas = document.getElementById('overlay') as HTMLCanvasElement;
    const r = canvas.getBoundingClientRect();
    const data = canvas.getContext('2d')!.getImageData(0, 0, canvas.width, canvas.height).data;
    const accent = (i: number): boolean => data[i + 3]! > 200 && data[i + 2]! > 150 && data[i]! < 80 && data[i + 1]! > 60 && data[i + 1]! < 170;
    const rows = new Array<number>(canvas.height).fill(0);
    const columns = new Array<number>(canvas.width).fill(0);
    for (let y = 0; y < canvas.height; y++) {
      for (let x = 0; x < canvas.width; x++) {
        if (accent((y * canvas.width + x) * 4)) {
          rows[y]!++;
          columns[x]!++;
        }
      }
    }

    // The border's lines are the longest runs; handles add only a few pixels to a row or column.
    const lines = (counts: number[]): number[] => {
      const max = Math.max(...counts);
      if (max < 20) return [];
      return counts.flatMap((n, i) => n > max * 0.6 ? [i] : []);
    };
    const ys = lines(rows);
    const xs = lines(columns);
    if (ys.length === 0 || xs.length === 0) return undefined;
    // Each line is 2 device pixels wide, centred on the element's edge.
    const edge = (indices: number[], first: boolean): number => {
      const cluster = first ? indices.filter(i => i - indices[0]! < 4) : indices.filter(i => indices[indices.length - 1]! - i < 4);
      return (cluster[0]! + cluster[cluster.length - 1]! + 1) / 2;
    };
    const sx = r.width / canvas.width;
    const sy = r.height / canvas.height;
    return {
      left: r.left + edge(xs, true) * sx,
      top: r.top + edge(ys, true) * sy,
      right: r.left + edge(xs, false) * sx,
      bottom: r.top + edge(ys, false) * sy,
    };
  });
}

/** Waits for paints to settle, then checks the selection border coincides with the rendered element within 1 px. */
async function expectAligned(page: Page, what: string): Promise<void> {
  await expect(page.locator('#surface')).toHaveAttribute('data-glyphs-for', targetId);
  // The frame for the current view (no CSS-scaled stand-in) and the overlay's next paint.
  await page.waitForTimeout(400);
  await page.evaluate(() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r))));
  const element = await renderedTarget(page);
  const border = await drawnSelection(page);
  expect(element, `${what}: the element is in view`).toBeDefined();
  expect(border, `${what}: the selection border is drawn`).toBeDefined();
  for (const side of ['left', 'top', 'right', 'bottom'] as const) {
    expect(Math.abs(border![side] - element![side]), `${what}: ${side} (border ${border![side]}, element ${element![side]})`).toBeLessThanOrEqual(1);
  }
}

/** Selects the magenta element by clicking its middle on screen (the hit test then agrees with the frame). */
async function selectTarget(page: Page): Promise<void> {
  const box = await renderedTarget(page);
  expect(box, 'the element is in view').toBeDefined();
  await page.mouse.click((box!.left + box!.right) / 2, (box!.top + box!.bottom) / 2);
  // Whatever the click selected must be the element whose bounds the border is then compared with.
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', /^e\d+$/);
  targetId = (await page.locator('#surface').getAttribute('data-selection'))!;
  await expect(page.locator('#selection-info')).toHaveAttribute('data-name', 'target');
}

/** Wheels the surface until the element's top is near the surface's top (so it stays in view when the pane opens). */
async function bringNearTop(page: Page): Promise<void> {
  const surface = (await page.locator('#surface').boundingBox())!;
  await page.mouse.move(surface.x + surface.width / 2, surface.y + surface.height / 2);
  for (let i = 0; i < 40; i++) {
    const box = await renderedTarget(page);
    if (box && box.top > surface.y + 40 && box.top < surface.y + 120) return;
    await page.mouse.wheel(0, box && box.top <= surface.y + 40 ? -40 : 40);
    await page.waitForTimeout(200);
  }
}

for (const zoom of [1, 1.5, 2]) {
  test(`the selection glyphs stay on the element at ${zoom * 100}% with the split view, scrolling and toggling`, async ({ page }) => {
    await open(page);
    await zoomTo(page, zoom);
    await bringNearTop(page);
    await selectTarget(page);
    await expectAligned(page, 'selected, split view closed');

    // Opening the split view makes the surface shorter (it scrolls vertically at 150% and 200%); the glyphs drawn
    // before must follow at once, without a new selection or a scroll.
    await setSplit(page, true);
    await expectAligned(page, 'split view opened with the element selected');

    // Selecting the element again (the same selection) keeps them there.
    await selectTarget(page);
    await expectAligned(page, 'selected again in the split view');

    // The wheel scrolls the surface while the element is selected.
    const surface = (await page.locator('#surface').boundingBox())!;
    await page.mouse.move(surface.x + surface.width / 2, surface.y + 20);
    const scrolled = await page.locator('#surface').getAttribute('data-scroll');
    await page.mouse.wheel(0, 30);
    await expect(page.locator('#surface')).not.toHaveAttribute('data-scroll', scrolled!);
    await expectAligned(page, 'after a wheel scroll');

    // Closing the split view gives the surface its height back; opening it again takes it away.
    await setSplit(page, false);
    await expectAligned(page, 'split view closed');
    await setSplit(page, true);
    await expectAligned(page, 'split view reopened');
  });
}
