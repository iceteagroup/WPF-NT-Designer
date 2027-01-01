// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { DragPackage, SnapLine } from '../../protocol-ts/src/protocol';

/** A box in design units. */
export interface Box {
  x: number;
  y: number;
  width: number;
  height: number;
}

/** The result of snapping: the adjusted box and the lines it now sits on (drawn by the overlay). */
export interface Snapped {
  box: Box;
  lines: SnapLine[];
}

/** The snap distance in screen pixels. */
export const SNAP_PIXELS = 8;

/** Converts the screen snap distance to design units at a zoom (it stays 8 pixels on screen at every zoom). */
export function snapThreshold(zoom: number): number {
  return SNAP_PIXELS / zoom;
}

type Edge = 'left' | 'right' | 'top' | 'bottom' | 'baseline';

function edgeValue(box: Box, edge: Edge, baseline: number | undefined): number | undefined {
  switch (edge) {
    case 'left': return box.x;
    case 'right': return box.x + box.width;
    case 'top': return box.y;
    case 'bottom': return box.y + box.height;
    case 'baseline': return baseline === undefined ? undefined : box.y + baseline;
  }
}

/** The user's own line wins over a line at most this much nearer (design units). */
const USER_LINE_LEAD = 1;

// The best correction for one orientation: the smallest distance between one of the box's edges and a line of the
// same type, within the threshold; a line the user placed wins when it is about as near. Returns the correction and
// every line that matches it.
function best(box: Box, lines: readonly SnapLine[], edges: readonly Edge[], threshold: number, baseline: number | undefined): { delta: number; lines: SnapLine[] } | undefined {
  const near: { delta: number; line: SnapLine }[] = [];
  for (const line of lines) {
    if (!edges.includes(line.type as Edge)) continue;
    const value = edgeValue(box, line.type as Edge, baseline);
    if (value === undefined) continue;
    const delta = line.offset - value;
    if (Math.abs(delta) <= threshold) near.push({ delta, line });
  }

  const nearest = (from: typeof near): number | undefined => from.reduce<number | undefined>((d, n) => (d === undefined || Math.abs(n.delta) < Math.abs(d) - 1e-9 ? n.delta : d), undefined);
  const any = nearest(near);
  if (any === undefined) return undefined;
  const user = nearest(near.filter(n => n.line.filter === 'user'));
  const delta = user !== undefined && Math.abs(user) <= Math.abs(any) + USER_LINE_LEAD ? user : any;
  return { delta, lines: near.filter(n => Math.abs(n.delta - delta) < 1e-9).map(n => n.line) };
}

/** Rounds to the nearest grid line; a grid size of 0 (or less) leaves the value alone. */
export function toGrid(value: number, grid: number): number {
  return grid > 0 ? Math.round(value / grid) * grid : value;
}

/**
 * Snaps a moved box: horizontally by its left/right edges, vertically by top/bottom/baseline. With a grid size, an
 * axis that no snapline catches puts the box's top-left corner on the grid (snaplines win over the grid).
 */
export function snapMove(box: Box, lines: readonly SnapLine[], threshold: number, baseline?: number, grid = 0): Snapped {
  const vertical = lines.filter(l => l.orientation === 'vertical');
  const horizontal = lines.filter(l => l.orientation === 'horizontal');
  const x = best(box, vertical, ['left', 'right'], threshold, baseline);
  const y = best(box, horizontal, ['top', 'bottom', 'baseline'], threshold, baseline);
  return {
    box: {
      x: x ? box.x + x.delta : toGrid(box.x, grid),
      y: y ? box.y + y.delta : toGrid(box.y, grid),
      width: box.width,
      height: box.height,
    },
    lines: [...(x?.lines ?? []), ...(y?.lines ?? [])],
  };
}

/**
 * Snaps a move run with a drag package: the preview bounds (the union of the dragged components) move by the pointer
 * delta, and snap to the package's lines and grid. The package's baseline (the primary component's text baseline,
 * from the top of the preview bounds) matches the siblings' baseline lines (Phase 16b).
 */
