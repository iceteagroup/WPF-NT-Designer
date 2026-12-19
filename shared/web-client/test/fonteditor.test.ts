// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import type { PropertyInfo } from '../../protocol-ts/src/protocol';
import { cssFontFamily, fontKind, fontSizeText, fontSummary } from '../src/fonteditor';
import { fontValues, readFont } from '../src/fontproperties';

function prop(name: string, displayValue?: string): PropertyInfo {
  return { name, category: 'Text', type: 'String', isReadOnly: false, valueSource: 'local', hasEditor: false, ...(displayValue !== undefined ? { displayValue } : {}) };
}

const regular = { family: 'Segoe UI', size: 12, weight: 400, italic: false, underline: false, strike: false };

describe('font editor', () => {
  it('sorts families into sans serif, serif and monospaced by name', () => {
    expect(fontKind('Segoe UI')).toBe('sans');
    expect(fontKind('Open Sans')).toBe('sans');
    expect(fontKind('Noto Sans Mono')).toBe('mono');
    expect(fontKind('Cascadia Code')).toBe('mono');
    expect(fontKind('Consolas')).toBe('mono');
    expect(fontKind('Times New Roman')).toBe('serif');
    expect(fontKind('Source Serif 4')).toBe('serif');
    expect(fontKind('Georgia')).toBe('serif');
  });

  it('draws a family in itself, then a generic family of its kind', () => {
    expect(cssFontFamily('Segoe UI')).toBe('"Segoe UI", sans-serif');
    expect(cssFontFamily('Consolas')).toBe('"Consolas", monospace');
  });

  it('shows sizes and summaries', () => {
    expect(fontSizeText(9)).toBe('9');
    expect(fontSizeText(14.25)).toBe('14.25');
    expect(fontSizeText(10.333333)).toBe('10.33');
    expect(fontSummary(regular, 'px', true)).toBe('Segoe UI · 12 px');
    expect(fontSummary({ ...regular, weight: 600, italic: true }, 'px', true)).toBe('Segoe UI · 12 px · SemiBold · Italic');
    expect(fontSummary({ ...regular, weight: 700, strike: true }, 'pt')).toBe('Segoe UI · 12 pt · Bold · Strikeout');
  });
});

describe('font properties (WPF)', () => {
  it('reads the element font', () => {
    expect(readFont([prop('FontFamily', 'Georgia'), prop('FontSize', '16'), prop('FontWeight', 'SemiBold'), prop('FontStyle', 'Italic'), prop('TextDecorations', 'Underline, Strikethrough')]))
      .toEqual({ family: 'Georgia', size: 16, weight: 600, italic: true, underline: true, strike: true });
    expect(readFont([prop('FontFamily', 'Segoe UI'), prop('FontSize'), prop('FontWeight', 'Normal')])).toEqual(regular);
  });

  it('writes only what a change touches, the defaults as no attribute', () => {
    expect(fontValues({ ...regular, family: 'Consolas' }, regular)).toEqual([{ name: 'FontFamily', text: 'Consolas' }]);
    expect(fontValues({ ...regular, size: 14.5 }, regular)).toEqual([{ name: 'FontSize', text: '14.5' }]);
    expect(fontValues({ ...regular, weight: 600 }, regular)).toEqual([{ name: 'FontWeight', text: 'SemiBold' }]);
    expect(fontValues(regular, { ...regular, weight: 700 })).toEqual([{ name: 'FontWeight', text: undefined }]);
    expect(fontValues({ ...regular, italic: true }, regular)).toEqual([{ name: 'FontStyle', text: 'Italic' }]);
    expect(fontValues({ ...regular, underline: true, strike: true }, regular)).toEqual([{ name: 'TextDecorations', text: 'Underline, Strikethrough' }]);
    expect(fontValues(regular, { ...regular, underline: true })).toEqual([{ name: 'TextDecorations', text: undefined }]);
  });
});
