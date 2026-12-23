// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { PropertyInfo, ProjectImagesResult, ResourceInfo } from '../../protocol-ts/src/protocol';
import { argbHex, createColorPicker, type ListedColor, type NamedColor } from './colorpicker';
import { cssFontFamily } from './fonteditor';
import { cssGradient, formatGradient, parseGradient, stopHex, type GradientSpec } from './gradient';

/**
 * The property grid's value editors by type (Phase 9c). Each writes text the server parses as XAML would
 * (`property/set` with text), so what is written is exactly what the source gets. Undefined resets the property.
 */
export type Commit = (text: string | undefined) => void;

/** Writes object markup as a property element (a gradient brush). */
export type CommitMarkup = (markup: string) => void;

/** One value of the Transform editor: a transform's property (`RotateTransform.Angle`) and its text, undefined for the default. */
export interface TransformValue {
  name: string;
  text?: string;
}

/**
 * What some editors need from the property grid: writing markup, listing the project's images, the brushes in scope
 * (the brush editor's Brush Resources tab), writing transform values and another property (the Transform editor's
 * centre point is RenderTransformOrigin).
 */
export interface EditorServices {
  commitMarkup?: CommitMarkup;
  images?: () => Promise<ProjectImagesResult>;
  brushResources?: () => Promise<ResourceInfo[]>;
  setTransform?: (values: TransformValue[]) => void;
  setOther?: (name: string, text: string | undefined) => void;
  /** The element's RenderTransformOrigin as shown, for the Transform editor's centre point. */
  transformOrigin?: string;
  /** Opens the font editor (fonteditor.ts) in the row's editor, under its button, for the FontFamily row. */
  openFont?: (host: HTMLElement, anchor: HTMLElement) => void;
}

export interface ValueEditor {
  /** The row's editing area. */
  element: HTMLElement;
  /** The control a label points at (focus target). */
  focus: HTMLElement;
}

/** The WPF named colours (System.Windows.Media.Colors) and their sRGB values. */
export const NAMED_COLORS: Readonly<Record<string, string>> = {
  AliceBlue: '#F0F8FF', AntiqueWhite: '#FAEBD7', Aqua: '#00FFFF', Aquamarine: '#7FFFD4', Azure: '#F0FFFF', Beige: '#F5F5DC',
  Bisque: '#FFE4C4', Black: '#000000', BlanchedAlmond: '#FFEBCD', Blue: '#0000FF', BlueViolet: '#8A2BE2', Brown: '#A52A2A',
  BurlyWood: '#DEB887', CadetBlue: '#5F9EA0', Chartreuse: '#7FFF00', Chocolate: '#D2691E', Coral: '#FF7F50', CornflowerBlue: '#6495ED',
  Cornsilk: '#FFF8DC', Crimson: '#DC143C', Cyan: '#00FFFF', DarkBlue: '#00008B', DarkCyan: '#008B8B', DarkGoldenrod: '#B8860B',
  DarkGray: '#A9A9A9', DarkGreen: '#006400', DarkKhaki: '#BDB76B', DarkMagenta: '#8B008B', DarkOliveGreen: '#556B2F', DarkOrange: '#FF8C00',
  DarkOrchid: '#9932CC', DarkRed: '#8B0000', DarkSalmon: '#E9967A', DarkSeaGreen: '#8FBC8F', DarkSlateBlue: '#483D8B', DarkSlateGray: '#2F4F4F',
  DarkTurquoise: '#00CED1', DarkViolet: '#9400D3', DeepPink: '#FF1493', DeepSkyBlue: '#00BFFF', DimGray: '#696969', DodgerBlue: '#1E90FF',
  Firebrick: '#B22222', FloralWhite: '#FFFAF0', ForestGreen: '#228B22', Fuchsia: '#FF00FF', Gainsboro: '#DCDCDC', GhostWhite: '#F8F8FF',
  Gold: '#FFD700', Goldenrod: '#DAA520', Gray: '#808080', Green: '#008000', GreenYellow: '#ADFF2F', Honeydew: '#F0FFF0',
  HotPink: '#FF69B4', IndianRed: '#CD5C5C', Indigo: '#4B0082', Ivory: '#FFFFF0', Khaki: '#F0E68C', Lavender: '#E6E6FA',
  LavenderBlush: '#FFF0F5', LawnGreen: '#7CFC00', LemonChiffon: '#FFFACD', LightBlue: '#ADD8E6', LightCoral: '#F08080', LightCyan: '#E0FFFF',
  LightGoldenrodYellow: '#FAFAD2', LightGray: '#D3D3D3', LightGreen: '#90EE90', LightPink: '#FFB6C1', LightSalmon: '#FFA07A', LightSeaGreen: '#20B2AA',
  LightSkyBlue: '#87CEFA', LightSlateGray: '#778899', LightSteelBlue: '#B0C4DE', LightYellow: '#FFFFE0', Lime: '#00FF00', LimeGreen: '#32CD32',
  Linen: '#FAF0E6', Magenta: '#FF00FF', Maroon: '#800000', MediumAquamarine: '#66CDAA', MediumBlue: '#0000CD', MediumOrchid: '#BA55D3',
  MediumPurple: '#9370DB', MediumSeaGreen: '#3CB371', MediumSlateBlue: '#7B68EE', MediumSpringGreen: '#00FA9A', MediumTurquoise: '#48D1CC', MediumVioletRed: '#C71585',
  MidnightBlue: '#191970', MintCream: '#F5FFFA', MistyRose: '#FFE4E1', Moccasin: '#FFE4B5', NavajoWhite: '#FFDEAD', Navy: '#000080',
  OldLace: '#FDF5E6', Olive: '#808000', OliveDrab: '#6B8E23', Orange: '#FFA500', OrangeRed: '#FF4500', Orchid: '#DA70D6',
  PaleGoldenrod: '#EEE8AA', PaleGreen: '#98FB98', PaleTurquoise: '#AFEEEE', PaleVioletRed: '#DB7093', PapayaWhip: '#FFEFD5', PeachPuff: '#FFDAB9',
  Peru: '#CD853F', Pink: '#FFC0CB', Plum: '#DDA0DD', PowderBlue: '#B0E0E6', Purple: '#800080', Red: '#FF0000',
  RosyBrown: '#BC8F8F', RoyalBlue: '#4169E1', SaddleBrown: '#8B4513', Salmon: '#FA8072', SandyBrown: '#F4A460', SeaGreen: '#2E8B57',
  SeaShell: '#FFF5EE', Sienna: '#A0522D', Silver: '#C0C0C0', SkyBlue: '#87CEEB', SlateBlue: '#6A5ACD', SlateGray: '#708090',
  Snow: '#FFFAFA', SpringGreen: '#00FF7F', SteelBlue: '#4682B4', Tan: '#D2B48C', Teal: '#008080', Thistle: '#D8BFD8',
  Tomato: '#FF6347', Transparent: '#00FFFFFF', Turquoise: '#40E0D0', Violet: '#EE82EE', Wheat: '#F5DEB3', White: '#FFFFFF',
  WhiteSmoke: '#F5F5F5', Yellow: '#FFFF00', YellowGreen: '#9ACD32',
};

/** A XAML colour value (a name, #RGB, #ARGB, #RRGGBB or #AARRGGBB) as CSS, or undefined when it is not one. */
export function cssColor(value: string | undefined | null): string | undefined {
  if (!value) return undefined;
  const v = value.trim();
  const named = Object.keys(NAMED_COLORS).find(n => n.toLowerCase() === v.toLowerCase());
  const hex = named ? NAMED_COLORS[named]! : v;
  const m = /^#([0-9a-f]{3,4}|[0-9a-f]{6}|[0-9a-f]{8})$/i.exec(hex);
  if (!m) return undefined;
  let digits = m[1]!;
  if (digits.length <= 4) digits = [...digits].map(c => c + c).join('');
  if (digits.length === 6) digits = 'FF' + digits;
  const a = parseInt(digits.slice(0, 2), 16) / 255;
  return `rgba(${parseInt(digits.slice(2, 4), 16)}, ${parseInt(digits.slice(4, 6), 16)}, ${parseInt(digits.slice(6, 8), 16)}, ${Math.round(a * 1000) / 1000})`;
}

/** #AARRGGBB (or #RRGGBB when opaque) from an #RRGGBB colour and an alpha of 0 to 255. */
export function hexColor(rgb: string, alpha: number): string {
  const body = rgb.replace('#', '').toUpperCase();
  const a = Math.max(0, Math.min(255, Math.round(alpha)));
  return a === 255 ? `#${body}` : `#${a.toString(16).toUpperCase().padStart(2, '0')}${body}`;
}

