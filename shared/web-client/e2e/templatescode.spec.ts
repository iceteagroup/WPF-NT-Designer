// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 16q: Edit Additional Templates, the ContextMenu designer and the binding editor's Ancestor members, through
// the UI. The saved source is the spec.
const VIEW = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:sys="clr-namespace:System;assembly=System.Runtime"
        Width="500" Height="400">
    <ListBox x:Name="list" Canvas.Left="20" Canvas.Top="20" Width="150" Height="100">
        <sys:String>One</sys:String>
    </ListBox>
    <Button x:Name="ok" Content="OK" Canvas.Left="250" Canvas.Top="20" Width="80" Height="24"/>
    <StackPanel x:Name="panel" Canvas.Left="20" Canvas.Top="200" Width="200">
        <TextBox x:Name="box" Width="120"/>
    </StackPanel>
</Canvas>
`;

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-16q-')), 'View.xaml');
  writeFileSync(file, VIEW);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1300, height: 820 });
  await page.goto(server.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '5');
});

test.afterEach(async () => {
  await server?.stop();
});

async function saved(page: Page): Promise<string> {
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  return readFileSync(file, 'utf8');
}

async function rightClick(page: Page, x: number, y: number): Promise<void> {
  const box = (await page.locator('#overlay').boundingBox())!;
  await page.mouse.click(box.x + x, box.y + y, { button: 'right' });
  await expect(page.locator('.context-menu')).toBeVisible();
}

const item = (page: Page, label: string) => page.locator('.context-menu-item', { has: page.locator('.context-menu-label', { hasText: new RegExp(`^${label.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`) }) });

// e0 Canvas, e1 ListBox "list", e2 its string item, e3 Button "ok", e4 StackPanel "panel", e5 TextBox "box".
const IDS: Record<string, string> = { list: 'e1', ok: 'e3', box: 'e5' };

/** Selects an element through the document outline. */
async function select(page: Page, name: string): Promise<void> {
  if (await page.locator('#outline').isHidden()) await page.click('#tb-outline');
  await page.locator(`.outline-row[data-id="${IDS[name]}"]`).click();
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', IDS[name]!);
}

test('Edit Additional Templates: an ItemsControl\'s submenu writes the resource and enters the item template', async ({ page }) => {
  // A Button has no additional templates: the submenu is disabled.
  await rightClick(page, 290, 32);
  await expect(item(page, 'Edit Additional Templates')).toHaveAttribute('aria-disabled', 'true');
  await page.keyboard.press('Escape');

  // A ListBox: Generated Items, Generated Item Container and Layout of Items, each with the three commands.
  await rightClick(page, 90, 70);
  await item(page, 'Edit Additional Templates').hover();
  await expect(item(page, 'Edit Generated Item Container (ItemContainerStyle)')).toBeVisible();
  await expect(item(page, 'Edit Layout of Items (ItemsPanel)')).toBeVisible();
  await item(page, 'Edit Generated Items (ItemTemplate)').hover();
  await expect(item(page, 'Edit Current')).toBeVisible();
  await expect(item(page, 'Edit a Copy…')).toBeVisible();
  await item(page, 'Create Empty…').click();
  await expect(page.locator('dialog.resource-dialog')).toBeVisible();
  await page.click('#resource-ok');

  // As Visual Studio does, the new DataTemplate is edited in place, on the first item.
  await expect(page.locator('#scope-bar')).toBeVisible();
  await expect(page.locator('#scope-control')).toHaveText('list (ListBox)');
  const text = await saved(page);
  expect(text).toContain('<DataTemplate x:Key="DataTemplate1">\n            <Grid/>\n        </DataTemplate>');
  expect(text).toContain('<ListBox x:Name="list" Canvas.Left="20" Canvas.Top="20" Width="150" Height="100" ItemTemplate="{DynamicResource DataTemplate1}">');
});

test('a ContextMenu added with "New" is shown open while its owner is selected, and gets items from the Items editor', async ({ page }) => {
  await select(page, 'ok');
  await page.click('#tb-properties');
  await expect(page.locator('#prop-target')).toHaveText('ok (Button)');
  // ContextMenu is in the Miscellaneous drawer: the search finds it.
  await page.fill('#prop-filter', 'contextmenu');
  const contextMenu = page.locator('#prop-list > .prop-row[data-name="ContextMenu"]');
  await contextMenu.locator('.prop-new').click();
  await page.locator('.new-picker .new-type[data-type="ContextMenu"]').click();
  expect(await saved(page)).toContain('<Button x:Name="ok" Content="OK" Canvas.Left="250" Canvas.Top="20" Width="80" Height="24">\n        <Button.ContextMenu>\n            <ContextMenu/>\n        </Button.ContextMenu>\n    </Button>');

  // Its owner selected, the menu is on the surface: the outline lists it under the button.
  const menuRow = page.locator('.outline-row', { hasText: 'ContextMenu' });
  await expect(menuRow).toHaveCount(1);
  await menuRow.click();
  await page.fill('#prop-filter', '');

  // The Items editor of the ContextMenu adds a MenuItem.
  const items = page.locator('#prop-list > .prop-row[data-name="Items"]');
  await items.locator('.prop-editor').click();
  const frame = page.locator('#editor-frame');
  await expect(frame).toHaveAttribute('data-frames', /^[1-9]/);
  const box = (await frame.boundingBox())!;
  await page.mouse.click(box.x + 100, box.y + 20);
  await page.keyboard.type('Copy');
  await page.mouse.click(box.x + 264, box.y + 20);
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.click('#editor-close');
  expect(await saved(page)).toContain('<ContextMenu>\n                <MenuItem Header="Copy"/>\n            </ContextMenu>');

  // The menu is still shown (the ContextMenu is selected): its new item is on the surface and can be selected.
  const itemRow = page.locator('.outline-row', { hasText: 'MenuItem' });
  await expect(itemRow).toHaveCount(1);
  await itemRow.click();
  await page.fill('#prop-filter', 'header');
  await expect(page.locator('#prop-list > .prop-row[data-name="Header"] input')).toHaveValue('Copy');

  // Another element selected: the menu closes, and its rows leave the outline.
  await select(page, 'list');
  await expect(itemRow).toHaveCount(0);
});

test('the binding editor lists the members of an ancestor type, and picking one writes the path', async ({ page }) => {
  await select(page, 'box');
  await page.click('#tb-properties');
  await expect(page.locator('#prop-target')).toHaveText('box (TextBox)');
  await page.locator('#prop-list > .prop-row[data-name="Text"] button.prop-source').click();
  await page.locator('.context-menu-item[data-command="binding"]').click();
  await expect(page.locator('#binding-dialog')).toBeVisible();

  await page.selectOption('#binding-source', 'ancestor');
  await page.fill('#binding-ancestor', 'StackPanel');
  await page.locator('#binding-ancestor').press('Tab');
  const member = page.locator('.binding-member[data-path="Orientation"]');
  await expect(member).toBeVisible();
  await expect(page.locator('#binding-where')).toContainText('StackPanel');
  await member.click();
  await expect(page.locator('#binding-path')).toHaveValue('Orientation');
  await expect(page.locator('#binding-preview')).toHaveText('{Binding Orientation, RelativeSource={RelativeSource AncestorType=StackPanel}}');
  // More settings are written too.
  await page.fill('#binding-delay', '300');
  await expect(page.locator('#binding-preview')).toHaveText('{Binding Orientation, RelativeSource={RelativeSource AncestorType=StackPanel}, Delay=300}');
  await page.click('#binding-ok');
  expect(await saved(page)).toContain('<TextBox x:Name="box" Width="120" Text="{Binding Orientation, RelativeSource={RelativeSource AncestorType=StackPanel}, Delay=300}"/>');
});
