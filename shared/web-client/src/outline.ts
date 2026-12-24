// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { OutlineNode } from '../../protocol-ts/src/protocol';
import { icon, iconKey, toolIcon } from './icons';
import { shortcutLabel } from './contextmenu';

/** Moves components into a parent at a position counted without them (`component/reparent`). */
export type OutlineMove = (componentIds: string[], parentId: string, index: number) => void;

/** Hides or shows, locks or unlocks components at design time (`component/setDesignFlags`; Phase 16m). */
export type OutlineFlags = (componentIds: string[], flags: { isHidden?: boolean; isLocked?: boolean }) => void;

/** Where a dragged row would land relative to the row under the pointer. */
export type DropZone = 'before' | 'after' | 'into';

const ROW_MIME = 'application/x-wpfnt-outline-rows';

/** The pure tree operations of the outline, testable without a DOM. */
export class OutlineTree {
  constructor(readonly nodes: readonly OutlineNode[]) {}

  node(id: string): OutlineNode | undefined {
    return this.nodes.find(n => n.componentId === id);
  }

  children(parentId: string | undefined): OutlineNode[] {
    return this.nodes.filter(n => n.parentId === parentId);
  }

  /** Whether <paramref name="id"/> is <paramref name="ancestor"/> or inside it. */
  within(id: string, ancestor: string): boolean {
    for (let n = this.node(id); n; n = n.parentId === undefined ? undefined : this.node(n.parentId)) {
      if (n.componentId === ancestor) return true;
    }

    return false;
  }

  /**
   * The rows shown, top to bottom, with their depth: the tree without the children of the folded rows (<paramref
   * name="collapsed"/>).
   */
  shown(collapsed: ReadonlySet<string>): { id: string; depth: number; hasChildren: boolean; open: boolean }[] {
    const rows: { id: string; depth: number; hasChildren: boolean; open: boolean }[] = [];
    const walk = (parent: string | undefined, depth: number): void => {
      for (const n of this.children(parent)) {
        const hasChildren = this.children(n.componentId).length > 0;
        const open = !collapsed.has(n.componentId);
        rows.push({ id: n.componentId, depth, hasChildren, open });
        if (open) walk(n.componentId, depth + 1);
      }
    };
    walk(undefined, 0);
    return rows;
  }

  /** The move for "move up" (-1) or "move down" (+1) of one element within its parent, if there is room. */
  step(id: string, delta: -1 | 1): [string, number] | undefined {
    const n = this.node(id);
    if (!n?.parentId) return undefined;
    const siblings = this.children(n.parentId);
    const at = siblings.findIndex(s => s.componentId === id) + delta;
    return at < 0 || at >= siblings.length ? undefined : [n.parentId, at];
  }

  /** Promote: out of the parent, right after it in the grandparent. */
  promote(id: string): [string, number] | undefined {
    const parent = this.node(this.node(id)?.parentId ?? '');
    if (!parent?.parentId) return undefined;
    const grandchildren = this.children(parent.parentId);
    return [parent.parentId, grandchildren.findIndex(s => s.componentId === parent.componentId) + 1];
  }

  /** Demote: into the previous sibling, last, when it takes children. */
  demote(id: string): [string, number] | undefined {
    const n = this.node(id);
    if (!n?.parentId) return undefined;
    const siblings = this.children(n.parentId);
    const previous = siblings[siblings.findIndex(s => s.componentId === id) - 1];
    return previous?.acceptsChildren ? [previous.componentId, this.children(previous.componentId).length] : undefined;
  }

  /**
   * A design-time flag of a node (Phase 16m): `own` when the element sets it, `inherited` when an ancestor does (a
   * hidden panel hides its children, a locked one locks them), otherwise `off`.
   */
  flag(id: string, which: 'isHidden' | 'isLocked'): 'own' | 'inherited' | 'off' {
    const n = this.node(id);
    if (n?.[which]) return 'own';
    for (let p = n?.parentId === undefined ? undefined : this.node(n.parentId); p; p = p.parentId === undefined ? undefined : this.node(p.parentId)) {
      if (p[which]) return 'inherited';
    }

    return 'off';
  }

