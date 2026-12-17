// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 7: the property grid and the events tab, driven through the UI; the saved files are the spec.
const VIEW = `<UserControl x:Class="Sample.Views.MainView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             Width="400" Height="300">
    <Grid x:Name="grid">
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width="100"/>
            <ColumnDefinition/>
        </Grid.ColumnDefinitions>
        <Button x:Name="ok" Content="OK" Width="80" Height="24"/>
    </Grid>
</UserControl>
`;

const CODE = `using System.Windows;
using System.Windows.Controls;

namespace Sample.Views;

public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();
    }
}
`;

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-props-')), 'MainView.xaml');
  writeFileSync(file, VIEW);
  writeFileSync(`${file}.cs`, CODE);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1200, height: 700 });
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', /^[1-9]/);
  // Select the button through the outline, then show the properties.
  await page.click('#tb-outline');
  await page.locator('.outline-row[data-id="e5"]').click();
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e5');
  await page.click('#tb-properties');
  await expect(page.locator('#prop-target')).toHaveText('ok (Button)');
  // The rows the Layout and Text blocks take over are listed with Show all properties on (Phase 16d).
  await page.click('#prop-show-all');
  await expect(page.locator('#prop-show-all')).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('.prop-row[data-name="Margin"]')).toBeVisible();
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

async function type(page: Page, name: string, value: string): Promise<void> {
  // The row's main text box (a Thickness row also has four side boxes).
  const input = page.locator(`#prop-${name.replace(/\W/g, '-')}`);
  await input.fill(value);
  await input.press('Enter');
  await expect(page.locator(`.prop-row[data-name="${name}"]`)).toHaveAttribute('data-source', 'local');
}

test('Margin, alignment and Grid placement edited in the property grid write the source', async ({ page }) => {
  const width = page.locator('.prop-row[data-name="Width"]');
  await expect(width).toHaveAttribute('data-source', 'local');
  await expect(width.locator('input')).toHaveValue('80');
  await expect(page.locator('.prop-row[data-name="Grid.Column"]')).toHaveAttribute('data-source', 'default');

  await type(page, 'Margin', '10,5,0,0');
  await page.locator('.prop-row[data-name="HorizontalAlignment"] select').selectOption('Left');
  await expect(page.locator('.prop-row[data-name="HorizontalAlignment"]')).toHaveAttribute('data-source', 'local');
  await type(page, 'Grid.Column', '1');
  expect(await saved(page)).toContain('<Button x:Name="ok" Content="OK" Width="80" Height="24" Margin="10,5,0,0" HorizontalAlignment="Left" Grid.Column="1"/>');

  // Reset removes the attribute.
  await page.locator('.prop-row[data-name="Margin"] .prop-reset').click();
  await expect(page.locator('.prop-row[data-name="Margin"]')).toHaveAttribute('data-source', 'default');
  expect(await saved(page)).toContain('<Button x:Name="ok" Content="OK" Width="80" Height="24" HorizontalAlignment="Left" Grid.Column="1"/>');
});

test('an invalid value is refused and the source is unchanged', async ({ page }) => {
  const input = page.locator('.prop-row[data-name="Width"] input');
  await input.fill('wide');
  await input.press('Enter');
  await expect(page.locator('#status')).toHaveAttribute('data-state', 'error');
  await expect(page.locator('#status')).toContainText("'wide' is not a valid Double for Width");
  await expect(page.locator('.prop-row[data-name="Width"] input')).toHaveValue('80');
  expect(readFileSync(file, 'utf8')).toBe(VIEW);
});

test('the search box filters properties', async ({ page }) => {
  await page.fill('#prop-filter', 'align');
  await expect(page.locator('.prop-row[data-name="HorizontalAlignment"]')).toBeVisible();
  await expect(page.locator('.prop-row[data-name="Width"]')).toHaveCount(0);
});

