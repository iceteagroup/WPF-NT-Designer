// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { OutlineNode, Rect, ToolboxChoice, ToolboxItem } from '../../protocol-ts/src/protocol';
import { askChooseItems, type ChooseChanges } from './chooseitems';
import type { DesignerConnection } from './connection';
import { ContextMenu } from './contextmenu';
import { onHostChooseToolboxItems, postToHost } from './host';
import { icon, iconKey, toolIcon } from './icons';

/** The MIME type of a toolbox item dragged with HTML drag and drop (between the toolbox panel and the surface). */
export const TOOLBOX_MIME = 'application/x-wpfnt-toolbox-item';

export interface ToolboxOptions {
  /** Pointer drag inside the designer page (live preview with snapping). */
  pointerDown?(e: PointerEvent, button: HTMLElement, item: ToolboxItem): void;
  /** A click (or Enter) adds the item, for toolboxes outside the designer page. */
  activate?(item: ToolboxItem): void;
  /** A double-click or Enter adds the item to the selected container (the designer page's own toolbox). */
  add?(item: ToolboxItem): void;
  /** HTML drag and drop of items, so a separate toolbox (an IDE tool window) can drop onto the surface. */
  draggable?: boolean;
  /** Called when an item starts an HTML drag (hosts that carry the drop themselves, see `hostPassesDrags`). */
  dragStarted?(item: ToolboxItem): void;
  /** Called when an item's HTML drag ends, with the point of the screen where it ended (VS Code, see `hostPassesDrags`). */
  dragEnded?(item: ToolboxItem, screenX: number, screenY: number): void;
  /** Reads the items again (the toolbar's Refresh), e.g. after the project was rebuilt. */
  refresh?(): Promise<readonly ToolboxItem[]>;
  /** Choose Items (Phase 16o): what can be chosen, and applying the changes (`toolbox/choose`). Needs `refresh`. */
  choose?: {
    list(): Promise<readonly ToolboxChoice[]>;
    apply(add: string[], remove: string[]): Promise<void>;
  };
}

/** Panels whose children follow one another: a control added to them goes after the last child. */
const FLOW_PANELS = new Set(['StackPanel', 'VirtualizingStackPanel', 'WrapPanel', 'UniformGrid', 'ToolBar', 'StatusBar', 'Menu', 'ToolBarTray']);

/**
 * Where a toolbox item added without a drop point goes (a double-click or Enter on the item, the IDE toolbox's click):
 * into the selected element when it takes children, else into the nearest container around it,
 * else into the root; at the container's top-left, or after the last child of a flow panel. Each candidate is tried in
 * turn (the server has the last word on what takes a child). Coordinates are the root's, as the outline's bounds.
 */
export function addTargets(selection: readonly string[], nodes: readonly OutlineNode[], rootId = 'e0'): { parentId: string; bounds: Rect }[] {
  const byId = new Map(nodes.map(n => [n.componentId, n]));
  const chain: OutlineNode[] = [];
  for (let n = selection[0] === undefined ? undefined : byId.get(selection[0]); n; n = n.parentId === undefined ? undefined : byId.get(n.parentId)) {
    if (n.acceptsChildren && !n.isLocked) chain.push(n);
  }
  const root = byId.get(rootId);
  if (root && !chain.includes(root)) chain.push(root);
  const targets = chain.map(n => {
    const b = n.bounds ?? { x: 0, y: 0, width: 0, height: 0 };
    const flow = FLOW_PANELS.has(n.typeName);
    const inset = Math.min(8, b.width / 4, b.height / 4);
    return {
      parentId: n.componentId,
      bounds: flow
        ? { x: Math.round(b.x + Math.max(0, b.width - 2)), y: Math.round(b.y + Math.max(0, b.height - 2)), width: 0, height: 0 }
        : { x: Math.round(b.x + inset), y: Math.round(b.y + inset), width: 0, height: 0 },
    };
  });
  return targets.length > 0 ? targets : [{ parentId: rootId, bounds: { x: 0, y: 0, width: 0, height: 0 } }];
}

