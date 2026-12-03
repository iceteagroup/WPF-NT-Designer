// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { OutlineNode } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';
import { parentOf, parseExtensionCommand } from './contextmenu';

const ROOT_ID = 'e0';

/** What a context-menu command runs against: the designer page's editor or a panel page (Phase 16m). */
export interface CommandTarget {
  readonly connection: DesignerConnection;
  readonly documentId: number;
  /** The selection, the primary element first. */
  readonly selection: readonly string[];
  readonly nodes: readonly OutlineNode[];
  select(ids: string[]): Promise<void>;
  /** Called when something was copied (Paste becomes enabled). */
  copied(): void;
  /**
   * What the last Select All selected, while the selection is still that (Phase 16b): a second Select All then
   * widens to every element of the document. Undefined for a target that does not track it.
   */
  readonly selectAllResult?: readonly string[];
  /** Called with what a Select All (or Select Everything) is about to select, before it is selected. */
  selectedAll?(ids: readonly string[]): void;
}

/**
 * Runs a command of the element context menu (Phase 15a; shared with the outline tool window's page in Phase 16m):
 * clipboard, Delete, Select Parent, Select All and Select Everything (every element but the root: the outline's Select
 * All; Phase 16b), Move to Row and Column (`cell:r:c`, one `property/setMany`), the
 * outline's Hide/Show and Lock/Unlock shortcuts, and the layout commands (`layout/arrange`). Throws what the server
 * refuses.
 */
export async function runDesignCommand(target: CommandTarget, command: string): Promise<void> {
  const { connection, documentId } = target;
  const ids = [...target.selection];
  // An extension's context menu entry (Phase 16r): the server runs it on the selection, one undo step.
  const extension = parseExtensionCommand(command);
  if (extension !== undefined) {
    if (ids.length > 0) await connection.request('contextMenu/run', { documentId, componentIds: ids, itemId: extension });
    return;
  }

  switch (command) {
    case 'cut':
    case 'copy':
      if (ids.length === 0) return;
      await connection.request(command === 'cut' ? 'clipboard/cut' : 'clipboard/copy', { documentId, componentIds: ids });
      target.copied();
      return;
    case 'paste':
      await connection.request('clipboard/paste', { documentId });
      return;
    case 'delete':
      if (ids.length > 0) await connection.request('component/delete', { documentId, componentIds: ids });
      return;
    case 'selectParent': {
      const parent = parentOf(target.nodes, ids[0]);
      if (parent !== undefined) await target.select([parent]);
      return;
    }
    case 'selectAll': {
      // The children of the primary element's container (Visual Studio's Select All), or of the root. Pressed again
      // with that selection unchanged, every element of the document (as a second Select All widens in text
      // editors).
      const again = target.selectAllResult !== undefined && sameIds(ids, target.selectAllResult);
      const container = ids[0] === undefined || ids[0] === ROOT_ID ? ROOT_ID : parentOf(target.nodes, ids[0]) ?? ROOT_ID;
      const all = again ? everyElement(target.nodes, ids[0]) : target.nodes.filter(n => n.parentId === container && n.bounds).map(n => n.componentId);
      if (all.length > 0) {
        target.selectedAll?.(all);
        await target.select(all);
      }

      return;
    }
    case 'selectEverything': {
      const all = everyElement(target.nodes, ids[0]);
      if (all.length > 0) {
        target.selectedAll?.(all);
        await target.select(all);
      }

      return;
    }
    case 'hide':
    case 'show':
    case 'lock':
    case 'unlock': {
      const own = ids.filter(id => id !== ROOT_ID || command === 'lock' || command === 'unlock');
      if (own.length === 0) return;
      const flags = command === 'hide' || command === 'show' ? { isHidden: command === 'hide' } : { isLocked: command === 'lock' };
      await connection.request('component/setDesignFlags', { documentId, componentIds: own, ...flags });
      return;
    }
    default: {
      if (ids.length === 0) return;
      const cell = /^cell:(\d+):(\d+)$/.exec(command);
      if (cell) {
        // Row and column 0 are the defaults: written as no attribute, as the rails write them.
        const text = (n: number): string | undefined => (n === 0 ? undefined : String(n));
        const row = Number(cell[1]);
        const column = Number(cell[2]);
        await connection.request('property/setMany', {
          documentId,
          componentIds: ids,
          values: [{ name: 'Grid.Row', text: text(row) }, { name: 'Grid.Column', text: text(column) }, ...clampedSpans(target.nodes, ids, row, column)],
        });
        return;
      }

      const group = command.startsWith('group:') ? command.slice('group:'.length) : undefined;
      await connection.request('layout/arrange', {
        documentId,
        componentIds: ids,
        command: group !== undefined ? 'group' : command,
        containerType: group,
      });
    }
  }
}

/** Every element on the surface but the root, the primary first; in a template scope, the template's parts. */
export function everyElement(nodes: readonly OutlineNode[], primary: string | undefined): string[] {
  const scope = nodes.find(n => n.componentId === primary)?.templateOf;
  const all = nodes.filter(n => n.componentId !== ROOT_ID && n.bounds && n.templateOf === scope).map(n => n.componentId);
  return primary !== undefined && all.includes(primary) ? [primary, ...all.filter(id => id !== primary)] : all;
}

/** Whether two selections hold the same elements, in any order. */
export function sameIds(a: readonly string[], b: readonly string[]): boolean {
  return a.length === b.length && a.every(id => b.includes(id));
}

/**
 * The spans to write when one element moves to a cell (Phase 16m): a span that would run past the Grid's last row or
 * column is cut to end there (1 is written as no attribute). With several elements, which share one `property/setMany`,
 * spans are left as they are.
 */
export function clampedSpans(nodes: readonly OutlineNode[], ids: readonly string[], row: number, column: number): { name: string; text?: string }[] {
  const node = ids.length === 1 ? nodes.find(n => n.componentId === ids[0]) : undefined;
  const grid = node?.parentId === undefined ? undefined : nodes.find(n => n.componentId === node.parentId);
  if (!node?.gridCell || !grid) return [];
  const values: { name: string; text?: string }[] = [];
  const clamp = (name: string, span: number, at: number, tracks: number): void => {
    const room = Math.max(1, tracks - at);
    if (span > room) values.push(room === 1 ? { name } : { name, text: String(room) });
  };
  clamp('Grid.RowSpan', node.gridCell.rowSpan, row, Math.max(1, grid.rowSizes?.length ?? 1));
  clamp('Grid.ColumnSpan', node.gridCell.columnSpan, column, Math.max(1, grid.columnSizes?.length ?? 1));
  return values;
}