test('double-clicking an event creates the handler in the code-behind and wires it', async ({ page }) => {
  await page.click('#prop-tab-events');
  const click = page.locator('.event-row[data-name="Click"] input');
  await click.dblclick();
  await expect(page.locator('#properties')).toHaveAttribute('data-last-handler', /^ok_Click .*MainView\.xaml\.cs:13$/);
  // Standalone shows the code-behind read-only at the new handler (Phase 16q; an IDE host opens its editor there).
  const code = page.locator('#source-dialog');
  await expect(code).toBeVisible();
  await expect(code.locator('header span')).toHaveText(/MainView\.xaml\.cs$/);
  await expect(code.locator('.source-line.marked')).toHaveAttribute('data-line', '13');
  await expect(code.locator('.source-line.marked')).toContainText('private void ok_Click(');
  await code.locator('header button').click();
  await expect(code).toBeHidden();
  expect(readFileSync(`${file}.cs`, 'utf8')).toContain(`        InitializeComponent();
    }

    private void ok_Click(object sender, RoutedEventArgs e)
    {
    }
}
`);
  expect(await saved(page)).toContain('<Button x:Name="ok" Content="OK" Width="80" Height="24" Click="ok_Click"/>');
  await expect(click).toHaveValue('ok_Click');
});

test('F7 and View Code show the code-behind at its class (Phase 16q)', async ({ page }) => {
  await page.locator('#overlay').click({ position: { x: 300, y: 250 } });
  await page.keyboard.press('F7');
  const code = page.locator('#source-dialog');
  await expect(code).toBeVisible();
  await expect(code.locator('header span')).toHaveText(/MainView\.xaml\.cs$/);
  await expect(code.locator('.source-line.marked')).toHaveAttribute('data-line', '6');
  await expect(code.locator('.source-line.marked')).toContainText('public partial class MainView');
  await code.locator('header button').click();

  // The same from the surface's context menu.
  const box = (await page.locator('#overlay').boundingBox())!;
  await page.mouse.click(box.x + 300, box.y + 250, { button: 'right' });
  await page.locator('.context-menu-item', { hasText: 'View Code' }).click();
  await expect(code).toBeVisible();
  await expect(code.locator('.source-line.marked')).toHaveAttribute('data-line', '6');
});

// ---------------------------------------------------------------- Phase 16n: the Properties window

// e0 UserControl, e1 UserControl.Resources, e2 SolidColorBrush, e3 StackPanel, e4 Button, e5 Border.
const RICH = `<UserControl x:Class="Sample.Views.MainView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             Width="400" Height="300" FontSize="20">
    <UserControl.Resources>
        <SolidColorBrush x:Key="Accent" Color="Red"/>
    </UserControl.Resources>
    <StackPanel>
        <Button x:Name="ok" Content="OK" Background="{StaticResource Accent}"/>
        <Border x:Name="box" Width="50" Height="50"/>
    </StackPanel>
</UserControl>
`;

// The richer document, served by a new server; the element is selected and the properties shown.
async function openRich(page: Page, id = 'e4', xaml = RICH): Promise<void> {
  await server.stop();
  writeFileSync(file, xaml);
  server = await startServer(['--file', file]);
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', /^[1-9]/);
  await page.click('#tb-outline');
  await page.locator(`.outline-row[data-id="${id}"]`).click();
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', id);
  await page.click('#tb-properties');
  await expect(page.locator('#prop-target')).toHaveAttribute('data-id', id);
  // A new server is a new origin: Show all properties starts off again (Phase 16d).
  await page.click('#prop-show-all');
  await expect(page.locator('.prop-row[data-name="Width"]')).toBeVisible();
}

const prop = (page: Page, name: string) => page.locator(`#prop-list > .prop-row[data-name="${name}"]`);

async function menu(page: Page, name: string, command: string, ...submenus: string[]): Promise<void> {
  await prop(page, name).locator('button.prop-source').click();
  for (const label of submenus) await page.locator('.context-menu-item', { hasText: label }).first().click();
  await page.locator(`.context-menu-item[data-command="${command}"]`).click();
}