  /** Where dropping <paramref name="ids"/> on a row lands, or undefined when it cannot (onto itself or inside it). */
  drop(ids: readonly string[], targetId: string, zone: DropZone): [string, number] | undefined {
    const target = this.node(targetId);
    if (!target || ids.some(id => this.within(targetId, id))) return undefined;
    if (zone === 'into') {
      return target.acceptsChildren ? [targetId, this.children(targetId).filter(c => !ids.includes(c.componentId)).length] : undefined;
    }

    if (!target.parentId) return undefined;
    const siblings = this.children(target.parentId).filter(c => !ids.includes(c.componentId));
    const at = siblings.findIndex(s => s.componentId === targetId);
    return [target.parentId, zone === 'before' ? at : at + 1];
  }
}

/**
 * The document outline (Phase 5a, Phase 9c): the elements as a tree with icons, folding, a toolbar (expand and
 * collapse all, move up and down, promote, demote) and drag and drop of rows (before, after or into a container).
 * Clicking a row selects (Shift/Ctrl adds or removes); selecting on the surface highlights the rows.
 */
/**
 * The nodes the outline shows (Phase 15g): in a template scope the control, as the tree's root, and its template's
 * parts, as Visual Studio's Document Outline does; otherwise all of them.
 */
export function scopedNodes(nodes: readonly OutlineNode[]): OutlineNode[] {
  const scope = templateScope(nodes);
  if (!scope) return [...nodes];
  return nodes
    .filter(n => n.componentId === scope.componentId || n.templateOf === scope.componentId)
    .map(n => {
      if (n.componentId !== scope.componentId) return n;
      const { parentId: _parent, ...root } = n;
      return root;
    });
}

/** The control whose template is edited (Phase 15g), or undefined in the document. */
export function templateScope(nodes: readonly OutlineNode[]): OutlineNode | undefined {
  const id = nodes.find(n => n.templateOf !== undefined)?.templateOf;
  return id === undefined ? undefined : nodes.find(n => n.componentId === id);
}

/** What a key does in the outline: selects a row, or folds or unfolds one. */
export type OutlineKeyAction = { select: string } | { toggle: string };

/**
 * A key in the outline, as Visual Studio's Document Outline takes it: Up and Down select the row before and after,
 * Home and End the first and last; Right unfolds a folded row and selects the first child of an open one; Left folds
 * an open row and selects the parent of any other. Undefined for a key that is not the tree's, or changes nothing.
 * Without a selected row shown, a key that moves selects the first row (End: the last).
 */
export function outlineKey(rows: readonly { id: string; depth: number; hasChildren: boolean; open: boolean }[], current: string | undefined, key: string): OutlineKeyAction | undefined {
  if (rows.length === 0) return undefined;
  const at = current === undefined ? -1 : rows.findIndex(r => r.id === current);
  const to = (i: number): OutlineKeyAction | undefined => (i === at || i < 0 || i >= rows.length ? undefined : { select: rows[i]!.id });
  if (at < 0) return ['ArrowDown', 'ArrowUp', 'ArrowLeft', 'ArrowRight', 'Home'].includes(key) ? to(0) : key === 'End' ? to(rows.length - 1) : undefined;
  const row = rows[at]!;
  switch (key) {
    case 'ArrowDown': return to(at + 1);
    case 'ArrowUp': return to(at - 1);
    case 'Home': return to(0);
    case 'End': return to(rows.length - 1);
    case 'ArrowRight': return row.hasChildren ? (row.open ? to(at + 1) : { toggle: row.id }) : undefined;
    case 'ArrowLeft':
      if (row.hasChildren && row.open) return { toggle: row.id };
      for (let i = at - 1; i >= 0; i--) if (rows[i]!.depth < row.depth) return to(i);
      return undefined;
    default: return undefined;
  }
}

