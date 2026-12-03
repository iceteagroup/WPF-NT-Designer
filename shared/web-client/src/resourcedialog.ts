// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

/** What the user chose in the resource dialog. */
export interface ResourceChoice {
  /** The key typed (trimmed); empty for an implicit style. */
  key: string;
  applyToAll: boolean;
  /** The file chosen in "Define in", or undefined for this document. */
  targetPath?: string;
}

/** A place the dialog offers in "Define in" (resource/targets). */
export interface ResourcePlace {
  kind: string;
  name: string;
  path?: string;
}

/**
 * Visual Studio's "Create Style Resource" / "Create ControlTemplate Resource" / "Create Resource" dialog: the resource's
 * name (key), "Apply to all" for styles, and where it is defined (this document's root resources).
 */
export function askResource(options: { title: string; key: string; canApplyToAll: boolean; optionalKey?: boolean; places?: readonly ResourcePlace[] }): Promise<ResourceChoice | undefined> {
  return new Promise(resolve => {
    const dialog = document.createElement('dialog');
    dialog.className = 'resource-dialog';
    dialog.setAttribute('aria-label', options.title);
    const form = document.createElement('form');
    form.method = 'dialog';

    const heading = document.createElement('h2');
    heading.textContent = options.title;

    const nameRow = document.createElement('label');
    nameRow.className = 'resource-row';
    const keyRadio = document.createElement('input');
    keyRadio.type = 'radio';
    keyRadio.name = 'resource-name';
    keyRadio.checked = true;
    keyRadio.hidden = !options.canApplyToAll;
    const nameLabel = document.createElement('span');
    nameLabel.textContent = 'Name (Key)';
    const key = document.createElement('input');
    key.type = 'text';
    key.id = 'resource-key';
    key.value = options.key;
    key.spellcheck = false;
    key.autocomplete = 'off';
    if (options.optionalKey) key.placeholder = 'Generated when empty';
    nameRow.append(keyRadio, nameLabel, key);

    const allRow = document.createElement('label');
    allRow.className = 'resource-row';
    allRow.hidden = !options.canApplyToAll;
    const allRadio = document.createElement('input');
    allRadio.type = 'radio';
    allRadio.name = 'resource-name';
    allRadio.id = 'resource-apply-all';
    const allLabel = document.createElement('span');
    allLabel.textContent = 'Apply to all';
    allRow.append(allRadio, allLabel);
    const sync = (): void => {
      key.disabled = allRadio.checked;
    };
    keyRadio.addEventListener('change', sync);
    allRadio.addEventListener('change', sync);

    const whereRow = document.createElement('label');
    whereRow.className = 'resource-row';
    const whereLabel = document.createElement('span');
    whereLabel.textContent = 'Define in';
    const where = document.createElement('select');
    where.id = 'resource-where';
    const places = options.places && options.places.length > 0 ? options.places : [{ kind: 'document', name: 'This document' }];
    places.forEach((p, i) => where.append(new Option(p.kind === 'dictionary' ? `Resource dictionary: ${p.name}` : p.name, String(i))));
    where.disabled = places.length < 2;
    whereRow.append(document.createElement('span'), whereLabel, where);

    const error = document.createElement('p');
    error.className = 'resource-error';
    error.setAttribute('role', 'alert');

    const buttons = document.createElement('div');
    buttons.className = 'resource-buttons';
    const ok = document.createElement('button');
    ok.type = 'submit';
    ok.value = 'ok';
    ok.textContent = 'OK';
    ok.id = 'resource-ok';
    const cancel = document.createElement('button');
    cancel.type = 'submit';
    cancel.value = 'cancel';
    cancel.textContent = 'Cancel';
    cancel.formNoValidate = true;
    buttons.append(ok, cancel);

    form.append(heading, nameRow, allRow, whereRow, error, buttons);
    dialog.append(form);
    document.body.append(dialog);

    form.addEventListener('submit', e => {
      const submitter = (e as SubmitEvent).submitter as HTMLButtonElement | null;
      const empty = key.value.trim() === '' && options.optionalKey === true;
      if (submitter?.value === 'ok' && !allRadio.checked && !empty && !/^[A-Za-z_][\w.-]*$/.test(key.value.trim())) {
        e.preventDefault();
        error.textContent = 'Type a name that starts with a letter and has no spaces.';
        key.focus();
      }
    });
    dialog.addEventListener('close', () => {
      const accepted = dialog.returnValue === 'ok';
      dialog.remove();
      const place = places[Number(where.value)];
      resolve(accepted ? { key: allRadio.checked ? '' : key.value.trim(), applyToAll: allRadio.checked, targetPath: place?.path } : undefined);
    });
    dialog.showModal();
    key.select();
  });
}