test('the header shows the type and a Name box that writes x:Name; several elements show "Multiple elements"', async ({ page }) => {
  await expect(page.locator('#prop-type')).toHaveText('Button');
  await expect(page.locator('#prop-icon svg')).toHaveCount(1);
  await expect(page.locator('#prop-name')).toHaveValue('ok');
  // The name is the header's box, not a row.
  await expect(page.locator('.prop-row[data-name="Name"]')).toHaveCount(0);
  await page.locator('#prop-name').fill('save');
  await page.locator('#prop-name').press('Enter');
  await expect(page.locator('#prop-target')).toHaveText('save (Button)');
  expect(await saved(page)).toContain('<Button x:Name="save" Content="OK"');

  // Emptied, the name goes; a new name is written as x:Name, first.
  await page.locator('#prop-name').fill('');
  await page.locator('#prop-name').press('Enter');
  expect(await saved(page)).toContain('<Button Content="OK" Width="80" Height="24"/>');
  await page.locator('#prop-name').fill('again');
  await page.locator('#prop-name').press('Enter');
  expect(await saved(page)).toContain('<Button x:Name="again" Content="OK" Width="80" Height="24"/>');
  await page.locator('.outline-row[data-id="e1"]').click();
  await expect(page.locator('#prop-name')).toHaveValue('grid');

  // Several: no name, "Multiple elements", only the shared properties.
  await page.locator('.outline-row[data-id="e5"]').click({ modifiers: ['Control'] });
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', /e1/);
  await expect(page.locator('#prop-type')).toHaveText('Multiple elements');
  await expect(page.locator('#prop-name')).toBeDisabled();
  await expect(page.locator('#prop-name')).toHaveValue('');
});

test('arrange by source groups local values, resources, inherited and default ones', async ({ page }) => {
  await openRich(page);
  await page.click('#prop-order-source');
  await expect(page.locator('#prop-order-source')).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('#prop-order-source svg.tool-icon[data-icon="bysource"]')).toHaveCount(1);
  await expect(page.locator('#prop-list')).toHaveAttribute('data-order', 'source');
  const groups = await page.locator('#prop-list h3').evaluateAll(hs => hs.map(h => (h as HTMLElement).dataset.group));
  // Visual Studio's order; the button has no binding or other expression.
  expect(groups.filter(g => ['Local', 'Resource', 'Inherited', 'Default'].includes(g!))).toEqual(['Local', 'Resource', 'Inherited', 'Default']);
  await expect(prop(page, 'Content')).toHaveAttribute('data-group', 'Local');
  await expect(prop(page, 'Background')).toHaveAttribute('data-group', 'Resource');
  await expect(prop(page, 'FontSize')).toHaveAttribute('data-group', 'Inherited');
  await expect(prop(page, 'Width')).toHaveAttribute('data-group', 'Default');
  // Each group's rows follow its heading.
  const order = await page.locator('#prop-list > h3, #prop-list > .prop-row').evaluateAll(els => els.map(e => (e as HTMLElement).dataset.group ?? ''));
  const headings = order.map((g, i) => [g, i] as const).filter((_, i) => order[i] !== '' && i === order.indexOf(order[i]!));
  expect(headings.map(([g]) => g)).toEqual(groups);
});

test('the Miscellaneous drawer is closed until opened, and searching opens it', async ({ page }) => {
  const drawer = page.locator('#prop-drawer');
  await expect(drawer).toHaveAttribute('aria-expanded', 'false');
  await expect(prop(page, 'ToolTipService.ShowDuration')).toHaveCount(0);
  await drawer.click();
  await expect(page.locator('#prop-drawer')).toHaveAttribute('aria-expanded', 'true');
  await expect(prop(page, 'ToolTipService.ShowDuration')).toBeVisible();
  await page.locator('#prop-drawer').click();
  await expect(prop(page, 'ToolTipService.ShowDuration')).toHaveCount(0);
  await page.fill('#prop-filter', 'showduration');
  await expect(prop(page, 'ToolTipService.ShowDuration')).toBeVisible();
  // The attached properties Visual Studio lists on every element, Accessibility among the categories.
  await page.fill('#prop-filter', 'automation');
  await expect(prop(page, 'AutomationProperties.Name')).toBeVisible();
  await expect(page.locator('#prop-list h3[data-category="Accessibility"]')).toHaveCount(1);
});