export class OutlinePanel {
  private tree = new OutlineTree([]);
  private selection: readonly string[] = [];
  private readonly collapsed = new Set<string>();
  private readonly buttons = new Map<string, HTMLButtonElement>();
  private dragged: string[] = [];

  constructor(private readonly host: HTMLElement, private readonly select: (ids: string[]) => void, private readonly move?: OutlineMove, private readonly flags?: OutlineFlags, private readonly remove?: (ids: string[]) => void) {
    host.setAttribute('role', 'tree');
    // The keyboard of Visual Studio's Document Outline: the arrows move the selection through the rows, Delete deletes
    // it. A click on a row leaves the focus in the tree, so the keys after it are the tree's (in a tool window there is
    // no design to take them; on the designer page the arrows would move the element instead).
    host.tabIndex = 0;
    host.addEventListener('keydown', e => this.keyDown(e));
    if (move) host.before(this.toolbar());
    const aside = host.closest<HTMLElement>('#outline');
    if (aside) resizableEdge(aside);
  }

  /** The node for a component id, if it is on the surface. */
  node(id: string): OutlineNode | undefined {
    return this.tree.node(id);
  }

  setNodes(nodes: OutlineNode[]): void {
    this.tree = new OutlineTree(nodes);
    this.render();
  }

  setSelection(ids: readonly string[]): void {
    this.selection = ids;
    // Show the selected rows: unfold their ancestors.
    let unfolded = false;
    for (const id of ids) {
      for (let p = this.tree.node(id)?.parentId; p !== undefined; p = this.tree.node(p)?.parentId) {
        if (this.collapsed.delete(p)) unfolded = true;
      }
    }

    if (unfolded) this.render();
    for (const row of this.host.querySelectorAll<HTMLElement>('.outline-row')) {
      const selected = ids.includes(row.dataset.id ?? '');
      row.setAttribute('aria-selected', String(selected));
      if (selected && row.dataset.id === ids[0]) row.scrollIntoView({ block: 'nearest' });
    }

    this.updateButtons();
  }

