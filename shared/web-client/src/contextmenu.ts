// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { ContextMenuItem, OutlineNode } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';

/** One entry of a menu: a command, a submenu or a separator. */
export interface MenuEntry {
  /** The command id (for example `align:left`); empty for separators and submenus. */
  command: string;
  label: string;
  shortcut?: string;
  disabled?: boolean;
  /** Set for a choice among options: shown with a check mark when true. */
  checked?: boolean;
  submenu?: MenuEntry[];
  separator?: boolean;
}

/** What the surface's context menu needs to know. */
export interface MenuContext {
  /** The selection, the primary element first. */
  selection: readonly string[];
  nodes: readonly OutlineNode[];
  /** Whether something was copied (Paste is enabled). */
  canPaste: boolean;
  /** Whether the toolbar's properties panel exists. */
  hasProperties: boolean;
  /**
   * Set in a panel page (the IDE's Outline tool window; Phase 16m): the commands that need the designer page (View
   * Source, Edit Style and Edit Template, which open dialogs or the template scope there) are disabled.
   */
  panel?: boolean;
  /**
   * The entries of the selection's context menu providers (`contextMenu/items`; Phase 16r). Built-in entries (Edit
   * Additional Templates) take their place among the designer's own commands; the others follow under a separator.
   */
  extensions?: readonly ContextMenuItem[];
  /**
   * The elements under the pointer where the menu was asked for, topmost first (Phase 16l): the Select submenu lists
   * them. Empty or missing (the keyboard's menu key, the outline) disables it.
   */
  underPointer?: readonly string[];
}

/** The most cells the Grid Layout submenu lists. */
const MAX_CELLS = 64;

const ROOT_ID = 'e0';

/** Group Into's containers (the server's `DesignCommands.GroupContainers`); the single-child ones take one element. */
export const GROUP_CONTAINERS: readonly { type: string; singleChild: boolean }[] = [
  { type: 'Border', singleChild: true },
  { type: 'Canvas', singleChild: false },
  { type: 'DockPanel', singleChild: false },
  { type: 'Grid', singleChild: false },
  { type: 'ScrollViewer', singleChild: true },
  { type: 'StackPanel', singleChild: false },
  { type: 'UniformGrid', singleChild: false },
  { type: 'Viewbox', singleChild: true },
  { type: 'WrapPanel', singleChild: false },
];

const separator: MenuEntry = { command: '', label: '', separator: true };

/**
 * The surface's context menu: clipboard, Select Parent, Order, Align, Make Same Size,
 * Layout, Group Into, Ungroup, Properties and View Source. Commands that cannot apply to the selection are disabled
 * rather than hidden, as in Visual Studio.
 */
