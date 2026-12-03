// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import type { ResourceItem } from '../../protocol-ts/src/protocol';
import { filterResources, isDroppable, resourceItemId, resourceKeyOf, swatchOf } from '../src/resourcespanel';

const item = (key: string, typeName: string, previewKind = 'type', preview?: string, isImplicit?: boolean): ResourceItem => ({
  key, typeName, previewKind, ...(preview !== undefined ? { preview } : {}), ...(isImplicit ? { isImplicit } : {}),
  definition: { path: '/p/View.xaml', line: 1, column: 1, start: 0, length: 1 },
});

describe('the Resources panel (Phase 16s)', () => {
  it('drags a resource as a toolbox item id that names its key', () => {
    expect(resourceItemId('Accent')).toBe('resource:Accent');
    expect(resourceKeyOf('resource:Accent')).toBe('Accent');
    expect(resourceKeyOf('wpf:Button')).toBeUndefined();
    expect(resourceKeyOf('data:e0:Name')).toBeUndefined();
  });

  it('lets brushes and keyed styles be dropped, nothing else', () => {
    expect(isDroppable(item('A', 'SolidColorBrush'))).toBe(true);
    expect(isDroppable(item('G', 'LinearGradientBrush'))).toBe(true);
    expect(isDroppable(item('S', 'Style'))).toBe(true);
    expect(isDroppable(item('{x:Type Button}', 'Style', 'type', undefined, true))).toBe(false);
    expect(isDroppable(item('T', 'String'))).toBe(false);
    expect(isDroppable(item('C', 'Color'))).toBe(false);
  });

  it('shows a colour or a gradient as a swatch, WPF colours read as #AARRGGBB', () => {
    expect(swatchOf(item('A', 'SolidColorBrush', 'color', '#802E8B57'))).toBe('rgba(46, 139, 87, 0.502)');
    expect(swatchOf(item('A', 'SolidColorBrush', 'color', 'Red'))).toBe('rgba(255, 0, 0, 1)');
    expect(swatchOf(item('G', 'LinearGradientBrush', 'gradient', '<LinearGradientBrush x:Key="G" StartPoint="0,0.5" EndPoint="1,0.5">\n<GradientStop Color="Red" Offset="0"/>\n<GradientStop Color="Blue" Offset="1"/>\n</LinearGradientBrush>')))
      .toBe('linear-gradient(90deg, rgba(255, 0, 0, 1) 0%, rgba(0, 0, 255, 1) 100%)');
    expect(swatchOf(item('T', 'String', 'text', 'Hello'))).toBeUndefined();
  });

  it('filters by key or type, ignoring case', () => {
    const all = [item('Accent', 'SolidColorBrush'), item('OkStyle', 'Style'), item('Caption', 'String')];
    expect(filterResources(all, 'acc').map(r => r.key)).toEqual(['Accent']);
    expect(filterResources(all, 'STYLE').map(r => r.key)).toEqual(['OkStyle']);
    expect(filterResources(all, '  ').map(r => r.key)).toEqual(['Accent', 'OkStyle', 'Caption']);
  });
});
