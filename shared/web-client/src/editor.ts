// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { DragPackage, DropTarget, Glyph, Modifiers, OutlineNode, Rect, SnapLine, TextEditInfo, ToolboxItem, UserSnapLine } from '../../protocol-ts/src/protocol';
import { RpcErrorCodes } from '../../protocol-ts/src/protocol';
import { askConfirm } from './confirmdialog';
import { RpcRequestError, type DesignerConnection } from './connection';
import { runDesignCommand, sameIds } from './commands';
import { emptyContentArea, marqueeSelection } from './contextmenu';
import { dropIndicator, targetGridLines } from './dropindicator';
import { parseTransform } from './editors';
import { transformAngle, transformCursor, transformedOutline, transformZoneAt, type TransformZone } from './transformadorner';
import { Overlay } from './overlay';
import { clampSize, cycleTarget, keepAspect, lockAxis, resizeBox, snapDropPoint, snapPackageMove, snapLineSpan, snapResize, snapThreshold, tabTarget, type Box } from './snap';
import type { UserSnapLines } from './usersnaplines';
import { addToSelection, chooser, TOOLBOX_MIME, ToolboxView } from './toolbox';
import { resourceKeyOf } from './resourcespanel';
import type { View } from './view';

/** A pointer must travel this far (screen pixels) before a press becomes a drag. */
export const DRAG_START_PIXELS = 3;

const ROOT_ID = 'e0';

/** Timings exposed for tests (window.designerStats.editing). */
export interface EditingStats {
  drags: number;
  /** Pointer moves handled during drags, and the longest time one took (handler plus overlay paint scheduling). */
  dragMoves: number;
  maxDragMoveMs: number;
  /** Overlay paints during the last drag, and its duration. */
  lastDragPaints: number;
  lastDragMs: number;
  selection: string[];
  isDirty: boolean;
  /** view/scroll requests sent for the wheel over a ScrollViewer (Phase 16e). */
  contentScrolls?: number;
  lastError?: string;
  /** The last drag package's baseline (Phase 16b) and the snap lines the drag sits on now (tests and diagnostics). */
  dragBaseline?: number;
  dragSnapLines?: SnapLine[];
}

interface Press {
  pointerId: number;
  start: { x: number; y: number };
  /** Where the pointer is now (it may move before the hit test answers). */
  last: { x: number; y: number };
  /** Grab handle pressed, for a resize. */
  handle?: Glyph;
  /** Components a move would drag. */
  componentIds: string[];
  /** Set when a drag from here draws a marquee instead: the container it selects in, and the selection to add to. */
  marquee?: { containerId: string; base: string[] };
  /** A plain click on an element of a multi-selection selects only it, once released without a drag. */
  collapseTo?: string;
  /** The button was released before the hit test answered. */
  released?: boolean;
  /**
   * Alt held at the press (Phase 16l): released without a drag, the click selects the next element down this hit stack
   * from `cycleFrom` (Alt+click cycles); a drag moves as usual, without snapping.
   */
  cycle?: { stack: string[]; from: string | undefined };
  /** Ctrl or Shift on a selected element (Phase 16l): released without a drag, it leaves the selection. */
  toggleOff?: string;
  /** Alt held at the press (Phase 16l): the selection a drag from here selects when it starts. */
  selectOnDrag?: string[];
  /** The modifier keys at the last pointer move, for the drag it starts. */
  shift?: boolean;
  alt?: boolean;
}

/** A rotate or skew drag: the element, its box, where the drag began and the angle it already had. */
interface TransformGesture {
  pointerId: number;
  zone: TransformZone;
  componentId: string;
  box: Rect;
  start: { x: number; y: number };
  angle: number;
  /** The angles the element had and whether its RenderTransformOrigin is set, once property/list has answered. */
  base: Promise<{ rotate: number; skewX: number; skewY: number; originSet: boolean }>;
  known?: { rotate: number; skewX: number; skewY: number; originSet: boolean };
  /** The pointer went far enough for a drag. A press that never does is a click on what is under the zone. */
  moved?: boolean;
}

/** A pan in progress (Space+drag or the middle button; Phase 16l): the last pointer position in CSS pixels. */
interface Pan {
  pointerId: number;
  x: number;
  y: number;
}

/** A marquee (rubber band) selection in progress. */
interface Marquee {
  pointerId: number;
  start: { x: number; y: number };
  containerId: string;
  base: string[];
  rect: Rect;
}

interface ActiveDrag {
  kind: 'move' | 'resize' | 'create';
  pointerId: number;
  start: { x: number; y: number };
  pointer: { x: number; y: number };
  componentIds: string[];
  from: Rect[];
  handle?: string;
  toolboxItemId?: string;
  package?: DragPackage;
  /** The dragged components' current bounds, when the package has arrived. */
  to?: Rect[];
  target?: DropTarget;
  cancelled: boolean;
  startedAt: number;
  paintsAtStart: number;
  /** The modifier keys held now (Phase 16l): Shift locks the axis or the aspect ratio, Alt turns snapping off. */
  shift?: boolean;
  alt?: boolean;
  /** A move's copy of the frame as it began: the server stops drawing the moved elements in their places. */
  image?: CanvasImageSource;
}

/**
 * Selection, drags, the toolbox and keyboard shortcuts. The server owns the document and every decision; this class
 * gives immediate feedback: it draws glyphs, snaps and previews drags locally, and sends one request per gesture.
 */
export class Editor {
  readonly stats: EditingStats = { drags: 0, dragMoves: 0, maxDragMoveMs: 0, lastDragPaints: 0, lastDragMs: 0, selection: [], isDirty: false };
  private readonly overlay: Overlay;
  private readonly canvas: HTMLCanvasElement;
  private selectionIds: string[] = [];

  // Every change of the selection goes through here: one that is not what the last Select All chose ends that Select
  // All, so a later Ctrl+A on the same set is a first press again.
  private get selection(): string[] {
    return this.selectionIds;
  }

  private set selection(ids: string[]) {
    this.selectionIds = ids;
    if (this.selectAllResult !== undefined && !sameIds(ids, this.selectAllResult)) this.selectAllResult = undefined;
    if (ids[0] !== this.toolboxContext) {
      this.toolboxContext = ids[0];
      this.followToolboxContext();
    }
  }
  private press: Press | undefined;
  private drag: ActiveDrag | undefined;
  private readonly geometryListeners: ((geometry: SelectionGeometry) => void)[] = [];
  private readonly selectionListeners: ((ids: readonly string[]) => void)[] = [];
  private readonly sourceListeners: (() => void)[] = [];
  private readonly smartTagListeners: ((componentId: string, at: { x: number; y: number }) => void)[] = [];
  private readonly contextMenuListeners: ((at: { x: number; y: number }, underPointer: readonly string[]) => void)[] = [];
  private readonly handlerListeners: ((componentId: string, event: string) => void)[] = [];
  /** Space held on the surface (Phase 16l): a drag pans instead. */
  private spaceHeld = false;
  private pan: Pan | undefined;
  /** A rotate or skew drag in progress. */
  private transform: TransformGesture | undefined;
  /** When the last drag or marquee ended: the dblclick that follows a drag's release is not a double-click on an element. */
  private gestureEndedAt = 0;
  /** The in-place text box of F2 (Phase 16l), while it is open. */
  private textBox: HTMLInputElement | undefined;
  private marquee: Marquee | undefined;
  /** The document's elements with their bounds and parents (from the outline), for marquees and Select Parent. */
  private nodes: readonly OutlineNode[] = [];
  /** Whether something was copied in this session, so Paste can do something. */
  hasClipboard = false;
  /** The toolbox item chosen with a click, drawn on the surface by the next press (click-to-draw). */
  private armedTool: string | undefined;

  /** Set in IDE hosts (Phase 10): undo, redo and save belong to the IDE. */
  ideOwnsHistory = false;

  /**
   * Set in hosts whose window acts on Alt pressed and released alone (VS Code focuses its menu bar; Phase 16l): called
   * when a press on the surface has Alt held, so the host sees that Alt was used with the mouse (Alt+click, Alt+drag).
   */
  altPointer: (() => void) | undefined;

  /** Set when the IDE does not get the keys from the webview: undo, redo and save go to it as messages. */
  historyCommand: ((name: 'undo' | 'redo' | 'save') => void) | undefined;

