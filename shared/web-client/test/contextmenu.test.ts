// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import type { ContextMenuItem, OutlineNode, Rect } from '../../protocol-ts/src/protocol';
import { additionalCommand, emptyContentArea, extensionCommand, marqueeSelection, parentOf, parseAdditionalCommand, parseExtensionCommand, surfaceMenu, type MenuEntry } from '../src/contextmenu';
import { childrenInTrack, trackMenu } from '../src/gridrails';
import { clampedSpans } from '../src/commands';

function node(componentId: string, parentId: string | undefined, bounds: Rect, acceptsChildren = false): OutlineNode {
  return { componentId, parentId, typeName: 'X', bounds, isTabStop: false, acceptsChildren };
}

// root e0 (400×300) > canvas e1 (fills it) > a e2, b e3, panel e4 > c e5
const nodes = [
  node('e0', undefined, { x: 0, y: 0, width: 400, height: 300 }, true),
  node('e1', 'e0', { x: 0, y: 0, width: 400, height: 300 }, true),
  node('e2', 'e1', { x: 10, y: 20, width: 60, height: 30 }),
  node('e3', 'e1', { x: 100, y: 50, width: 80, height: 40 }),
  node('e4', 'e1', { x: 200, y: 100, width: 100, height: 100 }, true),
  node('e5', 'e4', { x: 210, y: 110, width: 20, height: 20 }),
];

function search(entries: MenuEntry[], label: string): MenuEntry | undefined {
  for (const e of entries) {
    if (e.label === label) return e;
    const inner = e.submenu && search(e.submenu, label);
    if (inner) return inner;
  }

  return undefined;
}

function find(entries: MenuEntry[], label: string): MenuEntry {
  const found = search(entries, label);
  if (!found) throw new Error(`No menu entry ${label}`);
  return found;
}

const menu = (selection: string[], canPaste = false): MenuEntry[] => surfaceMenu({ selection, nodes, canPaste, hasProperties: true });