/** The four parts of a Thickness or CornerRadius ("5", "5,10" or "1,2,3,4"), or undefined when it is not one. */
export function fourParts(value: string | undefined | null): [string, string, string, string] | undefined {
  if (value === undefined || value === null || value.trim() === '') return ['0', '0', '0', '0'];
  const parts = value.split(/[\s,]+/).filter(p => p !== '');
  if (parts.some(p => !/^-?(\d+(\.\d*)?|\.\d+)$/.test(p))) return undefined;
  if (parts.length === 1) return [parts[0]!, parts[0]!, parts[0]!, parts[0]!];
  if (parts.length === 2) return [parts[0]!, parts[1]!, parts[0]!, parts[1]!];
  if (parts.length === 4) return [parts[0]!, parts[1]!, parts[2]!, parts[3]!];
  return undefined;
}

/** The shortest text for four parts: "5" when all are equal, "5,10" for horizontal/vertical pairs, else all four. */
export function joinParts(parts: readonly string[]): string {
  const [a, b, c, d] = parts.map(p => p.trim() === '' ? '0' : p.trim());
  if (a === b && b === c && c === d) return a!;
  if (a === c && b === d) return `${a},${b}`;
  return `${a},${b},${c},${d}`;
}

/** How the sides of a Thickness move together in its drop-down: all four, left/right and top/bottom in pairs, or each alone. */
export type SideLink = 'all' | 'pairs' | 'each';

/** The link a Thickness starts with, from its value: all sides equal, pairs equal ("5,10"), or each side alone. */
export function sideLink(parts: readonly string[]): SideLink {
  const [l, t, r, b] = parts;
  if (l === t && t === r && r === b) return 'all';
  return l === r && t === b ? 'pairs' : 'each';
}

/**
 * The four sides (Left, Top, Right, Bottom) after one side is set to a value: in 'all' every side takes it, in 'pairs'
 * its opposite side too, in 'each' that side alone.
 */
export function linkSides(parts: readonly string[], side: number, value: string, link: SideLink): [string, string, string, string] {
  const next = [parts[0] ?? '', parts[1] ?? '', parts[2] ?? '', parts[3] ?? ''] as [string, string, string, string];
  if (link === 'all') return [value, value, value, value];
  next[side] = value;
  if (link === 'pairs') next[(side + 2) % 4] = value;
  return next;
}

/** A side's text as a XAML length (a number, decimals and negatives too), or undefined when it is not one. */
export function sideNumber(text: string): string | undefined {
  const t = text.trim();
  if (!/^-?(\d+(\.\d*)?|\.\d+)$/.test(t)) return undefined;
  return String(Number(t));
}

/** Steps a number by the arrow keys (Shift: by 10), keeping the text as it was when it is not a number. */
export function stepNumber(text: string, delta: number, integer: boolean): string {
  const n = Number(text.trim());
  if (text.trim() === '' || !Number.isFinite(n)) return text;
  const next = n + delta;
  return integer ? String(Math.round(next)) : String(Math.round(next * 1000) / 1000);
}

/**
 * An opacity (0 to 1) as Visual Studio shows it, a percentage: 0.37 is "37%". Other text (a binding, a resource) is
 * shown as it is.
 */
export function percentText(value: string): string {
  const t = value.trim();
  const n = Number(t);
  return t === '' || !Number.isFinite(n) ? value : `${Math.round(n * 10000) / 100}%`;
}

/** A typed percentage ("37", "37%") as the opacity it means ("0.37"); other text is written as it is. */
export function percentValue(text: string): string {
  const t = text.trim();
  const m = /^(-?\d+(?:\.\d+)?|-?\.\d+)\s*%?$/.exec(t);
  return m ? String(Math.round(Number(m[1]!) * 100) / 10000) : text;
}

/** Which editor a property gets, from its type name and standard values. */
export function editorKind(p: PropertyInfo): 'boolean' | 'brush' | 'color' | 'thickness' | 'corner' | 'font' | 'combo' | 'select' | 'number' | 'percent' | 'point' | 'image' | 'transform' | 'object' | 'text' {
  const type = p.type.replace(/\?$/, '');
  // A point (RenderTransformOrigin): X and Y boxes, as Visual Studio's point editor (W9).
  if (type === 'Point') return 'point';
  // Opacity, as Visual Studio shows it: a percentage that writes 0 to 1.
  if (type === 'Double' && (p.name === 'Opacity' || p.name.endsWith('.Opacity'))) return 'percent';
  if (type === 'Transform') return 'transform';
  // An object without a text form (Effect, ContextMenu, Style; Phase 16n): its type and "New".
  if (p.canCreate === true && type !== 'Object') return 'object';
  if (type === 'Boolean') return 'boolean';
  if (type === 'Brush' || type === 'SolidColorBrush') return 'brush';
  if (type === 'Color') return 'color';
  if (type === 'Thickness') return 'thickness';
  if (type === 'CornerRadius') return 'corner';
  if (type === 'ImageSource' || type === 'BitmapSource' || type === 'BitmapImage') return 'image';
  // A font family: any family's name, and the font editor (family, size, weight, style and decorations together).
  if (type === 'FontFamily') return 'font';
  // A list that also takes other text: a cursor file, a numeric weight or stretch ("600").
  if (p.standardValues && (type === 'Cursor' || type === 'FontWeight' || type === 'FontStretch')) return 'combo';
  if (p.standardValues) return 'select';
  if (['Double', 'Single', 'Int32', 'Int64', 'Int16', 'Byte', 'Decimal'].includes(type)) return 'number';
  return 'text';
}

/** A text box that commits on Enter or when it loses focus, and restores on Escape. */
export function textBox(value: string, commit: Commit, placeholder = ''): HTMLInputElement {
  const text = document.createElement('input');
  text.type = 'text';
  text.value = value;
  text.dataset.shown = value;
  text.placeholder = placeholder;
  text.spellcheck = false;
  const send = (): void => {
    if (text.value !== text.dataset.shown) {
      text.dataset.shown = text.value;
      commit(text.value);
    }
  };
  text.addEventListener('keydown', e => {
    if (e.key === 'Enter') {
      send();
      text.blur();
    } else if (e.key === 'Escape') {
      text.value = value;
      text.blur();
    }
  });
  text.addEventListener('blur', send);
  return text;
}

/** What the grid keeps across renders: the four-side rows left open. */
export interface EditorState {
  expanded: Set<string>;
}

/** Raised (bubbling) on the editor when a picker closes, so the grid can show values it held back while it was open. */
export const EDITOR_CLOSED = 'property-editor-closed';

