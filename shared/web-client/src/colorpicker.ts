// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

// The color picker shared by the WinForms, WPF and MAUI designers (the same file in each designer's web client).
// A header that is always shown (the old and the new color, a hex box, the eyedropper) over four tabs: Swatches (a
// tonal palette, the colors used recently, custom colors), Web (the named web colors), System (the system colors, or
// what the designer lists in their place) and Custom (saturation and value, hue, opacity, RGB). Each designer says what
// a pick is written as; the picker only shows colors and hands over that text.
// A pick is written at once (one undo step) and the picker stays open; Escape writes back the value it opened with.

/** A color as alpha, red, green and blue, each 0 to 255. */
export type Argb = readonly [number, number, number, number];

/** A named color: its name and its #RRGGBB or #AARRGGBB value. */
export interface NamedColor {
  readonly name: string;
  readonly color: string;
}

/** A color the System tab lists: its name, its value when known (#RRGGBB or #AARRGGBB), and the text it is written as. */
export interface ListedColor {
  readonly name: string;
  readonly color?: string | undefined;
  readonly text: string;
  readonly title?: string | undefined;
}

export interface ColorPickerOptions {
  /** The property's text as shown (a name, a hex value, a resource reference...); empty when it has none. */
  readonly value: string;
  /** The property's color when the designer knows it, else what the value parses as (see parseColor). */
  readonly color?: Argb | undefined;
  /** The named web colors, in any order. */
  readonly webColors: readonly NamedColor[];
  /** The text a web color is written as. */
  readonly webText: (name: string) => string;
  /** The text any other color is written as (a custom color, a swatch, the eyedropper's). */
  readonly customText: (color: Argb) => string;
  /** The System tab: its label, a line under it, and its colors (loaded when the tab is first shown). */
  readonly system?: {
    readonly label: string;
    readonly note?: string;
    readonly empty?: string;
    readonly list: () => Promise<readonly ListedColor[]> | readonly ListedColor[];
  } | undefined;
  /** Writes a text to the property. */
  readonly pick: (text: string) => void;
  /**
   * Puts back what the property had when the picker opened (Reset, the old color, Escape); by default the value is
   * written again. A property that had no value of its own is reset instead, which only the designer can say.
   */
  readonly revert?: (() => void) | undefined;
  /** Closes the picker. */
  readonly close: () => void;
  /** Where the recent and custom colors are kept (localStorage keys start with it). */
  readonly storageKey?: string;
}

export type ColorTab = 'swatches' | 'web' | 'system' | 'custom';

const RECENT_MAX = 10;
const CUSTOM_MAX = 9;

/** Two hex digits. */
function hex2(n: number): string {
  return Math.max(0, Math.min(255, Math.round(n))).toString(16).toUpperCase().padStart(2, '0');
}

/** #RRGGBB for an opaque color, else #AARRGGBB. */
export function argbHex(c: Argb): string {
  return `#${c[0] === 255 ? '' : hex2(c[0])}${hex2(c[1])}${hex2(c[2])}${hex2(c[3])}`;
}

/** #AARRGGBB, always with the alpha. */
export function argbHex8(c: Argb): string {
  return `#${hex2(c[0])}${hex2(c[1])}${hex2(c[2])}${hex2(c[3])}`;
}

/** A color as CSS. */
export function argbCss(c: Argb): string {
  return `rgba(${c[1]}, ${c[2]}, ${c[3]}, ${Math.round((c[0] / 255) * 1000) / 1000})`;
}

/**
 * A color's text as a color: a name from <c>named</c>, #RGB, #ARGB, #RRGGBB, #AARRGGBB (the # may be left out of the
 * longer two), or the WinForms forms "r, g, b" and "a, r, g, b". Undefined when it is none of them.
 */
