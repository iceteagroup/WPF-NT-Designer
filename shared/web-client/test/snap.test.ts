// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import type { SnapLine } from '../../protocol-ts/src/protocol';
import { clampSize, cycleTarget, keepAspect, lockAxis, resizeBox, snapDropPoint, snapLineSpan, snapMove, snapPackageMove, snapResize, snapThreshold, tabTarget, toGrid } from '../src/snap';

const v = (offset: number, type: string, filter = 'edge', componentId = 'e1'): SnapLine => ({ componentId, orientation: 'vertical', offset, type, filter });
const h = (offset: number, type: string, filter = 'edge', componentId = 'e1'): SnapLine => ({ componentId, orientation: 'horizontal', offset, type, filter });

describe('snapping', () => {
  it('keeps the threshold at 8 screen pixels at every zoom', () => {
    expect(snapThreshold(1)).toBe(8);
    expect(snapThreshold(2)).toBe(4);
    expect(snapThreshold(0.5)).toBe(16);
  });

  it('snaps the left edge to a left line within the threshold', () => {
    const r = snapMove({ x: 25, y: 100, width: 50, height: 20 }, [v(20, 'left')], 8);
    expect(r.box.x).toBe(20);
    expect(r.lines.map(l => l.offset)).toEqual([20]);
  });

  it('does not snap beyond the threshold', () => {
    const r = snapMove({ x: 30, y: 100, width: 50, height: 20 }, [v(20, 'left')], 8);
    expect(r.box.x).toBe(30);
    expect(r.lines).toEqual([]);
  });

  it('only matches lines of the same edge type', () => {
    // A "right" line at 22 does not attract the left edge at 25; the right edge (75) is far from it.
    const r = snapMove({ x: 25, y: 100, width: 50, height: 20 }, [v(22, 'right')], 8);
    expect(r.box.x).toBe(25);
  });

  it('snaps to a line the user placed rather than to one that is about as near', () => {
    const user = [v(22, 'left', 'user', '$user'), v(22, 'right', 'user', '$user')];
    // 3 to the user's line, 2 to the sibling's edge: the user's wins. 1 to the edge: the edge wins.
    expect(snapMove({ x: 25, y: 100, width: 50, height: 20 }, [v(23, 'left'), ...user], 8).box.x).toBe(22);
    expect(snapMove({ x: 25, y: 100, width: 50, height: 20 }, [v(24, 'left'), ...user], 8).box.x).toBe(24);
    // Either edge meets it.
    expect(snapMove({ x: -30, y: 100, width: 50, height: 20 }, user, 8).box.x).toBe(-28);
  });

  it('snaps the right edge to a margin line', () => {
    const r = snapMove({ x: 10, y: 0, width: 50, height: 20 }, [v(62, 'right', 'margin')], 8);
    expect(r.box.x).toBe(12);
    expect(r.lines[0]!.filter).toBe('margin');
  });

  it('chooses the closest line and reports every line at that distance', () => {
    const r = snapMove({ x: 25, y: 0, width: 50, height: 20 }, [v(20, 'left'), v(27, 'left'), v(77, 'right', 'edge', 'e2')], 8);
    expect(r.box.x).toBe(27);
    expect(r.lines.map(l => l.componentId)).toEqual(['e1', 'e2']);
  });

  it('snaps horizontally and vertically independently', () => {
    const r = snapMove({ x: 25, y: 47, width: 50, height: 20 }, [v(20, 'left'), h(50, 'top')], 8);
    expect(r.box).toEqual({ x: 20, y: 50, width: 50, height: 20 });
    expect(r.lines.length).toBe(2);
  });

  it('snaps text baselines', () => {
    // Baseline 15 below the top: a box at y=30 has its baseline at 45; the line is at 47.
    const r = snapMove({ x: 0, y: 30, width: 50, height: 20 }, [h(47, 'baseline', 'baseline')], 8, 15);
    expect(r.box.y).toBe(32);
    expect(snapMove({ x: 0, y: 30, width: 50, height: 20 }, [h(47, 'baseline', 'baseline')], 8).box.y).toBe(30);
  });

  it('snaps a dragged box with a baseline to a baseline line (the drag package\'s baseline, Phase 16b)', () => {
    // A Label at 20,150 (45x24) with its text baseline 16 below its top, dragged towards a TextBox whose baseline is at
    // 52: moved to y=39 its baseline would be at 55, 3 units off, so it snaps up to y=36. The top line at 30 is 9 units
    // from the Label's top, beyond the threshold.
    const lines = [h(52, 'baseline', 'baseline', 'e2'), h(30, 'top', 'edge', 'e2')];
    const pkg = { preview: { frameSeq: 0, bounds: { x: 20, y: 150, width: 45, height: 24 } }, snapLines: lines, grid: { size: 8, snapToGrid: false }, baseline: 16 };
    const r = snapPackageMove(pkg, 100, -111, 8);
    expect(r.box).toEqual({ x: 120, y: 36, width: 45, height: 24 });
    expect(r.lines).toEqual([lines[0]]);
    // Without a baseline (a Border, or a package from before Phase 16b) the same move does not snap vertically.
    expect(snapPackageMove({ ...pkg, baseline: undefined }, 100, -111, 8).box.y).toBe(39);
    expect(snapPackageMove({ ...pkg, baseline: undefined }, 100, -111, 8).lines).toEqual([]);
  });

  it('puts a moved package on the grid only when the package says so', () => {
    const pkg = { preview: { frameSeq: 0, bounds: { x: 20, y: 20, width: 10, height: 10 } }, snapLines: [], grid: { size: 8, snapToGrid: true } };
    expect(snapPackageMove(pkg, 103, 30, 8).box).toEqual({ x: 120, y: 48, width: 10, height: 10 });
    expect(snapPackageMove({ ...pkg, grid: { size: 8, snapToGrid: false } }, 103, 30, 8).box).toEqual({ x: 123, y: 50, width: 10, height: 10 });
  });

  it('snaps a toolbox drop to left and top lines only, without a baseline', () => {
    const pkg = { snapLines: [v(20, 'left'), h(52, 'baseline', 'baseline'), h(30, 'bottom')], grid: { size: 8, snapToGrid: false } };
    const r = snapDropPoint(pkg, { x: 23, y: 33 }, 8);
    expect(r.box).toEqual({ x: 20, y: 33, width: 0, height: 0 });
  });

  it('resizes from each handle and keeps a minimum size', () => {
    const start = { x: 10, y: 10, width: 100, height: 50 };
    expect(resizeBox(start, 'bottomRight', 20, 10)).toEqual({ x: 10, y: 10, width: 120, height: 60 });
    expect(resizeBox(start, 'topLeft', 5, 5)).toEqual({ x: 15, y: 15, width: 95, height: 45 });
    expect(resizeBox(start, 'left', 500, 0)).toEqual({ x: 109, y: 10, width: 1, height: 50 });
    expect(resizeBox(start, 'top', 0, -5)).toEqual({ x: 10, y: 5, width: 100, height: 55 });
  });

  it('snaps only the edges a resize handle moves', () => {
    const lines = [v(125, 'right'), v(8, 'left'), h(58, 'bottom')];
    const r = snapResize({ x: 10, y: 10, width: 120, height: 50 }, 'right', lines, 8);
    expect(r.box).toEqual({ x: 10, y: 10, width: 115, height: 50 });
    const corner = snapResize({ x: 10, y: 10, width: 120, height: 50 }, 'topLeft', lines, 8);
    expect(corner.box).toEqual({ x: 8, y: 10, width: 122, height: 50 });
  });

  it('puts an axis no snapline catches on the grid', () => {
    expect(toGrid(13, 8)).toBe(16);
    expect(toGrid(13, 0)).toBe(13);
    // x is caught by the line at 20; y (47) goes to the grid (48).
    const r = snapMove({ x: 25, y: 47, width: 50, height: 20 }, [v(20, 'left')], 8, undefined, 8);
    expect(r.box).toEqual({ x: 20, y: 48, width: 50, height: 20 });
    expect(snapMove({ x: 25, y: 47, width: 50, height: 20 }, [], 8).box).toEqual({ x: 25, y: 47, width: 50, height: 20 });
  });

  it('puts the moving edges of a resize on the grid', () => {
    expect(snapResize({ x: 10, y: 10, width: 113, height: 50 }, 'bottomRight', [], 8, 8).box).toEqual({ x: 10, y: 10, width: 110, height: 54 }) // right 123 -> 120, bottom 60 -> 64;
    expect(snapResize({ x: 13, y: 10, width: 100, height: 50 }, 'left', [], 8, 8).box).toEqual({ x: 16, y: 10, width: 97, height: 50 });
  });
});

