// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { OutlineNode, PropertyLocateResult, ToolboxItem } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';
import { readOutline } from './outlineread';
import type { CodeLocation } from './host';
import { runDesignCommand, sameIds } from './commands';
import { ContextMenu, menuExtensions, surfaceMenu } from './contextmenu';
import { DataPanel } from './datapanel';
import { OutlinePanel, scopedNodes } from './outline';
import { PropertiesPanel } from './properties';
import { ResourcesPanel } from './resourcespanel';
import { addToSelection, chooser, ToolboxView } from './toolbox';

/** The panels that run as pages of their own, for IDE tool windows (Phase 9a). */
export type PanelKind = 'properties' | 'outline' | 'toolbox' | 'data' | 'resources';

export const PANEL_KINDS: readonly PanelKind[] = ['properties', 'outline', 'toolbox', 'data', 'resources'];

/** What a panel page shows in the panel's place while its document's XAML has not parsed yet. */
export const UNPARSED_PANEL_NOTE = 'The XAML has errors: this panel shows the document once they are fixed.';

export function isPanelKind(value: string | null): value is PanelKind {
  return value !== null && (PANEL_KINDS as readonly string[]).includes(value);
}

export interface PanelCallbacks {
  error(message: string): void;
  closed(): void;
  /** Opens a property's editor; anchor is the button that asked for it (the dialog opens beside it). */
  openEditor(componentId: string, name: string, owner?: string, anchor?: HTMLElement): void;
  /** Shows a location in the IDE's editor (the property grid's Go To Source; Phase 16n). */
  reveal?(location: PropertyLocateResult): void;
  /** Opens the code-behind at a handler the events tab created or picked (Phase 16q). */
  openHandler?(handler: string, location: CodeLocation): void;
  /** A toolbox item started a drag (set for hosts whose views do not pass drags, see `hostPassesDrags`). */
  toolDragStarted?(item: ToolboxItem): void;
  /** A toolbox item's drag ended at a point of the screen (VS Code, whose views do not pass drags to each other). */
  toolDragEnded?(item: ToolboxItem, screenX: number, screenY: number): void;
}

/**
 * A panel client: attaches to a document the designer page opened, follows its selection and changes, and sends the
 * same requests the designer page does. Selection made here reaches the designer page and every other panel.
 */
export class PanelClient {
  private selection: readonly string[] = [];
  private nodes: OutlineNode[] = [];
  private outline?: OutlinePanel;
  private properties?: PropertiesPanel;
  private data?: DataPanel;
  private resources?: ResourcesPanel;
  private closed = false;
  private menu?: ContextMenu;
  private hasClipboard = false;
  /** Ends the wait for the document's editor, while the panel waits for it. */
  private editorArrived?: () => void;

  private constructor(
    private readonly connection: DesignerConnection,
    readonly kind: PanelKind,
    readonly documentId: number,
    private readonly callbacks: PanelCallbacks,
  ) {}

  /** Attaches to the document and shows the panel in <paramref name="host"/>. */
  static async attach(connection: DesignerConnection, kind: PanelKind, documentId: number, host: HTMLElement, callbacks: PanelCallbacks): Promise<PanelClient> {
    const client = new PanelClient(connection, kind, documentId, callbacks);
    // Listen before attaching so nothing sent right after the attach is missed.
    connection.onNotification('selection/changed', p => {
      if (p.documentId === documentId) client.setSelection(p.componentIds);
    });
    connection.onNotification('document/sourceChanged', p => {
      if (p.documentId === documentId) void client.changed();
    });
    connection.onNotification('document/viewChanged', p => {
      if (p.documentId !== documentId) return;
      if (client.editorArrived) void client.checkEditable();
      else void client.changed();
    });
    connection.onNotification('document/closed', p => {
      if (p.documentId !== documentId) return;
      client.closed = true;
      host.dataset.closed = 'true';
      client.editorArrived?.();
      callbacks.closed();
    });

    const attached = await connection.request('document/attach', { documentId });
    if (!attached.editable) {
      await client.untilEditable(host);
      if (client.closed) return client;
    }

    client.show(host);
    // Selection that changed while the panel waited reached it through selection/changed.
    if (attached.editable) client.setSelection(attached.selection);
    await client.changed();
    return client;
  }

