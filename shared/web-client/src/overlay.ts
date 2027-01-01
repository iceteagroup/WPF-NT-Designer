// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { Glyph, Rect, SnapLine, UserSnapLine } from '../../protocol-ts/src/protocol';
import type { View } from './view';

/** Grab handles are drawn at a fixed screen size, whatever the zoom. */
export const HANDLE_PIXELS = 7;

/** Pointer slack around a handle, in screen pixels. */
export const HANDLE_HIT_PIXELS = 5;

/** Alignment pin radius and its distance outside the element, in screen pixels. */
export const PIN_RADIUS = 4;
export const PIN_OFFSET = 9;

/** The smart-tag button's size and its gap from the selection, in screen pixels. */
export const SMART_TAG_PIXELS = 14;
export const SMART_TAG_GAP = 4;

/** The panel move handle's distance right of the element's left edge, in screen pixels (clear of the corner handle). */
export const MOVE_GLYPH_OFFSET = 8;

/** The dashed mid-gray of a borderless container's design border: readable on light and dark surfaces. */
export const DESIGN_BORDER = '#808080';

/** What the overlay shows during a drag. */
export interface DragVisual {
  /** Where the dragged components were when the drag began (design units). */
  from: Rect[];
  /** Where they are now. */
  to: Rect[];
  lines: SnapLine[];
  /** For each line, where it starts and ends along its length; a line without one crosses the view. */
  spans?: ([number, number] | undefined)[];
  /** The drop target under the pointer, highlighted. */
  target?: Rect;
  /** Where in the target the drop lands (a flow panel's gap, a DockPanel's edge), drawn as a thick line. */
  indicator?: { x1: number; y1: number; x2: number; y2: number };
  /** The target Grid's inner column and row edges, drawn as dashed lines across it. */
  gridLines?: { bounds: Rect; columns: number[]; rows: number[] };
  /** Whether the preview is a crop of the frame (move/resize) or an outline only (create). */
  crop: boolean;
  /**
   * What a crop is taken from: a copy of the frame as a move began (the server no longer draws the moved elements in
   * their places during it); the frame itself without one.
   */
  image?: CanvasImageSource;
  /** Whether the drop copies: the elements' pictures are drawn in their places too, as they stay there. */
  copy?: boolean;
}

/** The snapping grid drawn on the artboard ("Show snapping grid", Phase 16b): lines every `size` design units in `area`. */
export interface GridVisual {
  size: number;
  area: Rect;
}

/** Grid lines closer than this on screen are thinned out (every second, third… line is drawn). */
export const GRID_MIN_PIXELS = 4;

/** Overlay colours, read from the theme's CSS custom properties (styles.css). */
interface Colors {
  accent: string;
  handleFill: string;
  dropFill: string;
  scopeDim: string;
  grid: string;
  snap: Record<string, string>;
}

function readColors(): Colors {
  const style = getComputedStyle(document.documentElement);
  const v = (name: string, fallback: string): string => style.getPropertyValue(name).trim() || fallback;
  const accent = v('--glyph', '#0b74de');
  return {
    accent,
    handleFill: v('--glyph-handle-fill', '#ffffff'),
    dropFill: v('--glyph-drop-fill', 'rgba(11, 116, 222, 0.08)'),
    scopeDim: v('--scope-dim', 'rgba(0, 0, 0, 0.35)'),
    grid: v('--snap-grid', 'rgba(128, 128, 128, 0.4)'),
    snap: { edge: accent, margin: v('--snap-margin', '#d02090'), padding: v('--snap-margin', '#d02090'), baseline: v('--snap-baseline', '#2e8b57'), user: v('--snap-user', '#8a3ffc') },
  };
}

/**
 * The overlay canvas above the frame canvas. It draws glyphs, snaplines and the drag preview locally, so drags run at
 * the display's frame rate while the server renders only on commit. Coordinates are design units, drawn through the
 * view's zoom and scroll; handles, pins and the smart tag keep their size in screen pixels.
 */
export class Overlay {
  private readonly context: CanvasRenderingContext2D;
  private glyphs: Glyph[] = [];
  private drag: DragVisual | undefined;
  private scheduled = false;
  private colors: Colors = readColors();
  /** Number of overlay paints, exposed for the frame-rate measurement. */
  paints = 0;