describe('drag modifiers and pointer gestures (Phase 16l)', () => {
  it('Shift keeps a move to the axis the pointer went further along', () => {
    expect(lockAxis(30, 4)).toEqual({ dx: 30, dy: 0, axis: 'x' });
    expect(lockAxis(-3, -25)).toEqual({ dx: 0, dy: -25, axis: 'y' });
    expect(lockAxis(10, -10)).toEqual({ dx: 10, dy: 0, axis: 'x' });
  });

  it('Shift keeps the aspect ratio of a corner resize, the opposite corner fixed', () => {
    const start = { x: 100, y: 100, width: 80, height: 40 };
    // Dragged further in x: the width sets the scale (1.5), the height follows.
    expect(keepAspect(start, 'bottomRight', resizeBox(start, 'bottomRight', 40, 5))).toEqual({ x: 100, y: 100, width: 120, height: 60 });
    // Dragged further in y (relative to the height): the height sets it (2).
    expect(keepAspect(start, 'bottomRight', resizeBox(start, 'bottomRight', 10, 40))).toEqual({ x: 100, y: 100, width: 160, height: 80 });
    // From the top-left: the bottom-right corner stays.
    expect(keepAspect(start, 'topLeft', resizeBox(start, 'topLeft', -40, 0))).toEqual({ x: 60, y: 80, width: 120, height: 60 });
    // Smaller keeps the ratio too.
    expect(keepAspect(start, 'topRight', resizeBox(start, 'topRight', -40, 0))).toEqual({ x: 100, y: 120, width: 40, height: 20 });
    // An edge handle is left alone.
    expect(keepAspect(start, 'right', { x: 100, y: 100, width: 150, height: 40 })).toEqual({ x: 100, y: 100, width: 150, height: 40 });
  });

  it('keeps the aspect ratio within MinWidth/MaxWidth and MinHeight/MaxHeight: the limit stops both sides', () => {
    const start = { x: 100, y: 100, width: 80, height: 40 };
    // MaxWidth 120: the width stops there and the height follows (60), whatever the pointer did.
    expect(keepAspect(start, 'bottomRight', resizeBox(start, 'bottomRight', 200, 10), undefined, { width: 120, height: Number.MAX_VALUE })).toEqual({ x: 100, y: 100, width: 120, height: 60 });
    // MinHeight 30 when shrinking: the height stops at 30 and the width follows (60); the top-left corner moves.
    expect(keepAspect(start, 'topLeft', resizeBox(start, 'topLeft', 60, 0), { width: 1, height: 30 })).toEqual({ x: 120, y: 110, width: 60, height: 30 });
  });

  it('keeps a resize within MinWidth/MaxWidth and MinHeight/MaxHeight, anchored on the fixed edges', () => {
    const min = { width: 40, height: 10 };
    const max = { width: 120, height: Number.MAX_VALUE };
    expect(clampSize({ x: 0, y: 0, width: 300, height: 30 }, 'right', min, max)).toEqual({ x: 0, y: 0, width: 120, height: 30 });
    expect(clampSize({ x: 0, y: 0, width: 5, height: 2 }, 'bottomRight', min, max)).toEqual({ x: 0, y: 0, width: 40, height: 10 });
    // From the left: the right edge (at 300) stays.
    expect(clampSize({ x: 100, y: 0, width: 200, height: 30 }, 'left', min, max)).toEqual({ x: 180, y: 0, width: 120, height: 30 });
    expect(clampSize({ x: 0, y: 50, width: 60, height: 3 }, 'top', min, max)).toEqual({ x: 0, y: 43, width: 60, height: 10 });
    // No limits: 1 x 1 at least.
    expect(clampSize({ x: 0, y: 0, width: 0.2, height: 999 }, 'right')).toEqual({ x: 0, y: 0, width: 1, height: 999 });
  });

  it('Alt+click cycles down the hit stack from the selected element and wraps', () => {
    const stack = ['e2', 'e1', 'e0'];
    expect(cycleTarget(stack, undefined)).toBe('e2');
    expect(cycleTarget(stack, 'e5')).toBe('e2');
    expect(cycleTarget(stack, 'e2')).toBe('e1');
    expect(cycleTarget(stack, 'e1')).toBe('e0');
    expect(cycleTarget(stack, 'e0')).toBe('e2');
    expect(cycleTarget([], 'e0')).toBeUndefined();
  });

  it('Tab and Shift+Tab walk the document order and wrap', () => {
    const order = ['e0', 'e1', 'e2'];
    expect(tabTarget(order, undefined, 1)).toBe('e0');
    expect(tabTarget(order, undefined, -1)).toBe('e2');
    expect(tabTarget(order, 'e1', 1)).toBe('e2');
    expect(tabTarget(order, 'e2', 1)).toBe('e0');
    expect(tabTarget(order, 'e0', -1)).toBe('e2');
  });
});

describe('snapLineSpan', () => {
  const others = new Map([['e1', { x: 10, y: 10, width: 50, height: 20 }]]);

  it('runs a vertical line from the aligned element to the dragged box, a little past both', () => {
    expect(snapLineSpan({ componentId: 'e1', orientation: 'vertical' }, others, { x: 10, y: 100, width: 40, height: 20 })).toEqual([6, 124]);
  });

  it('runs a horizontal line across both, and gives none for an element it does not know', () => {
    expect(snapLineSpan({ componentId: 'e1', orientation: 'horizontal' }, others, { x: 200, y: 10, width: 40, height: 20 })).toEqual([6, 244]);
    expect(snapLineSpan({ componentId: 'grid', orientation: 'horizontal' }, others, { x: 200, y: 10, width: 40, height: 20 })).toBeUndefined();
  });
});