/** Adds a toolbox item without a drop point (see `addTargets`); throws the last refusal when no container took it. */
export async function addToSelection(connection: DesignerConnection, documentId: number, itemId: string, selection: readonly string[], nodes: readonly OutlineNode[]): Promise<void> {
  let failure: unknown;
  for (const target of addTargets(selection, nodes)) {
    try {
      await connection.request('component/add', { documentId, toolboxItemId: itemId, parentId: target.parentId, bounds: target.bounds });
      return;
    } catch (e) {
      failure = e;
    }
  }

  throw failure instanceof Error ? failure : new Error(String(failure));
}

/** Choose Items through a document's `toolbox/choose` (the choice is the project's, kept by the server). */
export function chooser(connection: DesignerConnection, documentId: number): NonNullable<ToolboxOptions['choose']> {
  return {
    list: async () => (await connection.request('toolbox/choose', { documentId })).controls,
    apply: async (add, remove) => {
      await connection.request('toolbox/choose', { documentId, add, remove });
    },
  };
}

/** The steps of Choose Items, so they can run (and fail) without a page. */
export interface ChooseItemsSteps {
  list(): Promise<readonly ToolboxChoice[]>;
  ask(controls: readonly ToolboxChoice[]): Promise<ChooseChanges | undefined>;
  apply(add: string[], remove: string[]): Promise<void>;
  refresh(): Promise<void>;
  /** The dialog is about to open with this many controls. */
  opened(count: number): void;
  /** A step failed (the server refused or could not save the choice): what to tell the user. */
  failed(message: string): void;
}

/**
 * Choose Items, one at a time: list, ask, apply the changes and read the toolbox again. A request while one is
 * running (the menu and the host's command again, while the dialog is open) is ignored, and a failure is reported
 * through `failed`, never left as an unhandled rejection.
 */
export function chooseItemsRunner(steps: ChooseItemsSteps): () => Promise<void> {
  let running = false;
  return async () => {
    if (running) return;
    running = true;
    try {
      const controls = await steps.list();
      steps.opened(controls.length);
      const changes = await steps.ask(controls);
      if (!changes || (changes.add.length === 0 && changes.remove.length === 0)) return;
      await steps.apply(changes.add, changes.remove);
      await steps.refresh();
    } catch (e) {
      steps.failed(`Choose Items failed: ${e instanceof Error ? e.message : String(e)}`);
    } finally {
      running = false;
    }
  };
}

/** How the toolbox shows its items: icons with names (a list) or icons only (a grid of tiles). */
export type ToolboxViewMode = 'names' | 'icons';

const VIEW_KEY = 'wpfnt-designer.toolbox.view';

/** The tooltip of an item: its name and description, then where it comes from (type, assembly and version, source). */
export function toolboxTooltip(item: ToolboxItem): string {
  const lines = [item.displayName];
  if (item.description) lines.push(item.description);
  const origin: string[] = [];
  if (item.typeName) origin.push(`Type: ${item.typeName}`);
  if (item.assemblyName) origin.push(`Assembly: ${item.assemblyName}${item.assemblyVersion ? ` ${item.assemblyVersion}` : ''}`);
  if (item.source) origin.push(`Source: ${item.source}`);
  if (origin.length > 0) lines.push('', ...origin);
  return lines.join('\n');
}

function storedView(): ToolboxViewMode {
  try {
    return localStorage.getItem(VIEW_KEY) === 'icons' ? 'icons' : 'names';
  } catch {
    return 'names';
  }
}

/**
 * The toolbox (Phase 9c): a toolbar (filter box, names or icons only, refresh), categories that fold, and items
 * with an icon, a name and a tooltip saying where they come from. Used by the designer page and by the toolbox
 * panel page.
 */
export class ToolboxView {
  private items: readonly ToolboxItem[] = [];
  private readonly filter: HTMLInputElement;
  private readonly list: HTMLElement;
  private readonly collapsed = new Set<string>();
  private readonly names: HTMLButtonElement;
  private readonly refreshButton: HTMLButtonElement;
  private view: ToolboxViewMode = storedView();

