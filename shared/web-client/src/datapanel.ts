// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { BindingMember, BindingMembersResult, DataTypeInfo, ToolboxItem } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';
import { icon, toolIcon } from './icons';
import { TOOLBOX_MIME } from './toolbox';

/** How the data panel starts a drag of a member onto the surface in the designer page (a pointer drag with preview). */
export type DataPointerDown = (e: PointerEvent, row: HTMLElement, item: ToolboxItem) => void;

/**
 * What a member expands to in the data panel, as the path its members are listed at: an object's own path, a
 * collection of objects its item (`Lines/`, WPF's current-item step; Phase 16q); undefined when it does not expand.
 */
export function expandKey(m: BindingMember, path: string): string | undefined {
  if (m.kind === 'object') return path;
  return m.kind === 'collection' && m.itemTypeName !== undefined && /^[A-Z]/.test(m.itemTypeName) ? `${path}/` : undefined;
}

/** The id a dragged member drops with, like a toolbox item: `data:<component it was listed for>:<path>`. */
export function dataItemId(scope: string, path: string): string {
  return `data:${scope}:${path}`;
}

/**
 * The data panel (Phase 9d): the design-time data context of the selected element (or the root), a picker to set it
 * to one of the project's types, and its members as a tree. Dragging a member onto the surface adds a control bound
 * to it (a text box, a check box, a data grid for a collection, a grid of labels and inputs for an object); dragging
 * the context itself adds a grid of all its fields. Works in the designer page and in a separate panel page.
 */
export class DataPanel {
  private scope = 'e0';
  private context: BindingMembersResult | undefined;
  private readonly expanded = new Set<string>();
  private readonly children = new Map<string, BindingMember[]>();
  private readonly header: HTMLElement;
  private readonly tree: HTMLElement;
  private readonly picker: HTMLElement;
  private readonly filter: HTMLInputElement;
  private readonly typeList: HTMLElement;
  private types: DataTypeInfo[] = [];
  private generation = 0;

  constructor(
    private readonly connection: DesignerConnection,
    private readonly documentId: number,
    host: HTMLElement,
    private readonly error: (message: string) => void,
    private readonly pointerDown?: DataPointerDown,
  ) {
    host.replaceChildren();
    const toolbar = document.createElement('div');
    toolbar.className = 'data-toolbar';
    toolbar.setAttribute('role', 'toolbar');
    toolbar.setAttribute('aria-label', 'Data');
    const tool = (id: string, label: string, key: string, run: () => void): HTMLButtonElement => {
      const b = document.createElement('button');
      b.type = 'button';
      b.id = id;
      b.className = 'data-tool';
      b.title = label;
      b.setAttribute('aria-label', label);
      b.append(toolIcon(key));
      b.addEventListener('click', run);
      return b;
    };
    this.header = document.createElement('p');
    this.header.id = 'data-context';
    toolbar.append(this.header,
      tool('data-set-context', 'Set the design-time data context', 'datacontext', () => void this.openPicker()),
      tool('data-refresh', 'Refresh', 'refresh', () => void this.refresh()));

    this.picker = document.createElement('div');
    this.picker.id = 'data-picker';
    this.picker.hidden = true;
    this.filter = document.createElement('input');
    this.filter.type = 'search';
    this.filter.id = 'data-type-filter';
    this.filter.placeholder = 'Search types';
    this.filter.setAttribute('aria-label', 'Search types');
    this.filter.addEventListener('input', () => this.renderTypes());
    this.filter.addEventListener('keydown', e => {
      if (e.key === 'Escape') this.picker.hidden = true;
    });
    this.typeList = document.createElement('div');
    this.typeList.id = 'data-types';
    this.typeList.setAttribute('role', 'listbox');
    this.picker.append(this.filter, this.typeList);

    this.tree = document.createElement('div');
    this.tree.id = 'data-tree';
    this.tree.setAttribute('role', 'tree');
    host.append(toolbar, this.picker, this.tree);
  }

  /** Lists the data context of a component (the selection's first, or the root). */
  async setScope(componentId: string | undefined): Promise<void> {
    const scope = componentId ?? 'e0';
    if (scope === this.scope && this.context) return;
    this.scope = scope;
    await this.refresh();
  }

