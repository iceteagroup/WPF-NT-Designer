// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { execFileSync } from 'node:child_process';
import { cpSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { PNG } from 'pngjs';
import { startServer, type RunningServer } from './server';

// Phase 9c: the property grid's toolbar (categorized or alphabetical) and its editors by value type, in the designer
// page and in a separate property page (IDE tool window). The saved source is the spec.
const VIEW = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="400" Height="300">
    <Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK"/>
</Canvas>
`;

let server: RunningServer;
let file: string;

/** The Phase 16d tests of the vendor sample (samples/CustomControls with its design assembly) start their own server. */
const VENDOR = 'the vendor sample (Phase 16d)';

test.beforeEach(async ({ page }) => {
  if (test.info().titlePath.includes(VENDOR)) return;
  file = join(mkdtempSync(join(tmpdir(), 'designer-editors-')), 'View.xaml');
  writeFileSync(file, VIEW);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1200, height: 800 });
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '2');
  await page.click('#tb-outline');
  await page.locator('#outline .outline-row[data-id="e1"]').click();
  await page.click('#tb-properties');
  await expect(page.locator('#prop-target')).toHaveText('ok (Button)');
});

test.afterEach(async () => {
  await server?.stop();
});

const row = (scope: Page, name: string) => scope.locator(`.prop-row[data-name="${name}"]`);

async function saved(page: Page): Promise<string> {
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  return readFileSync(file, 'utf8');
}

test('the toolbar shows the properties by category or alphabetically', async ({ page }) => {
  // Icon buttons, named for assistive technology and in the tooltip.
  for (const [id, label, key] of [['prop-order-category', 'Categorized', 'categorized'], ['prop-order-name', 'Alphabetical', 'alphabetical'],
    ['prop-tab-properties', 'Properties', 'properties'], ['prop-tab-events', 'Events', 'events']] as const) {
    const button = page.locator(`#${id}`);
    await expect(button).toHaveAttribute('aria-label', label);
    await expect(button).toHaveAttribute('title', label);
    await expect(button.locator(`svg.tool-icon[data-icon="${key}"]`)).toHaveCount(1);
    expect((await button.textContent())!.trim()).toBe('');
  }

  await expect(page.locator('#prop-order-category')).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('#prop-list h3').first()).toBeVisible();
  await page.click('#prop-order-name');
  await expect(page.locator('#prop-list')).toHaveAttribute('data-order', 'name');
  await expect(page.locator('#prop-list h3')).toHaveCount(0);
  const names = await page.locator('#prop-list .prop-row').evaluateAll(rows => rows.map(r => (r as HTMLElement).dataset.name!));
  expect(names).toEqual([...names].sort((a, b) => a.localeCompare(b)));
  await page.click('#prop-order-category');
  await expect(page.locator('#prop-list h3').first()).toBeVisible();

  // No code-behind: the events tab says why it is empty.
  await page.click('#prop-tab-events');
  await expect(page.locator('.prop-note')).toContainText('x:Class');
});

test('check boxes, numbers, four-side boxes, combo boxes and the colour picker write the source', async ({ page }) => {
  // The rows the Layout and Text blocks take over are listed with Show all properties on (Phase 16d).
  await page.click('#prop-show-all');
  // Boolean: a check box.
  await expect(row(page, 'IsEnabled')).toHaveAttribute('data-editor', 'boolean');
  await row(page, 'IsEnabled').locator('input[type="checkbox"]').uncheck();
  await expect(row(page, 'IsEnabled')).toHaveAttribute('data-source', 'local');

  // Number: the arrow keys step (Shift: by 10).
  const width = page.locator('#prop-Width');
  await width.focus();
  await width.press('ArrowUp');
  await width.press('Shift+ArrowUp');
  await expect(page.locator('#prop-Width')).toHaveValue('91');

  // Thickness: the drop-down's side boxes, written at once in the shortest form, as its link moves them: one side, a
  // pair, then all four from a value. Its link labels stay on one line each.
  await row(page, 'Margin').locator('.prop-drop').click();
  const margin = row(page, 'Margin').locator('.thickness-editor');
  for (const link of await margin.locator('.thickness-link').all()) expect((await link.boundingBox())!.height).toBeLessThan(30);
  await margin.locator('.thickness-link[data-link="each"]').click();
  await margin.locator('.thickness-side[data-side="Left"]').fill('10');
  await margin.locator('.thickness-side[data-side="Left"]').press('Enter');
  await expect(page.locator('#prop-Margin')).toHaveValue('10,0,0,0');
  await margin.locator('.thickness-link[data-link="pairs"]').click();
  await margin.locator('.thickness-side[data-side="Top"]').fill('4');
  await margin.locator('.thickness-side[data-side="Top"]').press('Enter');
  await expect(page.locator('#prop-Margin')).toHaveValue('10,4,0,4');
  await margin.locator('.thickness-preset', { hasText: /^8$/ }).click();
  await expect(page.locator('#prop-Margin')).toHaveValue('8');
  await margin.press('Escape');
  await expect(margin).toHaveCount(0);

  // FontFamily: a box offering the renderer's fonts and taking any name, and the font editor's "Aa".
  await expect(row(page, 'FontFamily')).toHaveAttribute('data-editor', 'font');
  await expect(row(page, 'FontFamily').locator('.prop-font-button')).toHaveText('Aa');
  expect(await row(page, 'FontFamily').locator('datalist option').count()).toBeGreaterThan(0);
  await page.locator('#prop-FontFamily').fill('Consolas');
  await page.locator('#prop-FontFamily').press('Enter');

  // Brush: the picker's web colours, searched; a pick is written at once and the picker stays open.
  await row(page, 'Background').locator('.prop-swatch').click();
  const background = row(page, 'Background').locator('.cp');
  await background.locator('.cp-tab[data-tab="web"]').click();
  await background.locator('.cp-search').fill('crim');
  await background.locator('.cp-row[data-text="Crimson"]').click();
  await expect(row(page, 'Background').locator('.prop-swatch')).toHaveAttribute('style', /220, 20, 60/);
  await expect(background.locator('.cp-status')).toHaveText('Crimson');
  await row(page, 'Background').locator('.prop-swatch').click();
  await expect(background).toHaveCount(0);

  // Brush: a custom colour with alpha, typed in the hex box.
  await row(page, 'Foreground').locator('.prop-swatch').click();
  await row(page, 'Foreground').locator('.cp-hex-input').fill('80FF0000');
  await row(page, 'Foreground').locator('.cp-hex-input').press('Enter');
  await row(page, 'Foreground').locator('.prop-swatch').click();

  const text = await saved(page);
  expect(text).toContain('IsEnabled="False"');
  expect(text).toContain('Width="91"');
  expect(text).toContain('Margin="8"');
  expect(text).toContain('FontFamily="Consolas"');
  expect(text).toContain('Background="Crimson"');
  expect(text).toContain('Foreground="#80FF0000"');
});

