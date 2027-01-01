// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type Locator, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 9c: the document outline has icons, folds, and moves elements with its toolbar (move up and down, promote,
// demote) and with drag and drop of rows, in the designer page and in a separate outline page (IDE tool window).
const VIEW = `<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
            Width="400" Height="300" Background="White">
    <Button x:Name="a" Content="A"/>
    <Button x:Name="b" Content="B"/>
    <Border x:Name="box" Height="40" BorderBrush="Black" BorderThickness="1"/>
    <Canvas x:Name="canvas" Height="80">
        <Button x:Name="d" Canvas.Left="10" Canvas.Top="20" Content="D"/>
    </Canvas>
</StackPanel>
`;

let server: RunningServer;
let file: string;

test.beforeEach(async ({ page }) => {
  file = join(mkdtempSync(join(tmpdir(), 'designer-outline-')), 'View.xaml');
  writeFileSync(file, VIEW);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1100, height: 700 });
  await page.goto(server.url);
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '6');
  await page.click('#tb-outline');
});

test.afterEach(async () => {
  await server?.stop();
});

function row(scope: Page, name: string): Locator {
  return scope.locator(`#outline .outline-row:has(.outline-name:text-is("${name}"))`);
}

async function names(scope: Page): Promise<string[]> {
  return scope.locator('#outline .outline-row .outline-name').allTextContents();
}

async function saved(page: Page): Promise<string> {
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  return readFileSync(file, 'utf8');
}

test('rows have icons and fold', async ({ page }) => {
  await expect(page.locator('#outline .outline-row svg.icon')).toHaveCount(6);
  await expect(row(page, 'canvas').locator('svg')).toHaveAttribute('data-icon', 'canvas');
  await row(page, 'canvas').locator('.outline-twisty').click();
  await expect(row(page, 'canvas')).toHaveAttribute('aria-expanded', 'false');
  await expect(row(page, 'd')).toHaveCount(0);
  await expect(page.locator('.outline-toolbar .outline-tool svg.tool-icon')).toHaveCount(6);
  await page.click('#outline-expand');
  await expect(row(page, 'd')).toHaveCount(1);
  await page.click('#outline-collapse');
  await expect(row(page, 'd')).toHaveCount(0);
});

test('the toolbar moves down, promotes and demotes', async ({ page }) => {
  await row(page, 'a').click();
  await expect(page.locator('#outline-up')).toBeDisabled();
  await page.click('#outline-down');
  await expect.poll(() => names(page)).toEqual(['b', 'a', 'box', 'canvas', 'd']);

  // Promote d out of the canvas (its Canvas.Left/Top go), then demote it into the canvas again.
  await row(page, 'd').click();
  await page.click('#outline-promote');
  await expect.poll(() => names(page)).toEqual(['b', 'a', 'box', 'canvas', 'd']);
  await expect(row(page, 'd')).toHaveAttribute('aria-level', '2');
  await expect(page.locator('#outline-demote')).toBeEnabled();
  await page.click('#outline-demote');
  await expect(row(page, 'd')).toHaveAttribute('aria-level', '3');

  const text = await saved(page);
  expect(text).toBe(VIEW
    .replace('    <Button x:Name="a" Content="A"/>\n    <Button x:Name="b" Content="B"/>\n', '    <Button x:Name="b" Content="B"/>\n    <Button x:Name="a" Content="A"/>\n')
    .replace(' Canvas.Left="10" Canvas.Top="20"', ''));
});

test('rows dragged in a separate outline page move the elements', async ({ page }) => {
  const documentId = await page.locator('body').getAttribute('data-document-id');
  const url = new URL(server.url);
  url.searchParams.set('panel', 'outline');
  url.searchParams.set('document', documentId!);
  const outline = await page.context().newPage();
  await outline.goto(url.toString());
  await expect(outline.locator('#outline-tree')).toHaveAttribute('data-nodes', '6');

  // b into the Border (the middle of its row), then a below the canvas (the bottom of its row).
  const box = (await row(outline, 'box').boundingBox())!;
  await row(outline, 'b').dragTo(row(outline, 'box'), { targetPosition: { x: 40, y: box.height / 2 } });
  await expect(row(outline, 'b')).toHaveAttribute('aria-level', '3');
  const canvas = (await row(outline, 'd').boundingBox())!;
  await row(outline, 'a').dragTo(row(outline, 'd'), { targetPosition: { x: 40, y: canvas.height - 1 } });
  await expect.poll(() => names(outline)).toEqual(['box', 'b', 'canvas', 'd', 'a']);

  const text = await saved(page);
  expect(text).toMatch(/<Border x:Name="box" Height="40" BorderBrush="Black" BorderThickness="1">\s*<Button x:Name="b" Content="B"\/>\s*<\/Border>/);
  expect(text).toMatch(/<Button x:Name="d" Canvas.Left="10" Canvas.Top="20" Content="D"\/>\s*<Button x:Name="a" Content="A"\/>\s*<\/Canvas>/);
});

