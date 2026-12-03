// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { copyFileSync, mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test } from '@playwright/test';
import { PNG } from 'pngjs';
import { decodeFrame, FrameFlags } from '../../protocol-ts/src/frames';
import { bgraPremultipliedToRgba, rectPixels } from '../../protocol-ts/src/pixels';
import { renderOnce, startServer } from './server';

// The status line above the surface is 24 CSS pixels high (styles.css).
const STATUS_HEIGHT = 24;

async function framesPainted(page: import('@playwright/test').Page): Promise<number> {
  return Number((await page.locator('#surface').getAttribute('data-frames')) ?? '0');
}

test('the client paints exactly what the server renders', async ({ page }) => {
  const server = await startServer(['--file', 'sample:basic']);
  try {
    await page.setViewportSize({ width: 800, height: 600 + STATUS_HEIGHT });
    await page.goto(server.url);
    await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
    const canvas = page.locator('#frame');
    expect(await canvas.evaluate((c: HTMLCanvasElement) => [c.width, c.height])).toEqual([800, 600]);

    const shot = PNG.sync.read(await canvas.screenshot());
    const expected = await renderOnce(['--file', 'sample:basic', '--render-size', '800x600']);
    expect([shot.width, shot.height]).toEqual([expected.width, expected.height]);

    // Server pixels are BGRA premultiplied and opaque; the screenshot is RGBA.
    let mismatches = 0;
    let first = '';
    for (let i = 0; i < expected.pixels.length; i += 4) {
      const same = shot.data[i] === expected.pixels[i + 2]
        && shot.data[i + 1] === expected.pixels[i + 1]
        && shot.data[i + 2] === expected.pixels[i]
        && shot.data[i + 3] === expected.pixels[i + 3];
      if (!same) {
        if (mismatches === 0) {
          const p = i / 4;
          first = ` first at (${p % expected.width}, ${Math.floor(p / expected.width)})`;
        }
        mismatches++;
      }
    }

    expect(mismatches, `pixels differing from the server render${first}`).toBe(0);
  } finally {
    await server.stop();
  }
});

test('a full 1920x1080 frame reaches the client in under 50 ms', async ({ page }) => {
  const server = await startServer(['--file', 'sample:large']);
  try {
    await page.setViewportSize({ width: 1920, height: 1080 + STATUS_HEIGHT });
    await page.goto(server.url);
    await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);

    // Warm frames: each resize sends viewport/set (after the 120 ms debounce) and gets a full frame back.
    const receive: number[] = [];
    const paint: number[] = [];
    const decode: number[] = [];
    const latency: number[] = [];
    const decoders: string[] = [];
    for (let i = 0; i < 6; i++) {
      const before = await framesPainted(page);
      await page.setViewportSize({ width: i % 2 === 0 ? 1919 : 1920, height: 1080 + STATUS_HEIGHT });
      await expect.poll(() => framesPainted(page)).toBeGreaterThan(before);
      const stats = await page.evaluate(() => (window as unknown as { designerStats: { lastFullFrameReceiveMs: number; lastPaintMs: number; lastDecodeMs?: number; lastPaintLatencyMs: number; decoder: string } }).designerStats);
      receive.push(stats.lastFullFrameReceiveMs);
      paint.push(stats.lastPaintMs);
      decode.push(stats.lastDecodeMs ?? NaN);
      latency.push(stats.lastPaintLatencyMs);
      decoders.push(stats.decoder);
    }

    // The last resize (i = 5) is back to exactly 1920x1080.
    const last = await page.evaluate(() => (window as unknown as { designerStats: { lastFrame: { width: number; height: number; bytes: number; compressed: boolean } } }).designerStats.lastFrame);
    expect([last.width, last.height]).toEqual([1920, 1080]);

    const median = (values: number[]) => [...values].sort((a, b) => a - b)[Math.floor(values.length / 2)]!;
    const receiveMedian = median(receive);
    const list = (values: number[]) => `${values.map(v => v.toFixed(1)).join(', ')} ms (median ${median(values).toFixed(1)} ms)`;
    // Phase 16i: the frame is decoded in the worker; the main thread only hands it over and puts its pixels.
    console.log(`full 1920x1080 frame: viewport/set to frame received ${list(receive)}; `
      + `main-thread time ${list(paint)}; worker decode ${list(decode)}; received to painted ${list(latency)}; `
      + `last frame ${last.bytes} payload bytes, ${last.compressed ? 'LZ4' : 'raw'}`);
    expect(decoders).toEqual(Array(6).fill('worker'));
    expect(receiveMedian).toBeLessThan(50);
  } finally {
    await server.stop();
  }
});

