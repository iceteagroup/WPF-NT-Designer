// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { PropertyInfo, PropertyValue } from '../../protocol-ts/src/protocol';
import { EDITOR_CLOSED, keepInside } from './editors';
import { cssFontFamily, FONT_WEIGHTS, fontEditor, fontSizeText, fontSummary, type FontValue } from './fonteditor';

/**
 * The font editor in the WPF property grid: it opens from the Font row under the Text category's block and from the
 * FontFamily row's "Aa", reads the element's FontFamily, FontSize, FontWeight, FontStyle and TextDecorations, and writes
 * what a change touches in one `property/setMany` (one undo step). A weight of Normal, a style of Normal and no
 * decorations are written as no attribute.
 */

/** WPF's default font size (device-independent pixels), when the row shows none. */
const DEFAULT_SIZE = 12;
const SIZES = [11, 12, 14, 16, 18, 24, 32, 48];

function find(properties: readonly PropertyInfo[], name: string): PropertyInfo | undefined {
  return properties.find(p => p.name === name);
}

/** Whether the element has a font (a FontFamily property). */
export function hasFont(properties: readonly PropertyInfo[]): boolean {
  return find(properties, 'FontFamily') !== undefined;
}

/** The element's font as the editor shows it. */
export function readFont(properties: readonly PropertyInfo[]): FontValue {
  const text = (name: string): string => find(properties, name)?.displayValue?.trim() ?? '';
  const size = Number(text('FontSize'));
  const weightText = text('FontWeight');
  const weight = FONT_WEIGHTS.find(w => w[0].toLowerCase() === weightText.toLowerCase())?.[1] ?? (Number(weightText) || 400);
  const decorations = text('TextDecorations').toLowerCase();
  return {
    family: text('FontFamily'),
    size: Number.isFinite(size) && size > 0 ? size : DEFAULT_SIZE,
    weight,
    italic: /italic|oblique/i.test(text('FontStyle')),
    underline: decorations.includes('underline'),
    strike: decorations.includes('strikethrough'),
  };
}

/** What a change writes: only the properties it touches. */
export function fontValues(value: FontValue, before: FontValue): PropertyValue[] {
  const values: PropertyValue[] = [];
  if (value.family !== before.family) values.push({ name: 'FontFamily', text: value.family || undefined });
  if (value.size !== before.size) values.push({ name: 'FontSize', text: fontSizeText(value.size) });
  if (value.weight !== before.weight) values.push({ name: 'FontWeight', text: value.weight === 400 ? undefined : FONT_WEIGHTS.find(w => w[1] === value.weight)?.[0] ?? String(value.weight) });
  if (value.italic !== before.italic) values.push({ name: 'FontStyle', text: value.italic ? 'Italic' : undefined });
  if (value.underline !== before.underline || value.strike !== before.strike) {
    const decorations = [value.underline ? 'Underline' : '', value.strike ? 'Strikethrough' : ''].filter(Boolean).join(', ');
    values.push({ name: 'TextDecorations', text: decorations || undefined });
  }

  return values;
}

/**
 * Opens the font editor in the host (positioned), under the anchor; a second click on the
 * anchor closes it. Each change is written with write.
 */
export function openFontEditor(host: HTMLElement, anchor: HTMLElement, properties: readonly PropertyInfo[], write: (values: PropertyValue[]) => void): void {
  const close = (): void => {
    host.querySelector('.font-editor')?.remove();
    anchor.setAttribute('aria-expanded', 'false');
    host.dispatchEvent(new Event(EDITOR_CLOSED, { bubbles: true }));
  };
  if (host.querySelector('.font-editor')) {
    close();
    return;
  }

  // A property back at the value it opened with is written as it was: one that was not set goes back to unset.
  const original = readFont(properties);
  const set = new Set(properties.filter(p => p.valueSource === 'local').map(p => p.name));
  const sample = find(properties, 'Text')?.displayValue ?? find(properties, 'Content')?.displayValue ?? undefined;
  const popup = fontEditor({
    value: original,
    families: find(properties, 'FontFamily')?.standardValues ?? [],
    unit: 'px',
    sizes: SIZES,
    pxPerUnit: 1,
    weights: true,
    decorations: find(properties, 'TextDecorations') !== undefined,
    sample: sample && !sample.startsWith('{') ? sample : undefined,
    apply: (value, before) => {
      const values = fontValues(value, before).map(v => (fontValues(value, original).some(o => o.name === v.name) || set.has(v.name) ? v : { name: v.name, text: undefined }));
      if (values.length > 0) write(values);
    },
    close: () => {
      close();
      anchor.focus();
    },
  });
  host.append(popup);
  popup.style.top = `${anchor.offsetTop + anchor.offsetHeight + 2}px`;
  popup.style.left = `${Math.max(0, anchor.offsetLeft)}px`;
  anchor.setAttribute('aria-expanded', 'true');
  keepInside(popup);
}

/** The Font row under the Text category's block: the element's font, drawn in it, and the button that opens the editor. */
export function fontRow(properties: readonly PropertyInfo[], write: (values: PropertyValue[]) => void): HTMLElement {
  const row = document.createElement('div');
  row.className = 'prop-row prop-font-row';
  row.dataset.name = '(Font)';
  const label = document.createElement('label');
  label.textContent = 'Font';
  label.htmlFor = 'prop-font-summary';
  const value = readFont(properties);
  const wrap = document.createElement('span');
  wrap.className = 'prop-font';
  const button = document.createElement('button');
  button.type = 'button';
  button.id = 'prop-font-summary';
  button.className = 'prop-font-summary';
  button.setAttribute('aria-haspopup', 'dialog');
  button.setAttribute('aria-expanded', 'false');
  button.title = 'Edit the font';
  const aa = document.createElement('span');
  aa.className = 'prop-font-aa';
  aa.textContent = 'Aa';
  if (value.family) aa.style.fontFamily = cssFontFamily(value.family);
  const text = document.createElement('span');
  text.className = 'prop-font-text';
  text.textContent = fontSummary(value, 'px', true);
  const chevron = document.createElement('span');
  chevron.className = 'prop-font-chevron';
  chevron.textContent = '▾';
  chevron.setAttribute('aria-hidden', 'true');
  button.append(aa, text, chevron);
  button.addEventListener('click', () => openFontEditor(wrap, button, properties, write));
  wrap.append(button);
  row.append(document.createElement('span'), label, wrap);
  return row;
}