test('the marker menu: Custom Expression, Local Resource, System Resource and Reset', async ({ page }) => {
  await openRich(page, 'e5');
  // Custom Expression: any markup extension.
  await menu(page, 'Tag', 'custom');
  await page.locator('#custom-expression').fill('{x:Static SystemParameters.CaptionHeight}');
  await page.click('#custom-expression-ok');
  await expect(prop(page, 'Tag')).toHaveAttribute('data-source', 'expression');
  expect(await saved(page)).toContain('Tag="{x:Static SystemParameters.CaptionHeight}"');

  // Local Resource: StaticResource or DynamicResource.
  await menu(page, 'Background', 'use:DynamicResource:Accent', 'Local Resource', 'DynamicResource');
  await expect(prop(page, 'Background')).toHaveAttribute('data-group', 'Resource');
  expect(await saved(page)).toContain('Background="{DynamicResource Accent}"');
  await menu(page, 'Background', 'use:StaticResource:Accent', 'Local Resource', 'StaticResource');
  expect(await saved(page)).toContain('Background="{StaticResource Accent}"');

  // System Resource: the keys that fit, written as DynamicResource to x:Static.
  await menu(page, 'BorderBrush', 'system:SystemColors.ControlDarkBrushKey', 'System Resource');
  expect(await saved(page)).toContain('BorderBrush="{DynamicResource {x:Static SystemColors.ControlDarkBrushKey}}"');
  await expect(prop(page, 'BorderBrush')).toHaveAttribute('data-source', 'expression');

  // Reset.
  await menu(page, 'BorderBrush', 'reset');
  await expect(prop(page, 'BorderBrush')).toHaveAttribute('data-source', 'default');
  expect(await saved(page)).not.toContain('BorderBrush=');
});

test('the marker menu: Convert to Local Value, Edit Resource and Go To Source', async ({ page }) => {
  await openRich(page);
  // Go To Source: the split view's XAML with the attribute selected.
  await menu(page, 'Background', 'source');
  await expect(page.locator('#xaml-pane')).toBeVisible();
  const selected = (): Promise<string> => page.locator('#xaml-text').evaluate((t: HTMLTextAreaElement) => t.value.slice(t.selectionStart, t.selectionEnd));
  await expect.poll(selected).toBe('Background="{StaticResource Accent}"');
  await expect(page.locator('#properties')).toHaveAttribute('data-last-location', '9:42');

  // Edit Resource: the resource's definition.
  await menu(page, 'Background', 'editresource');
  await expect.poll(selected).toBe('<SolidColorBrush x:Key="Accent" Color="Red"/>');

  // Convert to Local Value: the resource's current value, written as text.
  await menu(page, 'Background', 'tolocal');
  await expect(prop(page, 'Background')).toHaveAttribute('data-source', 'local');
  expect(await saved(page)).toContain('<Button x:Name="ok" Content="OK" Background="#FFFF0000"/>');

  // Not set in the XAML: Go To Source is disabled.
  await prop(page, 'Width').locator('button.prop-source').click();
  await expect(page.locator('.context-menu-item[data-command="source"]')).toHaveAttribute('aria-disabled', 'true');
  await page.keyboard.press('Escape');
});