export function surfaceMenu(ctx: MenuContext): MenuEntry[] {
  const byId = new Map(ctx.nodes.map(n => [n.componentId, n]));
  const selection = ctx.selection.filter(id => byId.has(id));
  const any = selection.length > 0;
  const hasRoot = selection.includes(ROOT_ID);
  const parents = new Set(selection.map(id => byId.get(id)?.parentId));
  const siblings = any && !hasRoot && parents.size === 1;
  const several = selection.length >= 2 && !hasRoot;
  const primary = selection[0] !== undefined ? byId.get(selection[0]) : undefined;
  const children = primary ? ctx.nodes.filter(n => n.parentId === primary.componentId).length : 0;
  const canUngroup = selection.length === 1 && !hasRoot && primary !== undefined && primary.acceptsChildren && children > 0;
  const editable = any && !hasRoot;
  // The locked elements of the selection (Phase 16m): it or an ancestor sets d:IsLocked.
  const lockedIds = selection.filter(id => {
    for (let n = byId.get(id); n; n = n.parentId === undefined ? undefined : byId.get(n.parentId)) if (n.isLocked) return true;
    return byId.get(id)?.isReadOnly === true;
  });
  // Commands that move, resize, remove or regroup elements are disabled for a locked selection; Copy and Select stay.
  const locked = lockedIds.length > 0;
  // The base class places its elements (visual inheritance): they cannot be removed, copied or regrouped here.
  const inherited = selection.some(id => byId.get(id)?.isInherited);
  const grid = siblings && !locked && primary?.parentId !== undefined ? byId.get(primary.parentId) : undefined;
  const panel = ctx.panel === true;

  return [
    { command: 'cut', label: 'Cut', shortcut: 'Ctrl+X', disabled: !editable || locked || inherited },
    { command: 'copy', label: 'Copy', shortcut: 'Ctrl+C', disabled: !editable || inherited },
    { command: 'paste', label: 'Paste', shortcut: 'Ctrl+V', disabled: !ctx.canPaste },
    { command: 'delete', label: 'Delete', shortcut: 'Del', disabled: !editable || locked || inherited },
    separator,
    { command: 'selectParent', label: 'Select Parent', shortcut: 'Esc', disabled: !primary || primary.parentId === undefined },
    { command: 'selectAll', label: 'Select All', shortcut: 'Ctrl+A' },
    selectUnder(ctx.underPointer ?? [], byId, selection[0]),
    separator,
    {
      command: '', label: 'Order', disabled: !siblings || locked || inherited, submenu: [
        { command: 'order:front', label: 'Bring to Front', shortcut: 'Ctrl+Shift+]' },
        { command: 'order:forward', label: 'Bring Forward', shortcut: 'Ctrl+]' },
        { command: 'order:backward', label: 'Send Backward', shortcut: 'Ctrl+[' },
        { command: 'order:back', label: 'Send to Back', shortcut: 'Ctrl+Shift+[' },
      ],
    },
    {
      command: '', label: 'Align', disabled: !several || locked, submenu: [
        { command: 'align:left', label: 'Lefts' },
        { command: 'align:center', label: 'Centers' },
        { command: 'align:right', label: 'Rights' },
        separator,
        { command: 'align:top', label: 'Tops' },
        { command: 'align:middle', label: 'Middles' },
        { command: 'align:bottom', label: 'Bottoms' },
      ],
    },
    {
      command: '', label: 'Make Same Size', disabled: !several || locked, submenu: [
        { command: 'size:width', label: 'Width' },
        { command: 'size:height', label: 'Height' },
        { command: 'size:both', label: 'Both' },
      ],
    },
    {
      command: '', label: 'Layout', disabled: !any || locked, submenu: [
        { command: 'reset:all', label: 'Reset All', disabled: hasRoot },
        separator,
        { command: 'reset:margin', label: 'Reset Margin' },
        { command: 'reset:alignment', label: 'Reset Alignment' },
        { command: 'reset:size', label: 'Reset Size' },
      ],
    },
    gridLayout(grid, primary),
    {
      command: '', label: 'Group Into', disabled: !siblings || locked || inherited, submenu: GROUP_CONTAINERS.map(c => ({
        command: `group:${c.type}`,
        label: c.type,
        disabled: c.singleChild && selection.length > 1,
      })),
    },
    { command: 'ungroup', label: 'Ungroup', disabled: !canUngroup || locked || inherited },
    separator,
    // F2 (Phase 16l): the server says whether the element's content is plain text (and refuses with a message if not).
    { command: 'editText', label: 'Edit Text', shortcut: 'F2', disabled: selection.length !== 1 || hasRoot || locked || panel },
    {
      command: '', label: 'Edit Style', disabled: selection.length !== 1 || panel, submenu: [
        { command: 'resource:styleCopy', label: 'Edit a Copy…' },
        { command: 'resource:styleEmpty', label: 'Create Empty…' },
      ],
    },
    {
      command: '', label: 'Edit Template', disabled: selection.length !== 1 || primary?.isControl !== true || panel, submenu: [
        { command: 'template:edit', label: 'Edit Current' },
        { command: 'resource:templateCopy', label: 'Edit a Copy…' },
        { command: 'resource:templateEmpty', label: 'Create Empty…' },
      ],
    },
    ...builtInEntries(ctx.extensions ?? [], panel),
    separator,
    { command: 'properties', label: 'Properties', shortcut: 'F4', disabled: !ctx.hasProperties },
    { command: 'viewCode', label: 'View Code', shortcut: 'F7', disabled: panel },
    { command: 'viewSource', label: 'View Source', shortcut: 'Shift+F7', disabled: panel },
    ...extensionEntries(ctx.extensions ?? []),
  ];
}

