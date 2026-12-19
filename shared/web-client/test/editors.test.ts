// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import type { PropertyInfo } from '../../protocol-ts/src/protocol';
import { brushTab, cssColor, editorKind, fourParts, hexColor, joinParts, linkSides, sideLink, sideNumber, stepNumber, systemColors } from '../src/editors';

function prop(type: string, standardValues?: string[]): PropertyInfo {
  return { name: 'P', category: 'C', type, isReadOnly: false, valueSource: 'default', hasEditor: false, ...(standardValues ? { standardValues } : {}) };
}

describe('property editors', () => {
  it('choose an editor by type', () => {
    expect(editorKind(prop('Boolean', ['True', 'False']))).toBe('boolean');
    expect(editorKind(prop('Boolean?', ['True', 'False']))).toBe('boolean');
    expect(editorKind(prop('Brush'))).toBe('brush');
    expect(editorKind(prop('Color'))).toBe('color');
    expect(editorKind(prop('Thickness'))).toBe('thickness');
    expect(editorKind(prop('CornerRadius'))).toBe('corner');
    expect(editorKind(prop('FontFamily', ['Arial']))).toBe('font');
    expect(editorKind(prop('FontFamily'))).toBe('font');
    expect(editorKind(prop('Cursor', ['Arrow']))).toBe('combo');
    expect(editorKind(prop('FontWeight', ['Normal', 'Bold']))).toBe('combo');
    expect(editorKind(prop('FontStretch', ['Normal', 'Condensed']))).toBe('combo');
    expect(editorKind(prop('FontStyle', ['Normal', 'Italic']))).toBe('select');
    expect(editorKind(prop('HorizontalAlignment', ['Left', 'Right']))).toBe('select');
    expect(editorKind(prop('Double'))).toBe('number');
    expect(editorKind(prop('Int32'))).toBe('number');
    expect(editorKind(prop('String'))).toBe('text');
  });

  it('read XAML colours: names, #RGB, #ARGB, #RRGGBB and #AARRGGBB', () => {
    expect(cssColor('SteelBlue')).toBe('rgba(70, 130, 180, 1)');
    expect(cssColor('steelblue')).toBe('rgba(70, 130, 180, 1)');
    expect(cssColor('#F00')).toBe('rgba(255, 0, 0, 1)');
    expect(cssColor('#8F00')).toBe('rgba(255, 0, 0, 0.533)');
    expect(cssColor('#80FF0000')).toBe('rgba(255, 0, 0, 0.502)');
    expect(cssColor('Transparent')).toBe('rgba(255, 255, 255, 0)');
    expect(cssColor('{StaticResource Accent}')).toBeUndefined();
    expect(cssColor('')).toBeUndefined();
  });

  it('write colours with alpha only when not opaque', () => {
    expect(hexColor('#4682b4', 255)).toBe('#4682B4');
    expect(hexColor('#4682b4', 128)).toBe('#804682B4');
    expect(hexColor('#000000', 0)).toBe('#00000000');
  });

  it('split and join Thickness and CornerRadius in the shortest form', () => {
    expect(fourParts('5')).toEqual(['5', '5', '5', '5']);
    expect(fourParts('5,10')).toEqual(['5', '10', '5', '10']);
    expect(fourParts('1 2 3 4')).toEqual(['1', '2', '3', '4']);
    expect(fourParts('')).toEqual(['0', '0', '0', '0']);
    expect(fourParts('1,2,3')).toBeUndefined();
    expect(fourParts('{Binding M}')).toBeUndefined();
    expect(joinParts(['5', '5', '5', '5'])).toBe('5');
    expect(joinParts(['5', '10', '5', '10'])).toBe('5,10');
    expect(joinParts(['1', '2', '3', '4'])).toBe('1,2,3,4');
    expect(joinParts(['', '2', '', '2'])).toBe('0,2');
  });

  it('move the sides of a Thickness together as its drop-down links them', () => {
    expect(sideLink(['5', '5', '5', '5'])).toBe('all');
    expect(sideLink(['5', '10', '5', '10'])).toBe('pairs');
    expect(sideLink(['1', '2', '3', '4'])).toBe('each');
    expect(linkSides(['1', '2', '3', '4'], 0, '8', 'all')).toEqual(['8', '8', '8', '8']);
    expect(linkSides(['1', '2', '3', '4'], 0, '8', 'pairs')).toEqual(['8', '2', '8', '4']);
    expect(linkSides(['1', '2', '3', '4'], 3, '8', 'pairs')).toEqual(['1', '8', '3', '8']);
    expect(linkSides(['1', '2', '3', '4'], 2, '8', 'each')).toEqual(['1', '2', '8', '4']);
    expect(sideNumber(' 4 ')).toBe('4');
    expect(sideNumber('-2.50')).toBe('-2.5');
    expect(sideNumber('.5')).toBe('0.5');
    expect(sideNumber('4px')).toBeUndefined();
    expect(sideNumber('')).toBeUndefined();
  });

  it('step numbers with the arrow keys and leave other text alone', () => {
    expect(stepNumber('80', 1, false)).toBe('81');
    expect(stepNumber('0.5', -10, false)).toBe('-9.5');
    expect(stepNumber('2', 10, true)).toBe('12');
    expect(stepNumber('Auto', 1, false)).toBe('Auto');
    expect(stepNumber('', 1, false)).toBe('');
  });
});

