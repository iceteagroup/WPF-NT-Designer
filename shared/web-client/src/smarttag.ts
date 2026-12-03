// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { ActionItem } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';

/**
 * The smart-tag panel: the actions design assemblies offer for an element (headers, text, commands and properties),
 * built from <c>action/list</c>. A command runs on the server as one undo step; a property is set like in the grid.
 */
export class SmartTagPanel {
  private componentId: string | undefined;

  constructor(
    private readonly connection: DesignerConnection,
    private readonly documentId: number,
    private readonly panel: HTMLElement,
    private readonly onError: (message: string) => void,
  ) {
    panel.hidden = true;
    document.addEventListener('pointerdown', e => {
      if (!panel.hidden && !panel.contains(e.target as Node)) this.close();
    }, true);
    document.addEventListener('keydown', e => {
      if (e.key === 'Escape' && !panel.hidden) this.close();
    });
  }

  get isOpen(): boolean {
    return !this.panel.hidden;
  }

  /** Opens the panel for a component at a position in the surface (CSS pixels). */
  async open(componentId: string, at: { x: number; y: number }): Promise<void> {
    this.componentId = componentId;
    try {
      const [actions, properties] = await Promise.all([
        this.connection.request('action/list', { documentId: this.documentId, componentId }),
        this.connection.request('property/list', { documentId: this.documentId, componentIds: [componentId] }),
      ]);
      if (this.componentId !== componentId) return;
      this.render(actions.items, new Map(properties.properties.map(p => [p.name, p.displayValue ?? ''])));
      this.panel.style.left = `${at.x}px`;
      this.panel.style.top = `${at.y}px`;
      this.panel.hidden = false;
      this.panel.dataset.component = componentId;
      (this.panel.querySelector('button, input') as HTMLElement | null)?.focus();
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }
  }

  close(): void {
    this.panel.hidden = true;
    this.componentId = undefined;
  }

  private render(items: ActionItem[], values: Map<string, string>): void {
    this.panel.replaceChildren();
    for (const item of items) {
      if (item.kind === 'header') {
        const h = document.createElement('h4');
        h.textContent = item.displayName;
        this.panel.append(h);
      } else if (item.kind === 'text') {
        const p = document.createElement('p');
        p.textContent = item.displayName;
        this.panel.append(p);
      } else if (item.kind === 'method') {
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'action-method';
        button.textContent = item.displayName;
        if (item.description) button.title = item.description;
        button.addEventListener('click', () => void this.invoke(item.id));
        this.panel.append(button);
      } else {
        const row = document.createElement('label');
        row.className = 'action-property';
        row.textContent = item.displayName;
        const input = document.createElement('input');
        input.type = 'text';
        input.value = values.get(item.displayName) ?? '';
        input.addEventListener('keydown', e => {
          if (e.key === 'Enter') void this.set(item.displayName, input.value);
        });
        row.append(input);
        this.panel.append(row);
      }
    }
  }

  private async invoke(actionId: string): Promise<void> {
    const componentId = this.componentId;
    this.close();
    if (!componentId) return;
    try {
      await this.connection.request('action/invoke', { documentId: this.documentId, componentId, actionId });
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }
  }

  private async set(name: string, text: string): Promise<void> {
    const componentId = this.componentId;
    this.close();
    if (!componentId) return;
    try {
      await this.connection.request('property/set', { documentId: this.documentId, componentIds: [componentId], name, text: text === '' ? undefined : text });
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }
  }
}