/** The command of an extension's context menu entry: `ext:<id>`, run with `contextMenu/run` (Phase 16r). */
export function extensionCommand(id: string): string {
  return `ext:${id}`;
}

/** Reads an extension entry's id from its command, or undefined for other commands. */
export function parseExtensionCommand(command: string): string | undefined {
  return command.startsWith('ext:') ? command.slice('ext:'.length) : undefined;
}

/**
 * The entries of the context menu providers for a selection (Phase 16r), or none when there is no selection or the
 * server cannot say (the menu opens without them).
 */
export async function menuExtensions(connection: DesignerConnection, documentId: number, selection: readonly string[]): Promise<ContextMenuItem[]> {
  if (selection.length === 0) return [];
  try {
    return (await connection.request('contextMenu/items', { documentId, componentIds: [...selection] })).items;
  } catch {
    return [];
  }
}

// The flat list of entries (a submenu's entries name it as parent) as a menu: a designer command runs as such, any
// other leaf as `ext:<id>`.
function menuTree(items: readonly ContextMenuItem[], top: (item: ContextMenuItem) => boolean, disableAll: boolean): MenuEntry[] {
  const entry = (item: ContextMenuItem): MenuEntry => {
    const children = items.filter(c => c.parentId === item.id);
    return {
      command: children.length > 0 ? '' : item.command ?? extensionCommand(item.id),
      label: item.title,
      ...(disableAll || !item.enabled ? { disabled: true } : {}),
      ...(item.checked !== undefined && item.checked !== null ? { checked: item.checked } : {}),
      ...(children.length > 0 ? { submenu: children.map(entry) } : {}),
    };
  };
  return items.filter(i => (i.parentId === undefined || i.parentId === null) && top(i)).map(entry);
}

/**
 * The built-in providers' entries, after Edit Template: Edit Additional Templates (Phase 16q, on the provider mechanism
 * since 16r). Without one (nothing selected, an element that is not a FrameworkElement, a server that cannot say),
 * the submenu is shown disabled; a panel page cannot show its dialogs, so it is disabled there too.
 */
function builtInEntries(items: readonly ContextMenuItem[], panel: boolean): MenuEntry[] {
  const entries = menuTree(items, i => i.builtIn === true, panel);
  return entries.length > 0 ? entries : [{ command: '', label: 'Edit Additional Templates', disabled: true, submenu: [] }];
}

/** The entries of design assemblies' providers, at the end under a separator (Phase 16r). */
function extensionEntries(items: readonly ContextMenuItem[]): MenuEntry[] {
  const entries = menuTree(items, i => i.builtIn !== true, false);
  return entries.length > 0 ? [separator, ...entries] : [];
}

/** The label of an element in menus: its name and type, as the outline shows it. */
function elementLabel(node: OutlineNode): string {
  return node.name ? `${node.name} (${node.typeName})` : node.typeName;
}

/**
 * The Select submenu (Phase 16l): every element under the pointer, topmost first, the selected one checked, as Visual
 * Studio's context menu lists them ("Set Current Selection").
 */
function selectUnder(stack: readonly string[], byId: ReadonlyMap<string, OutlineNode>, primary: string | undefined): MenuEntry {
  const nodes = stack.map(id => byId.get(id)).filter((n): n is OutlineNode => n !== undefined);
  return {
    command: '', label: 'Select', disabled: nodes.length === 0, submenu: nodes.map(n => ({
      command: `select:${n.componentId}`,
      label: elementLabel(n),
      checked: n.componentId === primary,
    })),
  };
}

/** Visual Studio's names for the template properties of Edit Additional Templates (Phase 16q). */
export const ADDITIONAL_TEMPLATE_LABELS: Readonly<Record<string, string>> = {
  ItemTemplate: 'Edit Generated Items (ItemTemplate)',
  ItemContainerStyle: 'Edit Generated Item Container (ItemContainerStyle)',
  ItemsPanel: 'Edit Layout of Items (ItemsPanel)',
  ContentTemplate: 'Edit Displayed Content (ContentTemplate)',
  HeaderTemplate: 'Edit Header (HeaderTemplate)',
};