  /** Reads the context and the expanded members again (after an edit or a rebuild). */
  async refresh(): Promise<void> {
    const generation = ++this.generation;
    try {
      const context = await this.connection.request('binding/members', { documentId: this.documentId, componentId: this.scope });
      const children = new Map<string, BindingMember[]>();
      for (const path of this.expanded) {
        const r = await this.connection.request('binding/members', { documentId: this.documentId, componentId: this.scope, path });
        children.set(path, r.members);
      }

      if (generation !== this.generation) return;
      if (context.contextTypeName !== this.context?.contextTypeName) {
        this.expanded.clear();
        children.clear();
      }

      this.context = context;
      this.children.clear();
      for (const [k, v] of children) this.children.set(k, v);
      this.render();
    } catch (e) {
      // A read that a newer one replaced is not reported: after a delete the read of the deleted element's context
      // fails, and the selection moving off it reads again (P8).
      if (generation !== this.generation) return;
      this.error(e instanceof Error ? e.message : String(e));
    }
  }

  private render(): void {
    const c = this.context!;
    const type = c.contextTypeName ? c.contextTypeName.slice(c.contextTypeName.lastIndexOf('.') + 1) : undefined;
    this.header.textContent = type ?? (c.contextSource === 'unknown' ? 'Data context set in code or by a resource' : 'No design-time data context');
    this.header.title = c.contextTypeName ? `${c.contextTypeName} (${describe(c.contextSource)})` : 'Set one with the button on the right.';
    this.header.dataset.source = c.contextSource;
    this.tree.replaceChildren();
    this.tree.dataset.type = c.contextTypeName ?? '';
    // A tree only while it has rows: an empty role=tree is an accessibility error (no treeitem).
    if (type) this.tree.setAttribute('role', 'tree');
    else this.tree.removeAttribute('role');
    if (!type) {
      const note = document.createElement('p');
      note.className = 'data-note';
      note.textContent = 'Choose a type of the project as the design-time data context, then drag its members onto the surface.';
      this.tree.append(note);
      this.tree.dataset.rows = '0';
      return;
    }

    this.tree.append(this.row({ name: type, typeName: type, kind: 'object', isReadOnly: false }, '', 0, true));
    this.addMembers(c.members, '', 1);
    this.tree.dataset.rows = String(this.tree.querySelectorAll('.data-row').length);
  }

  private addMembers(members: readonly BindingMember[], parentPath: string, depth: number): void {
    for (const m of members) {
      // A collection's item members follow it with WPF's current-item step (Lines/Product; Phase 16q): dropped into
      // the collection's item template, they bind to the item.
      const path = parentPath === '' ? m.name : parentPath.endsWith('/') ? `${parentPath}${m.name}` : `${parentPath}.${m.name}`;
      this.tree.append(this.row(m, path, depth, false));
      const key = expandKey(m, path);
      if (key !== undefined && this.expanded.has(key)) this.addMembers(this.children.get(key) ?? [], key, depth + 1);
    }
  }

