// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { hostFromQuery, parseHostColors, vscodeColors } from '../src/host';
import { contrastRatio, editorTheme, highContrastScheme, hostColorTokens, HOST_TOKENS, MIN_CONTRAST, parseColor, toHex } from '../src/theme';

// The base tokens of styles.css's dark theme (the ones host colours can replace).
const DARK: Record<string, string> = {
  '--background': '#1f1f1f',
  '--chrome-background': '#2b2b2b',
  '--workspace': '#1f1f1f',
  '--ruler-background': '#2b2b2b',
  '--foreground': '#f1f1f1',
  '--ruler-text': '#c8c8c8',
  '--glyph': '#3794ff',
  '--link': '#4daafc',
  '--selected-background': '#094771',
  '--pressed': '#094771',
  '--ruler-highlight': '#094771',
  '--selected-foreground': '#ffffff',
  '--chrome-border': '#3f3f46',
};
const LIGHT: Record<string, string> = { ...DARK, '--background': '#ffffff', '--foreground': '#1e1e1e', '--glyph': '#0b74de', '--selected-background': '#cce4f7', '--selected-foreground': '#1e1e1e' };
const base = (tokens: Record<string, string>) => (token: string): string => ` ${tokens[token] ?? ''}`; // computed values carry a space

function ratio(a: string, b: string): number {
  return contrastRatio(parseColor(a)!, parseColor(b)!);
}

describe('colours', () => {
  it('parse the forms hosts send, compositing translucent ones over what is under them', () => {
    expect(parseColor('#abc')).toEqual({ r: 0xaa, g: 0xbb, b: 0xcc });
    expect(parseColor(' #1E1E1E ')).toEqual({ r: 0x1e, g: 0x1e, b: 0x1e });
    expect(parseColor('rgb(1, 2, 3)')).toEqual({ r: 1, g: 2, b: 3 });
    expect(parseColor('#ffffff80', { r: 0, g: 0, b: 0 })).toEqual({ r: 128, g: 128, b: 128 });
    expect(parseColor('rgba(255, 0, 0, 0.5)', { r: 0, g: 0, b: 255 })).toEqual({ r: 128, g: 0, b: 128 });
    expect(parseColor('#ffffff80')).toBeUndefined();
    expect(parseColor('Canvas')).toBeUndefined();
    expect(parseColor('red')).toBeUndefined();
    expect(parseColor('#12345')).toBeUndefined();
    expect(toHex({ r: 1, g: 171, b: 255 })).toBe('#01abff');
  });

  it('measure contrast as WCAG does', () => {
    expect(ratio('#000000', '#ffffff')).toBeCloseTo(21, 5);
    expect(ratio('#777777', '#ffffff')).toBeCloseTo(4.48, 2);
    expect(ratio('#ffffff', '#ffffff')).toBe(1);
  });
});