/** The command of an Edit Additional Templates item: `additional:<property>:<current|copy|empty>` (Phase 16q). */
export function additionalCommand(property: string, action: 'current' | 'copy' | 'empty'): string {
  return `additional:${property}:${action}`;
}

/** Reads an Edit Additional Templates command, or undefined for other commands. */
export function parseAdditionalCommand(command: string): { property: string; action: 'current' | 'copy' | 'empty' } | undefined {
  const m = /^additional:(\w+):(current|copy|empty)$/.exec(command);
  return m ? { property: m[1]!, action: m[2] as 'current' | 'copy' | 'empty' } : undefined;
}

/** The command that moves the selection to a Grid cell (the Grid Layout submenu; Phase 16m). */
export function cellCommand(row: number, column: number): string {
  return `cell:${row}:${column}`;
}

/**
 * Visual Studio's Grid Layout submenu (Phase 16m), for children of one Grid: Move to Row and Column lists the Grid's
 * cells (`cell:<row>:<column>`), the primary element's cell checked. Disabled outside a Grid.
 */
function gridLayout(grid: OutlineNode | undefined, primary: OutlineNode | undefined): MenuEntry {
  const rows = grid?.rowSizes === undefined ? 0 : Math.max(1, grid.rowSizes.length);
  const columns = grid?.columnSizes === undefined ? 0 : Math.max(1, grid.columnSizes.length);
  const cell = primary?.gridCell;
  const cells: MenuEntry[] = [];
  for (let r = 0; r < rows; r++) {
    for (let c = 0; c < columns && cells.length < MAX_CELLS; c++) {
      cells.push({ command: cellCommand(r, c), label: `Row ${r}, Column ${c}`, checked: cell?.row === r && cell.column === c });
    }
  }

  return {
    command: '', label: 'Grid Layout', disabled: cells.length === 0, submenu: [
      { command: '', label: 'Move to Row and Column', submenu: cells },
    ],
  };
}

/** The parent of the primary element (Select Parent, Esc), or undefined at the root. */
export function parentOf(nodes: readonly OutlineNode[], id: string | undefined): string | undefined {
  return id === undefined ? undefined : nodes.find(n => n.componentId === id)?.parentId;
}

/**
 * The elements a marquee selects: those inside the rectangle (design units) that lie within the container where it
 * started, without the container itself and keeping only the outermost (a child of a selected element is not added).
 */
export function marqueeSelection(nodes: readonly OutlineNode[], containerId: string, rect: { x: number; y: number; width: number; height: number }): string[] {
  const byId = new Map(nodes.map(n => [n.componentId, n]));
  const inside = (id: string | undefined, ancestor: string): boolean => {
    for (let p = id; p !== undefined; p = byId.get(p)?.parentId) if (p === ancestor) return true;
    return false;
  };

  const hits = nodes.filter(n => {
    const b = n.bounds;
    if (!b || n.componentId === containerId || !inside(n.parentId, containerId)) return false;
    return b.x >= rect.x && b.y >= rect.y && b.x + b.width <= rect.x + rect.width && b.y + b.height <= rect.y + rect.height;
  }).map(n => n.componentId);
  return hits.filter(id => !hits.some(other => other !== id && inside(byId.get(id)?.parentId, other)));
}

/** Content containers whose empty area starts a marquee like a panel's: they hold elements but take no drop. */
const CONTENT_CONTAINERS = new Set(['GroupBox', 'Border', 'TabItem', 'TabControl', 'Expander', 'ScrollViewer', 'Viewbox', 'ContentControl', 'HeaderedContentControl', 'UserControl', 'Window', 'Page', 'Frame']);

/**
 * Whether a point on a content container (a GroupBox, a Border, a TabItem...) falls on its empty area: none of the
 * elements inside it covers the point. A drag from there draws a marquee inside it instead of moving it.
 */