  constructor(
    private readonly connection: DesignerConnection,
    private readonly documentId: number,
    private readonly surface: HTMLElement,
    overlayCanvas: HTMLCanvasElement,
    frame: HTMLCanvasElement,
    private readonly onError: (message: string) => void,
    private readonly view: View,
  ) {
    this.overlay = new Overlay(overlayCanvas, frame, view);
    this.canvas = overlayCanvas;
    view.onChange(() => this.overlay.invalidate());
    connection.onNotification('glyphs/update', p => {
      if (p.documentId !== documentId) return;
      this.overlay.setGlyphs(p.glyphs);
      // Which selection the drawn glyphs belong to (tests wait for it before using a grab handle).
      surface.dataset.glyphsFor = p.glyphs.filter(g => g.isPrimary).map(g => g.componentId)[0] ?? '';
      // The locked elements of the selection, which show a padlock (Phase 16m).
      surface.dataset.lockGlyphs = p.glyphs.filter(g => g.kind === 'lock').map(g => g.componentId).join(' ');
      if (!this.drag) this.emitGeometry(undefined);
    });
    connection.onNotification('document/sourceChanged', p => {
      if (p.documentId === documentId) for (const l of this.sourceListeners) l();
    });
    connection.onNotification('selection/changed', p => {
      if (p.documentId !== documentId) return;
      this.selection = p.componentIds;
      this.stats.selection = p.componentIds;
      surface.dataset.selection = p.componentIds.join(' ');
      for (const l of this.selectionListeners) l(p.componentIds);
    });
    connection.onNotification('document/dirtyChanged', p => {
      if (p.documentId !== documentId) return;
      this.stats.isDirty = p.isDirty;
      document.body.dataset.dirty = String(p.isDirty);
    });

    // Toolbox items dragged in from another view (a toolbox tool window) with HTML drag and drop.
    surface.addEventListener('dragover', e => {
      if (!e.dataTransfer?.types.includes(TOOLBOX_MIME)) return;
      e.preventDefault();
      e.dataTransfer.dropEffect = 'copy';
      // Where it will land (F-9), as during the toolbox's own drag: the container under the pointer highlighted, a flow
      // panel's insertion gap, a DockPanel's edge, a Grid's cells.
      const r = surface.getBoundingClientRect();
      this.nativeDragOver(this.view.toDesign(e.clientX - r.left, e.clientY - r.top));
    });
    surface.addEventListener('dragleave', e => {
      if (e.relatedTarget instanceof Node && surface.contains(e.relatedTarget)) return;
      this.nativeDragOver(undefined);
    });
    surface.addEventListener('drop', e => {
      this.nativeDragOver(undefined);
      const id = e.dataTransfer?.getData(TOOLBOX_MIME);
      if (!id) return;
      e.preventDefault();
      this.nativeDrop = { itemId: id, time: performance.now() };
      const r = surface.getBoundingClientRect();
      void this.dropToolboxItem(id, this.view.toDesign(e.clientX - r.left, e.clientY - r.top));
    });
    // The surface takes the focus when it is clicked (Phase 16l): Tab, Space and F2 act on it only while it has it.
    // In the tab order: the arrow keys, Delete and the shortcuts act on the selection once it has the focus.
    if (!surface.hasAttribute('tabindex')) surface.tabIndex = 0;
    overlayCanvas.addEventListener('pointerdown', e => {
      if (this.panDown(e, overlayCanvas)) return;
      void this.pointerDown(e, overlayCanvas);
    });
    overlayCanvas.addEventListener('pointermove', e => {
      if (this.panMove(e)) return;
      this.pointerMove(e, overlayCanvas);
    });
    overlayCanvas.addEventListener('pointerup', e => {
      if (this.panUp(e, overlayCanvas)) return;
      void this.pointerUp(e);
    });
    overlayCanvas.addEventListener('pointercancel', e => {
      if (this.panUp(e, overlayCanvas)) return;
      void this.cancelDrag();
    });
    // The middle button pans: no autoscroll, no paste (Linux) on its press.
    overlayCanvas.addEventListener('mousedown', e => {
      if (e.button === 1) e.preventDefault();
    });
    overlayCanvas.addEventListener('auxclick', e => {
      if (e.button === 1) e.preventDefault();
    });
    overlayCanvas.addEventListener('dblclick', e => void this.doubleClick(e, overlayCanvas));
    overlayCanvas.addEventListener('contextmenu', e => void this.contextMenu(e, overlayCanvas));
    document.addEventListener('pointerdown', e => {
      this.pointerOnSurface = e.target === overlayCanvas || e.target === surface;
    }, true);
    overlayCanvas.addEventListener('pointerenter', () => { this.pointerOverSurface = true; });
    overlayCanvas.addEventListener('pointerleave', () => { this.pointerOverSurface = false; });
    document.addEventListener('keydown', e => void this.keyDown(e));
    document.addEventListener('keyup', e => this.keyUp(e, overlayCanvas));
    window.addEventListener('blur', () => {
      this.spaceHeld = false;
      if (!this.pan) overlayCanvas.style.cursor = 'default';
    });
  }

  /** Dims the surface outside the control whose template is edited (Phase 15g), or nothing. */
  setTemplateScope(bounds: { x: number; y: number; width: number; height: number } | undefined): void {
    this.overlay.setScope(bounds);
  }

  /** The document's elements (the outline's nodes), after every change. */
  setNodes(nodes: readonly OutlineNode[]): void {
    this.nodes = nodes;
    if (this.gridSize !== undefined) this.setGrid(this.gridSize);
  }

  /** The user's snap lines, which are dragged on the surface too. */
  userSnapLines: UserSnapLines | undefined;

  /** Shows the user's snap lines across the surface. */
  setUserLines(lines: readonly UserSnapLine[]): void {
    this.overlay.setUserLines(lines);
    this.surface.dataset.userSnapLines = lines.map(l => `${l.orientation[0]}${l.position}`).join(' ');
  }

  /** Shows the snapping grid on the artboard (the root element's bounds) every `size` design units, or hides it. */
  setGrid(size: number | undefined): void {
    this.gridSize = size;
    const area = this.nodes.find(n => n.componentId === ROOT_ID)?.bounds;
    this.overlay.setGrid(size !== undefined && area ? { size, area } : undefined);
  }

  private gridSize: number | undefined;

  /** The grid lines the overlay drew last (tests). */
  get marginLabels(): string[] {
    return this.overlay.marginLabels;
  }

  get gridLines(): { spacing: number; vertical: number; horizontal: number } {
    return this.overlay.gridLines;
  }

  // What the last Select All selected: a second press with the selection unchanged widens to the whole document.
  private selectAllResult: readonly string[] | undefined;

  /** The current selection, the primary element first. */
  get selectedIds(): readonly string[] {
    return this.selection;
  }

  /**
   * Called when the user asks for the context menu on the surface (page position, CSS pixels), with the elements under
   * the pointer, topmost first (the Select submenu; Phase 16l).
   */
  onContextMenu(listener: (at: { x: number; y: number }, underPointer: readonly string[]) => void): void {
    this.contextMenuListeners.push(listener);
  }

  /**
   * Called when an element is double-clicked (Phase 16l): create (or find) its default event's handler and open the
   * code-behind there.
   */
  onCreateHandler(listener: (componentId: string, event: string) => void): void {
    this.handlerListeners.push(listener);
  }

  /**
   * Runs a context menu or keyboard command on the selection: cut, copy, paste, delete, selectParent, selectAll,
   * selectEverything (every element but the root: the outline's Select All), ungroup, a layout command (`order:…`,
   * `align:…`, `size:…`, `reset:…`, `group:<Container>`), `cell:<row>:<column>` (Grid Layout), or hide, show, lock and
   * unlock (Phase 16m).
   */
  async runCommand(command: string): Promise<void> {
    // The Select submenu's elements under the pointer, and Edit Text (Phase 16l).
    if (command.startsWith('select:')) {
      await this.select([command.slice('select:'.length)]);
      return;
    }

    if (command === 'editText') {
      await this.editText();
      return;
    }

    try {
      await runDesignCommand({
        connection: this.connection,
        documentId: this.documentId,
        selection: this.selection,
        nodes: this.nodes,
        select: ids => this.select(ids),
        copied: () => {
          this.hasClipboard = true;
        },
        selectAllResult: this.selectAllResult,
        selectedAll: ids => {
          this.selectAllResult = ids;
        },
      }, command);
    } catch (e) {
      this.fail(e);
    }
  }


  // Right click: select what is under the pointer unless it is already selected, then ask for the menu.
  private async contextMenu(e: MouseEvent, canvas: HTMLCanvasElement): Promise<void> {
    e.preventDefault();
    if (this.drag || this.marquee) return;
    const r = canvas.getBoundingClientRect();
    const point = this.view.toDesign(e.clientX - r.left, e.clientY - r.top);
    let stack: string[] = [];
    try {
      const hit = await this.connection.request('selection/hitTest', { documentId: this.documentId, position: point, stack: true });
      stack = hit.stack ?? [];
      if (hit.componentId !== undefined && !this.selection.includes(hit.componentId)) {
        this.selection = [hit.componentId];
        await this.connection.request('selection/set', { documentId: this.documentId, componentIds: [hit.componentId], primaryId: hit.componentId });
      }
    } catch (err) {
      this.fail(err);
      return;
    }

    for (const l of this.contextMenuListeners) l({ x: e.clientX, y: e.clientY }, stack);
  }

  private get zoom(): number {
    return this.view.zoom;
  }

  get overlayPaints(): number {
    return this.overlay.paints;
  }

  /** The selection's geometry (ids, primary bounds and overall extent), on every glyph update and drag move. */
  onSelectionGeometry(listener: (geometry: SelectionGeometry) => void): void {
    this.geometryListeners.push(listener);
  }

  /** The selected ids, whenever the server reports a new selection. */
  onSelectionChanged(listener: (ids: readonly string[]) => void): void {
    this.selectionListeners.push(listener);
  }

  /** Called when the user clicks a smart-tag button (surface position, CSS pixels, below the button). */
  onSmartTag(listener: (componentId: string, at: { x: number; y: number }) => void): void {
    this.smartTagListeners.push(listener);
  }

  /** Called after every change to the source (edits, undo, redo). */
  onSourceChanged(listener: () => void): void {
    this.sourceListeners.push(listener);
  }

  /**
   * The ScrollViewer the wheel scrolls at a design point (Phase 16e): the selected element when it is one, or the nearest
   * one holding the selection, whose bounds contain the point. Undefined: the wheel scrolls the surface.
   */
  scrollViewerAt(point: { x: number; y: number }): string | undefined {
    const byId = new Map(this.nodes.map(n => [n.componentId, n]));
    const primary = this.selection[0];
    for (let node = primary === undefined ? undefined : byId.get(primary); node; node = node.parentId === undefined ? undefined : byId.get(node.parentId)) {
      const b = node.bounds;
      if (node.isScrollViewer && b && point.x >= b.x && point.x < b.x + b.width && point.y >= b.y && point.y < b.y + b.height) return node.componentId;
    }
    return undefined;
  }

  /** Wheel deltas not sent yet, per ScrollViewer (design units). */
  private readonly scrollPending = new Map<string, { dx: number; dy: number }>();
  private scrolling = false;
  private scrollFallback: ((dx: number, dy: number) => void) | undefined;

