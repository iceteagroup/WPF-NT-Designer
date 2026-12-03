// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

/**
 * An in-page Yes/No question (Phase 16r): webviews do not show `window.confirm`. Resolves true for Yes, false for No
 * or Escape.
 */
export function askConfirm(title: string, message: string): Promise<boolean> {
  return new Promise(resolve => {
    const dialog = document.createElement('dialog');
    dialog.className = 'resource-dialog confirm-dialog';
    dialog.setAttribute('aria-label', title);
    const form = document.createElement('form');
    form.method = 'dialog';
    const heading = document.createElement('h2');
    heading.textContent = title;
    const text = document.createElement('p');
    text.className = 'resource-note confirm-message';
    text.textContent = message;
    const buttons = document.createElement('div');
    buttons.className = 'resource-buttons';
    const yes = document.createElement('button');
    yes.type = 'submit';
    yes.value = 'yes';
    yes.textContent = 'Yes';
    yes.id = 'confirm-yes';
    const no = document.createElement('button');
    no.type = 'submit';
    no.value = 'no';
    no.textContent = 'No';
    no.id = 'confirm-no';
    buttons.append(yes, no);
    form.append(heading, text, buttons);
    dialog.append(form);
    document.body.append(dialog);
    dialog.addEventListener('close', () => {
      dialog.remove();
      resolve(dialog.returnValue === 'yes');
    });
    dialog.showModal();
    yes.focus();
  });
}