export function snapPackageMove(pkg: Pick<DragPackage, 'preview' | 'snapLines' | 'grid' | 'baseline'>, dx: number, dy: number, threshold: number): Snapped {
  const union = pkg.preview.bounds;
  return snapMove({ x: union.x + dx, y: union.y + dy, width: union.width, height: union.height }, pkg.snapLines, threshold, pkg.baseline, pkg.grid.snapToGrid ? pkg.grid.size : 0);
}

/**
 * Snaps a toolbox drop's insertion point: only to left and top lines and the grid. The new component has no baseline
 * yet (the server measures it after the drop), as in Visual Studio until the element exists.
 */
export function snapDropPoint(pkg: Pick<DragPackage, 'snapLines' | 'grid'>, point: { x: number; y: number }, threshold: number): Snapped {
  return snapMove({ x: point.x, y: point.y, width: 0, height: 0 }, pkg.snapLines.filter(l => l.type === 'left' || l.type === 'top'), threshold, undefined, pkg.grid.snapToGrid ? pkg.grid.size : 0);
}

/** The edges a resize handle moves. */
export function handleEdges(handle: string): { x?: 'left' | 'right'; y?: 'top' | 'bottom' } {
  return {
    x: handle.includes('Left') || handle === 'left' ? 'left' : handle.includes('Right') || handle === 'right' ? 'right' : undefined,
    y: handle.startsWith('top') ? 'top' : handle.startsWith('bottom') ? 'bottom' : undefined,
  };
}

/** Applies a pointer delta to a box for a resize handle, keeping a minimum size of 1. */
export function resizeBox(start: Box, handle: string, dx: number, dy: number): Box {
  const { x, y } = handleEdges(handle);
  let left = start.x;
  let top = start.y;
  let right = start.x + start.width;
  let bottom = start.y + start.height;
  if (x === 'left') left = Math.min(left + dx, right - 1);
  if (x === 'right') right = Math.max(right + dx, left + 1);
  if (y === 'top') top = Math.min(top + dy, bottom - 1);
  if (y === 'bottom') bottom = Math.max(bottom + dy, top + 1);
  return { x: left, y: top, width: right - left, height: bottom - top };
}

/** Snaps a resized box: only the edges the handle moves snap, to a snapline or else to the grid. */
export function snapResize(box: Box, handle: string, lines: readonly SnapLine[], threshold: number, grid = 0): Snapped {
  const { x, y } = handleEdges(handle);
  const result: Box = { ...box };
  const matched: SnapLine[] = [];
  if (x !== undefined) {
    const found = best(box, lines.filter(l => l.orientation === 'vertical'), [x], threshold, undefined);
    if (found) {
      if (x === 'left') {
        result.x += found.delta;
        result.width -= found.delta;
      } else {
        result.width += found.delta;
      }
      matched.push(...found.lines);
    } else if (grid > 0) {
      const right = box.x + box.width;
      if (x === 'left') {
        result.x = Math.min(toGrid(box.x, grid), right - 1);
        result.width = right - result.x;
      } else {
        result.width = Math.max(1, toGrid(right, grid) - box.x);
      }
    }
  }

  if (y !== undefined) {
    const found = best(box, lines.filter(l => l.orientation === 'horizontal'), [y], threshold, undefined);
    if (found) {
      if (y === 'top') {
        result.y += found.delta;
        result.height -= found.delta;
      } else {
        result.height += found.delta;
      }
      matched.push(...found.lines);
    } else if (grid > 0) {
      const bottom = box.y + box.height;
      if (y === 'top') {
        result.y = Math.min(toGrid(box.y, grid), bottom - 1);
        result.height = bottom - result.y;
      } else {
        result.height = Math.max(1, toGrid(bottom, grid) - box.y);
      }
    }
  }

  return { box: result, lines: matched };
}

/**
 * Shift while moving (Phase 16l): keeps the move to the axis the pointer has gone further along; the other delta is 0.
 */
export function lockAxis(dx: number, dy: number): { dx: number; dy: number; axis: 'x' | 'y' } {
  return Math.abs(dx) >= Math.abs(dy) ? { dx, dy: 0, axis: 'x' } : { dx: 0, dy, axis: 'y' };
}

