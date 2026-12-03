// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { transformAngle, transformZoneAt, transformedOutline } from '../src/transformadorner';

const box = { x: 100, y: 100, width: 80, height: 40 };

describe('transformZoneAt', () => {
  it('rotates just outside a corner, skews just outside the middle of an edge', () => {
    expect(transformZoneAt(box, { x: 90, y: 90 }, 1)).toEqual({ kind: 'rotate' });
    expect(transformZoneAt(box, { x: 140, y: 90 }, 1)).toEqual({ kind: 'skewX', edge: 'top' });
    expect(transformZoneAt(box, { x: 140, y: 150 }, 1)).toEqual({ kind: 'skewX', edge: 'bottom' });
    expect(transformZoneAt(box, { x: 190, y: 120 }, 1)).toEqual({ kind: 'skewY', edge: 'right' });
  });

  it('leaves the handles, the inside and the far away alone, in screen pixels at any zoom', () => {
    expect(transformZoneAt(box, { x: 98, y: 98 }, 1)).toBeUndefined();
    expect(transformZoneAt(box, { x: 140, y: 120 }, 1)).toBeUndefined();
    expect(transformZoneAt(box, { x: 60, y: 60 }, 1)).toBeUndefined();
    expect(transformZoneAt(box, { x: 105, y: 90 }, 1)).toBeUndefined();
    expect(transformZoneAt(box, { x: 95, y: 95 }, 2)).toEqual({ kind: 'rotate' });
  });
});

describe('transformAngle', () => {
  it('turns by the angle the pointer went around the centre, on top of the angle there was', () => {
    // From straight above the centre (140,120) to straight right of it: a quarter turn.
    expect(transformAngle({ kind: 'rotate' }, box, { x: 140, y: 80 }, { x: 180, y: 120 }, 0)).toBe(90);
    expect(transformAngle({ kind: 'rotate' }, box, { x: 140, y: 80 }, { x: 180, y: 120 }, 30)).toBe(120);
    expect(transformAngle({ kind: 'rotate' }, box, { x: 140, y: 80 }, { x: 150, y: 81 }, 0, true)).toBe(15);
  });

  it('skews by the move along the edge against half the size', () => {
    expect(transformAngle({ kind: 'skewX', edge: 'bottom' }, box, { x: 140, y: 150 }, { x: 160, y: 150 }, 0)).toBe(45);
    expect(transformAngle({ kind: 'skewX', edge: 'top' }, box, { x: 140, y: 90 }, { x: 160, y: 90 }, 0)).toBe(-45);
    expect(transformAngle({ kind: 'skewY', edge: 'right' }, box, { x: 190, y: 120 }, { x: 190, y: 160 }, 0)).toBe(45);
  });
});

describe('transformedOutline', () => {
  it('turns the corners around the centre', () => {
    const [a] = transformedOutline(box, 90, 0, 0);
    expect(a!.x).toBeCloseTo(160);
    expect(a!.y).toBeCloseTo(80);
  });
});