export function createEditor(p: PropertyInfo, id: string, commit: Commit, placeholder: string, state: EditorState = { expanded: new Set() }, services: EditorServices = {}): ValueEditor {
  const value = p.displayValue ?? '';
  switch (editorKind(p)) {
    case 'boolean': {
      const box = document.createElement('input');
      box.type = 'checkbox';
      box.className = 'prop-check';
      box.checked = value === 'True';
      box.indeterminate = p.displayValue === undefined || p.displayValue === null;
      box.addEventListener('change', () => commit(box.checked ? 'True' : 'False'));
      box.id = id;
      return { element: box, focus: box };
    }
    case 'brush':
      return colorEditor(value, id, commit, placeholder, p.markup ?? undefined, services.commitMarkup, services.brushResources, true, p.valueSource === 'local' || p.valueSource === 'expression');
    case 'transform':
      return transformEditor(p, value, id, commit, placeholder, services);
    case 'object': {
      const shown = document.createElement('span');
      shown.className = 'prop-object';
      shown.id = id;
      shown.tabIndex = 0;
      shown.textContent = p.objectType ?? p.displayValue ?? '';
      shown.dataset.empty = String(shown.textContent === '');
      if (shown.textContent === '') shown.textContent = placeholder || '(none)';
      return { element: shown, focus: shown };
    }
    case 'color':
      return colorEditor(value, id, commit, placeholder, undefined, undefined, services.brushResources, false, p.valueSource === 'local' || p.valueSource === 'expression');
    case 'image':
      return imageEditor(value, id, commit, placeholder, services.images);
    case 'thickness':
      return thicknessEditor(p.name, value, id, commit, placeholder, p.valueSource === 'local' || p.valueSource === 'expression');
    case 'corner':
      return fourSideEditor(p.name, value, id, commit, ['TopLeft', 'TopRight', 'BottomRight', 'BottomLeft'], placeholder, state);
    case 'font':
      return fontFamilyEditor(p, value, id, commit, placeholder, services.openFont);
    case 'combo': {
      const text = textBox(value, commit, placeholder);
      const list = document.createElement('datalist');
      list.id = `${id}-values`;
      for (const v of p.standardValues ?? []) list.append(new Option(v, v));
      text.setAttribute('list', list.id);
      text.id = id;
      const wrap = document.createElement('span');
      wrap.className = 'prop-combo';
      wrap.append(text, list);
      return { element: wrap, focus: text };
    }
    case 'select': {
      const select = document.createElement('select');
      if (!p.standardValues!.includes(value)) select.append(new Option('', ''));
      for (const v of p.standardValues!) select.append(new Option(v, v));
      select.value = value;
      select.addEventListener('change', () => commit(select.value === '' ? undefined : select.value));
      select.id = id;
      return { element: select, focus: select };
    }
    case 'number': {
      const integer = !['Double', 'Single', 'Decimal'].includes(p.type.replace(/\?$/, ''));
      const text = textBox(value, commit, placeholder);
      text.classList.add('prop-number');
      text.inputMode = 'decimal';
      text.addEventListener('keydown', e => {
        if (e.key !== 'ArrowUp' && e.key !== 'ArrowDown') return;
        e.preventDefault();
        const next = stepNumber(text.value, (e.key === 'ArrowUp' ? 1 : -1) * (e.shiftKey ? 10 : 1), integer);
        if (next !== text.value) {
          text.value = next;
          text.dataset.shown = next;
          commit(next);
        }
      });
      text.id = id;
      return { element: text, focus: text };
    }
    case 'point': {
      const wrap = document.createElement('span');
      wrap.className = 'prop-point';
      const parts = (value.trim().startsWith('{') ? [] : value.split(/[\s,]+/).filter(x => x !== ''));
      const markup = value.trim().startsWith('{');
      const boxes = ['X', 'Y'].map((axis, i) => {
        const box = document.createElement('input');
        box.type = 'text';
        box.className = 'prop-number prop-point-part';
        box.inputMode = 'decimal';
        box.value = parts[i] ?? '';
        box.placeholder = markup ? value : axis === 'X' ? '0' : '0';
        box.setAttribute('aria-label', `${p.name} ${axis}`);
        return box;
      });
      const send = (): void => {
        const [x, y] = boxes.map(b => b.value.trim());
        if (x === '' && y === '') return;
        const written = `${x || '0'},${y || '0'}`;
        if (written !== value.replace(/\s+/g, '')) commit(written);
      };
      for (const box of boxes) {
        box.addEventListener('keydown', e => {
          if (e.key === 'Enter') send();
          else if (e.key === 'ArrowUp' || e.key === 'ArrowDown') {
            e.preventDefault();
            box.value = stepNumber(box.value === '' ? '0' : box.value, (e.key === 'ArrowUp' ? 0.1 : -0.1) * (e.shiftKey ? 10 : 1), false);
            send();
          }
        });
        box.addEventListener('change', send);
      }

      const [xLabel, yLabel] = ['X', 'Y'].map(axis => {
        const l = document.createElement('span');
        l.className = 'prop-point-axis';
        l.textContent = axis;
        return l;
      });
      boxes[0]!.id = id;
      wrap.append(xLabel!, boxes[0]!, yLabel!, boxes[1]!);
      return { element: wrap, focus: boxes[0]! };
    }
    case 'percent': {
      const shown = percentText(value);
      const text = textBox(shown, typed => commit(typed === undefined ? typed : percentValue(typed)), percentText(placeholder));
      text.classList.add('prop-number');
      text.inputMode = 'decimal';
      text.addEventListener('keydown', e => {
        if (e.key !== 'ArrowUp' && e.key !== 'ArrowDown') return;
        const n = Number(text.value.trim().replace(/%$/, ''));
        if (!Number.isFinite(n) || text.value.trim() === '') return;
        e.preventDefault();
        const next = `${Math.min(100, Math.max(0, Math.round(n + (e.key === 'ArrowUp' ? 1 : -1) * (e.shiftKey ? 10 : 1))))}%`;
        if (next !== text.value) {
          text.value = next;
          text.dataset.shown = next;
          commit(percentValue(next));
        }
      });
      text.id = id;
      return { element: text, focus: text };
    }
    default: {
      const text = textBox(value, commit, placeholder);
      text.id = id;
      return { element: text, focus: text };
    }
  }
}

// The FontFamily row: the family's name (typed, or picked from the machine's fonts), and "Aa", which opens the font
// editor with the element's whole font.
function fontFamilyEditor(p: PropertyInfo, value: string, id: string, commit: Commit, placeholder: string, openFont?: (host: HTMLElement, anchor: HTMLElement) => void): ValueEditor {
  const wrap = document.createElement('span');
  wrap.className = 'prop-combo prop-font';
  const text = textBox(value, commit, placeholder);
  text.id = id;
  const list = document.createElement('datalist');
  list.id = `${id}-values`;
  for (const v of p.standardValues ?? []) list.append(new Option(v, v));
  text.setAttribute('list', list.id);
  if (openFont) {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'prop-font-button';
    button.textContent = 'Aa';
    button.title = 'Edit the font';
    button.setAttribute('aria-label', 'Edit the font');
    button.setAttribute('aria-haspopup', 'dialog');
    if (value) button.style.fontFamily = cssFontFamily(value);
    button.addEventListener('click', () => openFont(wrap, button));
    wrap.append(button);
  }

  wrap.append(text, list);
  return { element: wrap, focus: text };
}

// A swatch that opens a picker (named colours, a colour well, hex and alpha) beside a text box for any brush text.
// For brushes, a gradient (written as a property element) shows in the swatch and the picker edits it.
function colorEditor(value: string, id: string, commit: Commit, placeholder: string, markup?: string, commitMarkup?: CommitMarkup, resources?: () => Promise<ResourceInfo[]>, tileBrushes = false, local = true): ValueEditor {
  const wrap = document.createElement('span');
  wrap.className = 'prop-color';
  const swatch = document.createElement('button');
  swatch.type = 'button';
  swatch.className = 'prop-swatch';
  swatch.title = commitMarkup ? 'Pick a colour or a gradient' : 'Pick a colour';
  swatch.setAttribute('aria-haspopup', 'dialog');
  swatch.setAttribute('aria-label', swatch.title);
  const gradient = parseGradient(markup);
  const imageBrush = parseImageBrush(markup);
  const css = gradient ? cssGradient(gradient) : cssColor(value);
  swatch.style.setProperty('--swatch', css ?? 'transparent');
  swatch.dataset.empty = String(css === undefined);
  if (gradient) swatch.dataset.gradient = gradient.kind;
  const text = textBox(gradient || imageBrush ? '' : value, commit, gradient ? `${gradient.kind === 'linear' ? 'Linear' : 'Radial'} gradient` : imageBrush ? 'Tile brush' : placeholder);
  text.id = id;
  const drawn = text.dataset.shown;
  swatch.addEventListener('click', () => {
    const open = wrap.querySelector('.color-picker');
    if (open) {
      open.remove();
      return;
    }

    const close = (): void => {
      wrap.querySelector('.color-picker')?.remove();
      wrap.dispatchEvent(new Event(EDITOR_CLOSED, { bubbles: true }));
    };
    // A pick made in this row since it was drawn is the value now (the grid redraws the row a moment after the picker
    // closes): the picker opens on it, and it is the property's own.
    const edited = text.dataset.shown !== drawn;
    const now = edited ? text.dataset.shown ?? '' : gradient || imageBrush ? '' : value;
    const picker = colorPicker(now, picked => {
      text.value = picked;
      text.dataset.shown = picked;
      // The row is redrawn when the picker closes; until then its swatch follows the picks.
      const shown = cssColor(picked);
      swatch.style.setProperty('--swatch', shown ?? 'transparent');
      swatch.dataset.empty = String(shown === undefined);
      delete swatch.dataset.gradient;
      commit(picked);
    }, close, resources, gradient || imageBrush ? undefined : local || edited ? undefined : () => {
      // The property had no value of its own: putting it back resets it.
      text.value = value;
      text.dataset.shown = value;
      swatch.style.setProperty('--swatch', css ?? 'transparent');
      swatch.dataset.empty = String(css === undefined);
      commit(undefined);
    });
    if (commitMarkup) {
      addGradientTabs(picker, edited ? undefined : gradient, edited ? now : value, m => commitMarkup(m), close, {
        none: () => {
          text.value = NULL_BRUSH;
          text.dataset.shown = NULL_BRUSH;
          commit(NULL_BRUSH);
        },
        resources,
        // An ImageBrush for a Brush property (W6); a Color takes none.
        ...(tileBrushes ? { tile: { current: imageBrush } } : {}),
        pick: reference => {
          text.value = reference;
          text.dataset.shown = reference;
          commit(reference);
        },
      });
    }
    wrap.append(picker);
    keepInside(picker);
  });
  wrap.append(swatch, text);
  return { element: wrap, focus: text };
}

/**
 * Moves a popup opened in a property row to the left as far as it needs to end inside the panel that scrolls it (or
 * the window), and no wider than that panel, so a popup wider than the value column is not cut off at its right edge;
 * one that ends below the panel is scrolled into view.
 */