test('a zoom repaint decoded in the worker draws the same pixels as the main-thread decoder did', async ({ page }) => {
  const file = join(mkdtempSync(join(tmpdir(), 'designer-render-')), 'View.xaml');
  copyFileSync(resolve(dirname(fileURLToPath(import.meta.url)), 'golden', 'zoom.input.xaml'), file);
  const server = await startServer(['--file', file]);
  try {
    // Every binary frame the page receives, to decode here the old way (rectPixels + bgraPremultipliedToRgba).
    const frames: Buffer[] = [];
    page.on('websocket', ws => ws.on('framereceived', f => {
      if (typeof f.payload !== 'string') frames.push(f.payload);
    }));
    await page.setViewportSize({ width: 1100, height: 700 });
    await page.goto(server.url);
    await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', /^[1-9]/);
    await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
    const documentId = Number(await page.locator('body').getAttribute('data-document-id'));

    await page.selectOption('#zoom-select', '2');
    await expect(page.locator('#surface')).toHaveAttribute('data-frame-zoom', '2');
    // Let any frames still on their way arrive and be painted.
    let painted = -1;
    await expect.poll(async () => {
      const before = painted;
      painted = Number(await page.locator('#surface').getAttribute('data-frames'));
      await page.waitForTimeout(300);
      return before === painted && painted === Number(await page.locator('#surface').getAttribute('data-frames'));
    }).toBe(true);

    const stats = await page.evaluate(() => (window as unknown as { designerStats: { lastFrame: { seq: number } } }).designerStats.lastFrame);
    // The old decoder's result: the last full frame, then any partial frames after it, up to the last painted one.
    const decoded = frames.map(b => decodeFrame(new Uint8Array(b.buffer, b.byteOffset, b.byteLength)))
      .filter(f => f.header.documentId === documentId && (f.header.flags & FrameFlags.glyphLayer) === 0 && f.header.frameSeq <= stats.seq);
    const fullIndex = decoded.map(f => (f.header.flags & FrameFlags.fullFrame) !== 0).lastIndexOf(true);
    expect(fullIndex).toBeGreaterThanOrEqual(0);
    const full = decoded[fullIndex]!;
    expect(full.header.scale).toBe(2);
    const { viewportWidth: width, viewportHeight: height } = full.header;
    const expected = new Uint8ClampedArray(width * height * 4);
    for (const frame of decoded.slice(fullIndex)) {
      for (const rect of frame.rects) {
        const rgba = new Uint8ClampedArray(rect.width * rect.height * 4);
        bgraPremultipliedToRgba(rectPixels(frame.header, rect), rgba);
        for (let row = 0; row < rect.height; row++) {
          expected.set(rgba.subarray(row * rect.width * 4, (row + 1) * rect.width * 4), ((rect.y + row) * width + rect.x) * 4);
        }
      }
    }

    // The full frame went through the worker.
    expect(await page.evaluate(() => (window as unknown as { designerStats: { lastFullFrameDecoder: string } }).designerStats.lastFullFrameDecoder)).toBe('worker');
    const actual = await page.locator('#frame').evaluate((c: HTMLCanvasElement) =>
      ({ width: c.width, height: c.height, data: Array.from(c.getContext('2d')!.getImageData(0, 0, c.width, c.height).data) }));
    expect([actual.width, actual.height]).toEqual([width, height]);
    let mismatches = 0;
    let first = '';
    for (let i = 0; i < expected.length; i++) {
      if (actual.data[i] !== expected[i]) {
        if (mismatches === 0) first = ` first at (${(i >> 2) % width}, ${Math.floor((i >> 2) / width)})`;
        mismatches++;
      }
    }

    expect(mismatches, `canvas bytes differing from the old decoder${first}`).toBe(0);
  } finally {
    await server.stop();
  }
});
