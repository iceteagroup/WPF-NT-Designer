// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { PropertyInfo, PropertyLocateResult, ResourceAddKind, ResourceItem, ResourceScope } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';
import { ContextMenu, type MenuEntry } from './contextmenu';
import { createEditor, cssColor } from './editors';
import { cssGradient, parseGradient } from './gradient';
import { icon, iconKey, toolIcon } from './icons';
import { TOOLBOX_MIME } from './toolbox';

/** The id a resource drags with, like a toolbox item: `resource:<key>` (applied to the element it is dropped on). */
export const RESOURCE_PREFIX = 'resource:';

export function resourceItemId(key: string): string {
  return RESOURCE_PREFIX + key;
}

/** The key of a dragged resource's id, or undefined for a toolbox item. */
export function resourceKeyOf(itemId: string): string | undefined {
  return itemId.startsWith(RESOURCE_PREFIX) ? itemId.slice(RESOURCE_PREFIX.length) : undefined;
}

/** The types the brush editor edits in place (Edit on a row). */
const BRUSH_TYPES = new Set(['SolidColorBrush', 'LinearGradientBrush', 'RadialGradientBrush', 'Color']);

/** What a drop of a resource can do: brushes set Background or Fill, styles set Style. */
export function isDroppable(r: Pick<ResourceItem, 'typeName' | 'isImplicit'>): boolean {
  return r.isImplicit !== true && (r.typeName.endsWith('Brush') || r.typeName === 'Style');
}

/** The CSS of a resource's swatch: its colour or gradient; undefined for anything else. */
export function swatchOf(r: Pick<ResourceItem, 'previewKind' | 'preview'>): string | undefined {
  if (r.previewKind === 'color') return cssColor(r.preview);
  if (r.previewKind === 'gradient') {
    const g = parseGradient(r.preview);
    return g ? cssGradient(g) : undefined;
  }

  return undefined;
}

/** The rows a filter keeps: keys or type names containing the text (case-insensitive). */
export function filterResources(resources: readonly ResourceItem[], filter: string): ResourceItem[] {
  const text = filter.trim().toLowerCase();
  return text === '' ? [...resources] : resources.filter(r => r.key.toLowerCase().includes(text) || r.typeName.toLowerCase().includes(text));
}

/** How the panel starts a pointer drag of a resource onto the surface in the designer page. */
export type ResourcePointerDown = (e: PointerEvent, key: string, swatch: string | undefined) => void;

export interface ResourcesPanelOptions {
  /** The designer page's pointer drag (with a swatch following the pointer); without it rows use HTML drag and drop. */
  pointerDown?: ResourcePointerDown;
  /**
   * Shows a definition in the source (the split view's XAML, or the IDE's editor) and says whether it could; when it
   * cannot (another file in the standalone page), Edit says where the definition is.
   */
  reveal?: (location: PropertyLocateResult, inDocument: boolean) => boolean;
  /** A row started an HTML drag (hosts that carry drops between views themselves). */
  dragStarted?: (itemId: string) => void;
}

/**
 * The Resources panel (Phase 16s; a panel of the resources in scope): the
 * resources the selected element sees, by scope in lookup order, with a swatch for brushes and colours and the value of
 * strings and numbers. A filter, a "+" menu per scope, and per row: drag onto an element (brushes, styles), Edit (the
 * brush editor, or the definition), Rename (every reference too) and Delete (refused while referenced unless
 * confirmed). Works in the designer page and in a separate panel page.
 */
export class ResourcesPanel {
  private scope = 'e0';
  private scopes: ResourceScope[] = [];
  private filter = '';
  private generation = 0;
  private readonly list: HTMLElement;
  private readonly message: HTMLElement;
  private readonly menu = new ContextMenu();
  private selectionType: string | undefined;