test('the font editor writes the family, size, weight, style and decorations in one step each', async ({ page }) => {
  // The Font row under the Text block shows the whole font and opens the editor.
  const fontRow = page.locator('.prop-category-editor[data-category="Text"] + .prop-font-row');
  await expect(fontRow.locator('.prop-font-text')).toContainText('12 px');
  await fontRow.locator('.prop-font-summary').click();
  const editor = page.locator('.font-editor');
  await expect(editor).toBeVisible();
  await expect(editor).toHaveAttribute('role', 'dialog');
  await expect(editor.locator('.font-preview')).toHaveValue('OK');
  // A text of several lines keeps them, in a higher box.
  await editor.locator('.font-preview').fill('Made to\nbe read');
  await expect(editor.locator('.font-preview')).toHaveValue('Made to\nbe read');
  await expect(editor.locator('.font-preview-box')).toHaveClass(/font-preview-lines/);
  await expect(editor.locator('.font-size-chip[aria-pressed="true"]')).toHaveText('12');
  // The weight list replaces Bold in WPF.
  await expect(editor.locator('.font-toggle-bold')).toHaveCount(0);
  await expect(editor.locator('select.font-weight option')).toHaveCount(9);

  // A family: search, then Enter takes the first match; Mono filters the monospaced ones.
  const families = await editor.locator('.font-family').evaluateAll(rows => rows.map(r => (r as HTMLElement).dataset.family!));
  expect(families.length).toBeGreaterThan(1);
  const family = families.find(f => f !== 'Segoe UI')!;
  await editor.locator('.font-search').fill(family);
  await editor.locator('.font-search').press('Enter');
  await expect(editor.locator(`.font-family[data-family="${family}"]`).first()).toHaveAttribute('aria-selected', 'true');
  await editor.locator('.font-search').fill('');

  await editor.locator('.font-size-chip', { hasText: /^16$/ }).click();
  await editor.locator('select.font-weight').selectOption('600');
  await editor.locator('.font-toggle-italic').click();
  await expect(editor.locator('.font-toggle-italic')).toHaveAttribute('aria-pressed', 'true');
  await expect(editor.locator('.font-summary')).toContainText(`${family} · 16 px · SemiBold · Italic`);
  await expect(editor.locator('.font-status')).toContainText('Applied');

  // Its button closes it; the grid then shows the new font.
  await fontRow.locator('.prop-font-summary').click();
  await expect(editor).toHaveCount(0);
  await expect(page.locator('.prop-font-row .prop-font-text')).toContainText('16 px · SemiBold · Italic');
  let text = await saved(page);
  expect(text).toContain(`FontFamily="${family}"`);
  expect(text).toContain('FontSize="16"');
  expect(text).toContain('FontWeight="SemiBold"');
  expect(text).toContain('FontStyle="Italic"');

  // Back to Normal and upright: the attributes go.
  await page.locator('.prop-font-row .prop-font-summary').click();
  await expect(page.locator('.font-editor .font-summary')).toContainText('16 px · SemiBold · Italic');
  await page.locator('.font-editor select.font-weight').selectOption('400');
  await page.locator('.font-editor .font-toggle-italic').click();
  await page.locator('.prop-font-row .prop-font-summary').click();
  await expect(page.locator('.font-editor')).toHaveCount(0);
  text = await saved(page);
  expect(text).not.toContain('FontWeight=');
  expect(text).not.toContain('FontStyle=');

  // Escape puts back the font it opened with: a property that was not set is not set again.
  await page.locator('.prop-font-row .prop-font-summary').click();
  await page.locator('.font-editor .font-size-chip', { hasText: /^24$/ }).click();
  await page.locator('.font-editor .font-toggle-italic').click();
  await expect(page.locator('.font-editor .font-summary')).toContainText('24 px · Italic');
  await page.keyboard.press('Escape');
  await expect(page.locator('.font-editor')).toHaveCount(0);
  await expect(page.locator('.prop-font-row .prop-font-text')).toContainText('16 px');
  text = await saved(page);
  expect(text).toContain('FontSize="16"');
  expect(text).not.toContain('FontStyle=');
});

