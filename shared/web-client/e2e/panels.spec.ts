// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 9a: the property grid, outline and toolbox as pages of their own (IDE tool windows), attached to the
// document the designer page opened. Selection made in any page reaches all of them; edits reach the source.
const VIEW = `<UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             Width="400" Height="300">
    <Grid x:Name="grid">
        <Button x:Name="ok" Content="OK" Width="80" Height="24"/>
    </Grid>
</UserControl>
`;

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-panels-')), 'MainView.xaml');
  writeFileSync(file, VIEW);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1000, height: 600 });
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', /^[1-9]/);
});

test.afterEach(async () => {
  await server?.stop();
});

// Opens a panel page attached to the designer page's document, as an IDE tool window would.
async function openPanel(designer: Page, kind: string): Promise<Page> {
  const documentId = await designer.locator('body').getAttribute('data-document-id');
  expect(documentId).toMatch(/^[1-9]/);
  const url = new URL(server.url);
  url.searchParams.delete('file');
  url.searchParams.set('panel', kind);
  url.searchParams.set('document', documentId!);
  const page = await designer.context().newPage();
  await page.setViewportSize({ width: 320, height: 600 });
  await page.goto(url.toString());
  await expect(page.locator('body')).toHaveAttribute('data-panel', kind);
  await expect(page.locator('#status')).toHaveAttribute('data-state', 'initialized');
  return page;
}

test('selection made in the designer, the outline page or the property page reaches all of them', async ({ page }) => {
  const outline = await openPanel(page, 'outline');
  const properties = await openPanel(page, 'properties');
  await expect(outline.locator('#outline-tree')).toHaveAttribute('data-nodes', '3');
  await expect(outline.locator('#surface')).toBeHidden();

  // The outline page selects the button.
  await outline.locator('.outline-row[data-id="e2"]').click();
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e2');
  await expect(properties.locator('#prop-target')).toHaveText('ok (Button)');
  await expect(outline.locator('.outline-row[data-id="e2"]')).toHaveAttribute('aria-selected', 'true');

  // The designer page selects the grid (through its own outline).
  await page.click('#tb-outline');
  await page.locator('#outline .outline-row[data-id="e1"]').click();
  await expect(outline.locator('.outline-row[data-id="e1"]')).toHaveAttribute('aria-selected', 'true');
  await expect(outline.locator('.outline-row[data-id="e2"]')).toHaveAttribute('aria-selected', 'false');
  await expect(properties.locator('#prop-target')).toHaveText('grid (Grid)');
});

test('a brush picker left open in the property page does not keep it on the element shown before', async ({ page }) => {
  const outline = await openPanel(page, 'outline');
  const properties = await openPanel(page, 'properties');
  await outline.locator('.outline-row[data-id="e2"]').click();
  await expect(properties.locator('#prop-target')).toHaveText('ok (Button)');
  await properties.locator('.prop-swatch').first().click();
  await expect(properties.locator('.color-picker')).toHaveCount(1);

  // Another element selected (here in the outline page, in the IDE on the surface): the picker closes, the grid follows.
  await outline.locator('.outline-row[data-id="e1"]').click();
  await expect(properties.locator('#prop-target')).toHaveText('grid (Grid)');
  await expect(properties.locator('.color-picker')).toHaveCount(0);
});

test('a property set in the separate grid changes the source and the designer', async ({ page }) => {
  const properties = await openPanel(page, 'properties');
  const outline = await openPanel(page, 'outline');
  await outline.locator('.outline-row[data-id="e2"]').click();
  await expect(properties.locator('#prop-target')).toHaveText('ok (Button)');
  // The rows the Layout and Text blocks take over are listed with Show all properties on (Phase 16d).
  await properties.click('#prop-show-all');

  const before = await page.locator('#selection-info').getAttribute('data-bounds');
  const width = properties.locator('.prop-row[data-name="Width"] input');
  await width.fill('120');
  await width.press('Enter');
  await expect(properties.locator('.prop-row[data-name="Width"] input')).toHaveValue('120');

  // The designer page sees the change: dirty, and the selection is 120 wide.
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await expect(page.locator('#selection-info')).not.toHaveAttribute('data-bounds', before ?? '');
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', / 120 24$/);
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  expect(readFileSync(file, 'utf8')).toBe(VIEW.replace('Width="80"', 'Width="120"'));

  // Undo in the designer page reaches the separate grid: the button stays selected everywhere and is 80 wide
  // again, also when the outline page selects it again.
  await page.keyboard.press('Control+Z');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await expect(properties.locator('.prop-row[data-name="Width"] input')).toHaveValue('80');
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e2');
  await outline.locator('.outline-row[data-id="e2"]').click();
  await expect(properties.locator('.prop-row[data-name="Width"] input')).toHaveValue('80');
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', / 80 24$/);
});