describe('surfaceMenu', () => {
  it('has Visual Studio\'s commands in its order', () => {
    expect(menu(['e2']).filter(e => !e.separator).map(e => e.label)).toEqual([
      'Cut', 'Copy', 'Paste', 'Delete', 'Select Parent', 'Select All', 'Select', 'Order', 'Align', 'Make Same Size', 'Layout',
      'Grid Layout', 'Group Into', 'Ungroup', 'Edit Text', 'Edit Style', 'Edit Template', 'Edit Additional Templates', 'Properties', 'View Code', 'View Source',
    ]);
    expect(find(menu(['e2']), 'Group Into').submenu!.map(e => e.label)).toEqual([
      'Border', 'Canvas', 'DockPanel', 'Grid', 'ScrollViewer', 'StackPanel', 'UniformGrid', 'Viewbox', 'WrapPanel',
    ]);
  });

  it('lists the elements under the pointer in a Select submenu, topmost first, the selected one checked (Phase 16l)', () => {
    const named = nodes.map(n => (n.componentId === 'e4' ? { ...n, name: 'panel', typeName: 'Grid' } : n));
    const entries = surfaceMenu({ selection: ['e5'], nodes: named, canPaste: false, hasProperties: true, underPointer: ['e5', 'e4', 'e1', 'e0'] });
    const select = find(entries, 'Select');
    expect(select.disabled).toBe(false);
    expect(select.submenu!.map(e => [e.command, e.label, e.checked])).toEqual([
      ['select:e5', 'X', true], ['select:e4', 'panel (Grid)', false], ['select:e1', 'X', false], ['select:e0', 'X', false],
    ]);
    // Without a pointer (the keyboard's menu key, the outline) there is nothing to list.
    expect(find(menu(['e2']), 'Select').disabled).toBe(true);
  });

  it('offers Edit Text (F2) for one element that is not the root, nor locked, nor in a panel page (Phase 16l)', () => {
    expect(find(menu(['e2']), 'Edit Text')).toMatchObject({ command: 'editText', shortcut: 'F2', disabled: false });
    expect(find(menu(['e2', 'e3']), 'Edit Text').disabled).toBe(true);
    expect(find(menu(['e0']), 'Edit Text').disabled).toBe(true);
    expect(find(surfaceMenu({ selection: ['e2'], nodes, canPaste: false, hasProperties: false, panel: true }), 'Edit Text').disabled).toBe(true);
    const locked = nodes.map(n => (n.componentId === 'e1' ? { ...n, isLocked: true } : n));
    expect(find(surfaceMenu({ selection: ['e2'], nodes: locked, canPaste: false, hasProperties: true }), 'Edit Text').disabled).toBe(true);
  });

  it('does not remove, copy or regroup inherited elements (visual inheritance)', () => {
    const inherited = nodes.map(n => (n.componentId === 'e2' ? { ...n, isInherited: true } : n));
    const entries = surfaceMenu({ selection: ['e2'], nodes: inherited, canPaste: true, hasProperties: true });
    for (const label of ['Cut', 'Copy', 'Delete', 'Order', 'Group Into', 'Ungroup']) expect(find(entries, label).disabled, label).toBe(true);
    for (const label of ['Paste', 'Layout', 'Edit Text']) expect(find(entries, label).disabled, label).toBe(false);
    const hidden = nodes.map(n => (n.componentId === 'e2' ? { ...n, isInherited: true, isReadOnly: true } : n));
    expect(find(surfaceMenu({ selection: ['e2'], nodes: hidden, canPaste: true, hasProperties: true }), 'Layout').disabled).toBe(true);
  });

  it('enables align and same size for two or more siblings, not the root', () => {
    expect(find(menu(['e2']), 'Align').disabled).toBe(true);
    expect(find(menu(['e2', 'e3']), 'Align').disabled).toBe(false);
    expect(find(menu(['e2', 'e5']), 'Make Same Size').disabled).toBe(false);
    expect(find(menu(['e0', 'e2']), 'Align').disabled).toBe(true);
  });

  it('orders and groups only elements of one parent', () => {
    expect(find(menu(['e2', 'e3']), 'Order').disabled).toBe(false);
    expect(find(menu(['e2', 'e5']), 'Order').disabled).toBe(true);
    expect(find(menu(['e2', 'e5']), 'Group Into').disabled).toBe(true);
    expect(find(menu(['e0']), 'Group Into').disabled).toBe(true);
  });

  it('offers single-child containers for one element only', () => {
    expect(find(menu(['e2']), 'Border').disabled).toBe(false);
    expect(find(menu(['e2', 'e3']), 'Border').disabled).toBe(true);
    expect(find(menu(['e2', 'e3']), 'Grid').disabled).toBe(false);
  });

  it('ungroups one container with children', () => {
    expect(find(menu(['e4']), 'Ungroup').disabled).toBe(false);
    expect(find(menu(['e2']), 'Ungroup').disabled).toBe(true);
    expect(find(menu(['e0']), 'Ungroup').disabled).toBe(true);
    expect(find(menu(['e4', 'e2']), 'Ungroup').disabled).toBe(true);
  });

  it('enables the clipboard by selection and paste by what was copied', () => {
    expect(find(menu([]), 'Copy').disabled).toBe(true);
    expect(find(menu(['e0']), 'Delete').disabled).toBe(true);
    expect(find(menu(['e2']), 'Paste').disabled).toBe(true);
    expect(find(menu(['e2'], true), 'Paste').disabled).toBe(false);
    expect(find(menu(['e0']), 'Select Parent').disabled).toBe(true);
    expect(find(menu(['e5']), 'Select Parent').disabled).toBe(false);
  });

  it('edits the style of one element and the template of one control', () => {
    const control = [...nodes.slice(0, 2), { ...nodes[2]!, isControl: true }, ...nodes.slice(3)];
    const withControl = (selection: string[]): MenuEntry[] => surfaceMenu({ selection, nodes: control, canPaste: false, hasProperties: true });
    expect(find(withControl(['e2']), 'Edit Template').disabled).toBe(false);
    expect(find(menu(['e2']), 'Edit Template').disabled).toBe(true);
    expect(find(menu(['e3']), 'Edit Style').disabled).toBe(false);
    expect(find(menu(['e2', 'e3']), 'Edit Style').disabled).toBe(true);
    expect(find(withControl(['e2']), 'Edit Template').submenu!.map(e => e.command)).toEqual(['template:edit', 'resource:templateCopy', 'resource:templateEmpty']);
  });

  it('gives each command its id', () => {
    expect(find(menu(['e2', 'e3']), 'Lefts').command).toBe('align:left');
    expect(find(menu(['e2']), 'Bring to Front').command).toBe('order:front');
    expect(find(menu(['e2']), 'StackPanel').command).toBe('group:StackPanel');
    expect(find(menu(['e2']), 'Reset All').command).toBe('reset:all');
  });
});

