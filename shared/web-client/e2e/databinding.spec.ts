// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { execFileSync } from 'node:child_process';
import { cpSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 9d: the data panel sets the design-time data context to a project type and drags its members onto the
// surface as bound controls; the property grid's marker opens the binding editor, which picks the path from the
// members of the context or of an element. The saved source is the spec.
const VIEW = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="600" Height="400">
    <TextBox x:Name="box" Canvas.Left="10" Canvas.Top="10" Width="120"/>
</Canvas>
`;

const repo = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
const projectDir = join(repo, 'artifacts', 'test-projects', `e2e-data-${process.pid}`);
const project = join(projectDir, 'CustomControls.csproj');
const file = join(projectDir, 'Orders.xaml');
let server: RunningServer;

test.beforeAll(() => {
  // A copy of samples/CustomControls inside the repository (so it builds with the repository's settings), built once.
  rmSync(projectDir, { recursive: true, force: true });
  mkdirSync(projectDir, { recursive: true });
  cpSync(join(repo, 'samples', 'CustomControls'), projectDir, { recursive: true, filter: src => !/[\\/](bin|obj)$/.test(src) });
  execFileSync('dotnet', ['build', project, '-c', 'Debug', '-nologo', '-v:q'], { stdio: 'inherit' });
});

test.afterAll(() => {
  rmSync(projectDir, { recursive: true, force: true });
});

test.beforeEach(async ({ page }) => {
  test.setTimeout(120_000);
  writeFileSync(file, VIEW);
  server = await startServer(['--project', project, '--file', file]);
  await page.setViewportSize({ width: 1300, height: 820 });
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '2');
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

async function chooseContext(page: Page, typeId: string): Promise<void> {
  await page.click('#data-set-context');
  const option = page.locator(`.data-type-option[data-type-id="${typeId}"]`);
  await expect(option).toBeVisible();
  await option.click();
  await expect(page.locator('#data-picker')).toBeHidden();
}

test('the data panel sets the data context and drags members onto the surface', async ({ page }) => {
  await page.click('#tb-data');
  await expect(page.locator('#tb-data')).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('#data-context')).toHaveText('No design-time data context');

  // The picker lists the project's data types, not its controls, and filters.
  await page.click('#data-set-context');
  await expect(page.locator('.data-type-option[data-type-id="CustomControls:CustomControls.OrderViewModel"]')).toBeVisible();
  await expect(page.locator('.data-type-option[data-type-id="CustomControls:CustomControls.Badge"]')).toHaveCount(0);
  await page.fill('#data-type-filter', 'order');
  await expect(page.locator('#data-types')).toHaveAttribute('data-items', '2');
  await page.click('.data-type-option[data-type-id="CustomControls:CustomControls.OrderViewModel"]');
  await expect(page.locator('#data-context')).toHaveText('OrderViewModel');
  await expect(page.locator('#data-tree .data-row')).toHaveCount(7);
  await expect(page.locator('#data-tree .data-row[data-path="Lines"] .data-type')).toHaveText('ObservableCollection<OrderLine>');

  // An object member unfolds into its own members.
  await page.locator('.data-row[data-path="Customer"] .data-twisty').click();
  await expect(page.locator('.data-row[data-path="Customer.Email"]')).toBeVisible();

  // A pointer drag of a member drops a bound control where it is released.
  const surface = (await page.locator('#overlay').boundingBox())!;
  const dragTo = async (path: string, x: number, y: number): Promise<void> => {
    // The tree may still be redrawn by a late refresh: wait until the row is laid out.
    // Grabbed by its name: a collection of objects has a twisty now (its item's members; Phase 16q).
    const row = page.locator(`.data-row[data-path="${path}"] .data-name`);
    await expect.poll(async () => (await row.boundingBox()) !== null).toBe(true);
    const from = (await row.boundingBox())!;
    await page.mouse.move(from.x + 4, from.y + from.height / 2);
    await page.mouse.down();
    await page.mouse.move(surface.x + x, surface.y + y, { steps: 8 });
    await page.mouse.move(surface.x + x + 2, surface.y + y + 2, { steps: 2 });
    await page.mouse.up();
  };
  await dragTo('Number', 60, 80);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '3');
  await dragTo('Lines', 60, 160);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '4');

  const text = await saved(page);
  expect(text).toContain('xmlns:d="http://schemas.microsoft.com/expression/blend/2008"');
  expect(text).toContain('mc:Ignorable="d"');
  expect(text).toContain('d:DataContext="{d:DesignInstance Type=local:OrderViewModel, IsDesignTimeCreatable=True}"');
  expect(text).toMatch(/<TextBox Text="\{Binding Number\}" Canvas\.Left="\d+" Canvas\.Top="\d+" Width="120" Height="24"\/>/);
  expect(text).toMatch(/<DataGrid ItemsSource="\{Binding Lines\}" AutoGenerateColumns="False"[^>]*>\s*<DataGrid.Columns>/);
});

test('a member drag survives the data panel redrawing its rows, and the next drag works', async ({ page }) => {
  await page.click('#tb-data');
  await chooseContext(page, 'CustomControls:CustomControls.OrderViewModel');
  await expect(page.locator('#data-tree .data-row')).toHaveCount(7);
  const nodes = Number(await page.locator('#outline-tree').getAttribute('data-nodes'));
  const surface = (await page.locator('#overlay').boundingBox())!;
  const row = page.locator('.data-row[data-path="Number"]');
  const from = (await row.boundingBox())!;
  await page.mouse.move(from.x + 20, from.y + from.height / 2);
  await page.mouse.down();
  await page.mouse.move(surface.x + 30, surface.y + 30, { steps: 4 });
  // The panel redraws mid-drag (as it does after a drop or a rebuild): the row that took the pointer is replaced.
  await page.locator('.data-row[data-path="Number"]').evaluate(r => r.replaceWith(r.cloneNode(true)));
  await page.mouse.move(surface.x + 60, surface.y + 80, { steps: 4 });
  await page.mouse.up();
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', String(nodes + 1));

  // The drag ended: the next one starts and drops.
  const next = (await page.locator('.data-row[data-path="Lines"] .data-name').boundingBox())!;
  await page.mouse.move(next.x + 4, next.y + next.height / 2);
  await page.mouse.down();
  await page.mouse.move(surface.x + 60, surface.y + 160, { steps: 8 });
  await page.mouse.move(surface.x + 62, surface.y + 162, { steps: 2 });
  await page.mouse.up();
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', String(nodes + 2));
});

test('the binding editor picks the path from the data context and writes the binding', async ({ page }) => {
  await page.click('#tb-data');
  await chooseContext(page, 'CustomControls:CustomControls.OrderViewModel');
  await page.click('#tb-outline');
  await page.locator('#outline .outline-row[data-id="e1"]').click();
  await page.click('#tb-properties');
  await expect(page.locator('#prop-target')).toHaveText('box (TextBox)');

  // The marker opens Visual Studio's property menu (Phase 15b); the name cannot be bound: it is the header's Name box
  // (Phase 16n), which has no marker, not a row.
  await expect(page.locator('.prop-row[data-name="Name"]')).toHaveCount(0);
  await expect(page.locator('#prop-name')).toHaveValue('box');
  await expect(page.locator('#prop-header button.prop-source')).toHaveCount(0);

  await bindingFromMenu(page, 'Text');
  const dialog = page.locator('#binding-dialog');
  await expect(dialog).toBeVisible();
  await expect(page.locator('#binding-where')).toHaveText('OrderViewModel');
  await expect(page.locator('#binding-members .binding-member[data-path]')).toHaveCount(6);

  // Into Customer, pick FullName; options; the preview is what gets written.
  await page.locator('.binding-member[data-path="Customer"] .binding-into').click();
  await expect(page.locator('#binding-where')).toHaveText('OrderViewModel › Customer (Customer)');
  await page.locator('.binding-member[data-path="Customer.FullName"]').click();
  await page.selectOption('#binding-mode', 'TwoWay');
  await page.fill('#binding-fallback', 'n/a');
  await expect(page.locator('#binding-preview')).toHaveText('{Binding Customer.FullName, Mode=TwoWay, FallbackValue=n/a}');
  await page.click('#binding-ok');
  await expect(dialog).toHaveCount(0);
  await expect(page.locator('.prop-row[data-name="Text"]')).toHaveAttribute('data-bound', 'true');
  expect(await saved(page)).toContain('<TextBox x:Name="box" Canvas.Left="10" Canvas.Top="10" Width="120" Text="{Binding Customer.FullName, Mode=TwoWay, FallbackValue=n/a}"/>');

  // Reopened, the fields read the binding back; a read-only member of the element itself binds one way.
  await bindingFromMenu(page, 'Text');
  await expect(page.locator('#binding-path')).toHaveValue('Customer.FullName');
  await expect(page.locator('#binding-mode')).toHaveValue('TwoWay');
  await page.selectOption('#binding-source', 'self');
  await page.selectOption('#binding-mode', '');
  await page.fill('#binding-fallback', '');
  await expect(page.locator('.binding-member[data-path="ActualWidth"]')).toBeVisible();
  await page.locator('.binding-member[data-path="ActualWidth"]').click();
  await expect(page.locator('#binding-preview')).toHaveText('{Binding ActualWidth, RelativeSource={RelativeSource Self}, Mode=OneWay}');
  await page.click('#binding-ok');
  expect(await saved(page)).toContain('Text="{Binding ActualWidth, RelativeSource={RelativeSource Self}, Mode=OneWay}"');

  // Remove binding resets the property.
  await bindingFromMenu(page, 'Text');
  await page.click('#binding-remove');
  expect(await saved(page)).toContain('<TextBox x:Name="box" Canvas.Left="10" Canvas.Top="10" Width="120"/>');
});

test('the data panel works as a separate panel page', async ({ page }) => {
  const documentId = await page.locator('body').getAttribute('data-document-id');
  const url = new URL(server.url);
  url.searchParams.set('panel', 'data');
  url.searchParams.set('document', documentId!);
  const panel = await page.context().newPage();
  await panel.goto(url.toString());
  await expect(panel.locator('#status')).toHaveAttribute('data-state', 'initialized');
  await chooseContext(panel, 'CustomControls:CustomControls.Customer');
  await expect(panel.locator('#data-context')).toHaveText('Customer');

  // HTML drag and drop from the panel page (an IDE tool window) onto the designer.
  const id = await panel.locator('.data-row[data-path="Email"]').evaluate(row => {
    const data = new DataTransfer();
    row.dispatchEvent(new DragEvent('dragstart', { bubbles: true, dataTransfer: data }));
    return data.getData('application/x-wpfnt-toolbox-item');
  });
  expect(id).toBe('data:e0:Email');
  const box = (await page.locator('#overlay').boundingBox())!;
  await page.locator('#surface').evaluate((surface, at) => {
    const data = new DataTransfer();
    data.setData('application/x-wpfnt-toolbox-item', at.id);
    const over = new DragEvent('dragover', { bubbles: true, cancelable: true, clientX: at.x, clientY: at.y, dataTransfer: data });
    surface.dispatchEvent(over);
    surface.dispatchEvent(new DragEvent('drop', { bubbles: true, cancelable: true, clientX: at.x, clientY: at.y, dataTransfer: data }));
  }, { x: box.x + 300, y: box.y + 200, id: id });
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '3');
  expect(await saved(page)).toMatch(/<TextBox Text="\{Binding Email\}"[^>]*\/>/);
});

test('the data panel page shows no error for a pasted element that was deleted', async ({ page }) => {
  // P8: the panel read the members of the deleted element's context before the selection moved off it, and its
  // "e2 does not exist." stayed.
  const documentId = await page.locator('body').getAttribute('data-document-id');
  const url = new URL(server.url);
  url.searchParams.set('panel', 'data');
  url.searchParams.set('document', documentId!);
  const panel = await page.context().newPage();
  await panel.goto(url.toString());
  await expect(panel.locator('#status')).toHaveAttribute('data-state', 'initialized');

  const box = (await page.locator('#overlay').boundingBox())!;
  await page.mouse.click(box.x + 60, box.y + 20);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e1');
  await page.keyboard.press('Control+C');
  await page.keyboard.press('Control+V');
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '3');
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e2');
  await page.keyboard.press('Delete');
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '2');
  await page.keyboard.press('Control+Z');
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '3');
  await page.waitForTimeout(1000);
  await expect(panel.locator('#status')).toHaveAttribute('data-state', 'initialized');
  await expect(page.locator('#status')).not.toHaveAttribute('data-state', 'error');
});

test('the binding editor suggests the converters and resources in scope', async ({ page }) => {
  await server.stop();
  writeFileSync(file, `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:local="clr-namespace:CustomControls;assembly=CustomControls"
        Width="600" Height="400">
    <Canvas.Resources>
        <local:UpperCaseConverter x:Key="upper"/>
        <local:Customer x:Key="customer"/>
    </Canvas.Resources>
    <TextBox x:Name="box" Canvas.Left="10" Canvas.Top="10" Width="120"/>
</Canvas>
`);
  server = await startServer(['--project', project, '--file', file]);
  await page.goto(server.url);
  await page.click('#tb-outline');
  await page.locator('#outline .outline-row', { hasText: 'box' }).click();
  await page.click('#tb-properties');
  await expect(page.locator('#prop-target')).toHaveText('box (TextBox)');
  await bindingFromMenu(page, 'Text');
  await expect(page.locator('#binding-converter')).toHaveAttribute('data-suggestions', '1');
  await expect(page.locator('#binding-converters option')).toHaveAttribute('value', 'upper');
  // The document's two, then (Phase 16g) the application's: App.xaml's Accent brush, labelled with its file.
  await expect(page.locator('#binding-resources option')).toHaveCount(3);
  await expect(page.locator('#binding-resources option[value="Accent"]')).toHaveAttribute('label', 'SolidColorBrush (App.xaml)');

  // A resource as the source: its members are not browsed, the path is typed.
  await page.selectOption('#binding-source', 'resource');
  await page.fill('#binding-resource', 'customer');
  await page.fill('#binding-path', 'FullName');
  await page.fill('#binding-converter', 'upper');
  await expect(page.locator('#binding-preview')).toHaveText('{Binding FullName, Source={StaticResource customer}, Converter={StaticResource upper}}');
  await page.click('#binding-ok');
  expect(await saved(page)).toContain('Text="{Binding FullName, Source={StaticResource customer}, Converter={StaticResource upper}}"');
});

test('project controls show their own toolbox icons', async ({ page }) => {
  // Badge: [ToolboxBitmap(typeof(Badge), "Badge.png")]; Ribbon: the embedded Ribbon.Icon.png.
  for (const type of ['Badge', 'Ribbon']) {
    const icon = page.locator(`.toolbox-item[data-item="project:CustomControls:CustomControls.${type}"] img.icon-image`);
    await expect(icon).toHaveAttribute('src', /^data:image\/png;base64,/);
    expect(await icon.evaluate((img: HTMLImageElement) => img.complete && img.naturalWidth)).toBe(16);
  }

  // Built-in controls keep the drawn icons.
  await expect(page.locator('.toolbox-item[data-item="wpf:Button"] svg.icon')).toHaveCount(1);
});

/** Opens the binding editor from a property's marker menu (Create or Edit Data Binding…). */
async function bindingFromMenu(page: Page, property: string): Promise<void> {
  await page.locator(`.prop-row[data-name="${property}"] button.prop-source`).click();
  await page.locator('.context-menu-item[data-command="binding"]').click();
}