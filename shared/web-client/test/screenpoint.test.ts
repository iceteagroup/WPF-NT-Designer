// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it, vi } from 'vitest';
import { ScreenPoints } from '../src/screenpoint';

describe('ScreenPoints', () => {
  const target = { addEventListener: () => undefined };

  it('maps the point with the pointer event the page saw there just before', async () => {
    let now = 1000;
    const points = new ScreenPoints(target, () => now);
    points.seen({ screenX: 750, screenY: 415, clientX: 397, clientY: 325, time: now });
    now += 50;
    expect(await points.pagePoint(752, 414)).toEqual({ x: 399, y: 324 });
  });

  it('waits for the pointer event that comes after the message', async () => {
    const points = new ScreenPoints(target, () => 0);
    const point = points.pagePoint(750, 415);
    points.seen({ screenX: 300, screenY: 300, clientX: 10, clientY: 10, time: 0 });
    points.seen({ screenX: 750, screenY: 415, clientX: 397, clientY: 325, time: 0 });
    expect(await point).toEqual({ x: 397, y: 325 });
  });

  it('finds none when the drag ended elsewhere', async () => {
    vi.useFakeTimers();
    try {
      let now = 0;
      const points = new ScreenPoints(target, () => now);
      points.seen({ screenX: 750, screenY: 415, clientX: 397, clientY: 325, time: 0 });
      now = 5000;
      const old = points.pagePoint(750, 415);
      vi.advanceTimersByTime(1000);
      expect(await old).toBeUndefined();
      const far = points.pagePoint(100, 100);
      points.seen({ screenX: 750, screenY: 415, clientX: 397, clientY: 325, time: now });
      vi.advanceTimersByTime(1000);
      expect(await far).toBeUndefined();
    } finally {
      vi.useRealTimers();
    }
  });
});