  /**
   * Scrolls a ScrollViewer's content on the surface by design units (Phase 16e). One request is in flight at a time;
   * wheel events meanwhile add up per viewer into the next. When the viewer is already at the end of its range in that
   * direction (nothing moved), the deltas go to `fallback` (the surface scrolls instead, as a browser does).
   */
  scrollContent(componentId: string, dx: number, dy: number, fallback?: (dx: number, dy: number) => void): void {
    const pending = this.scrollPending.get(componentId);
    this.scrollPending.set(componentId, { dx: (pending?.dx ?? 0) + dx, dy: (pending?.dy ?? 0) + dy });
    this.scrollFallback = fallback;
    if (!this.scrolling) void this.flushScroll();
  }

  private async flushScroll(): Promise<void> {
    this.scrolling = true;
    try {
      for (let next = this.scrollPending.entries().next(); !next.done; next = this.scrollPending.entries().next()) {
        const [componentId, delta] = next.value;
        this.scrollPending.delete(componentId);
        this.stats.contentScrolls = (this.stats.contentScrolls ?? 0) + 1;
        const result = await this.connection.request('view/scroll', { documentId: this.documentId, componentId, deltaX: delta.dx, deltaY: delta.dy });
        if (!result.scrolled) this.scrollFallback?.(delta.dx, delta.dy);
      }
    } catch (e) {
      this.scrollPending.clear();
      this.onError(e instanceof Error ? e.message : String(e));
    } finally {
      this.scrolling = false;
    }
  }

  /** Selects components (for example from the document outline). */
  async select(ids: string[]): Promise<void> {
    // As a click does: the selection holds at once; the server's selection/changed confirms it.
    this.selection = ids;
    try {
      await this.connection.request('selection/set', { documentId: this.documentId, componentIds: ids, primaryId: ids[0] });
    } catch (e) {
      this.fail(e);
    }
  }

  /** Re-reads the overlay colours after a theme change. */
  themeChanged(): void {
    this.overlay.readColors();
  }

  // Boxes in the order of the selection ids; during a drag, where the dragged components are now.
  private emitGeometry(live: { ids: string[]; boxes: Rect[] } | undefined): void {
    let ids: string[];
    let boxes: Rect[];
    if (live) {
      ({ ids, boxes } = live);
    } else {
      const borders = new Map(this.overlay.currentGlyphs.filter(g => g.kind === 'selectionBorder').map(g => [g.componentId, g.rect]));
      ids = this.selection.filter(id => borders.has(id));
      boxes = ids.map(id => borders.get(id)!);
    }

    const geometry: SelectionGeometry = { ids, primary: boxes[0], extent: union(boxes) };
    for (const l of this.geometryListeners) l(geometry);
  }

  // ------------------------------------------------------------ toolbox

  /** Fills the toolbox; dragging an item onto the surface adds it where it is dropped. */
  async fillToolbox(list: HTMLElement): Promise<void> {
    const { items } = await this.connection.request('toolbox/list', this.toolboxParams());
    this.toolboxView ??= new ToolboxView(list, {
      pointerDown: (e, button, item) => this.toolboxDown(e, button, item),
      add: item => void this.addToolboxItem(item.id),
      refresh: async () => (await this.connection.request('toolbox/list', this.toolboxParams())).items,
      choose: chooser(this.connection, this.documentId),
    });
    this.toolboxView.setItems(items);
    const panel = list.closest('nav');
    if (panel) panel.hidden = false;
  }

  // The toolbox lists items for the selection's context: what its [ToolboxItemFilter]s do not take is disabled.
  private toolboxParams(): { documentId: number; componentId?: string } {
    const componentId = this.selection[0];
    return componentId === undefined ? { documentId: this.documentId } : { documentId: this.documentId, componentId };
  }

  private toolboxContextTimer: ReturnType<typeof setTimeout> | undefined;
  private toolboxContext: string | undefined;

  // After a selection change (debounced): the items again, for the new context; an answer for an older selection is dropped.
  private followToolboxContext(): void {
    if (!this.toolboxView) return;
    clearTimeout(this.toolboxContextTimer);
    this.toolboxContextTimer = setTimeout(() => {
      const params = this.toolboxParams();
      void this.connection.request('toolbox/list', params).then(({ items }) => {
        if (this.toolboxParams().componentId === params.componentId) this.toolboxView?.setItems(items);
      }, () => undefined);
    }, 120);
  }

  /**
   * An item dropped with HTML drag and drop, from a toolbox outside this page (an IDE tool window): it goes into
   * the container under the point, like a pointer drag from the page's own toolbox.
   */
  /**
   * An item the host dropped at a page point (CSS pixels from the viewport), for hosts that carry drags between views
   * themselves. Returns whether the point is on the surface.
   */
  /**
   * The toolbox item the browser's own drop last placed, and when. VS Code passes a drag from its Toolbox view to the
   * designer's webview on some systems (Windows), and the view also reports where that drag ended (toolboxDrop): the
   * report of a drop placed here a moment ago is the same drop, not a second one.
   */
  private nativeDrop: { itemId: string; time: number } | undefined;

  /**
   * The drop feedback of a drag from another view (an IDE's toolbox, the Data panel; F-9): the item is not known until
   * the drop, so the target is the innermost container under the point; undefined clears it.
   */
  private nativeDragOver(point: { x: number; y: number } | undefined): void {
    if (this.drag) return;
    const clear = (): void => {
      this.overlay.setDrag(undefined);
      delete this.surface.dataset.dropIndicator;
      delete this.surface.dataset.dropGridLines;
      delete this.surface.dataset.dropTarget;
    };
    if (!point) {
      clear();
      return;
    }

    const inside = (b: Rect): boolean => point.x >= b.x && point.y >= b.y && point.x < b.x + b.width && point.y < b.y + b.height;
    // The nodes are in document order: the last container that holds the point is the innermost.
    let target: OutlineNode | undefined;
    for (const n of this.nodes) if (n.acceptsChildren && n.bounds && inside(n.bounds)) target = n;
    if (!target) {
      clear();
      return;
    }

    const marker = 8 / this.zoom;
    const to = { x: point.x, y: point.y, width: marker, height: marker };
    const indicator = dropIndicator(this.nodes, target.componentId, to, []);
    const gridLines = targetGridLines(this.nodes, target.componentId);
    this.surface.dataset.dropTarget = target.componentId;
    this.surface.dataset.dropIndicator = indicator ? `${indicator.kind}${indicator.side ? ` ${indicator.side}` : ''}` : '';
    this.surface.dataset.dropGridLines = gridLines ? `${gridLines.columns.length} ${gridLines.rows.length}` : '';
    this.overlay.setDrag({ from: [], to: [to], lines: [], target: target.bounds, indicator, gridLines, crop: false });
  }

  /** Whether the browser's drop placed this toolbox item in the last `within` milliseconds. */
  droppedNatively(itemId: string, within = 2000): boolean {
    return this.nativeDrop !== undefined && this.nativeDrop.itemId === itemId && performance.now() - this.nativeDrop.time <= within;
  }

  dropToolboxAt(itemId: string, clientX: number, clientY: number): boolean {
    const r = this.surface.getBoundingClientRect();
    if (clientX < r.left || clientY < r.top || clientX >= r.right || clientY >= r.bottom) return false;
    void this.dropToolboxItem(itemId, this.view.toDesign(clientX - r.left, clientY - r.top));
    return true;
  }

  /**
   * A double-click or Enter on a toolbox item: the control goes into the selected container (or the nearest
   * one around the selection, or the root), as Visual Studio's toolbox does.
   */
  async addToolboxItem(itemId: string): Promise<void> {
    this.arm(undefined);
    try {
      await addToSelection(this.connection, this.documentId, itemId, this.selection, this.nodes);
    } catch (e) {
      this.fail(e);
    }
  }

  // A toolbox item chosen for click-to-draw, or none: the item shows pressed and the surface a crosshair.
  private arm(itemId: string | undefined): void {
    this.armedTool = itemId;
    this.toolboxView?.setArmed(itemId);
    this.surface.dataset.armedTool = itemId ?? '';
    this.canvas.style.cursor = itemId === undefined ? 'default' : 'crosshair';
  }

  // The press after a click on a toolbox item draws the new control: a click drops it at its default size there, a
  // drag gives it the rectangle drawn (Visual Studio's toolbox).
  private drawArmed(e: PointerEvent, canvas: HTMLCanvasElement): void {
    const itemId = this.armedTool!;
    this.arm(undefined);
    e.preventDefault();
    canvas.setPointerCapture(e.pointerId);
    const r = this.surface.getBoundingClientRect();
    const start = { x: e.clientX, y: e.clientY };
    const band = document.createElement('div');
    band.className = 'draw-band';
    Object.assign(band.style, { position: 'absolute', border: '1px dashed currentColor', pointerEvents: 'none', left: `${start.x - r.left}px`, top: `${start.y - r.top}px`, width: '0px', height: '0px' });
    this.surface.append(band);
    const move = (ev: PointerEvent): void => {
      if (ev.pointerId !== e.pointerId) return;
      Object.assign(band.style, {
        left: `${Math.min(start.x, ev.clientX) - r.left}px`, top: `${Math.min(start.y, ev.clientY) - r.top}px`,
        width: `${Math.abs(ev.clientX - start.x)}px`, height: `${Math.abs(ev.clientY - start.y)}px`,
      });
    };
    const up = (ev: PointerEvent): void => {
      if (ev.pointerId !== e.pointerId) return;
      canvas.removeEventListener('pointermove', move);
      canvas.removeEventListener('pointerup', up);
      canvas.removeEventListener('pointercancel', up);
      band.remove();
      if (ev.type !== 'pointerup') return;
      const a = this.view.toDesign(Math.min(start.x, ev.clientX) - r.left, Math.min(start.y, ev.clientY) - r.top);
      const b = this.view.toDesign(Math.max(start.x, ev.clientX) - r.left, Math.max(start.y, ev.clientY) - r.top);
      const drawn = b.x - a.x >= 4 && b.y - a.y >= 4;
      void this.dropToolboxItem(itemId, drawn ? a : this.view.toDesign(start.x - r.left, start.y - r.top), drawn ? { width: b.x - a.x, height: b.y - a.y } : undefined);
    };
    canvas.addEventListener('pointermove', move);
    canvas.addEventListener('pointerup', up);
    canvas.addEventListener('pointercancel', up);
  }