describe('marqueeSelection', () => {
  it('selects the elements fully inside, within the container it started in', () => {
    expect(marqueeSelection(nodes, 'e1', { x: 0, y: 0, width: 190, height: 95 })).toEqual(['e2', 'e3']);
    expect(marqueeSelection(nodes, 'e1', { x: 0, y: 0, width: 150, height: 95 })).toEqual(['e2']);
  });

  it('keeps only the outermost element', () => {
    expect(marqueeSelection(nodes, 'e1', { x: 190, y: 90, width: 120, height: 120 })).toEqual(['e4']);
    expect(marqueeSelection(nodes, 'e4', { x: 190, y: 90, width: 120, height: 120 })).toEqual(['e5']);
  });

  it('never selects the container or what is outside it', () => {
    expect(marqueeSelection(nodes, 'e4', { x: 0, y: 0, width: 400, height: 300 })).toEqual(['e5']);
    expect(marqueeSelection(nodes, 'e0', { x: 0, y: 0, width: 400, height: 300 })).toEqual(['e1']);
  });
});

describe('parentOf', () => {
  it('finds the parent, none for the root', () => {
    expect(parentOf(nodes, 'e5')).toBe('e4');
    expect(parentOf(nodes, 'e0')).toBeUndefined();
    expect(parentOf(nodes, undefined)).toBeUndefined();
  });
});

// Phase 16m: a Grid g (e0's child e1) with 2 rows and 3 columns; a in row 1 column 2, b spanning rows 0 and 1.
const gridNodes: OutlineNode[] = [
  node('e0', undefined, { x: 0, y: 0, width: 400, height: 300 }, true),
  { ...node('e1', 'e0', { x: 0, y: 0, width: 300, height: 200 }, true), rowSizes: ['*', '*'], columnSizes: ['100', '*', 'Auto'] },
  { ...node('e2', 'e1', { x: 200, y: 100, width: 50, height: 20 }), gridCell: { row: 1, column: 2, rowSpan: 1, columnSpan: 1 } },
  { ...node('e3', 'e1', { x: 0, y: 0, width: 50, height: 200 }), gridCell: { row: 0, column: 0, rowSpan: 2, columnSpan: 1 } },
  node('e4', 'e0', { x: 0, y: 250, width: 50, height: 20 }),
];

describe('Grid Layout', () => {
  it('lists the cells of the parent Grid, the element\'s own checked', () => {
    const grid = find(surfaceMenu({ selection: ['e2'], nodes: gridNodes, canPaste: false, hasProperties: true }), 'Grid Layout');
    expect(grid.disabled).toBe(false);
    const cells = find(grid.submenu!, 'Move to Row and Column').submenu!;
    expect(cells.map(c => c.command)).toEqual(['cell:0:0', 'cell:0:1', 'cell:0:2', 'cell:1:0', 'cell:1:1', 'cell:1:2']);
    expect(cells.filter(c => c.checked).map(c => c.label)).toEqual(['Row 1, Column 2']);
  });

  it('is disabled outside a Grid, for elements of different parents and for locked elements', () => {
    expect(find(surfaceMenu({ selection: ['e4'], nodes: gridNodes, canPaste: false, hasProperties: true }), 'Grid Layout').disabled).toBe(true);
    expect(find(surfaceMenu({ selection: ['e2', 'e4'], nodes: gridNodes, canPaste: false, hasProperties: true }), 'Grid Layout').disabled).toBe(true);
    const locked = gridNodes.map(n => (n.componentId === 'e1' ? { ...n, isLocked: true } : n));
    expect(find(surfaceMenu({ selection: ['e2'], nodes: locked, canPaste: false, hasProperties: true }), 'Grid Layout').disabled).toBe(true);
  });
});

describe('the outline tool window\'s menu', () => {
  it('disables what needs the designer page', () => {
    const entries = surfaceMenu({ selection: ['e2'], nodes, canPaste: false, hasProperties: false, panel: true });
    for (const label of ['Properties', 'View Source', 'Edit Style', 'Edit Template']) expect(find(entries, label).disabled).toBe(true);
    for (const label of ['Delete', 'Group Into', 'Layout']) expect(find(entries, label).disabled).toBe(false);
  });
});

describe('trackMenu', () => {
  it('has the sizes, then insert, move, delete and select', () => {
    expect(trackMenu('2*', true, 1, 3).filter(e => !e.separator).map(e => e.command || e.label)).toEqual([
      'Height: 2*', 'pixel', 'star', 'auto', 'insertBefore', 'insertAfter', 'moveBefore', 'moveAfter', 'delete', 'select',
    ]);
    expect(trackMenu('100', false, 0, 2).filter(e => !e.separator).map(e => e.label).slice(4)).toEqual([
      'Insert Column Before', 'Insert Column After', 'Move Column Before', 'Move Column After', 'Delete Column', 'Select Column',
    ]);
  });

  it('disables moving past the ends and deleting the only track', () => {
    const disabled = (index: number, count: number): string[] => trackMenu('*', true, index, count).filter(e => e.disabled && e.command).map(e => e.command);
    expect(disabled(0, 3)).toEqual(['moveBefore']);
    expect(disabled(2, 3)).toEqual(['moveAfter']);
    expect(disabled(0, 1)).toEqual(['moveBefore', 'moveAfter', 'delete']);
  });

  it('selects the children in a track, spans included', () => {
    expect(childrenInTrack(gridNodes, 'e1', true, 0)).toEqual(['e3']);
    expect(childrenInTrack(gridNodes, 'e1', true, 1)).toEqual(['e2', 'e3']);
    expect(childrenInTrack(gridNodes, 'e1', false, 2)).toEqual(['e2']);
    expect(childrenInTrack(gridNodes, 'e1', false, 1)).toEqual([]);
  });
});

