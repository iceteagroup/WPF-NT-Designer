// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import type { OutlineNode, Rect } from '../../protocol-ts/src/protocol';
import { dockSide, dropIndicator, targetGridLines } from '../src/dropindicator';

function node(componentId: string, parentId: string | undefined, typeName: string, bounds: Rect): OutlineNode {
  return { componentId, parentId, typeName, bounds, isTabStop: false, acceptsChildren: true };
}

describe('dockSide', () => {
  const panel = { x: 0, y: 0, width: 300, height: 60 };

  it('docks a drop 4 px from the left edge Left, whatever its default size', () => {
    expect(dockSide(panel, { x: 4, y: 20, width: 75, height: 24 })).toBe('Left');
  });

  it('docks to the edge the box is closest to', () => {
    expect(dockSide(panel, { x: 220, y: 20, width: 75, height: 24 })).toBe('Right');
    expect(dockSide({ x: 0, y: 0, width: 300, height: 300 }, { x: 120, y: 270, width: 75, height: 24 })).toBe('Bottom');
    expect(dockSide({ x: 0, y: 0, width: 300, height: 300 }, { x: 120, y: 3, width: 75, height: 24 })).toBe('Top');
  });
});

describe('dropIndicator', () => {
  const stack = [
    node('e1', 'e0', 'StackPanel', { x: 0, y: 0, width: 200, height: 90 }),
    node('e2', 'e1', 'Button', { x: 0, y: 0, width: 200, height: 30 }),
    node('e3', 'e1', 'Button', { x: 0, y: 30, width: 200, height: 30 }),
  ];

  it('draws the gap of a vertical StackPanel before the first child below the box centre', () => {
    expect(dropIndicator(stack, 'e1', { x: 10, y: 20, width: 75, height: 24 })).toEqual({ kind: 'insert', x1: 0, y1: 30, x2: 200, y2: 30 });
    expect(dropIndicator(stack, 'e1', { x: 10, y: -10, width: 75, height: 24 })).toEqual({ kind: 'insert', x1: 0, y1: 0, x2: 200, y2: 0 });
    expect(dropIndicator(stack, 'e1', { x: 10, y: 60, width: 75, height: 24 })).toEqual({ kind: 'insert', x1: 0, y1: 60, x2: 200, y2: 60 });
  });

  it('leaves out the moved child and reads a horizontal StackPanel from its children', () => {
    const row = [
      node('e1', 'e0', 'StackPanel', { x: 0, y: 0, width: 300, height: 30 }),
      node('e2', 'e1', 'Button', { x: 0, y: 0, width: 80, height: 30 }),
      node('e3', 'e1', 'Button', { x: 80, y: 0, width: 80, height: 30 }),
      node('e4', 'e1', 'Button', { x: 160, y: 0, width: 80, height: 30 }),
    ];
    expect(dropIndicator(row, 'e1', { x: 100, y: 0, width: 80, height: 30 })).toEqual({ kind: 'insert', x1: 160, y1: 0, x2: 160, y2: 30 });
    expect(dropIndicator(row, 'e1', { x: 100, y: 0, width: 80, height: 30 }, ['e3'])).toEqual({ kind: 'insert', x1: 160, y1: 0, x2: 160, y2: 30 });
  });

  it('draws the DockPanel edge the child docks to, and nothing for other panels', () => {
    const dock = [node('e1', 'e0', 'System.Windows.Controls.DockPanel', { x: 0, y: 0, width: 300, height: 200 })];
    expect(dropIndicator(dock, 'e1', { x: 4, y: 80, width: 75, height: 24 })).toMatchObject({ kind: 'dock', side: 'Left', x1: 2, x2: 2 });
    expect(dropIndicator([node('e1', 'e0', 'Canvas', { x: 0, y: 0, width: 300, height: 200 })], 'e1', { x: 4, y: 80, width: 75, height: 24 })).toBeUndefined();
  });
});

describe('targetGridLines', () => {
  const grid = (columns?: number[], rows?: number[]): OutlineNode => ({ ...node('g', 'e0', 'Grid', { x: 10, y: 20, width: 300, height: 200 }), columns, rows });

  it('gives the inner column and row edges of the target Grid', () => {
    const lines = targetGridLines([grid([10, 110, 210, 310], [20, 120, 220])], 'g');
    expect(lines).toEqual({ bounds: { x: 10, y: 20, width: 300, height: 200 }, columns: [110, 210], rows: [120] });
  });

  it('is undefined for a Grid with one cell, a panel without tracks, or no target', () => {
    expect(targetGridLines([grid([10, 310], [20, 220])], 'g')).toBeUndefined();
    expect(targetGridLines([node('s', 'e0', 'StackPanel', { x: 0, y: 0, width: 10, height: 10 })], 's')).toBeUndefined();
    expect(targetGridLines([grid([10, 110, 310], [20, 220])], undefined)).toBeUndefined();
  });

  it('leaves out an edge on the Grid border (a zero-size track at the end)', () => {
    expect(targetGridLines([grid([10, 160, 310, 310], [20, 220])], 'g')?.columns).toEqual([160]);
  });
});
