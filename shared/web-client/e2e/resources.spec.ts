// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { copyFileSync, mkdtempSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { writeFileSync } from 'node:fs';
import { expect, test, type Page } from '@playwright/test';
import { PNG } from 'pngjs';
import { startServer, type RunningServer } from './server';

// Phase 15b end to end: Edit Style, Edit Template and the property marker's resource commands, on the editing form
// (a 600x400 Canvas: Rectangle "box" 20,20 100x60, Button "ok" 20,100 80x24, ...).

const here = dirname(fileURLToPath(import.meta.url));
const FORM = resolve(here, '../../../tests/WpfNT.Designer.Server.Tests/Editing/Form.xaml');

let server: RunningServer;
let file: string;

test.afterEach(async () => {
  await server?.stop();
});

async function rightClick(page: Page, x: number, y: number): Promise<void> {
  const box = (await page.locator('#overlay').boundingBox())!;
  await page.mouse.click(box.x + x, box.y + y, { button: 'right' });
  await expect(page.locator('.context-menu')).toBeVisible();
}

async function saved(page: Page): Promise<string> {
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  return readFileSync(file, 'utf8');
}

const item = (page: Page, label: string) => page.locator('.context-menu-item', { has: page.locator('.context-menu-label', { hasText: new RegExp(`^${label.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`) }) });

test.describe('Edit Style, Edit Template and the property marker (Phase 15b)', () => {
  test.beforeEach(async ({ page }) => {
    file = join(mkdtempSync(join(tmpdir(), 'designer-res-')), 'Form.xaml');
    copyFileSync(FORM, file);
    server = await startServer(['--file', file]);
    await page.setViewportSize({ width: 1200, height: 800 });
    await page.goto(server.url);
    await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
    await expect(page.locator('#outline-tree [role="treeitem"]')).toHaveCount(9);
  });

  test('Edit Template > Edit a Copy writes a copy of the style, its template included, and uses it', async ({ page }) => {
    // A Rectangle has no template; a Button does.
    await rightClick(page, 60, 50);
    await expect(item(page, 'Edit Template')).toHaveAttribute('aria-disabled', 'true');
    await page.keyboard.press('Escape');

    // As in Visual Studio (NT-4): Create Style Resource, ButtonStyle1, and Apply to all is offered.
    await rightClick(page, 60, 112);
    await item(page, 'Edit Template').hover();
    await item(page, 'Edit a Copy…').click();
    const dialog = page.locator('.resource-dialog');
    await expect(dialog).toBeVisible();
    await expect(dialog.locator('h2')).toHaveText('Create Style Resource');
    await expect(page.locator('#resource-key')).toHaveValue('ButtonStyle1');
    await expect(page.locator('#resource-apply-all')).toBeVisible();
    await page.click('#resource-ok');
    await expect(dialog).toHaveCount(0);

    const text = await saved(page);
    // The focus visual and the style's colours come first as resources of their own (Phase 15e), then the style with
    // its Template setter.
    expect(text).toContain('<Canvas.Resources>\n        <Style x:Key="FocusVisual">');
    expect(text).toContain('\n        <SolidColorBrush x:Key="Button.Static.Background"');
    expect(text).toContain('\n        <Style x:Key="ButtonStyle1" TargetType="{x:Type Button}">');
    expect(text).toContain('<Setter Property="Control.Template">');
    expect(text).toContain('<Button x:Name="ok" Canvas.Left="20" Canvas.Top="100" Width="80" Height="24" Content="OK" Style="{DynamicResource ButtonStyle1}"/>');
  });

  test('Edit Style > Create Empty can apply to all', async ({ page }) => {
    await rightClick(page, 60, 112);
    await item(page, 'Edit Style').hover();
    await item(page, 'Create Empty…').click();
    await expect(page.locator('#resource-key')).toHaveValue('ButtonStyle1');
    await page.locator('#resource-apply-all').check();
    await expect(page.locator('#resource-key')).toBeDisabled();
    await page.click('#resource-ok');
    const text = await saved(page);
    expect(text).toContain('<Canvas.Resources>\n        <Style TargetType="{x:Type Button}"/>\n    </Canvas.Resources>');
    expect(text).toContain('<Button x:Name="ok" Canvas.Left="20" Canvas.Top="100" Width="80" Height="24" Content="OK"/>');
  });

  test('Define in: This document can pick the element whose resources get it', async ({ page }) => {
    await rightClick(page, 60, 112);
    await item(page, 'Edit Style').hover();
    await item(page, 'Create Empty…').click();
    // The root first, then down to the element (Visual Studio's second list); the root by default.
    await expect(page.locator('#resource-owner option')).toHaveText(['Canvas', 'Button ok']);
    await expect(page.locator('#resource-owner')).toHaveValue('e0');
    await page.selectOption('#resource-owner', { label: 'Button ok' });
    await page.click('#resource-ok');
    const text = await saved(page);
    expect(text).not.toContain('<Canvas.Resources>');
    expect(text).toContain('Content="OK" Style="{DynamicResource ButtonStyle1}">\n        <Button.Resources>\n            <Style x:Key="ButtonStyle1" TargetType="{x:Type Button}"/>\n        </Button.Resources>\n    </Button>');
  });

  test('the property marker converts a value to a resource and picks a local resource', async ({ page }) => {
    await page.locator('#overlay').click({ position: { x: 60, y: 112 } });
    await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e2');
    await page.click('#tb-properties');
    await expect(page.locator('#prop-target')).toHaveText('ok (Button)');
    // The rows the Layout and Text blocks take over are listed with Show all properties on (Phase 16d).
    await page.click('#prop-show-all');

    await page.locator('.prop-row[data-name="Width"] button.prop-source').click();
    await expect(page.locator('.context-menu-item[data-command="reset"]')).not.toHaveAttribute('aria-disabled', 'true');
    await page.locator('.context-menu-item[data-command="convert"]').click();
    await expect(page.locator('.resource-dialog h2')).toHaveText('Create Resource');
    await page.fill('#resource-key', 'OkWidth');
    await page.click('#resource-ok');
    await expect(page.locator('.prop-row[data-name="Width"] input')).toHaveValue('{StaticResource OkWidth}');

    // Height is a number too: the local resource is offered for it.
    await page.locator('.prop-row[data-name="Height"] button.prop-source').click();
    // Local Resource offers StaticResource or DynamicResource (Phase 16n).
    await item(page, 'Local Resource').hover();
    await item(page, 'StaticResource').hover();
    await page.locator('.context-menu-item[data-command="use:StaticResource:OkWidth"]').click();
    const text = await saved(page);
    expect(text).toContain('xmlns:sys="clr-namespace:System;assembly=mscorlib"');
    expect(text).toContain('<Canvas.Resources>\n        <sys:Double x:Key="OkWidth">80</sys:Double>\n    </Canvas.Resources>');
    expect(text).toContain('<Button x:Name="ok" Canvas.Left="20" Canvas.Top="100" Width="{StaticResource OkWidth}" Height="{StaticResource OkWidth}" Content="OK"/>');
  });
});