  constructor(private readonly host: HTMLElement, private readonly options: ToolboxOptions) {
    this.filter = document.createElement('input');
    this.filter.type = 'search';
    this.filter.id = 'toolbox-filter';
    this.filter.placeholder = 'Search';
    this.filter.setAttribute('aria-label', 'Search toolbox');
    this.filter.addEventListener('input', () => this.render());
    this.list = host;

    const toolbar = document.createElement('div');
    toolbar.className = 'toolbox-toolbar';
    toolbar.setAttribute('role', 'toolbar');
    toolbar.setAttribute('aria-label', 'Toolbox');
    const tool = (id: string, label: string, key: string, run: () => void): HTMLButtonElement => {
      const b = document.createElement('button');
      b.type = 'button';
      b.id = id;
      b.className = 'toolbox-tool';
      b.title = label;
      b.setAttribute('aria-label', label);
      b.append(toolIcon(key));
      b.addEventListener('click', run);
      return b;
    };
    this.names = tool('toolbox-names', 'Show names', 'names', () => this.setView(this.view === 'names' ? 'icons' : 'names'));
    this.refreshButton = tool('toolbox-refresh', 'Refresh the toolbox', 'refresh', () => void this.refresh());
    this.refreshButton.hidden = !options.refresh;
    toolbar.append(this.filter, this.names, this.refreshButton);
    host.before(toolbar);
    this.applyView();

    // The toolbox's context menu, as in Visual Studio: Choose Items. Hosts with a tool window menu of their own (VS
    // Code's view title menu) ask for the same dialog.
    if (options.choose) {
      host.addEventListener('contextmenu', e => {
        e.preventDefault();
        this.menu.open([{ command: 'choose', label: 'Choose Items...' }], e.clientX, e.clientY, command => {
          if (command === 'choose') void this.chooseItems();
        });
      });
      onHostChooseToolboxItems(() => void this.chooseItems());
    }
  }

  private readonly menu = new ContextMenu();
  private error?: HTMLElement;
  private runChoose?: () => Promise<void>;

  /**
   * Opens Choose Toolbox Items; on OK the changes go to the server and the toolbox is read again. Ignored while the
   * dialog is open; a failure is shown above the toolbox.
   */
  async chooseItems(): Promise<void> {
    const choose = this.options.choose;
    if (!choose) return;
    this.runChoose ??= chooseItemsRunner({
      list: () => {
        this.showError(undefined);
        return choose.list();
      },
      ask: askChooseItems,
      apply: (add, remove) => choose.apply(add, remove),
      refresh: () => this.refresh(),
      opened: count => postToHost({ type: 'chooseItemsOpened', count }),
      failed: message => this.showError(message),
    });
    await this.runChoose();
  }

  private showError(message: string | undefined): void {
    if (message === undefined) {
      if (this.error) this.error.hidden = true;
      return;
    }

    if (!this.error) {
      this.error = document.createElement('p');
      this.error.className = 'toolbox-error';
      this.error.id = 'toolbox-error';
      this.error.setAttribute('role', 'alert');
      this.list.before(this.error);
    }

    this.error.textContent = message;
    this.error.hidden = false;
  }

  /** Shows names beside the icons, or icons only; remembered for the next time. */
  setView(view: ToolboxViewMode): void {
    this.view = view;
    try {
      localStorage.setItem(VIEW_KEY, view);
    } catch {
      // No storage (private window, blocked site data): the choice lasts for this page only.
    }

    this.applyView();
  }

  /** Reads the items again (the project may have new controls after a build). */
  async refresh(): Promise<void> {
    if (!this.options.refresh || this.refreshButton.disabled) return;
    this.refreshButton.disabled = true;
    this.list.setAttribute('aria-busy', 'true');
    try {
      this.setItems(await this.options.refresh());
      this.list.dataset.refreshed = String(Number(this.list.dataset.refreshed ?? '0') + 1);
    } finally {
      this.refreshButton.disabled = false;
      this.list.removeAttribute('aria-busy');
    }
  }

  private applyView(): void {
    this.list.dataset.view = this.view;
    this.names.setAttribute('aria-pressed', String(this.view === 'names'));
  }