  constructor(private readonly canvas: HTMLCanvasElement, private readonly frame: HTMLCanvasElement, private readonly view: View) {
    const context = canvas.getContext('2d');
    if (context === null) throw new Error('Canvas 2D is not available.');
    this.context = context;
    // The canvas fills the surface, and the browser stretches its bitmap to a new CSS size until the next paint: when
    // the surface resizes (the split view opens or closes, the window or a panel changes), paint again at once, or the
    // glyphs show scaled towards the top-left corner, off their elements, until something else repaints. Painting
    // in the observer's callback (after layout, before the browser paints) avoids even one stretched frame.
    new ResizeObserver(() => this.paint()).observe(canvas);
  }

  private get zoom(): number {
    return this.view.zoom;
  }

  get currentGlyphs(): readonly Glyph[] {
    return this.glyphs;
  }

  /** Re-reads the colours after a theme change and repaints. */
  readColors(): void {
    this.colors = readColors();
    this.invalidate();
  }

  setGlyphs(glyphs: Glyph[]): void {
    this.glyphs = glyphs;
    this.invalidate();
  }

  /** A copy of the frame canvas as it is now, for a move's pictures (see DragVisual.image). */
  frameCopy(): HTMLCanvasElement | undefined {
    if (this.frame.width === 0 || this.frame.height === 0) return undefined;
    const copy = document.createElement('canvas');
    copy.width = this.frame.width;
    copy.height = this.frame.height;
    const context = copy.getContext('2d');
    if (context === null) return undefined;
    context.drawImage(this.frame, 0, 0);
    return copy;
  }

  setDrag(drag: DragVisual | undefined): void {
    this.drag = drag;
    this.invalidate();
  }

  /** The control whose template is edited (Phase 15g): the surface outside it is dimmed, as in Visual Studio. */
  setScope(rect: Rect | undefined): void {
    this.scope = rect;
    this.invalidate();
  }

  private scope: Rect | undefined;

  /** Shows the user's snap lines, also during a drag. */
  setUserLines(lines: readonly UserSnapLine[]): void {
    this.userLines = lines;
    this.invalidate();
  }

  private userLines: readonly UserSnapLine[] = [];

  // Dashed lines across the whole view.
  private paintUserLines(c: CanvasRenderingContext2D, px: number, visibleWidth: number, visibleHeight: number): void {
    if (this.userLines.length === 0) return;
    const { scrollX, scrollY } = this.view;
    c.strokeStyle = this.colors.snap.user!;
    c.lineWidth = px;
    c.setLineDash([4 * px, 3 * px]);
    c.beginPath();
    for (const line of this.userLines) {
      if (line.orientation === 'vertical') {
        c.moveTo(line.position + px / 2, scrollY);
        c.lineTo(line.position + px / 2, scrollY + visibleHeight);
      } else {
        c.moveTo(scrollX, line.position + px / 2);
        c.lineTo(scrollX + visibleWidth, line.position + px / 2);
      }
    }

    c.stroke();
    c.setLineDash([]);
  }

  /** Shows the snapping grid (behind the glyphs, at the zoom), or hides it. */
  setGrid(grid: GridVisual | undefined): void {
    this.grid = grid;
    this.invalidate();
  }

  private grid: GridVisual | undefined;

  /** The grid lines drawn by the last paint, in design units (for tests): the spacing and how many in each direction. */
  gridLines = { spacing: 0, vertical: 0, horizontal: 0 };

  /** The margin values written beside the pinned sides by the last paint (for tests). */
  marginLabels: string[] = [];

  /** The marquee (rubber band) rectangle being dragged, design units, or undefined. */
  setMarquee(rect: Rect | undefined): void {
    this.marquee = rect;
    this.invalidate();
  }

  private marquee: Rect | undefined;

  /** The outline a rotate or skew drag would give the element, design units, or undefined. */
  setOutline(points: { x: number; y: number }[] | undefined): void {
    this.outline = points;
    this.invalidate();
  }

  private outline: { x: number; y: number }[] | undefined;

  /** The handle under a design-unit point, if any (handles are zero-size points; the hit area is screen sized). */
  handleAt(x: number, y: number): Glyph | undefined {
    const slack = (HANDLE_PIXELS / 2 + HANDLE_HIT_PIXELS) / this.zoom;
    return this.glyphs.find(g => g.kind === 'grabHandle' && Math.abs(g.rect.x - x) <= slack && Math.abs(g.rect.y - y) <= slack);
  }

  /** The smart-tag button under a design-unit point, if any (drawn just right of the selection's top-right corner). */
  smartTagAt(x: number, y: number): Glyph | undefined {
    const size = SMART_TAG_PIXELS / this.zoom;
    const gap = SMART_TAG_GAP / this.zoom;
    return this.glyphs.find(g => g.kind === 'smartTag' && x >= g.rect.x + gap && x <= g.rect.x + gap + size && y >= g.rect.y && y <= g.rect.y + size);
  }

