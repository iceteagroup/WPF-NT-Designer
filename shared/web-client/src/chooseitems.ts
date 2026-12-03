// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { ToolboxChoice } from '../../protocol-ts/src/protocol';

/** What the dialog changed: the controls to add to the toolbox and those to remove. */
export interface ChooseChanges {
  add: string[];
  remove: string[];
}

/** The changes between the controls as listed and the boxes as left checked. */
export function chooseChanges(controls: readonly ToolboxChoice[], checked: ReadonlySet<string>): ChooseChanges {
  return {
    add: controls.filter(c => !c.chosen && checked.has(c.id)).map(c => c.id),
    remove: controls.filter(c => c.chosen && !checked.has(c.id)).map(c => c.id),
  };
}

/** Whether a control matches the dialog's filter (its name, full type name or assembly). */
export function matchesChoice(control: ToolboxChoice, filter: string): boolean {
  const text = filter.trim().toLowerCase();
  return text === '' || [control.displayName, control.typeName, control.assemblyName].some(s => s.toLowerCase().includes(text));
}

/**
 * Visual Studio's Choose Toolbox Items dialog (Phase 16o): every control the toolbox can show (WPF NT's and those of
 * the project's referenced assemblies, from `toolbox/choose`) with a check box, a filter, and the type, namespace
 * and assembly of each. Resolves with the changes on OK, undefined on Cancel.
 */
export function askChooseItems(controls: readonly ToolboxChoice[]): Promise<ChooseChanges | undefined> {
  return new Promise(resolve => {
    const checked = new Set(controls.filter(c => c.chosen).map(c => c.id));
    const dialog = document.createElement('dialog');
    dialog.className = 'resource-dialog choose-dialog';
    dialog.id = 'choose-dialog';
    dialog.setAttribute('aria-label', 'Choose Toolbox Items');
    const form = document.createElement('form');
    form.method = 'dialog';

    const heading = document.createElement('h2');
    heading.textContent = 'Choose Toolbox Items';
    const filter = document.createElement('input');
    filter.type = 'search';
    filter.id = 'choose-filter';
    filter.placeholder = 'Filter';
    filter.setAttribute('aria-label', 'Filter the controls');

    const table = document.createElement('table');
    table.className = 'choose-table';
    const head = table.createTHead().insertRow();
    for (const title of ['', 'Name', 'Namespace', 'Assembly']) {
      const th = document.createElement('th');
      th.textContent = title;
      head.append(th);
    }

    const body = table.createTBody();
    for (const control of controls) {
      const row = body.insertRow();
      row.dataset.choice = control.id;
      const box = document.createElement('input');
      box.type = 'checkbox';
      box.checked = control.chosen;
      box.setAttribute('aria-label', control.displayName);
      box.addEventListener('change', () => {
        if (box.checked) checked.add(control.id);
        else checked.delete(control.id);
      });
      const dot = control.typeName.lastIndexOf('.');
      const version = control.assemblyVersion ? ` ${control.assemblyVersion}` : '';
      row.insertCell().append(box);
      row.insertCell().textContent = control.displayName;
      row.insertCell().textContent = dot > 0 ? control.typeName.slice(0, dot) : '';
      row.insertCell().textContent = control.assemblyName + version;
    }

    const scroller = document.createElement('div');
    scroller.className = 'choose-list';
    scroller.append(table);
    filter.addEventListener('input', () => {
      let shown = 0;
      for (const row of Array.from(body.rows)) {
        const control = controls.find(c => c.id === row.dataset.choice)!;
        row.hidden = !matchesChoice(control, filter.value);
        if (!row.hidden) shown++;
      }
      table.dataset.shown = String(shown);
    });
    table.dataset.shown = String(controls.length);

    const buttons = document.createElement('div');
    buttons.className = 'resource-buttons';
    const ok = document.createElement('button');
    ok.type = 'submit';
    ok.value = 'ok';
    ok.textContent = 'OK';
    ok.id = 'choose-ok';
    const cancel = document.createElement('button');
    cancel.type = 'submit';
    cancel.value = 'cancel';
    cancel.textContent = 'Cancel';
    cancel.id = 'choose-cancel';
    buttons.append(ok, cancel);

    form.append(heading, filter, scroller, buttons);
    dialog.append(form);
    document.body.append(dialog);
    dialog.addEventListener('close', () => {
      const accepted = dialog.returnValue === 'ok';
      dialog.remove();
      resolve(accepted ? chooseChanges(controls, checked) : undefined);
    });
    dialog.showModal();
    filter.focus();
  });
}
