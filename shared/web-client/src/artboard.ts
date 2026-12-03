// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { DesignerConnection } from './connection';
import { ContextMenu, type MenuEntry } from './contextmenu';

/** The artboard backgrounds: the theme's plain background, or a checkerboard that shows transparency. */
export type ArtboardBackground = 'plain' | 'checkerboard';

/**
 * The artboard menu of the toolbar (Phase 16p), Visual Studio's artboard toggles in one drop-down so the toolbar keeps
 * its width: the checkerboard background and effects rendering (kept per user by the server), Disable project code
 * (kept per project; the server restarts the surface host without the project's assemblies) and Reload designer
 * (`document/reload`). A change from another page or IDE arrives as `artboard/preferencesChanged`.
 */
export class ArtboardMenu {
  private readonly menu = new ContextMenu();
  private background: ArtboardBackground = 'plain';
  private projectCodeDisabled = false;
  private effectsEnabled = true;
  private hasProject = false;

  constructor(
    private readonly connection: DesignerConnection,
    private readonly button: HTMLButtonElement,
    private readonly surface: HTMLElement,
    private readonly reload: () => Promise<void>,
    private readonly onError: (message: string) => void,
  ) {
    button.addEventListener('click', e => {
      e.stopPropagation();
      if (this.menu.isOpen) {
        this.menu.hide();
        return;
      }

      void this.open();
    });
    connection.onNotification('artboard/preferencesChanged', p => {
      this.apply(p);
      this.show();
    });
    void this.read();
  }

  private apply(p: { artboardBackground: string; effectsEnabled: boolean; projectCodeDisabled: boolean; hasProject: boolean }): void {
    this.background = p.artboardBackground === 'checkerboard' ? 'checkerboard' : 'plain';
    this.effectsEnabled = p.effectsEnabled;
    this.projectCodeDisabled = p.projectCodeDisabled;
    this.hasProject = p.hasProject;
  }

  /** Reads the settings from the server and shows them. */
  async read(): Promise<void> {
    try {
      this.apply(await this.connection.request('artboard/preferences', {}));
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }

    this.show();
  }

  private show(): void {
    this.surface.dataset.artboard = this.background;
    this.button.dataset.projectCode = this.projectCodeDisabled ? 'disabled' : 'enabled';
    this.button.dataset.effects = this.effectsEnabled ? 'on' : 'off';
  }

  private async open(): Promise<void> {
    await this.read();
    const entries: MenuEntry[] = [
      { command: 'checkerboard', label: 'Checkerboard background', checked: this.background === 'checkerboard' },
      { command: 'effects', label: 'Effects rendering', checked: this.effectsEnabled },
      { command: 'project-code', label: 'Disable project code', checked: this.projectCodeDisabled, disabled: !this.hasProject },
      { command: '', label: '', separator: true },
      { command: 'reload', label: 'Reload designer' },
    ];
    const r = this.button.getBoundingClientRect();
    this.button.setAttribute('aria-expanded', 'true');
    this.menu.open(entries, r.left, r.bottom, command => void this.run(command));
    // The menu closes itself (a choice, Escape, a click elsewhere): the button follows on the next pointer or key.
    const collapse = (): void => {
      if (this.menu.isOpen) return;
      this.button.setAttribute('aria-expanded', 'false');
      document.removeEventListener('pointerup', collapse, true);
      document.removeEventListener('keyup', collapse, true);
    };
    document.addEventListener('pointerup', collapse, true);
    document.addEventListener('keyup', collapse, true);
  }

  private async run(command: string): Promise<void> {
    this.menu.hide();
    this.button.setAttribute('aria-expanded', 'false');
    try {
      if (command === 'checkerboard') {
        const next: ArtboardBackground = this.background === 'checkerboard' ? 'plain' : 'checkerboard';
        this.background = next;
        this.show();
        await this.connection.request('artboard/setPreferences', { artboardBackground: next });
      } else if (command === 'effects') {
        this.effectsEnabled = !this.effectsEnabled;
        this.show();
        await this.connection.request('artboard/setPreferences', { effectsEnabled: this.effectsEnabled });
      } else if (command === 'project-code') {
        this.button.dataset.busy = 'true';
        await this.connection.request('artboard/setPreferences', { projectCodeDisabled: !this.projectCodeDisabled });
      } else if (command === 'reload') {
        this.button.dataset.busy = 'true';
        await this.reload();
      }
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    } finally {
      delete this.button.dataset.busy;
    }

    await this.read();
  }
}
