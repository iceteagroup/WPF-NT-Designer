// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import type { OutlineNode } from '../../protocol-ts/src/protocol';
import { OutlineTree, outlineKey, scopedNodes, templateScope } from '../src/outline';

function node(componentId: string, parentId: string | undefined, acceptsChildren = false): OutlineNode {
  return { componentId, parentId, typeName: 'X', isTabStop: false, acceptsChildren };
}

// root (e0): a (e1), b (e2), box (e3, takes children), canvas (e4, takes children) > d (e5)
const tree = new OutlineTree([
  node('e0', undefined, true), node('e1', 'e0'), node('e2', 'e0'), node('e3', 'e0', true), node('e4', 'e0', true), node('e5', 'e4'),
]);

describe('OutlineTree', () => {
  it('finds own and inherited design-time flags (Phase 16m)', () => {
    const flagged = new OutlineTree([
      node('e0', undefined, true), { ...node('e1', 'e0', true), isHidden: true }, node('e2', 'e1'), { ...node('e3', 'e0'), isLocked: true },
    ]);
    expect(flagged.flag('e1', 'isHidden')).toBe('own');
    expect(flagged.flag('e2', 'isHidden')).toBe('inherited');
    expect(flagged.flag('e3', 'isHidden')).toBe('off');
    expect(flagged.flag('e3', 'isLocked')).toBe('own');
    expect(flagged.flag('e2', 'isLocked')).toBe('off');
  });

  it('moves up and down within the parent, not past its ends', () => {
    expect(tree.step('e2', -1)).toEqual(['e0', 0]);
    expect(tree.step('e1', 1)).toEqual(['e0', 1]);
    expect(tree.step('e1', -1)).toBeUndefined();
    expect(tree.step('e4', 1)).toBeUndefined();
    expect(tree.step('e0', 1)).toBeUndefined();
  });

  it('promotes after the parent and demotes into a previous sibling that takes children', () => {
    expect(tree.promote('e5')).toEqual(['e0', 4]);
    expect(tree.promote('e1')).toBeUndefined();
    expect(tree.demote('e4')).toEqual(['e3', 0]);
    expect(tree.demote('e2')).toBeUndefined();
    expect(tree.demote('e1')).toBeUndefined();
  });

  it('drops before, after or into a row, never into the dragged element itself', () => {
    expect(tree.drop(['e1'], 'e3', 'before')).toEqual(['e0', 1]);
    expect(tree.drop(['e1'], 'e3', 'after')).toEqual(['e0', 2]);
    expect(tree.drop(['e1'], 'e4', 'into')).toEqual(['e4', 1]);
    expect(tree.drop(['e1'], 'e2', 'into')).toBeUndefined();
    expect(tree.drop(['e4'], 'e5', 'before')).toBeUndefined();
    expect(tree.drop(['e4'], 'e4', 'into')).toBeUndefined();
    expect(tree.drop(['e1', 'e2'], 'e4', 'after')).toEqual(['e0', 2]); // counted without the moved rows: [e3, e4]
  });
});

describe('template editing scope (Phase 15g)', () => {
  // root (e0) > ok (e5, Button) and other (e6); e5's template parts: chrome (e2) > presenter (e3).
  const scoped: OutlineNode[] = [
    node('e0', undefined, true),
    node('e5', 'e0'),
    { ...node('e2', 'e5'), templateOf: 'e5' },
    { ...node('e3', 'e2'), templateOf: 'e5' },
    node('e6', 'e0'),
  ];

  it('finds the control whose template is edited', () => {
    expect(templateScope(scoped)?.componentId).toBe('e5');
    expect(templateScope(scoped.filter(n => n.templateOf === undefined))).toBeUndefined();
  });

  it('shows the control as the root with its template parts, nothing else', () => {
    const shown = scopedNodes(scoped);
    expect(shown.map(n => n.componentId)).toEqual(['e5', 'e2', 'e3']);
    expect(shown[0]!.parentId).toBeUndefined();
    const tree = new OutlineTree(shown);
    expect(tree.children(undefined).map(n => n.componentId)).toEqual(['e5']);
    expect(tree.children('e5').map(n => n.componentId)).toEqual(['e2']);
    expect(tree.children('e2').map(n => n.componentId)).toEqual(['e3']);
  });

  it('shows every node outside a scope', () => {
    const plain = scoped.filter(n => n.templateOf === undefined);
    expect(scopedNodes(plain)).toEqual(plain);
  });
});

describe('outlineKey', () => {
  const open = tree.shown(new Set());
  it('selects the row before and after, and the first and last', () => {
    expect(open.map(r => r.id)).toEqual(['e0', 'e1', 'e2', 'e3', 'e4', 'e5']);
    expect(outlineKey(open, 'e1', 'ArrowDown')).toEqual({ select: 'e2' });
    expect(outlineKey(open, 'e1', 'ArrowUp')).toEqual({ select: 'e0' });
    expect(outlineKey(open, 'e0', 'ArrowUp')).toBeUndefined();
    expect(outlineKey(open, 'e2', 'End')).toEqual({ select: 'e5' });
    expect(outlineKey(open, 'e2', 'Home')).toEqual({ select: 'e0' });
  });

  it('folds and unfolds with Left and Right, and goes to the parent and the first child', () => {
    expect(outlineKey(open, 'e4', 'ArrowLeft')).toEqual({ toggle: 'e4' });
    expect(outlineKey(open, 'e5', 'ArrowLeft')).toEqual({ select: 'e4' });
    expect(outlineKey(open, 'e4', 'ArrowRight')).toEqual({ select: 'e5' });
    const folded = tree.shown(new Set(['e4']));
    expect(folded.map(r => r.id)).not.toContain('e5');
    expect(outlineKey(folded, 'e4', 'ArrowRight')).toEqual({ toggle: 'e4' });
  });

  it('starts at the first row without a selection, and leaves other keys alone', () => {
    expect(outlineKey(open, undefined, 'ArrowDown')).toEqual({ select: 'e0' });
    expect(outlineKey(open, undefined, 'End')).toEqual({ select: 'e5' });
    expect(outlineKey(open, 'e1', 'a')).toBeUndefined();
    expect(outlineKey([], 'e1', 'ArrowDown')).toBeUndefined();
  });
});
