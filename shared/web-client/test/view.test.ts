// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { clampZoom, fitZoom, frameTransform, rulerStep, stepZoom, View } from '../src/view';

describe('view', () => {
  it('maps design units and screen pixels both ways', () => {
    const v = new View(2, 10, 20);
    expect(v.toScreen(60, 50)).toEqual({ x: 100, y: 60 });
    expect(v.toDesign(100, 60)).toEqual({ x: 60, y: 50 });
  });

  it('keeps the point under the cursor when zooming there', () => {
    const v = new View(1, 0, 0);
    v.zoomAt(4, { x: 200, y: 100 });
    expect(v.zoom).toBe(4);
    expect(v.toScreen(200, 100)).toEqual({ x: 200, y: 100 });
  });

  it('clamps and steps zoom within 25% to 800%', () => {
    expect(clampZoom(0.1)).toBe(0.25);
    expect(clampZoom(12)).toBe(8);
    expect(stepZoom(1, 1)).toBe(1.25);
    expect(stepZoom(1, -1)).toBe(0.75);
    expect(stepZoom(8, 1)).toBe(8);
    expect(stepZoom(0.25, -1)).toBe(0.25);
  });

  it('fits the root into the viewport', () => {
    expect(fitZoom({ width: 400, height: 300 }, { width: 832, height: 632 })).toBe(2);
    expect(fitZoom({ width: 4000, height: 3000 }, { width: 832, height: 632 })).toBe(0.25);
  });

  it('scales a stale frame until the new one arrives', () => {
    expect(frameTransform({ zoom: 1, scrollX: 0, scrollY: 0 }, { zoom: 1, scrollX: 0, scrollY: 0 })).toBe('');
    expect(frameTransform({ zoom: 1, scrollX: 0, scrollY: 0 }, { zoom: 2, scrollX: 10, scrollY: 0 })).toBe('matrix(2, 0, 0, 2, -20, 0)');
  });

  it('spaces ruler ticks for the zoom', () => {
    expect(rulerStep(1)).toBe(10);
    expect(rulerStep(8)).toBe(1);
    expect(rulerStep(0.25)).toBe(50);
  });

  it('notifies listeners only on change', () => {
    const v = new View();
    let calls = 0;
    v.onChange(() => calls++);
    v.set(1, 0, 0);
    v.set(2);
    v.scrollBy(10, 0);
    expect(calls).toBe(2);
    expect(v.scrollX).toBe(5);
  });
});
