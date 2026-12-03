// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { EditorTheme, ThemeKind } from '../../protocol-ts/src/protocol';
import { currentHostColors, currentHostTheme, onHostThemeChanged, vscodeColors, vscodeTheme, type HostColors } from './host';

/** What the user picked in the toolbar: follow the IDE, or a fixed theme. */
export type ThemeChoice = 'ide' | 'light' | 'dark';

const STORAGE_KEY = 'designer.theme';

/** The theme the IDE uses: the host's (Rider), VS Code's body classes in its webviews, else the browser's. */
export function ideTheme(): ThemeKind {
  const host = currentHostTheme();
  if (host) return host;
  const vscode = vscodeTheme();
  if (vscode) return vscode;
  if (matchMedia('(forced-colors: active)').matches) return 'highContrast';
  return matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
}

/** An opaque colour, channels 0–255. */
export interface Rgb {
  r: number;
  g: number;
  b: number;
}

/**
 * A CSS colour in the forms hosts send (`#rgb`, `#rgba`, `#rrggbb`, `#rrggbbaa`, `rgb()`, `rgba()`), composited over
 * `under` when it is translucent; undefined for anything else (names, system colours, a translucent colour with
 * nothing under it).
 */
export function parseColor(text: string | undefined, under?: Rgb): Rgb | undefined {
  if (!text) return undefined;
  const value = text.trim().toLowerCase();
  let r: number, g: number, b: number, a = 1;
  let m = /^#([0-9a-f]{3,4}|[0-9a-f]{6}|[0-9a-f]{8})$/.exec(value);
  if (m) {
    let hex = m[1]!;
    if (hex.length <= 4) hex = [...hex].map(c => c + c).join('');
    r = parseInt(hex.slice(0, 2), 16);
    g = parseInt(hex.slice(2, 4), 16);
    b = parseInt(hex.slice(4, 6), 16);
    if (hex.length === 8) a = parseInt(hex.slice(6, 8), 16) / 255;
  } else if ((m = /^rgba?\(\s*([\d.]+)\s*[,\s]\s*([\d.]+)\s*[,\s]\s*([\d.]+)\s*(?:[,/]\s*([\d.]+%?)\s*)?\)$/.exec(value))) {
    [r, g, b] = [m[1], m[2], m[3]].map(v => Math.min(255, Number(v))) as [number, number, number];
    if (m[4] !== undefined) a = m[4].endsWith('%') ? Number(m[4].slice(0, -1)) / 100 : Number(m[4]);
  } else {
    return undefined;
  }

  if (![r, g, b, a].every(Number.isFinite)) return undefined;
  a = Math.max(0, Math.min(1, a));
  if (a >= 1) return { r, g, b };
  if (!under) return undefined;
  const mix = (top: number, bottom: number): number => Math.round(top * a + bottom * (1 - a));
  return { r: mix(r, under.r), g: mix(g, under.g), b: mix(b, under.b) };
}

/** `#rrggbb`. */
export function toHex(c: Rgb): string {
  return `#${[c.r, c.g, c.b].map(v => Math.round(v).toString(16).padStart(2, '0')).join('')}`;
}

/** The WCAG 2 contrast ratio of two opaque colours (1 to 21). */
export function contrastRatio(a: Rgb, b: Rgb): number {
  const luminance = (c: Rgb): number => {
    const [r, g, b] = [c.r, c.g, c.b].map(v => {
      const s = v / 255;
      return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4;
    }) as [number, number, number];
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  };
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x) as [number, number];
  return (hi + 0.05) / (lo + 0.05);
}

/** The least contrast a host colour needs against the colour it is drawn on (WCAG AA for text). */
export const MIN_CONTRAST = 4.5;

/** The tokens (styles.css) each host colour sets. */
export const HOST_COLOR_TOKENS: Readonly<Record<keyof HostColors, readonly string[]>> = {
  background: ['--background', '--chrome-background', '--workspace', '--ruler-background'],
  foreground: ['--foreground', '--ruler-text'],
  accent: ['--glyph', '--link'],
  selectionBackground: ['--selected-background', '--pressed', '--ruler-highlight'],
  selectionForeground: ['--selected-foreground'],
  border: ['--chrome-border'],
};

/** Every token a host colour can set (cleared before the host's colours are applied again). */
export const HOST_TOKENS: readonly string[] = Object.values(HOST_COLOR_TOKENS).flat();

