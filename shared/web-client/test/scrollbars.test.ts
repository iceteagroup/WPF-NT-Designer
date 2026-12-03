// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { scrollGeometry } from '../src/scrollbars';

describe('scrollGeometry', () => {
  it('hides the bar while the whole root is in view', () => {
    expect(scrollGeometry(-32, 700, 600, 32).visible).toBe(false);
    expect(scrollGeometry(0, 820, 600, 32).visible).toBe(false);
    expect(scrollGeometry(0, 600, 600, 32).visible).toBe(false);
    // Part of it out of view: shown, so it can be scrolled back.
    expect(scrollGeometry(0, 590, 600, 32).visible).toBe(true);
    expect(scrollGeometry(300, 820, 600, 32).visible).toBe(true);
  });

  it('covers the root with its margins and places the thumb by the scroll position', () => {
    // A 600-unit root at 400%: the viewport shows 200 units.
    const g = scrollGeometry(-8, 200, 600, 8);
    expect(g.visible).toBe(true);
    expect(g.min).toBe(-8);
    expect(g.max).toBe(608);
    expect(g.thumbStart).toBe(0);
    expect(g.thumbLength).toBeCloseTo(200 / 616);

    const end = scrollGeometry(408, 200, 600, 8);
    expect(end.thumbStart + end.thumbLength).toBeCloseTo(1);
  });

  it('widens the range to what the view shows, so the thumb does not jump', () => {
    const past = scrollGeometry(900, 200, 600, 8);
    expect(past.max).toBe(1100);
    expect(past.thumbStart + past.thumbLength).toBeCloseTo(1);
    const before = scrollGeometry(-300, 200, 600, 8);
    expect(before.min).toBe(-300);
    expect(before.thumbStart).toBe(0);
  });
});
