// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { BindingMember, OutlineNode, ResourceInfo } from '../../protocol-ts/src/protocol';
import { BINDING_MODES, formatBinding, parseBinding, resourceLabel, UPDATE_TRIGGERS, type BindingSource, type BindingSpec } from './binding';
import type { DesignerConnection } from './connection';
import { icon } from './icons';

/** What the dialog binds: one property of one component. */
export interface BindingTarget {
  componentId: string;
  property: string;
  /** The property's current source text, if set (a `{Binding …}` is read back into the fields). */
  current: string | undefined;
}

/**
 * The binding editor (Phase 9d), like Visual Studio's Create Data Binding: the source (the data context, another
 * element by name, the element itself, an ancestor by type, or a resource), the path picked from the source's
 * members (the design-time data context's type, or the element's own type), mode, update trigger, converter, string
 * format, fallback and null values, and the resulting markup. OK writes it as the property's value; Remove resets it.
 */
export class BindingDialog {
  private readonly dialog: HTMLDialogElement;
  private spec: BindingSpec = { path: '', source: { kind: 'dataContext' } };
  private nodes: OutlineNode[] = [];
  private resources: ResourceInfo[] = [];
  private browsePath = '';
  private members: BindingMember[] = [];
  private generation = 0;
  // Whether the property is bound already (Edit Data Binding…) rather than given a new binding.
  private editing = false;
  // The binding as the dialog first wrote it, to tell whether OK changes anything.
  private original = '';

  private constructor(
    private readonly connection: DesignerConnection,
    private readonly documentId: number,
    private readonly target: BindingTarget,
    private readonly commit: (text: string | null) => Promise<void>,
  ) {
    this.dialog = document.createElement('dialog');
    this.dialog.id = 'binding-dialog';
    this.dialog.setAttribute('aria-label', `Data binding for ${target.property}`);
  }

  /** Opens the dialog; resolves when it closes. */
  static async open(connection: DesignerConnection, documentId: number, target: BindingTarget, commit: (text: string | null) => Promise<void>): Promise<void> {
    document.getElementById('binding-dialog')?.remove();
    const d = new BindingDialog(connection, documentId, target, commit);
    const existing = parseBinding(target.current);
    d.editing = existing !== undefined;
    d.spec = existing ?? { path: '', source: { kind: 'dataContext' } };
    d.original = formatBinding(d.spec);
    d.nodes = (await connection.request('document/outline', { documentId })).nodes;
    try {
      d.resources = (await connection.request('binding/resources', { documentId, componentId: target.componentId })).resources;
    } catch {
      d.resources = [];
    }

    d.build();
    document.body.append(d.dialog);
    d.dialog.showModal();
    await d.browse(d.parentPath(d.spec.path));
    await new Promise<void>(resolve => d.dialog.addEventListener('close', () => {
      d.dialog.remove();
      resolve();
    }, { once: true }));
  }