  constructor(
    private readonly connection: DesignerConnection,
    private readonly documentId: number,
    host: HTMLElement,
    private readonly error: (message: string) => void,
    private readonly options: ResourcesPanelOptions = {},
  ) {
    host.replaceChildren();
    const toolbar = document.createElement('div');
    toolbar.className = 'res-toolbar';
    toolbar.setAttribute('role', 'toolbar');
    toolbar.setAttribute('aria-label', 'Resources');
    const search = document.createElement('input');
    search.type = 'search';
    search.id = 'res-filter';
    search.placeholder = 'Search resources';
    search.setAttribute('aria-label', 'Search resources');
    search.addEventListener('input', () => {
      this.filter = search.value;
      this.render();
    });
    const refresh = document.createElement('button');
    refresh.type = 'button';
    refresh.className = 'data-tool';
    refresh.id = 'res-refresh';
    refresh.title = 'Refresh';
    refresh.setAttribute('aria-label', 'Refresh');
    refresh.append(toolIcon('refresh'));
    refresh.addEventListener('click', () => void this.refresh());
    toolbar.append(search, refresh);
    this.message = document.createElement('div');
    this.message.className = 'res-message';
    this.message.setAttribute('role', 'alert');
    this.message.hidden = true;
    this.list = document.createElement('div');
    this.list.id = 'res-list';
    // A region of scopes, each a heading (its name and an Add button) over a list of its resources: buttons cannot be
    // part of a tree, so the panel is not one (accessibility).
    this.list.setAttribute('role', 'region');
    this.list.setAttribute('aria-label', 'Resources by scope');
    host.append(toolbar, this.message, this.list);
  }

  /** Lists the scopes of a component (the selection's first, or the root). */
  async setScope(componentId: string | undefined): Promise<void> {
    const scope = componentId ?? 'e0';
    if (scope === this.scope && this.scopes.length > 0) return;
    this.scope = scope;
    await this.refresh();
  }

  /** Reads the tree again (after an edit or a rebuild). */
  async refresh(): Promise<void> {
    const generation = ++this.generation;
    try {
      let result;
      try {
        result = await this.connection.request('resource/tree', { documentId: this.documentId, componentId: this.scope });
      } catch {
        // The selected element is gone (an undo): the root's scopes.
        this.scope = 'e0';
        result = await this.connection.request('resource/tree', { documentId: this.documentId });
      }

      let type: string | undefined;
      if (this.scope !== 'e0') {
        try {
          type = (await this.connection.request('property/list', { documentId: this.documentId, componentIds: [this.scope] })).typeName ?? undefined;
        } catch {
          type = undefined;
        }
      }

      if (generation !== this.generation) return;
      this.scopes = result.scopes;
      this.selectionType = type;
      this.render();
    } catch (e) {
      this.error(e instanceof Error ? e.message : String(e));
    }
  }

  private render(): void {
    // A brush editor left open stays open across a refresh (a change elsewhere in the document lists the resources
    // again while it is used), beside its resource's new row.
    const open = this.list.querySelector<HTMLElement>('.res-editor');
    const focused = open?.contains(document.activeElement) ? document.activeElement as HTMLElement : undefined;
    this.list.replaceChildren();
    let rows = 0;
    for (const scope of this.scopes) {
      const group = document.createElement('div');
      group.className = 'res-scope';
      group.setAttribute('role', 'group');
      group.setAttribute('aria-label', scope.name);
      group.dataset.scope = scope.id;
      group.dataset.kind = scope.kind;
      const header = document.createElement('div');
      header.className = 'res-scope-header';
      const name = document.createElement('span');
      name.className = 'res-scope-name';
      name.textContent = scope.name;
      name.title = scope.kind === 'element' || scope.kind === 'document' ? `${scope.name}: Resources` : scope.path;
      const add = document.createElement('button');
      add.type = 'button';
      add.className = 'res-add';
      add.title = `Add a resource to ${scope.name}`;
      add.setAttribute('aria-label', add.title);
      add.setAttribute('aria-haspopup', 'menu');
      add.textContent = '+';
      add.addEventListener('click', e => {
        const r = add.getBoundingClientRect();
        e.stopPropagation();
        this.openAddMenu(scope, r.left, r.bottom);
      });
      header.append(name, add);
      group.append(header);
      const shown = filterResources(scope.resources, this.filter);
      const items = document.createElement('div');
      items.className = 'res-items';
      items.setAttribute('role', 'list');
      items.setAttribute('aria-label', `Resources of ${scope.name}`);
      for (const r of shown) items.append(this.row(scope, r));
      if (shown.length > 0) group.append(items);
      if (scope.resources.length === 0) {
        const none = document.createElement('p');
        none.className = 'res-none';
        none.textContent = 'No resources';
        group.append(none);
      }

      rows += shown.length;
      this.list.append(group);
    }

    if (open) {
      const row = [...this.list.querySelectorAll<HTMLElement>('.res-row')].find(r => r.dataset.key === open.dataset.key && r.dataset.scope === open.dataset.scope);
      if (row) {
        row.after(open);
        focused?.focus();
      }
    }

    this.list.dataset.rows = String(rows);
    this.list.dataset.scopes = this.scopes.map(s => s.kind).join(' ');
  }

