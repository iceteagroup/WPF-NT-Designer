// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { EventInfo, OutlineNode, PropertyCategory, PropertyInfo, PropertyLocateResult, PropertyValue, ResourceInfo } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';
import { readOutline } from './outlineread';
import { handlerLocation, type CodeLocation } from './host';
import { createEditor, EDITOR_CLOSED, editorKind, keepInside, type EditorState } from './editors';
import { fontRow, hasFont, openFontEditor } from './fontproperties';
import { icon, iconKey, toolIcon } from './icons';
import { BindingDialog } from './bindingdialog';
import { parseBinding } from './binding';
import { ContextMenu, type MenuEntry } from './contextmenu';
import { askDesignTimeValue } from './designtimedialog';
import { askResource } from './resourcedialog';
import { EditorDialog } from './editordialog';
import { InlineEditors } from './inlineeditors';
import { scopedNodes } from './outline';

/**
 * The component combo's entries: every element the outline shows (the template's parts in a template scope), in
 * document order, as "name  Type" (only the type for an element without a name).
 */
export function componentOptions(nodes: readonly OutlineNode[]): { id: string; label: string }[] {
  const shown = scopedNodes(nodes);
  const ids = new Set(shown.map(n => n.componentId));
  const options: { id: string; label: string }[] = [];
  const add = (parent: string | undefined): void => {
    for (const n of shown.filter(c => (c.parentId !== undefined && ids.has(c.parentId) ? c.parentId : undefined) === parent)) {
      options.push({ id: n.componentId, label: n.name ? `${n.name}  ${n.typeName}` : n.typeName });
      add(n.componentId);
    }
  };
  add(undefined);
  return options;
}

/** Visual Studio's "Arrange by source" groups, in its order (Phase 16n). */
export const SOURCE_GROUPS = ['Local', 'Binding', 'Resource', 'Other expression', 'Style', 'Inherited', 'Default'] as const;

/** Where "Show all properties" is remembered, per user, for every Properties panel (Phase 16d). */
export const SHOW_ALL_KEY = 'wpfnt-designer.properties.showAll';

function storedShowAll(): boolean {
  try {
    return localStorage.getItem(SHOW_ALL_KEY) === 'true';
  } catch {
    return false;
  }
}

function storeShowAll(on: boolean): void {
  try {
    localStorage.setItem(SHOW_ALL_KEY, String(on));
  } catch {
    // No storage (private window, blocked site data): the choice lasts for this panel only.
  }
}

/** The categories shown open; the rest go into the collapsed Miscellaneous drawer (Phase 16n). */
const DRAWER = 'Miscellaneous';

/**
 * Where a value comes from, for arrange by source: a local value, a binding, a resource (StaticResource,
 * DynamicResource, x:Static), another markup extension, a style, inheritance or the default.
 */