/**
 * The token values the host's colours give (Phase 16j), laid over the base tokens (`base(token)`, the theme's
 * own value). Each text colour keeps at least MIN_CONTRAST against what it is drawn on: the foreground against the
 * background, the selected foreground against the selected background, the accent (glyphs, links) against the
 * background. A pair is tried with both host colours, then with the host's background and the base text colour, then
 * with the base background and the host's text colour; when none reaches MIN_CONTRAST both fall back to the base
 * tokens. The selection backs pressed buttons and the rulers' highlight only when the ordinary text reads on it too. The border is decorative (a separator, never text) and is not checked. Colours that do not parse are
 * ignored. The result names only the tokens that change.
 */
export function hostColorTokens(colors: HostColors, base: (token: string) => string): Record<string, string> {
  const out: Record<string, string> = {};
  const set = (name: keyof HostColors, color: Rgb): void => {
    for (const token of HOST_COLOR_TOKENS[name]) out[token] = toHex(color);
  };
  const baseBackground = parseColor(base('--background'));
  const baseOf = (name: keyof HostColors, under?: Rgb): Rgb | undefined => parseColor(base(HOST_COLOR_TOKENS[name][0]!), under);

  // Chooses the background and text colours of one pair; undefined members keep their base tokens.
  const pair = (bgName: keyof HostColors, fgName: keyof HostColors, under: Rgb | undefined, fixedBackground?: Rgb): { bg?: Rgb; fg?: Rgb } => {
    const hostBg = fixedBackground === undefined ? parseColor(colors[bgName], under) : undefined;
    const baseBg = fixedBackground ?? baseOf(bgName, under);
    const hostFg = (bg: Rgb | undefined) => parseColor(colors[fgName], bg);
    const baseFg = (bg: Rgb | undefined) => baseOf(fgName, bg);
    const ok = (fg: Rgb | undefined, bg: Rgb | undefined): boolean => !!fg && !!bg && contrastRatio(fg, bg) >= MIN_CONTRAST;
    if (hostBg) {
      const fg = hostFg(hostBg);
      if (fg && ok(fg, hostBg)) return { bg: hostBg, fg };
      if (ok(baseFg(hostBg), hostBg)) return { bg: hostBg };
    }

    const fg = hostFg(baseBg);
    if (fg && ok(fg, baseBg)) return { fg };
    return {};
  };

  const main = pair('background', 'foreground', baseBackground);
  if (main.bg) set('background', main.bg);
  if (main.fg) set('foreground', main.fg);
  const background = main.bg ?? baseBackground;

  // The accent against the background in use (the base accent is kept when it would be unreadable).
  const accent = pair('background', 'accent', undefined, background);
  if (accent.fg) set('accent', accent.fg);

  const selection = pair('selectionBackground', 'selectionForeground', background);
  if (selection.bg) {
    // The selection also backs pressed buttons and tabs and the rulers' highlight, which carry the ordinary text (and
    // the rulers' text): those take it only when that text stays readable on it.
    out['--selected-background'] = toHex(selection.bg);
    const text = [main.fg ?? parseColor(base('--foreground')), main.fg ?? parseColor(base('--ruler-text'))];
    if (text.every(t => t && contrastRatio(t, selection.bg!) >= MIN_CONTRAST)) {
      out['--pressed'] = toHex(selection.bg);
      out['--ruler-highlight'] = toHex(selection.bg);
    }
  }

  if (selection.fg) set('selectionForeground', selection.fg);

  const border = parseColor(colors.border, background);
  if (border) set('border', border);
  return out;
}

/** The tokens (styles.css) an editor surface's colours come from; the background is the token of where it is shown. */
export const EDITOR_THEME_TOKENS: Readonly<Record<Exclude<keyof EditorTheme, 'kind' | 'background'>, string>> = {
  foreground: '--foreground',
  controlBackground: '--control-background',
  border: '--chrome-border',
  selectionBackground: '--selected-background',
  selectionForeground: '--selected-foreground',
  muted: '--muted',
  hover: '--hover',
  accent: '--link',
};

/**
 * The colours an editor surface (a streamed property, category, extended or dialog editor) is drawn with on the server,
 * so it matches the designer's theme around it: the current values of the tokens, resolved by the browser (host
 * colours and high contrast's system colours included) to `#rrggbb`. `resolve` gives a token's colour as the browser
 * computes it; a colour that does not resolve is left out (the server takes the theme's default).
 */
export function editorTheme(kind: ThemeKind, background: string, resolve: (token: string) => string): EditorTheme {
  const theme: EditorTheme = { kind };
  const set = (key: Exclude<keyof EditorTheme, 'kind'>, token: string): void => {
    const color = parseColor(resolve(token));
    if (color) theme[key] = toHex(color);
  };
  set('background', background);
  for (const [key, token] of Object.entries(EDITOR_THEME_TOKENS)) set(key as keyof typeof EDITOR_THEME_TOKENS, token);
  return theme;
}