describe('host colours over the base tokens (Phase 16j)', () => {
  it('override the tokens of a Visual Studio tinted theme when they keep contrast', () => {
    // Cool Breeze-like: a tinted light background, dark text, a blue accent and selection.
    const tokens = hostColorTokens(
      { background: '#E9EEF6', foreground: '#1B1B1B', accent: '#005FB8', selectionBackground: '#C5D9F1', selectionForeground: '#000000', border: '#C8D3E3' },
      base(LIGHT),
    );
    expect(tokens['--background']).toBe('#e9eef6');
    expect(tokens['--chrome-background']).toBe('#e9eef6');
    expect(tokens['--workspace']).toBe('#e9eef6');
    expect(tokens['--foreground']).toBe('#1b1b1b');
    expect(tokens['--glyph']).toBe('#005fb8');
    expect(tokens['--link']).toBe('#005fb8');
    expect(tokens['--selected-background']).toBe('#c5d9f1');
    expect(tokens['--selected-foreground']).toBe('#000000');
    expect(tokens['--chrome-border']).toBe('#c8d3e3');
    // Every token they set is one the theme manager clears again.
    for (const token of Object.keys(tokens)) expect(HOST_TOKENS).toContain(token);
  });

  it('keep every text colour at 4.5:1 or more against what it is drawn on', () => {
    const tokens = hostColorTokens(
      { background: '#2D2640', foreground: '#E6E0F0', accent: '#B180D7', selectionBackground: '#5B3E8A', selectionForeground: '#FFFFFF' },
      base(DARK),
    );
    expect(ratio(tokens['--foreground']!, tokens['--background']!)).toBeGreaterThanOrEqual(MIN_CONTRAST);
    expect(ratio(tokens['--glyph']!, tokens['--background']!)).toBeGreaterThanOrEqual(MIN_CONTRAST);
    expect(ratio(tokens['--selected-foreground']!, tokens['--selected-background']!)).toBeGreaterThanOrEqual(MIN_CONTRAST);
  });

  it('fall back to the base token for a text colour below 4.5:1 against its background', () => {
    // Grey text on a dark background (about 2.6:1): the base foreground stays, the background is used.
    expect(ratio('#555555', '#202020')).toBeLessThan(MIN_CONTRAST);
    const tokens = hostColorTokens({ background: '#202020', foreground: '#555555' }, base(DARK));
    expect(tokens['--background']).toBe('#202020');
    expect(tokens['--foreground']).toBeUndefined();
    expect(ratio(DARK['--foreground']!, tokens['--background']!)).toBeGreaterThanOrEqual(MIN_CONTRAST);
  });

  it('fall back to the base token for an accent below 4.5:1 against the background', () => {
    const tokens = hostColorTokens({ background: '#1f1f1f', accent: '#202a40' }, base(DARK));
    expect(tokens['--glyph']).toBeUndefined();
    expect(tokens['--link']).toBeUndefined();
  });

  it('fall back to the base tokens for a selection whose text would be unreadable', () => {
    const tokens = hostColorTokens({ selectionBackground: '#f0f0f0', selectionForeground: '#8a8a8a' }, base(DARK));
    // Grey on near-white fails, so do the base white text on it and the grey on the base selection: both stay the base's.
    expect(tokens['--selected-background']).toBeUndefined();
    expect(tokens['--selected-foreground']).toBeUndefined();
  });

  it('drop a background that leaves no readable text, keeping a readable host text colour on the base background', () => {
    // A light background in a dark theme with light text: neither the host's nor the base text reads on it.
    const tokens = hostColorTokens({ background: '#f4f4f4', foreground: '#dddddd' }, base(DARK));
    expect(tokens['--background']).toBeUndefined();
    expect(tokens['--foreground']).toBe('#dddddd');
    expect(ratio('#dddddd', DARK['--background']!)).toBeGreaterThanOrEqual(MIN_CONTRAST);
  });

  it('keep pressed buttons and the rulers\' highlight at the base token when the ordinary text would not read on the selection', () => {
    // A light theme with a strong blue selection and white selected text (Visual Studio's Light, Rider's IntelliJ Light).
    const tokens = hostColorTokens({ background: '#f3f3f3', foreground: '#1e1e1e', selectionBackground: '#0060c0', selectionForeground: '#ffffff' }, base(LIGHT));
    expect(tokens['--selected-background']).toBe('#0060c0');
    expect(tokens['--selected-foreground']).toBe('#ffffff');
    expect(ratio('#1e1e1e', '#0060c0')).toBeLessThan(MIN_CONTRAST);
    expect(tokens['--pressed']).toBeUndefined();
    expect(tokens['--ruler-highlight']).toBeUndefined();

    // A pale selection under dark text: pressed buttons and the rulers take it.
    const pale = hostColorTokens({ background: '#f3f3f3', foreground: '#1e1e1e', selectionBackground: '#c5d9f1', selectionForeground: '#000000' }, base({ ...LIGHT, '--ruler-text': '#5f6368' }));
    expect(pale['--pressed']).toBe('#c5d9f1');
    expect(pale['--ruler-highlight']).toBe('#c5d9f1');
    expect(ratio(pale['--foreground']!, pale['--pressed']!)).toBeGreaterThanOrEqual(MIN_CONTRAST);
  });

  it('ignore colours that do not parse, and set nothing for no colours', () => {
    expect(hostColorTokens({ background: 'Canvas', foreground: 'not a colour' }, base(DARK))).toEqual({});
    expect(hostColorTokens({}, base(DARK))).toEqual({});
  });

  it('composite a translucent selection over the background', () => {
    const tokens = hostColorTokens({ background: '#000000', foreground: '#ffffff', selectionBackground: '#ffffff33' }, base(DARK));
    expect(tokens['--selected-background']).toBe('#333333');
  });
});