  /**
   * A XAML file that did not parse when the designer opened it has no editor until its XAML parses, so the
   * panel has nothing to show: a note says so in its place (no error, no document id), and the panel fills in once the
   * XAML is fixed, which the server announces with document/viewChanged.
   */
  private async untilEditable(host: HTMLElement): Promise<void> {
    const note = document.createElement('p');
    note.id = 'panel-note';
    note.setAttribute('role', 'status');
    note.textContent = UNPARSED_PANEL_NOTE;
    host.before(note);
    try {
      await new Promise<void>(resolve => (this.editorArrived = resolve));
    } finally {
      note.remove();
    }
  }

  // The document's view changed while the panel waited for its editor: the outline answers once the editor is there.
  private async checkEditable(): Promise<void> {
    try {
      await this.connection.request('document/outline', { documentId: this.documentId });
    } catch {
      return;
    }

    const arrived = this.editorArrived;
    this.editorArrived = undefined;
    arrived?.();
  }

  get isClosed(): boolean {
    return this.closed;
  }

  private show(host: HTMLElement): void {
    host.hidden = false;
    if (this.kind === 'outline') {
      const fail = (e: unknown): void => this.callbacks.error(e instanceof Error ? e.message : String(e));
      const tree = host.querySelector<HTMLElement>('#outline-tree') ?? host;
      this.outline = new OutlinePanel(tree, ids => void this.select(ids), (componentIds, parentId, index) =>
        void this.connection.request('component/reparent', { documentId: this.documentId, componentIds, parentId, index }).catch(fail),
      (componentIds, flags) =>
        void this.connection.request('component/setDesignFlags', { documentId: this.documentId, componentIds, ...flags }).catch(fail),
      componentIds => void this.connection.request('component/delete', { documentId: this.documentId, componentIds }).catch(fail));
      // The element context menu, as in the designer page's outline (Phase 16m), for the row under the pointer.
      this.menu = new ContextMenu();
      tree.addEventListener('contextmenu', e => {
        const row = (e.target as HTMLElement).closest<HTMLElement>('[role="treeitem"]');
        if (!row?.dataset.id) return;
        e.preventDefault();
        void this.contextMenu(row.dataset.id, e.clientX, e.clientY);
      });
    } else if (this.kind === 'properties') {
      this.properties = new PropertiesPanel(this.connection, this.documentId, host, m => this.callbacks.error(m), (componentId, name, owner, anchor) => this.callbacks.openEditor(componentId, name, owner, anchor),
        this.callbacks.reveal ? location => this.callbacks.reveal!(location) : undefined,
        this.callbacks.openHandler ? (handler, location) => this.callbacks.openHandler!(handler, location) : undefined);
    } else if (this.kind === 'data') {
      this.data = new DataPanel(this.connection, this.documentId, host, m => this.callbacks.error(m));
    } else if (this.kind === 'resources') {
      // Rows drag onto the designer page with HTML drag and drop (or through the host, like toolbox items); Edit of a
      // non-brush goes to the definition in the IDE (Phase 16s).
      const dragStarted = this.callbacks.toolDragStarted;
      const reveal = this.callbacks.reveal;
      this.resources = new ResourcesPanel(this.connection, this.documentId, host, m => this.callbacks.error(m), {
        ...(dragStarted ? { dragStarted: (itemId: string) => dragStarted({ id: itemId, displayName: itemId, category: 'Resources' }) } : {}),
        ...(reveal ? { reveal: (location: PropertyLocateResult) => {
          reveal(location);
          return true;
        } } : {}),
      });
    } else {
      void this.fillToolbox(host.querySelector<HTMLElement>('#toolbox-items') ?? host);
    }
  }