  private build(): void {
    const title = document.createElement('h2');
    title.textContent = `${this.editing ? 'Edit' : 'Create'} data binding: ${this.target.property}`;

    // Source. TemplatedParent only inside a template being edited (Phase 16q), or when the binding already says so.
    const inTemplate = this.templatedParent() !== undefined || this.spec.source.kind === 'templatedParent';
    const source = this.select('binding-source', 'Binding type', [
      ['dataContext', 'Data context'], ['element', 'Element name'], ['self', 'Self'], ['ancestor', 'Ancestor'], ['resource', 'Static resource'],
      ...(inTemplate ? [['templatedParent', 'Templated parent'] as [string, string]] : []), ['previousData', 'Previous data'],
      // A source the dialog does not model ({x:Reference}, {x:Static}) stays as written while it is chosen.
      ...(this.spec.source.kind === 'markup' ? [['markup', `Other: ${this.spec.source.text}`] as [string, string]] : []),
    ], this.spec.source.kind);
    const markup = this.spec.source.kind === 'markup' ? this.spec.source : undefined;
    const names = this.nodes.filter(n => n.name);
    const elementSelect = this.select('binding-element', 'Element', names.map(n => [n.name!, `${n.name} (${n.typeName})`]),
      this.spec.source.kind === 'element' ? this.spec.source.name : names[0]?.name ?? '');
    const ancestor = this.input('binding-ancestor', 'Ancestor type', this.spec.source.kind === 'ancestor' ? this.spec.source.type : 'Window');
    const resource = this.input('binding-resource', 'Resource key', this.spec.source.kind === 'resource' ? this.spec.source.key : '');
    const sourceDetail = (): void => {
      const kind = source.value;
      elementSelect.closest('label')!.hidden = kind !== 'element';
      ancestor.closest('label')!.hidden = kind !== 'ancestor';
      resource.closest('label')!.hidden = kind !== 'resource';
    };
    const readSource = (): BindingSource => {
      switch (source.value) {
        case 'element': return { kind: 'element', name: elementSelect.value };
        case 'self': return { kind: 'self' };
        case 'templatedParent': return { kind: 'templatedParent' };
        case 'previousData': return { kind: 'previousData' };
        case 'ancestor': return { kind: 'ancestor', type: ancestor.value.trim() || 'Window' };
        case 'resource': return { kind: 'resource', key: resource.value.trim() };
        case 'markup': return markup ?? { kind: 'dataContext' };
        default: return { kind: 'dataContext' };
      }
    };
    for (const control of [source, elementSelect]) {
      control.addEventListener('change', () => {
        this.spec.source = readSource();
        sourceDetail();
        this.update();
        void this.browse('');
      });
    }

    // The members of the ancestor type or the resource's object follow what is typed (Phase 16q).
    for (const control of [ancestor, resource]) {
      control.addEventListener('input', () => {
        this.spec.source = readSource();
        this.update();
      });
      control.addEventListener('change', () => void this.browse(''));
    }

    // Path: typed, or picked from the members of the source.
    const path = this.input('binding-path', 'Path', this.spec.path);
    path.addEventListener('input', () => {
      this.spec.path = path.value;
      this.update();
    });
    const where = document.createElement('p');
    where.id = 'binding-where';
    const list = document.createElement('div');
    list.id = 'binding-members';
    list.setAttribute('role', 'listbox');
    list.setAttribute('aria-label', 'Members');

    // Options.
    const mode = this.select('binding-mode', 'Mode', [['', 'Default'], ...BINDING_MODES.map(m => [m, m] as [string, string])], this.spec.mode ?? '');
    const trigger = this.select('binding-trigger', 'Update source trigger', [['', 'Default'], ...UPDATE_TRIGGERS.map(m => [m, m] as [string, string])], this.spec.updateSourceTrigger ?? '');
    const converter = this.input('binding-converter', 'Converter (resource key)', this.spec.converter ?? '');
    const parameter = this.input('binding-parameter', 'Converter parameter', this.spec.converterParameter ?? '');
    const culture = this.input('binding-culture', 'Converter culture', this.spec.converterCulture ?? '');
    // The keys in scope: converters for the converter, every resource for a static resource source.
    this.suggest(converter, 'binding-converters', this.resources.filter(r => r.isConverter));
    this.suggest(resource, 'binding-resources', this.resources);
    const format = this.input('binding-format', 'String format', this.spec.stringFormat ?? '');
    const fallback = this.input('binding-fallback', 'Fallback value', this.spec.fallbackValue ?? '');
    const nullValue = this.input('binding-null', 'Target null value', this.spec.targetNullValue ?? '');
    // More settings (Phase 16q), as Visual Studio's dialog has them.
    const delay = this.input('binding-delay', 'Delay (ms)', this.spec.delay ?? '');
    const flags: [string, string][] = [['', 'Default'], ['True', 'True'], ['False', 'False']];
    const dataErrors = this.select('binding-data-errors', 'Validates on data errors', flags, this.spec.validatesOnDataErrors ?? '');
    const exceptions = this.select('binding-exceptions', 'Validates on exceptions', flags, this.spec.validatesOnExceptions ?? '');
    const notify = this.select('binding-notify', 'Notify on validation error', flags, this.spec.notifyOnValidationError ?? '');
    const notifyErrors = this.select('binding-notify-errors', 'Validates on notify data errors', flags, this.spec.validatesOnNotifyDataErrors ?? '');
    const sourceUpdated = this.select('binding-source-updated', 'Notify on source updated', flags, this.spec.notifyOnSourceUpdated ?? '');
    const targetUpdated = this.select('binding-target-updated', 'Notify on target updated', flags, this.spec.notifyOnTargetUpdated ?? '');
    const isAsync = this.select('binding-async', 'Is async', flags, this.spec.isAsync ?? '');
    const group = this.input('binding-group', 'Binding group name', this.spec.bindingGroupName ?? '');
    const options: [HTMLInputElement | HTMLSelectElement, keyof BindingSpec][] = [
      [mode, 'mode'], [trigger, 'updateSourceTrigger'], [converter, 'converter'], [format, 'stringFormat'], [fallback, 'fallbackValue'], [nullValue, 'targetNullValue'],
      [delay, 'delay'], [dataErrors, 'validatesOnDataErrors'], [exceptions, 'validatesOnExceptions'], [notify, 'notifyOnValidationError'],
      [parameter, 'converterParameter'], [culture, 'converterCulture'], [notifyErrors, 'validatesOnNotifyDataErrors'], [sourceUpdated, 'notifyOnSourceUpdated'],
      [targetUpdated, 'notifyOnTargetUpdated'], [isAsync, 'isAsync'], [group, 'bindingGroupName'],
    ];
    for (const [control, key] of options) {
      control.addEventListener(control instanceof HTMLSelectElement ? 'change' : 'input', () => {
        const v = control.value.trim();
        if (v === '') delete this.spec[key];
        else (this.spec as unknown as Record<string, string>)[key] = v;
        this.update();
      });
    }

    const preview = document.createElement('output');
    preview.id = 'binding-preview';

    const buttons = document.createElement('div');
    buttons.className = 'binding-buttons';
    const button = (id: string, label: string, run: () => void): HTMLButtonElement => {
      const b = document.createElement('button');
      b.type = 'button';
      b.id = id;
      b.textContent = label;
      b.addEventListener('click', run);
      buttons.append(b);
      return b;
    };
    const remove = button('binding-remove', 'Remove binding', () => void this.finish(null));
    remove.hidden = parseBinding(this.target.current) === undefined;
    button('binding-cancel', 'Cancel', () => this.dialog.close());
    button('binding-ok', 'OK', () => void this.ok()).classList.add('primary');

    const sourceBox = this.group('Source', source, elementSelect, ancestor, resource);
    const pathBox = this.group('Path', path, where, list);
    const optionBox = this.group('Options', mode, trigger, converter, parameter, culture, format, fallback, nullValue);
    const moreBox = this.group('More settings', delay, dataErrors, exceptions, notify, notifyErrors, sourceUpdated, targetUpdated, isAsync, group);
    moreBox.id = 'binding-more';
    this.dialog.append(title, sourceBox, pathBox, optionBox, moreBox, preview, buttons);
    this.dialog.addEventListener('keydown', e => {
      if (e.key === 'Enter' && (e.target as HTMLElement).tagName === 'INPUT') {
        e.preventDefault();
        void this.ok();
      }
    });
    sourceDetail();
    this.update();
  }