  async dropToolboxItem(itemId: string, point: { x: number; y: number }, size?: { width: number; height: number }): Promise<void> {
    if (this.drag) return;
    // A resource from the Resources panel (Phase 16s) applies to the element under the point instead of adding one.
    const key = resourceKeyOf(itemId);
    if (key !== undefined) {
      await this.dropResource(key, point);
      return;
    }

    const drag: ActiveDrag = {
      kind: 'create', pointerId: -1, start: point, pointer: point, componentIds: [], from: [],
      toolboxItemId: itemId, cancelled: false, startedAt: performance.now(), paintsAtStart: this.overlay.paints,
    };
    this.drag = drag;
    this.setTool(itemId);
    void this.beginDrag(drag);
    await this.endCreate(drag, point, size);
  }

  /**
   * Tells the server the active tool (Phase 16r): a toolbox item while it is being created, undefined when the pointer
   * is back. Extensions see it as the Tool context item; a failure changes nothing here.
   */
  private setTool(toolboxItemId: string | undefined): void {
    void this.connection.request('tool/set', { documentId: this.documentId, ...(toolboxItemId !== undefined ? { toolboxItemId } : {}) }).catch(() => undefined);
  }

  private toolboxView: ToolboxView | undefined;

  /**
   * Starts a pointer drag of a resource from the Resources panel (Phase 16s): a swatch follows the pointer, and the
   * release applies the resource to the element under it (resource/apply: Background, Fill or Style). Like the
   * toolbox's drag, it listens on the window by pointer id, as the panel may redraw under the pointer.
   */
  startResourceDrag(e: PointerEvent, key: string, preview?: string): void {
    if (e.button !== 0 || this.drag) return;
    e.preventDefault();
    const pointerId = e.pointerId;
    const startX = e.clientX;
    const startY = e.clientY;
    let ghost: HTMLElement | undefined;
    const move = (ev: PointerEvent): void => {
      if (ev.pointerId !== pointerId) return;
      if (!ghost && Math.hypot(ev.clientX - startX, ev.clientY - startY) < 4) return;
      if (!ghost) {
        ghost = document.createElement('div');
        ghost.className = 'resource-drag';
        ghost.textContent = key;
        if (preview) ghost.style.setProperty('--swatch', preview);
        document.body.append(ghost);
        document.body.dataset.resourceDrag = key;
      }
      ghost.style.left = `${ev.clientX + 8}px`;
      ghost.style.top = `${ev.clientY + 8}px`;
    };
    const up = (ev: PointerEvent): void => {
      if (ev.pointerId !== pointerId) return;
      window.removeEventListener('pointermove', move, true);
      window.removeEventListener('pointerup', up, true);
      window.removeEventListener('pointercancel', up, true);
      const dragged = ghost !== undefined;
      ghost?.remove();
      delete document.body.dataset.resourceDrag;
      if (!dragged || ev.type !== 'pointerup') return;
      const r = this.surface.getBoundingClientRect();
      if (ev.clientX >= r.left && ev.clientY >= r.top && ev.clientX < r.right && ev.clientY < r.bottom) {
        void this.dropResource(key, this.toDesign(ev, this.surface));
      }
    };
    window.addEventListener('pointermove', move, true);
    window.addEventListener('pointerup', up, true);
    window.addEventListener('pointercancel', up, true);
  }

  /** Applies a resource to the element at a design point (one undo step on the server). */
  async dropResource(key: string, point: { x: number; y: number }): Promise<void> {
    try {
      const hit = await this.connection.request('selection/hitTest', { documentId: this.documentId, position: point });
      if (hit.componentId === undefined) throw new Error('Drop the resource on an element.');
      await this.connection.request('resource/apply', { documentId: this.documentId, componentId: hit.componentId, key });
    } catch (e) {
      this.fail(e);
    }
  }

  /** Starts a pointer drag that adds an item where it is dropped (toolbox items, data members). */
  startCreateDrag(e: PointerEvent, button: HTMLElement, item: ToolboxItem): void {
    this.toolboxDown(e, button, item);
  }

  private toolboxDown(e: PointerEvent, button: HTMLElement, item: ToolboxItem): void {
    if (e.button !== 0 || this.drag) return;
    e.preventDefault();
    button.setPointerCapture(e.pointerId);
    const drag: ActiveDrag = {
      kind: 'create', pointerId: e.pointerId, start: { x: 0, y: 0 }, pointer: { x: -1, y: -1 }, componentIds: [], from: [],
      toolboxItemId: item.id, cancelled: false, startedAt: performance.now(), paintsAtStart: this.overlay.paints,
    };
    this.drag = drag;
    this.setTool(item.id);
    void this.beginDrag(drag);
    // The drag listens on the window, not on the row: a panel that redraws during the drag (the data panel after the
    // first drop) replaces the row, which loses the pointer capture and would never see the release.
    const move = (ev: PointerEvent): void => {
      if (ev.pointerId === drag.pointerId) this.dragTo(drag, this.toDesign(ev, this.surface));
    };
    const up = (ev: PointerEvent): void => {
      if (ev.pointerId !== drag.pointerId) return;
      window.removeEventListener('pointermove', move, true);
      window.removeEventListener('pointerup', up, true);
      window.removeEventListener('pointercancel', up, true);
      if (this.drag !== drag) return;
      const point = this.toDesign(ev, this.surface);
      const r = this.surface.getBoundingClientRect();
      const inside = ev.clientX >= r.left && ev.clientY >= r.top && ev.clientX < r.right && ev.clientY < r.bottom;
      if (ev.type === 'pointerup' && inside) {
        void this.endCreate(drag, point);
      } else {
        void this.cancelDrag();
        // A click on the item (released without a drag) chooses it for drawing on the surface.
        if (ev.type === 'pointerup' && Math.hypot(ev.clientX - e.clientX, ev.clientY - e.clientY) < DRAG_START_PIXELS) this.arm(item.id);
      }
    };
    window.addEventListener('pointermove', move, true);
    window.addEventListener('pointerup', up, true);
    window.addEventListener('pointercancel', up, true);
  }

  private async endCreate(drag: ActiveDrag, point: { x: number; y: number }, size?: { width: number; height: number }): Promise<void> {
    this.dragTo(drag, point);
    const pkg = await this.waitForPackage(drag);
    if (!pkg || drag.cancelled) {
      if (!drag.cancelled) this.setTool(undefined);
      return;
    }

    this.drag = undefined;
    this.finishStats(drag);
    const parent = this.dropTarget(pkg, point);
    try {
      await this.connection.request('drag/cancel', { sessionId: pkg.sessionId });
      if (!parent) throw new Error('Nothing here can take a new control.');
      const box = drag.to?.[0] ?? { x: point.x, y: point.y, width: 0, height: 0 };
      const add = (replaceContent?: boolean): Promise<unknown> => this.connection.request('component/add', {
        documentId: this.documentId,
        toolboxItemId: drag.toolboxItemId!,
        parentId: parent.componentId,
        bounds: { x: Math.round(box.x), y: Math.round(box.y), width: Math.round(size?.width ?? 0), height: Math.round(size?.height ?? 0) },
        ...(replaceContent ? { replaceContent } : {}),
      });
      try {
        await add();
      } catch (e) {
        // The drop would replace text the parent shows (Phase 16r): Visual Studio asks first.
        if (!(e instanceof RpcRequestError) || e.code !== RpcErrorCodes.confirmationRequired) throw e;
        if (await askConfirm('Replace Content', e.message)) await add(true);
      }
    } catch (e) {
      this.fail(e);
    } finally {
      this.overlay.setDrag(undefined);
      delete this.surface.dataset.dropIndicator;
      delete this.surface.dataset.dropGridLines;
      this.setTool(undefined);
    }
  }

  // ------------------------------------------------------------ pointer

  private toDesign(e: PointerEvent, element: HTMLElement): { x: number; y: number } {
    const r = element.getBoundingClientRect();
    return this.view.toDesign(e.clientX - r.left, e.clientY - r.top);
  }

  private async pointerDown(e: PointerEvent, canvas: HTMLCanvasElement): Promise<void> {
    if (e.button !== 0 || this.drag || this.press || this.userSnapLines?.busy) return;
    if (this.armedTool !== undefined) {
      this.drawArmed(e, canvas);
      return;
    }
    if (e.altKey) this.altPointer?.();
    this.closeTextBox(true);
    if (!this.surface.contains(document.activeElement)) this.surface.focus({ preventScroll: true });
    canvas.setPointerCapture(e.pointerId);
    const point = this.toDesign(e, canvas);
    const pin = this.overlay.pinAt(point.x, point.y);
    if (pin) {
      canvas.releasePointerCapture(e.pointerId);
      try {
        await this.connection.request('layout/pin', { documentId: this.documentId, componentId: pin.componentId, side: pin.handle! });
      } catch (err) {
        this.fail(err);
      }

      return;
    }

    const tag = this.overlay.smartTagAt(point.x, point.y);
    if (tag) {
      canvas.releasePointerCapture(e.pointerId);
      const at = this.view.toScreen(tag.rect.x, tag.rect.y);
      for (const l of this.smartTagListeners) l(tag.componentId, { x: at.x, y: at.y + 16 });
      return;
    }

    const handle = this.overlay.handleAt(point.x, point.y);
    if (handle) {
      this.press = { pointerId: e.pointerId, start: point, last: point, handle, componentIds: [handle.componentId] };
      return;
    }

    // A snap line the user placed is dragged; a click on it selects what is there. With a modifier the press is the control's.
    const line = e.altKey || e.shiftKey || e.ctrlKey || e.metaKey ? undefined : this.userSnapLines?.at(point);
    if (line) {
      this.userSnapLines!.press(e, canvas, line, () => void this.pressElement(e, point, true));
      return;
    }

    // Just outside a corner rotates, just outside the middle of an edge skews.
    const zone = this.transformZone(point);
    if (zone) {
      this.startTransform(e.pointerId, zone.zone, zone.componentId, zone.box, point);
      return;
    }

    // A selected panel's move handle (Phase 16l): drags the panel (with the rest of the selection).
    const mover = this.overlay.containerMoveAt(point.x, point.y);
    if (mover) {
      this.press = { pointerId: e.pointerId, start: point, last: point, componentIds: [mover.componentId, ...this.selection.filter(s => s !== mover.componentId && s !== ROOT_ID)] };
      return;
    }

    await this.pressElement(e, point);
  }