export function keepInside(popup: HTMLElement): void {
  let panel = popup.parentElement;
  while (panel && getComputedStyle(panel).overflowX === 'visible') panel = panel.parentElement;
  const bounds = (panel ?? document.documentElement).getBoundingClientRect();
  const right = Math.min(bounds.right, document.documentElement.clientWidth) - 6;
  const style = getComputedStyle(popup);
  const chrome = style.boxSizing === 'border-box' ? 0 : popup.offsetWidth - parseFloat(style.width);
  popup.style.maxWidth = `${Math.max(160, right - bounds.left - 4 - chrome)}px`;
  const box = popup.getBoundingClientRect();
  const shift = Math.min(box.right - right, box.left - (bounds.left + 4));
  if (shift > 0) popup.style.left = `${popup.offsetLeft - shift}px`;
  // A popup opened in the last rows ends below the panel: the panel scrolls it into view rather than cut it off.
  if (box.bottom > Math.min(bounds.bottom, document.documentElement.clientHeight)) popup.scrollIntoView({ block: 'nearest', inline: 'nearest' });
}

/** The Windows default of each system color (SystemColors), by name, for the picker's System tab. */
export const SYSTEM_COLORS: Readonly<Record<string, string>> = {
  ActiveBorder: '#B4B4B4', ActiveCaption: '#99B4D1', ActiveCaptionText: '#000000', AppWorkspace: '#ABABAB', Control: '#F0F0F0',
  ControlDark: '#A0A0A0', ControlDarkDark: '#696969', ControlLight: '#E3E3E3', ControlLightLight: '#FFFFFF', ControlText: '#000000',
  Desktop: '#000000', GradientActiveCaption: '#B9D1EA', GradientInactiveCaption: '#D7E4F2', GrayText: '#6D6D6D', Highlight: '#0078D7',
  HighlightText: '#FFFFFF', HotTrack: '#0066CC', InactiveBorder: '#F4F7FC', InactiveCaption: '#BFCDDB', InactiveCaptionText: '#000000',
  InactiveSelectionHighlight: '#F0F0F0', InactiveSelectionHighlightText: '#000000', Info: '#FFFFE1', InfoText: '#000000', Menu: '#F0F0F0',
  MenuBar: '#F0F0F0', MenuHighlight: '#3399FF', MenuText: '#000000', ScrollBar: '#C8C8C8', Window: '#FFFFFF', WindowFrame: '#646464',
  WindowText: '#000000',
};

const WEB_COLORS: readonly NamedColor[] = Object.entries(NAMED_COLORS).map(([name, color]) => ({ name, color }));

/**
 * The System tab's colors: the system resources the server lists for the property (SystemColors' brush keys for a
 * Brush, its colour keys for a Color), written as the server says ({DynamicResource {x:Static SystemColors.…Key}}).
 */
export async function systemColors(resources: () => Promise<ResourceInfo[]>): Promise<ListedColor[]> {
  return (await resources())
    .filter(r => r.isSystem === true && /^SystemColors\./.test(r.key))
    .map(r => {
      const name = r.key.replace(/^SystemColors\./, '').replace(/(Brush|Color)?Key$/, '');
      return { name, color: SYSTEM_COLORS[name], text: resourceReference(r), title: `${r.key} (${r.typeName})` };
    });
}

// The shared color picker (colorpicker.ts) in the property grid's popup: web colours by their WPF names, others as
// #RRGGBB or #AARRGGBB, system colours as the server writes them.
function colorPicker(value: string, pick: (text: string) => void, close: () => void, resources?: () => Promise<ResourceInfo[]>, revert?: () => void): HTMLElement {
  const popup = document.createElement('div');
  popup.className = 'color-picker cp-host';
  popup.addEventListener('keydown', e => {
    if (e.key === 'Escape') close();
  });
  popup.append(createColorPicker({
    value,
    webColors: WEB_COLORS,
    webText: name => name,
    customText: argbHex,
    system: resources ? {
      label: 'System',
      note: 'Written as a DynamicResource: the colour follows the Windows theme at run time.',
      empty: 'No system colours fit this property.',
      list: () => systemColors(resources),
    } : undefined,
    pick,
    revert,
    close,
    storageKey: 'wpf-nt-designer.colors',
  }));
  return popup;
}

// A text box for any image URI, and a picker of the project's image files (with thumbnails) that writes the path
// relative to the document.
function imageEditor(value: string, id: string, commit: Commit, placeholder: string, images?: () => Promise<ProjectImagesResult>): ValueEditor {
  const wrap = document.createElement('span');
  wrap.className = 'prop-image';
  const text = textBox(value, commit, placeholder);
  text.id = id;
  wrap.append(text);
  if (!images) return { element: wrap, focus: text };
  const browse = document.createElement('button');
  browse.type = 'button';
  browse.className = 'prop-browse';
  browse.textContent = '…';
  browse.title = 'Choose an image of the project';
  browse.setAttribute('aria-label', browse.title);
  browse.setAttribute('aria-haspopup', 'dialog');
  const close = (): void => {
    wrap.querySelector('.image-picker')?.remove();
    wrap.dispatchEvent(new Event(EDITOR_CLOSED, { bubbles: true }));
  };
  browse.addEventListener('click', async () => {
    if (wrap.querySelector('.image-picker')) {
      close();
      return;
    }

    const picker = document.createElement('div');
    // The class makes the grid hold its redraw while the picker is open, like the colour picker.
    picker.className = 'image-picker color-picker';
    picker.setAttribute('role', 'dialog');
    picker.setAttribute('aria-label', 'Images');
    picker.addEventListener('keydown', e => {
      if (e.key === 'Escape') close();
    });
    const filter = document.createElement('input');
    filter.type = 'search';
    filter.className = 'image-filter';
    filter.placeholder = 'Search images';
    const list = document.createElement('div');
    list.className = 'image-list';
    list.setAttribute('role', 'listbox');
    picker.append(filter, list);
    wrap.append(picker);
    keepInside(picker);
    let result: ProjectImagesResult;
    try {
      result = await images();
    } catch {
      list.textContent = 'The images could not be listed.';
      return;
    }

    const fill = (): void => {
      list.replaceChildren();
      const f = filter.value.trim().toLowerCase();
      const shown = result.images.filter(i => !f || i.path.toLowerCase().includes(f));
      for (const image of shown) {
        const option = document.createElement('button');
        option.type = 'button';
        option.className = 'image-option';
        option.setAttribute('role', 'option');
        option.dataset.path = image.path;
        option.setAttribute('aria-selected', String(image.path === value));
        option.title = image.path;
        const thumb = document.createElement('span');
        thumb.className = 'image-thumb';
        if (image.thumbnail) {
          const img = document.createElement('img');
          img.src = image.thumbnail;
          img.alt = '';
          thumb.append(img);
        }

        const name = document.createElement('span');
        name.className = 'image-name';
        name.textContent = image.name;
        const folder = document.createElement('span');
        folder.className = 'image-folder';
        folder.textContent = image.folder;
        option.append(thumb, name, folder);
        option.addEventListener('click', () => {
          text.value = image.path;
          text.dataset.shown = image.path;
          commit(image.path);
          close();
        });
        list.append(option);
      }

      if (shown.length === 0) {
        const none = document.createElement('p');
        none.className = 'image-none';
        none.textContent = result.images.length === 0 ? 'The project has no image files.' : 'No image matches.';
        list.append(none);
      } else if (result.truncated) {
        const more = document.createElement('p');
        more.className = 'image-none';
        more.textContent = 'Only the first 500 images are listed; search to narrow them.';
        list.append(more);
      }

      list.dataset.items = String(shown.length);
    };
    filter.addEventListener('input', fill);
    fill();
    keepInside(picker);
    filter.focus();
  });
  wrap.append(browse);
  return { element: wrap, focus: text };
}

/** An ImageBrush as the brush editor's Tile brush tab edits it (W6). */
export interface ImageBrushSpec {
  imageSource: string;
  stretch?: string;
  tileMode?: string;
  viewport?: string;
}

export const TILE_STRETCHES = ['Fill', 'None', 'Uniform', 'UniformToFill'] as const;
export const TILE_MODES = ['None', 'Tile', 'FlipX', 'FlipY', 'FlipXY'] as const;

