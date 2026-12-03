// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { GridTrackAction, GridTrackSizeKind, OutlineNode } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';
import { ContextMenu, type MenuEntry } from './contextmenu';
import type { View } from './view';

/** How a track size as written is sized: `Auto`, a star (`*`, `2*`) or pixels. */
export function sizeKindOf(size: string): GridTrackSizeKind {
  const s = size.trim();
  if (s.toLowerCase() === 'auto') return 'auto';
  return s.endsWith('*') ? 'star' : 'pixel';
}

/** The track commands of the rail menu besides the sizes (Phase 16m): `grid/track` actions, and Select. */
export type TrackCommand = 'insertBefore' | 'insertAfter' | 'moveBefore' | 'moveAfter' | 'delete' | 'select';

/**
 * The rail menu of a track (Visual Studio's rail menu): the size as written, then Pixel, Star and Auto (Phase 15a);
 * Insert Before and After, Move Before and After, Delete and Select (Phase 16m). <paramref name="index"/> and
 * <paramref name="count"/> (the track and the number of tracks) disable what cannot apply: moving the first track
 * before, the last after, and deleting the only one.
 */
export function trackMenu(size: string, rows: boolean, index = 0, count = 1): MenuEntry[] {
  const kind = sizeKindOf(size);
  const what = rows ? 'Row' : 'Column';
  const separator: MenuEntry = { command: '', label: '', separator: true };
  return [
    { command: '', label: `${rows ? 'Height' : 'Width'}: ${size}`, disabled: true },
    separator,
    { command: 'pixel', label: 'Pixel', checked: kind === 'pixel' },
    { command: 'star', label: 'Star', checked: kind === 'star' },
    { command: 'auto', label: 'Auto', checked: kind === 'auto' },
    separator,
    { command: 'insertBefore', label: `Insert ${what} Before` },
    { command: 'insertAfter', label: `Insert ${what} After` },
    separator,
    { command: 'moveBefore', label: `Move ${what} Before`, disabled: index <= 0 },
    { command: 'moveAfter', label: `Move ${what} After`, disabled: index >= count - 1 },
    separator,
    { command: 'delete', label: `Delete ${what}`, disabled: count <= 1 },
    { command: 'select', label: `Select ${what}` },
  ];
}

/** The children of a Grid in a track (Select Row): those whose cell starts in it or spans across it. */
export function childrenInTrack(nodes: readonly OutlineNode[], gridId: string, rows: boolean, index: number): string[] {
  return nodes
    .filter(n => n.parentId === gridId && n.gridCell !== undefined)
    .filter(n => {
      const c = n.gridCell!;
      const start = rows ? c.row : c.column;
      const span = rows ? c.rowSpan : c.columnSpan;
      return index >= start && index < start + Math.max(1, span);
    })
    .map(n => n.componentId);
}

/** Rail thickness in CSS pixels. */
const RAIL = 12;

/**
 * The rails of the selected Grid: a strip above it for columns and one left of it for rows. Clicking a rail adds a
 * track at that point; each track's × removes it; dragging a marker between tracks resizes the track before it.
 * Each gesture is one <c>grid/track</c> request (one undo step).
 */
export class GridRails {
  private node: OutlineNode | undefined;
  private nodes: readonly OutlineNode[] = [];
  private readonly menu = new ContextMenu();

  constructor(
    private readonly connection: DesignerConnection,
    private readonly documentId: number,
    private readonly layer: HTMLElement,
    private readonly onError: (message: string) => void,
    private readonly view: View,
    private readonly select?: (ids: string[]) => void,
  ) {
    layer.hidden = true;
    view.onChange(() => this.render());
  }

  /** Shows the rails of the primary selection when it is a Grid. */
  update(selection: readonly string[], nodes: readonly OutlineNode[]): void {
    this.nodes = nodes;
    const node = selection.length === 1 ? nodes.find(n => n.componentId === selection[0]) : undefined;
    // A locked Grid (Phase 16m; itself or through a parent) keeps its rows and columns: no rails.
    const locked = (id: string | undefined): boolean => {
      for (let n = nodes.find(x => x.componentId === id); n; n = n.parentId === undefined ? undefined : nodes.find(x => x.componentId === n!.parentId)) if (n.isLocked) return true;
      return false;
    };
    this.node = node?.columns && node.rows && node.bounds && !locked(node.componentId) ? node : undefined;
    this.render();
  }

  private render(): void {
    this.layer.replaceChildren();
    const node = this.node;
    this.layer.hidden = !node;
    if (!node) return;
    this.layer.append(this.rail(node, false), this.rail(node, true));
  }