  // A press on the element under a point; released: the button is already up again, so it is a click.
  private async pressElement(e: PointerEvent, point: { x: number; y: number }, released = false): Promise<void> {
    const press: Press = { pointerId: e.pointerId, start: point, last: point, componentIds: [] };
    if (released) press.released = true;
    else this.press = press;
    // Alt alone (Phase 16l): a click cycles through what is under the pointer; a drag moves without snapping.
    const cycling = e.altKey && !e.shiftKey && !e.ctrlKey && !e.metaKey;
    try {
      const hit = await this.connection.request('selection/hitTest', { documentId: this.documentId, position: point, stack: cycling });
      const id = hit.componentId;
      const before = this.selection;
      if (cycling) press.cycle = { stack: hit.stack ?? [], from: before[0] };
      const modifier = e.shiftKey || e.ctrlKey || e.metaKey;

      // Visual Studio: a drag that starts on empty space, the root or a container that is not selected draws a
      // marquee inside it; a selected container moves. A plain click still selects what it hits.
      // So does the empty area of an unselected content container (a GroupBox or a TabItem around a panel).
      const node = id === undefined ? undefined : this.nodes.find(n => n.componentId === id);
      if (id === undefined || id === ROOT_ID || (!before.includes(id) && (node?.acceptsChildren === true || emptyContentArea(this.nodes, id, point)))) {
        press.marquee = { containerId: id ?? ROOT_ID, base: modifier ? [...before] : [] };
      }

      let next: string[];
      if (id === undefined) {
        next = [];
      } else if (e.shiftKey || e.ctrlKey || e.metaKey) {
        // A selected element leaves the selection on release without a drag, so a Ctrl drag can still start on it
        // (Ctrl held at the end copies; Phase 16l).
        if (this.selection.includes(id)) press.toggleOff = id;
        next = this.selection.includes(id) ? this.selection : [...this.selection, id];
      } else {
        next = this.selection.includes(id) ? this.selection : [id];
      }

      // A drag moves the whole selection when it starts on a selected component. The root (always e0: component
      // ids are element indexes in document order) is resized from its handles, never moved.
      press.componentIds = !press.marquee && id !== undefined && id !== ROOT_ID && next.includes(id) ? [id, ...next.filter(s => s !== id && s !== ROOT_ID)] : [];
      if (cycling) {
        // Alt: the release decides (a click selects the next one down, one selection/set); a drag selects what it moves.
        if (next.join(' ') !== this.selection.join(' ')) press.selectOnDrag = next;
      } else if (next.join(' ') !== this.selection.join(' ') || (id !== undefined && next[0] !== this.selection[0])) {
        this.selection = next;
        await this.connection.request('selection/set', { documentId: this.documentId, componentIds: next, primaryId: next[0] });
      }

      if (!modifier && id !== undefined && before.includes(id) && before.length > 1) press.collapseTo = id;

      // Released before the hit test answered: a click.
      if (press.released) {
        await this.click(press);
        return;
      }

      // The pointer may already have moved far enough while the hit test was answered: start the drag now.
      if (this.press === press) this.maybeStartDrag(press, press.last);
    } catch (err) {
      this.fail(err);
    }
  }

  private pointerMove(e: PointerEvent, canvas: HTMLCanvasElement): void {
    const point = this.toDesign(e, canvas);
    if (this.transform?.pointerId === e.pointerId) {
      this.transformTo(this.transform, point, e.shiftKey);
      return;
    }

    if (this.marquee?.pointerId === e.pointerId) {
      const m = this.marquee;
      m.rect = round({
        x: Math.min(m.start.x, point.x),
        y: Math.min(m.start.y, point.y),
        width: Math.abs(point.x - m.start.x),
        height: Math.abs(point.y - m.start.y),
      });
      this.overlay.setMarquee(m.rect);
      return;
    }

    if (this.drag && this.drag.pointerId === e.pointerId && this.drag.kind !== 'create') {
      this.drag.shift = e.shiftKey;
      this.drag.alt = e.altKey;
      this.showCopy(this.drag, e.ctrlKey || e.metaKey, canvas);
      this.dragTo(this.drag, point);
      return;
    }

    const press = this.press;
    if (!press || press.pointerId !== e.pointerId) {
      if (this.userSnapLines?.busy) return; // a line is dragged: its cursor stays
      const zone = this.spaceHeld || this.overlay.handleAt(point.x, point.y) ? undefined : this.transformZone(point);
      const line = e.altKey || e.shiftKey || e.ctrlKey || e.metaKey ? undefined : this.userSnapLines?.at(point);
      canvas.style.cursor = this.spaceHeld ? 'grab' : this.overlay.smartTagAt(point.x, point.y) || this.overlay.pinAt(point.x, point.y) ? 'pointer' : this.overlay.handleAt(point.x, point.y)?.cursor ?? (this.overlay.containerMoveAt(point.x, point.y) ? 'move' : line ? (line.orientation === 'vertical' ? 'col-resize' : 'row-resize') : zone ? transformCursor(zone.zone) : 'default');
      this.surface.dataset.transformZone = zone?.zone.kind ?? '';
      return;
    }

    press.last = point;
    press.shift = e.shiftKey;
    press.alt = e.altKey;
    this.maybeStartDrag(press, point);
  }

  private maybeStartDrag(press: Press, point: { x: number; y: number }): void {
    const distance = Math.hypot(point.x - press.start.x, point.y - press.start.y) * this.zoom;
    if (distance < DRAG_START_PIXELS) return;
    if (press.marquee) {
      this.press = undefined;
      this.marquee = { pointerId: press.pointerId, start: press.start, containerId: press.marquee.containerId, base: press.marquee.base, rect: { x: press.start.x, y: press.start.y, width: 0, height: 0 } };
      this.overlay.setMarquee(this.marquee.rect);
      return;
    }

    if (press.componentIds.length === 0) return;
    this.press = undefined;
    if (press.selectOnDrag) void this.select(press.selectOnDrag);
    const borders = new Map(this.overlay.currentGlyphs.filter(g => g.kind === 'selectionBorder').map(g => [g.componentId, g.rect]));
    const drag: ActiveDrag = {
      kind: press.handle ? 'resize' : 'move',
      pointerId: press.pointerId,
      start: press.start,
      pointer: point,
      componentIds: press.componentIds,
      from: press.componentIds.map(id => borders.get(id) ?? { x: 0, y: 0, width: 0, height: 0 }),
      handle: press.handle?.handle,
      cancelled: false,
      startedAt: performance.now(),
      paintsAtStart: this.overlay.paints,
      shift: press.shift,
      alt: press.alt ?? press.cycle !== undefined,
    };
    this.drag = drag;
    void this.beginDrag(drag);
    this.dragTo(drag, point);
  }

  private async pointerUp(e: PointerEvent): Promise<void> {
    if (this.transform?.pointerId === e.pointerId) {
      const { moved, start } = this.transform;
      if (moved) {
        await this.endTransform(this.transform);
        return;
      }

      // The zones lie outside the selected element, over whatever is next to it: a click there is on that.
      this.transform = undefined;
      delete this.surface.dataset.transform;
      await this.clickUnder(start, e);
      return;
    }

    const press = this.press;
    if (press?.pointerId === e.pointerId) {
      this.press = undefined;
      press.released = true;
      if (press.handle && !this.onOwnElement(press.handle, press.start)) {
        // So does the outer half of a resize handle, with the slack around it.
        await this.clickUnder(press.start, e);
        return;
      }

      // The hit test has answered when the press knows what it would drag or draw; else pointerDown finishes the click.
      if (press.componentIds.length > 0 || press.marquee || press.cycle || press.handle) await this.click(press);
      return;
    }

    const marquee = this.marquee;
    if (marquee?.pointerId === e.pointerId) {
      this.marquee = undefined;
      this.gestureEndedAt = performance.now();
      this.overlay.setMarquee(undefined);
      const hits = marqueeSelection(this.nodes, marquee.containerId, marquee.rect);
      const next = [...marquee.base, ...hits.filter(id => !marquee.base.includes(id))];
      // An empty marquee over nothing keeps what the press selected (the container, or nothing).
      if (hits.length > 0 || marquee.base.length > 0) await this.select(next);
      return;
    }

    const drag = this.drag;
    if (!drag || drag.pointerId !== e.pointerId || drag.kind === 'create') return;
    this.gestureEndedAt = performance.now();
    // Ctrl (Cmd) held when a move ends copies instead (Phase 16l).
    const copy = drag.kind === 'move' && (e.ctrlKey || e.metaKey);
    const pkg = await this.waitForPackage(drag);
    if (!pkg || drag.cancelled || !drag.to) return;
    this.drag = undefined;
    this.finishStats(drag);
    this.surface.dataset.dragCopy = 'false';
    const moved = drag.to.some((r, i) => r.x !== drag.from[i]!.x || r.y !== drag.from[i]!.y || r.width !== drag.from[i]!.width || r.height !== drag.from[i]!.height);
    try {
      if (!moved || (copy && pkg.constraints.locked)) {
        await this.connection.request('drag/cancel', { sessionId: pkg.sessionId });
      } else {
        await this.connection.request('drag/commit', {
          sessionId: pkg.sessionId,
          bounds: drag.componentIds.map((componentId, i) => ({ componentId, bounds: drag.to![i]! })),
          targetParentId: drag.kind === 'move' ? drag.target?.componentId : undefined,
          ...(copy ? { copy: true } : {}),
        });
      }
    } catch (err) {
      this.fail(err);
    } finally {
      this.overlay.setDrag(undefined);
      delete this.surface.dataset.dropIndicator;
      delete this.surface.dataset.dropGridLines;
      this.emitGeometry(undefined);
    }
  }

