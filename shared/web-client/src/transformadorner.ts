// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { Rect } from '../../protocol-ts/src/protocol';

/**
 * Rotate and skew adorners: just outside a corner of the selected
 * element a drag rotates it, just outside the middle of an edge a drag skews it. The gesture writes the element's
 * RenderTransform (RotateTransform.Angle, SkewTransform.AngleX or AngleY) around its centre.
 */
export type TransformZone =
  | { kind: 'rotate' }
  | { kind: 'skewX'; edge: 'top' | 'bottom' }
  | { kind: 'skewY'; edge: 'left' | 'right' };

/** How far outside the element (screen pixels) the zones reach; nearer than INNER is the resize handles' hit area. */
const INNER = 9;
const ROTATE_OUTER = 22;
const SKEW_OUTER = 18;

/** The zone under a design point next to the element's box, at a zoom (screen pixels per design unit). */
export function transformZoneAt(box: Rect, point: { x: number; y: number }, zoom: number): TransformZone | undefined {
  const z = 1 / zoom;
  const ox = point.x < box.x ? box.x - point.x : point.x > box.x + box.width ? point.x - box.x - box.width : 0;
  const oy = point.y < box.y ? box.y - point.y : point.y > box.y + box.height ? point.y - box.y - box.height : 0;
  if (ox > 0 && oy > 0) {
    return ox <= ROTATE_OUTER * z && oy <= ROTATE_OUTER * z && Math.max(ox, oy) > INNER * z ? { kind: 'rotate' } : undefined;
  }

  const thirdX = box.width / 3;
  const thirdY = box.height / 3;
  if (ox === 0 && oy > INNER * z && oy <= SKEW_OUTER * z && point.x >= box.x + thirdX && point.x <= box.x + box.width - thirdX) {
    return { kind: 'skewX', edge: point.y < box.y ? 'top' : 'bottom' };
  }

  if (oy === 0 && ox > INNER * z && ox <= SKEW_OUTER * z && point.y >= box.y + thirdY && point.y <= box.y + box.height - thirdY) {
    return { kind: 'skewY', edge: point.x < box.x ? 'left' : 'right' };
  }

  return undefined;
}

/** The cursor a zone shows. */
export function transformCursor(zone: TransformZone): string {
  return zone.kind === 'rotate' ? 'crosshair' : zone.kind === 'skewX' ? 'ew-resize' : 'ns-resize';
}

const degrees = (radians: number): number => (radians * 180) / Math.PI;

/** Rounds an angle to a tenth of a degree, or with Shift to 15 degrees; normalized to (-180, 180]. */
function tidy(angle: number, snap: boolean): number {
  let a = snap ? Math.round(angle / 15) * 15 : Math.round(angle * 10) / 10;
  while (a > 180) a -= 360;
  while (a <= -180) a += 360;
  return Object.is(a, -0) ? 0 : a;
}

/**
 * The angle a drag gives (degrees): a rotation by how far the pointer turned around the centre; a skew by how far
 * it moved along the edge, against half the element's height (AngleX) or width (AngleY). `base` is the angle the
 * element already had.
 */
export function transformAngle(zone: TransformZone, box: Rect, start: { x: number; y: number }, point: { x: number; y: number }, base: number, snap = false): number {
  const cx = box.x + box.width / 2;
  const cy = box.y + box.height / 2;
  if (zone.kind === 'rotate') {
    const turned = Math.atan2(point.y - cy, point.x - cx) - Math.atan2(start.y - cy, start.x - cx);
    return tidy(base + degrees(turned), snap);
  }

  if (zone.kind === 'skewX') {
    const half = Math.max(1, box.height / 2);
    const sign = zone.edge === 'bottom' ? 1 : -1;
    return tidy(base + sign * degrees(Math.atan((point.x - start.x) / half)), snap);
  }

  const half = Math.max(1, box.width / 2);
  const sign = zone.edge === 'right' ? 1 : -1;
  return tidy(base + sign * degrees(Math.atan((point.y - start.y) / half)), snap);
}

/** The element's outline with a skew and a rotation around its centre (the preview while dragging). */
export function transformedOutline(box: Rect, rotate: number, skewX: number, skewY: number): { x: number; y: number }[] {
  const cx = box.x + box.width / 2;
  const cy = box.y + box.height / 2;
  const tx = Math.tan((skewX * Math.PI) / 180);
  const ty = Math.tan((skewY * Math.PI) / 180);
  const cos = Math.cos((rotate * Math.PI) / 180);
  const sin = Math.sin((rotate * Math.PI) / 180);
  return [[box.x, box.y], [box.x + box.width, box.y], [box.x + box.width, box.y + box.height], [box.x, box.y + box.height]].map(([x, y]) => {
    // WPF's order in a TransformGroup as Visual Studio writes it: scale, skew, rotate, translate.
    const px = x! - cx;
    const py = y! - cy;
    const sx = px + py * tx;
    const sy = py + px * ty;
    return { x: cx + sx * cos - sy * sin, y: cy + sx * sin + sy * cos };
  });
}