// Phase 16s: the Resources panel (the Data button's side panel, Resources tab), on a Canvas with a resource of each kind
// and a Button "ok" at 40,40 160x60 without content (its background fills it).
const PANEL_VIEW = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:sys="clr-namespace:System;assembly=mscorlib"
        Width="400" Height="300" Background="White">
    <Canvas.Resources>
        <SolidColorBrush x:Key="Accent" Color="#FF00B000"/>
        <Style x:Key="OkStyle" TargetType="{x:Type Button}">
            <Setter Property="BorderBrush" Value="{StaticResource Accent}"/>
        </Style>
        <sys:String x:Key="Caption">Hello</sys:String>
    </Canvas.Resources>
    <Button x:Name="ok" Canvas.Left="40" Canvas.Top="40" Width="160" Height="60"/>
</Canvas>
`;

async function pixel(page: Page, x: number, y: number): Promise<number[]> {
  const data = PNG.sync.read(await page.screenshot({ clip: { x, y, width: 1, height: 1 } })).data;
  return [data[0]!, data[1]!, data[2]!];
}

test.describe('the Resources panel (Phase 16s)', () => {
  test.beforeEach(async ({ page }) => {
    file = join(mkdtempSync(join(tmpdir(), 'designer-respanel-')), 'View.xaml');
    writeFileSync(file, PANEL_VIEW);
    server = await startServer(['--file', file]);
    // Wide enough for the whole toolbar beside the toolbox and the side panel.
    await page.setViewportSize({ width: 1500, height: 800 });
    await page.goto(server.url);
    await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
    await page.click('#tb-data');
    await page.click('#side-tab-resources');
    await expect(page.locator('#resources')).toBeVisible();
    await expect(page.locator('#data')).toBeHidden();
  });

  test('the panel lists the resources by scope, with swatches and values', async ({ page }) => {
    const rows = page.locator('#res-list .res-row');
    await expect(rows).toHaveCount(3);
    await expect(page.locator('#res-list')).toHaveAttribute('data-scopes', 'document');
    await expect(page.locator('.res-scope-name')).toHaveText(['This document']);
    expect(await rows.evaluateAll(r => r.map(e => (e as HTMLElement).dataset.key))).toEqual(['Accent', 'OkStyle', 'Caption']);
    await expect(rows.nth(0).locator('.res-swatch')).toHaveCSS('--swatch', 'rgba(0, 176, 0, 1)');
    await expect(rows.nth(2).locator('.res-preview')).toHaveText('Hello');

    // The filter keeps matching keys and types.
    await page.fill('#res-filter', 'style');
    await expect(rows).toHaveCount(1);
    await expect(rows.first()).toHaveAttribute('data-key', 'OkStyle');
    await page.fill('#res-filter', '');

    // The "+" menu adds a brush with a fresh key, ready to be named.
    await page.locator('.res-scope[data-kind="document"] .res-add').click();
    await page.locator('.context-menu-item[data-command="solidColorBrush"]').click();
    await expect(rows).toHaveCount(4);
    await expect(page.locator('.res-rename')).toHaveValue('Brush1');
    await page.keyboard.press('Escape');
  });

  test('dragging a brush swatch onto a Button changes its background on the surface, and editing the brush repaints it', async ({ page }) => {
    const surface = (await page.locator('#overlay').boundingBox())!;
    const inside = { x: surface.x + 60, y: surface.y + 60 };
    // The Button's own background before the drop.
    expect(await pixel(page, inside.x, inside.y)).not.toEqual([0, 176, 0]);

    const row = page.locator('.res-row[data-key="Accent"]');
    const from = (await row.boundingBox())!;
    await page.mouse.move(from.x + 30, from.y + from.height / 2);
    await page.mouse.down();
    await page.mouse.move(surface.x + 100, surface.y + 70, { steps: 8 });
    await expect(page.locator('.resource-drag')).toBeVisible();
    await page.mouse.move(surface.x + 120, surface.y + 70, { steps: 2 });
    await page.mouse.up();
    await expect(page.locator('.resource-drag')).toHaveCount(0);

    await expect.poll(() => pixel(page, inside.x, inside.y), { timeout: 10_000 }).toEqual([0, 176, 0]);

    // Edit: double-click opens the brush editor on the definition; a colour typed there repaints the Button.
    await page.locator('.res-row[data-key="Accent"]').dblclick();
    await expect(page.locator('.res-editor .color-picker')).toBeVisible();
    const box = page.locator('#res-edit-Accent');
    await box.fill('#FF0000C0');
    await box.press('Enter');
    await expect.poll(() => pixel(page, inside.x, inside.y), { timeout: 10_000 }).toEqual([0, 0, 192]);
    await expect(page.locator('.res-row[data-key="Accent"] .res-swatch')).toHaveCSS('--swatch', 'rgba(0, 0, 192, 1)');

    // Keys pressed on a row stay in the panel: Delete with the Button selected asks about the resource, and the
    // Button stays.
    await page.locator('#overlay').click({ position: { x: 60, y: 60 } });
    await expect(page.locator('#surface')).toHaveAttribute('data-selection', /^e\d+$/);
    await page.locator('.res-row[data-key="OkStyle"]').focus();
    await page.keyboard.press('Delete');
    await expect(page.locator('.res-row[data-key="OkStyle"]')).toHaveCount(0);
    // Still selected (its id moved up with the style gone), still there.
    await expect(page.locator('#surface')).toHaveAttribute('data-selection', /^e\d+$/);
    await expect.poll(() => pixel(page, inside.x, inside.y)).toEqual([0, 0, 192]);

    await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
    await page.keyboard.press('Control+S');
    await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
    const saved = readFileSync(file, 'utf8');
    expect(saved).toContain('<Button x:Name="ok" Canvas.Left="40" Canvas.Top="40" Width="160" Height="60" Background="{StaticResource Accent}"/>');
    expect(saved).toContain('<SolidColorBrush x:Key="Accent" Color="#FF0000C0"/>');
    expect(saved).not.toContain('OkStyle');
  });

  test('a rename in the panel changes the XAML pane, and a referenced resource asks before it goes', async ({ page }) => {
    await page.click('#tb-split');
    const xaml = page.locator('#xaml-text');
    await expect(xaml).toHaveValue(PANEL_VIEW);

    const row = page.locator('.res-row[data-key="Accent"]');
    await row.focus();
    await page.keyboard.press('F2');
    await page.locator('.res-rename').fill('Brand');
    await page.keyboard.press('Enter');
    await expect(xaml).toHaveValue(PANEL_VIEW
      .replace('x:Key="Accent"', 'x:Key="Brand"')
      .replace('{StaticResource Accent}', '{StaticResource Brand}'));
    await expect(page.locator('.res-message')).toContainText('1 reference updated');
    await expect(page.locator('.res-row[data-key="Brand"]')).toHaveCount(1);

    // Delete: refused while the style refers to it, with the count; confirming removes the definition only.
    await page.locator('.res-row[data-key="Brand"]').focus();
    await page.keyboard.press('Delete');
    await expect(page.locator('.res-message')).toContainText('still referenced 1 time');
    await expect(page.locator('.res-message')).toContainText('may fail to load');
    await expect(xaml).toHaveValue(/x:Key="Brand"/);
    await page.click('.res-confirm');
    await expect(page.locator('.res-row[data-key="Brand"]')).toHaveCount(0);
    await expect(xaml).not.toHaveValue(/x:Key="Brand"/);
    await expect(xaml).toHaveValue(/\{StaticResource Brand\}/);
  });
});
