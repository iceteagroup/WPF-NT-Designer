// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 7 done-when "a collection editor works", through the UI: the property grid opens the built-in Items editor
// (a streamed surface); typing into it and clicking its Add button adds an item to the source.
const VIEW = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="400" Height="300">
    <ListBox x:Name="list" Canvas.Left="20" Canvas.Top="20" Width="150" Height="120">
        <ListBoxItem Content="First"/>
    </ListBox>
</Canvas>
`;

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-collection-')), 'View.xaml');
  writeFileSync(file, VIEW);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1200, height: 700 });
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', /^[1-9]/);
});

test.afterEach(async () => {
  await server?.stop();
});

test('the Items collection editor adds an item', async ({ page }) => {
  await page.click('#tb-outline');
  await page.locator('.outline-row[data-id="e1"]').click();
  await page.click('#tb-properties');
  const items = page.locator('.prop-row[data-name="Items"]');
  await expect(items.locator('input')).toHaveValue('(1 Item)');
  await expect(items.locator('input')).toBeDisabled();
  await items.locator('.prop-editor').click();

  const dialog = page.locator('#editor-dialog');
  await expect(dialog).toBeVisible();
  const frame = page.locator('#editor-frame');
  await expect(frame).toHaveAttribute('data-frames', /^[1-9]/);
  const box = (await frame.boundingBox())!;
  expect([Math.round(box.width), Math.round(box.height)]).toEqual([520, 200]); // with "Add another item" (Phase 16e)

  // Click the editor's text box (8,8 200x24), type, then click Add (216,8 96x24).
  await page.mouse.click(box.x + 100, box.y + 20);
  await page.keyboard.type('Apple');
  await page.mouse.click(box.x + 264, box.y + 20);

  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.click('#editor-close');
  await expect(dialog).toHaveCount(0);
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  expect(readFileSync(file, 'utf8')).toContain(`        <ListBoxItem Content="First"/>
        <ListBoxItem Content="Apple"/>
    </ListBox>`);
  // The surface still works after the editor closed.
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '4'); // Canvas, ListBox and both items
});

test('the mouse wheel scrolls the type list of the Items editor', async ({ page }) => {
  await page.click('#tb-outline');
  await page.locator('.outline-row[data-id="e1"]').click();
  await page.click('#tb-properties');
  await page.locator('.prop-row[data-name="Items"] .prop-editor').click();
  const frame = page.locator('#editor-frame');
  await expect(frame).toHaveAttribute('data-frames', /^[1-9]/);
  // The first row of the type list (at 320,8 192x184) shows another type when the list scrolls down, and the same one
  // back at the top. The pointer is over a lower row, which it highlights.
  const shown = (): Promise<string> => frame.evaluate((c: HTMLCanvasElement) => {
    const scale = c.width / 520;
    return Array.from(c.getContext('2d')!.getImageData(330 * scale, 12 * scale, 150 * scale, 12 * scale).data).join();
  });
  const top = await shown();
  const box = (await frame.boundingBox())!;
  await page.mouse.move(box.x + 400, box.y + 100);
  await page.mouse.wheel(0, 200);
  await expect.poll(async () => (await shown()) === top).toBe(false);
  await page.mouse.wheel(0, -400);
  await expect.poll(async () => (await shown()) === top).toBe(true);
});

// Phase 16h: the open editor survives a restart of the surface host (Reload designer): the server opens it again under
// the same id and the dialog redraws on editor/surfaceReset, then its input still edits the document.
test('the Items editor keeps working after Reload designer', async ({ page }) => {
  await page.setViewportSize({ width: 1700, height: 800 }); // room for the artboard menu next to the panels
  await page.click('#tb-outline');
  await page.locator('.outline-row[data-id="e1"]').click();
  await page.click('#tb-properties');
  await page.locator('.prop-row[data-name="Items"] .prop-editor').click();
  const frame = page.locator('#editor-frame');
  await expect(frame).toHaveAttribute('data-frames', /^[1-9]/);

  await page.click('#tb-artboard');
  await page.locator('.context-menu-item[data-command="reload"]').click();
  await expect(frame).toHaveAttribute('data-resets', '1', { timeout: 30_000 });
  await expect(page.locator('body')).not.toHaveAttribute('data-reloading', 'true');

  const box = (await frame.boundingBox())!;
  await page.mouse.click(box.x + 100, box.y + 20);
  await page.keyboard.type('Apple');
  await page.mouse.click(box.x + 264, box.y + 20);
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.click('#editor-close');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  expect(readFileSync(file, 'utf8')).toContain(`        <ListBoxItem Content="First"/>
        <ListBoxItem Content="Apple"/>`);
});

// Phase 16h: when the element an open editor edits is deleted, the server closes the editor (editor/surfaceClosed) and
// the dialog closes, instead of the editor moving to whatever element takes its place.
test('the Items editor closes when its ListBox is deleted', async ({ page }) => {
  await page.click('#tb-outline');
  await page.locator('.outline-row[data-id="e1"]').click();
  await page.click('#tb-properties');
  await page.locator('.prop-row[data-name="Items"] .prop-editor').click();
  const dialog = page.locator('#editor-dialog');
  await expect(page.locator('#editor-frame')).toHaveAttribute('data-frames', /^[1-9]/);

  await page.locator('.outline-row[data-id="e1"]').click();
  await page.keyboard.press('Delete');
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '1');
  await expect(dialog).toHaveCount(0);
});

// Phase 16e: "Add another item" is the type list at 320,8: the container type (ListBoxItem) first, then the toolbox's
// controls (Button first); Add creates an item of the selected type.
test('the collection editor\'s type list adds an item of the chosen type', async ({ page }) => {
  await page.click('#tb-outline');
  await page.locator('.outline-row[data-id="e1"]').click();
  await page.click('#tb-properties');
  await page.locator('.prop-row[data-name="Items"] .prop-editor').click();
  const frame = page.locator('#editor-frame');
  await expect(frame).toHaveAttribute('data-frames', /^[1-9]/);
  const box = (await frame.boundingBox())!;

  await page.mouse.click(box.x + 100, box.y + 20);
  await page.keyboard.type('Press');
  await page.mouse.click(box.x + 416, box.y + 16); // the first type, ListBoxItem
  await page.keyboard.press('ArrowDown'); // Button
  await page.mouse.click(box.x + 264, box.y + 20);
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.click('#editor-close');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  expect(readFileSync(file, 'utf8')).toContain(`        <ListBoxItem Content="First"/>
        <Button Content="Press"/>
    </ListBox>`);
});

// Phase 16h with Phase 16e: after Reload designer the reopened editor's type list still offers the toolbox's controls
// (the restarted surface host is sent them again).
test('the collection editor\'s type list keeps the toolbox after Reload designer', async ({ page }) => {
  await page.setViewportSize({ width: 1700, height: 800 }); // room for the artboard menu next to the panels
  await page.click('#tb-outline');
  await page.locator('.outline-row[data-id="e1"]').click();
  await page.click('#tb-properties');
  await page.locator('.prop-row[data-name="Items"] .prop-editor').click();
  const frame = page.locator('#editor-frame');
  await expect(frame).toHaveAttribute('data-frames', /^[1-9]/);

  await page.click('#tb-artboard');
  await page.locator('.context-menu-item[data-command="reload"]').click();
  await expect(frame).toHaveAttribute('data-resets', '1', { timeout: 30_000 });
  await expect(page.locator('body')).not.toHaveAttribute('data-reloading', 'true');

  const box = (await frame.boundingBox())!;
  await page.mouse.click(box.x + 100, box.y + 20);
  await page.keyboard.type('Press');
  await page.mouse.click(box.x + 416, box.y + 16); // the first type, ListBoxItem
  await page.keyboard.press('ArrowDown'); // Button
  await page.mouse.click(box.x + 264, box.y + 20);
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.click('#editor-close');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  expect(readFileSync(file, 'utf8')).toContain(`        <ListBoxItem Content="First"/>
        <Button Content="Press"/>
    </ListBox>`);
});
