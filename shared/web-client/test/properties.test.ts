// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import type { PropertyInfo } from '../../protocol-ts/src/protocol';
import { brushTab, editorKind, NULL_BRUSH, resourceReference } from '../src/editors';
import { componentOptions, resourceOf, SOURCE_GROUPS, sourceGroup } from '../src/properties';

function prop(type: string, extra: Partial<PropertyInfo> = {}): PropertyInfo {
  return { name: 'P', category: 'C', type, isReadOnly: false, valueSource: 'default', hasEditor: false, ...extra };
}

describe('the Properties window (Phase 16n)', () => {
  it('arranges values by source in Visual Studio\'s order', () => {
    expect(SOURCE_GROUPS).toEqual(['Local', 'Binding', 'Resource', 'Other expression', 'Style', 'Inherited', 'Default']);
    expect(sourceGroup({ valueSource: 'local', displayValue: '10' })).toBe('Local');
    expect(sourceGroup({ valueSource: 'expression', displayValue: '{Binding Name}' })).toBe('Binding');
    expect(sourceGroup({ valueSource: 'expression', displayValue: '{TemplateBinding Background}' })).toBe('Binding');
    expect(sourceGroup({ valueSource: 'expression', displayValue: '{StaticResource Accent}' })).toBe('Resource');
    expect(sourceGroup({ valueSource: 'expression', displayValue: '{DynamicResource {x:Static SystemColors.ControlBrushKey}}' })).toBe('Resource');
    expect(sourceGroup({ valueSource: 'expression', displayValue: '{x:Static local:Values.Max}' })).toBe('Resource');
    expect(sourceGroup({ valueSource: 'expression', displayValue: '{local:Custom}' })).toBe('Other expression');
    expect(sourceGroup({ valueSource: 'style', displayValue: 'Red' })).toBe('Style');
    expect(sourceGroup({ valueSource: 'inherited', displayValue: '20' })).toBe('Inherited');
    expect(sourceGroup({ valueSource: 'default' })).toBe('Default');
  });

  it('reads a resource reference', () => {
    expect(resourceOf('{StaticResource Accent}')).toEqual({ kind: 'StaticResource', key: 'Accent' });
    expect(resourceOf(' {DynamicResource ResourceKey=Accent} ')).toEqual({ kind: 'DynamicResource', key: 'Accent' });
    expect(resourceOf('{DynamicResource {x:Static SystemColors.ControlBrushKey}}')).toBeUndefined();
    expect(resourceOf('Red')).toBeUndefined();
  });

  it('opens the brush editor on the tab of the value, and writes resources as references', () => {
    expect(NULL_BRUSH).toBe('{x:Null}');
    expect(brushTab('{x:Null}', undefined)).toBe('none');
    expect(brushTab('{StaticResource Accent}', undefined)).toBe('resources');
    expect(brushTab('Red', undefined)).toBe('solid');
    expect(brushTab('', { kind: 'radial', angle: 0, stops: [] })).toBe('radial');
    expect(resourceReference({ key: 'Accent', typeName: 'SolidColorBrush', isConverter: false })).toBe('{StaticResource Accent}');
    expect(resourceReference({ key: 'SystemColors.ControlBrushKey', typeName: 'SolidColorBrush', isConverter: false, isSystem: true, markup: '{DynamicResource {x:Static SystemColors.ControlBrushKey}}' }))
      .toBe('{DynamicResource {x:Static SystemColors.ControlBrushKey}}');
  });

  it('gives transforms the Transform editor and objects without text "New"', () => {
    expect(editorKind(prop('Transform'))).toBe('transform');
    expect(editorKind(prop('Effect', { canCreate: true }))).toBe('object');
    expect(editorKind(prop('ContextMenu', { canCreate: true }))).toBe('object');
    // An object property (ToolTip, Content) keeps its text box beside "New".
    expect(editorKind(prop('Object', { canCreate: true }))).toBe('text');
  });
});

describe('the component combo', () => {
  const node = (componentId: string, typeName: string, parentId?: string, name?: string, templateOf?: string) =>
    ({ componentId, typeName, acceptsChildren: true, isTabStop: false, ...(parentId ? { parentId } : {}), ...(name ? { name } : {}), ...(templateOf ? { templateOf } : {}) });

  it('lists every element in document order, with its name and type', () => {
    const options = componentOptions([node('0', 'Window'), node('1', 'Grid', '0'), node('2', 'Button', '1', 'okButton'), node('3', 'TextBlock', '0')]);
    expect(options.map(o => o.id)).toEqual(['0', '1', '2', '3']);
    expect(options.map(o => o.label)).toEqual(['Window', 'Grid', 'okButton  Button', 'TextBlock']);
  });

  it('lists the control and its template parts in a template scope', () => {
    const options = componentOptions([node('0', 'Window'), node('1', 'Button', '0', 'ok'), node('t1', 'Border', '1', undefined, '1')]);
    expect(options.map(o => o.id)).toEqual(['1', 't1']);
  });
});