describe('a locked selection', () => {
  it('disables what would move, resize, remove or regroup it; Copy and Select stay', () => {
    const locked = nodes.map(n => (n.componentId === 'e4' ? { ...n, isLocked: true } : n));
    const entries = surfaceMenu({ selection: ['e5'], nodes: locked, canPaste: false, hasProperties: true });
    for (const label of ['Cut', 'Delete', 'Order', 'Layout', 'Group Into', 'Grid Layout']) expect(find(entries, label).disabled).toBe(true);
    for (const label of ['Copy', 'Select Parent', 'Select All']) expect(find(entries, label).disabled).toBeFalsy();
    const two = surfaceMenu({ selection: ['e2', 'e4'], nodes: locked, canPaste: false, hasProperties: true });
    for (const label of ['Align', 'Make Same Size']) expect(find(two, label).disabled).toBe(true);
    expect(find(surfaceMenu({ selection: ['e2', 'e3'], nodes: locked, canPaste: false, hasProperties: true }), 'Align').disabled).toBe(false);
  });
});

describe('clampedSpans', () => {
  it('cuts a span that would run past the Grid, for one element', () => {
    // e3 spans rows 0 and 1 of a 2-row, 3-column Grid.
    expect(clampedSpans(gridNodes, ['e3'], 1, 0)).toEqual([{ name: 'Grid.RowSpan' }]);
    expect(clampedSpans(gridNodes, ['e3'], 0, 2)).toEqual([]);
    const wide = gridNodes.map(n => (n.componentId === 'e2' ? { ...n, gridCell: { row: 0, column: 0, rowSpan: 1, columnSpan: 3 } } : n));
    expect(clampedSpans(wide, ['e2'], 0, 1)).toEqual([{ name: 'Grid.ColumnSpan', text: '2' }]);
    expect(clampedSpans(gridNodes, ['e2', 'e3'], 1, 0)).toEqual([]);
  });
});