describe('opacity as a percentage (X6)', () => {
  it('shows 0 to 1 as a percentage and writes a typed percentage back as 0 to 1', async () => {
    const { percentText, percentValue, editorKind } = await import('../src/editors');
    expect(percentText('0.37')).toBe('37%');
    expect(percentText('1')).toBe('100%');
    expect(percentText('{Binding Level}')).toBe('{Binding Level}');
    expect(percentValue('37')).toBe('0.37');
    expect(percentValue('37 %')).toBe('0.37');
    expect(percentValue('12.5%')).toBe('0.125');
    expect(percentValue('{StaticResource Dim}')).toBe('{StaticResource Dim}');
    expect(editorKind({ name: 'Opacity', type: 'Double' } as never)).toBe('percent');
    expect(editorKind({ name: 'Width', type: 'Double' } as never)).toBe('number');
  });
});

describe('point, tile brush and reversed gradients (W9, W6)', () => {
  it('edits a Point with X and Y, reads and writes an ImageBrush, and reverses gradient stops', async () => {
    const { editorKind, parseImageBrush, formatImageBrush, reverseGradient } = await import('../src/editors');
    expect(editorKind({ name: 'RenderTransformOrigin', type: 'Point' } as never)).toBe('point');
    const brush = '<ImageBrush ImageSource="Images/a.png" Stretch="Uniform" TileMode="Tile" Viewport="0,0,0.5,0.5"/>';
    expect(parseImageBrush(brush)).toEqual({ imageSource: 'Images/a.png', stretch: 'Uniform', tileMode: 'Tile', viewport: '0,0,0.5,0.5' });
    expect(formatImageBrush(parseImageBrush(brush)!)).toBe(brush);
    expect(parseImageBrush('<LinearGradientBrush/>')).toBeUndefined();
    const spec = { kind: 'linear' as const, angle: 90, stops: [{ color: '#FFFF0000', offset: 0 }, { color: '#FF00FF00', offset: 0.25 }, { color: '#FF0000FF', offset: 1 }] };
    reverseGradient(spec);
    expect(spec.stops).toEqual([{ color: '#FF0000FF', offset: 0 }, { color: '#FF00FF00', offset: 0.75 }, { color: '#FFFF0000', offset: 1 }]);
  });
});

describe('the color picker in the property grid', () => {
  it('lists the system colours the server gives, with their Windows colours', async () => {
    const listed = await systemColors(async () => [
      { key: 'Accent', typeName: 'SolidColorBrush', isConverter: false },
      { key: 'SystemColors.ControlBrushKey', typeName: 'SolidColorBrush', isConverter: false, isSystem: true, markup: '{DynamicResource {x:Static SystemColors.ControlBrushKey}}' },
      { key: 'SystemColors.HighlightColorKey', typeName: 'Color', isConverter: false, isSystem: true, markup: '{DynamicResource {x:Static SystemColors.HighlightColorKey}}' },
      { key: 'SystemFonts.MessageFontFamilyKey', typeName: 'FontFamily', isConverter: false, isSystem: true, markup: '{DynamicResource {x:Static SystemFonts.MessageFontFamilyKey}}' },
    ]);
    expect(listed.map(c => [c.name, c.color, c.text])).toEqual([
      ['Control', '#F0F0F0', '{DynamicResource {x:Static SystemColors.ControlBrushKey}}'],
      ['Highlight', '#0078D7', '{DynamicResource {x:Static SystemColors.HighlightColorKey}}'],
    ]);
  });

  it('opens a system colour on the Solid tab', () => {
    expect(brushTab('{DynamicResource {x:Static SystemColors.ControlBrushKey}}', undefined)).toBe('solid');
    expect(brushTab('{StaticResource Accent}', undefined)).toBe('resources');
  });
});