  // ------------------------------------------------------------ drags

  private async beginDrag(drag: ActiveDrag): Promise<void> {
    try {
      // Before the server hides the moved elements: their pictures come from the frame as it is now.
      if (drag.kind === 'move') drag.image = this.overlay.frameCopy();
      drag.package = await this.connection.request('drag/begin', {
        documentId: this.documentId,
        kind: drag.kind,
        handle: drag.handle,
        componentIds: drag.componentIds,
        toolboxItemId: drag.toolboxItemId,
        pointer: drag.start,
      });
      if (drag.cancelled) {
        await this.connection.request('drag/cancel', { sessionId: drag.package.sessionId });
        return;
      }

      this.stats.drags++;
      this.stats.dragBaseline = drag.package.baseline;
      if (drag.kind !== 'create') {
        // The package's preview bounds are authoritative for where the drag starts.
        const box = drag.package.preview.bounds;
        if (drag.from.length === 1) drag.from = [box];
      }

      this.dragTo(drag, drag.pointer);
    } catch (e) {
      if (this.drag === drag) this.drag = undefined;
      this.overlay.setDrag(undefined);
      delete this.surface.dataset.dropIndicator;
      delete this.surface.dataset.dropGridLines;
      this.fail(e);
    }
  }

  private waitForPackage(drag: ActiveDrag): Promise<DragPackage | undefined> {
    if (drag.package) return Promise.resolve(drag.package);
    return new Promise(resolve => {
      const check = (): void => {
        if (drag.package || drag.cancelled || this.drag !== drag) resolve(drag.package);
        else setTimeout(check, 5);
      };
      check();
    });
  }

  /** Moves the drag to a pointer position: snap locally and repaint the overlay on the next display frame. */
  private dragTo(drag: ActiveDrag, point: { x: number; y: number }): void {
    const t0 = performance.now();
    drag.pointer = point;
    const pkg = drag.package;
    if (!pkg) return;
    if (pkg.constraints.locked && drag.kind !== 'create') {
      // A locked element (Phase 16m) stays where it is: no preview, and the release commits nothing.
      drag.to = drag.from;
      return;
    }

    // Alt turns snapping off for the drag (Phase 16l): no snap lines, no grid.
    const snapping = drag.alt !== true;
    const threshold = snapping ? snapThreshold(this.zoom) : 0;
    const grid = snapping && pkg.grid.snapToGrid ? pkg.grid.size : 0;
    const snapLines = snapping ? pkg.snapLines : [];
    let dx = point.x - drag.start.x;
    let dy = point.y - drag.start.y;
    let axis: 'x' | 'y' | undefined;
    // Shift keeps a move to one axis (Phase 16l).
    if (drag.shift && drag.kind === 'move') ({ dx, dy, axis } = lockAxis(dx, dy));
    let lines = pkg.snapLines.slice(0, 0);
    if (drag.kind === 'resize') {
      const handle = drag.handle ?? 'bottomRight';
      let moved = resizeBox(drag.from[0]!, handle, dx, dy);
      // Shift keeps a corner resize to its aspect ratio (Phase 16l); snapping would break it, so it does not snap then.
      const aspect = drag.shift === true && /^(top|bottom)(Left|Right)$/.test(handle);
      if (aspect) moved = keepAspect(drag.from[0]!, handle, moved, pkg.constraints.minSize, pkg.constraints.maxSize);
      const snapped = aspect ? { box: moved, lines: [] } : snapResize(moved, handle, snapLines, threshold, grid);
      // The element's MinWidth/MaxWidth and MinHeight/MaxHeight (Phase 16l).
      drag.to = [round(clampSize(snapped.box, handle, pkg.constraints.minSize, pkg.constraints.maxSize))];
      lines = snapped.lines;
    } else if (drag.kind === 'move') {
      const union = pkg.preview.bounds;
      const snapped = snapPackageMove({ ...pkg, snapLines, grid: { ...pkg.grid, snapToGrid: grid > 0 } }, dx, dy, threshold);
      // The locked axis stays where it is, whatever snapped along it.
      if (axis === 'x') {
        snapped.box.y = union.y;
        snapped.lines = snapped.lines.filter(l => l.orientation === 'vertical');
      } else if (axis === 'y') {
        snapped.box.x = union.x;
        snapped.lines = snapped.lines.filter(l => l.orientation === 'horizontal');
      }

      const ox = snapped.box.x - union.x;
      const oy = snapped.box.y - union.y;
      drag.to = drag.from.map(r => round({ x: r.x + ox, y: r.y + oy, width: r.width, height: r.height }));
      lines = snapped.lines;
      drag.target = this.dropTarget(pkg, point);
    } else {
      const snapped = snapDropPoint({ snapLines, grid: { ...pkg.grid, snapToGrid: grid > 0 } }, point, threshold);
      drag.to = [round(snapped.box)];
      lines = snapped.lines;
      drag.target = this.dropTarget(pkg, point);
    }

    this.stats.dragSnapLines = lines;
    const markerSize = 8 / this.zoom;
    // A new element shows as a ghost of its default size where its top-left corner will be; without a size
    // (a data member) a small marker.
    const ghost = drag.kind === 'create' ? drag.package?.preview.bounds : undefined;
    const to = drag.kind === 'create' ? drag.to.map(r => ({ ...r, width: ghost && ghost.width > 0 ? ghost.width : markerSize, height: ghost && ghost.height > 0 ? ghost.height : markerSize })) : drag.to;
    // In a flow panel the insertion gap, in a DockPanel the edge it docks to.
    const indicator = drag.target && drag.kind !== 'resize' && to[0] ? dropIndicator(this.nodes, drag.target.componentId, to[0], drag.kind === 'create' ? [] : drag.componentIds) : undefined;
    this.surface.dataset.dropIndicator = indicator ? `${indicator.kind}${indicator.side ? ` ${indicator.side}` : ''}` : '';
    const gridLines = drag.kind !== 'resize' ? targetGridLines(this.nodes, drag.target?.componentId) : undefined;
    this.surface.dataset.dropGridLines = gridLines ? `${gridLines.columns.length} ${gridLines.rows.length}` : '';
    // Each snapline runs from the element it aligns with to the dragged box.
    const box = union(to);
    const others = new Map(this.nodes.filter(n => n.bounds).map(n => [n.componentId, n.bounds!] as const));
    const spans = box ? lines.map(l => snapLineSpan(l, others, box)) : undefined;
    this.overlay.setDrag({
      from: drag.from,
      to,
      lines,
      spans,
      target: drag.target?.bounds,
      indicator,
      // The target Grid's columns and rows, as Visual Studio shows them during a drag.
      gridLines,
      crop: drag.kind !== 'create',
      image: drag.image,
      // A Ctrl-drag copies: the elements stay where they are, so their pictures stay there too.
      copy: drag.kind === 'move' && this.surface.dataset.dragCopy === 'true',
    });
    if (drag.kind !== 'create') this.emitGeometry({ ids: drag.componentIds, boxes: drag.to });
    this.stats.dragMoves++;
    this.stats.maxDragMoveMs = Math.max(this.stats.maxDragMoveMs, performance.now() - t0);
  }

  // ------------------------------------------------------------ rotate and skew

  // The rotate or skew zone of the single selected element under a point: not the root, not a locked element.
  private transformZone(point: { x: number; y: number }): { zone: TransformZone; componentId: string; box: Rect } | undefined {
    if (this.selection.length !== 1 || this.selection[0] === ROOT_ID) return undefined;
    const node = this.nodes.find(n => n.componentId === this.selection[0]);
    if (!node?.bounds || node.isLocked || node.templateOf !== undefined) return undefined;
    const zone = transformZoneAt(node.bounds, point, this.zoom);
    return zone ? { zone, componentId: node.componentId, box: node.bounds } : undefined;
  }

  private startTransform(pointerId: number, zone: TransformZone, componentId: string, box: Rect, start: { x: number; y: number }): void {
    const base = (async () => {
      try {
        const list = await this.connection.request('property/list', { documentId: this.documentId, componentIds: [componentId] });
        const transform = list.properties.find(p => p.name === 'RenderTransform');
        const parts = parseTransform(transform?.markup) ?? {};
        const number = (kind: string, name: string): number => Number.parseFloat(parts[kind]?.[name] ?? '0') || 0;
        const origin = list.properties.find(p => p.name === 'RenderTransformOrigin');
        return { rotate: number('RotateTransform', 'Angle'), skewX: number('SkewTransform', 'AngleX'), skewY: number('SkewTransform', 'AngleY'), originSet: origin?.isSet === true || origin?.valueSource === 'local' };
      } catch {
        return { rotate: 0, skewX: 0, skewY: 0, originSet: false };
      }
    })();
    const gesture: TransformGesture = { pointerId, zone, componentId, box, start, angle: 0, base };
    void base.then(known => { gesture.known = known; });
    this.transform = gesture;
    this.surface.dataset.transform = zone.kind;
  }

  private transformTo(t: TransformGesture, point: { x: number; y: number }, snap: boolean): void {
    t.moved ||= Math.hypot(point.x - t.start.x, point.y - t.start.y) * this.zoom >= DRAG_START_PIXELS;
    if (!t.moved) return;
    const known = t.known ?? { rotate: 0, skewX: 0, skewY: 0, originSet: false };
    const base = t.zone.kind === 'rotate' ? known.rotate : t.zone.kind === 'skewX' ? known.skewX : known.skewY;
    t.angle = transformAngle(t.zone, t.box, t.start, point, base, snap);
    const rotate = t.zone.kind === 'rotate' ? t.angle : known.rotate;
    const skewX = t.zone.kind === 'skewX' ? t.angle : known.skewX;
    const skewY = t.zone.kind === 'skewY' ? t.angle : known.skewY;
    this.surface.dataset.transform = `${t.zone.kind} ${t.angle}`;
    this.overlay.setOutline(transformedOutline(t.box, rotate, skewX, skewY));
  }