/**
 * Shift while resizing from a corner (Phase 16l): the box keeps the start box's aspect ratio. The side that changed
 * more (relative to its start size) sets the scale; the corner opposite the handle stays where it is. Edge handles
 * and a start box without area are left alone.
 */
export function keepAspect(start: Box, handle: string, box: Box, min?: { width: number; height: number }, max?: { width: number; height: number }): Box {
  const { x, y } = handleEdges(handle);
  if (x === undefined || y === undefined || start.width <= 0 || start.height <= 0) return box;
  const sx = box.width / start.width;
  const sy = box.height / start.height;
  // The scale stays within the size limits (MinWidth/MaxWidth, MinHeight/MaxHeight) on both sides, so clamping keeps
  // the ratio; where the limits leave no room for it, the minimum wins.
  const lowest = Math.max(1 / start.width, 1 / start.height, (min?.width ?? 0) / start.width, (min?.height ?? 0) / start.height);
  const highest = Math.min((max?.width ?? Infinity) / start.width, (max?.height ?? Infinity) / start.height);
  const scale = Math.max(lowest, Math.min(highest, Math.abs(sx - 1) >= Math.abs(sy - 1) ? sx : sy));
  const width = start.width * scale;
  const height = start.height * scale;
  const right = start.x + start.width;
  const bottom = start.y + start.height;
  return {
    x: x === 'left' ? right - width : start.x,
    y: y === 'top' ? bottom - height : start.y,
    width,
    height,
  };
}

/**
 * Keeps a resized box within the element's size limits (Phase 16l: `DragConstraints.minSize` and `maxSize`, from its
 * MinWidth/MaxWidth and MinHeight/MaxHeight), anchored on the edges the handle does not move.
 */
export function clampSize(box: Box, handle: string, min?: { width: number; height: number }, max?: { width: number; height: number }): Box {
  const { x, y } = handleEdges(handle);
  const clamp = (v: number, lo: number, hi: number): number => Math.min(Math.max(v, lo), Math.max(lo, hi));
  const width = clamp(box.width, min?.width ?? 1, max?.width ?? Infinity);
  const height = clamp(box.height, min?.height ?? 1, max?.height ?? Infinity);
  return {
    x: x === 'left' ? box.x + box.width - width : box.x,
    y: y === 'top' ? box.y + box.height - height : box.y,
    width,
    height,
  };
}

/** The element Alt+click selects next (Phase 16l): the one below the selected element in the hit stack, else the top; wraps. */
export function cycleTarget(stack: readonly string[], selected: string | undefined): string | undefined {
  if (stack.length === 0) return undefined;
  const at = selected === undefined ? -1 : stack.indexOf(selected);
  return at < 0 ? stack[0] : stack[(at + 1) % stack.length];
}

/** The element Tab (direction 1) or Shift+Tab (-1) selects (Phase 16l): the next or previous in document order; wraps. */
export function tabTarget(order: readonly string[], selected: string | undefined, direction: 1 | -1): string | undefined {
  if (order.length === 0) return undefined;
  const at = selected === undefined ? -1 : order.indexOf(selected);
  if (at < 0) return direction > 0 ? order[0] : order[order.length - 1];
  return order[(at + direction + order.length) % order.length];
}

/**
 * Where a snapline is drawn along its length: from the element it aligns with to the dragged box, a little
 * past both, as Visual Studio draws it, instead of across the whole view. Undefined when the element is not known (a
 * grid line): such a line is drawn across the view.
 */
export function snapLineSpan(line: { componentId: string; orientation: 'vertical' | 'horizontal' | string }, others: ReadonlyMap<string, { x: number; y: number; width: number; height: number }>, box: { x: number; y: number; width: number; height: number }, extend = 4): [number, number] | undefined {
  const other = others.get(line.componentId);
  if (!other) return undefined;
  if (line.orientation === 'vertical') {
    return [Math.min(other.y, box.y) - extend, Math.max(other.y + other.height, box.y + box.height) + extend];
  }

  return [Math.min(other.x, box.x) - extend, Math.max(other.x + other.width, box.x + box.width) + extend];
}