  private row(scope: ResourceScope, r: ResourceItem): HTMLElement {
    const row = document.createElement('div');
    row.className = 'res-row';
    row.setAttribute('role', 'listitem');
    row.tabIndex = 0;
    row.dataset.key = r.key;
    row.dataset.type = r.typeName;
    row.dataset.scope = scope.id;
    const swatch = swatchOf(r);
    const preview = document.createElement('span');
    preview.className = 'res-preview';
    preview.dataset.kind = r.previewKind;
    if (swatch) {
      preview.classList.add('res-swatch');
      preview.style.setProperty('--swatch', swatch);
    } else if (r.previewKind === 'text') {
      preview.textContent = r.preview ?? '';
    } else {
      preview.textContent = r.typeName;
    }

    const key = document.createElement('span');
    key.className = 'res-key';
    key.textContent = r.isImplicit ? `(${r.key})` : r.key;
    const type = document.createElement('span');
    type.className = 'res-type';
    type.textContent = r.typeName;
    row.append(icon(iconKey(r.typeName)), key, preview, type);
    row.title = `${r.key}: ${r.typeName}${r.isImplicit ? ' (implicit style)' : ''}${isDroppable(r) ? '\nDrag onto an element to apply it.' : ''}\nDouble-click to edit, F2 to rename, Delete to delete.`;

    if (isDroppable(r)) {
      const itemId = resourceItemId(r.key);
      if (this.options.pointerDown) {
        row.addEventListener('pointerdown', e => {
          if ((e.target as HTMLElement).closest('input')) return;
          row.focus();
          this.options.pointerDown!(e, r.key, swatch);
        });
      } else {
        row.draggable = true;
        row.addEventListener('dragstart', e => {
          e.dataTransfer?.setData(TOOLBOX_MIME, itemId);
          e.dataTransfer?.setData('text/plain', `{StaticResource ${r.key}}`);
          if (e.dataTransfer) e.dataTransfer.effectAllowed = 'copy';
          this.options.dragStarted?.(itemId);
        });
      }
    }

    row.addEventListener('dblclick', () => void this.edit(scope, r, row));
    row.addEventListener('keydown', e => {
      if (e.target !== row) return;
      // The panel's keys stay in the panel: the designer page's own Delete, F2 and Enter act on the surface's selection.
      if (e.key === 'F2' || e.key === 'Delete' || e.key === 'Enter') e.stopPropagation();
      if (e.key === 'F2') {
        e.preventDefault();
        this.startRename(scope, r, row);
      } else if (e.key === 'Delete') {
        e.preventDefault();
        void this.delete(scope, r);
      } else if (e.key === 'Enter') {
        e.preventDefault();
        void this.edit(scope, r, row);
      }
    });
    row.addEventListener('contextmenu', e => {
      e.preventDefault();
      const keyed = r.isImplicit !== true;
      this.menu.open([
        { command: 'edit', label: 'Edit' },
        { command: 'rename', label: 'Rename', shortcut: 'F2', disabled: !keyed },
        { command: 'delete', label: 'Delete', shortcut: 'Del', disabled: !keyed },
      ], e.clientX, e.clientY, command => {
        if (command === 'edit') void this.edit(scope, r, row);
        else if (command === 'rename') this.startRename(scope, r, row);
        else if (command === 'delete') void this.delete(scope, r);
      });
    });
    return row;
  }