  private rail(node: OutlineNode, rows: boolean): HTMLElement {
    const edges = (rows ? node.rows : node.columns)!;
    const bounds = node.bounds!;
    const rail = document.createElement('div');
    rail.className = `grid-rail ${rows ? 'rail-rows' : 'rail-columns'}`;
    rail.dataset.kind = rows ? 'row' : 'column';
    const start = edges[0]!;
    const zoom = this.view.zoom;
    const length = (edges[edges.length - 1]! - start) * zoom;
    const origin = this.view.toScreen(bounds.x, bounds.y);
    const startScreen = rows ? this.view.toScreen(0, start).y : this.view.toScreen(start, 0).x;
    if (rows) {
      Object.assign(rail.style, { left: `${Math.max(0, origin.x - RAIL - 2)}px`, top: `${startScreen}px`, width: `${RAIL}px`, height: `${length}px` });
    } else {
      Object.assign(rail.style, { left: `${startScreen}px`, top: `${Math.max(0, origin.y - RAIL - 2)}px`, width: `${length}px`, height: `${RAIL}px` });
    }

    rail.title = `Click to add a ${rows ? 'row' : 'column'}`;
    rail.addEventListener('click', e => {
      if (e.target !== rail) return;
      const r = rail.getBoundingClientRect();
      const position = start + (rows ? e.clientY - r.top : e.clientX - r.left) / zoom;
      void this.send({ kind: rows ? 'row' : 'column', action: 'insert', position });
    });

    const tracks = edges.length - 1;
    const sizes = (rows ? node.rowSizes : node.columnSizes) ?? [];
    for (let i = 0; i < tracks; i++) {
      const a = (edges[i]! - start) * zoom;
      const b = (edges[i + 1]! - start) * zoom;
      const size = sizes[i];
      if (size !== undefined && sizes.length === tracks) {
        // The track's size drop-down: Pixel, Star or Auto.
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'rail-size';
        button.dataset.index = String(i);
        button.dataset.size = size;
        button.dataset.kind = sizeKindOf(size);
        button.textContent = '▾';
        button.title = `${rows ? 'Row' : 'Column'} ${i}: ${size}`;
        button.setAttribute('aria-label', `${rows ? 'Row' : 'Column'} ${i} size ${size}`);
        button.setAttribute('aria-haspopup', 'menu');
        button.style[rows ? 'top' : 'left'] = `${a + 2}px`;
        button.addEventListener('click', e => {
          e.stopPropagation();
          const r = button.getBoundingClientRect();
          this.menu.open(trackMenu(size, rows, i, tracks), r.left, r.bottom, command => this.runTrack(command, rows, i));
        });
        rail.append(button);
      }

      // The × stays clear of the size drop-down at the track's start (a short track had them overlap, so a click on
      // the drop-down could remove the track); a track too short for both keeps Delete in the drop-down's menu.
      const removeAt = Math.max((a + b) / 2 - 6, a + 14);
      if (tracks > 1 && removeAt + 10 <= b) {
        const remove = document.createElement('button');
        remove.type = 'button';
        remove.className = 'rail-remove';
        remove.dataset.index = String(i);
        remove.textContent = '×';
        remove.title = `Remove ${rows ? 'row' : 'column'} ${i}`;
        remove.style[rows ? 'top' : 'left'] = `${removeAt}px`;
        remove.addEventListener('click', () => void this.send({ kind: rows ? 'row' : 'column', action: 'remove', index: i }));
        rail.append(remove);
      }

      if (i > 0) {
        const marker = document.createElement('div');
        marker.className = 'rail-marker';
        marker.dataset.index = String(i);
        marker.style[rows ? 'top' : 'left'] = `${a - 3}px`;
        marker.addEventListener('pointerdown', e => this.drag(e, marker, rows, i, edges));
        rail.append(marker);
      }
    }

    return rail;
  }

  // A rail menu command on track i: a size kind, a track action, or Select (the children in the track).
  private runTrack(command: string, rows: boolean, index: number): void {
    const kind = rows ? 'row' : 'column';
    if (command === 'pixel' || command === 'star' || command === 'auto') {
      void this.send({ kind, action: 'setKind', index, sizeKind: command });
    } else if (command === 'select') {
      const ids = this.node ? childrenInTrack(this.nodes, this.node.componentId, rows, index) : [];
      if (ids.length > 0) this.select?.(ids);
    } else {
      void this.send({ kind, action: command as Exclude<TrackCommand, 'select'>, index });
    }
  }

  // Dragging the marker before track i resizes track i - 1 to end where the marker is dropped.
  private drag(e: PointerEvent, marker: HTMLElement, rows: boolean, index: number, edges: readonly number[]): void {
    e.preventDefault();
    e.stopPropagation();
    marker.setPointerCapture(e.pointerId);
    const from = rows ? e.clientY : e.clientX;
    const startOffset = parseFloat(marker.style[rows ? 'top' : 'left']);
    const move = (ev: PointerEvent): void => {
      marker.style[rows ? 'top' : 'left'] = `${startOffset + (rows ? ev.clientY : ev.clientX) - from}px`;
    };
    const up = (ev: PointerEvent): void => {
      marker.removeEventListener('pointermove', move);
      marker.removeEventListener('pointerup', up);
      const delta = (rows ? ev.clientY : ev.clientX) - from;
      if (Math.abs(delta) >= 1) {
        const size = edges[index]! + delta / this.view.zoom - edges[index - 1]!;
        void this.send({ kind: rows ? 'row' : 'column', action: 'resize', index: index - 1, size: Math.round(size) });
      }
    };
    marker.addEventListener('pointermove', move);
    marker.addEventListener('pointerup', up);
  }

  private async send(track: { kind: 'row' | 'column'; action: GridTrackAction; position?: number; index?: number; size?: number; sizeKind?: GridTrackSizeKind }): Promise<void> {
    if (!this.node) return;
    try {
      await this.connection.request('grid/track', { documentId: this.documentId, componentId: this.node.componentId, ...track });
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }
  }
}