test('the toolbox page adds a control into the selected container on a double-click', async ({ page }) => {
  const toolbox = await openPanel(page, 'toolbox');
  const outline = await openPanel(page, 'outline');
  await outline.locator('.outline-row[data-id="e1"]').click();
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e1');
  // A single click only selects the item; a double-click adds one control (not one per click).
  await toolbox.locator('.toolbox-item[data-item="wpf:CheckBox"]').click();
  await toolbox.waitForTimeout(300);
  await expect(outline.locator('#outline-tree')).toHaveAttribute('data-nodes', '3');
  await toolbox.locator('.toolbox-item[data-item="wpf:CheckBox"]').dblclick();
  await expect(outline.locator('#outline-tree')).toHaveAttribute('data-nodes', '4');
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '4');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
});

test('a panel page tells when the designer closes the document', async ({ page }) => {
  const outline = await openPanel(page, 'outline');
  await page.close();
  await expect(outline.locator('#status')).toHaveAttribute('data-state', 'disconnected');
  await expect(outline.locator('#status')).toContainText('was closed');
});

// The Create Data Binding dialog in a narrow property page (VS Code's side panel is about 459 px wide by default): it
// was cut off on the right (the Options row of two columns did not shrink). Every control stays inside the dialog and
// the page, nothing scrolls sideways, and OK and Cancel can be reached.
for (const width of [459, 360, 320]) {
  test(`the binding dialog fits a ${width} px wide property page`, async ({ page }) => {
    const properties = await openPanel(page, 'properties');
    await properties.setViewportSize({ width, height: 640 });
    const outline = await openPanel(page, 'outline');
    await outline.locator('.outline-row[data-id="e2"]').click();
    await expect(properties.locator('#prop-target')).toHaveText('ok (Button)');
    await properties.locator('.prop-row[data-name="Content"] button.prop-source').click();
    await properties.locator('.context-menu-item[data-command="binding"]').click();
    const dialog = properties.locator('#binding-dialog');
    await expect(dialog).toBeVisible();
    // The element's own members (long type names) in the list.
    await properties.selectOption('#binding-source', 'self');
    await expect(properties.locator('#binding-members .binding-member[data-path]').first()).toBeVisible();

    const layout = await dialog.evaluate(d => {
      const box = d.getBoundingClientRect();
      const inner = { left: box.left + d.clientLeft, right: box.left + d.clientLeft + d.clientWidth };
      const outside = [...d.querySelectorAll<HTMLElement>('input, select, button, fieldset, #binding-members, #binding-preview')]
        .filter(e => e.getClientRects().length > 0)
        .map(e => ({ id: e.id || e.className || e.tagName, rect: e.getBoundingClientRect() }))
        .filter(e => e.rect.left < inner.left - 0.5 || e.rect.right > inner.right + 0.5)
        .map(e => `${e.id} ${Math.round(e.rect.left)}..${Math.round(e.rect.right)}`);
      return {
        left: box.left,
        right: box.right,
        viewport: document.documentElement.clientWidth,
        scrolls: d.scrollWidth > d.clientWidth + 1,
        page: document.documentElement.scrollWidth > document.documentElement.clientWidth + 1,
        inner,
        outside,
      };
    });
    expect(layout.outside).toEqual([]);
    expect(layout.scrolls).toBe(false);
    expect(layout.page).toBe(false);
    expect(layout.left).toBeGreaterThanOrEqual(0);
    expect(layout.right).toBeLessThanOrEqual(layout.viewport);

    // OK and Cancel are on screen (scrolled into view inside the dialog when it is short of height).
    for (const id of ['#binding-ok', '#binding-cancel']) {
      const button = properties.locator(id);
      await button.scrollIntoViewIfNeeded();
      await expect(button).toBeInViewport({ ratio: 1 });
    }

    await properties.click('#binding-cancel');
    await expect(dialog).toHaveCount(0);
  });
}
