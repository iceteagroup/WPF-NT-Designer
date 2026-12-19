// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { argbHex, argbHex8, byHue, fromHsv, initialTab, PALETTE, parseColor, toHsv } from '../src/colorpicker';

const web = [{ name: 'Tomato', color: '#FF6347' }, { name: 'White', color: '#FFFFFF' }, { name: 'Navy', color: '#000080' }, { name: 'Black', color: '#000000' }, { name: 'Gold', color: '#FFD700' }];

describe('color picker', () => {
  it('parses names, hex and the WinForms forms', () => {
    expect(parseColor('tomato', web)).toEqual([255, 255, 99, 71]);
    expect(parseColor('#F00')).toEqual([255, 255, 0, 0]);
    expect(parseColor('#8F00')).toEqual([136, 255, 0, 0]);
    expect(parseColor('#FF8000')).toEqual([255, 255, 128, 0]);
    expect(parseColor('80FF8000')).toEqual([128, 255, 128, 0]);
    expect(parseColor('255, 128, 0')).toEqual([255, 255, 128, 0]);
    expect(parseColor('128, 255, 128, 0')).toEqual([128, 255, 128, 0]);
    expect(parseColor('256, 0, 0')).toBeUndefined();
    expect(parseColor('{StaticResource Primary}')).toBeUndefined();
    expect(parseColor('')).toBeUndefined();
  });

  it('writes hex with the alpha only when it is not opaque', () => {
    expect(argbHex([255, 255, 128, 0])).toBe('#FF8000');
    expect(argbHex([128, 255, 128, 0])).toBe('#80FF8000');
    expect(argbHex8([255, 1, 2, 3])).toBe('#FF010203');
  });

  it('goes to HSV and back', () => {
    for (const hex of ['#FF6347', '#000080', '#808080', '#FFFFFF', '#000000', '#12AB34']) {
      const c = parseColor(hex)!;
      const [h, s, v] = toHsv(c);
      expect(fromHsv(h, s, v, 255)).toEqual(c);
    }
  });

  it('has a palette of six rows of ten', () => {
    expect(PALETTE).toHaveLength(60);
    expect(PALETTE[0]).toBe('#FFFFFF');
    expect(PALETTE[50]).toBe('#000000');
  });

  it('sorts web colors by hue with the grays last, light to dark', () => {
    expect(byHue(web).map(n => n.name)).toEqual(['Tomato', 'Gold', 'Navy', 'White', 'Black']);
  });

  it('opens on the tab of the value', () => {
    expect(initialTab('Tomato', web, [])).toBe('web');
    expect(initialTab('Control', web, ['Control'])).toBe('system');
    expect(initialTab('#FF8000', web, [])).toBe('swatches');
    expect(initialTab('', web, [])).toBe('swatches');
  });
});
