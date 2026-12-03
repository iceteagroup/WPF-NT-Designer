// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { chooseChanges, matchesChoice } from '../src/chooseitems';
import { addTargets, chooseItemsRunner, type ChooseItemsSteps, toolboxTooltip } from '../src/toolbox';
import type { OutlineNode } from '../../protocol-ts/src/protocol';

describe('toolboxTooltip', () => {
  it('says what the item is and where it comes from', () => {
    expect(toolboxTooltip({
      id: 'wpf:Button', displayName: 'Button', category: 'Common', description: 'A button that raises Click when pressed.',
      typeName: 'System.Windows.Controls.Button', assemblyName: 'PresentationFramework', assemblyVersion: '4.0.0.0', source: 'WPF NT',
    })).toBe([
      'Button',
      'A button that raises Click when pressed.',
      '',
      'Type: System.Windows.Controls.Button',
      'Assembly: PresentationFramework 4.0.0.0',
      'Source: WPF NT',
    ].join('\n'));
  });

  it('leaves out what is not known', () => {
    expect(toolboxTooltip({ id: 'x', displayName: 'Badge', category: 'Project', assemblyName: 'CustomControls', source: 'Project (CustomControls.dll)' }))
      .toBe('Badge\n\nAssembly: CustomControls\nSource: Project (CustomControls.dll)');
    expect(toolboxTooltip({ id: 'x', displayName: 'Badge', category: 'Project' })).toBe('Badge');
  });
});

describe('Choose Items (Phase 16o)', () => {
  const controls = [
    { id: 'wpf:Button', displayName: 'Button', typeName: 'System.Windows.Controls.Button', assemblyName: 'PresentationFramework', chosen: true },
    { id: 'wpf:AccessText', displayName: 'AccessText', typeName: 'System.Windows.Controls.AccessText', assemblyName: 'PresentationFramework', chosen: false },
    { id: 'project:Vendor.Gauge:Vendor.Gauge', displayName: 'Gauge', typeName: 'Vendor.Gauge', assemblyName: 'Vendor.Gauge', chosen: false },
  ];

  it('sends only what changed: checked boxes that were not chosen, cleared boxes that were', () => {
    expect(chooseChanges(controls, new Set(['wpf:Button']))).toEqual({ add: [], remove: [] });
    expect(chooseChanges(controls, new Set(['project:Vendor.Gauge:Vendor.Gauge']))).toEqual({ add: ['project:Vendor.Gauge:Vendor.Gauge'], remove: ['wpf:Button'] });
  });

  it('filters by name, type and assembly', () => {
    expect(controls.filter(c => matchesChoice(c, 'gauge')).map(c => c.id)).toEqual(['project:Vendor.Gauge:Vendor.Gauge']);
    expect(controls.filter(c => matchesChoice(c, 'presentationframework')).length).toBe(2);
    expect(controls.filter(c => matchesChoice(c, ' ')).length).toBe(3);
  });
});

describe('running Choose Items (Phase 16o)', () => {
  const controls = [{ id: 'wpf:AccessText', displayName: 'AccessText', typeName: 'System.Windows.Controls.AccessText', assemblyName: 'PresentationFramework', chosen: false }];

  function steps(overrides: Partial<ChooseItemsSteps> = {}): ChooseItemsSteps & { calls: string[]; errors: string[] } {
    const calls: string[] = [];
    const errors: string[] = [];
    return {
      calls,
      errors,
      list: async () => {
        calls.push('list');
        return controls;
      },
      ask: async () => {
        calls.push('ask');
        return { add: ['wpf:AccessText'], remove: [] };
      },
      apply: async () => {
        calls.push('apply');
      },
      refresh: async () => {
        calls.push('refresh');
      },
      opened: count => calls.push(`opened ${count}`),
      failed: message => errors.push(message),
      ...overrides,
    };
  }

  it('lists, asks, applies and reads the toolbox again', async () => {
    const s = steps();
    await chooseItemsRunner(s)();
    expect(s.calls).toEqual(['list', 'opened 1', 'ask', 'apply', 'refresh']);
    expect(s.errors).toEqual([]);
  });

  it('applies nothing on Cancel or without changes', async () => {
    const cancelled = steps({ ask: async () => undefined });
    await chooseItemsRunner(cancelled)();
    expect(cancelled.calls).toEqual(['list', 'opened 1']);
    const unchanged = steps({ ask: async () => ({ add: [], remove: [] }) });
    await chooseItemsRunner(unchanged)();
    expect(unchanged.calls).toEqual(['list', 'opened 1']);
  });

  it.each([
    ['list', { list: () => Promise.reject(new Error('The server failed')) }, 'Choose Items failed: The server failed'],
    ['apply', { apply: () => Promise.reject(new Error("The toolbox settings could not be saved (IOException).")) }, 'Choose Items failed: The toolbox settings could not be saved (IOException).'],
    ['refresh', { refresh: () => Promise.reject('closed') }, 'Choose Items failed: closed'],
  ] as const)('reports a failed %s instead of rejecting, and can run again', async (_step, override, message) => {
    const s = steps(override as Partial<ChooseItemsSteps>);
    const run = chooseItemsRunner(s);
    await expect(run()).resolves.toBeUndefined();
    expect(s.errors).toEqual([message]);
    await expect(run()).resolves.toBeUndefined();
    expect(s.errors).toEqual([message, message]);
  });

  it('ignores a request while the dialog is open, and takes the next one once it closes', async () => {
    let close!: (changes: { add: string[]; remove: string[] } | undefined) => void;
    const s = steps({
      ask: () => {
        s.calls.push('ask');
        return new Promise(resolve => {
          close = resolve;
        });
      },
    });
    const run = chooseItemsRunner(s);
    const first = run();
    await new Promise(resolve => setTimeout(resolve, 0));
    await run(); // the menu or the host's command again: nothing happens
    await run();
    expect(s.calls).toEqual(['list', 'opened 1', 'ask']);
    close(undefined);
    await first;
    const second = run();
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(s.calls).toEqual(['list', 'opened 1', 'ask', 'list', 'opened 1', 'ask']);
    close(undefined);
    await second;
    expect(s.errors).toEqual([]);
  });
});

describe('addTargets', () => {
  const node = (componentId: string, typeName: string, parentId: string | undefined, x: number, y: number, width: number, height: number, acceptsChildren = true): OutlineNode =>
    ({ componentId, typeName, ...(parentId ? { parentId } : {}), bounds: { x, y, width, height }, acceptsChildren, isTabStop: false });
  const nodes = [
    node('e0', 'Window', undefined, 0, 0, 800, 600),
    node('e1', 'Canvas', 'e0', 640, 50, 150, 100),
    node('e2', 'StackPanel', 'e0', 10, 300, 200, 120),
    node('e3', 'Button', 'e2', 10, 300, 200, 24, false),
  ];

  it('adds into the selected container at its top-left, not at a fixed point of the root', () => {
    expect(addTargets(['e1'], nodes)[0]).toEqual({ parentId: 'e1', bounds: { x: 648, y: 58, width: 0, height: 0 } });
  });

  it('adds after the last child of a flow panel, through a selected child that takes none', () => {
    const targets = addTargets(['e3'], nodes);
    expect(targets.map(t => t.parentId)).toEqual(['e2', 'e0']);
    expect(targets[0]!.bounds).toEqual({ x: 208, y: 418, width: 0, height: 0 });
  });

  it('falls back to the root without a selection', () => {
    expect(addTargets([], nodes).map(t => t.parentId)).toEqual(['e0']);
  });
});