export function emptyContentArea(nodes: readonly OutlineNode[], containerId: string, point: { x: number; y: number }): boolean {
  const node = nodes.find(n => n.componentId === containerId);
  if (!node || !CONTENT_CONTAINERS.has(node.typeName.slice(node.typeName.lastIndexOf('.') + 1))) return false;
  const children = nodes.filter(n => n.parentId === containerId && n.bounds && n.templateOf === undefined);
  if (children.length === 0) return false;
  return !children.some(c => {
    const b = c.bounds!;
    return point.x >= b.x && point.y >= b.y && point.x < b.x + b.width && point.y < b.y + b.height;
  });
}

/**
 * A context menu with submenus, drawn in the page (it is not the browser's own menu). Keyboard: Up and Down move,
 * Right and Enter open a submenu, Left closes it, Enter runs a command, Escape closes the menu.
 */
export class ContextMenu {
  private readonly root: HTMLElement;
  private onCommand: ((command: string) => void) | undefined;
  private readonly close = (e: Event): void => {
    if (!this.root.contains(e.target as Node)) this.hide();
  };

  // Escape closes the menu wherever the focus is, and goes no further (it would select the parent on the surface).
  private readonly escape = (e: KeyboardEvent): void => {
    if (e.key !== 'Escape') return;
    e.preventDefault();
    e.stopImmediatePropagation();
    this.hide();
  };

  constructor(host: HTMLElement = document.body) {
    this.root = document.createElement('div');
    this.root.className = 'context-menu-layer';
    this.root.hidden = true;
    host.append(this.root);
  }

  get isOpen(): boolean {
    return !this.root.hidden;
  }

  /** Shows the menu at a page position (CSS pixels) and calls back with the chosen command. */
  open(entries: MenuEntry[], x: number, y: number, onCommand: (command: string) => void): void {
    this.hide();
    this.onCommand = onCommand;
    this.root.hidden = false;
    const menu = this.build(entries, 0);
    this.root.append(menu);
    this.place(menu, x, y);
    (menu.querySelector<HTMLElement>('.context-menu-item:not([aria-disabled="true"])') ?? menu).focus();
    window.addEventListener('keydown', this.escape, true);
    setTimeout(() => {
      document.addEventListener('pointerdown', this.close, true);
      window.addEventListener('blur', this.close);
      window.addEventListener('resize', this.close);
    });
  }

  hide(): void {
    if (this.root.hidden) return;
    this.root.hidden = true;
    this.root.replaceChildren();
    window.removeEventListener('keydown', this.escape, true);
    document.removeEventListener('pointerdown', this.close, true);
    window.removeEventListener('blur', this.close);
    window.removeEventListener('resize', this.close);
  }

  private build(entries: MenuEntry[], depth: number): HTMLElement {
    const menu = document.createElement('div');
    menu.className = 'context-menu';
    menu.setAttribute('role', 'menu');
    menu.dataset.depth = String(depth);
    menu.tabIndex = -1;
    for (const entry of entries) {
      if (entry.separator) {
        const line = document.createElement('div');
        line.className = 'context-menu-separator';
        line.setAttribute('role', 'separator');
        menu.append(line);
        continue;
      }

      const item = document.createElement('div');
      item.className = 'context-menu-item';
      item.setAttribute('role', entry.checked === undefined ? 'menuitem' : 'menuitemradio');
      if (entry.checked !== undefined) item.setAttribute('aria-checked', String(entry.checked));
      item.tabIndex = -1;
      if (entry.command) item.dataset.command = entry.command;
      if (entry.disabled) item.setAttribute('aria-disabled', 'true');
      const label = document.createElement('span');
      label.className = 'context-menu-label';
      label.textContent = entry.label;
      const hint = document.createElement('span');
      hint.className = 'context-menu-shortcut';
      hint.textContent = entry.submenu ? '›' : shortcutLabel(entry.shortcut ?? '');
      item.append(label, hint);
      if (entry.submenu) {
        item.setAttribute('aria-haspopup', 'menu');
        item.setAttribute('aria-expanded', 'false');
      }

      item.addEventListener('pointerenter', () => {
        item.focus();
        this.closeSubmenus(depth);
        if (entry.submenu && !entry.disabled) this.openSubmenu(item, entry.submenu, depth);
      });
      item.addEventListener('click', e => {
        e.stopPropagation();
        this.activate(item, entry, depth);
      });
      item.addEventListener('keydown', e => this.key(e, item, entry, depth));
      menu.append(item);
    }

    return menu;
  }