/** A token's colour as the browser computes it (`rgb(…)`), through a probe element on the root. */
export function computedTokenColor(token: string): string {
  const probe = document.createElement('span');
  probe.style.display = 'none';
  probe.style.color = `var(${token})`;
  document.documentElement.append(probe);
  const color = getComputedStyle(probe).color;
  probe.remove();
  return color;
}

/** The colours of the IDE's theme: the host's (Visual Studio, Rider), else VS Code's variables, else none. */
/**
 * Whether the IDE's high-contrast theme is dark or light: from VS Code's body class, else from the background the host
 * reports, else dark (the usual high-contrast theme).
 */
export function highContrastScheme(body: HTMLElement | null = document.body, colors: HostColors | undefined = ideColors()): 'dark' | 'light' {
  if (body?.classList.contains('vscode-high-contrast-light')) return 'light';
  if (body?.classList.contains('vscode-high-contrast')) return 'dark';
  const background = parseColor(colors?.background);
  if (background) return contrastRatio(background, { r: 0, g: 0, b: 0 }) > contrastRatio(background, { r: 255, g: 255, b: 255 }) ? 'light' : 'dark';
  return 'dark';
}

export function ideColors(): HostColors | undefined {
  return currentHostColors() ?? vscodeColors(getComputedStyle(document.documentElement));
}

/**
 * Applies the theme to the client's chrome (toolbar, rulers, panels, glyphs) through `data-theme` on the root
 * element, which selects the colour tokens in styles.css. The designed surface is never re-themed.
 */
export class ThemeManager {
  private choice: ThemeChoice;
  private readonly listeners: ((theme: ThemeKind) => void)[] = [];

  constructor() {
    this.choice = ThemeManager.load();
    for (const query of ['(prefers-color-scheme: dark)', '(forced-colors: active)']) {
      matchMedia(query).addEventListener('change', () => {
        if (this.choice === 'ide') this.apply();
      });
    }

    onHostThemeChanged(() => {
      if (this.choice === 'ide') this.apply();
    });
    // VS Code changes the body classes and theme attributes when the user switches the colour theme, then its colour
    // variables on the root element (in the same task, so they are set when this runs). The root's style itself is
    // not observed: apply() writes the host's colours there.
    new MutationObserver(() => {
      if (this.choice === 'ide') this.apply();
    }).observe(document.body, { attributes: true, attributeFilter: ['class', 'data-vscode-theme-id', 'data-vscode-theme-name'] });
    this.apply();
  }

  get current(): ThemeChoice {
    return this.choice;
  }

  get effective(): ThemeKind {
    return this.choice === 'ide' ? ideTheme() : this.choice;
  }

  set(choice: ThemeChoice): void {
    this.choice = choice;
    try {
      localStorage.setItem(STORAGE_KEY, choice);
    } catch {
      // Storage can be unavailable (private windows, blocked storage); the choice then lasts for this page only.
    }

    this.apply();
  }

  onChange(listener: (theme: ThemeKind) => void): void {
    this.listeners.push(listener);
  }

  private apply(): void {
    const theme = this.effective;
    const root = document.documentElement;
    root.dataset.theme = theme === 'highContrast' ? 'high-contrast' : theme;
    // A high-contrast theme is dark or light: the system colours of styles.css follow the colour scheme, so
    // a dark one (VS Code's Default High Contrast, Windows' Night sky) is black, not white, also where the OS does not
    // force colours (VS Code's own high-contrast themes, macOS, Linux).
    root.style.colorScheme = theme === 'highContrast' ? highContrastScheme() : theme === 'dark' ? 'dark' : 'light';
    // The IDE theme's own colours (Phase 16j) over the base tokens, only while following the IDE and not in high
    // contrast (which keeps the system colours); a fixed light or dark choice shows the base tokens alone.
    for (const token of HOST_TOKENS) root.style.removeProperty(token);
    const colors = this.choice === 'ide' && theme !== 'highContrast' ? ideColors() : undefined;
    if (colors) {
      const style = getComputedStyle(root);
      const tokens = hostColorTokens(colors, token => style.getPropertyValue(token));
      for (const [token, value] of Object.entries(tokens)) root.style.setProperty(token, value);
    }

    for (const l of this.listeners) l(theme);
  }

  private static load(): ThemeChoice {
    try {
      const saved = localStorage.getItem(STORAGE_KEY);
      if (saved === 'light' || saved === 'dark' || saved === 'ide') return saved;
    } catch {
      // See set().
    }

    return 'ide';
  }
}