  private async contextMenu(id: string, x: number, y: number): Promise<void> {
    if (!this.selection.includes(id)) {
      await this.select([id]);
      this.setSelection([id]);
    }

    const selection = [...this.selection];
    const extensions = await menuExtensions(this.connection, this.documentId, selection);
    // Entries for a selection that changed meanwhile are stale (Phase 16r): no menu.
    if (!sameIds(selection, this.selection)) return;
    const menu = surfaceMenu({ selection, nodes: this.nodes, canPaste: this.hasClipboard, hasProperties: false, panel: true, extensions });
    // Its Select All selects every row (every element but the root), as the designer page's outline does.
    this.menu?.open(menu, x, y, command => void this.command(command === 'selectAll' ? 'selectEverything' : command));
  }

  // The designer page's commands, through the same requests; those that need the designer page are disabled.
  private async command(command: string): Promise<void> {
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
      }, command);
    } catch (e) {
      this.callbacks.error(e instanceof Error ? e.message : String(e));
    }
  }

  private setSelection(ids: readonly string[]): void {
    const contextChanged = ids[0] !== this.selection[0];
    this.selection = ids;
    if (contextChanged) this.followToolboxContext();
    this.outline?.setSelection(ids);
    this.properties?.setSelection(ids);
    void this.data?.setScope(ids[0]);
    void this.resources?.setScope(ids[0]);
  }

  private async select(ids: string[]): Promise<void> {
    try {
      await this.connection.request('selection/set', { documentId: this.documentId, componentIds: ids, primaryId: ids[0] });
    } catch (e) {
      this.callbacks.error(e instanceof Error ? e.message : String(e));
    }
  }

  // The source or the design-time view changed: read the outline again and refresh the grid.
  private async changed(): Promise<void> {
    if (this.closed) return;
    this.properties?.refresh();
    void this.data?.refresh();
    void this.resources?.refresh();
    if (!this.outline) return;
    try {
      const result = await readOutline(this.connection, this.documentId);
      this.nodes = result.nodes;
      this.outline.setNodes(scopedNodes(this.nodes));
    } catch (e) {
      if (!this.closed) this.callbacks.error(e instanceof Error ? e.message : String(e));
    }
  }

  // A double-click (or Enter) adds the control into the selected control when it takes children, otherwise into the
  // root, as the designer page's toolbox and Visual Studio's do: a single click only selects the item, so a double-click
  // adds one control, not two. Items can also be dragged onto the designer (HTML drag and drop, which works between an
  // IDE's views).
  private async fillToolbox(list: HTMLElement): Promise<void> {
    const { items } = await this.connection.request('toolbox/list', this.toolboxParams());
    const refresh = async (): Promise<readonly ToolboxItem[]> => (await this.connection.request('toolbox/list', this.toolboxParams())).items;
    const dragStarted = this.callbacks.toolDragStarted;
    const dragEnded = this.callbacks.toolDragEnded;
    this.toolboxView = new ToolboxView(list, { add: item => void this.add(item), draggable: true, refresh, choose: chooser(this.connection, this.documentId), ...(dragStarted ? { dragStarted } : {}), ...(dragEnded ? { dragEnded } : {}) });
    this.toolboxView.setItems(items);
  }

  private toolboxView: ToolboxView | undefined;
  private toolboxContextTimer: ReturnType<typeof setTimeout> | undefined;

  // The toolbox lists items for the selection's context: what its [ToolboxItemFilter]s do not take is disabled.
  private toolboxParams(): { documentId: number; componentId?: string } {
    const componentId = this.selection[0];
    return componentId === undefined ? { documentId: this.documentId } : { documentId: this.documentId, componentId };
  }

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

  // A click on a tool-window toolbox item (Visual Studio's double-click): into the selected container, at its top-left
  // or after a flow panel's last child, not at a fixed point of the root.
  private async add(item: ToolboxItem): Promise<void> {
    try {
      // The toolbox panel keeps no outline of its own: the containers and their bounds are read now.
      const nodes = this.outline ? this.nodes : (await this.connection.request('document/outline', { documentId: this.documentId })).nodes;
      await addToSelection(this.connection, this.documentId, item.id, this.selection, nodes);
    } catch (e) {
      this.callbacks.error(e instanceof Error ? e.message : String(e));
    }
  }
}