  private update(): void {
    this.dialog.querySelector<HTMLOutputElement>('#binding-preview')!.value = formatBinding(this.spec);
    this.dialog.dataset.source = this.spec.source.kind;
  }

  // The members at a path of the source: the data context's type, or an element's own type (by name, or itself).
  private async browse(path: string): Promise<void> {
    const generation = ++this.generation;
    const list = this.dialog.querySelector<HTMLElement>('#binding-members')!;
    const where = this.dialog.querySelector<HTMLElement>('#binding-where')!;
    const s = this.spec.source;
    const sourceComponentId = s.kind === 'self' ? this.target.componentId
      : s.kind === 'element' ? this.nodes.find(n => n.name === s.name)?.componentId
        : s.kind === 'templatedParent' ? this.templatedParent()
          : undefined;
    // An ancestor's type is found in the live tree above the element, a resource's object as the element finds it
    // (Phase 16q); PreviousData is an item of the same data as the context.
    const extra = s.kind === 'ancestor' ? { ancestorType: s.type, ...(s.level && s.level > 1 ? { ancestorLevel: s.level } : {}) }
      : s.kind === 'resource' ? { resourceKey: s.key }
        : {};
    if (s.kind === 'markup' || (s.kind === 'element' || s.kind === 'templatedParent') && !sourceComponentId || (s.kind === 'resource' && s.key === '') || (s.kind === 'ancestor' && s.type === '')) {
      list.replaceChildren();
      where.textContent = 'Type the path; its members are not known at design time.';
      list.dataset.items = '0';
      return;
    }

    try {
      const r = await this.connection.request('binding/members', {
        documentId: this.documentId, componentId: this.target.componentId, path, ...(sourceComponentId ? { sourceComponentId } : {}), ...extra,
      });
      if (generation !== this.generation) return;
      this.browsePath = path;
      this.members = r.members;
      const type = r.contextTypeName?.slice(r.contextTypeName.lastIndexOf('.') + 1);
      where.textContent = !type
        ? 'No design-time data context: set one in the Data panel to pick members, or type the path.'
        : `${type}${path ? ` › ${path.split('.').join(' › ')}` : ''}${r.pathTypeName && path ? ` (${r.pathTypeName})` : ''}`;
      this.renderMembers();
    } catch {
      if (generation !== this.generation) return;
      where.textContent = s.kind === 'ancestor' ? `No ${s.type} above the element on the surface; type the path.`
        : s.kind === 'resource' ? `The element finds no resource '${s.key}'; type the path.`
          : 'The members could not be read; type the path.';
      list.replaceChildren();
      list.dataset.items = '0';
    }
  }