test('with drags=pointer, rows are dragged by the pointer and the browser starts no drag', async ({ page }) => {
  const url = new URL(server.url);
  url.searchParams.set('drags', 'pointer');
  await page.goto(url.toString());
  await expect(page.locator('#outline-tree')).toHaveAttribute('data-nodes', '6');
  await page.click('#tb-outline');
  // A browser's drag would end the pointer's events: Avalonia's web view on Linux gives the page none of its own back.
  await page.evaluate(() => window.addEventListener('pointercancel', () => (document.body.dataset.nativeDrag = 'true'), true));

  // The mouse through the protocol: Playwright's own waits for a browser's drag after any dragstart, the page's too.
  const cdp = await page.context().newCDPSession(page);
  const mouse = (type: 'mousePressed' | 'mouseMoved' | 'mouseReleased', x: number, y: number): Promise<unknown> =>
    cdp.send('Input.dispatchMouseEvent', { type, x, y, button: 'left', buttons: type === 'mouseReleased' ? 0 : 1, clickCount: 1 });
  let at = { x: 0, y: 0 };
  const release = (): Promise<unknown> => mouse('mouseReleased', at.x, at.y);
  const drag = async (from: string, to: string, part: number): Promise<void> => {
    const a = (await row(page, from).boundingBox())!;
    const b = (await row(page, to).boundingBox())!;
    const start = a.y + a.height / 2;
    at = { x: b.x + 60, y: b.y + b.height * part };
    await mouse('mousePressed', a.x + 60, start);
    for (let i = 1; i <= 8; i++) await mouse('mouseMoved', at.x, start + ((at.y - start) * i) / 8);
  };
  await drag('b', 'a', 0.1);
  await expect(row(page, 'a')).toHaveAttribute('data-drop', 'before');
  await release();
  await expect.poll(() => names(page)).toEqual(['b', 'a', 'box', 'canvas', 'd']);

  // Escape ends it: the release moves nothing, and neither does a later click.
  await drag('box', 'b', 0.1);
  await expect(row(page, 'b')).toHaveAttribute('data-drop', 'before');
  await page.keyboard.press('Escape');
  await expect(page.locator('#outline .outline-row[data-drop]')).toHaveCount(0);
  await release();
  await row(page, 'b').click();
  expect(await names(page)).toEqual(['b', 'a', 'box', 'canvas', 'd']);
  await expect(page.locator('body')).not.toHaveAttribute('data-native-drag', 'true');

  const text = await saved(page);
  expect(text.indexOf('x:Name="b"')).toBeLessThan(text.indexOf('x:Name="a"'));
  expect(text.indexOf('x:Name="box"')).toBeGreaterThan(text.indexOf('x:Name="a"'));
});

// Phase 16m: the eye and padlock of Visual Studio's Document Outline (d:IsHidden, d:IsLocked), and the element context
// menu in the separate outline page.
// Declared beside the other namespaces, one per line as they are (where Visual Studio puts them).
const DESIGN_NAMESPACES = '\n            xmlns:d="http://schemas.microsoft.com/expression/blend/2008"\n            xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"\n            mc:Ignorable="d"';

async function boundsOf(page: Page, name: string): Promise<number[]> {
  await row(page, name).click();
  await expect(page.locator('#selection-info')).toHaveAttribute('data-name', name);
  return (await page.locator('#selection-info').getAttribute('data-bounds'))!.split(' ').map(Number);
}

test('the eye hides an element on the surface only, and its children with it', async ({ page }) => {
  // In the StackPanel the canvas sits below the 40-high Border; hiding the Border moves it up.
  const before = await boundsOf(page, 'canvas');
  await row(page, 'box').locator('.outline-eye').click();
  await expect(row(page, 'box').locator('.outline-eye')).toHaveAttribute('aria-pressed', 'true');
  await expect.poll(async () => (await boundsOf(page, 'canvas'))[1]).toBeCloseTo(before[1]! - 40, 3);

  // A hidden panel hides its children, whose eye shows it dimmed.
  await row(page, 'canvas').locator('.outline-eye').click();
  await expect(row(page, 'd').locator('.outline-eye')).toHaveAttribute('data-state', 'inherited');
  await expect(row(page, 'd')).toHaveAttribute('data-hidden', 'true');

  const text = await saved(page);
  expect(text).toBe(VIEW
    .replace('xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"', `xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"${DESIGN_NAMESPACES}`)
    .replace('BorderThickness="1"/>', 'BorderThickness="1" d:IsHidden="True"/>')
    .replace('<Canvas x:Name="canvas" Height="80">', '<Canvas x:Name="canvas" Height="80" d:IsHidden="True">'));

  // The eye shows it again: the attribute goes, the canvas is back where it was.
  await row(page, 'canvas').locator('.outline-eye').click();
  await row(page, 'box').locator('.outline-eye').click();
  await expect(row(page, 'box').locator('.outline-eye')).toHaveAttribute('aria-pressed', 'false');
  await expect.poll(async () => (await boundsOf(page, 'canvas'))[1]).toBeCloseTo(before[1]!, 3);
});

