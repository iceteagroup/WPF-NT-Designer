// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { Rect, UserSnapLine } from '../../protocol-ts/src/protocol';
import { rulerStep, type View } from './view';

/** Ruler thickness in CSS pixels (styles.css uses the same value). */
export const RULER_PIXELS = 20;

interface RulerColors {
  background: string;
  tick: string;
  text: string;
  highlight: string;
  border: string;
  line: string;
}

function readColors(): RulerColors {
  const style = getComputedStyle(document.documentElement);
  const v = (name: string, fallback: string): string => style.getPropertyValue(name).trim() || fallback;
  return {
    background: v('--ruler-background', '#f3f3f3'),
    tick: v('--ruler-tick', '#8a8a8a'),
    text: v('--ruler-text', '#5f6368'),
    highlight: v('--ruler-highlight', '#cfe3fa'),
    border: v('--chrome-border', '#e0e0e0'),
    line: v('--snap-user', '#8a3ffc'),
  };
}

/**
 * The left and top rulers, in design units (pixels at 100%), following the view's zoom and scroll. The selection's
 * extent is highlighted: on the top ruler from its left to its right edge, on the left ruler from top to bottom,
 * covering exactly the pixels the selection covers. The user's snap lines have a marker on the ruler they were placed from.
 */
export class Rulers {
  private extent: Rect | undefined;
  private lines: readonly UserSnapLine[] = [];
  private colors = readColors();
  private scheduled = false;

  constructor(readonly top: HTMLCanvasElement, readonly left: HTMLCanvasElement, private readonly view: View) {
    view.onChange(() => this.invalidate());
    new ResizeObserver(() => this.invalidate()).observe(top);
    new ResizeObserver(() => this.invalidate()).observe(left);
    this.setExtent(undefined);
  }

  /** Highlights a selection extent (design units), or nothing. */
  setExtent(extent: Rect | undefined): void {
    this.extent = extent;
    this.top.dataset.highlight = extent ? `${extent.x} ${extent.x + extent.width}` : '';
    this.left.dataset.highlight = extent ? `${extent.y} ${extent.y + extent.height}` : '';
    this.invalidate();
  }

  /** Marks the user's snap lines: the vertical ones on the top ruler, the horizontal ones on the left ruler. */
  setLines(lines: readonly UserSnapLine[]): void {
    this.lines = lines;
    this.invalidate();
  }

  themeChanged(): void {
    this.colors = readColors();
    this.invalidate();
  }

  private invalidate(): void {
    if (this.scheduled) return;
    this.scheduled = true;
    requestAnimationFrame(() => {
      this.scheduled = false;
      this.paint(this.top, true);
      this.paint(this.left, false);
    });
  }

  private paint(canvas: HTMLCanvasElement, horizontal: boolean): void {
    const dpr = window.devicePixelRatio;
    const width = Math.max(1, Math.round(canvas.clientWidth * dpr));
    const height = Math.max(1, Math.round(canvas.clientHeight * dpr));
    if (canvas.width !== width || canvas.height !== height) {
      canvas.width = width;
      canvas.height = height;
    }

    const c = canvas.getContext('2d');
    if (!c) return;
    const colors = this.colors;
    c.setTransform(dpr, 0, 0, dpr, 0, 0);
    const length = (horizontal ? canvas.clientWidth : canvas.clientHeight);
    const thickness = RULER_PIXELS;
    c.fillStyle = colors.background;
    c.fillRect(0, 0, canvas.clientWidth, canvas.clientHeight);

    const zoom = this.view.zoom;
    const scroll = horizontal ? this.view.scrollX : this.view.scrollY;
    if (this.extent) {
      const start = ((horizontal ? this.extent.x : this.extent.y) - scroll) * zoom;
      const size = (horizontal ? this.extent.width : this.extent.height) * zoom;
      c.fillStyle = colors.highlight;
      if (horizontal) c.fillRect(start, 0, size, thickness);
      else c.fillRect(0, start, thickness, size);
    }

    // Minor ticks every step (at least 6 screen pixels apart), longer every 5, labelled every 10 steps.
    c.fillStyle = colors.tick;
    const step = rulerStep(zoom);
    const first = Math.floor(scroll / step);
    const last = Math.ceil((scroll + length / zoom) / step);
    for (let i = first; i <= last; i++) {
      const at = Math.round((i * step - scroll) * zoom);
      const tick = i % 10 === 0 ? thickness : i % 5 === 0 ? 8 : 4;
      if (horizontal) c.fillRect(at, thickness - tick, 1, tick);
      else c.fillRect(thickness - tick, at, tick, 1);
    }

    c.fillStyle = colors.text;
    c.font = '10px system-ui, -apple-system, "Segoe UI", sans-serif';
    c.textBaseline = 'top';
    for (let i = Math.ceil(first / 10) * 10; i <= last; i += 10) {
      const value = i * step;
      if (value === 0) continue;
      const at = (value - scroll) * zoom;
      if (horizontal) {
        c.fillText(String(value), at + 3, 2);
      } else {
        c.save();
        c.translate(2, at + 3);
        c.rotate(Math.PI / 2);
        c.fillText(String(value), 0, -10);
        c.restore();
      }
    }

    // The user's snap lines: a triangle pointing at the surface.
    c.fillStyle = colors.line;
    for (const line of this.lines) {
      if ((line.orientation === 'vertical') !== horizontal) continue;
      const at = Math.round((line.position - scroll) * zoom) + 0.5;
      c.beginPath();
      if (horizontal) {
        c.moveTo(at - 5, thickness - 8);
        c.lineTo(at + 5, thickness - 8);
        c.lineTo(at, thickness);
      } else {
        c.moveTo(thickness - 8, at - 5);
        c.lineTo(thickness - 8, at + 5);
        c.lineTo(thickness, at);
      }

      c.fill();
    }

    // The edge towards the surface.
    c.fillStyle = colors.border;
    if (horizontal) c.fillRect(0, thickness - 1, canvas.clientWidth, 1);
    else c.fillRect(thickness - 1, 0, 1, canvas.clientHeight);
  }
}