  private async endTransform(t: TransformGesture): Promise<void> {
    this.transform = undefined;
    this.gestureEndedAt = performance.now();
    this.overlay.setOutline(undefined);
    delete this.surface.dataset.transform;
    const known = await t.base;
    const base = t.zone.kind === 'rotate' ? known.rotate : t.zone.kind === 'skewX' ? known.skewX : known.skewY;
    if (t.angle === base) return;
    const name = t.zone.kind === 'rotate' ? 'RotateTransform.Angle' : t.zone.kind === 'skewX' ? 'SkewTransform.AngleX' : 'SkewTransform.AngleY';
    try {
      // Visual Studio turns and skews around the centre: RenderTransformOrigin 0.5,0.5 when it was not set.
      if (!known.originSet) await this.connection.request('property/set', { documentId: this.documentId, componentIds: [t.componentId], name: 'RenderTransformOrigin', text: '0.5,0.5' });
      await this.connection.request('property/setTransform', { documentId: this.documentId, componentIds: [t.componentId], name: 'RenderTransform', values: [{ name, text: String(t.angle) }] });
    } catch (err) {
      this.fail(err);
    }
  }

  /** The innermost container under the pointer that can take the dragged components. */
  private dropTarget(pkg: DragPackage, point: { x: number; y: number }): DropTarget | undefined {
    let found: DropTarget | undefined;
    for (const t of pkg.dropTargets) {
      const b = t.bounds;
      if (t.acceptsChildren && point.x >= b.x && point.y >= b.y && point.x < b.x + b.width && point.y < b.y + b.height) found = t;
    }

    return found;
  }

  private async cancelDrag(): Promise<void> {
    this.press = undefined;
    this.gestureEndedAt = performance.now();
    this.surface.dataset.dragCopy = 'false';
    if (this.marquee) {
      this.marquee = undefined;
      this.overlay.setMarquee(undefined);
    }

    const drag = this.drag;
    if (!drag) return;
    drag.cancelled = true;
    this.drag = undefined;
    this.overlay.setDrag(undefined);
    delete this.surface.dataset.dropIndicator;
    delete this.surface.dataset.dropGridLines;
    this.emitGeometry(undefined);
    if (drag.kind === 'create') this.setTool(undefined);
    if (drag.package) {
      try {
        await this.connection.request('drag/cancel', { sessionId: drag.package.sessionId });
      } catch (e) {
        this.fail(e);
      }
    }
  }

  private finishStats(drag: ActiveDrag): void {
    this.stats.lastDragPaints = this.overlay.paints - drag.paintsAtStart;
    this.stats.lastDragMs = performance.now() - drag.startedAt;
  }

  // A press released without a drag (Phase 16l): Alt cycles through the stack, Ctrl/Shift on a selected element takes
  // it out of the selection, a plain click on one of several selected elements selects only it.
  private async click(press: Press): Promise<void> {
    if (press.cycle) {
      const next = cycleTarget(press.cycle.stack, press.cycle.from);
      if (next !== undefined) await this.select([next]);
    } else if (press.toggleOff !== undefined) {
      const id = press.toggleOff;
      await this.select(this.selection.filter(s => s !== id));
    } else if (press.collapseTo !== undefined) {
      await this.select([press.collapseTo]);
    }
  }

  // Whether a point on a selected element's handle is also on the element itself.
  private onOwnElement(handle: Glyph, point: { x: number; y: number }): boolean {
    const b = this.nodes.find(n => n.componentId === handle.componentId)?.bounds;
    return !b || (point.x >= b.x && point.y >= b.y && point.x < b.x + b.width && point.y < b.y + b.height);
  }

  // A click where an adorner of the selection lies over another element: selects that element, as a click beside the adorner does.
  private async clickUnder(point: { x: number; y: number }, e: PointerEvent): Promise<void> {
    try {
      const id = (await this.connection.request('selection/hitTest', { documentId: this.documentId, position: point })).componentId;
      if (id === undefined) return;
      if (!e.shiftKey && !e.ctrlKey && !e.metaKey) await this.select([id]);
      else await this.select(this.selection.includes(id) ? this.selection.filter(s => s !== id) : [...this.selection, id]);
    } catch (err) {
      this.fail(err);
    }
  }

  // Ctrl over a move shows that the release will copy (Phase 16l).
  private showCopy(drag: ActiveDrag, ctrl: boolean, canvas: HTMLCanvasElement): void {
    const copy = drag.kind === 'move' && ctrl;
    this.surface.dataset.dragCopy = String(copy);
    canvas.style.cursor = copy ? 'copy' : '';
  }

  // ------------------------------------------------------------ panning (Phase 16l)

  /** The surface view's scroll position, in design units (tests). */
  get scroll(): { x: number; y: number } {
    return { x: this.view.scrollX, y: this.view.scrollY };
  }

  // The middle button, or the left one with Space held, starts a pan: the view follows the pointer, nothing is selected.
  private panDown(e: PointerEvent, canvas: HTMLCanvasElement): boolean {
    if (!(e.button === 1 || (e.button === 0 && this.spaceHeld)) || this.drag || this.press || this.pan) return false;
    e.preventDefault();
    this.closeTextBox(true);
    canvas.setPointerCapture(e.pointerId);
    this.pan = { pointerId: e.pointerId, x: e.clientX, y: e.clientY };
    canvas.style.cursor = 'grabbing';
    this.surface.dataset.panning = 'true';
    return true;
  }

  private panMove(e: PointerEvent): boolean {
    const pan = this.pan;
    if (!pan || pan.pointerId !== e.pointerId) return false;
    this.view.scrollBy(pan.x - e.clientX, pan.y - e.clientY);
    pan.x = e.clientX;
    pan.y = e.clientY;
    return true;
  }

  private panUp(e: PointerEvent, canvas: HTMLCanvasElement): boolean {
    const pan = this.pan;
    if (!pan || pan.pointerId !== e.pointerId) return false;
    this.pan = undefined;
    delete this.surface.dataset.panning;
    canvas.style.cursor = this.spaceHeld ? 'grab' : 'default';
    return true;
  }

  // ------------------------------------------------------------ double-click (Phase 16l)

  // Double-clicking an element creates its default event's handler and opens the code-behind there (Visual Studio).
  // On a TabItem the clicks select it, on an Expander they open or close it, as on their headers.
  private async doubleClick(e: MouseEvent, canvas: HTMLCanvasElement): Promise<void> {
    if (e.button !== 0 || e.shiftKey || e.ctrlKey || e.metaKey || e.altKey || this.drag || this.pan || this.spaceHeld) return;
    if (performance.now() - this.gestureEndedAt < 500) return;
    const r = canvas.getBoundingClientRect();
    const point = this.view.toDesign(e.clientX - r.left, e.clientY - r.top);
    const handle = this.overlay.handleAt(point.x, point.y);
    if ((handle && this.onOwnElement(handle, point)) || this.overlay.pinAt(point.x, point.y) || this.overlay.smartTagAt(point.x, point.y) || this.overlay.containerMoveAt(point.x, point.y)) return;
    try {
      const hit = await this.connection.request('selection/hitTest', { documentId: this.documentId, position: point });
      const id = hit.componentId;
      const node = id === undefined ? undefined : this.nodes.find(n => n.componentId === id);
      if (!id || !node) return;
      if (node.typeName === 'TabItem') return;
      if (node.typeName === 'Expander') {
        const { items } = await this.connection.request('action/list', { documentId: this.documentId, componentId: id });
        const toggle = items.find(i => i.displayName === 'Expanded in designer');
        if (toggle) await this.connection.request('action/invoke', { documentId: this.documentId, componentId: id, actionId: toggle.id });
        return;
      }

      if (node.defaultEvent) for (const l of this.handlerListeners) l(id, node.defaultEvent);
    } catch (err) {
      this.fail(err);
    }
  }

  // ------------------------------------------------------------ text editing (Phase 16l)

  /**
   * F2, Edit Text: a text box over the primary element's text, in its font. Enter writes it (`property/set`, one undo
   * step), Escape leaves it unchanged; clicking elsewhere writes it. Content that is not plain text is refused by the
   * server with a message.
   */
  async editText(): Promise<void> {
    const id = this.selection[0];
    if (id === undefined || this.textBox) return;
    let info: TextEditInfo;
    try {
      info = await this.connection.request('component/textEdit', { documentId: this.documentId, componentId: id });
    } catch (e) {
      this.fail(e);
      return;
    }

    const box = document.createElement('input');
    box.id = 'text-edit';
    box.type = 'text';
    box.className = 'text-edit';
    box.value = info.text;
    box.dataset.property = info.property;
    box.setAttribute('aria-label', `Edit ${info.property}`);
    const place = (): void => {
      const at = this.view.toScreen(info.bounds.x, info.bounds.y);
      const z = this.zoom;
      box.style.left = `${at.x - 2}px`;
      box.style.top = `${at.y - 2}px`;
      box.style.minWidth = `${Math.max(40, info.bounds.width * z + 8)}px`;
      box.style.height = `${Math.max(info.bounds.height, info.fontSize * 1.3) * z + 4}px`;
      box.style.font = `${info.italic ? 'italic ' : ''}${info.fontWeight} ${info.fontSize * z}px ${JSON.stringify(info.fontFamily)}, sans-serif`;
    };
    place();
    const stopPlacing = this.view.onChange(place);
    let done = false;
    const finish = async (commit: boolean): Promise<void> => {
      if (done) return;
      done = true;
      stopPlacing();
      // A text that starts with { is written as text, not read as a markup extension (the attribute escape {}).
      const value = box.value;
      this.textBox = undefined;
      box.remove();
      delete this.surface.dataset.textEditing;
      this.surface.focus({ preventScroll: true });
      if (!commit || value === info.text) return;
      try {
        await this.connection.request('property/set', { documentId: this.documentId, componentIds: [id], name: info.property, text: value.startsWith('{') ? `{}${value}` : value });
      } catch (e) {
        this.fail(e);
      }
    };
    box.addEventListener('keydown', e => {
      if (e.key === 'Enter') {
        e.preventDefault();
        void finish(true);
      } else if (e.key === 'Escape') {
        e.preventDefault();
        void finish(false);
      }

      e.stopPropagation();
    });
    box.addEventListener('blur', () => void finish(true));
    this.closeText = finish;
    this.textBox = box;
    this.surface.dataset.textEditing = id;
    this.surface.appendChild(box);
    box.focus();
    box.select();
  }