test('a locked element shows the padlock glyph and cannot be dragged', async ({ page }) => {
  await row(page, 'd').locator('.outline-lock').click();
  await expect(row(page, 'd').locator('.outline-lock')).toHaveAttribute('aria-pressed', 'true');
  const locked = await saved(page);
  expect(locked).toBe(VIEW
    .replace('xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"', `xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"${DESIGN_NAMESPACES}`)
    .replace('Canvas.Top="20" Content="D"/>', 'Canvas.Top="20" Content="D" d:IsLocked="True"/>'));

  // Selected, it shows the padlock and no handles.
  const [x, y, width, height] = await boundsOf(page, 'd');
  await expect(page.locator('#surface')).toHaveAttribute('data-lock-glyphs', 'e5');
  await expect(page.locator('#surface')).toHaveAttribute('data-glyphs-for', 'e5');

  // Dragging it moves nothing and reports nothing.
  const origin = (await page.locator('#overlay').boundingBox())!;
  const from = { x: origin.x + x! + width! / 2, y: origin.y + y! + height! / 2 };
  await page.mouse.move(from.x, from.y);
  await page.mouse.down();
  for (let i = 1; i <= 8; i++) {
    await page.mouse.move(from.x + i * 8, from.y + i * 5);
    await page.waitForTimeout(16);
  }

  await page.mouse.up();
  await page.waitForTimeout(300);
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  await expect(page.locator('#status')).not.toHaveAttribute('data-state', 'error');
  expect(readFileSync(file, 'utf8')).toBe(locked);
  expect(await boundsOf(page, 'd')).toEqual([x, y, width, height]);

  // Visual Studio's keys on the surface: Ctrl+Shift+L unlocks the selection, Ctrl+L locks it again.
  await page.locator('#overlay').focus();
  await page.keyboard.press('Control+Shift+L');
  await expect(row(page, 'd').locator('.outline-lock')).toHaveAttribute('aria-pressed', 'false');
  await expect(page.locator('#surface')).toHaveAttribute('data-lock-glyphs', '');
  await page.keyboard.press('Control+L');
  await expect(row(page, 'd').locator('.outline-lock')).toHaveAttribute('aria-pressed', 'true');
  await page.keyboard.press('Control+H');
  await expect(row(page, 'd').locator('.outline-eye')).toHaveAttribute('aria-pressed', 'true');
  await page.keyboard.press('Control+Shift+H');
  await expect(row(page, 'd').locator('.outline-eye')).toHaveAttribute('aria-pressed', 'false');
});

test('right-clicking in a separate outline page gives Delete and Group Into, which work', async ({ page }) => {
  const documentId = await page.locator('body').getAttribute('data-document-id');
  const url = new URL(server.url);
  url.searchParams.set('panel', 'outline');
  url.searchParams.set('document', documentId!);
  const outline = await page.context().newPage();
  await outline.goto(url.toString());
  await expect(outline.locator('#outline-tree')).toHaveAttribute('data-nodes', '6');
  const item = (label: string): Locator => outline.locator('.context-menu-item', { has: outline.locator('.context-menu-label', { hasText: new RegExp(`^${label}$`) }) });

  // The row under the pointer is selected first, here and in the designer page.
  await row(outline, 'b').click({ button: 'right' });
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e2');
  await expect(item('Delete')).toBeVisible();
  await expect(item('View Source')).toHaveAttribute('aria-disabled', 'true');
  await item('Delete').click();
  await expect.poll(() => names(outline)).toEqual(['a', 'box', 'canvas', 'd']);

  await row(outline, 'a').click({ button: 'right' });
  await item('Group Into').hover();
  await item('StackPanel').click();
  await expect(row(outline, 'a')).toHaveAttribute('aria-level', '3');

  const text = await saved(page);
  expect(text).not.toContain('x:Name="b"');
  expect(text).toMatch(/<StackPanel[^>]*>\s*<Button x:Name="a" Content="A"\/>\s*<\/StackPanel>\s*<Border x:Name="box"/);
});

test('Select All in a separate outline page selects every row but the root, as the designer page\'s outline does', async ({ page }) => {
  const documentId = await page.locator('body').getAttribute('data-document-id');
  const url = new URL(server.url);
  url.searchParams.set('panel', 'outline');
  url.searchParams.set('document', documentId!);
  const outline = await page.context().newPage();
  await outline.goto(url.toString());
  await expect(outline.locator('#outline-tree')).toHaveAttribute('data-nodes', '6');
  const item = (label: string): Locator => outline.locator('.context-menu-item', { has: outline.locator('.context-menu-label', { hasText: new RegExp(`^${label}$`) }) });

  // d is the only child of its Canvas: the siblings' Select All would select d alone.
  await row(outline, 'd').click({ button: 'right' });
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e5');
  await item('Select All').click();
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e5 e1 e2 e3 e4');
  await expect(outline.locator('#outline .outline-row[aria-selected="true"]')).toHaveCount(5);
});