  /** Where a selected panel's move handle is drawn (Phase 16l): a square above its top-left corner, right of the corner handle. */
  static containerMoveBox(g: Glyph, zoom: number): Rect {
    const size = SMART_TAG_PIXELS / zoom;
    return { x: g.rect.x + MOVE_GLYPH_OFFSET / zoom, y: g.rect.y - size - 2 / zoom, width: size, height: size };
  }

  /** The move handle of a selected panel under a design-unit point, if any (Phase 16l). */
  containerMoveAt(x: number, y: number): Glyph | undefined {
    return this.glyphs.find(g => {
      if (g.kind !== 'containerMove') return false;
      const b = Overlay.containerMoveBox(g, this.zoom);
      return x >= b.x && x <= b.x + b.width && y >= b.y && y <= b.y + b.height;
    });
  }

  /** The centre of an alignment pin: just outside the element, on its side's line. */
  /**
   * The margin a pinned side keeps, as Visual Studio writes it beside the line: the line's length in design
   * units, rounded to at most two decimals; none for an unpinned side or a side with no gap.
   */
  static marginLabel(g: Glyph): string | undefined {
    if (g.kind !== 'alignmentPin' || !g.active) return undefined;
    const length = Math.max(Math.abs(g.rect.width), Math.abs(g.rect.height));
    return length >= 0.5 ? String(Math.round(length * 100) / 100) : undefined;
  }

  static pinCenter(g: Glyph, zoom: number): { x: number; y: number } {
    const off = PIN_OFFSET / zoom;
    switch (g.handle) {
      case 'left': return { x: g.rect.x + g.rect.width - off, y: g.rect.y };
      case 'right': return { x: g.rect.x + off, y: g.rect.y };
      case 'top': return { x: g.rect.x, y: g.rect.y + g.rect.height - off };
      default: return { x: g.rect.x, y: g.rect.y + off };
    }
  }

  /** The alignment pin under a design-unit point, if any. */
  pinAt(x: number, y: number): Glyph | undefined {
    const hit = (PIN_RADIUS + 3) / this.zoom;
    return this.glyphs.find(g => {
      if (g.kind !== 'alignmentPin') return false;
      const c = Overlay.pinCenter(g, this.zoom);
      return Math.abs(c.x - x) <= hit && Math.abs(c.y - y) <= hit;
    });
  }

  /** Repaints on the next animation frame (at most once per display frame). */
  invalidate(): void {
    if (this.scheduled) return;
    this.scheduled = true;
    requestAnimationFrame(() => {
      this.scheduled = false;
      this.paint();
    });
  }

  // The snapping grid: thin lines on the multiples of the grid size (where moves land), inside the artboard and the
  // visible part of it, thinned out when they would be closer than GRID_MIN_PIXELS on screen.
  private paintGrid(c: CanvasRenderingContext2D, px: number, visibleWidth: number, visibleHeight: number): void {
    const grid = this.grid;
    if (!grid || !(grid.size > 0) || grid.area.width <= 0 || grid.area.height <= 0) {
      this.gridLines = { spacing: 0, vertical: 0, horizontal: 0 };
      return;
    }

    const step = grid.size * Math.max(1, Math.ceil(GRID_MIN_PIXELS / (grid.size * this.zoom)));
    const left = Math.max(grid.area.x, this.view.scrollX);
    const top = Math.max(grid.area.y, this.view.scrollY);
    const right = Math.min(grid.area.x + grid.area.width, this.view.scrollX + visibleWidth);
    const bottom = Math.min(grid.area.y + grid.area.height, this.view.scrollY + visibleHeight);
    let vertical = 0;
    let horizontal = 0;
    c.strokeStyle = this.colors.grid;
    c.lineWidth = px;
    c.beginPath();
    for (let x = Math.ceil(left / step) * step; x <= right; x += step) {
      c.moveTo(x + px / 2, top);
      c.lineTo(x + px / 2, bottom);
      vertical++;
    }

    for (let y = Math.ceil(top / step) * step; y <= bottom; y += step) {
      c.moveTo(left, y + px / 2);
      c.lineTo(right, y + px / 2);
      horizontal++;
    }

    c.stroke();
    this.gridLines = { spacing: step, vertical, horizontal };
  }