/** Reads an `<ImageBrush …/>` written as a property element's object; undefined for anything else. */
export function parseImageBrush(markup: string | undefined | null): ImageBrushSpec | undefined {
  const m = /^\s*<(?:\w+:)?ImageBrush\b([^>]*?)\/?>\s*(?:<\/(?:\w+:)?ImageBrush>\s*)?$/.exec(markup ?? '');
  if (!m) return undefined;
  const attribute = (name: string): string | undefined => new RegExp(`\\b${name}\\s*=\\s*"([^"]*)"`).exec(m[1]!)?.[1];
  const spec: ImageBrushSpec = { imageSource: attribute('ImageSource') ?? '' };
  const stretch = attribute('Stretch');
  const tileMode = attribute('TileMode');
  const viewport = attribute('Viewport');
  if (stretch !== undefined) spec.stretch = stretch;
  if (tileMode !== undefined) spec.tileMode = tileMode;
  if (viewport !== undefined) spec.viewport = viewport;
  return spec;
}

/** Writes an ImageBrush: the image, then the stretch, tile mode and (for a tile) viewport that are set. */
export function formatImageBrush(spec: ImageBrushSpec): string {
  const escape = (v: string): string => v.replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;');
  const parts = [`ImageSource="${escape(spec.imageSource)}"`];
  if (spec.stretch) parts.push(`Stretch="${escape(spec.stretch)}"`);
  if (spec.tileMode) parts.push(`TileMode="${escape(spec.tileMode)}"`);
  if (spec.viewport) parts.push(`Viewport="${escape(spec.viewport)}"`);
  return `<ImageBrush ${parts.join(' ')}/>`;
}

/** Reverses a gradient: each stop's offset becomes 1 - offset, in order of offset (Visual Studio's Reverse). */
export function reverseGradient(spec: GradientSpec): void {
  for (const stop of spec.stops) stop.offset = Math.round((1 - stop.offset) * 1000) / 1000;
  spec.stops.sort((a, b) => a.offset - b.offset);
}

/** The text the brush editor's No brush tab writes. */
export const NULL_BRUSH = '{x:Null}';

/** What the brush editor's No brush and Brush Resources tabs do. */
interface BrushTabs {
  none(): void;
  resources?: () => Promise<ResourceInfo[]>;
  pick(reference: string): void;
  /** The Tile brush tab (an ImageBrush), when the property takes one; its current value, if it is one. */
  tile?: { current: ImageBrushSpec | undefined };
}

