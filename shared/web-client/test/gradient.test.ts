// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { cssGradient, formatGradient, parseGradient, stopHex } from '../src/gradient';

describe('gradient brushes', () => {
  it('writes a linear gradient with points from the angle, leaving out the default diagonal', () => {
    const stops = [{ color: '#FFFF0000', offset: 0 }, { color: 'Blue', offset: 1 }];
    expect(formatGradient({ kind: 'linear', angle: 0, stops })).toBe([
      '<LinearGradientBrush StartPoint="0,0.5" EndPoint="1,0.5">',
      '    <GradientStop Color="#FFFF0000" Offset="0"/>',
      '    <GradientStop Color="Blue" Offset="1"/>',
      '</LinearGradientBrush>',
    ].join('\n'));
    expect(formatGradient({ kind: 'linear', angle: 90, stops })).toContain('StartPoint="0.5,0" EndPoint="0.5,1"');
    expect(formatGradient({ kind: 'linear', angle: 45, stops }).split('\n')[0]).toBe('<LinearGradientBrush>');
    expect(formatGradient({ kind: 'radial', angle: 0, stops: [{ color: 'White', offset: 1 }, { color: 'Black', offset: 0.25 }] })).toBe([
      '<RadialGradientBrush>',
      '    <GradientStop Color="Black" Offset="0.25"/>',
      '    <GradientStop Color="White" Offset="1"/>',
      '</RadialGradientBrush>',
    ].join('\n'));
  });

  it('reads back what it writes and hand-written markup', () => {
    for (const angle of [0, 30, 90, 135, 180, 270]) {
      const spec = { kind: 'linear' as const, angle, stops: [{ color: '#FF112233', offset: 0 }, { color: '#80FFFFFF', offset: 0.5 }] };
      expect(parseGradient(formatGradient(spec))).toEqual(spec);
    }

    expect(parseGradient('<LinearGradientBrush>\n  <GradientStop Offset="1" Color="Red" />\n</LinearGradientBrush>'))
      .toEqual({ kind: 'linear', angle: 45, stops: [{ color: 'Red', offset: 1 }] });
    expect(parseGradient('<RadialGradientBrush GradientOrigin="0.5,0.5"><GradientStop Color="Red"/></RadialGradientBrush>'))
      .toEqual({ kind: 'radial', angle: 0, stops: [{ color: 'Red', offset: 0 }] });
    expect(parseGradient('<SolidColorBrush Color="Red"/>')).toBeUndefined();
    expect(parseGradient(undefined)).toBeUndefined();
  });

  it('shows as CSS, the WPF angle turned to CSS', () => {
    expect(cssGradient({ kind: 'linear', angle: 0, stops: [{ color: '#FFFF0000', offset: 0 }, { color: '#FF0000FF', offset: 1 }] }))
      .toBe('linear-gradient(90deg, rgba(255, 0, 0, 1) 0%, rgba(0, 0, 255, 1) 100%)');
    expect(cssGradient({ kind: 'radial', angle: 0, stops: [{ color: '#FFFFFFFF', offset: 0 }, { color: '#FF000000', offset: 1 }] }))
      .toMatch(/^radial-gradient\(closest-side, /);
    expect(stopHex('#80FF0000')).toEqual({ rgb: '#ff0000', alpha: 128 });
    expect(stopHex('White')).toEqual({ rgb: '#ffffff', alpha: 255 });
  });
});
