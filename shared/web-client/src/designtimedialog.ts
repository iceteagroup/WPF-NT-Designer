// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

/**
 * The value of "Set Design-Time Value…" (Phase 16p): the text of `d:Name`, shown on the surface only. Starts with the
 * current design-time value, else the property's value. Resolves with the text, or undefined when cancelled.
 */
export function askDesignTimeValue(property: string, value: string): Promise<string | undefined> {
  return new Promise(resolve => {
    const dialog = document.createElement('dialog');
    dialog.className = 'resource-dialog design-time-dialog';
    dialog.setAttribute('aria-label', 'Set Design-Time Value');
    const form = document.createElement('form');
    form.method = 'dialog';
    const heading = document.createElement('h2');
    heading.textContent = 'Set Design-Time Value';
    const row = document.createElement('label');
    row.className = 'resource-row';
    const label = document.createElement('span');
    label.textContent = `d:${property}`;
    const input = document.createElement('input');
    input.type = 'text';
    input.id = 'design-time-value';
    input.value = value;
    input.spellcheck = false;
    input.autocomplete = 'off';
    row.append(document.createElement('span'), label, input);
    const note = document.createElement('p');
    note.className = 'resource-note';
    note.textContent = 'Shown in the designer only; the running application uses the property\'s own value.';
    const buttons = document.createElement('div');
    buttons.className = 'resource-buttons';
    const ok = document.createElement('button');
    ok.type = 'submit';
    ok.value = 'ok';
    ok.textContent = 'OK';
    ok.id = 'design-time-ok';
    const cancel = document.createElement('button');
    cancel.type = 'submit';
    cancel.value = 'cancel';
    cancel.textContent = 'Cancel';
    buttons.append(ok, cancel);
    form.append(heading, row, note, buttons);
    dialog.append(form);
    document.body.append(dialog);
    dialog.addEventListener('close', () => {
      dialog.remove();
      resolve(dialog.returnValue === 'ok' ? input.value : undefined);
    });
    dialog.showModal();
    input.select();
  });
}