  private activate(item: HTMLElement, entry: MenuEntry, depth: number): void {
    if (entry.disabled) return;
    if (entry.submenu) {
      this.openSubmenu(item, entry.submenu, depth);
      (this.root.querySelector<HTMLElement>(`.context-menu[data-depth="${depth + 1}"] .context-menu-item:not([aria-disabled="true"])`))?.focus();
      return;
    }

    const callback = this.onCommand;
    this.hide();
    callback?.(entry.command);
  }

  private key(e: KeyboardEvent, item: HTMLElement, entry: MenuEntry, depth: number): void {
    e.stopPropagation();
    const items = [...(item.parentElement?.querySelectorAll<HTMLElement>(':scope > .context-menu-item') ?? [])];
    const at = items.indexOf(item);
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      const step = e.key === 'ArrowDown' ? 1 : -1;
      for (let i = 1; i <= items.length; i++) {
        const next = items[(at + step * i + items.length) % items.length]!;
        if (next.getAttribute('aria-disabled') !== 'true') {
          next.focus();
          break;
        }
      }
    } else if (e.key === 'Enter' || e.key === ' ' || (e.key === 'ArrowRight' && entry.submenu)) {
      e.preventDefault();
      this.activate(item, entry, depth);
    } else if (e.key === 'ArrowLeft' && depth > 0) {
      e.preventDefault();
      this.closeSubmenus(depth - 1);
      this.root.querySelector<HTMLElement>(`.context-menu[data-depth="${depth - 1}"] [aria-expanded="true"]`)?.focus();
    } else if (e.key === 'Escape') {
      e.preventDefault();
      this.hide();
    }
  }

  private openSubmenu(item: HTMLElement, entries: MenuEntry[], depth: number): void {
    this.closeSubmenus(depth);
    item.setAttribute('aria-expanded', 'true');
    const sub = this.build(entries, depth + 1);
    this.root.append(sub);
    const r = item.getBoundingClientRect();
    this.place(sub, r.right - 2, r.top - 4, r.left + 2);
  }

  private closeSubmenus(depth: number): void {
    for (const m of [...this.root.querySelectorAll<HTMLElement>('.context-menu')]) {
      if (Number(m.dataset.depth) > depth) m.remove();
    }

    for (const open of [...this.root.querySelectorAll<HTMLElement>(`.context-menu[data-depth="${depth}"] [aria-expanded="true"]`)]) {
      open.setAttribute('aria-expanded', 'false');
    }
  }

  // Keeps a menu inside the window: flips to the left of `leftEdge` (a submenu) or shifts it in.
  private place(menu: HTMLElement, x: number, y: number, leftEdge?: number): void {
    menu.style.left = `${x}px`;
    menu.style.top = `${y}px`;
    const r = menu.getBoundingClientRect();
    if (r.right > window.innerWidth) menu.style.left = `${Math.max(0, (leftEdge ?? window.innerWidth) - r.width)}px`;
    if (r.bottom > window.innerHeight) menu.style.top = `${Math.max(0, window.innerHeight - r.height)}px`;
  }
}

/** Whether the page runs on macOS, where Command takes Ctrl's place in the shortcuts. */
export function onMac(): boolean {
  const nav = navigator as Navigator & { userAgentData?: { platform?: string } };
  return /mac/i.test(nav.userAgentData?.platform ?? nav.platform ?? '');
}

/**
 * A shortcut as the OS writes it: on macOS Ctrl+ is Command (the designer takes either) and Shift and Alt
 * are their symbols; Control+ stays the Control key there (Ctrl+H/L of the outline, since Command+H hides the IDE).
 */
export function shortcutLabel(shortcut: string, mac = onMac()): string {
  if (!mac) return shortcut.replace(/^Control\+/, 'Ctrl+');
  return shortcut
    .replace(/^Control\+/, '\u2303')
    .replace(/Ctrl\+/g, '\u2318')
    .replace(/Shift\+/g, '\u21E7')
    .replace(/Alt\+/g, '\u2325');
}