export function sourceGroup(p: Pick<PropertyInfo, 'valueSource' | 'displayValue'>): (typeof SOURCE_GROUPS)[number] {
  switch (p.valueSource) {
    case 'local': return 'Local';
    case 'style': return 'Style';
    case 'inherited': return 'Inherited';
    case 'default': return 'Default';
    default: {
      const text = (p.displayValue ?? '').trim();
      if (/^\{\s*(\w+:)?(Binding|MultiBinding|PriorityBinding|TemplateBinding)\b/.test(text)) return 'Binding';
      if (/^\{\s*(\w+:)?(StaticResource|DynamicResource|Static|ThemeResource)\b/.test(text)) return 'Resource';
      return 'Other expression';
    }
  }
}

/** The key of a `{StaticResource key}` or `{DynamicResource key}` value, and which of the two; undefined otherwise. */
export function resourceOf(text: string | null | undefined): { kind: 'StaticResource' | 'DynamicResource'; key: string } | undefined {
  const m = /^\{\s*(?:\w+:)?(StaticResource|DynamicResource)\s+(?:ResourceKey\s*=\s*)?([^}\s{]+)\s*\}$/.exec((text ?? '').trim());
  return m ? { kind: m[1] as 'StaticResource' | 'DynamicResource', key: m[2]! } : undefined;
}

/**
 * The property grid: properties of the selection by category or alphabetically (the toolbar), with where each value
 * comes from (a filled marker for local values), a reset button for local values, an editor by value type (Phase 9c:
 * check boxes, colour pickers, four-side editors, combo boxes, number boxes, drop-downs, the extension editors), and an
 * events tab that creates handlers in the code-behind. Every change is one request; the server writes the source.
 */
export class PropertiesPanel {
  private selection: readonly string[] = [];
  private properties: PropertyInfo[] = [];
  private events: EventInfo[] = [];
  private title: string | undefined;
  private typeName: string | undefined;
  private componentName: string | undefined;
  private tab: 'properties' | 'events' = 'properties';
  private order: 'category' | 'name' | 'source' = 'category';
  /** Whether the Miscellaneous drawer is open (Phase 16n). */
  private drawerOpen = false;
  /** The properties whose object's sub-rows are shown, and those sub-rows by object id (Phase 16n). */
  private readonly expandedObjects = new Set<string>();
  private subRows = new Map<string, PropertyInfo[]>();
  private readonly editorState: EditorState = { expanded: new Set() };
  private filter = '';
  private refreshTimer: ReturnType<typeof setTimeout> | undefined;
  private generation = 0;
  private deferred = false;
  /** The categories with a category editor (Phase 16d), for one component. */
  private categories: PropertyCategory[] = [];
  /** Whether the rows a category editor takes over are listed too (Phase 16d: off by default, remembered). */
  private showAll = storedShowAll();
  /** The properties whose extended editor's drop-down is open, and those pinned open (Phase 16d). */
  private readonly extendedOpen = new Set<string>();
  private readonly extendedPinned = new Set<string>();
  private readonly inline: InlineEditors;
  /** The component combo under the toolbar: the document's elements, the selection shown. */
  private readonly component = document.createElement('select');
  private componentGeneration = 0;

  constructor(
    private readonly connection: DesignerConnection,
    private readonly documentId: number,
    private readonly panel: HTMLElement,
    private readonly onError: (message: string) => void,
    private readonly openEditor: (componentId: string, name: string, owner?: string, anchor?: HTMLElement) => void,
    /** Shows a location in the source (Go To Source, Edit Resource); without it those items are disabled. */
    private readonly reveal?: (location: PropertyLocateResult) => void,
    /** Opens the code-behind at a handler just created or picked (Phase 16q); without it nothing opens. */
    private readonly openHandler?: (handler: string, location: CodeLocation) => void,
  ) {
    panel.replaceChildren();
    this.inline = new InlineEditors(connection, documentId, onError);
    // A redraw put off while the focus was in a value's side boxes happens once the focus leaves them.
    panel.addEventListener('focusout', e => {
      if (this.deferred && !(e.relatedTarget instanceof HTMLElement && e.relatedTarget.classList.contains('prop-part'))) {
        setTimeout(() => {
          if (this.deferred && !(document.activeElement instanceof HTMLElement && document.activeElement.classList.contains('prop-part'))) this.render();
        });
      }
    });
    const tabs = document.createElement('div');
    tabs.className = 'prop-tabs';
    tabs.setAttribute('role', 'tablist');
    for (const [id, label] of [['properties', 'Properties'], ['events', 'Events']] as const) {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'prop-tab';
      button.id = `prop-tab-${id}`;
      button.setAttribute('role', 'tab');
      button.title = label;
      button.setAttribute('aria-label', label);
      button.append(toolIcon(id));
      button.addEventListener('click', () => {
        this.tab = id;
        this.render();
      });
      tabs.append(button);
    }

    // Toolbar: categorized or alphabetical.
    const toolbar = document.createElement('div');
    toolbar.className = 'prop-toolbar';
    toolbar.setAttribute('role', 'toolbar');
    toolbar.setAttribute('aria-label', 'Properties');
    for (const [order, label, glyph] of [['category', 'Categorized', 'categorized'], ['name', 'Alphabetical', 'alphabetical'], ['source', 'Arrange by source', 'bysource']] as const) {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'prop-order';
      button.id = `prop-order-${order}`;
      button.title = label;
      button.setAttribute('aria-label', label);
      button.append(toolIcon(glyph));
      button.addEventListener('click', () => {
        this.order = order;
        this.render();
      });
      toolbar.append(button);
    }

    // Show all properties (Phase 16d): with it off, the rows a category editor takes over are not listed.
    const showAll = document.createElement('button');
    showAll.type = 'button';
    showAll.id = 'prop-show-all';
    showAll.className = 'prop-show-all';
    showAll.title = 'Show all properties';
    showAll.setAttribute('aria-label', 'Show all properties');
    showAll.textContent = '≡';
    showAll.addEventListener('click', () => {
      this.showAll = !this.showAll;
      storeShowAll(this.showAll);
      this.render();
    });
    toolbar.append(showAll);
    toolbar.append(tabs);
    // The component combo under the toolbar (as Visual Studio's Properties window has one): every element of the
    // document; picking one selects it, on the design surface too.
    this.component.id = 'prop-component';
    this.component.title = 'Component';
    this.component.setAttribute('aria-label', 'Component');
    this.component.addEventListener('change', () => {
      const id = this.component.value;
      if (!id) return;
      void this.connection.request('selection/set', { documentId, componentIds: [id], primaryId: id }).catch(e => onError(e instanceof Error ? e.message : String(e)));
    });
    const search = document.createElement('input');
    search.type = 'search';
    search.id = 'prop-filter';
    search.placeholder = 'Search properties';
    search.setAttribute('aria-label', 'Search properties');
    search.addEventListener('input', () => {
      this.filter = search.value.trim().toLowerCase();
      this.render();
    });
    // Visual Studio's header (Phase 16n): the type's icon, the Name box (x:Name) and the type.
    const header = document.createElement('div');
    header.id = 'prop-header';
    const typeIcon = document.createElement('span');
    typeIcon.id = 'prop-icon';
    const nameLabel = document.createElement('label');
    nameLabel.htmlFor = 'prop-name';
    nameLabel.textContent = 'Name';
    const name = document.createElement('input');
    name.type = 'text';
    name.id = 'prop-name';
    name.spellcheck = false;
    name.autocomplete = 'off';
    name.placeholder = '<No Name>';
    name.dataset.shown = '';
    const sendName = (): void => {
      if (name.disabled || name.value === name.dataset.shown) return;
      name.dataset.shown = name.value;
      void this.set('Name', name.value.trim() === '' ? undefined : name.value.trim());
    };
    name.addEventListener('keydown', e => {
      if (e.key === 'Enter') {
        sendName();
        name.blur();
      } else if (e.key === 'Escape') {
        name.value = name.dataset.shown ?? '';
        name.blur();
      }
    });
    name.addEventListener('blur', sendName);
    const typeLabel = document.createElement('span');
    typeLabel.id = 'prop-type';
    const target = document.createElement('p');
    target.id = 'prop-target';
    header.append(typeIcon, nameLabel, name, typeLabel);
    const list = document.createElement('div');
    list.id = 'prop-list';
    panel.append(header, target, toolbar, this.component, search, list);
    panel.addEventListener(EDITOR_CLOSED, () => this.refresh());
  }

  /** Shows the properties of a new selection. */
  setSelection(ids: readonly string[]): void {
    if (ids.join(' ') !== this.selection.join(' ')) {
      this.expandedObjects.clear();
      this.subRows = new Map();
      // An extended editor's drop-down stays open for the next element only when pinned (Phase 16d).
      for (const name of [...this.extendedOpen]) if (!this.extendedPinned.has(name)) this.extendedOpen.delete(name);
      // A colour, brush or other picker still open belongs to the element shown before: it closes, since an open one
      // holds the redraw back and the grid would keep showing that element whatever is selected.
      for (const picker of this.panel.querySelectorAll('.color-picker')) picker.remove();
    }

    this.selection = ids;
    this.refresh();
  }

  /** Re-reads the values (after an edit, undo or redo), unless the user is typing in the grid. */
  refresh(): void {
    clearTimeout(this.refreshTimer);
    this.refreshTimer = setTimeout(() => void this.load(), 30);
  }

  private async load(): Promise<void> {
    if (this.panel.hidden) return;
    void this.loadComponents();
    const generation = ++this.generation;
    if (this.selection.length === 0) {
      this.properties = [];
      this.events = [];
      this.title = undefined;
      this.typeName = undefined;
      this.componentName = undefined;
      this.categories = [];
      this.render();
      return;
    }

    try {
      const result = await this.connection.request('property/list', { documentId: this.documentId, componentIds: [...this.selection] });
      if (generation !== this.generation) return;
      // The sub-rows of the objects shown open (an Effect's, a ToolTip's).
      const subRows = new Map<string, PropertyInfo[]>();
      for (const p of result.properties) {
        if (!p.objectId || !this.expandedObjects.has(p.name)) continue;
        try {
          subRows.set(p.objectId, (await this.connection.request('property/list', { documentId: this.documentId, componentIds: [p.objectId] })).properties);
        } catch {
          // shown without sub-rows
        }
      }

      if (generation !== this.generation) return;
      this.properties = result.properties;
      this.events = result.events;
      this.title = result.title;
      this.typeName = result.typeName ?? undefined;
      this.componentName = result.componentName ?? undefined;
      this.categories = result.categories ?? [];
      this.subRows = subRows;
      this.render();
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }
  }

  /** Fills the component combo from the document's outline (after a selection or source change). */
  private async loadComponents(): Promise<void> {
    const generation = ++this.componentGeneration;
    let nodes: OutlineNode[];
    try {
      nodes = (await readOutline(this.connection, this.documentId)).nodes;
    } catch {
      return; // the combo keeps the elements it lists
    }

    if (generation !== this.componentGeneration) return;
    const options = componentOptions(nodes).map(o => new Option(o.label, o.id));
    this.component.replaceChildren(new Option('', ''), ...options);
    this.syncComponent();
  }

  /** Shows the selection in the combo (empty for none or several). */
  private syncComponent(): void {
    this.component.value = this.selection.length === 1 ? this.selection[0]! : '';
  }

  private render(): void {
    this.syncComponent();
    // An open colour picker would be thrown away: wait until it closes (EDITOR_CLOSED refreshes).
    if (this.panel.querySelector('.color-picker')) return;
    const active = document.activeElement;
    // Do not throw away what the user is typing: skip while a focused box differs from the value it showed.
    if (active instanceof HTMLInputElement && active.type === 'text' && active.closest('#prop-list') && active.dataset.shown !== undefined && active.value !== active.dataset.shown) return;
    // Nor side boxes edited but not written yet (the four are written together, on Enter or when the focus leaves
    // them), even while the focus is on another of them that still shows its value.
    if ([...this.panel.querySelectorAll<HTMLInputElement>('#prop-list .prop-part')].some(b => b.dataset.shown !== undefined && b.value !== b.dataset.shown)) return;
    // Nor the side boxes while the focus is in them (a redraw would move typing into a box that is gone), as long as
    // the selection is the one shown; the redraw happens when the focus leaves them.
    const shownSelection = (this.panel.querySelector('#prop-target') as HTMLElement | null)?.dataset.id;
    if (active instanceof HTMLInputElement && active.classList.contains('prop-part') && active.closest('#prop-list') && shownSelection === this.selection.join(' ')) {
      this.deferred = true;
      return;
    }
    this.deferred = false;
    const focused = active instanceof HTMLElement && active.closest('#prop-list') ? active.id : undefined;
    // The redraw replaces the boxes: the focused one gets its focus and text selection back (typing that selected the
    // text first, then replaces it, must not end up appended to the new box's value).
    const selection = active instanceof HTMLInputElement && focused ? selectionOf(active) : undefined;
    const refocus = (list: Element): void => {
      if (!focused) return;
      const box = list.querySelector(`#${CSS.escape(focused)}`) as HTMLElement | null;
      box?.focus();
      if (selection && box instanceof HTMLInputElement && box.value === selection.value) {
        try {
          box.setSelectionRange(selection.start, selection.end, selection.direction);
        } catch {
          // an input type without a text selection
        }
      }
    };

    const header = this.panel.querySelector('#prop-target') as HTMLElement;
    header.textContent = this.selection.length === 0 ? 'No selection' : this.title ?? (this.selection.length === 1 ? this.selection[0]! : `${this.selection.length} controls`);
    header.dataset.id = this.selection.join(' ');
    this.renderHeader();
    for (const tab of this.panel.querySelectorAll<HTMLElement>('.prop-tab')) {
      tab.setAttribute('aria-selected', String(tab.id === `prop-tab-${this.tab}`));
    }

    for (const button of this.panel.querySelectorAll<HTMLElement>('.prop-order')) {
      button.setAttribute('aria-pressed', String(button.id === `prop-order-${this.order}`));
    }

    (this.panel.querySelector('#prop-show-all') as HTMLElement).setAttribute('aria-pressed', String(this.showAll));
    const list = this.panel.querySelector('#prop-list') as HTMLElement;
    list.replaceChildren();
    // The inline editors this redraw shows are kept; the others close at its end (Phase 16d).
    this.inline.begin();
    list.dataset.count = String(this.tab === 'properties' ? this.properties.length : this.events.length);
    list.dataset.order = this.order;
    if (this.tab === 'events') {
      if (this.events.length === 0 && this.selection.length > 0) {
        const note = document.createElement('p');
        note.className = 'prop-note';
        note.textContent = this.selection.length > 1 ? 'Select one control to wire its events.' : 'Events need a code-behind: the document has no x:Class.';
        list.append(note);
      }

      for (const e of this.events.filter(e => e.name.toLowerCase().includes(this.filter))) list.append(this.eventRow(e));
      this.inline.end();
      refocus(list);
      return;
    }

    // The Name is the header's box, not a row (as in Visual Studio).
    const shown = this.properties.filter(p => p.name !== 'Name' && p.name.toLowerCase().includes(this.filter));
    if (this.order === 'name') {
      shown.sort((a, b) => a.name.localeCompare(b.name));
      for (const p of shown) this.appendRow(list, p);
    } else if (this.order === 'source') {
      // Arrange by source (Phase 16n): local values, bindings, resources, other expressions, style, inherited, default.
      for (const group of SOURCE_GROUPS) {
        const rows = shown.filter(p => sourceGroup(p) === group).sort((a, b) => a.name.localeCompare(b.name));
        if (rows.length === 0) continue;
        const heading = document.createElement('h3');
        heading.textContent = group;
        heading.dataset.group = group;
        list.append(heading);
        for (const p of rows) this.appendRow(list, p);
      }
    } else {
      let category: string | undefined;
      // Searching opens the drawer, so what matches is visible.
      const open = this.drawerOpen || this.filter !== '';
      for (const p of shown) {
        if (p.category !== category) {
          category = p.category;
          const heading = document.createElement('h3');
          heading.dataset.category = category;
          if (category === DRAWER) {
            // Rows outside the common categories: a drawer, closed until opened (Phase 16n).
            const toggle = document.createElement('button');
            toggle.type = 'button';
            toggle.className = 'prop-drawer';
            toggle.id = 'prop-drawer';
            toggle.setAttribute('aria-expanded', String(open));
            toggle.textContent = `${open ? '▾' : '▸'} ${category}`;
            toggle.addEventListener('click', () => {
              this.drawerOpen = !open;
              this.render();
            });
            heading.append(toggle);
          } else {
            heading.textContent = category;
          }

          list.append(heading);
          // A category editor (Phase 16d) sits above its category's properties, for one element.
          const editor = this.categories.find(c => c.name === category)?.editor;
          if (editor && this.selection.length === 1 && (category !== DRAWER || open)) {
            list.append(this.inline.category(this.selection[0]!, category, editor));
            // Under the Text block, the element's whole font and the font editor.
            if (category === 'Text' && hasFont(this.properties)) list.append(fontRow(this.properties, values => void this.setMany(values)));
          }
        }

        if (category === DRAWER && !open) continue;
        // The rows a category editor takes over are listed only with Show all on, or when searching.
        if (p.categoryEditor && !this.showAll && this.filter === '' && this.selection.length === 1) continue;
        this.appendRow(list, p);
      }
    }

    this.inline.end();
    refocus(list);
  }

  // The header: the type's icon and name, and the Name box (disabled for several elements or none).
  private renderHeader(): void {
    const name = this.panel.querySelector('#prop-name') as HTMLInputElement;
    const type = this.panel.querySelector('#prop-type') as HTMLElement;
    const iconHolder = this.panel.querySelector('#prop-icon') as HTMLElement;
    const single = this.selection.length === 1;
    type.textContent = this.selection.length === 0 ? '' : single ? this.typeName ?? '' : 'Multiple elements';
    iconHolder.replaceChildren(...(single && this.typeName ? [icon(iconKey(this.typeName))] : []));
    iconHolder.dataset.icon = single && this.typeName ? iconKey(this.typeName) : '';
    name.disabled = !single;
    // Not while the user is typing a name.
    if (document.activeElement === name && name.value !== name.dataset.shown) return;
    const shown = single ? this.componentName ?? '' : '';
    name.value = shown;
    name.dataset.shown = shown;
  }

  // A row, and for an object value shown open, its object's properties as sub-rows (Phase 16n).
  private appendRow(list: HTMLElement, p: PropertyInfo): void {
    list.append(this.propertyRow(p, this.selection, 0));
    // An extended editor's drop-down, open below its row (Phase 16d).
    if (p.extendedEditor === true && this.selection.length === 1 && this.extendedOpen.has(p.name)) {
      const componentId = this.selection[0]!;
      list.append(this.inline.extended(componentId, p.name, {
        pinned: this.extendedPinned.has(p.name),
        pin: pinned => {
          if (pinned) this.extendedPinned.add(p.name);
          else this.extendedPinned.delete(p.name);
          this.render();
        },
        expand: () => {
          this.closeExtended(p.name);
          void EditorDialog.open(this.connection, this.documentId, componentId, p.name, this.onError, true, this.title).catch(e => this.onError(e instanceof Error ? e.message : String(e)));
        },
        close: () => this.closeExtended(p.name),
      }));
    }

    const rows = p.objectId && this.expandedObjects.has(p.name) ? this.subRows.get(p.objectId) : undefined;
    if (!rows || !p.objectId) return;
    const group = document.createElement('div');
    group.className = 'prop-subrows';
    group.dataset.owner = p.name;
    group.setAttribute('role', 'group');
    group.setAttribute('aria-label', `${p.name} (${p.objectType ?? ''})`);
    for (const sub of rows.filter(r => r.name !== 'Name')) group.append(this.propertyRow(sub, [p.objectId], 1));
    list.append(group);
  }

  private propertyRow(p: PropertyInfo, targets: readonly string[], depth: number): HTMLElement {
    const row = document.createElement('div');
    row.className = 'prop-row';
    row.dataset.name = p.name;
    row.dataset.source = p.valueSource;
    row.dataset.group = sourceGroup(p);
    if (depth > 0) row.dataset.depth = String(depth);

    const bound = parseBinding(p.displayValue ?? undefined) !== undefined;
    if (bound) row.dataset.bound = 'true';
    // The marker is Visual Studio's "Advanced options" button: Reset, data binding, resources (Phase 15b, 16n); with
    // several elements Reset and the resource items act on all of them.
    const single = targets.length === 1;
    const marker = document.createElement('button');
    marker.className = 'prop-source';
    marker.title = `${p.valueSource} value: advanced options`;
    marker.type = 'button';
    marker.setAttribute('aria-label', `Advanced options for ${p.name}`);
    marker.setAttribute('aria-haspopup', 'menu');
    marker.addEventListener('click', () => void this.openMarkerMenu(p, marker, targets, undefined, depth > 0));
    const label = document.createElement('label');
    label.textContent = p.name;
    label.title = `${p.name} (${p.type}): ${p.valueSource}`;
    const id = `prop-${depth > 0 ? 'sub-' : ''}${p.name.replace(/\W/g, '-')}`;
    label.htmlFor = id;

    const different = p.displayValue === undefined || p.displayValue === null ? (targets.length > 1 ? '(different)' : '') : '';
    const origin = this.properties.find(o => o.name === 'RenderTransformOrigin');
    const editor = createEditor(p, id, text => void this.set(p.name, text, targets), different, this.editorState, {
      commitMarkup: markup => void this.setMarkup(p.name, markup, targets),
      images: () => this.connection.request('project/images', { documentId: this.documentId }),
      brushResources: single ? () => this.resources(targets[0]!, p.name, true) : undefined,
      setTransform: values => void this.request('property/setTransform', { documentId: this.documentId, componentIds: [...targets], name: p.name, values }),
      setOther: (name, text) => void this.set(name, text, targets),
      transformOrigin: depth === 0 ? origin?.displayValue ?? undefined : undefined,
      openFont: depth === 0 ? (host, anchor) => openFontEditor(host, anchor, this.properties, values => void this.setMany(values, targets)) : undefined,
    });
    row.dataset.editor = editorKind(p);
    for (const control of editor.element.querySelectorAll<HTMLInputElement | HTMLButtonElement | HTMLSelectElement>('input, button, select')) control.disabled = p.isReadOnly;
    if (editor.element instanceof HTMLInputElement || editor.element instanceof HTMLSelectElement) editor.element.disabled = p.isReadOnly;
    row.append(marker, label, editor.element);
    if (p.designTimeValue !== undefined && p.designTimeValue !== null) {
      // A d: value (Phase 16p) overrides the property on the surface: the row names it, marked as design-time.
      row.dataset.designTime = 'true';
      const badge = document.createElement('span');
      badge.className = 'prop-design-time';
      badge.textContent = `d: ${p.designTimeValue}`;
      badge.title = `Design-time value (d:${p.name}), shown in the designer only: ${p.designTimeValue}`;
      row.append(badge);
    }

    // Right-click opens the marker's menu at the pointer, as in Visual Studio's Properties window (Phase 16p).
    row.addEventListener('contextmenu', e => {
      e.preventDefault();
      void this.openMarkerMenu(p, marker, targets, { x: e.clientX, y: e.clientY }, depth > 0);
    });

    if (p.hasEditor && single) {
      const more = document.createElement('button');
      more.type = 'button';
      more.className = 'prop-editor';
      more.textContent = '…';
      more.title = `Edit ${p.name}`;
      if (p.extendedEditor === true && depth === 0) {
        // An extended editor (Phase 16d): "…" is a drop-down button that opens its editor below the row.
        const open = this.extendedOpen.has(p.name);
        more.classList.add('prop-extended');
        more.setAttribute('aria-haspopup', 'dialog');
        more.setAttribute('aria-expanded', String(open));
        more.addEventListener('click', () => {
          if (open) {
            this.closeExtended(p.name);
            return;
          }

          // One drop-down open at a time, besides the pinned ones.
          for (const name of [...this.extendedOpen]) if (!this.extendedPinned.has(name)) this.extendedOpen.delete(name);
          this.extendedOpen.add(p.name);
          this.render();
        });
      } else {
        more.addEventListener('click', () => this.openEditor(targets[0]!, p.name, this.title, more));
      }

      row.append(more);
    }

    // An object value (Phase 16n): its properties as sub-rows, and "New" to create one.
    if (p.objectId && depth === 0 && !['brush', 'transform'].includes(editorKind(p))) {
      const open = this.expandedObjects.has(p.name);
      const expand = document.createElement('button');
      expand.type = 'button';
      expand.className = 'prop-subexpand';
      expand.textContent = open ? '▾' : '▸';
      expand.setAttribute('aria-expanded', String(open));
      expand.setAttribute('aria-label', `${open ? 'Hide' : 'Show'} the properties of ${p.objectType ?? p.name}`);
      expand.addEventListener('click', () => {
        if (open) this.expandedObjects.delete(p.name);
        else this.expandedObjects.add(p.name);
        this.refresh();
      });
      editor.element.before(expand);
      row.classList.add('has-object');
    }

    if (p.canCreate && depth === 0) {
      const create = document.createElement('button');
      create.type = 'button';
      create.className = 'prop-new';
      create.textContent = 'New';
      create.title = `New ${p.name}`;
      create.setAttribute('aria-haspopup', 'listbox');
      create.addEventListener('click', () => void this.openNewPicker(p, row, targets));
      row.append(create);
    }

    if (p.valueSource === 'local' || p.valueSource === 'expression' || p.isSet === true) {
      const reset = document.createElement('button');
      reset.type = 'button';
      reset.className = 'prop-reset';
      reset.textContent = '×';
      reset.title = `Reset ${p.name}`;
      reset.setAttribute('aria-label', `Reset ${p.name}`);
      reset.addEventListener('click', () => void this.set(p.name, undefined, targets));
      row.append(reset);
    }

    return row;
  }

  // "New" (Phase 16n): the types assignable to the property; the one picked is written as a property element and its
  // properties open as sub-rows.
  private async openNewPicker(p: PropertyInfo, row: HTMLElement, targets: readonly string[]): Promise<void> {
    const existing = row.querySelector('.new-picker');
    const close = (): void => {
      row.querySelector('.new-picker')?.remove();
      row.dispatchEvent(new Event(EDITOR_CLOSED, { bubbles: true }));
    };
    if (existing) {
      close();
      return;
    }

    // The class makes the grid hold its redraw while the list is open, like the colour picker.
    const picker = document.createElement('div');
    picker.className = 'new-picker color-picker';
    picker.setAttribute('role', 'dialog');
    picker.setAttribute('aria-label', `New ${p.name}`);
    picker.addEventListener('keydown', e => {
      if (e.key === 'Escape') close();
    });
    const filter = document.createElement('input');
    filter.type = 'search';
    filter.className = 'new-filter';
    filter.placeholder = 'Search types';
    const list = document.createElement('div');
    list.className = 'new-types';
    list.setAttribute('role', 'listbox');
    picker.append(filter, list);
    row.append(picker);
    // Under the New button, its right edge on the button's (not at the row's left end), kept inside the panel.
    const button = row.querySelector<HTMLElement>('.prop-new');
    if (button) {
      picker.style.top = `${button.offsetTop + button.offsetHeight + 2}px`;
      picker.style.left = `${Math.max(0, button.offsetLeft + button.offsetWidth - picker.offsetWidth)}px`;
    }
    keepInside(picker);
    let types: { typeId: string; name: string }[];
    try {
      types = (await this.connection.request('property/newTypes', { documentId: this.documentId, componentId: targets[0]!, name: p.name })).types;
    } catch (e) {
      list.textContent = e instanceof Error ? e.message : String(e);
      return;
    }

    const fill = (): void => {
      list.replaceChildren();
      const f = filter.value.trim().toLowerCase();
      for (const t of types.filter(t => !f || t.name.toLowerCase().includes(f)).slice(0, 200)) {
        const option = document.createElement('button');
        option.type = 'button';
        option.className = 'new-type';
        option.setAttribute('role', 'option');
        option.dataset.type = t.name;
        option.textContent = t.name;
        option.title = t.typeId;
        option.addEventListener('click', () => {
          close();
          this.expandedObjects.add(p.name);
          void this.request('property/new', { documentId: this.documentId, componentIds: [...targets], name: p.name, typeId: t.typeId });
        });
        list.append(option);
      }

      list.dataset.items = String(list.childElementCount);
      if (types.length === 0) list.textContent = 'No type can be created here.';
    };
    filter.addEventListener('input', fill);
    fill();
    filter.focus();
  }

  private closeExtended(name: string): void {
    this.extendedOpen.delete(name);
    this.extendedPinned.delete(name);
    this.render();
  }

  private eventRow(e: EventInfo): HTMLElement {
    const row = document.createElement('div');
    row.className = 'prop-row event-row';
    row.dataset.name = e.name;
    const label = document.createElement('label');
    label.textContent = e.name;
    const id = `event-${e.name}`;
    label.htmlFor = id;
    const text = document.createElement('input');
    text.type = 'text';
    text.id = id;
    text.value = e.handler ?? '';
    text.dataset.shown = text.value;
    text.placeholder = 'Double-click to create';
    text.spellcheck = false;
    const create = (handler?: string): void => void this.createHandler(e.name, handler);
    text.addEventListener('dblclick', () => create(text.value || undefined));
    text.addEventListener('keydown', ev => {
      if (ev.key === 'Enter') {
        create(text.value || undefined);
        text.blur();
      }
    });
    row.append(document.createElement('span'), label, text);
    return row;
  }

  private async set(name: string, text: string | undefined, targets: readonly string[] = this.selection): Promise<void> {
    await this.request('property/set', { documentId: this.documentId, componentIds: [...targets], name, text });
  }

  // Several values in one step (the font editor's family, size, weight, style and decorations).
  private async setMany(values: PropertyValue[], targets: readonly string[] = this.selection): Promise<void> {
    await this.request('property/setMany', { documentId: this.documentId, componentIds: [...targets], values });
  }

  // A value written as a property element (a gradient brush, Phase 9e).
  private async setMarkup(name: string, markup: string, targets: readonly string[] = this.selection): Promise<void> {
    await this.request('property/set', { documentId: this.documentId, componentIds: [...targets], name, markup });
  }

  // One request that changes the source; errors go to the status line, and the grid reads the values again.
  private async request<M extends 'property/set' | 'property/setMany' | 'property/setTransform' | 'property/new' | 'property/convertToLocal'>(method: M, params: Parameters<DesignerConnection['request']>[1] & object): Promise<void> {
    try {
      await (this.connection.request as (m: string, p: unknown) => Promise<unknown>)(method, params);
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }

    this.refresh();
  }

  // The keyed resources in scope that fit a property, and with system, the system resources that fit it.
  private async resources(componentId: string, name: string, system: boolean): Promise<ResourceInfo[]> {
    if (name.includes('.') && !system) return [];
    const { resources } = await this.connection.request('binding/resources', { documentId: this.documentId, componentId, propertyName: name, includeSystem: system || undefined });
    return resources;
  }

  // The marker's menu (Visual Studio's "Advanced options"; Phases 15b, 16n): Reset, Create/Edit Data Binding…,
  // Custom Expression…, Convert to Local Value, Convert to New Resource…, Local Resource ▸ Static/Dynamic ▸ keys,
  // System Resource ▸ keys, Edit Resource…, Go To Source. With several elements, Reset, Custom Expression, Convert to
  // Local Value and the resource items act on all of them; Set/Clear Design-Time Value (Phase 16p) write d:Name. A
  // right-click on the row opens it at the pointer (at). A sub-row (an object value's property) has no design-time value.
  private async openMarkerMenu(shown: PropertyInfo, button: HTMLElement, targets: readonly string[], at?: { x: number; y: number }, subRow = false): Promise<void> {
    const componentId = targets[0];
    if (componentId === undefined) return;
    // The row as it is now, not as it was drawn: an edit may have changed it before the grid redrew (Phase 16n).
    let p = shown;
    try {
      const { properties } = await this.connection.request('property/list', { documentId: this.documentId, componentIds: [...targets] });
      p = properties.find(r => r.name === shown.name) ?? shown;
    } catch {
      // the row as drawn
    }

    const bound = parseBinding(p.displayValue ?? undefined) !== undefined;
    const single = targets.length === 1;
    // With several elements, Reset is offered when any of them sets the property (and resets those).
    const local = p.valueSource === 'local' || p.valueSource === 'expression' || p.isSet === true;
    const attached = p.name.includes('.');
    let keyed: ResourceInfo[] = [];
    let system: ResourceInfo[] = [];
    if (!p.isReadOnly && p.name !== 'x:Uid') {
      try {
        const all = await this.resources(componentId, p.name, true);
        keyed = all.filter(r => r.isSystem !== true);
        system = all.filter(r => r.isSystem === true);
      } catch {
        // no resources
      }
    }

    const display = (p.displayValue ?? '').trim();
    const current = resourceOf(display);
    const group = sourceGroup(p);
    const isValue = p.valueSource === 'local' && !display.startsWith('{');
    const canLocate = single && this.reveal !== undefined;
    const keys = (kind: 'StaticResource' | 'DynamicResource'): MenuEntry[] => keyed.map(r => ({
      command: `use:${kind}:${r.key}`, label: r.key, checked: current?.kind === kind && current.key === r.key,
    }));
    const entries: MenuEntry[] = [
      { command: 'reset', label: 'Reset', disabled: !local || p.isReadOnly },
      { command: 'binding', label: bound ? 'Edit Data Binding…' : 'Create Data Binding…', disabled: p.isBindable !== true || !single },
      { command: 'custom', label: 'Custom Expression…', disabled: p.isReadOnly },
      { command: '', label: '', separator: true },
      { command: 'tolocal', label: 'Convert to Local Value', disabled: p.isReadOnly || (group !== 'Binding' && group !== 'Resource' && group !== 'Other expression') },
      { command: 'convert', label: 'Convert to New Resource…', disabled: !single || !isValue || attached || p.isReadOnly },
      {
        command: '', label: 'Local Resource', disabled: keyed.length === 0,
        submenu: [
          { command: '', label: 'StaticResource', submenu: keys('StaticResource') },
          { command: '', label: 'DynamicResource', submenu: keys('DynamicResource') },
        ],
      },
      {
        command: '', label: 'System Resource', disabled: system.length === 0,
        submenu: system.map(r => ({ command: `system:${r.key}`, label: r.key, checked: r.markup === display })),
      },
      { command: 'editresource', label: 'Edit Resource…', disabled: !canLocate || current === undefined },
      { command: '', label: '', separator: true },
      { command: 'source', label: 'Go To Source', disabled: !canLocate || !local },
      { command: '', label: '', separator: true },
      // Design-time values (Phase 16p): d:Name, shown in the designer only.
      { command: 'design-time', label: 'Set Design-Time Value…', disabled: p.isReadOnly || subRow },
      { command: 'clear-design-time', label: 'Clear Design-Time Value', disabled: subRow || p.designTimeValue === undefined || p.designTimeValue === null },
    ];
    const r = button.getBoundingClientRect();
    this.menu.open(entries, at?.x ?? r.left, at?.y ?? r.bottom, command => {
      if (command === 'design-time') void this.setDesignTime(p, targets);
      else if (command === 'clear-design-time') void this.writeDesignTime(p.name, undefined, targets);
      else if (command === 'reset') void this.set(p.name, undefined, targets);
      else if (command === 'binding') void this.openBinding(p, componentId);
      else if (command === 'custom') void this.customExpression(p, targets);
      else if (command === 'tolocal') void this.request('property/convertToLocal', { documentId: this.documentId, componentIds: [...targets], name: p.name });
      else if (command === 'convert') void this.convert(p, componentId);
      else if (command === 'editresource') void this.locate(p, componentId, true);
      else if (command === 'source') void this.locate(p, componentId, false);
      else if (command.startsWith('use:')) {
        const [, kind, ...key] = command.split(':');
        void this.set(p.name, `{${kind} ${key.join(':')}}`, targets);
      } else if (command.startsWith('system:')) {
        const resource = system.find(s => s.key === command.slice(7));
        if (resource?.markup) void this.set(p.name, resource.markup, targets);
      }
    });
  }

  // Custom Expression: any markup extension (or value) typed by the user.
  private async customExpression(p: PropertyInfo, targets: readonly string[]): Promise<void> {
    const text = await askText(`Custom Expression for ${p.name}`, (p.displayValue ?? '').trim().startsWith('{') ? p.displayValue ?? '' : '{}');
    if (text === undefined) return;
    await this.set(p.name, text.trim() === '' ? undefined : text.trim(), targets);
  }

  // Go To Source and Edit Resource: the server finds the text; the page shows it (the XAML pane, or the IDE's editor).
  private async locate(p: PropertyInfo, componentId: string, resource: boolean): Promise<void> {
    try {
      const location = await this.connection.request('property/locate', { documentId: this.documentId, componentId, name: p.name, resource: resource || undefined });
      this.panel.dataset.lastLocation = `${location.line}:${location.column}`;
      this.reveal?.(location);
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }
  }

  private readonly menu = new ContextMenu();

  // Set Design-Time Value…: the text of d:Name, starting from the current design-time value or the property's value.
  private async setDesignTime(p: PropertyInfo, targets: readonly string[]): Promise<void> {
    const text = await askDesignTimeValue(p.name, p.designTimeValue ?? p.displayValue ?? '');
    if (text !== undefined) await this.writeDesignTime(p.name, text, targets);
  }

  private async writeDesignTime(name: string, text: string | undefined, targets: readonly string[]): Promise<void> {
    try {
      await this.connection.request('property/set', { documentId: this.documentId, componentIds: [...targets], name, text, designTime: true });
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }

    this.refresh();
  }

  // Convert to New Resource: the key, then one request; the property then refers to the resource.
  private async convert(p: PropertyInfo, componentId: string): Promise<void> {
    const places = (await this.connection.request('resource/targets', { documentId: this.documentId, componentId }).catch(() => ({ targets: [] }))).targets;
    const choice = await askResource({ title: 'Create Resource', key: '', canApplyToAll: false, optionalKey: true, places }).catch(() => undefined);
    if (!choice) return;
    try {
      await this.connection.request('resource/create', {
        documentId: this.documentId, componentId, kind: 'convert', propertyName: p.name, key: choice.key || undefined, targetPath: choice.targetPath,
        ...(choice.ownerId !== undefined ? { ownerId: choice.ownerId } : {}),
      });
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }

    this.refresh();
  }

  // The binding editor (Phase 9d) for one property of the selected component.
  private async openBinding(p: PropertyInfo, componentId: string): Promise<void> {
    try {
      await BindingDialog.open(this.connection, this.documentId, { componentId, property: p.name, current: p.valueSource === 'expression' ? p.displayValue ?? undefined : undefined }, async text => {
        await this.connection.request('property/set', { documentId: this.documentId, componentIds: [componentId], name: p.name, text: text ?? undefined });
        this.refresh();
      });
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }
  }

  private async createHandler(name: string, handler?: string): Promise<void> {
    if (this.selection.length !== 1) return;
    try {
      const result = await this.connection.request('event/create', { documentId: this.documentId, componentId: this.selection[0]!, name, handler });
      this.panel.dataset.lastHandler = `${result.handler} ${result.codePath}:${result.line}`;
      // As Visual Studio does, the code-behind opens at the handler (Phase 16q).
      this.openHandler?.(result.handler, handlerLocation(result));
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }

    this.refresh();
  }
}

/** A small dialog with one text box (Custom Expression); resolves with the text, or undefined when cancelled. */
export function askText(title: string, value: string): Promise<string | undefined> {
  return new Promise(resolve => {
    const dialog = document.createElement('dialog');
    dialog.className = 'resource-dialog';
    dialog.id = 'custom-expression-dialog';
    dialog.setAttribute('aria-label', title);
    const form = document.createElement('form');
    form.method = 'dialog';
    const heading = document.createElement('h2');
    heading.textContent = title;
    const box = document.createElement('input');
    box.type = 'text';
    box.id = 'custom-expression';
    box.value = value;
    box.spellcheck = false;
    box.autocomplete = 'off';
    box.setAttribute('aria-label', title);
    const buttons = document.createElement('div');
    buttons.className = 'resource-buttons';
    const ok = document.createElement('button');
    ok.type = 'submit';
    ok.value = 'ok';
    ok.id = 'custom-expression-ok';
    ok.textContent = 'OK';
    const cancel = document.createElement('button');
    cancel.type = 'submit';
    cancel.value = 'cancel';
    cancel.textContent = 'Cancel';
    buttons.append(ok, cancel);
    form.append(heading, box, buttons);
    dialog.append(form);
    document.body.append(dialog);
    dialog.addEventListener('close', () => {
      const result = dialog.returnValue === 'ok' ? box.value : undefined;
      dialog.remove();
      resolve(result);
    });
    dialog.showModal();
    box.focus();
    box.select();
  });
}

function selectionOf(box: HTMLInputElement): { value: string; start: number; end: number; direction: 'forward' | 'backward' | 'none' } | undefined {
  try {
    if (box.selectionStart === null || box.selectionEnd === null) return undefined;
    return { value: box.value, start: box.selectionStart, end: box.selectionEnd, direction: box.selectionDirection ?? 'none' };
  } catch {
    return undefined;
  }
}