/** The tab a brush value opens on: No brush for {x:Null}, Brush Resources for a resource reference. */
export function brushTab(value: string, gradient: GradientSpec | undefined, tile?: ImageBrushSpec): 'none' | 'solid' | 'linear' | 'radial' | 'tile' | 'resources' {
  if (gradient) return gradient.kind;
  if (tile) return 'tile';
  const v = value.trim();
  if (/^\{\s*(\w+:)?Null\s*\}$/.test(v)) return 'none';
  // A system colour opens on Solid, whose System tab lists it.
  if (/^\{\s*DynamicResource\s+\{\s*(\w+:)?Static\s+(\w+:)?SystemColors\./.test(v)) return 'solid';
  if (/^\{\s*(\w+:)?(Static|Dynamic)Resource\s/.test(v)) return 'resources';
  return 'solid';
}

/** The text a brush resource is written as: `{StaticResource key}`, or a system resource's own markup. */
export function resourceReference(resource: ResourceInfo): string {
  return resource.markup ?? `{StaticResource ${resource.key}}`;
}

// No brush | Solid | Linear | Radial | Brush Resources tabs on the picker (Visual Studio's brush editor; Tile and Image
// brushes stay text). The gradient pane edits the stops (colour, opacity, offset), the angle of a linear gradient, and
// shows a preview; No brush writes {x:Null}; Brush Resources lists the brushes in scope and the system brushes.
function addGradientTabs(picker: HTMLElement, current: GradientSpec | undefined, solid: string, apply: (markup: string) => void, close: () => void, brush: BrushTabs): void {
  const solidPane = [...picker.children] as HTMLElement[];
  picker.classList.add('brush-picker');
  const tabs = document.createElement('div');
  tabs.className = 'brush-tabs';
  tabs.setAttribute('role', 'tablist');
  const first = cssColor(solid) ? solid : '#FFFFFFFF';
  const spec: GradientSpec = current
    ? { kind: current.kind, angle: current.angle, stops: current.stops.map(s => ({ ...s })) }
    : { kind: 'linear', angle: 90, stops: [{ color: first, offset: 0 }, { color: '#FF000000', offset: 1 }] };
  const pane = document.createElement('div');
  pane.className = 'gradient-pane';
  const nonePane = document.createElement('p');
  nonePane.className = 'brush-none';
  nonePane.textContent = 'No brush: the property is set to {x:Null}.';
  const resourcePane = document.createElement('div');
  resourcePane.className = 'brush-resources';
  resourcePane.setAttribute('role', 'listbox');
  let resourcesLoaded = false;
  const tilePane = document.createElement('div');
  tilePane.className = 'brush-tile';
  const tile: ImageBrushSpec = brush.tile?.current ? { ...brush.tile.current } : { imageSource: '', stretch: 'Uniform', tileMode: 'Tile', viewport: '0,0,0.25,0.25' };
  if (brush.tile) renderTile(tilePane, tile, apply, close);
  const show = (kind: 'none' | 'solid' | 'linear' | 'radial' | 'tile' | 'resources', chosen: boolean): void => {
    for (const t of tabs.children) t.setAttribute('aria-selected', String((t as HTMLElement).dataset.kind === kind));
    for (const el of solidPane) el.hidden = kind !== 'solid';
    pane.hidden = kind !== 'linear' && kind !== 'radial';
    nonePane.hidden = kind !== 'none';
    resourcePane.hidden = kind !== 'resources';
    tilePane.hidden = kind !== 'tile';
    picker.dataset.kind = kind;
    if (kind === 'linear' || kind === 'radial') {
      spec.kind = kind;
      renderGradient(pane, spec, apply, close);
      // Choosing Linear or Radial writes the gradient at once; a gradient opened again is already written.
      const markup = formatGradient(spec);
      appliedGradient.set(spec, markup);
      if (chosen) apply(markup);
    } else if (kind === 'none' && chosen) {
      brush.none();
      close();
    } else if (kind === 'resources' && !resourcesLoaded) {
      resourcesLoaded = true;
      void fillResources(resourcePane, solid, brush, close);
    }
  };
  const kinds: (readonly ['none' | 'solid' | 'linear' | 'radial' | 'tile' | 'resources', string])[] = [['none', 'No brush'], ['solid', 'Solid'], ['linear', 'Linear'], ['radial', 'Radial']];
  if (brush.tile) kinds.push(['tile', 'Tile brush']);
  if (brush.resources) kinds.push(['resources', 'Brush Resources']);
  for (const [kind, label] of kinds) {
    const b = document.createElement('button');
    b.type = 'button';
    b.className = 'brush-tab';
    b.setAttribute('role', 'tab');
    b.dataset.kind = kind;
    b.textContent = label;
    b.title = label;
    b.addEventListener('click', () => show(kind, true));
    tabs.append(b);
  }

  picker.prepend(tabs);
  picker.append(pane, nonePane, resourcePane, tilePane);
  const initial = brushTab(solid, current, brush.tile?.current);
  show(initial === 'resources' && !brush.resources ? 'solid' : initial, false);
}

async function fillResources(list: HTMLElement, value: string, brush: BrushTabs, close: () => void): Promise<void> {
  list.textContent = 'Loading…';
  let resources: ResourceInfo[];
  try {
    resources = await brush.resources!();
  } catch {
    list.textContent = 'The resources could not be listed.';
    return;
  }

  list.replaceChildren();
  for (const [system, heading] of [[false, 'Local resources'], [true, 'System resources']] as const) {
    const group = resources.filter(r => (r.isSystem === true) === system);
    const title = document.createElement('h4');
    title.textContent = heading;
    list.append(title);
    if (group.length === 0) {
      const none = document.createElement('p');
      none.className = 'brush-resource-none';
      none.textContent = system ? 'No system brushes.' : 'No brushes in scope.';
      list.append(none);
    }

    for (const r of group) {
      const option = document.createElement('button');
      option.type = 'button';
      option.className = 'brush-resource';
      option.setAttribute('role', 'option');
      option.dataset.key = r.key;
      const reference = resourceReference(r);
      option.setAttribute('aria-selected', String(reference === value.trim()));
      option.textContent = r.key;
      option.title = `${r.key} (${r.typeName})`;
      option.addEventListener('click', () => {
        brush.pick(reference);
        close();
      });
      list.append(option);
    }
  }

  list.dataset.items = String(resources.length);
}

// The markup last written for a gradient being edited: a change is written once.
const appliedGradient = new WeakMap<GradientSpec, string>();

function renderGradient(pane: HTMLElement, spec: GradientSpec, write: (markup: string) => void, close: () => void): void {
  const apply = (markup: string): void => {
    if (appliedGradient.get(spec) === markup) return;
    appliedGradient.set(spec, markup);
    write(markup);
  };
  pane.replaceChildren();
  const preview = document.createElement('div');
  preview.className = 'gradient-preview';
  const refresh = (): void => {
    preview.style.background = cssGradient(spec);
    preview.dataset.markup = formatGradient(spec);
  };
  pane.append(preview);

  if (spec.kind === 'linear') {
    const label = document.createElement('label');
    label.className = 'gradient-angle-label';
    label.textContent = 'Angle ';
    const angle = document.createElement('input');
    angle.type = 'number';
    angle.className = 'gradient-angle';
    angle.min = '0';
    angle.max = '359';
    angle.step = '15';
    angle.value = String(spec.angle);
    angle.addEventListener('input', () => {
      const v = Number(angle.value);
      if (Number.isFinite(v)) spec.angle = ((Math.round(v) % 360) + 360) % 360;
      refresh();
    });
    angle.addEventListener('change', () => apply(formatGradient(spec)));
    label.append(angle, '°');
    pane.append(label);
  }

  const list = document.createElement('div');
  list.className = 'gradient-stops';
  spec.stops.forEach((stop, i) => {
    const row = document.createElement('div');
    row.className = 'gradient-stop';
    row.dataset.index = String(i);
    const { rgb, alpha } = stopHex(stop.color);
    const well = document.createElement('input');
    well.type = 'color';
    well.className = 'stop-color';
    well.value = rgb;
    well.setAttribute('aria-label', `Stop ${i + 1} colour`);
    const opacity = document.createElement('input');
    opacity.type = 'range';
    opacity.className = 'stop-alpha';
    opacity.min = '0';
    opacity.max = '255';
    opacity.value = String(alpha);
    opacity.setAttribute('aria-label', `Stop ${i + 1} opacity`);
    const offset = document.createElement('input');
    offset.type = 'number';
    offset.className = 'stop-offset';
    offset.min = '0';
    offset.max = '1';
    offset.step = '0.05';
    offset.value = String(stop.offset);
    offset.setAttribute('aria-label', `Stop ${i + 1} offset`);
    const update = (): void => {
      stop.color = hexColor(well.value, Number(opacity.value)).toUpperCase();
      const o = Number(offset.value);
      if (Number.isFinite(o)) stop.offset = Math.min(1, Math.max(0, o));
      refresh();
    };
    for (const input of [well, opacity, offset]) {
      input.addEventListener('input', update);
      // Applied when the gesture ends: one undo step per change.
      input.addEventListener('change', () => {
        update();
        apply(formatGradient(spec));
      });
    }
    const remove = document.createElement('button');
    remove.type = 'button';
    remove.className = 'stop-remove';
    remove.textContent = '×';
    remove.setAttribute('aria-label', `Remove stop ${i + 1}`);
    remove.disabled = spec.stops.length <= 2;
    remove.addEventListener('click', () => {
      spec.stops.splice(i, 1);
      renderGradient(pane, spec, write, close);
      apply(formatGradient(spec));
    });
    row.append(well, opacity, offset, remove);
    list.append(row);
  });
  pane.append(list);

  const buttons = document.createElement('div');
  buttons.className = 'gradient-buttons';
  const add = document.createElement('button');
  add.type = 'button';
  add.className = 'gradient-add';
  add.textContent = 'Add stop';
  add.addEventListener('click', () => {
    const sorted = [...spec.stops].sort((a, b) => a.offset - b.offset);
    // Halfway along the widest gap, with the colour of its start.
    let at = 0;
    for (let i = 1; i < sorted.length; i++) if (sorted[i]!.offset - sorted[i - 1]!.offset > sorted[at + 1]!.offset - sorted[at]!.offset) at = i - 1;
    const a = sorted[at]!;
    const b = sorted[at + 1] ?? a;
    spec.stops.push({ color: a.color, offset: Math.round(((a.offset + b.offset) / 2) * 1000) / 1000 });
    renderGradient(pane, spec, write, close);
    apply(formatGradient(spec));
  });
  const ok = document.createElement('button');
  ok.type = 'button';
  ok.className = 'gradient-apply';
  // Every finished change is applied already: Done writes one still being made, and closes the editor.
  ok.textContent = 'Done';
  ok.addEventListener('click', () => {
    apply(formatGradient(spec));
    close();
  });
  const reverse = document.createElement('button');
  reverse.type = 'button';
  reverse.className = 'gradient-reverse';
  reverse.textContent = 'Reverse';
  reverse.title = 'Reverse the gradient stops';
  reverse.addEventListener('click', () => {
    reverseGradient(spec);
    renderGradient(pane, spec, write, close);
    apply(formatGradient(spec));
  });
  buttons.append(add, reverse, ok);
  pane.append(buttons);
  refresh();
}

// The Tile brush tab (W6): an ImageBrush's image (a project file or a URI), stretch, tile mode and tile size; Apply
// writes it as the property's object.
function renderTile(pane: HTMLElement, spec: ImageBrushSpec, write: (markup: string) => void, close: () => void): void {
  pane.replaceChildren();
  const field = (label: string, control: HTMLElement): HTMLLabelElement => {
    const l = document.createElement('label');
    l.className = 'brush-tile-field';
    l.append(label, control);
    return l;
  };
  const image = document.createElement('input');
  image.type = 'text';
  image.className = 'brush-tile-image';
  image.placeholder = 'Images/pattern.png';
  image.value = spec.imageSource;
  const select = (className: string, values: readonly string[], value: string | undefined): HTMLSelectElement => {
    const s = document.createElement('select');
    s.className = className;
    for (const v of values) s.append(new Option(v, v, false, v === value));
    if (value && !values.includes(value)) s.append(new Option(value, value, true, true));
    return s;
  };
  const stretch = select('brush-tile-stretch', TILE_STRETCHES, spec.stretch ?? 'Fill');
  const mode = select('brush-tile-mode', TILE_MODES, spec.tileMode ?? 'None');
  const viewport = document.createElement('input');
  viewport.type = 'text';
  viewport.className = 'brush-tile-viewport';
  viewport.placeholder = '0,0,1,1';
  viewport.value = spec.viewport ?? '';
  const read = (): void => {
    spec.imageSource = image.value.trim();
    if (stretch.value === 'Fill') delete spec.stretch;
    else spec.stretch = stretch.value;
    if (mode.value === 'None') delete spec.tileMode;
    else spec.tileMode = mode.value;
    if (viewport.value.trim() === '' || mode.value === 'None') delete spec.viewport;
    else spec.viewport = viewport.value.trim();
  };
  const buttons = document.createElement('div');
  buttons.className = 'gradient-buttons';
  const ok = document.createElement('button');
  ok.type = 'button';
  ok.className = 'brush-tile-apply';
  ok.textContent = 'Apply';
  ok.addEventListener('click', () => {
    read();
    if (spec.imageSource === '') {
      image.focus();
      return;
    }

    write(formatImageBrush(spec));
    close();
  });
  image.addEventListener('keydown', e => {
    if (e.key === 'Enter') ok.click();
  });
  buttons.append(ok);
  pane.append(field('Image ', image), field('Stretch ', stretch), field('Tile mode ', mode), field('Tile (x,y,w,h) ', viewport), buttons);
}

/** What a Thickness property is, in its drop-down's footer and box picture: the area the sides measure and the box inside. */
const THICKNESS_KINDS: Readonly<Record<string, { kind: string; hint: string; inner: string }>> = {
  Margin: { kind: 'margin', hint: 'Space outside the element', inner: 'element' },
  Padding: { kind: 'padding', hint: 'Space inside, around the content', inner: 'content' },
  BorderThickness: { kind: 'border', hint: 'The width of each side of the border', inner: 'content' },
};

/** The values the drop-down offers for all four sides at once. */
const THICKNESS_PRESETS = ['0', '2', '4', '8', '12', '16'] as const;

/**
 * A Thickness (Margin, Padding, BorderThickness...): a text box for any value, and a drop-down with a picture of the box
 * and a box for each side, a choice of how the sides move together (all four, left/right and top/bottom in pairs, or
 * each alone), one-click values for all sides and Reset. Each change is written at once, as one undo step, in the
 * shortest form; Escape or the ▾ again closes it.
 */
function thicknessEditor(name: string, value: string, id: string, commit: Commit, placeholder: string, set: boolean): ValueEditor {
  const wrap = document.createElement('span');
  wrap.className = 'prop-four';
  const text = textBox(value, commit, placeholder);
  text.id = id;
  const drop = document.createElement('button');
  drop.type = 'button';
  drop.className = 'prop-drop';
  drop.textContent = '▾';
  drop.title = `Edit the sides of ${name}`;
  drop.setAttribute('aria-label', drop.title);
  drop.setAttribute('aria-haspopup', 'dialog');
  drop.setAttribute('aria-expanded', 'false');
  const close = (): void => {
    if (!wrap.querySelector('.thickness-editor')) return;
    wrap.querySelector('.thickness-editor')?.remove();
    drop.setAttribute('aria-expanded', 'false');
    drop.focus();
    wrap.dispatchEvent(new Event(EDITOR_CLOSED, { bubbles: true }));
  };
  drop.addEventListener('click', () => {
    if (wrap.querySelector('.thickness-editor')) {
      close();
      return;
    }

    const popup = thicknessPopup(name, text.dataset.shown ?? value, set, joined => {
      if (joined === undefined) {
        commit(undefined);
        close();
        return;
      }

      if (joined !== text.dataset.shown) {
        text.value = joined;
        text.dataset.shown = joined;
        commit(joined);
      }
    }, close);
    wrap.append(popup);
    drop.setAttribute('aria-expanded', 'true');
    keepInside(popup);
    popup.querySelector<HTMLInputElement>('.thickness-side')?.focus();
  });
  wrap.append(text, drop);
  return { element: wrap, focus: text };
}

/** The Thickness drop-down; write gets the new value in its shortest form, or undefined for Reset. */
function thicknessPopup(name: string, value: string, set: boolean, write: (joined: string | undefined) => void, close: () => void): HTMLElement {
  const about = THICKNESS_KINDS[name] ?? { kind: 'other', hint: name, inner: 'content' };
  // A value that is not four numbers (a resource, a binding) shows blank sides: a side written replaces it.
  const read = value.trim() === '' ? undefined : fourParts(value);
  let parts: [string, string, string, string] = read ?? ['', '', '', ''];
  let link: SideLink = read ? sideLink(parts) : 'all';

  const popup = document.createElement('div');
  popup.className = 'color-picker thickness-editor';
  popup.dataset.kind = about.kind;
  popup.setAttribute('role', 'dialog');
  popup.setAttribute('aria-label', name);
  popup.addEventListener('keydown', e => {
    if (e.key === 'Escape') {
      e.stopPropagation();
      close();
    }
  });

  // How the sides move together: whole labels, never broken over two lines (a narrow panel puts a label on a row of
  // its own instead).
  const links = document.createElement('div');
  links.className = 'thickness-links';
  links.setAttribute('role', 'radiogroup');
  links.setAttribute('aria-label', 'Sides that move together');
  // A narrow drop-down shows the short label (L/R · T/B), so the three still fit on one row.
  const linkButtons = ([['all', 'All', 'All', 'A side sets all four'], ['pairs', 'Left/right · top/bottom', 'L/R · T/B', 'A side sets its opposite side too'], ['each', 'Each side', 'Each side', 'A side sets itself only']] as const).map(([id, label, short, title]) => {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'thickness-link';
    button.dataset.link = id;
    const long = document.createElement('span');
    long.className = 'thickness-long';
    long.textContent = label;
    const brief = document.createElement('span');
    brief.className = 'thickness-short';
    brief.textContent = short;
    button.append(long, brief);
    button.setAttribute('aria-label', label);
    button.title = title;
    button.setAttribute('role', 'radio');
    button.addEventListener('click', () => {
      link = id;
      show();
    });
    return button;
  });
  links.append(...linkButtons);

  // The box: the area the sides measure, the element (or content) inside it, a box for each side where it is.
  const box = document.createElement('div');
  box.className = 'thickness-box';
  const area = document.createElement('div');
  area.className = 'thickness-area';
  const inner = document.createElement('div');
  inner.className = 'thickness-inner';
  inner.textContent = about.inner;
  const ring = document.createElement('span');
  ring.className = 'thickness-ring';
  ring.setAttribute('aria-hidden', 'true');
  const across = document.createElement('span');
  across.className = 'thickness-across';
  across.setAttribute('aria-hidden', 'true');
  const down = document.createElement('span');
  down.className = 'thickness-down';
  down.setAttribute('aria-hidden', 'true');
  box.append(area, ring, across, down, inner);
  const sides = (['Left', 'Top', 'Right', 'Bottom'] as const).map((side, i) => {
    const input = document.createElement('input');
    input.type = 'text';
    input.inputMode = 'decimal';
    input.spellcheck = false;
    input.className = 'thickness-side';
    input.dataset.side = side;
    input.title = side;
    input.setAttribute('aria-label', side);
    const apply = (): void => {
      const n = sideNumber(input.value);
      if (n === undefined) {
        input.value = parts[i]!;
        return;
      }

      parts = linkSides(parts, i, n, link);
      show();
      write(joinParts(parts));
    };
    input.addEventListener('keydown', e => {
      if (e.key === 'Enter') {
        e.preventDefault();
        apply();
        input.select();
      } else if (e.key === 'ArrowUp' || e.key === 'ArrowDown') {
        e.preventDefault();
        input.value = stepNumber(input.value.trim() === '' ? '0' : input.value, (e.key === 'ArrowUp' ? 1 : -1) * (e.shiftKey ? 10 : 1), false);
        apply();
      }
    });
    input.addEventListener('change', apply);
    return input;
  });
  // In tab order: top, left, right, bottom.
  box.append(sides[1]!, sides[0]!, sides[2]!, sides[3]!);

  const quick = document.createElement('div');
  quick.className = 'thickness-quick';
  const caption = document.createElement('span');
  caption.className = 'thickness-caption';
  caption.textContent = 'All sides';
  const presets = document.createElement('div');
  presets.className = 'thickness-presets';
  const presetButtons = THICKNESS_PRESETS.map(n => {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'thickness-preset';
    button.textContent = n;
    button.title = `${n} on all four sides`;
    button.addEventListener('click', () => {
      parts = [n, n, n, n];
      show();
      write(joinParts(parts));
    });
    return button;
  });
  presets.append(...presetButtons);
  const reset = document.createElement('button');
  reset.type = 'button';
  reset.className = 'thickness-reset';
  reset.textContent = 'Reset';
  reset.title = set ? `Reset ${name}: remove it from the XAML` : `${name} is not set`;
  reset.disabled = !set;
  reset.addEventListener('click', () => write(undefined));
  quick.append(caption, presets, reset);

  const body = document.createElement('div');
  body.className = 'thickness-body';
  body.append(box, quick);

  const foot = document.createElement('div');
  foot.className = 'thickness-foot';
  const hint = document.createElement('span');
  hint.textContent = read || value.trim() === '' ? about.hint : `${value}: a side written replaces it`;
  const keys = document.createElement('span');
  keys.textContent = '↑↓ step · Shift ×10';
  foot.append(hint, keys);

  const show = (): void => {
    for (const button of linkButtons) {
      const on = button.dataset.link === link;
      button.setAttribute('aria-checked', String(on));
      button.tabIndex = on ? 0 : -1;
    }

    box.dataset.link = link;
    sides.forEach((input, i) => {
      input.value = parts[i]!;
    });
    const all = parts.every(p => p !== '' && Number(p) === Number(parts[0]));
    for (const button of presetButtons) button.setAttribute('aria-pressed', String(all && Number(button.textContent) === Number(parts[0])));
  };
  // The arrow keys move between the link choices, as in a radio group.
  links.addEventListener('keydown', e => {
    if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
    e.preventDefault();
    const at = linkButtons.findIndex(b => b.dataset.link === link);
    const next = linkButtons[(at + (e.key === 'ArrowRight' ? 1 : linkButtons.length - 1)) % linkButtons.length]!;
    link = next.dataset.link as SideLink;
    show();
    next.focus();
  });
  show();
  popup.append(links, body, foot);
  return popup;
}

// Four number boxes for a CornerRadius, folded into a text box with the shortest form.
function fourSideEditor(name: string, value: string, id: string, commit: Commit, sides: readonly string[], placeholder: string, state: EditorState): ValueEditor {
  const wrap = document.createElement('span');
  wrap.className = 'prop-four';
  const text = textBox(value, commit, placeholder);
  text.id = id;
  const expand = document.createElement('button');
  expand.type = 'button';
  expand.className = 'prop-expand';
  expand.title = sides.join(', ');
  expand.setAttribute('aria-label', `Edit ${sides.join(', ')}`);
  const parts = document.createElement('span');
  parts.className = 'prop-parts';
  const show = (open: boolean): void => {
    parts.hidden = !open;
    expand.textContent = open ? '▾' : '▸';
    expand.setAttribute('aria-expanded', String(open));
    if (open) state.expanded.add(name);
    else state.expanded.delete(name);
  };
  show(state.expanded.has(name));
  const values = fourParts(value) ?? ['0', '0', '0', '0'];
  const boxes = sides.map((side, i) => {
    const box = document.createElement('input');
    box.type = 'text';
    box.className = 'prop-part';
    box.dataset.side = side;
    box.value = values[i]!;
    box.dataset.shown = box.value;
    box.title = side;
    box.setAttribute('aria-label', side);
    const send = (): void => {
      const joined = joinParts(boxes.map(b => b.value));
      for (const b of boxes) b.dataset.shown = b.value;
      if (joined !== text.value) {
        text.value = joined;
        text.dataset.shown = joined;
        commit(joined);
      }
    };
    box.addEventListener('keydown', e => {
      if (e.key === 'Enter') send();
      if (e.key === 'ArrowUp' || e.key === 'ArrowDown') {
        e.preventDefault();
        box.value = stepNumber(box.value, (e.key === 'ArrowUp' ? 1 : -1) * (e.shiftKey ? 10 : 1), false);
        send();
      }
    });
    return box;
  });
  parts.append(...boxes);
  // The four boxes are one value: it is written on Enter or when the focus leaves them, not box by box.
  parts.addEventListener('focusout', e => {
    if (!parts.contains(e.relatedTarget as Node | null)) boxes[0]?.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
  });
  expand.addEventListener('click', () => show(parts.hidden));
  wrap.append(expand, text, parts);
  return { element: wrap, focus: text };
}

/** The transforms of a Transform value written as a property element, by kind, with their attributes; undefined when there is none. */
export function parseTransform(markup: string | undefined | null): Record<string, Record<string, string>> | undefined {
  if (!markup) return undefined;
  const doc = new DOMParser().parseFromString(markup, 'application/xml');
  const root = doc.documentElement;
  if (!root || root.getElementsByTagName('parsererror').length > 0 || root.nodeName === 'parsererror') return undefined;
  const result: Record<string, Record<string, string>> = {};
  const add = (e: Element): void => {
    const attributes: Record<string, string> = {};
    for (const a of Array.from(e.attributes)) attributes[a.name] = a.value;
    result[e.localName] ??= attributes;
  };
  if (root.localName === 'TransformGroup') {
    const holder = Array.from(root.children).find(c => c.localName === 'TransformGroup.Children') ?? root;
    for (const child of Array.from(holder.children)) if (!child.localName.includes('.')) add(child);
  } else {
    add(root);
  }

  return result;
}

/** The Transform editor's tabs and their fields (a transform's property, its label and default). */
export const TRANSFORM_TABS: readonly { id: string; label: string; fields: readonly { name: string; label: string; initial: string }[] }[] = [
  { id: 'translate', label: 'Translate', fields: [{ name: 'TranslateTransform.X', label: 'X', initial: '0' }, { name: 'TranslateTransform.Y', label: 'Y', initial: '0' }] },
  { id: 'rotate', label: 'Rotate', fields: [{ name: 'RotateTransform.Angle', label: 'Angle', initial: '0' }] },
  { id: 'scale', label: 'Scale', fields: [{ name: 'ScaleTransform.ScaleX', label: 'X', initial: '1' }, { name: 'ScaleTransform.ScaleY', label: 'Y', initial: '1' }] },
  { id: 'skew', label: 'Skew', fields: [{ name: 'SkewTransform.AngleX', label: 'X', initial: '0' }, { name: 'SkewTransform.AngleY', label: 'Y', initial: '0' }] },
  { id: 'center', label: 'Center point', fields: [] },
  { id: 'flip', label: 'Flip', fields: [] },
];

// Visual Studio's Transform editor: a text box for any transform text, and a panel with Translate, Rotate, Scale, Skew,
// Center point and Flip. Each change is one request; the server writes the TransformGroup (or edits the transforms in
// place). The centre point of a RenderTransform is RenderTransformOrigin.
function transformEditor(p: PropertyInfo, value: string, id: string, commit: Commit, placeholder: string, services: EditorServices): ValueEditor {
  const wrap = document.createElement('span');
  wrap.className = 'prop-transform';
  const parsed = parseTransform(p.markup);
  const text = textBox(parsed ? '' : value, commit, parsed ? Object.keys(parsed).length > 1 || p.markup?.startsWith('<TransformGroup') ? 'TransformGroup' : Object.keys(parsed)[0] ?? placeholder : placeholder);
  text.id = id;
  wrap.append(text);
  if (!services.setTransform) return { element: wrap, focus: text };
  const edit = document.createElement('button');
  edit.type = 'button';
  edit.className = 'prop-transform-edit';
  edit.textContent = '…';
  edit.title = `Edit ${p.name}`;
  edit.setAttribute('aria-label', edit.title);
  edit.setAttribute('aria-haspopup', 'dialog');
  const close = (): void => {
    wrap.querySelector('.transform-editor')?.remove();
    wrap.dispatchEvent(new Event(EDITOR_CLOSED, { bubbles: true }));
  };
  edit.addEventListener('click', () => {
    if (wrap.querySelector('.transform-editor')) {
      close();
      return;
    }

    const values = new Map<string, string>();
    for (const [kind, attributes] of Object.entries(parsed ?? {})) for (const [name, v] of Object.entries(attributes)) values.set(`${kind}.${name}`, v);
    // The class makes the grid hold its redraw while the editor is open, like the colour picker.
    const panel = document.createElement('div');
    panel.className = 'transform-editor color-picker';
    panel.setAttribute('role', 'dialog');
    panel.setAttribute('aria-label', `${p.name} transform`);
    panel.addEventListener('keydown', e => {
      if (e.key === 'Escape') close();
    });
    const tabs = document.createElement('div');
    tabs.className = 'brush-tabs';
    tabs.setAttribute('role', 'tablist');
    const body = document.createElement('div');
    body.className = 'transform-body';
    const field = (label: string, current: string, change: (v: string) => void, name: string): HTMLLabelElement => {
      const l = document.createElement('label');
      l.className = 'transform-field';
      l.textContent = `${label} `;
      const box = document.createElement('input');
      box.type = 'text';
      box.inputMode = 'decimal';
      box.dataset.name = name;
      box.value = current;
      box.setAttribute('aria-label', `${name}`);
      box.addEventListener('change', () => {
        if (box.value.trim() !== '' && Number.isFinite(Number(box.value))) change(box.value.trim());
      });
      box.addEventListener('keydown', e => {
        if (e.key === 'Enter') box.dispatchEvent(new Event('change'));
      });
      l.append(box);
      return l;
    };
    const show = (tab: string): void => {
      for (const t of tabs.children) t.setAttribute('aria-selected', String((t as HTMLElement).dataset.tab === tab));
      panel.dataset.tab = tab;
      body.replaceChildren();
      const spec = TRANSFORM_TABS.find(t => t.id === tab)!;
      for (const f of spec.fields) {
        body.append(field(f.label, values.get(f.name) ?? f.initial, v => {
          values.set(f.name, v);
          services.setTransform!([{ name: f.name, text: v }]);
        }, f.name));
      }

      if (tab === 'center') {
        const [x, y] = (services.transformOrigin ?? '0,0').split(/[\s,]+/);
        let origin = [x ?? '0', y ?? '0'];
        const write = (): void => services.setOther?.('RenderTransformOrigin', `${origin[0]},${origin[1]}`);
        body.append(
          field('X', origin[0]!, v => { origin = [v, origin[1]!]; write(); }, 'RenderTransformOrigin.X'),
          field('Y', origin[1]!, v => { origin = [origin[0]!, v]; write(); }, 'RenderTransformOrigin.Y'),
        );
      } else if (tab === 'flip') {
        for (const [axis, label, name] of [['x', 'Flip X axis', 'ScaleTransform.ScaleX'], ['y', 'Flip Y axis', 'ScaleTransform.ScaleY']] as const) {
          const b = document.createElement('button');
          b.type = 'button';
          b.className = 'transform-flip';
          b.dataset.axis = axis;
          b.textContent = label;
          b.addEventListener('click', () => {
            const current = Number(values.get(name) ?? '1');
            const next = String(-(Number.isFinite(current) ? current : 1));
            values.set(name, next);
            services.setTransform!([{ name, text: next }]);
          });
          body.append(b);
        }
      }
    };
    for (const tab of TRANSFORM_TABS) {
      // A LayoutTransform has no centre point of its own (layout ignores RenderTransformOrigin).
      if (tab.id === 'center' && (p.name !== 'RenderTransform' || !services.setOther)) continue;
      const b = document.createElement('button');
      b.type = 'button';
      b.className = 'brush-tab transform-tab';
      b.setAttribute('role', 'tab');
      b.dataset.tab = tab.id;
      b.textContent = tab.label;
      b.addEventListener('click', () => show(tab.id));
      tabs.append(b);
    }

    const done = document.createElement('button');
    done.type = 'button';
    done.className = 'transform-close';
    done.textContent = 'Close';
    done.addEventListener('click', close);
    panel.append(tabs, body, done);
    wrap.append(panel);
    show('translate');
  });
  wrap.append(edit);
  return { element: wrap, focus: text };
}