  private paint(): void {
    this.marginLabels = [];
    const dpr = window.devicePixelRatio;
    const width = Math.max(1, Math.round(this.canvas.clientWidth * dpr));
    const height = Math.max(1, Math.round(this.canvas.clientHeight * dpr));
    if (this.canvas.width !== width || this.canvas.height !== height) {
      this.canvas.width = width;
      this.canvas.height = height;
    }

    const c = this.context;
    const ACCENT = this.colors.accent;
    const SNAP = this.colors.snap;
    c.setTransform(1, 0, 0, 1, 0, 0);
    c.clearRect(0, 0, width, height);
    const s = dpr * this.zoom;
    c.setTransform(s, 0, 0, s, -this.view.scrollX * s, -this.view.scrollY * s);
    const px = 1 / s; // one device pixel in design units

    this.paintGrid(c, px, width / s, height / s);
    this.paintUserLines(c, px, width / s, height / s);

    if (this.scope) {
      const r = this.scope;
      c.fillStyle = this.colors.scopeDim;
      c.beginPath();
      c.rect(this.view.scrollX, this.view.scrollY, width / s, height / s);
      c.rect(r.x, r.y, r.width, r.height);
      c.fill('evenodd');
      c.strokeStyle = this.colors.accent;
      c.lineWidth = px;
      c.setLineDash([3 * px, 2 * px]);
      c.strokeRect(r.x - px / 2, r.y - px / 2, r.width + px, r.height + px);
      c.setLineDash([]);
    }

    // The dotted design borders of the containers that draw none of their own (Panels, Borders without one), under
    // everything; during a drag, not those of the dragged elements or inside them (they are not where they were).
    const drag = this.drag;
    const inside = (r: Rect, o: Rect): boolean => r.x >= o.x && r.y >= o.y && r.x + r.width <= o.x + o.width && r.y + r.height <= o.y + o.height;
    c.strokeStyle = DESIGN_BORDER;
    c.lineWidth = px;
    c.setLineDash([2 * px, 2 * px]);
    for (const g of this.glyphs) {
      if (g.kind === 'designBorder' && !(drag?.crop && drag.from.some(f => inside(g.rect, f)))) {
        c.strokeRect(g.rect.x + px / 2, g.rect.y + px / 2, Math.max(0, g.rect.width - px), Math.max(0, g.rect.height - px));
      }
    }

    c.setLineDash([]);
    if (drag) {
      if (drag.target) {
        c.fillStyle = this.colors.dropFill;
        c.fillRect(drag.target.x, drag.target.y, drag.target.width, drag.target.height);
        c.strokeStyle = ACCENT;
        c.lineWidth = 2 * px;
        c.setLineDash([4 * px, 3 * px]);
        c.strokeRect(drag.target.x, drag.target.y, drag.target.width, drag.target.height);
        c.setLineDash([]);
      }

      if (drag.gridLines) {
        const g = drag.gridLines;
        c.strokeStyle = ACCENT;
        c.lineWidth = px;
        c.setLineDash([4 * px, 3 * px]);
        c.beginPath();
        for (const x of g.columns) {
          c.moveTo(x, g.bounds.y);
          c.lineTo(x, g.bounds.y + g.bounds.height);
        }

        for (const y of g.rows) {
          c.moveTo(g.bounds.x, y);
          c.lineTo(g.bounds.x + g.bounds.width, y);
        }

        c.stroke();
        c.setLineDash([]);
      }

      if (drag.indicator) {
        const i = drag.indicator;
        c.strokeStyle = ACCENT;
        c.lineWidth = 3 * px;
        c.lineCap = 'round';
        c.beginPath();
        c.moveTo(i.x1, i.y1);
        c.lineTo(i.x2, i.y2);
        c.stroke();
        c.lineCap = 'butt';
      }

      const source = drag.image ?? this.frame;
      if (drag.copy && drag.image) {
        // The copied elements stay: their pictures are drawn in their places, as they are.
        for (const from of drag.from) {
          if (from.width <= 0 || from.height <= 0) continue;
          c.drawImage(source, (from.x - this.view.scrollX) * s, (from.y - this.view.scrollY) * s, from.width * s, from.height * s, from.x, from.y, from.width, from.height);
        }
      }

      for (let i = 0; i < drag.to.length; i++) {
        const to = drag.to[i]!;
        const from = drag.from[i];
        if (drag.crop && from && from.width > 0 && from.height > 0 && this.frame.width > 0) {
          // The preview is the component's pixels in the frame (preview.frameSeq 0: the client crops), as the drag began.
          c.globalAlpha = 0.75;
          const fx = (from.x - this.view.scrollX) * s;
          const fy = (from.y - this.view.scrollY) * s;
          c.drawImage(source, fx, fy, from.width * s, from.height * s, to.x, to.y, to.width, to.height);
          c.globalAlpha = 1;
        }

        c.strokeStyle = ACCENT;
        c.lineWidth = px;
        c.setLineDash(drag.crop ? [] : [3 * px, 2 * px]);
        c.strokeRect(to.x + px / 2, to.y + px / 2, Math.max(0, to.width - px), Math.max(0, to.height - px));
        c.setLineDash([]);
      }

      for (let i = 0; i < drag.lines.length; i++) {
        const line = drag.lines[i]!;
        const span = drag.spans?.[i];
        c.strokeStyle = SNAP[line.filter ?? 'edge'] ?? ACCENT;
        c.lineWidth = px;
        c.beginPath();
        const top = this.view.scrollY;
        const left = this.view.scrollX;
        if (line.orientation === 'vertical') {
          c.moveTo(line.offset + px / 2, span ? span[0] : top);
          c.lineTo(line.offset + px / 2, span ? span[1] : top + height / s);
        } else {
          c.moveTo(span ? span[0] : left, line.offset + px / 2);
          c.lineTo(span ? span[1] : left + width / s, line.offset + px / 2);
        }

        c.stroke();
      }

      this.paints++;
      return;
    }

    for (const g of this.glyphs) {
      if (g.kind === 'selectionBorder') {
        c.strokeStyle = ACCENT;
        c.lineWidth = (g.isPrimary ? 2 : 1) * px;
        c.setLineDash(g.isPrimary ? [] : [3 * px, 2 * px]);
        c.strokeRect(g.rect.x, g.rect.y, g.rect.width, g.rect.height);
        c.setLineDash([]);
      }
    }

    const half = HANDLE_PIXELS / 2 / this.zoom;
    for (const g of this.glyphs) {
      if (g.kind === 'grabHandle') {
        c.fillStyle = this.colors.handleFill;
        c.strokeStyle = ACCENT;
        c.lineWidth = px;
        c.fillRect(g.rect.x - half, g.rect.y - half, half * 2, half * 2);
        c.strokeRect(g.rect.x - half, g.rect.y - half, half * 2, half * 2);
      }
    }

    for (const g of this.glyphs) {
      if (g.kind === 'alignmentPin') {
        // The margin line to the cell edge, solid when pinned; the pin as a circle just outside the element.
        c.strokeStyle = ACCENT;
        c.globalAlpha = g.active ? 1 : 0.45;
        c.lineWidth = px;
        c.setLineDash(g.active ? [] : [3 * px, 3 * px]);
        c.beginPath();
        c.moveTo(g.rect.x, g.rect.y);
        c.lineTo(g.rect.x + g.rect.width, g.rect.y + g.rect.height);
        c.stroke();
        c.setLineDash([]);
        const center = Overlay.pinCenter(g, this.zoom);
        c.beginPath();
        c.arc(center.x, center.y, PIN_RADIUS / this.zoom, 0, Math.PI * 2);
        c.fillStyle = g.active ? ACCENT : this.colors.handleFill;
        c.fill();
        c.stroke();
        c.globalAlpha = 1;
        const label = Overlay.marginLabel(g);
        if (label) {
          // The margin value beside the middle of the line, constant on screen.
          const size = 10 / this.zoom;
          c.font = `${size}px system-ui, sans-serif`;
          const w = c.measureText(label).width;
          const horizontal = g.rect.height === 0;
          const mx = g.rect.x + g.rect.width / 2;
          const my = g.rect.y + g.rect.height / 2;
          const x = horizontal ? mx - w / 2 : mx + 3 / this.zoom;
          const y = horizontal ? my - 3 / this.zoom : my + size / 2;
          c.fillStyle = this.colors.handleFill;
          c.fillRect(x - 1 / this.zoom, y - size, w + 2 / this.zoom, size + 2 / this.zoom);
          c.fillStyle = ACCENT;
          c.fillText(label, x, y);
          this.marginLabels.push(label);
        }
      }

      if (g.kind === 'lock') {
        // A padlock just above the locked element's top-left corner (Phase 16m), constant on screen.
        const size = SMART_TAG_PIXELS / this.zoom;
        const x = g.rect.x;
        const y = g.rect.y - size - 2 / this.zoom;
        c.fillStyle = this.colors.handleFill;
        c.strokeStyle = ACCENT;
        c.lineWidth = px;
        c.fillRect(x, y, size, size);
        c.strokeRect(x, y, size, size);
        c.fillStyle = ACCENT;
        c.fillRect(x + size * 0.25, y + size * 0.48, size * 0.5, size * 0.36);
        c.beginPath();
        c.arc(x + size * 0.5, y + size * 0.48, size * 0.17, Math.PI, 0);
        c.stroke();
      }

      if (g.kind === 'inherited') {
        // An arrow coming down into a tray, just below the bottom-left corner of an inherited element (visual
        // inheritance), constant on screen; the outline's mark.
        const size = SMART_TAG_PIXELS / this.zoom;
        const x = g.rect.x;
        const y = g.rect.y + 2 / this.zoom;
        c.fillStyle = this.colors.handleFill;
        c.strokeStyle = ACCENT;
        c.lineWidth = px;
        c.fillRect(x, y, size, size);
        c.strokeRect(x, y, size, size);
        c.beginPath();
        c.moveTo(x + size * 0.5, y + size * 0.18);
        c.lineTo(x + size * 0.5, y + size * 0.62);
        c.moveTo(x + size * 0.32, y + size * 0.44);
        c.lineTo(x + size * 0.5, y + size * 0.62);
        c.lineTo(x + size * 0.68, y + size * 0.44);
        c.moveTo(x + size * 0.22, y + size * 0.82);
        c.lineTo(x + size * 0.78, y + size * 0.82);
        c.stroke();
      }

      if (g.kind === 'containerMove') {
        // A selected panel's move handle (Phase 16l): a four-way arrow in a square above its top-left corner.
        const b = Overlay.containerMoveBox(g, this.zoom);
        c.fillStyle = this.colors.handleFill;
        c.strokeStyle = ACCENT;
        c.lineWidth = px;
        c.fillRect(b.x, b.y, b.width, b.height);
        c.strokeRect(b.x, b.y, b.width, b.height);
        const cx = b.x + b.width / 2;
        const cy = b.y + b.height / 2;
        const arm = b.width * 0.32;
        const head = b.width * 0.12;
        c.beginPath();
        c.moveTo(cx - arm, cy);
        c.lineTo(cx + arm, cy);
        c.moveTo(cx, cy - arm);
        c.lineTo(cx, cy + arm);
        for (const [dx, dy] of [[1, 0], [-1, 0], [0, 1], [0, -1]] as const) {
          const tx = cx + dx * arm;
          const ty = cy + dy * arm;
          c.moveTo(tx - dx * head - dy * head, ty - dy * head - dx * head);
          c.lineTo(tx, ty);
          c.lineTo(tx - dx * head + dy * head, ty - dy * head + dx * head);
        }

        c.stroke();
      }

      if (g.kind === 'smartTag') {
        const size = SMART_TAG_PIXELS / this.zoom;
        const x = g.rect.x + SMART_TAG_GAP / this.zoom;
        c.fillStyle = this.colors.handleFill;
        c.strokeStyle = ACCENT;
        c.lineWidth = px;
        c.fillRect(x, g.rect.y, size, size);
        c.strokeRect(x, g.rect.y, size, size);
        // A small right-pointing triangle.
        c.fillStyle = ACCENT;
        c.beginPath();
        c.moveTo(x + size * 0.38, g.rect.y + size * 0.28);
        c.lineTo(x + size * 0.68, g.rect.y + size * 0.5);
        c.lineTo(x + size * 0.38, g.rect.y + size * 0.72);
        c.closePath();
        c.fill();
      }
    }

    if (this.marquee) {
      const m = this.marquee;
      c.fillStyle = this.colors.dropFill;
      c.fillRect(m.x, m.y, m.width, m.height);
      c.strokeStyle = ACCENT;
      c.lineWidth = px;
      c.setLineDash([3 * px, 2 * px]);
      c.strokeRect(m.x + px / 2, m.y + px / 2, Math.max(0, m.width - px), Math.max(0, m.height - px));
      c.setLineDash([]);
    }

    if (this.outline && this.outline.length > 1) {
      c.strokeStyle = ACCENT;
      c.lineWidth = px;
      c.setLineDash([3 * px, 2 * px]);
      c.beginPath();
      c.moveTo(this.outline[0]!.x, this.outline[0]!.y);
      for (const p of this.outline.slice(1)) c.lineTo(p.x, p.y);
      c.closePath();
      c.stroke();
      c.setLineDash([]);
    }

    this.paints++;
  }
}