test('the brush picker writes linear and radial gradients as property elements and edits them again', async ({ page }) => {
  const swatch = row(page, 'Background').locator('.prop-swatch');
  await swatch.click();
  const picker = row(page, 'Background').locator('.color-picker');
  // No brush, Solid, Linear, Radial, Tile brush (W6) and Brush Resources (Phase 16n).
  await expect(picker.locator('.brush-tab')).toHaveCount(6);
  await picker.locator('.brush-tab[data-kind="linear"]').click();
  await expect(picker).toHaveAttribute('data-kind', 'linear');
  await expect(picker.locator('.gradient-stop')).toHaveCount(2);

  // It starts from the current colour (the button's #FFDDDDDD). Angle 0 (left to right), a third stop, then apply.
  await picker.locator('.gradient-angle').fill('0');
  await picker.locator('.gradient-stop[data-index="1"] .stop-color').evaluate((input: HTMLInputElement) => {
    input.value = '#0000ff';
    input.dispatchEvent(new Event('input', { bubbles: true }));
  });
  await picker.locator('.gradient-add').click();
  await expect(picker.locator('.gradient-stop')).toHaveCount(3);
  await expect(picker.locator('.gradient-preview')).toHaveAttribute('style', /linear-gradient\(90deg/);
  await picker.locator('.gradient-apply').click();
  await expect(swatch).toHaveAttribute('data-gradient', 'linear');
  await expect(page.locator('#prop-Background')).toHaveAttribute('placeholder', 'Linear gradient');

  let text = await saved(page);
  expect(text).toMatch(/<Button x:Name="ok" Canvas\.Left="20" Canvas\.Top="20" Width="80" Height="24" Content="OK">\n        <Button\.Background>\n            <LinearGradientBrush StartPoint="0,0\.5" EndPoint="1,0\.5">\n                <GradientStop Color="#FFDDDDDD" Offset="0"\/>\n                <GradientStop Color="#FFDDDDDD" Offset="0\.5"\/>\n                <GradientStop Color="#0000FF" Offset="1"\/>\n            <\/LinearGradientBrush>\n        <\/Button\.Background>\n    <\/Button>/);

  // Reopened, the picker edits the gradient; Radial keeps the stops.
  await swatch.click();
  await expect(row(page, 'Background').locator('.color-picker')).toHaveAttribute('data-kind', 'linear');
  await expect(row(page, 'Background').locator('.gradient-angle')).toHaveValue('0');
  await row(page, 'Background').locator('.brush-tab[data-kind="radial"]').click();
  await row(page, 'Background').locator('.gradient-stop[data-index="1"] .stop-remove').click();
  await row(page, 'Background').locator('.gradient-apply').click();
  await expect(swatch).toHaveAttribute('data-gradient', 'radial');
  text = await saved(page);
  expect(text).toContain('<RadialGradientBrush>\n                <GradientStop Color="#FFDDDDDD" Offset="0"/>\n                <GradientStop Color="#0000FF" Offset="1"/>\n            </RadialGradientBrush>');

  // A named colour replaces the gradient.
  await swatch.click();
  await row(page, 'Background').locator('.brush-tab[data-kind="solid"]').click();
  await row(page, 'Background').locator('.cp-tab[data-tab="web"]').click();
  await row(page, 'Background').locator('.cp-row[data-text="Gold"]').click();
  text = await saved(page);
  expect(text).toContain('<Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK" Background="Gold"/>');
  expect(text).not.toContain('Button.Background');
});

test('the editors work the same in a separate property page', async ({ page }) => {
  const documentId = await page.locator('body').getAttribute('data-document-id');
  const url = new URL(server.url);
  url.searchParams.set('panel', 'properties');
  url.searchParams.set('document', documentId!);
  const properties = await page.context().newPage();
  await properties.setViewportSize({ width: 360, height: 800 });
  await properties.goto(url.toString());
  await expect(properties.locator('#prop-target')).toHaveText('ok (Button)');

  await row(properties, 'BorderBrush').locator('.prop-swatch').click();
  await properties.locator('.cp-tab[data-tab="web"]').click();
  await properties.locator('.cp-row[data-text="SteelBlue"]').click();
  await row(properties, 'BorderBrush').locator('.prop-swatch').click();
  await properties.locator('.prop-row[data-name="BorderThickness"] .prop-drop').click();
  await row(properties, 'BorderThickness').locator('.thickness-link[data-link="all"]').click();
  await row(properties, 'BorderThickness').locator('.thickness-side[data-side="Left"]').fill('2');
  await row(properties, 'BorderThickness').locator('.thickness-side[data-side="Left"]').press('Enter');
  await row(properties, 'BorderThickness').locator('.thickness-editor').press('Escape');
  // The edit reaches the document page through the server: saving before it arrives would save without it.
  await expect(row(page, 'BorderThickness')).toHaveAttribute('data-source', 'local');

  const text = await saved(page);
  expect(text).toContain('BorderBrush="SteelBlue"');
  expect(text).toContain('BorderThickness="2"');
});

// ---------------------------------------------------------------- Phase 16n

test('the brush editor: No brush writes {x:Null}, Brush Resources lists the system brushes, the eyedropper follows the browser', async ({ page }) => {
  const swatch = row(page, 'Background').locator('.prop-swatch');
  await swatch.click();
  const picker = row(page, 'Background').locator('.color-picker');
  await expect(picker.locator('.brush-tab')).toHaveText(['No brush', 'Solid', 'Linear', 'Radial', 'Tile brush', 'Brush Resources']);
  // The eyedropper is offered exactly where the browser has the EyeDropper API.
  const hasApi = await page.evaluate(() => 'EyeDropper' in window);
  await expect(picker.locator('.cp-eyedropper')).toHaveCount(hasApi ? 1 : 0);

  await picker.locator('.brush-tab[data-kind="none"]').click();
  await expect(row(page, 'Background').locator('.color-picker')).toHaveCount(0);
  await expect(page.locator('#prop-Background')).toHaveValue('{x:Null}');
  // {x:Null} is a local value.
  await expect(row(page, 'Background')).toHaveAttribute('data-source', 'local');
  expect(await saved(page)).toContain('Content="OK" Background="{x:Null}"/>');

  // Reopened on No brush; Brush Resources lists the system brushes (the document has no keyed ones).
  await swatch.click();
  await expect(row(page, 'Background').locator('.color-picker')).toHaveAttribute('data-kind', 'none');
  await row(page, 'Background').locator('.brush-tab[data-kind="resources"]').click();
  const resources = row(page, 'Background').locator('.brush-resources');
  await expect(resources.locator('.brush-resource-none')).toHaveText('No brushes in scope.');
  await resources.locator('.brush-resource[data-key="SystemColors.HighlightBrushKey"]').click();
  await expect(page.locator('#prop-Background')).toHaveValue('{DynamicResource {x:Static SystemColors.HighlightBrushKey}}');
  expect(await saved(page)).toContain('Background="{DynamicResource {x:Static SystemColors.HighlightBrushKey}}"/>');

  // Reopened on a system brush, Solid's System tab is shown with the brush chosen.
  await swatch.click();
  await expect(row(page, 'Background').locator('.color-picker')).toHaveAttribute('data-kind', 'solid');
  await expect(row(page, 'Background').locator('.cp')).toHaveAttribute('data-tab', 'system');
  await expect(row(page, 'Background').locator('.cp-row[aria-selected="true"]')).toHaveAttribute('data-text', '{DynamicResource {x:Static SystemColors.HighlightBrushKey}}');
});

test('the Transform editor writes Visual Studio\'s TransformGroup, the centre point and flips', async ({ page }) => {
  await expect(row(page, 'RenderTransform')).toHaveAttribute('data-editor', 'transform');
  await expect(row(page, 'LayoutTransform')).toHaveAttribute('data-editor', 'transform');
  await row(page, 'RenderTransform').locator('.prop-transform-edit').click();
  const editor = row(page, 'RenderTransform').locator('.transform-editor');
  await expect(editor.locator('.transform-tab')).toHaveText(['Translate', 'Rotate', 'Scale', 'Skew', 'Center point', 'Flip']);
  await editor.locator('.transform-tab[data-tab="rotate"]').click();
  await editor.locator('input[data-name="RotateTransform.Angle"]').fill('45');
  await editor.locator('input[data-name="RotateTransform.Angle"]').press('Enter');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await editor.locator('.transform-tab[data-tab="translate"]').click();
  await editor.locator('input[data-name="TranslateTransform.X"]').fill('10');
  await editor.locator('input[data-name="TranslateTransform.X"]').press('Enter');
  await editor.locator('.transform-tab[data-tab="flip"]').click();
  await editor.locator('.transform-flip[data-axis="x"]').click();
  await editor.locator('.transform-tab[data-tab="center"]').click();
  await editor.locator('input[data-name="RenderTransformOrigin.X"]').fill('0.5');
  await editor.locator('input[data-name="RenderTransformOrigin.X"]').press('Enter');
  await editor.locator('input[data-name="RenderTransformOrigin.Y"]').fill('0.5');
  await editor.locator('input[data-name="RenderTransformOrigin.Y"]').press('Enter');
  await editor.locator('.transform-close').click();
  await expect(row(page, 'RenderTransform').locator('#prop-RenderTransform')).toHaveAttribute('placeholder', 'TransformGroup');
  // The point editor's X and Y (W9).
  await expect(row(page, 'RenderTransformOrigin').locator('input').nth(0)).toHaveValue('0.5');
  await expect(row(page, 'RenderTransformOrigin').locator('input').nth(1)).toHaveValue('0.5');
  const text = await saved(page);
  expect(text).toContain(`<Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK" RenderTransformOrigin="0.5,0.5">
        <Button.RenderTransform>
            <TransformGroup>
                <ScaleTransform ScaleX="-1"/>
                <SkewTransform/>
                <RotateTransform Angle="45"/>
                <TranslateTransform X="10"/>
            </TransformGroup>
        </Button.RenderTransform>
    </Button>`);

  // A LayoutTransform has no centre point.
  await row(page, 'LayoutTransform').locator('.prop-transform-edit').click();
  await expect(row(page, 'LayoutTransform').locator('.transform-tab')).toHaveText(['Translate', 'Rotate', 'Scale', 'Skew', 'Flip']);
});

test('Effect offers DropShadowEffect and BlurEffect through "New", with their properties as sub-rows', async ({ page }) => {
  await expect(row(page, 'Effect')).toHaveAttribute('data-editor', 'object');
  await row(page, 'Effect').locator('.prop-new').click();
  const types = page.locator('.new-picker .new-type');
  await expect(types.filter({ hasText: 'BlurEffect' })).toHaveCount(1);
  await page.locator('.new-picker .new-filter').fill('shadow');
  await page.locator('.new-picker .new-type[data-type="DropShadowEffect"]').click();
  await expect(row(page, 'Effect').locator('.prop-object')).toHaveText('DropShadowEffect');
  const sub = page.locator('.prop-subrows[data-owner="Effect"]');
  await expect(sub.locator('.prop-row[data-name="ShadowDepth"] input')).toHaveValue('5');
  await sub.locator('.prop-row[data-name="ShadowDepth"] input').fill('8');
  await sub.locator('.prop-row[data-name="ShadowDepth"] input').press('Enter');
  await expect(page.locator('.prop-subrows[data-owner="Effect"] .prop-row[data-name="ShadowDepth"]')).toHaveAttribute('data-source', 'local');
  expect(await saved(page)).toContain('<Button.Effect>\n            <DropShadowEffect ShadowDepth="8"/>\n        </Button.Effect>');

  // New again replaces it with a blur.
  await row(page, 'Effect').locator('.prop-new').click();
  await page.locator('.new-picker .new-type[data-type="BlurEffect"]').click();
  await expect(row(page, 'Effect').locator('.prop-object')).toHaveText('BlurEffect');
  await expect(page.locator('.prop-subrows[data-owner="Effect"] .prop-row[data-name="Radius"]')).toBeVisible();
  const text = await saved(page);
  expect(text).toContain('<Button.Effect>\n            <BlurEffect/>\n        </Button.Effect>');
  expect(text).not.toContain('DropShadowEffect');

  // Reset removes the effect.
  await row(page, 'Effect').locator('.prop-reset').click();
  await expect(row(page, 'Effect')).toHaveAttribute('data-source', 'default');
  expect(await saved(page)).toContain('<Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK"/>');
});

// ---------------------------------------------------------------- Phase 16d

// The built-in Text category editor (WpfNT.Designer.Design.TextCategoryEditor): family box 8,8 180x24, size box
// 196,8 64x24, Bold 8,40 32x24, Italic 48,40 32x24; the block is 268x72.
async function textBlock(scope: Page) {
  const block = scope.locator('.prop-category-editor[data-category="Text"]');
  await expect(block).toBeVisible();
  const frame = block.locator('canvas.prop-surface-frame');
  await expect(frame).toHaveAttribute('data-frames', /^[1-9]/);
  await frame.scrollIntoViewIfNeeded();
  // Drawn at 268x72; a column narrower than that shows it scaled down, its aspect ratio kept (X3). s maps the block's
  // own units to the page.
  await expect.poll(async () => {
    const b = (await frame.boundingBox())!;
    return Math.round((b.height * 268) / b.width);
  }).toBe(72);
  const shown = (await frame.boundingBox())!;
  const s = shown.width / 268;
  expect(s).toBeLessThanOrEqual(1);
  const box = { ...shown, s };
  return { block, frame, box };
}

test('the Text category block edits FontSize and FontWeight', async ({ page }) => {
  // Above the Text category's properties, in category order, for one element; the Layout block too.
  await expect(page.locator('#prop-list h3[data-category="Text"] + .prop-category-editor[data-category="Text"]')).toHaveCount(1);
  await expect(page.locator('.prop-category-editor[data-category="Layout"]')).toBeVisible();
  await textBlock(page);

  // Show all is off by default: the rows the blocks take over are not listed (unless searched for); on, they are, and
  // the choice is remembered for the next Properties panel.
  await expect(page.locator('#prop-show-all')).toHaveAttribute('aria-pressed', 'false');
  for (const name of ['FontFamily', 'FontSize', 'FontWeight', 'FontStyle', 'Margin', 'Width']) await expect(row(page, name)).toHaveCount(0);
  await page.click('#prop-show-all');
  await expect(page.locator('#prop-show-all')).toHaveAttribute('aria-pressed', 'true');
  await expect(row(page, 'FontSize')).toBeVisible();
  // Remembered for every Properties panel of the user: a separate property page (an IDE tool window) starts with it on.
  const url = new URL(server.url);
  url.searchParams.set('panel', 'properties');
  url.searchParams.set('document', (await page.locator('body').getAttribute('data-document-id'))!);
  const other = await page.context().newPage();
  await other.goto(url.toString());
  await expect(other.locator('#prop-target')).toHaveText('ok (Button)');
  await expect(other.locator('#prop-show-all')).toHaveAttribute('aria-pressed', 'true');
  await expect(row(other, 'FontSize')).toBeVisible();
  await other.close();
  await page.click('#prop-show-all');
  await expect(page.locator('#prop-show-all')).toHaveAttribute('aria-pressed', 'false');
  for (const name of ['FontFamily', 'FontSize', 'FontWeight', 'FontStyle', 'Margin', 'Width']) await expect(row(page, name)).toHaveCount(0);
  await expect(row(page, 'FontStretch')).toBeVisible();
  await page.fill('#prop-filter', 'fontsize');
  await expect(row(page, 'FontSize')).toBeVisible();
  await page.fill('#prop-filter', '');
  await expect(row(page, 'FontSize')).toHaveCount(0);

  // FontSize: click the size box, replace its text, Enter.
  const { box } = await textBlock(page);
  await page.mouse.click(box.x + 228 * box.s, box.y + 20 * box.s);
  await page.keyboard.press('End');
  for (let i = 0; i < 6; i++) await page.keyboard.press('Backspace');
  await page.keyboard.type('20');
  await page.keyboard.press('Enter');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  // The block survives the grid's redraw (the same surface) and its editor was rebuilt: Bold writes FontWeight.
  await page.mouse.click(box.x + 24 * box.s, box.y + 52 * box.s);
  await page.click('#prop-show-all');
  await expect(row(page, 'FontWeight').locator('input, select').first()).toHaveValue('Bold');
  await expect(row(page, 'FontSize').locator('input').first()).toHaveValue('20');
  await page.click('#prop-target');
  const text = await saved(page);
  expect(text).toContain('<Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK" FontSize="20" FontWeight="Bold"/>');

  // Category editors show in category order only, and for one element.
  await page.click('#prop-order-name');
  await expect(page.locator('.prop-category-editor')).toHaveCount(0);
  await page.click('#prop-order-category');
  await expect(page.locator('.prop-category-editor[data-category="Text"]')).toBeVisible();
});

test('the Text category block works in a separate property page', async ({ page }) => {
  const documentId = await page.locator('body').getAttribute('data-document-id');
  const url = new URL(server.url);
  url.searchParams.set('panel', 'properties');
  url.searchParams.set('document', documentId!);
  const properties = await page.context().newPage();
  await properties.setViewportSize({ width: 360, height: 800 });
  await properties.goto(url.toString());
  await expect(properties.locator('#prop-target')).toHaveText('ok (Button)');
  const { box } = await textBlock(properties);
  await properties.mouse.click(box.x + 64 * box.s, box.y + 52 * box.s);
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  expect(await saved(page)).toContain('Content="OK" FontStyle="Italic"/>');
});

// The blocks follow the designer's theme (seen in VS Code's dark theme: white boxes with black text in the dark
// Properties panel). Text block: family box 8,8 180x24 (its text near the left), empty space right of Italic (80..188, 40..64).
async function pixel(scope: Page, x: number, y: number): Promise<number[]> {
  const data = PNG.sync.read(await scope.screenshot({ clip: { x, y, width: 1, height: 1 } })).data;
  return [data[0]!, data[1]!, data[2]!];
}

const luminance = ([r, g, b]: number[]): number => 0.2126 * r! + 0.7152 * g! + 0.0722 * b!;

async function brightest(scope: Page, x: number, y: number, width: number, height: number): Promise<number> {
  const png = PNG.sync.read(await scope.screenshot({ clip: { x, y, width, height } }));
  let max = 0;
  for (let i = 0; i < png.data.length; i += 4) max = Math.max(max, luminance([png.data[i]!, png.data[i + 1]!, png.data[i + 2]!]));
  return max;
}

test('the Text category block follows the dark theme, and the theme changing', async ({ page }) => {
  const { frame } = await textBlock(page);
  await page.emulateMedia({ colorScheme: 'dark' });
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  await expect(frame).toHaveAttribute('data-theme', 'dark');
  let { box } = await textBlock(page);
  // The block's background is the dark panel's, its boxes dark with light text.
  const panel = await page.locator('#properties').evaluate(e => getComputedStyle(e).backgroundColor);
  expect(panel).toBe('rgb(43, 43, 43)');
  await expect.poll(async () => pixel(page, box.x + 150 * box.s, box.y + 52 * box.s)).toEqual([43, 43, 43]);
  expect(luminance(await pixel(page, box.x + 180 * box.s, box.y + 20 * box.s))).toBeLessThan(80);
  expect(await brightest(page, box.x + 10 * box.s, box.y + 10 * box.s, 80 * box.s, 20 * box.s)).toBeGreaterThan(180);

  // The IDE turning light redraws the open block in light colours.
  await page.emulateMedia({ colorScheme: 'light' });
  await expect(frame).toHaveAttribute('data-theme', 'light');
  ({ box } = await textBlock(page));
  await expect.poll(async () => luminance(await pixel(page, box.x + 150 * box.s, box.y + 52 * box.s))).toBeGreaterThan(230);
  expect(luminance(await pixel(page, box.x + 180 * box.s, box.y + 20 * box.s))).toBeGreaterThan(230);
});

test('the Text category block opens dark in a dark separate property page', async ({ page }) => {
  const url = new URL(server.url);
  url.searchParams.set('panel', 'properties');
  url.searchParams.set('document', (await page.locator('body').getAttribute('data-document-id'))!);
  const properties = await page.context().newPage();
  await properties.emulateMedia({ colorScheme: 'dark' });
  await properties.setViewportSize({ width: 459, height: 800 });
  await properties.goto(url.toString());
  await expect(properties.locator('#prop-target')).toHaveText('ok (Button)');
  const { frame, box } = await textBlock(properties);
  await expect(frame).toHaveAttribute('data-theme', 'dark');
  const background = await properties.locator('body').evaluate(() => {
    const probe = document.createElement('span');
    probe.style.color = 'var(--chrome-background)';
    document.body.append(probe);
    const color = getComputedStyle(probe).color;
    probe.remove();
    return color.match(/\d+/g)!.map(Number);
  });
  expect(luminance(background)).toBeLessThan(60);
  expect(await pixel(properties, box.x + 150 * box.s, box.y + 52 * box.s)).toEqual(background);
  expect(luminance(await pixel(properties, box.x + 180 * box.s, box.y + 20 * box.s))).toBeLessThan(80);
  expect(await brightest(properties, box.x + 10 * box.s, box.y + 10 * box.s, 80 * box.s, 20 * box.s)).toBeGreaterThan(180);
});

test('a theme change while the Text block is opening reaches it', async ({ page }) => {
  // The property page's request to open the block is held until the theme has changed (light to dark): the editor
  // opens in the colours sent with it, and the block then catches up with the theme.
  let release: () => void = () => {};
  const held = new Promise<void>(resolve => (release = resolve));
  let seen: () => void = () => {};
  const opening = new Promise<void>(resolve => (seen = resolve));
  const properties = await page.context().newPage();
  await properties.routeWebSocket(/\/ws/, ws => {
    const server = ws.connectToServer();
    ws.onMessage(message => {
      if (typeof message === 'string' && message.includes('"property/openCategoryEditor"') && message.includes('"kind":"light"')) {
        seen();
        void held.then(() => server.send(message));
      } else {
        server.send(message);
      }
    });
    server.onMessage(message => ws.send(message));
  });
  await properties.emulateMedia({ colorScheme: 'light' });
  const url = new URL(server.url);
  url.searchParams.set('panel', 'properties');
  url.searchParams.set('document', (await page.locator('body').getAttribute('data-document-id'))!);
  await properties.goto(url.toString());
  await opening;
  await properties.emulateMedia({ colorScheme: 'dark' });
  await expect(properties.locator('html')).toHaveAttribute('data-theme', 'dark');
  release();
  const { frame } = await textBlock(properties);
  await expect(frame).toHaveAttribute('data-theme', 'dark');
  const { box } = await textBlock(properties);
  await expect.poll(async () => luminance(await pixel(properties, box.x + 150 * box.s, box.y + 52 * box.s))).toBeLessThan(60);
});

test.describe(VENDOR, () => {
  const repo = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
  const projectDir = join(repo, 'artifacts', 'test-projects', `e2e-editors-${process.pid}`);
  const project = join(projectDir, 'CustomControls.csproj');
  const BADGES = `<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
            xmlns:local="clr-namespace:CustomControls;assembly=CustomControls"
            Width="300" Height="200" Background="White">
    <local:Badge x:Name="badge" Level="2"/>
</StackPanel>
`;

  test.beforeAll(() => {
    // The build blocks: it gets more than the default 60 s.
    test.setTimeout(300_000);
    // A copy of samples/CustomControls with its design assembly (Design/), inside the repository, built once.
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
    file = join(projectDir, 'Badges.xaml');
    writeFileSync(file, BADGES);
    server = await startServer(['--project', project, '--file', file]);
    await page.setViewportSize({ width: 1200, height: 800 });
    await page.goto(server.url);
    await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '2');
    await page.click('#tb-outline');
    await page.locator('#outline .outline-row[data-id="e1"]').click();
    await page.click('#tb-properties');
    await expect(page.locator('#prop-target')).toHaveText('badge (local:Badge)');
  });

  test('the extended editor of the sample opens from "…" and writes the source', async ({ page }) => {
    // Shape is in Miscellaneous: searching opens the drawer.
    await page.fill('#prop-filter', 'shape');
    const shape = row(page, 'Shape');
    const more = shape.locator('.prop-editor.prop-extended');
    await expect(more).toHaveText('…');
    await expect(more).toHaveAttribute('aria-expanded', 'false');
    await expect(shape.locator('.prop-editor')).toHaveCount(1);
    await more.click();
    await expect(row(page, 'Shape').locator('.prop-editor')).toHaveAttribute('aria-expanded', 'true');

    // Inline, below the row: a button per shape at 8,8, 80,8 and 152,8 (64x56); the block is 224x72.
    const dropDown = page.locator('.prop-row[data-name="Shape"] + .prop-extended-editor[data-name="Shape"]');
    await expect(dropDown).toBeVisible();
    const frame = dropDown.locator('canvas.prop-surface-frame');
    await expect(frame).toHaveAttribute('data-frames', /^[1-9]/);
    await frame.scrollIntoViewIfNeeded();
    const box = (await frame.boundingBox())!;
    expect([Math.round(box.width), Math.round(box.height)]).toEqual([224, 72]);
    await page.mouse.click(box.x + 112, box.y + 36);
    await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
    await expect(row(page, 'Shape').locator('input, select').first()).toHaveValue('Square');
    // The drop-down stays open across the grid's redraw.
    await expect(dropDown).toBeVisible();
    await page.click('#prop-target');
    expect(await saved(page)).toContain('<local:Badge x:Name="badge" Level="2" Shape="Square"/>');

    // Pinned, it stays open for the next element that has the property; unpinned it closes.
    await dropDown.locator('.prop-extended-pin').click();
    await expect(dropDown.locator('.prop-extended-pin')).toHaveAttribute('aria-pressed', 'true');
    await page.locator('#outline .outline-row[data-id="e0"]').click();
    await expect(page.locator('.prop-extended-editor')).toHaveCount(0);
    await page.locator('#outline .outline-row[data-id="e1"]').click();
    await expect(page.locator('.prop-extended-editor[data-name="Shape"]')).toBeVisible();
    await page.locator('.prop-extended-editor .prop-extended-pin').click();
    await page.locator('#outline .outline-row[data-id="e0"]').click();
    await page.locator('#outline .outline-row[data-id="e1"]').click();
    await expect(page.locator('#prop-target')).toHaveText('badge (local:Badge)');
    await expect(page.locator('.prop-extended-editor')).toHaveCount(0);

    // Expand pops it out into the editor dialog, which writes the source too.
    await row(page, 'Shape').locator('.prop-editor').click();
    await page.locator('.prop-extended-editor .prop-extended-expand').click();
    await expect(page.locator('.prop-extended-editor')).toHaveCount(0);
    const dialogFrame = page.locator('#editor-dialog #editor-frame');
    await expect(dialogFrame).toHaveAttribute('data-frames', /^[1-9]/);
    const dialogBox = (await dialogFrame.boundingBox())!;
    await page.mouse.click(dialogBox.x + 184, dialogBox.y + 36);
    await expect(row(page, 'Shape').locator('input, select').first()).toHaveValue('Pill');
    await page.click('#editor-close');
    expect(await saved(page)).toContain('<local:Badge x:Name="badge" Level="2" Shape="Pill"/>');

    // The same in a separate property page (an IDE's Properties tool window).
    const url = new URL(server.url);
    url.searchParams.set('panel', 'properties');
    url.searchParams.set('document', (await page.locator('body').getAttribute('data-document-id'))!);
    const properties = await page.context().newPage();
    await properties.setViewportSize({ width: 360, height: 800 });
    await properties.goto(url.toString());
    await expect(properties.locator('#prop-target')).toHaveText('badge (local:Badge)');
    await properties.fill('#prop-filter', 'shape');
    await row(properties, 'Shape').locator('.prop-editor.prop-extended').click();
    const panelFrame = properties.locator('.prop-extended-editor[data-name="Shape"] canvas.prop-surface-frame');
    await expect(panelFrame).toHaveAttribute('data-frames', /^[1-9]/);
    await panelFrame.scrollIntoViewIfNeeded();
    const panelBox = (await panelFrame.boundingBox())!;
    await properties.mouse.click(panelBox.x + 40, panelBox.y + 36);
    await expect(row(properties, 'Shape').locator('input, select').first()).toHaveValue('Rounded');
    expect(await saved(page)).toContain('<local:Badge x:Name="badge" Level="2" Shape="Rounded"/>');
  });
});