// Phase 16n with 16f: Go To Source selects through the XAML pane's folds. e4 inner StackPanel, e5 Button.
const NESTED = `<UserControl x:Class="Sample.Views.MainView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <StackPanel>
        <Border x:Name="first">
            <TextBlock Text="A"/>
        </Border>
        <StackPanel x:Name="inner">
            <Button x:Name="ok" Content="OK" Background="Red"/>
        </StackPanel>
    </StackPanel>
</UserControl>
`;

test('Go To Source on an element inside a folded parent opens the fold and selects the attribute', async ({ page }) => {
  await openRich(page, 'e5', NESTED);
  await expect(page.locator('#prop-target')).toHaveText('ok (Button)');
  const pane = page.locator('#xaml-pane');
  const text = page.locator('#xaml-text');
  const selected = (): Promise<string> => text.evaluate((t: HTMLTextAreaElement) => t.value.slice(t.selectionStart, t.selectionEnd));
  // The first Go To Source opens the split view (its toolbar button can be in the overflow with the panels open).
  await menu(page, 'Background', 'source');
  await expect(pane).toBeVisible();
  await expect.poll(selected).toBe('Background="Red"');

  // Fold the Border before the button (lines 5 to 7) and the StackPanel around it (lines 8 to 10).
  const line = (n: number) => page.locator(`.xaml-gutter [data-line="${n}"] .xaml-fold`);
  await line(5).click();
  await line(8).click();
  await expect(pane).toHaveAttribute('data-folds', '2');
  await expect(text).not.toHaveValue(/Background=/);
  // The caret in the pane can select another element: select the button again (the pane loses its selection).
  await page.locator('.outline-row[data-id="e1"]').click();
  // The grid shows the other element first, so the checks below cannot pass on the button's earlier rows.
  await expect(page.locator('#prop-target')).toHaveAttribute('data-id', 'e1');
  await page.locator('.outline-row[data-id="e5"]').click();
  await expect(page.locator('#prop-target')).toHaveText('ok (Button)');
  await expect(prop(page, 'Background')).toHaveAttribute('data-source', 'local');
  await expect(pane).toHaveAttribute('data-folds', '2');
  await expect.poll(selected).not.toBe('Background="Red"');

  // Go To Source again: the StackPanel opens, the Border's fold (which moves the offsets) stays, the attribute is selected.
  await menu(page, 'Background', 'source');
  await expect.poll(selected).toBe('Background="Red"');
  await expect(pane).toHaveAttribute('data-folds', '1');
  await expect(line(5)).toHaveAttribute('aria-expanded', 'false');
  await expect(text).not.toHaveValue(/TextBlock/);
  // Nothing was written.
  await expect(page.locator('body')).not.toHaveAttribute('data-dirty', 'true');
  expect(readFileSync(file, 'utf8')).toBe(NESTED);
});

test('with several elements, Reset and the resource items act on all of them', async ({ page }) => {
  await openRich(page);
  await type(page, 'Margin', '4');
  await page.locator('.outline-row[data-id="e5"]').click();
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e5');
  await expect(page.locator('#prop-name')).toHaveValue('box');
  await type(page, 'Margin', '8');
  await page.locator('.outline-row[data-id="e4"]').click({ modifiers: ['Control'] });
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', /e4/);
  await expect(page.locator('#prop-type')).toHaveText('Multiple elements');
  expect(await saved(page)).toMatch(/<Button x:Name="ok" Content="OK" Background="\{StaticResource Accent\}" Margin="4"\/>\s*<Border x:Name="box" Width="50" Height="50" Margin="8"\/>/);

  // A resource on both, then Reset on both.
  await menu(page, 'BorderBrush', 'use:StaticResource:Accent', 'Local Resource', 'StaticResource');
  let text = await saved(page);
  expect(text).toContain('<Button x:Name="ok" Content="OK" Background="{StaticResource Accent}" Margin="4" BorderBrush="{StaticResource Accent}"/>');
  expect(text).toContain('<Border x:Name="box" Width="50" Height="50" Margin="8" BorderBrush="{StaticResource Accent}"/>');
  // Binding is for one element.
  await prop(page, 'Margin').locator('button.prop-source').click();
  await expect(page.locator('.context-menu-item[data-command="binding"]')).toHaveAttribute('aria-disabled', 'true');
  await page.locator('.context-menu-item[data-command="reset"]').click();
  text = await saved(page);
  expect(text).toContain('<Button x:Name="ok" Content="OK" Background="{StaticResource Accent}" BorderBrush="{StaticResource Accent}"/>');
  expect(text).toContain('<Border x:Name="box" Width="50" Height="50" BorderBrush="{StaticResource Accent}"/>');
});