  private renderMembers(): void {
    const list = this.dialog.querySelector<HTMLElement>('#binding-members')!;
    list.replaceChildren();
    if (this.browsePath !== '') {
      const up = document.createElement('button');
      up.type = 'button';
      up.className = 'binding-member binding-up';
      up.textContent = '‹ Up';
      up.addEventListener('click', () => void this.browse(this.parentPath(this.browsePath)));
      list.append(up);
    }

    for (const m of this.members) {
      const full = this.browsePath === '' ? m.name : `${this.browsePath}.${m.name}`;
      const row = document.createElement('button');
      row.type = 'button';
      row.className = 'binding-member';
      row.setAttribute('role', 'option');
      row.dataset.path = full;
      row.setAttribute('aria-selected', String(full === this.spec.path));
      row.append(icon(m.kind === 'collection' ? 'listbox' : m.kind === 'object' ? 'grid' : m.typeName.startsWith('bool') ? 'checkbox' : 'textbox'));
      const name = document.createElement('span');
      name.textContent = m.name;
      const type = document.createElement('span');
      type.className = 'binding-member-type';
      type.textContent = m.typeName + (m.isReadOnly ? ' (read-only)' : '');
      // Cut short with an ellipsis in a narrow dialog; the whole type in the tooltip.
      type.title = type.textContent;
      row.append(name, type);
      if (m.kind === 'object') {
        const into = document.createElement('span');
        into.className = 'binding-into';
        into.textContent = '›';
        into.title = `Members of ${m.name}`;
        into.addEventListener('click', e => {
          e.stopPropagation();
          void this.browse(full);
        });
        row.append(into);
      }

      row.addEventListener('click', () => {
        this.spec.path = full;
        this.dialog.querySelector<HTMLInputElement>('#binding-path')!.value = full;
        // A read-only member cannot take a two-way binding.
        if (m.isReadOnly && !this.spec.mode) {
          this.spec.mode = 'OneWay';
          this.dialog.querySelector<HTMLSelectElement>('#binding-mode')!.value = 'OneWay';
        }

        this.update();
        this.renderMembers();
      });
      row.addEventListener('dblclick', () => {
        if (m.kind === 'object') void this.browse(full);
        else void this.ok();
      });
      list.append(row);
    }

    list.dataset.items = String(this.members.length);
  }

  // The control whose template the target is a part of (a template being edited; Phase 16q), if any.
  private templatedParent(): string | undefined {
    return this.nodes.find(n => n.componentId === this.target.componentId)?.templateOf;
  }

  private parentPath(path: string): string {
    const dot = path.lastIndexOf('.');
    return dot < 0 ? '' : path.slice(0, dot);
  }

  // OK: a binding the dialog did not change is not written again (Visual Studio writes nothing), so the parts of it
  // the dialog does not show stay exactly as they are.
  private async ok(): Promise<void> {
    if (this.editing && formatBinding(this.spec) === this.original) {
      this.dialog.close();
      return;
    }

    await this.finish(formatBinding(this.spec));
  }

  private async finish(text: string | null): Promise<void> {
    try {
      await this.commit(text);
      this.dialog.close();
    } catch (e) {
      const error = this.dialog.querySelector<HTMLElement>('.binding-error') ?? document.createElement('p');
      error.className = 'binding-error';
      error.setAttribute('role', 'alert');
      error.textContent = e instanceof Error ? e.message : String(e);
      this.dialog.querySelector('.binding-buttons')!.before(error);
    }
  }

  // ------------------------------------------------------------ form helpers

  private suggest(input: HTMLInputElement, id: string, entries: readonly ResourceInfo[]): void {
    const list = document.createElement('datalist');
    list.id = id;
    for (const r of entries) {
      const o = document.createElement('option');
      o.value = r.key;
      o.label = resourceLabel(r);
      list.append(o);
    }

    input.setAttribute('list', id);
    input.dataset.suggestions = String(entries.length);
    this.dialog.append(list);
  }

  private group(legend: string, ...controls: HTMLElement[]): HTMLFieldSetElement {
    const set = document.createElement('fieldset');
    const l = document.createElement('legend');
    l.textContent = legend;
    set.append(l);
    for (const c of controls) set.append(c.closest('label') ?? c);
    return set;
  }

  private labelled<T extends HTMLElement>(id: string, label: string, control: T): T {
    control.id = id;
    const l = document.createElement('label');
    l.htmlFor = id;
    const text = document.createElement('span');
    text.textContent = label;
    l.append(text, control);
    return control;
  }

  private input(id: string, label: string, value: string): HTMLInputElement {
    const i = document.createElement('input');
    i.type = 'text';
    i.value = value;
    i.spellcheck = false;
    return this.labelled(id, label, i);
  }

  private select(id: string, label: string, options: [string, string][], value: string): HTMLSelectElement {
    const s = document.createElement('select');
    for (const [v, text] of options) {
      const o = document.createElement('option');
      o.value = v;
      o.textContent = text;
      s.append(o);
    }

    s.value = value;
    return this.labelled(id, label, s);
  }
}