export function parseColor(text: string | undefined | null, named: readonly NamedColor[] = []): Argb | undefined {
  if (!text) return undefined;
  const t = text.trim();
  const byName = named.find(n => n.name.toLowerCase() === t.toLowerCase());
  if (byName) return parseColor(byName.color);
  const hex = /^#([0-9a-f]{3,4}|[0-9a-f]{6}|[0-9a-f]{8})$|^([0-9a-f]{6}|[0-9a-f]{8})$/i.exec(t);
  if (hex) {
    let d = hex[1] ?? hex[2]!;
    if (d.length <= 4) d = [...d].map(c => c + c).join('');
    if (d.length === 6) d = `FF${d}`;
    return [parseInt(d.slice(0, 2), 16), parseInt(d.slice(2, 4), 16), parseInt(d.slice(4, 6), 16), parseInt(d.slice(6, 8), 16)];
  }

  const parts = /^(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})(?:\s*,\s*(\d{1,3}))?$/.exec(t);
  if (parts) {
    const n = parts.slice(1).filter(p => p !== undefined).map(Number);
    if (n.some(v => v > 255)) return undefined;
    return n.length === 4 ? [n[0]!, n[1]!, n[2]!, n[3]!] : [255, n[0]!, n[1]!, n[2]!];
  }

  return undefined;
}

/** Hue (0 to 360), saturation and value (0 to 1) of a color. */
export function toHsv(c: Argb): [number, number, number] {
  const r = c[1] / 255, g = c[2] / 255, b = c[3] / 255;
  const max = Math.max(r, g, b), min = Math.min(r, g, b), d = max - min;
  let h = 0;
  if (d) h = max === r ? ((g - b) / d) % 6 : max === g ? (b - r) / d + 2 : (r - g) / d + 4;
  return [(h * 60 + 360) % 360, max ? d / max : 0, max];
}

/** A color from hue, saturation, value and alpha. */
export function fromHsv(h: number, s: number, v: number, a: number): Argb {
  const f = (n: number): number => {
    const k = (n + h / 60) % 6;
    return Math.round((v - v * s * Math.max(0, Math.min(k, 4 - k, 1))) * 255);
  };
  return [Math.round(a), f(5), f(3), f(1)];
}

function fromHsl(h: number, s: number, l: number): string {
  const a = s * Math.min(l, 1 - l);
  const f = (n: number): number => {
    const k = (n + h / 30) % 12;
    return Math.round((l - a * Math.max(-1, Math.min(k - 3, 9 - k, 1))) * 255);
  };
  return `#${hex2(f(0))}${hex2(f(8))}${hex2(f(4))}`;
}

/** The Swatches tab's palette: six rows of ten, a gray then nine hues, from light to dark. */
export const PALETTE: readonly string[] = (() => {
  const hues = [0, 28, 50, 95, 165, 198, 222, 265, 320];
  const lightness = [0.92, 0.8, 0.66, 0.52, 0.38, 0.24];
  const grays = [1, 0.86, 0.68, 0.46, 0.26, 0];
  const out: string[] = [];
  lightness.forEach((l, row) => {
    out.push(fromHsl(0, 0, grays[row]!));
    for (const h of hues) out.push(fromHsl(h, h === 50 ? 0.9 : 0.72, l));
  });
  return out;
})();

/** Web colors in hue order: the colorful ones by hue then from light to dark, then the grays from white to black. */
export function byHue(colors: readonly NamedColor[]): NamedColor[] {
  const key = (n: NamedColor): [number, number, number] => {
    const c = parseColor(n.color) ?? [255, 0, 0, 0];
    const [h, s, v] = toHsv(c);
    return s < 0.12 || c[0] < 255 ? [1, 0, -v] : [0, Math.round(h / 12), -v];
  };
  return [...colors].sort((x, y) => {
    const a = key(x), b = key(y);
    return a[0] - b[0] || a[1] - b[1] || a[2] - b[2];
  });
}

interface Stored {
  color: string;
  text: string;
  label: string;
}

function load(key: string | undefined): Stored[] {
  if (!key) return [];
  try {
    const parsed = JSON.parse(localStorage.getItem(key) ?? '[]') as unknown;
    return Array.isArray(parsed)
      ? parsed.filter((s): s is Stored => typeof s === 'object' && s !== null && typeof (s as Stored).color === 'string' && typeof (s as Stored).text === 'string' && typeof (s as Stored).label === 'string')
      : [];
  } catch {
    return [];
  }
}