describe('where host colours come from', () => {
  it('the page URL of Visual Studio and Rider, as JSON in colors', () => {
    const colors = JSON.stringify({ background: '#E9EEF6', accent: '#005FB8', evil: 'x' });
    expect(hostFromQuery(new URLSearchParams(`host=vs&theme=light&colors=${encodeURIComponent(colors)}`))).toEqual({
      host: 'vs',
      theme: 'light',
      colors: { background: '#E9EEF6', accent: '#005FB8' },
    });
    expect(hostFromQuery(new URLSearchParams('host=rider&theme=dark&colors=%7Bnot%20json'))).toEqual({ host: 'rider', theme: 'dark' });
    expect(parseHostColors({ background: 12, foreground: '' })).toBeUndefined();
  });

  it('VS Code\'s --vscode-* variables', () => {
    const vars: Record<string, string> = {
      '--vscode-editor-background': ' #1f1f1f',
      '--vscode-editor-foreground': '#cccccc',
      '--vscode-focusBorder': '#0078d4',
      '--vscode-list-activeSelectionBackground': '#04395e',
      '--vscode-list-activeSelectionForeground': '#ffffff',
      '--vscode-panel-border': '#2b2b2b',
    };
    expect(vscodeColors({ getPropertyValue: (n: string) => vars[n] ?? '' })).toEqual({
      background: '#1f1f1f',
      foreground: '#cccccc',
      accent: '#0078d4',
      selectionBackground: '#04395e',
      selectionForeground: '#ffffff',
      border: '#2b2b2b',
    });
    expect(vscodeColors({ getPropertyValue: () => '' })).toBeUndefined();
  });
});

describe('editorTheme', () => {
  it('sends the computed token colours of the theme as #rrggbb, the background from the token it is shown on', () => {
    const computed: Record<string, string> = {
      '--chrome-background': 'rgb(43, 43, 43)',
      '--control-background': 'rgb(51, 51, 55)',
      '--foreground': 'rgb(241, 241, 241)',
      '--chrome-border': 'rgb(63, 63, 70)',
      '--selected-background': 'rgb(9, 71, 113)',
      '--selected-foreground': 'rgb(255, 255, 255)',
      '--muted': 'rgb(168, 168, 168)',
      '--hover': 'rgb(62, 62, 64)',
      '--link': 'rgb(77, 170, 252)',
    };
    expect(editorTheme('dark', '--chrome-background', t => computed[t] ?? '')).toEqual({
      kind: 'dark',
      background: '#2b2b2b',
      foreground: '#f1f1f1',
      controlBackground: '#333337',
      border: '#3f3f46',
      selectionBackground: '#094771',
      selectionForeground: '#ffffff',
      muted: '#a8a8a8',
      hover: '#3e3e40',
      accent: '#4daafc',
    });
    expect(editorTheme('dark', '--control-background', t => computed[t] ?? '').background).toBe('#333337');
  });

  it('leaves out colours that do not resolve (the server takes the theme\'s defaults)', () => {
    expect(editorTheme('highContrast', '--chrome-background', t => (t === '--foreground' ? 'rgb(255, 255, 255)' : 'Canvas'))).toEqual({
      kind: 'highContrast',
      foreground: '#ffffff',
    });
  });
});

describe('high contrast', () => {
  const body = (...classes: string[]): HTMLElement => ({ classList: { contains: (c: string) => classes.includes(c) } }) as unknown as HTMLElement;

  it('is dark for a dark high-contrast theme and light for a light one', () => {
    expect(highContrastScheme(body('vscode-high-contrast'), {})).toBe('dark');
    expect(highContrastScheme(body('vscode-high-contrast-light'), {})).toBe('light');
    // Another host: from the background it reports, dark when it reports none.
    expect(highContrastScheme(body(), { background: '#000000' })).toBe('dark');
    expect(highContrastScheme(body(), { background: '#ffffff' })).toBe('light');
    expect(highContrastScheme(body(), {})).toBe('dark');
  });
});
