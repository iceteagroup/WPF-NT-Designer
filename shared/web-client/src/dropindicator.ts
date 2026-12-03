// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { OutlineNode, Rect } from '../../protocol-ts/src/protocol';

/** A line in design units: where a drop goes in a flow panel, or the DockPanel edge it docks to. */
export interface DropIndicator {
  kind: 'insert' | 'dock';
  /** The DockPanel side, for a dock. */
  side?: 'Left' | 'Top' | 'Right' | 'Bottom';
  x1: number;
  y1: number;
  x2: number;
  y2: number;
}

const shortName = (typeName: string): string => typeName.slice(typeName.lastIndexOf('.') + 1);

/**
 * The DockPanel side a child with these bounds docks to: the panel edge its own nearest edge is closest to.
 * A toolbox drop's box starts at the pointer, so near the left edge it docks Left whatever its default size. The server's
 * DockPanelPlacementAdapter uses the same rule.
 */
export function dockSide(panel: Rect, box: Rect): 'Left' | 'Top' | 'Right' | 'Bottom' {
  const sides: ['Left' | 'Top' | 'Right' | 'Bottom', number][] = [
    ['Left', box.x - panel.x],
    ['Right', panel.x + panel.width - (box.x + box.width)],
    ['Top', box.y - panel.y],
    ['Bottom', panel.y + panel.height - (box.y + box.height)],
  ];
  let best = sides[0]!;
  for (const s of sides) if (s[1] < best[1]) best = s;
  return best[0];
}

/**
 * Where a drop (or a move) into a panel lands, as a line to draw: the edge of a DockPanel the child docks to,
 * or the gap between the children of a StackPanel or WrapPanel where it is inserted (before the first child whose
 * centre is past the dragged box's centre, as the server's PanelParentAdapter decides). Undefined for other panels.
 */
export function dropIndicator(nodes: readonly OutlineNode[], targetId: string, box: Rect, moving: readonly string[] = []): DropIndicator | undefined {
  const target = nodes.find(n => n.componentId === targetId);
  const t = target?.bounds;
  if (!target || !t) return undefined;
  const type = shortName(target.typeName);
  if (type === 'DockPanel') {
    const side = dockSide(t, box);
    const inset = 2;
    if (side === 'Left') return { kind: 'dock', side, x1: t.x + inset, y1: t.y, x2: t.x + inset, y2: t.y + t.height };
    if (side === 'Right') return { kind: 'dock', side, x1: t.x + t.width - inset, y1: t.y, x2: t.x + t.width - inset, y2: t.y + t.height };
    if (side === 'Top') return { kind: 'dock', side, x1: t.x, y1: t.y + inset, x2: t.x + t.width, y2: t.y + inset };
    return { kind: 'dock', side, x1: t.x, y1: t.y + t.height - inset, x2: t.x + t.width, y2: t.y + t.height - inset };
  }

  if (type !== 'StackPanel' && type !== 'WrapPanel' && type !== 'VirtualizingStackPanel') return undefined;
  const children = nodes.filter(n => n.parentId === targetId && n.bounds && n.templateOf === undefined && !moving.includes(n.componentId)).map(n => n.bounds!);
  const horizontal = flowsHorizontally(type, children);
  const cx = box.x + box.width / 2;
  const cy = box.y + box.height / 2;
  const index = children.findIndex(c => (horizontal ? cx < c.x + c.width / 2 : cy < c.y + c.height / 2));
  if (horizontal) {
    const at = index >= 0 ? children[index]! : children[children.length - 1];
    const x = !at ? t.x + 1 : index >= 0 ? at.x : at.x + at.width;
    const y1 = at ? at.y : t.y;
    const y2 = at ? at.y + at.height : t.y + t.height;
    return { kind: 'insert', x1: x, y1, x2: x, y2 };
  }

  const at = index >= 0 ? children[index]! : children[children.length - 1];
  const y = !at ? t.y + 1 : index >= 0 ? at.y : at.y + at.height;
  return { kind: 'insert', x1: t.x, y1: y, x2: t.x + t.width, y2: y };
}

// Whether a flow panel lays its children out left to right: a WrapPanel by default, a StackPanel when its first two
// children sit side by side (the outline does not carry Orientation).
function flowsHorizontally(type: string, children: readonly Rect[]): boolean {
  if (children.length >= 2) {
    const [a, b] = [children[0]!, children[1]!];
    if (b.x >= a.x + a.width - 0.5 && b.y < a.y + a.height) return true;
    if (b.y >= a.y + a.height - 0.5) return false;
  }

  return type === 'WrapPanel';
}

/** A Grid's lines inside its bounds, in design units: the inner column edges (x) and row edges (y). */
export interface TargetGridLines {
  bounds: Rect;
  columns: number[];
  rows: number[];
}

/**
 * The gridlines of the Grid a drag is over: Visual Studio draws the target Grid's columns and rows while an
 * element is dragged into it, so the cell it lands in can be seen. Only the inner edges (the outer ones are the
 * Grid's own border); undefined for a target that is not a Grid, or a Grid with one cell.
 */
export function targetGridLines(nodes: readonly OutlineNode[], targetId: string | undefined): TargetGridLines | undefined {
  const target = targetId === undefined ? undefined : nodes.find(n => n.componentId === targetId);
  const b = target?.bounds;
  if (!target || !b || !target.columns || !target.rows) return undefined;
  const inner = (edges: readonly number[], from: number, to: number): number[] => edges.slice(1, -1).filter(e => e > from + 0.5 && e < to - 0.5);
  const columns = inner(target.columns, b.x, b.x + b.width);
  const rows = inner(target.rows, b.y, b.y + b.height);
  return columns.length > 0 || rows.length > 0 ? { bounds: b, columns, rows } : undefined;
}