test('the color picker: swatches, the System tab, Custom, recent colours, and Escape puts back the colour it opened with', async ({ page }) => {
  const swatch = row(page, 'Background').locator('.prop-swatch');
  await swatch.click();
  const picker = row(page, 'Background').locator('.cp');
  await expect(picker.locator('.cp-tab')).toHaveText(['Swatches', 'Web', 'System', 'Custom']);
  await expect(picker.locator('.cp-palette .cp-chip')).toHaveCount(60);

  // A swatch is written as #RRGGBB and shown as the new colour; the old one stays beside it.
  const chip = picker.locator('.cp-palette .cp-chip').nth(14);
  const hex = (await chip.getAttribute('data-color'))!;
  await chip.click();
  await expect(page.locator('#prop-Background')).toHaveValue(hex);
  await expect(picker.locator('.cp-hex-input')).toHaveValue(hex.slice(1));
  await expect(picker.locator('.cp-recent .cp-chip').first()).toHaveAttribute('data-color', `#FF${hex.slice(1)}`);

  // System: SystemColors' brush keys, written as a DynamicResource.
  await picker.locator('.cp-tab[data-tab="system"]').click();
  await picker.locator('.cp-row[data-text="{DynamicResource {x:Static SystemColors.HighlightBrushKey}}"]').click();
  await expect(page.locator('#prop-Background')).toHaveValue('{DynamicResource {x:Static SystemColors.HighlightBrushKey}}');

  // Custom: the opacity slider, written once when let go.
  await picker.locator('.cp-tab[data-tab="custom"]').click();
  await picker.locator('.cp-channel input[aria-label="Red"]').fill('18');
  await picker.locator('.cp-channel input[aria-label="Red"]').press('Tab');
  await expect(page.locator('#prop-Background')).toHaveValue('#1278D7');
  await picker.locator('.cp-alpha').evaluate((input: HTMLInputElement) => {
    input.value = '128';
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
  });
  await expect(page.locator('#prop-Background')).toHaveValue('#801278D7');

  // Closed by its swatch, the picker keeps what was written.
  await swatch.click();
  await expect(picker).toHaveCount(0);
  expect(await saved(page)).toContain('Background="#801278D7"');

  // Reopened on a system colour: the System tab, with it selected; Escape after a pick puts it back.
  await swatch.click();
  await picker.locator('.cp-tab[data-tab="system"]').click();
  await picker.locator('.cp-row[data-text="{DynamicResource {x:Static SystemColors.ControlBrushKey}}"]').click();
  await swatch.click();
  await swatch.click();
  await expect(picker).toHaveAttribute('data-tab', 'system');
  await expect(picker.locator('.cp-row[aria-selected="true"]')).toHaveAttribute('data-text', '{DynamicResource {x:Static SystemColors.ControlBrushKey}}');
  await picker.locator('.cp-tab[data-tab="web"]').click();
  await picker.locator('.cp-row[data-text="Gold"]').click();
  await expect(page.locator('#prop-Background')).toHaveValue('Gold');
  await picker.locator('.cp-search').press('Escape');
  await expect(page.locator('#prop-Background')).toHaveValue('{DynamicResource {x:Static SystemColors.ControlBrushKey}}');

  // A property with no value of its own is reset by Escape, not given the value it showed.
  await row(page, 'BorderBrush').locator('.prop-swatch').click();
  const border = row(page, 'BorderBrush').locator('.cp');
  await border.locator('.cp-tab[data-tab="web"]').click();
  await border.locator('.cp-row[data-text="Gold"]').click();
  await expect(page.locator('#prop-BorderBrush')).toHaveValue('Gold');
  await border.locator('.cp-search').press('Escape');
  await expect(border).toHaveCount(0);
  await expect(row(page, 'BorderBrush')).toHaveAttribute('data-source', 'style');
  expect(await saved(page)).not.toContain('BorderBrush=');
});