describe('Edit Additional Templates and View Code (Phase 16q)', () => {
  const list = { ...node('e2', 'e1', { x: 10, y: 20, width: 60, height: 30 }), typeName: 'ListBox', isControl: true };
  const withList = nodes.map(n => (n.componentId === 'e2' ? list : n));
  // What contextMenu/items returns for the ListBox (Phase 16r): the built-in AdditionalTemplatesMenu provider's entries.
  const labels: Record<string, string> = {
    ItemTemplate: 'Edit Generated Items (ItemTemplate)',
    ItemContainerStyle: 'Edit Generated Item Container (ItemContainerStyle)',
    ItemsPanel: 'Edit Layout of Items (ItemsPanel)',
  };
  const builtIn = (properties: string[]): ContextMenuItem[] => [
    { id: '1:0', title: 'Edit Additional Templates', enabled: properties.length > 0, builtIn: true },
    ...properties.flatMap((p, i) => [
      { id: `1:0/${i}`, parentId: '1:0', title: labels[p]!, enabled: true, builtIn: true },
      { id: `1:0/${i}/0`, parentId: `1:0/${i}`, title: 'Edit Current', enabled: true, command: additionalCommand(p, 'current'), builtIn: true },
      { id: `1:0/${i}/1`, parentId: `1:0/${i}`, title: 'Edit a Copy…', enabled: true, command: additionalCommand(p, 'copy'), builtIn: true },
      { id: `1:0/${i}/2`, parentId: `1:0/${i}`, title: 'Create Empty…', enabled: true, command: additionalCommand(p, 'empty'), builtIn: true },
    ]),
  ];
  const entries = (selection: string[], panel = false, extensions: ContextMenuItem[] = builtIn(selection.length === 1 && selection[0] === 'e2' ? ['ItemTemplate', 'ItemContainerStyle', 'ItemsPanel'] : [])): MenuEntry[] =>
    surfaceMenu({ selection, nodes: withList, canPaste: false, hasProperties: true, panel, extensions });

  it('lists the element\'s template properties, each with Edit Current, Edit a Copy and Create Empty', () => {
    const additional = find(entries(['e2']), 'Edit Additional Templates');
    expect(additional.disabled).toBeFalsy();
    expect(additional.submenu!.map(e => e.label)).toEqual([
      'Edit Generated Items (ItemTemplate)', 'Edit Generated Item Container (ItemContainerStyle)', 'Edit Layout of Items (ItemsPanel)',
    ]);
    expect(additional.submenu![0]!.submenu!.map(e => [e.label, e.command])).toEqual([
      ['Edit Current', 'additional:ItemTemplate:current'], ['Edit a Copy…', 'additional:ItemTemplate:copy'], ['Create Empty…', 'additional:ItemTemplate:empty'],
    ]);
    expect(parseAdditionalCommand(additionalCommand('ItemsPanel', 'copy'))).toEqual({ property: 'ItemsPanel', action: 'copy' });
    expect(parseAdditionalCommand('template:edit')).toBeUndefined();
    // In its place after Edit Template, with nothing appended at the end.
    const labelsOf = entries(['e2']).map(e => e.label);
    expect(labelsOf.indexOf('Edit Additional Templates')).toBe(labelsOf.indexOf('Edit Template') + 1);
    expect(entries(['e2']).at(-1)!.label).toBe('View Source');
  });

  it('is disabled for elements without them, for several elements, in a panel page and without the server\'s entries', () => {
    expect(find(entries(['e3']), 'Edit Additional Templates').disabled).toBe(true);
    expect(find(entries(['e2', 'e3']), 'Edit Additional Templates').disabled).toBe(true);
    expect(find(entries(['e2'], true), 'Edit Additional Templates').disabled).toBe(true);
    expect(find(entries(['e2'], false, []), 'Edit Additional Templates').disabled).toBe(true);
  });

  it('appends an extension\'s entries under a separator and runs them through contextMenu/run (Phase 16r)', () => {
    const vendor: ContextMenuItem[] = [
      { id: '0:0', title: 'Reset needle', enabled: true },
      { id: '0:1', title: 'Style', enabled: true },
      { id: '0:1/0', parentId: '0:1', title: 'Flat', enabled: true, checked: true },
      { id: '0:2', title: 'Calibrate', enabled: false },
    ];
    const all = entries(['e2'], false, [...vendor, ...builtIn(['ItemTemplate'])]);
    const tail = all.slice(all.findIndex(e => e.label === 'View Source') + 1);
    expect(tail.map(e => (e.separator ? '---' : `${e.label} ${e.command}${e.disabled ? ' disabled' : ''}`))).toEqual(['---', 'Reset needle ext:0:0', 'Style ', 'Calibrate ext:0:2 disabled']);
    expect(tail[2]!.submenu).toEqual([{ command: 'ext:0:1/0', label: 'Flat', checked: true }]);
    expect(parseExtensionCommand(extensionCommand('0:1/0'))).toBe('0:1/0');
    expect(parseExtensionCommand('copy')).toBeUndefined();
    expect(find(all, 'Edit Additional Templates').submenu!.map(e => e.label)).toEqual(['Edit Generated Items (ItemTemplate)']);
  });

  it('offers View Code (F7) next to View Source, not in a panel page', () => {
    const view = find(entries(['e2']), 'View Code');
    expect([view.command, view.shortcut, view.disabled]).toEqual(['viewCode', 'F7', false]);
    expect(find(entries(['e2'], true), 'View Code').disabled).toBe(true);
  });
});

describe('emptyContentArea', () => {
  const box = (typeName: string): OutlineNode[] => [
    { ...node('e1', 'e0', { x: 0, y: 0, width: 200, height: 150 }), typeName },
    node('e2', 'e1', { x: 10, y: 20, width: 100, height: 50 }, true),
  ];

  it('is the area of a GroupBox that no element inside covers', () => {
    expect(emptyContentArea(box('System.Windows.Controls.GroupBox'), 'e1', { x: 150, y: 120 })).toBe(true);
    expect(emptyContentArea(box('GroupBox'), 'e1', { x: 50, y: 40 })).toBe(false);
  });

  it('is never the area of a control that is not a content container, or of an empty one', () => {
    expect(emptyContentArea(box('Button'), 'e1', { x: 150, y: 120 })).toBe(false);
    expect(emptyContentArea([{ ...node('e1', 'e0', { x: 0, y: 0, width: 200, height: 150 }), typeName: 'Border' }], 'e1', { x: 5, y: 5 })).toBe(false);
  });
});