  // ------------------------------------------------------------ add

  private openAddMenu(scope: ResourceScope, x: number, y: number): void {
    const entries: MenuEntry[] = [
      { command: 'solidColorBrush', label: 'SolidColorBrush' },
      { command: 'linearGradientBrush', label: 'LinearGradientBrush' },
      { command: 'style', label: this.selectionType ? `Style for ${this.selectionType}` : 'Style (select an element)', disabled: !this.selectionType },
      { command: 'string', label: 'sys:String' },
    ];
    this.menu.open(entries, x, y, command => void this.add(scope, command as ResourceAddKind));
  }

  private async add(scope: ResourceScope, kind: ResourceAddKind): Promise<void> {
    try {
      const { key } = await this.connection.request('resource/add', { documentId: this.documentId, scope: scope.id, kind, ...(kind === 'style' ? { componentId: this.scope } : {}) });
      await this.refresh();
      // The new row is ready to be named.
      const row = this.rowOf(scope.id, key);
      const item = this.scopes.find(s => s.id === scope.id)?.resources.find(r => r.key === key);
      if (row && item) this.startRename(this.scopes.find(s => s.id === scope.id)!, item, row);
    } catch (e) {
      this.error(e instanceof Error ? e.message : String(e));
    }
  }

  private rowOf(scope: string, key: string): HTMLElement | undefined {
    return [...this.list.querySelectorAll<HTMLElement>('.res-row')].find(r => r.dataset.scope === scope && r.dataset.key === key);
  }

  // ------------------------------------------------------------ rename

  private startRename(scope: ResourceScope, r: ResourceItem, row: HTMLElement): void {
    if (r.isImplicit) return;
    const label = row.querySelector<HTMLElement>('.res-key')!;
    const box = document.createElement('input');
    box.type = 'text';
    box.className = 'res-rename';
    box.value = r.key;
    box.spellcheck = false;
    box.setAttribute('aria-label', `New key for ${r.key}`);
    let done = false;
    const finish = (commit: boolean): void => {
      if (done) return;
      done = true;
      const value = box.value.trim();
      box.replaceWith(label);
      if (commit && value !== '' && value !== r.key) void this.rename(scope, r, value);
      else row.focus();
    };
    box.addEventListener('keydown', e => {
      e.stopPropagation();
      if (e.key === 'Enter') finish(true);
      else if (e.key === 'Escape') finish(false);
    });
    box.addEventListener('blur', () => finish(true));
    box.addEventListener('pointerdown', e => e.stopPropagation());
    label.replaceWith(box);
    box.focus();
    box.select();
  }

  private async rename(scope: ResourceScope, r: ResourceItem, newKey: string): Promise<void> {
    try {
      const result = await this.connection.request('resource/rename', { documentId: this.documentId, scope: scope.id, oldKey: r.key, newKey });
      this.note(`Renamed ${r.key} to ${newKey}: ${result.references} reference${result.references === 1 ? '' : 's'} updated${result.files.length > 0 ? ` (also in ${result.files.map(f => f.split(/[\\/]/).pop()).join(', ')})` : ''}.`);
      await this.refresh();
    } catch (e) {
      this.error(e instanceof Error ? e.message : String(e));
    }
  }

  // ------------------------------------------------------------ delete