  setItems(items: readonly ToolboxItem[]): void {
    this.items = items;
    this.render();
  }

  private render(): void {
    const text = this.filter.value.trim().toLowerCase();
    const shown = this.items.filter(i => text === '' || i.displayName.toLowerCase().includes(text) || i.category.toLowerCase().includes(text));
    this.list.replaceChildren();
    const categories = [...new Set(shown.map(i => i.category))];
    for (const category of categories) {
      const open = text !== '' || !this.collapsed.has(category);
      const heading = document.createElement('h2');
      heading.className = 'toolbox-category';
      heading.tabIndex = 0;
      heading.setAttribute('role', 'button');
      heading.setAttribute('aria-expanded', String(open));
      heading.dataset.category = category;
      heading.textContent = category;
      const toggle = (): void => {
        if (this.collapsed.has(category)) this.collapsed.delete(category);
        else this.collapsed.add(category);
        this.render();
      };
      heading.addEventListener('click', toggle);
      heading.addEventListener('keydown', e => {
        if (e.key === 'Enter' || e.key === ' ') {
          e.preventDefault();
          toggle();
        }
      });
      this.list.append(heading);
      if (!open) continue;
      for (const item of shown.filter(i => i.category === category)) this.list.append(this.button(item));
    }

    this.list.dataset.items = String(shown.length);
    if (shown.length === 0) {
      const empty = document.createElement('p');
      empty.className = 'toolbox-empty';
      empty.textContent = 'No controls match.';
      this.list.append(empty);
    }
  }

  /** Shows which item is chosen for drawing on the surface (click-to-draw), or none. */
  setArmed(itemId: string | undefined): void {
    for (const b of this.list.querySelectorAll<HTMLButtonElement>('.toolbox-item')) {
      const on = itemId !== undefined && b.dataset.item === itemId;
      b.classList.toggle('armed', on);
      if (on) b.setAttribute('aria-pressed', 'true');
      else b.removeAttribute('aria-pressed');
    }
  }

  private button(item: ToolboxItem): HTMLButtonElement {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'toolbox-item';
    button.dataset.item = item.id;
    button.title = toolboxTooltip(item);
    if (item.disabled) {
      // Not available where the selection is (its [ToolboxItemFilter]s, as in Visual Studio): shown greyed, not added or dragged.
      button.disabled = true;
      button.classList.add('unavailable');
      button.title += '\nNot available here.';
    }
    button.setAttribute('aria-label', item.displayName);
    if (item.iconUri) {
      // The control's own icon (its [ToolboxBitmap] or embedded Type.Icon.png), from its assembly.
      const img = document.createElement('img');
      img.className = 'icon icon-image';
      img.src = item.iconUri;
      img.alt = '';
      img.width = 16;
      img.height = 16;
      button.append(img);
    } else {
      button.append(icon(item.iconId && item.iconId !== '' ? iconKey(item.iconId) : iconKey(item.displayName)));
    }
    const name = document.createElement('span');
    name.textContent = item.displayName;
    button.append(name);
    if (this.options.pointerDown) button.addEventListener('pointerdown', e => this.options.pointerDown!(e, button, item));
    if (this.options.activate) button.addEventListener('click', () => this.options.activate!(item));
    if (this.options.add) {
      button.addEventListener('dblclick', () => this.options.add!(item));
      button.addEventListener('keydown', e => {
        if (e.key !== 'Enter') return;
        e.preventDefault();
        this.options.add!(item);
      });
    }
    if (this.options.draggable && !item.disabled) {
      button.draggable = true;
      button.addEventListener('dragstart', e => {
        e.dataTransfer?.setData(TOOLBOX_MIME, item.id);
        e.dataTransfer?.setData('text/plain', item.displayName);
        if (e.dataTransfer) e.dataTransfer.effectAllowed = 'copy';
        this.options.dragStarted?.(item);
      });
      const dragEnded = this.options.dragEnded;
      if (dragEnded) button.addEventListener('dragend', e => dragEnded(item, e.screenX, e.screenY));
    }

    return button;
  }
}