  private keyDown(e: KeyboardEvent): void {
    if (e.target !== this.host || e.ctrlKey || e.metaKey || e.altKey) return;
    if (e.key === 'Delete' || e.key === 'Backspace') {
      // The selection, as the designer's Delete; never the root.
      e.preventDefault();
      e.stopPropagation();
      const ids = this.selection.filter(id => this.tree.node(id)?.parentId !== undefined);
      if (ids.length > 0) this.remove?.(ids);
      return;
    }

    if (!['ArrowDown', 'ArrowUp', 'ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(e.key)) return;
    // The tree's keys are not the page's (they would scroll it) nor the design's (they would move the element).
    e.preventDefault();
    e.stopPropagation();
    const current = this.selection[this.selection.length - 1];
    const action = outlineKey(this.tree.shown(this.collapsed), current, e.key);
    if (action === undefined) return;
    if ('select' in action) {
      this.select([action.select]);
    } else {
      if (this.collapsed.has(action.toggle)) this.collapsed.delete(action.toggle);
      else this.collapsed.add(action.toggle);
      this.render();
    }
  }

  private render(): void {
    const build = (parent: string | undefined, depth: number): void => {
      for (const n of this.tree.children(parent)) {
        const hasChildren = this.tree.children(n.componentId).length > 0;
        const open = !this.collapsed.has(n.componentId);
        const row = document.createElement('div');
        row.className = 'outline-row';
        row.setAttribute('role', 'treeitem');
        row.setAttribute('aria-level', String(depth + 1));
        if (hasChildren) row.setAttribute('aria-expanded', String(open));
        row.dataset.id = n.componentId;
        // The whole name, also when the panel is narrower than the row.
        row.title = n.name ? `${n.typeName} ${n.name}` : n.typeName;
        if (n.isInherited) row.title += n.isReadOnly ? ' (inherited, private in its class: cannot be changed)' : ' (inherited)';
        row.style.paddingLeft = `${4 + depth * 14}px`;
        row.draggable = this.move !== undefined && n.parentId !== undefined && !n.isReadOnly;

        const twisty = document.createElement('span');
        twisty.className = 'outline-twisty';
        twisty.textContent = hasChildren ? (open ? '▾' : '▸') : '';
        twisty.addEventListener('click', e => {
          e.stopPropagation();
          if (!hasChildren) return;
          if (open) this.collapsed.add(n.componentId);
          else this.collapsed.delete(n.componentId);
          this.render();
        });
        row.append(twisty, icon(iconKey(n.typeName)));
        const type = document.createElement('span');
        type.className = 'outline-type';
        type.textContent = n.typeName;
        row.append(type);
        if (n.name) {
          const name = document.createElement('span');
          name.className = 'outline-name';
          name.textContent = n.name;
          row.append(' ', name);
        }

        if (n.isInherited) {
          // An element of the base class's XAML (visual inheritance).
          row.dataset.inherited = n.isReadOnly ? 'private' : 'true';
          const mark = document.createElement('span');
          mark.className = 'outline-inherited';
          mark.setAttribute('role', 'img');
          mark.setAttribute('aria-label', n.isReadOnly ? 'Inherited, cannot be changed' : 'Inherited');
          row.append(mark);
        }

        if (this.tree.flag(n.componentId, 'isHidden') !== 'off') row.dataset.hidden = 'true';
        if (this.tree.flag(n.componentId, 'isLocked') !== 'off') row.dataset.locked = 'true';
        if (this.flags && n.parentId !== undefined && !n.isReadOnly) {
          // A template's parts (Phase 15g) are built by the template, where d:IsHidden does nothing: no eye there.
          const flags = document.createElement('span');
          flags.className = 'outline-flags';
          if (n.templateOf === undefined) flags.append(this.toggle(n, 'isHidden'));
          flags.append(this.toggle(n, 'isLocked'));
          row.append(flags);
        }
        row.addEventListener('click', e => {
          const id = n.componentId;
          if (e.shiftKey || e.ctrlKey || e.metaKey) {
            this.select(this.selection.includes(id) ? this.selection.filter(s => s !== id) : [...this.selection, id]);
          } else {
            this.select([id]);
          }

          // The keys after the click are the tree's: the arrows move the selection, Delete deletes it.
          this.host.focus({ preventScroll: true });
        });
        if (this.move) this.wireDrag(row, n);
        this.host.append(row);
        if (open) build(n.componentId, depth + 1);
      }
    };

    this.host.replaceChildren();
    build(undefined, 0);
    this.host.dataset.nodes = String(this.tree.nodes.length);
    for (const row of this.host.querySelectorAll<HTMLElement>('.outline-row')) {
      row.setAttribute('aria-selected', String(this.selection.includes(row.dataset.id ?? '')));
    }

    this.updateButtons();
  }

  // ------------------------------------------------------------ eye and padlock (Phase 16m)

  // Visual Studio's Document Outline: an eye that hides the element on the surface (d:IsHidden) and a padlock that
  // locks it (d:IsLocked). Set on an ancestor, the child's toggle shows dimmed.
  private toggle(n: OutlineNode, which: 'isHidden' | 'isLocked'): HTMLButtonElement {
    const state = this.tree.flag(n.componentId, which);
    const hide = which === 'isHidden';
    const b = document.createElement('button');
    b.type = 'button';
    b.className = `outline-flag ${hide ? 'outline-eye' : 'outline-lock'}`;
    b.dataset.state = state;
    b.setAttribute('aria-pressed', String(state === 'own'));
    const label = hide
      ? state === 'own' ? `Show on the design surface (${shortcutLabel('Control+Shift+H')})` : state === 'inherited' ? 'Hidden with its parent' : `Hide on the design surface (${shortcutLabel('Control+H')})`
      : state === 'own' ? `Unlock (${shortcutLabel('Control+Shift+L')})` : state === 'inherited' ? 'Locked with its parent' : `Lock (${shortcutLabel('Control+L')})`;
    b.title = label;
    b.setAttribute('aria-label', label);
    // Drawn by CSS (a mask in the text colour), so the row's element icon stays its only SVG.
    const glyph = document.createElement('span');
    glyph.className = 'outline-flag-glyph';
    glyph.dataset.glyph = hide ? (state === 'off' ? 'eye' : 'eyeoff') : (state === 'off' ? 'unlock' : 'lock');
    glyph.setAttribute('aria-hidden', 'true');
    b.append(glyph);
    // Rows select on click and drag; the toggles do neither.
    b.draggable = false;
    b.addEventListener('pointerdown', e => e.stopPropagation());
    b.addEventListener('dragstart', e => {
      e.preventDefault();
      e.stopPropagation();
    });
    b.addEventListener('click', e => {
      e.stopPropagation();
      this.flags!([n.componentId], { [which]: state !== 'own' });
    });
    return b;
  }

  // ------------------------------------------------------------ drag and drop of rows

  private wireDrag(row: HTMLElement, n: OutlineNode): void {
    row.addEventListener('dragstart', e => {
      this.dragged = this.selection.includes(n.componentId) ? this.selection.filter(id => this.tree.node(id)?.parentId !== undefined) : [n.componentId];
      e.dataTransfer?.setData(ROW_MIME, this.dragged.join(' '));
      if (e.dataTransfer) e.dataTransfer.effectAllowed = 'move';
    });
    row.addEventListener('dragend', () => {
      this.dragged = [];
      this.clearDropMarks();
    });
    row.addEventListener('dragover', e => {
      if (!e.dataTransfer?.types.includes(ROW_MIME)) return;
      const zone = this.zone(row, n, e.clientY);
      if (!zone) return;
      e.preventDefault();
      e.dataTransfer.dropEffect = 'move';
      this.clearDropMarks();
      row.dataset.drop = zone;
    });
    row.addEventListener('dragleave', () => delete row.dataset.drop);
    row.addEventListener('drop', e => {
      const ids = (e.dataTransfer?.getData(ROW_MIME) ?? '').split(' ').filter(Boolean);
      const zone = this.zone(row, n, e.clientY, ids);
      this.clearDropMarks();
      if (!zone) return;
      e.preventDefault();
      const target = this.tree.drop(ids, n.componentId, zone);
      if (target) this.move!(ids, target[0], target[1]);
    });
  }

  // The top quarter drops before the row, the bottom quarter after it, the middle into it (when it takes children).
  private zone(row: HTMLElement, n: OutlineNode, clientY: number, ids: readonly string[] = this.dragged): DropZone | undefined {
    const r = row.getBoundingClientRect();
    const f = (clientY - r.top) / Math.max(1, r.height);
    const preferred: DropZone[] = f < 0.25 ? ['before'] : f > 0.75 ? ['after'] : ['into', f < 0.5 ? 'before' : 'after'];
    return preferred.find(z => this.tree.drop(ids.length > 0 ? ids : [''], n.componentId, z) !== undefined);
  }

  private clearDropMarks(): void {
    for (const r of this.host.querySelectorAll<HTMLElement>('.outline-row[data-drop]')) delete r.dataset.drop;
  }

  // ------------------------------------------------------------ toolbar

  private toolbar(): HTMLElement {
    const bar = document.createElement('div');
    bar.className = 'outline-toolbar';
    bar.setAttribute('role', 'toolbar');
    bar.setAttribute('aria-label', 'Document outline');
    const add = (id: string, label: string, glyph: string, run: () => void): void => {
      const b = document.createElement('button');
      b.type = 'button';
      b.id = `outline-${id}`;
      b.className = 'outline-tool';
      b.title = label;
      b.setAttribute('aria-label', label);
      b.append(toolIcon(glyph));
      b.addEventListener('click', run);
      this.buttons.set(id, b);
      bar.append(b);
    };
    add('expand', 'Expand all', 'expandall', () => {
      this.collapsed.clear();
      this.render();
    });
    add('collapse', 'Collapse all', 'collapseall', () => {
      for (const n of this.tree.nodes) if (n.parentId !== undefined && this.tree.children(n.componentId).length > 0) this.collapsed.add(n.componentId);
      this.render();
    });
    add('up', 'Move up', 'up', () => this.run(id => this.tree.step(id, -1)));
    add('down', 'Move down', 'down', () => this.run(id => this.tree.step(id, 1)));
    add('promote', 'Promote (out of the parent)', 'promote', () => this.run(id => this.tree.promote(id)));
    add('demote', 'Demote (into the previous sibling)', 'demote', () => this.run(id => this.tree.demote(id)));
    return bar;
  }

  private run(where: (id: string) => [string, number] | undefined): void {
    const id = this.selection[0];
    const target = id === undefined ? undefined : where(id);
    if (id !== undefined && target) this.move!([id], target[0], target[1]);
  }

  private updateButtons(): void {
    const id = this.selection[0];
    const enable = (key: string, on: boolean): void => {
      const b = this.buttons.get(key);
      if (b) b.disabled = !on;
    };
    enable('up', id !== undefined && this.tree.step(id, -1) !== undefined);
    enable('down', id !== undefined && this.tree.step(id, 1) !== undefined);
    enable('promote', id !== undefined && this.tree.promote(id) !== undefined);
    enable('demote', id !== undefined && this.tree.demote(id) !== undefined);
  }
}

const OUTLINE_WIDTH_KEY = 'designer.outlineWidth';

/**
 * The outline's left edge widens it, as Visual Studio's Document Outline is resized, so long names are not
 * cut. The width is kept per user. Not in a panel page, where the IDE's tool window has the size.
 */
function resizableEdge(aside: HTMLElement): void {
  const clamp = (w: number): number => Math.max(140, Math.min(600, Math.round(w)));
  const onEdge = (e: PointerEvent): boolean => !document.body.hasAttribute('data-panel') && e.clientX - aside.getBoundingClientRect().left <= 5;
  try {
    const saved = Number(localStorage.getItem(OUTLINE_WIDTH_KEY));
    if (saved > 0) aside.style.width = `${clamp(saved)}px`;
  } catch { /* no storage: the default width */ }
  let resizing: { pointer: number; x: number; width: number } | undefined;
  aside.addEventListener('pointerdown', e => {
    if (e.button !== 0 || !onEdge(e)) return;
    e.preventDefault();
    e.stopPropagation();
    aside.setPointerCapture(e.pointerId);
    resizing = { pointer: e.pointerId, x: e.clientX, width: aside.getBoundingClientRect().width };
  }, true);
  aside.addEventListener('pointermove', e => {
    if (resizing?.pointer === e.pointerId) {
      aside.style.width = `${clamp(resizing.width + resizing.x - e.clientX)}px`;
    } else {
      aside.classList.toggle('outline-edge', onEdge(e));
    }
  });
  const end = (e: PointerEvent): void => {
    if (resizing?.pointer !== e.pointerId) return;
    resizing = undefined;
    try { localStorage.setItem(OUTLINE_WIDTH_KEY, String(aside.getBoundingClientRect().width)); } catch { /* not kept */ }
  };
  aside.addEventListener('pointerup', end);
  aside.addEventListener('pointercancel', end);
  aside.addEventListener('pointerleave', () => { if (!resizing) aside.classList.remove('outline-edge'); });
}