test('with several elements whose sources differ, Reset resets the one that sets the property', async ({ page }) => {
  await openRich(page);
  await type(page, 'Margin', '4');
  // Saved, so that the Reset below makes the document dirty again (without it, Reset brings back the saved text).
  expect(await saved(page)).toContain('<Button x:Name="ok" Content="OK" Background="{StaticResource Accent}" Margin="4"/>');
  await page.locator('.outline-row[data-id="e5"]').click({ modifiers: ['Control'] });
  await expect(page.locator('#prop-type')).toHaveText('Multiple elements');
  // One local value and one default: the row shows no common source, and Reset is still offered.
  await expect(prop(page, 'Margin')).toHaveAttribute('data-source', 'default');
  await expect(prop(page, 'Margin').locator('.prop-reset')).toHaveCount(1);
  await prop(page, 'Margin').locator('button.prop-source').click();
  await expect(page.locator('.context-menu-item[data-command="reset"]')).not.toHaveAttribute('aria-disabled', 'true');
  await page.locator('.context-menu-item[data-command="reset"]').click();
  const text = await saved(page);
  expect(text).toContain('<Button x:Name="ok" Content="OK" Background="{StaticResource Accent}"/>');
  expect(text).toContain('<Border x:Name="box" Width="50" Height="50"/>');
});

test('"New" writes a ToolTip as a property element and shows its properties as sub-rows', async ({ page }) => {
  await prop(page, 'ToolTip').locator('.prop-new').click();
  const types = page.locator('.new-picker .new-type');
  await expect(types.first()).toHaveAttribute('data-type', 'ToolTip');
  await types.first().click();
  await expect(prop(page, 'ToolTip').locator('.prop-subexpand')).toHaveAttribute('aria-expanded', 'true');
  await expect(page.locator('.prop-subrows[data-owner="ToolTip"] .prop-row[data-name="Placement"]')).toBeVisible();
  expect(await saved(page)).toContain('<Button x:Name="ok" Content="OK" Width="80" Height="24">\n            <Button.ToolTip>\n                <ToolTip/>\n            </Button.ToolTip>\n        </Button>');

  // A sub-row writes the object's property.
  await page.locator('.prop-subrows[data-owner="ToolTip"] .prop-row[data-name="HasDropShadow"] input[type="checkbox"]').check();
  expect(await saved(page)).toContain('<ToolTip HasDropShadow="True"/>');
  // Folded and unfolded.
  await prop(page, 'ToolTip').locator('.prop-subexpand').click();
  await expect(page.locator('.prop-subrows')).toHaveCount(0);
});

test('the component combo under the toolbar lists the elements and selects one on the surface too', async ({ page }) => {
  const combo = page.locator('#prop-component');
  await expect(combo).toHaveValue('e5');
  await expect(combo.locator('option')).toHaveCount(4); // the empty entry, the UserControl, the Grid, the Button
  const grid = await combo.locator('option', { hasText: /grid\s+Grid/ }).getAttribute('value');
  await combo.selectOption(grid!);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', grid!);
  await expect(page.locator('#prop-target')).toHaveText('grid (Grid)');
  // A selection made elsewhere shows in the combo.
  await page.locator('.outline-row[data-id="e5"]').click();
  await expect(combo).toHaveValue('e5');
});