function save(key: string | undefined, items: readonly Stored[]): void {
  if (!key) return;
  try {
    localStorage.setItem(key, JSON.stringify(items));
  } catch {
    // not kept
  }
}

function el<K extends keyof HTMLElementTagNameMap>(tag: K, className?: string, text?: string): HTMLElementTagNameMap[K] {
  const e = document.createElement(tag);
  if (className) e.className = className;
  if (text !== undefined) e.textContent = text;
  return e;
}

function button(className: string, label: string, text?: string): HTMLButtonElement {
  const b = el('button', className, text);
  b.type = 'button';
  b.title = label;
  b.setAttribute('aria-label', label);
  return b;
}

const EYEDROPPER_ICON = '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="m2 22 1-1h3l9-9"/><path d="M3 21v-3l9-9"/><path d="m15 6 3.4-3.4a2.1 2.1 0 1 1 3 3L18 9l.4.4a2.1 2.1 0 1 1-3 3l-3.8-3.8a2.1 2.1 0 1 1 3-3l.4.4Z"/></svg>';

type EyeDropperCtor = new () => { open(): Promise<{ sRGBHex: string }> };

/** The tab a value opens on: Web for a web color's name, System for a listed text, else Swatches. */
export function initialTab(value: string, web: readonly NamedColor[], systemTexts: readonly string[]): ColorTab {
  const v = value.trim().toLowerCase();
  if (v === '') return 'swatches';
  if (web.some(n => n.name.toLowerCase() === v)) return 'web';
  if (systemTexts.some(t => t.trim().toLowerCase() === v)) return 'system';
  return 'swatches';
}