test('the brush editor: Tile brush writes an ImageBrush, Reverse turns the gradient around (W6), and the point editor writes X,Y (W9)', async ({ page }) => {
  const swatch = row(page, 'Background').locator('.prop-swatch');
  await swatch.click();
  const picker = row(page, 'Background').locator('.color-picker');
  await picker.locator('.brush-tab[data-kind="linear"]').click();
  const preview = picker.locator('.gradient-preview');
  const before = (await preview.getAttribute('data-markup'))!;
  const offsets = (markup: string) => [...markup.matchAll(/<GradientStop Color="([^"]+)" Offset="([^"]+)"/g)].map(m => `${m[1]}@${m[2]}`);
  await picker.locator('.gradient-reverse').click();
  const [first, last] = offsets(before);
  const colour = (stop: string) => stop.split('@')[0];
  await expect.poll(async () => offsets((await preview.getAttribute('data-markup'))!)).toEqual([`${colour(last!)}@0`, `${colour(first!)}@1`]);

  await picker.locator('.brush-tab[data-kind="tile"]').click();
  await picker.locator('.brush-tile-image').fill('pattern.png');
  await picker.locator('.brush-tile-apply').click();
  await expect(picker).toHaveCount(0);
  const origin = row(page, 'RenderTransformOrigin').locator('input');
  await origin.nth(0).fill('0.5');
  await origin.nth(1).fill('1');
  await origin.nth(1).press('Enter');
  await expect(origin.nth(1)).toHaveValue('1');
  const text = await saved(page);
  expect(text).toContain('<ImageBrush ImageSource="pattern.png" Stretch="Uniform" TileMode="Tile" Viewport="0,0,0.25,0.25"/>');
  expect(text).toContain('RenderTransformOrigin="0.5,1"');
});

test('in a narrow property page the Layout block fits the column, scaled down, and its clicks still land (X3)', async ({ page }) => {
  const documentId = await page.locator('body').getAttribute('data-document-id');
  const url = new URL(server.url);
  url.searchParams.set('panel', 'properties');
  url.searchParams.set('document', documentId!);
  const properties = await page.context().newPage();
  await properties.setViewportSize({ width: 240, height: 900 });
  await properties.goto(url.toString());
  await expect(properties.locator('#prop-target')).toHaveText('ok (Button)');
  const block = properties.locator('.prop-category-editor canvas').first();
  await expect(block).toHaveAttribute('data-frames', /[1-9]/);
  const box = (await block.boundingBox())!;
  expect(box.x + box.width).toBeLessThanOrEqual(240);
  expect(box.width).toBeLessThan(256);
  await properties.close();
});