  private async delete(scope: ResourceScope, r: ResourceItem, force = false): Promise<void> {
    if (r.isImplicit) return;
    try {
      const result = await this.connection.request('resource/delete', { documentId: this.documentId, scope: scope.id, key: r.key, ...(force ? { force } : {}) });
      if (!result.deleted) {
        this.confirm(`${r.key} is still referenced ${result.references} time${result.references === 1 ? '' : 's'}. Delete the definition anyway? The references stay, and the document may fail to load until they are changed.`,
          'Delete anyway', () => void this.delete(scope, r, true));
        return;
      }

      this.note(undefined);
      await this.refresh();
    } catch (e) {
      this.error(e instanceof Error ? e.message : String(e));
    }
  }

  // The panel's own prompt (webviews in IDEs do not show window.confirm).
  private confirm(text: string, action: string, run: () => void): void {
    this.message.replaceChildren();
    this.message.hidden = false;
    this.message.dataset.kind = 'confirm';
    const p = document.createElement('p');
    p.textContent = text;
    const yes = document.createElement('button');
    yes.type = 'button';
    yes.className = 'res-confirm';
    yes.textContent = action;
    yes.addEventListener('click', () => {
      this.note(undefined);
      run();
    });
    const no = document.createElement('button');
    no.type = 'button';
    no.className = 'res-cancel';
    no.textContent = 'Cancel';
    no.addEventListener('click', () => this.note(undefined));
    this.message.append(p, yes, no);
    yes.focus();
  }

  private note(text: string | undefined): void {
    this.message.replaceChildren();
    this.message.hidden = text === undefined;
    this.message.dataset.kind = 'note';
    if (text) this.message.textContent = text;
  }

  // ------------------------------------------------------------ edit

  // A brush or colour opens the brush editor on the definition; anything else goes to the definition in the source.
  private async edit(scope: ResourceScope, r: ResourceItem, row: HTMLElement): Promise<void> {
    if (!r.isImplicit && BRUSH_TYPES.has(r.typeName)) {
      this.openBrushEditor(scope, r, row);
      return;
    }

    const inDocument = this.scopes.find(s => s.kind === 'document')?.path === r.definition.path;
    if (!this.options.reveal?.(r.definition, inDocument)) this.note(`${r.key} is defined in ${r.definition.path.split(/[\\/]/).pop()} at line ${r.definition.line}.`);
  }

  private openBrushEditor(scope: ResourceScope, r: ResourceItem, row: HTMLElement): void {
    this.list.querySelector('.res-editor')?.remove();
    const gradient = r.previewKind === 'gradient' ? r.preview : undefined;
    const property: PropertyInfo = {
      name: r.key,
      category: 'Brush',
      type: r.typeName === 'Color' ? 'Color' : 'Brush',
      displayValue: r.previewKind === 'color' ? r.preview ?? '' : '',
      isReadOnly: false,
      valueSource: 'local',
      hasEditor: true,
      ...(gradient ? { markup: gradient } : {}),
    };
    const set = (value: { text?: string; markup?: string }): void => {
      void this.connection.request('resource/setValue', { documentId: this.documentId, scope: scope.id, key: r.key, ...value })
        .then(() => this.refresh())
        .catch(e => this.error(e instanceof Error ? e.message : String(e)));
    };
    const editor = createEditor(property, `res-edit-${r.key}`, text => {
      if (text !== undefined && text.trim() !== '') set({ text });
    }, '', { expanded: new Set() }, r.typeName === 'Color' ? {} : { commitMarkup: markup => set({ markup }) });
    const wrap = document.createElement('div');
    wrap.className = 'res-editor';
    wrap.dataset.key = r.key;
    wrap.dataset.scope = scope.id;
    wrap.setAttribute('role', 'listitem');
    wrap.append(editor.element);
    row.after(wrap);
    // The picker opens at once, as from the property grid's swatch.
    wrap.querySelector<HTMLButtonElement>('.prop-swatch')?.click();
  }
}
