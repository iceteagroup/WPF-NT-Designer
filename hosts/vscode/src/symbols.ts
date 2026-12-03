// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import * as vscode from 'vscode';
import type { DesignerEditorProvider } from './designer';
import { pathKey } from './sync';

/** An element of the designer's outline with its place in the XAML (the protocol's `OutlineNode`, what symbols need). */
export interface SymbolNode {
  componentId: string;
  parentId?: string;
  typeName: string;
  name?: string;
  sourceStart?: number;
  sourceLength?: number;
}

/**
 * The XAML's elements as document symbols: the Outline view, breadcrumbs and Go to Symbol of a XAML text
 * editor show the designer's element tree while the file is open in the designer. The tree is the server's (its parsed
 * outline), not a second parser here; without an open designer, or while the buffer is ahead of the server, other
 * providers (an XML extension) answer alone.
 */
export class XamlSymbolProvider implements vscode.DocumentSymbolProvider {
  constructor(private readonly designers: DesignerEditorProvider) {}

  async provideDocumentSymbols(document: vscode.TextDocument): Promise<vscode.DocumentSymbol[] | undefined> {
    // Any designer of the file whose server has the buffer: with two open (a second tab or column), the first one found
    // can be one whose sync is behind or gone, and must not hide the other.
    const designer = this.designers.all.find(d => pathKey(d.document.uri.fsPath) === pathKey(document.uri.fsPath) && d.rpc?.isOpen && d.documentId !== undefined && d.sync?.inSync);
    if (!designer?.rpc || designer.documentId === undefined) return undefined;
    try {
      const { nodes } = await designer.rpc.request<{ nodes: SymbolNode[] }>('document/outline', { documentId: designer.documentId });
      return outlineSymbols(nodes, offset => document.positionAt(offset));
    } catch {
      return undefined;
    }
  }
}

/** The outline's elements (those with a place in the XAML) as nested symbols; children of a skipped node move up. */
export function outlineSymbols(nodes: readonly SymbolNode[], position: (offset: number) => vscode.Position): vscode.DocumentSymbol[] {
  const byId = new Map(nodes.map(n => [n.componentId, n]));
  const symbols = new Map<string, vscode.DocumentSymbol>();
  const roots: vscode.DocumentSymbol[] = [];
  for (const node of nodes) {
    if (node.sourceStart === undefined) continue;
    const length = node.sourceLength ?? 0;
    const start = position(node.sourceStart);
    const range = new vscode.Range(start, position(node.sourceStart + length));
    // The selection is the start tag's name (<Button), inside the element's range.
    const name = new vscode.Range(start, position(node.sourceStart + Math.min(length, 1 + node.typeName.length)));
    const symbol = new vscode.DocumentSymbol(node.name ?? node.typeName, node.name ? node.typeName : '', vscode.SymbolKind.Object, range, name);
    symbols.set(node.componentId, symbol);
  }

  for (const node of nodes) {
    const symbol = symbols.get(node.componentId);
    if (!symbol) continue;
    let parent = node.parentId;
    while (parent !== undefined && !symbols.has(parent)) parent = byId.get(parent)?.parentId;
    (parent !== undefined ? symbols.get(parent)!.children : roots).push(symbol);
  }

  return roots;
}