/** The picker; the caller places it (it is a popup of its own, class <c>cp</c>). */
export function createColorPicker(o: ColorPickerOptions): HTMLElement {
  const recentKey = o.storageKey ? `${o.storageKey}.recent` : undefined;
  const customKey = o.storageKey ? `${o.storageKey}.custom` : undefined;
  const original = o.value;
  const old: Argb | undefined = o.color ?? parseColor(o.value, o.webColors);
  let current: Argb = old ?? [255, 255, 255, 255];
  let [hue, sat, val] = toHsv(current);
  let alpha = current[0];
  let written = original;
  let closed = false;
  let selectedText = original.trim();

  const root = el('div', 'cp');
  root.setAttribute('role', 'dialog');
  root.setAttribute('aria-label', 'Color');

  // Header: old | new, hex, eyedropper.
  const head = el('div', 'cp-head');
  const compare = el('div', 'cp-compare');
  const oldSwatch = button('cp-old', 'Back to the color it had');
  oldSwatch.style.setProperty('--cp-swatch', old ? argbCss(old) : 'transparent');
  oldSwatch.dataset.empty = String(!old);
  const newSwatch = el('span', 'cp-new');
  compare.append(oldSwatch, newSwatch);
  const hexLabel = el('label', 'cp-hex');
  hexLabel.append(el('span', 'cp-hash', '#'));
  const hex = el('input', 'cp-hex-input');
  hex.type = 'text';
  hex.spellcheck = false;
  hex.setAttribute('aria-label', 'Hex');
  hexLabel.append(hex);
  head.append(compare, hexLabel);
  const EyeDropperApi = (window as unknown as { EyeDropper?: EyeDropperCtor }).EyeDropper;
  if (EyeDropperApi) {
    const dropper = button('cp-eyedropper', 'Pick a color from the screen');
    dropper.innerHTML = EYEDROPPER_ICON;
    dropper.addEventListener('click', () => {
      void new EyeDropperApi().open().then(result => {
        const c = parseColor(result.sRGBHex);
        if (c) write(c, o.customText(c), argbHex(c));
      }).catch(() => undefined);
    });
    head.append(dropper);
  }

  // Tabs.
  const tabs = el('div', 'cp-tabs');
  tabs.setAttribute('role', 'tablist');
  const body = el('div', 'cp-body');
  const panes = new Map<ColorTab, HTMLElement>();
  const tabButtons = new Map<ColorTab, HTMLButtonElement>();
  const labels: [ColorTab, string][] = [['swatches', 'Swatches'], ['web', 'Web']];
  if (o.system) labels.push(['system', o.system.label]);
  labels.push(['custom', 'Custom']);
  for (const [id, label] of labels) {
    const t = el('button', 'cp-tab', label);
    t.type = 'button';
    t.setAttribute('role', 'tab');
    t.dataset.tab = id;
    t.addEventListener('click', () => show(id));
    tabs.append(t);
    tabButtons.set(id, t);
    const pane = el('div', `cp-pane cp-pane-${id}`);
    pane.setAttribute('role', 'tabpanel');
    pane.hidden = true;
    panes.set(id, pane);
    body.append(pane);
  }

  // Footer: what the value is, and Reset.
  const foot = el('div', 'cp-foot');
  const status = el('span', 'cp-status');
  const reset = el('button', 'cp-reset', 'Reset');
  reset.type = 'button';
  reset.title = 'Back to the color it had';
  reset.disabled = o.revert === undefined && original.trim() === '';
  foot.append(status, reset);
  root.append(head, tabs, body, foot);

  const refreshers: (() => void)[] = [];
  const refresh = (): void => {
    newSwatch.style.setProperty('--cp-swatch', argbCss(current));
    if (document.activeElement !== hex) hex.value = argbHex(current).slice(1);
    status.textContent = selectedText === '' ? '' : selectedText;
    status.title = selectedText;
    for (const r of refreshers) r();
  };

  /** Writes a text (once) and shows its color; the picker stays open. */
  const write = (c: Argb, text: string, label: string, remember = true): void => {
    // A closed picker writes nothing more (its hex box may still report a change as it goes).
    if (closed || !root.isConnected) return;
    current = c;
    [hue, sat, val] = c[1] === c[2] && c[2] === c[3] ? [hue, 0, c[1] / 255] : toHsv(c);
    alpha = c[0];
    selectedText = text;
    if (text !== written) {
      written = text;
      o.pick(text);
    }

    if (remember) {
      const color = argbHex8(c);
      recent = [{ color, text, label }, ...recent.filter(r => r.text !== text)].slice(0, RECENT_MAX);
      save(recentKey, recent);
      renderRecent();
    }

    refresh();
  };

  const canRevert = o.revert !== undefined || original.trim() !== '';
  const revert = (): void => {
    if (!canRevert || written === original) return;
    written = original;
    if (o.revert) o.revert();
    else o.pick(original);
    if (old) {
      current = old;
      [hue, sat, val] = toHsv(old);
      alpha = old[0];
    }

    selectedText = original.trim();
    refresh();
  };
  oldSwatch.addEventListener('click', revert);
  reset.addEventListener('click', revert);
  oldSwatch.disabled = !canRevert;

  const commitHex = (): void => {
    const t = hex.value.trim();
    const named = o.webColors.find(n => n.name.toLowerCase() === t.toLowerCase());
    const c = parseColor(named ? named.color : t);
    if (!c) {
      hex.value = argbHex(current).slice(1);
      return;
    }

    if (named) write(c, o.webText(named.name), named.name);
    else write(c, o.customText(c), argbHex(c));
  };
  hex.addEventListener('keydown', e => {
    if (e.key === 'Enter') {
      e.preventDefault();
      commitHex();
    }
  });
  hex.addEventListener('change', commitHex);

  root.addEventListener('keydown', e => {
    // Keys typed in the picker are its own, not the surface's shortcuts; Ctrl and Cmd combinations (Ctrl+S) still are.
    if (!e.ctrlKey && !e.metaKey) e.stopPropagation();
    if (e.key === 'Escape') {
      e.preventDefault();
      revert();
      closed = true;
      o.close();
    }
  });

  // Swatches: palette, recent, custom.
  const chip = (color: string, label: string, on: () => void): HTMLButtonElement => {
    const b = button('cp-chip', label);
    b.dataset.color = color;
    b.style.setProperty('--cp-swatch', argbCss(parseColor(color) ?? [0, 0, 0, 0]));
    b.addEventListener('click', on);
    return b;
  };
  const swatches = panes.get('swatches')!;
  const palette = el('div', 'cp-grid cp-palette');
  for (const color of PALETTE) {
    const c = parseColor(color)!;
    palette.append(chip(color, color, () => write(c, o.customText(c), color)));
  }

  let recent = load(recentKey);
  let custom = load(customKey);
  const recentGrid = el('div', 'cp-grid cp-recent');
  const customGrid = el('div', 'cp-grid cp-custom');
  const renderRecent = (): void => {
    recentGrid.replaceChildren(...recent.map(r => chip(r.color, r.label, () => write(parseColor(r.color)!, r.text, r.label))));
    if (recent.length === 0) recentGrid.append(el('span', 'cp-none', 'Colors you pick show here.'));
  };
  const renderCustom = (): void => {
    customGrid.replaceChildren(...custom.map(r => {
      const c = parseColor(r.color)!;
      const b = chip(r.color, `${r.label} (right-click to remove)`, () => write(c, o.customText(c), r.label));
      b.addEventListener('contextmenu', e => {
        e.preventDefault();
        custom = custom.filter(x => x !== r);
        save(customKey, custom);
        renderCustom();
      });
      return b;
    }));
    if (custom.length < CUSTOM_MAX) {
      const add = button('cp-add', 'Add the current color to the custom colors', '+');
      add.addEventListener('click', () => {
        const color = argbHex8(current);
        if (!custom.some(x => x.color === color)) {
          custom = [...custom, { color, text: o.customText(current), label: argbHex(current) }];
          save(customKey, custom);
        }

        renderCustom();
      });
      customGrid.append(add);
    }
  };
  renderRecent();
  renderCustom();
  swatches.append(palette, el('div', 'cp-heading', 'Recent'), recentGrid, el('div', 'cp-heading', 'Custom colors'), customGrid);
  refreshers.push(() => {
    const now = argbHex8(current);
    for (const b of swatches.querySelectorAll<HTMLElement>('.cp-chip')) {
      const c = parseColor(b.dataset.color);
      b.setAttribute('aria-pressed', String(!!c && argbHex8(c) === now));
    }
  });

  // Web: search and sort.
  const web = panes.get('web')!;
  const webBar = el('div', 'cp-bar');
  const search = el('input', 'cp-search');
  search.type = 'search';
  search.placeholder = 'Search web colors';
  search.setAttribute('aria-label', 'Search web colors');
  const sort = el('button', 'cp-sort');
  sort.type = 'button';
  let alphabetical = false;
  webBar.append(search, sort);
  const webList = el('div', 'cp-list cp-web-list');
  webList.setAttribute('role', 'listbox');
  webList.setAttribute('aria-label', 'Web colors');
  const hueOrder = byHue(o.webColors);
  const nameOrder = [...o.webColors].sort((a, b) => a.name.localeCompare(b.name));
  const row = (name: string, color: string | undefined, text: string, title?: string, detail?: string): HTMLButtonElement => {
    const b = el('button', 'cp-row');
    b.type = 'button';
    b.setAttribute('role', 'option');
    b.dataset.text = text;
    b.title = title ?? name;
    const sw = el('span', 'cp-row-swatch');
    const c = parseColor(color);
    sw.style.setProperty('--cp-swatch', c ? argbCss(c) : 'transparent');
    sw.dataset.empty = String(!c);
    b.append(sw, el('span', 'cp-row-name', name));
    if (detail) b.append(el('span', 'cp-row-detail', detail));
    b.addEventListener('click', () => write(c ?? current, text, name));
    return b;
  };
  const renderWeb = (): void => {
    const q = search.value.trim().toLowerCase();
    const list = (alphabetical ? nameOrder : hueOrder).filter(n => q === '' || n.name.toLowerCase().includes(q));
    webList.replaceChildren(...list.map(n => row(n.name, n.color, o.webText(n.name))));
    if (list.length === 0) webList.append(el('span', 'cp-none', 'No web color matches.'));
    sort.textContent = alphabetical ? 'A–Z' : 'By hue';
    sort.title = alphabetical ? 'Sorted by name: sort by hue' : 'Sorted by hue: sort by name';
    markSelected(webList);
  };
  search.addEventListener('input', renderWeb);
  sort.addEventListener('click', () => {
    alphabetical = !alphabetical;
    renderWeb();
  });
  web.append(webBar, webList);

  const markSelected = (list: HTMLElement): void => {
    for (const b of list.querySelectorAll<HTMLElement>('.cp-row')) {
      b.setAttribute('aria-selected', String(b.dataset.text!.trim().toLowerCase() === selectedText.toLowerCase()));
    }
  };
  refreshers.push(() => {
    for (const p of [webList, systemList]) markSelected(p);
  });

  // System: loaded once, when first shown.
  const system = panes.get('system');
  const systemList = el('div', 'cp-list cp-system-list');
  systemList.setAttribute('role', 'listbox');
  let systemTexts: string[] = [];
  let systemLoaded: Promise<void> | undefined;
  const loadSystem = (): Promise<void> => {
    if (!o.system) return Promise.resolve();
    systemLoaded ??= (async () => {
      systemList.textContent = 'Loading…';
      let items: readonly ListedColor[];
      try {
        items = await o.system!.list();
      } catch {
        systemList.textContent = 'The colors could not be listed.';
        return;
      }

      systemTexts = items.map(i => i.text);
      // A value that is one of them (a system color, a resource) shows its color as the old one.
      const mine = items.find(i => i.text.trim().toLowerCase() === original.trim().toLowerCase());
      const mineColor = parseColor(mine?.color);
      if (mineColor && !old) {
        oldSwatch.style.setProperty('--cp-swatch', argbCss(mineColor));
        oldSwatch.dataset.empty = 'false';
        if (written === original) {
          current = mineColor;
          [hue, sat, val] = toHsv(mineColor);
          alpha = mineColor[0];
          refresh();
        }
      }

      systemList.replaceChildren(...items.map(i => row(i.name, i.color, i.text, i.title, i.color ? argbHex(parseColor(i.color) ?? [0, 0, 0, 0]) : undefined)));
      if (items.length === 0) systemList.append(el('span', 'cp-none', o.system!.empty ?? 'No colors.'));
      systemList.dataset.items = String(items.length);
      markSelected(systemList);
    })();
    return systemLoaded;
  };
  if (system && o.system) {
    systemList.setAttribute('aria-label', o.system.label);
    if (o.system.note) system.append(el('p', 'cp-note', o.system.note));
    system.append(systemList);
  }

  // Custom: saturation and value, hue, opacity, RGBA.
  const customPane = panes.get('custom')!;
  const field = el('div', 'cp-field');
  field.setAttribute('role', 'slider');
  field.setAttribute('aria-label', 'Saturation and brightness');
  field.tabIndex = 0;
  const thumb = el('span', 'cp-field-thumb');
  field.append(thumb);
  const slider = (label: string, max: number, className: string): HTMLInputElement => {
    const s = el('input', `cp-slider ${className}`);
    s.type = 'range';
    s.min = '0';
    s.max = String(max);
    s.setAttribute('aria-label', label);
    return s;
  };
  const hueSlider = slider('Hue', 359, 'cp-hue');
  const alphaSlider = slider('Opacity', 255, 'cp-alpha');
  const sliderRow = (label: string, s: HTMLInputElement): HTMLElement => {
    const l = el('label', 'cp-slider-row');
    l.append(el('span', undefined, label), s);
    return l;
  };
  const channels = el('div', 'cp-channels');
  const channelInputs = (['A', 'R', 'G', 'B'] as const).map((label, i) => {
    const l = el('label', 'cp-channel');
    const input = el('input');
    input.type = 'number';
    input.min = '0';
    input.max = '255';
    input.setAttribute('aria-label', { A: 'Alpha', R: 'Red', G: 'Green', B: 'Blue' }[label]);
    l.append(label, input);
    input.addEventListener('change', () => {
      const n = Math.max(0, Math.min(255, Math.round(Number(input.value) || 0)));
      const c: [number, number, number, number] = [...current];
      c[i] = n;
      write(c, o.customText(c), argbHex(c));
    });
    return { input, index: i, label: l };
  });
  // RGB first, then A, as people read them.
  channels.append(channelInputs[1]!.label, channelInputs[2]!.label, channelInputs[3]!.label, channelInputs[0]!.label);
  customPane.append(field, sliderRow('Hue', hueSlider), sliderRow('Opacity', alphaSlider), channels);

  // A gesture shows the color as it goes and writes it once, when it is let go.
  const preview = (): void => {
    current = fromHsv(hue, sat, val, alpha);
    selectedText = o.customText(current);
    refresh();
  };
  const commitCustom = (): void => write(current, o.customText(current), argbHex(current));
  const fieldAt = (e: PointerEvent): void => {
    const r = field.getBoundingClientRect();
    sat = Math.max(0, Math.min(1, (e.clientX - r.left) / r.width));
    val = Math.max(0, Math.min(1, 1 - (e.clientY - r.top) / r.height));
    preview();
  };
  field.addEventListener('pointerdown', e => {
    field.setPointerCapture(e.pointerId);
    fieldAt(e);
  });
  field.addEventListener('pointermove', e => {
    if (field.hasPointerCapture(e.pointerId)) fieldAt(e);
  });
  field.addEventListener('pointerup', e => {
    if (field.hasPointerCapture(e.pointerId)) {
      field.releasePointerCapture(e.pointerId);
      commitCustom();
    }
  });
  field.addEventListener('keydown', e => {
    const step = e.shiftKey ? 0.1 : 0.01;
    const moves: Record<string, [number, number]> = { ArrowLeft: [-step, 0], ArrowRight: [step, 0], ArrowUp: [0, step], ArrowDown: [0, -step] };
    const move = moves[e.key];
    if (!move) return;
    e.preventDefault();
    sat = Math.max(0, Math.min(1, sat + move[0]));
    val = Math.max(0, Math.min(1, val + move[1]));
    preview();
    commitCustom();
  });
  hueSlider.addEventListener('input', () => {
    hue = Number(hueSlider.value);
    preview();
  });
  alphaSlider.addEventListener('input', () => {
    alpha = Number(alphaSlider.value);
    preview();
  });
  for (const s of [hueSlider, alphaSlider]) s.addEventListener('change', commitCustom);
  refreshers.push(() => {
    field.style.setProperty('--cp-hue', `hsl(${Math.round(hue)}, 100%, 50%)`);
    thumb.style.left = `${sat * 100}%`;
    thumb.style.top = `${(1 - val) * 100}%`;
    field.setAttribute('aria-valuetext', `Saturation ${Math.round(sat * 100)}%, brightness ${Math.round(val * 100)}%`);
    if (document.activeElement !== hueSlider) hueSlider.value = String(Math.round(hue));
    if (document.activeElement !== alphaSlider) alphaSlider.value = String(alpha);
    alphaSlider.style.setProperty('--cp-opaque', `rgb(${current[1]}, ${current[2]}, ${current[3]})`);
    for (const ch of channelInputs) if (document.activeElement !== ch.input) ch.input.value = String(current[ch.index]);
  });

  const show = (id: ColorTab): void => {
    for (const [t, b] of tabButtons) b.setAttribute('aria-selected', String(t === id));
    for (const [t, p] of panes) p.hidden = t !== id;
    root.dataset.tab = id;
    if (id === 'web' && webList.childElementCount === 0) renderWeb();
    if (id === 'system') void loadSystem();
  };

  refresh();
  const first = initialTab(original, o.webColors, []);
  show(first);
  // A value that is a system color opens on that tab once the list says so.
  if (first === 'swatches' && o.system && original.trim() !== '') {
    void loadSystem().then(() => {
      if (root.dataset.tab === 'swatches' && initialTab(original, [], systemTexts) === 'system') show('system');
    });
  }

  queueMicrotask(() => (root.querySelector<HTMLElement>('.cp-tab[aria-selected="true"]') ?? hex).focus());
  return root;
}
