// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { cssColor, NAMED_COLORS } from './editors';

/** A gradient stop: a colour as XAML writes it (`#AARRGGBB` or a named colour) and an offset from 0 to 1. */
export interface GradientStop {
  color: string;
  offset: number;
}

/**
 * A gradient brush as the brush editor edits it (Phase 9e): linear with an angle (0° runs left to right, 90° top to
 * bottom; written as StartPoint and EndPoint in the unit square), or radial from the centre.
 */
export interface GradientSpec {
  kind: 'linear' | 'radial';
  angle: number;
  stops: GradientStop[];
}

/** Reads `<LinearGradientBrush>` or `<RadialGradientBrush>` markup, or undefined for anything else. */
export function parseGradient(markup: string | undefined | null): GradientSpec | undefined {
  const m = /^\s*<(?:\w+:)?(Linear|Radial)GradientBrush\b([^>]*)>/.exec(markup ?? '');
  if (!m) return undefined;
  const attr = (text: string, name: string): string | undefined => new RegExp(`\\b${name}\\s*=\\s*"([^"]*)"`).exec(text)?.[1];
  const point = (text: string | undefined, fallback: [number, number]): [number, number] => {
    const parts = (text ?? '').split(/[\s,]+/).filter(Boolean).map(Number);
    return parts.length === 2 && parts.every(Number.isFinite) ? [parts[0]!, parts[1]!] : fallback;
  };
  const stops: GradientStop[] = [];
  for (const s of (markup ?? '').matchAll(/<(?:\w+:)?GradientStop\b([^>]*?)\/?>/g)) {
    const color = attr(s[1]!, 'Color');
    if (color !== undefined) stops.push({ color, offset: Number(attr(s[1]!, 'Offset') ?? '0') || 0 });
  }

  if (m[1] === 'Radial') return { kind: 'radial', angle: 0, stops };
  const [x1, y1] = point(attr(m[2]!, 'StartPoint'), [0, 0]);
  const [x2, y2] = point(attr(m[2]!, 'EndPoint'), [1, 1]);
  const angle = Math.round((Math.atan2(y2 - y1, x2 - x1) * 180) / Math.PI);
  return { kind: 'linear', angle: (angle + 360) % 360, stops };
}

/** Writes a gradient as XAML, nested lines indented four spaces per level; default points are left out. */
export function formatGradient(spec: GradientSpec): string {
  const lines: string[] = [];
  if (spec.kind === 'radial') {
    lines.push('<RadialGradientBrush>');
  } else {
    const r = (spec.angle * Math.PI) / 180;
    const dx = Math.cos(r) / 2;
    const dy = Math.sin(r) / 2;
    const p = (x: number, y: number): string => `${num(x)},${num(y)}`;
    const start = p(0.5 - dx, 0.5 - dy);
    const end = p(0.5 + dx, 0.5 + dy);
    lines.push(spec.angle === 45 ? '<LinearGradientBrush>' : `<LinearGradientBrush StartPoint="${start}" EndPoint="${end}">`);
  }

  for (const s of [...spec.stops].sort((a, b) => a.offset - b.offset)) lines.push(`    <GradientStop Color="${s.color}" Offset="${num(s.offset)}"/>`);
  lines.push(spec.kind === 'radial' ? '</RadialGradientBrush>' : '</LinearGradientBrush>');
  return lines.join('\n');
}

/** The CSS for a gradient (swatches and the editor's preview). */
export function cssGradient(spec: GradientSpec): string {
  const stops = [...spec.stops].sort((a, b) => a.offset - b.offset)
    .map(s => `${cssColor(s.color) ?? 'transparent'} ${num(s.offset * 100)}%`).join(', ');
  if (spec.stops.length === 0) return 'transparent';
  if (spec.stops.length === 1) return cssColor(spec.stops[0]!.color) ?? 'transparent';
  return spec.kind === 'radial' ? `radial-gradient(closest-side, ${stops})` : `linear-gradient(${(spec.angle + 90) % 360}deg, ${stops})`;
}

/** A colour as `#AARRGGBB` for a colour well (`#rrggbb`) and an alpha. */
export function stopHex(color: string): { rgb: string; alpha: number } {
  const hex = /^#([0-9a-f]{6}|[0-9a-f]{8})$/i.exec(NAMED_COLORS[color] ?? color)?.[1] ?? 'FF000000';
  return { rgb: `#${hex.slice(-6).toLowerCase()}`, alpha: hex.length === 8 ? parseInt(hex.slice(0, 2), 16) : 255 };
}

function num(n: number): string {
  return String(Math.round(n * 1000) / 1000);
}