  private closeText: ((commit: boolean) => Promise<void>) | undefined;

  /** Whether the last press on the page was on the surface (Phase 16l: its keys apply while nothing else has the focus). */
  private pointerOnSurface = false;
  /** Whether the pointer is over the surface: Space pans there even when a toolbar button kept the focus. */
  private pointerOverSurface = false;

  private closeTextBox(commit: boolean): void {
    if (this.textBox) void this.closeText?.(commit);
  }

  // ------------------------------------------------------------ keyboard

  // Whether the surface's own keys apply (Tab, Space, F2; Phase 16l): the focus is on the surface (or nowhere), and no
  // dialog or menu is open.
  private surfaceFocused(): boolean {
    const active = document.activeElement;
    // The surface itself (a click focuses it); or nothing, when the last press was on the surface (a menu or dialog
    // opened from it has closed). Buttons inside it (the scope bar, the smart tag) keep their keys.
    const onSurface = active === this.surface || ((active === null || active === document.body) && this.pointerOnSurface);
    return onSurface && document.querySelector('dialog[open], .context-menu-layer:not([hidden])') === null;
  }

  // Space with the pointer over the surface pans even when the focus stayed on a button outside it (the zoom buttons),
  // but never while a text field, a list, a menu or a dialog has the keys.
  private spaceCanPan(): boolean {
    if (!this.pointerOverSurface) return false;
    const active = document.activeElement as HTMLElement | null;
    if (active && (active.isContentEditable || active.matches('input, textarea, select, [role="textbox"], [role="combobox"], [role="listbox"], [role="tree"], [role="treeitem"], [role="grid"]'))) return false;
    return document.querySelector('dialog[open], .context-menu-layer:not([hidden])') === null;
  }

  private keyUp(e: KeyboardEvent, canvas: HTMLCanvasElement): void {
    if (e.code === 'Space' || e.key === ' ') {
      this.spaceHeld = false;
      delete this.surface.dataset.space;
      if (!this.pan) canvas.style.cursor = 'default';
    }

    const drag = this.drag;
    if (drag && drag.kind !== 'create' && (e.key === 'Shift' || e.key === 'Alt' || e.key === 'Control' || e.key === 'Meta')) {
      // A modifier let go without moving the pointer changes the drag at once.
      if (e.key === 'Shift') drag.shift = false;
      if (e.key === 'Alt') drag.alt = false;
      if (e.key === 'Control' || e.key === 'Meta') this.showCopy(drag, false, canvas);
      this.dragTo(drag, drag.pointer);
    }
  }

  // A modifier pressed during a drag without moving the pointer (Phase 16l).
  private dragModifierDown(e: KeyboardEvent): boolean {
    const drag = this.drag;
    if (!drag || drag.kind === 'create' || !['Shift', 'Alt', 'Control', 'Meta'].includes(e.key)) return false;
    if (e.key === 'Shift') drag.shift = true;
    if (e.key === 'Alt') {
      drag.alt = true;
      e.preventDefault();
    }

    if (e.key === 'Control' || e.key === 'Meta') this.showCopy(drag, true, this.canvas);
    this.dragTo(drag, drag.pointer);
    return true;
  }

  private async keyDown(e: KeyboardEvent): Promise<void> {
    const ctrl = e.ctrlKey || e.metaKey;
    const key = e.key.toLowerCase();
    const target = e.target as HTMLElement | null;
    const typing = target !== null && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.tagName === 'SELECT' || target.isContentEditable);
    if (typing && !(ctrl && key === 's')) return; // text boxes keep their own keys; Save works everywhere
    if (key === 'escape' && this.armedTool !== undefined) {
      // Escape puts the chosen toolbox item back (click-to-draw).
      e.preventDefault();
      this.arm(undefined);
      return;
    }
    // In an IDE, undo, redo and save are the IDE's: the keys go on to its keybindings (the buffer is the source).
    if (this.ideOwnsHistory && ctrl && (key === 'z' || key === 'y' || key === 's')) {
      if (this.historyCommand) {
        e.preventDefault();
        this.historyCommand(key === 's' ? 'save' : key === 'y' || e.shiftKey ? 'redo' : 'undo');
      }

      return;
    }
    const documentId = this.documentId;
    const ids = this.selection;
    if (this.dragModifierDown(e)) return;
    // Tab, Space and F2 belong to the surface only while it has the focus (Phase 16l); elsewhere they keep their
    // usual meaning (moving the focus, pressing a button).
    if ((e.key === 'Tab' || e.key === 'F2' || e.code === 'Space') && !ctrl && !e.altKey) {
      if (!this.surfaceFocused() && !(e.code === 'Space' && this.spaceCanPan())) return;
      e.preventDefault();
      if (e.code === 'Space') {
        if (!e.repeat && !this.drag && !this.press) {
          this.spaceHeld = true;
          this.surface.dataset.space = 'true';
          if (!this.pan) this.canvas.style.cursor = 'grab';
        }
      } else if (e.key === 'F2') {
        if (!e.repeat && !e.shiftKey) await this.editText();
      } else if (!this.drag && !this.press && !this.marquee) {
        const order = this.nodes.filter(n => n.bounds !== undefined).map(n => n.componentId);
        const next = tabTarget(order, ids[0], e.shiftKey ? -1 : 1);
        if (next !== undefined) await this.select([next]);
      }

      return;
    }

    try {
      if (e.key === 'Escape') {
        e.preventDefault();
        // Escape cancels a gesture; otherwise it selects the parent, as in Visual Studio.
        if (this.drag || this.marquee || this.press) {
          await this.cancelDrag();
        } else if (ids.length === 1 && ids[0] === ROOT_ID && this.surfaceFocused()) {
          // Nothing above the root (Phase 16l): Escape lets the keyboard go, so Tab, which cycles through the elements
          // on the surface, can move the focus on to the rest of the page again.
          this.pointerOnSurface = false;
          this.surface.blur();
        } else {
          await this.runCommand('selectParent');
        }
      } else if (e.key === 'Delete' || e.key === 'Backspace') {
        e.preventDefault();
        if (ids.length > 0) await this.connection.request('component/delete', { documentId, componentIds: ids });
      } else if (ctrl && key === 'a') {
        e.preventDefault();
        await this.runCommand('selectAll');
      } else if (ctrl && (e.code === 'BracketRight' || e.code === 'BracketLeft')) {
        e.preventDefault();
        const front = e.code === 'BracketRight';
        await this.runCommand(e.shiftKey ? (front ? 'order:front' : 'order:back') : (front ? 'order:forward' : 'order:backward'));
      } else if (ctrl && key === 'z' && !e.shiftKey) {
        e.preventDefault();
        await this.connection.request('undo', { documentId });
      } else if (ctrl && (key === 'y' || (key === 'z' && e.shiftKey))) {
        e.preventDefault();
        await this.connection.request('redo', { documentId });
      } else if (ctrl && (key === 'h' || key === 'l') && !e.altKey) {
        // Visual Studio's Document Outline keys (Phase 16m): Ctrl+H hides, Ctrl+Shift+H shows, Ctrl+L locks,
        // Ctrl+Shift+L unlocks.
        e.preventDefault();
        await this.runCommand(key === 'h' ? (e.shiftKey ? 'show' : 'hide') : (e.shiftKey ? 'unlock' : 'lock'));
      } else if (ctrl && key === 'c') {
        e.preventDefault();
        await this.runCommand('copy');
      } else if (ctrl && key === 'x') {
        e.preventDefault();
        await this.runCommand('cut');
      } else if (ctrl && key === 'v') {
        e.preventDefault();
        await this.connection.request('clipboard/paste', { documentId });
      } else if (ctrl && key === 's') {
        e.preventDefault();
        await this.connection.request('document/save', { documentId });
      } else if (e.key.startsWith('Arrow')) {
        e.preventDefault();
        if (this.drag) return;
        await this.connection.request('input/key', { documentId, kind: 'down', key: e.key, code: e.code, modifiers: modifiers(e) });
      }
    } catch (err) {
      this.fail(err);
    }
  }

  private fail(e: unknown): void {
    const message = e instanceof Error ? e.message : String(e);
    this.stats.lastError = message;
    this.onError(message);
  }
}

/** The selection as the toolbar and rulers show it. */
export interface SelectionGeometry {
  ids: string[];
  /** Bounds of the primary selection. */
  primary?: Rect;
  /** Bounds of the whole selection. */
  extent?: Rect;
}

function union(boxes: readonly Rect[]): Rect | undefined {
  if (boxes.length === 0) return undefined;
  const left = Math.min(...boxes.map(b => b.x));
  const top = Math.min(...boxes.map(b => b.y));
  const right = Math.max(...boxes.map(b => b.x + b.width));
  const bottom = Math.max(...boxes.map(b => b.y + b.height));
  return { x: left, y: top, width: right - left, height: bottom - top };
}

function round(b: Box): Rect {
  return { x: Math.round(b.x), y: Math.round(b.y), width: Math.max(1, Math.round(b.width)), height: Math.max(1, Math.round(b.height)) };
}

function modifiers(e: KeyboardEvent): Modifiers {
  return { shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey };
}