  private row(m: BindingMember, path: string, depth: number, isContext: boolean): HTMLElement {
    const row = document.createElement('div');
    row.className = 'data-row';
    row.setAttribute('role', 'treeitem');
    row.dataset.path = path;
    row.dataset.kind = m.kind;
    row.style.paddingLeft = `${4 + depth * 14}px`;
    const key = isContext ? undefined : expandKey(m, path);
    const expandable = key !== undefined;
    if (expandable) row.setAttribute('aria-expanded', String(this.expanded.has(key)));
    const twisty = document.createElement('span');
    twisty.className = 'data-twisty';
    twisty.textContent = expandable ? (this.expanded.has(key) ? '▾' : '▸') : '';
    twisty.addEventListener('click', e => {
      e.stopPropagation();
      if (expandable) void this.toggle(key);
    });
    const name = document.createElement('span');
    name.className = 'data-name';
    name.textContent = m.name;
    const type = document.createElement('span');
    type.className = 'data-type';
    type.textContent = isContext ? '' : m.typeName;
    row.append(twisty, icon(isContext ? 'datacontext' : m.kind === 'collection' ? 'datagrid' : m.kind === 'object' ? 'grid' : m.typeName.startsWith('bool') ? 'checkbox' : 'textbox'), name, type);
    row.title = isContext
      ? `Drag to add a grid with a label and an input for each field of ${m.name}.`
      : `${m.name}: ${m.typeName}${m.isReadOnly ? ' (read-only)' : ''}\nDrag onto the surface to add a control bound to it.`;

    const item: ToolboxItem = { id: dataItemId(this.scope, path), displayName: m.name, category: 'Data' };
    row.draggable = true;
    row.addEventListener('dragstart', e => {
      e.dataTransfer?.setData(TOOLBOX_MIME, item.id);
      e.dataTransfer?.setData('text/plain', `{Binding ${path}}`);
      if (e.dataTransfer) e.dataTransfer.effectAllowed = 'copy';
    });
    if (this.pointerDown) {
      // In the designer page the pointer drag shows where it lands, like a toolbox item.
      row.draggable = false;
      row.addEventListener('pointerdown', e => {
        if ((e.target as HTMLElement).classList.contains('data-twisty')) return;
        this.pointerDown!(e, row, item);
      });
    }

    if (expandable) row.addEventListener('dblclick', () => void this.toggle(key));
    return row;
  }

  private async toggle(path: string): Promise<void> {
    if (this.expanded.delete(path)) {
      this.render();
      return;
    }

    try {
      const r = await this.connection.request('binding/members', { documentId: this.documentId, componentId: this.scope, path });
      this.children.set(path, r.members);
      this.expanded.add(path);
      this.render();
    } catch (e) {
      this.error(e instanceof Error ? e.message : String(e));
    }
  }

  // ------------------------------------------------------------ the type picker

  private async openPicker(): Promise<void> {
    if (!this.picker.hidden) {
      this.picker.hidden = true;
      return;
    }

    try {
      this.types = (await this.connection.request('binding/types', { documentId: this.documentId })).types;
    } catch (e) {
      this.error(e instanceof Error ? e.message : String(e));
      return;
    }

    this.filter.value = '';
    this.renderTypes();
    this.picker.hidden = false;
    this.filter.focus();
  }

  private renderTypes(): void {
    const text = this.filter.value.trim().toLowerCase();
    this.typeList.replaceChildren();
    const option = (id: string | undefined, label: string, detail: string): void => {
      const b = document.createElement('button');
      b.type = 'button';
      b.className = 'data-type-option';
      b.setAttribute('role', 'option');
      b.dataset.typeId = id ?? '';
      b.title = detail;
      b.textContent = label;
      b.addEventListener('click', () => void this.choose(id));
      this.typeList.append(b);
    };
    if (this.context?.contextSource === 'designInstance') option(undefined, '(None)', 'Remove the design-time data context.');
    const shown = this.types.filter(t => text === '' || t.fullName.toLowerCase().includes(text));
    for (const t of shown) option(t.id, t.name, `${t.fullName}\nAssembly: ${t.assemblyName}${t.description ? `\n${t.description}` : ''}`);
    if (this.types.length === 0) {
      const note = document.createElement('p');
      note.className = 'data-note';
      note.textContent = 'The project has no data types (open the document with its project, and build it).';
      this.typeList.append(note);
    }

    this.typeList.dataset.items = String(shown.length);
  }

  private async choose(typeId: string | undefined): Promise<void> {
    this.picker.hidden = true;
    try {
      // On the element that declares it, else on the root (where a view model usually goes).
      const target = this.context?.contextSource === 'designInstance' ? this.context.declaredOnId : 'e0';
      await this.connection.request('binding/setContext', { documentId: this.documentId, componentId: target, typeId });
      this.context = undefined;
      await this.refresh();
    } catch (e) {
      this.error(e instanceof Error ? e.message : String(e));
    }
  }
}

function describe(source: string): string {
  switch (source) {
    case 'designInstance': return 'd:DataContext';
    case 'object': return 'DataContext object';
    case 'binding': return 'DataContext binding';
    case 'designData': return 'd:DesignData sample file';
    case 'collectionView': return 'CollectionViewSource d:DesignSource';
    case 'resource': return 'DataContext resource';
    case 'template': return 'item template';
    default: return source;
  }
}
