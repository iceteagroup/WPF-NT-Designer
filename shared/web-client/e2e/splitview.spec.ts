// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 15c end to end: the split view's XAML pane, on the editing form (a 600x400 Canvas; line 4 is the Rectangle
// "box" at 20,20, line 5 the Button "ok" at 20,100).

const here = dirname(fileURLToPath(import.meta.url));
const FORM = resolve(here, '../../../tests/WpfNT.Designer.Server.Tests/Editing/Form.xaml');

let server: RunningServer;
let file: string;

async function open(page: Page, text: string): Promise<void> {
  file = join(mkdtempSync(join(tmpdir(), 'designer-split-')), 'Form.xaml');
  writeFileSync(file, text);
  server = await startServer(['--file', file]);
  await page.setViewportSize({ width: 1200, height: 800 });
  await page.goto(server.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
  await expect(page.locator('#outline-tree [role="treeitem"]')).toHaveCount(9);
  await page.click('#tb-split');
  await expect(page.locator('#xaml-pane')).toBeVisible();
}

test.afterEach(async () => {
  await server?.stop();
});

const xaml = (page: Page) => page.locator('#xaml-text');

test('the XAML pane shows the source and follows the selection both ways', async ({ page }) => {
  const source = readFileSync(FORM, 'utf8');
  await open(page, source);
  await expect(xaml(page)).toHaveValue(source.replace(/\r\n/g, '\n'));
  await expect(page.locator('#tb-split')).toHaveAttribute('aria-pressed', 'true');

  // Selecting on the surface highlights the element's line.
  await page.locator('#overlay').click({ position: { x: 60, y: 50 } });
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e1');
  await expect(page.locator('#xaml-pane')).toHaveAttribute('data-selected-line', '4');

  // The caret in the Button's line selects the Button.
  await xaml(page).click();
  await page.keyboard.press('Control+Home');
  for (let i = 0; i < 4; i++) await page.keyboard.press('ArrowDown');
  await page.keyboard.press('End');
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e2');
  await expect(page.locator('#xaml-pane')).toHaveAttribute('data-selected-line', '5');

  // Closing the split hides the pane.
  await page.click('#tb-split');
  await expect(page.locator('#xaml-pane')).toBeHidden();
});

test('typing in the XAML updates the designer, and designer edits update the XAML', async ({ page }) => {
  await open(page, readFileSync(FORM, 'utf8'));

  // Type a new width for the box: select the 100 of Width="100" on line 4 and type 160.
  await xaml(page).evaluate((t: HTMLTextAreaElement) => {
    const at = t.value.indexOf('Width="100"') + 'Width="'.length;
    t.focus();
    t.setSelectionRange(at, at + 3);
  });
  await page.keyboard.type('160');
  // The surface follows after a short pause (the document is then dirty): the box's selection border is 160 wide.
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.locator('#overlay').click({ position: { x: 150, y: 50 } });
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', '20 20 160 60');

  // A designer edit (nudge right by one) shows in the XAML.
  await page.keyboard.press('ArrowRight');
  await expect(xaml(page)).toHaveValue(/<Rectangle x:Name="box" Canvas.Left="21" Canvas.Top="20" Width="160"/);

  await page.keyboard.press('Control+S');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'false');
  expect(readFileSync(file, 'utf8')).toContain('<Rectangle x:Name="box" Canvas.Left="21" Canvas.Top="20" Width="160" Height="60" Fill="SteelBlue"/>');
});

test('a file with CRLF line endings keeps them', async ({ page }) => {
  const crlf = readFileSync(FORM, 'utf8').replace(/\r?\n/g, '\r\n');
  await open(page, crlf);
  await xaml(page).evaluate((t: HTMLTextAreaElement) => {
    const at = t.value.indexOf('Content="OK"') + 'Content="'.length;
    t.focus();
    t.setSelectionRange(at, at + 2);
  });
  await page.keyboard.type('Go');
  // Ctrl+S in the pane sends what was typed, then saves.
  await page.keyboard.press('Control+S');
  await expect.poll(() => readFileSync(file, 'utf8')).toContain('Content="Go"');
  const saved = readFileSync(file, 'utf8');
  expect(saved).toBe(crlf.replace('Content="OK"', 'Content="Go"'));
});

// Phase 16f: Visual Studio's layout buttons at the splitter, find and replace, folding and completion.

type Box = { x: number; y: number; width: number; height: number };
const box = async (page: Page, selector: string): Promise<Box> => (await page.locator(selector).boundingBox())!;

test('the split buttons give each layout, and the layout is kept after a reload', async ({ page }) => {
  await open(page, readFileSync(FORM, 'utf8'));
  // Horizontal (the default): the XAML below the designer.
  await expect(page.locator('#split-horizontal')).toHaveAttribute('aria-pressed', 'true');
  let design = await box(page, '#workspace');
  let pane = await box(page, '#xaml-pane');
  expect(pane.y).toBeGreaterThan(design.y + design.height - 1);
  expect(Math.abs(pane.x - design.x)).toBeLessThan(2);

  // Vertical: the XAML to the right, side by side.
  await page.click('#split-vertical');
  await expect(page.locator('#split-vertical')).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('#xaml-splitter')).toHaveAttribute('aria-orientation', 'vertical');
  design = await box(page, '#workspace');
  pane = await box(page, '#xaml-pane');
  expect(pane.x).toBeGreaterThan(design.x + design.width - 1);
  expect(Math.abs(pane.y - design.y)).toBeLessThan(2);

  // Swap: the XAML on the left; then horizontal again: the XAML on top.
  await page.click('#split-swap');
  design = await box(page, '#workspace');
  pane = await box(page, '#xaml-pane');
  expect(pane.x + pane.width).toBeLessThan(design.x + 1);
  await page.click('#split-horizontal');
  design = await box(page, '#workspace');
  pane = await box(page, '#xaml-pane');
  expect(pane.y + pane.height).toBeLessThan(design.y + 1);
  await page.click('#split-swap');

  // Collapse: the designer only ("Design"); the XAML tab shows the XAML only; a double-click on the splitter restores both.
  await page.click('#split-collapse');
  await expect(page.locator('#xaml-pane')).toBeHidden();
  await expect(page.locator('#workspace')).toBeVisible();
  await page.click('#split-xaml');
  await expect(page.locator('#workspace')).toBeHidden();
  await expect(page.locator('#xaml-pane')).toBeVisible();
  await page.locator('#xaml-splitter').dblclick();
  await expect(page.locator('#workspace')).toBeVisible();
  await expect(page.locator('#xaml-pane')).toBeVisible();
  // The designer still renders after it was hidden.
  const frames = Number(await page.locator('#surface').getAttribute('data-frames'));
  await page.locator('#overlay').click({ position: { x: 60, y: 50 } });
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e1');
  expect(frames).toBeGreaterThan(0);

  // Vertical with a moved splitter, kept for this user after a reload (not per document).
  await page.click('#split-vertical');
  await page.locator('#xaml-splitter').focus();
  await page.keyboard.press('ArrowLeft');
  await expect(page.locator('#xaml-splitter')).toHaveAttribute('aria-valuenow', '55');
  // A new page load (the URL's token is gone from the address after the first load).
  await page.goto(server.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
  await page.click('#tb-split');
  await expect(page.locator('#split-vertical')).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('#xaml-splitter')).toHaveAttribute('aria-valuenow', '55');
  design = await box(page, '#workspace');
  pane = await box(page, '#xaml-pane');
  expect(pane.x).toBeGreaterThan(design.x + design.width - 1);
});

test('the splitter drags along its axis and resizes with the keyboard in both orientations', async ({ page }) => {
  await open(page, readFileSync(FORM, 'utf8'));
  await page.click('#split-horizontal');
  // Horizontal: dragging the bar up by 100 pixels gives the XAML 100 pixels more height.
  let before = await box(page, '#xaml-pane');
  const bar = await box(page, '#xaml-splitter');
  await page.mouse.move(bar.x + 20, bar.y + bar.height / 2);
  await page.mouse.down();
  await page.mouse.move(bar.x + 20, bar.y + bar.height / 2 - 100, { steps: 5 });
  await page.mouse.up();
  let after = await box(page, '#xaml-pane');
  expect(Math.abs(after.height - before.height - 100)).toBeLessThan(8);
  expect(Math.abs(after.width - before.width)).toBeLessThan(2);

  // The keyboard: Up gives the XAML more room, Down less; Left and Right do nothing in this orientation.
  await page.locator('#xaml-splitter').focus();
  before = await box(page, '#xaml-pane');
  await page.keyboard.press('ArrowUp');
  after = await box(page, '#xaml-pane');
  expect(after.height).toBeGreaterThan(before.height + 10);
  await page.keyboard.press('ArrowLeft');
  expect((await box(page, '#xaml-pane')).height).toBe(after.height);
  await page.keyboard.press('ArrowDown');
  expect(Math.abs((await box(page, '#xaml-pane')).height - before.height)).toBeLessThan(2);

  // Vertical: dragging left by 100 pixels gives the XAML 100 pixels more width; Left and Right move the splitter.
  await page.click('#split-vertical');
  before = await box(page, '#xaml-pane');
  const vbar = await box(page, '#xaml-splitter');
  await page.mouse.move(vbar.x + vbar.width / 2, vbar.y + vbar.height - 20);
  await page.mouse.down();
  await page.mouse.move(vbar.x + vbar.width / 2 - 100, vbar.y + vbar.height - 20, { steps: 5 });
  await page.mouse.up();
  after = await box(page, '#xaml-pane');
  expect(Math.abs(after.width - before.width - 100)).toBeLessThan(8);
  expect(Math.abs(after.height - before.height)).toBeLessThan(2);
  await page.locator('#xaml-splitter').focus();
  before = after;
  await page.keyboard.press('ArrowLeft');
  after = await box(page, '#xaml-pane');
  expect(after.width).toBeGreaterThan(before.width + 10);
  await page.keyboard.press('ArrowUp');
  expect((await box(page, '#xaml-pane')).width).toBe(after.width);
  await page.keyboard.press('ArrowRight');
  expect(Math.abs((await box(page, '#xaml-pane')).width - before.width)).toBeLessThan(2);
  await page.click('#split-horizontal');
});

test('Ctrl+F finds and replaces in the XAML, and Replace All is one undo step', async ({ page }) => {
  const source = readFileSync(FORM, 'utf8');
  // The text updates the page sends to the server.
  const updates: string[] = [];
  page.on('websocket', ws => ws.on('framesent', frame => {
    if (typeof frame.payload === 'string' && frame.payload.includes('"document/update"')) updates.push(frame.payload);
  }));
  await open(page, source);
  await xaml(page).click();
  await page.keyboard.press('Control+F');
  const find = page.locator('.xaml-find');
  await expect(find).toBeVisible();
  await expect(page.locator('.xaml-find-replacement')).toBeHidden();
  await page.keyboard.type('TextBlock');
  await expect(page.locator('.xaml-find-count')).toHaveText('1 of 3');
  await expect(page.locator('.xaml-marks mark')).toHaveCount(3);
  await expect(page.locator('.xaml-marks mark.current')).toHaveCount(1);
  await page.keyboard.press('F3');
  await expect(page.locator('.xaml-find-count')).toHaveText('2 of 3');
  await page.keyboard.press('Shift+F3');
  await expect(page.locator('.xaml-find-count')).toHaveText('1 of 3');
  // Whole word and match case narrow it down.
  await page.locator('.xaml-find-query').fill('Text');
  await expect(page.locator('.xaml-find-count')).toHaveText('1 of 6');
  await page.click('.xaml-find-word');
  await expect(page.locator('.xaml-find-count')).toHaveText('1 of 3'); // Text="…", not TextBlock
  await page.click('.xaml-find-word');
  await page.locator('.xaml-find-query').fill('text');
  await expect(page.locator('.xaml-find-count')).toHaveText('1 of 6');
  await page.click('.xaml-find-case');
  await expect(page.locator('.xaml-find-count')).toHaveText('No results');
  await page.click('.xaml-find-case');

  // Ctrl+H: replace the next match, then all.
  await page.keyboard.press('Control+H');
  await expect(page.locator('.xaml-find-replacement')).toBeVisible();
  await page.locator('.xaml-find-query').fill('"One"');
  await page.locator('.xaml-find-replacement').fill('"Uno"');
  await page.click('.xaml-replace-one');
  await expect(xaml(page)).toHaveValue(/<TextBlock Text="Uno"\/>/);
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');

  await page.locator('.xaml-find-query').fill('TextBlock');
  await page.locator('.xaml-find-replacement').fill('TextBox');
  const beforeAll = await xaml(page).inputValue();
  await expect.poll(() => updates.length).toBe(1);
  await page.click('.xaml-replace-all');
  await expect(xaml(page)).toHaveValue(/<TextBox Text="Uno"\/>\s*<TextBox Text="Two"\/>\s*<TextBox Text="Three"\/>/);
  expect(await xaml(page).inputValue()).not.toContain('TextBlock');
  await expect(page.locator('.xaml-find-count')).toHaveText('No results');
  // The designer has it (the replace went through typing): three TextBoxes in the outline.
  await expect(page.locator('#outline-tree [role="treeitem"]', { hasText: 'TextBox' })).toHaveCount(3);
  expect(updates.length).toBe(2); // one update for the three replacements

  // One Ctrl+Z in the pane takes the whole Replace All back.
  await xaml(page).focus();
  await page.keyboard.press('Control+Z');
  await expect(xaml(page)).toHaveValue(beforeAll);

  // And as typing, it is one step of the designer's history: Replace All again (after the pause that ends a typing
  // step, 1.5 s), then the designer's undo.
  await expect.poll(() => updates.length).toBe(3);
  await page.waitForTimeout(1600);
  await page.click('.xaml-replace-all');
  await expect(page.locator('#outline-tree [role="treeitem"]', { hasText: 'TextBox' })).toHaveCount(3);
  await page.locator('#overlay').click({ position: { x: 5, y: 395 } });
  await page.keyboard.press('Control+Z');
  await expect(xaml(page)).toHaveValue(beforeAll);
  await expect(page.locator('#outline-tree [role="treeitem"]', { hasText: 'TextBlock' })).toHaveCount(3);

  // Escape closes the find bar and its highlights.
  await xaml(page).focus();
  await page.keyboard.press('Control+F');
  await page.keyboard.press('Escape');
  await expect(find).toBeHidden();
  await expect(page.locator('.xaml-marks mark')).toHaveCount(0);
});

test('a fold hides the element\'s lines behind a placeholder, and typing elsewhere keeps the whole text', async ({ page }) => {
  await open(page, readFileSync(FORM, 'utf8'));
  // The Grid (lines 6 to 15) folds from its toggle in the gutter.
  const toggle = page.locator('.xaml-gutter [data-line="6"] .xaml-fold');
  await expect(toggle).toHaveAttribute('aria-expanded', 'true');
  await expect(page.locator('.xaml-gutter [data-line="5"] .xaml-fold')).toHaveCount(0); // one line: no toggle
  await toggle.click();
  await expect(xaml(page)).toHaveValue(/\n {4}<Grid …>\n {4}<Border x:Name="frame"/);
  expect(await xaml(page).inputValue()).not.toContain('ColumnDefinitions');
  await expect(page.locator('#xaml-pane')).toHaveAttribute('data-folds', '1');
  // The line numbers skip the folded lines: 6, then 16.
  const lines = await page.locator('.xaml-gutter .xaml-line').allTextContents();
  expect(lines.slice(4, 7)).toEqual(['5', '6', '16']);
  await expect(page.locator('.xaml-gutter [data-line="6"] .xaml-fold')).toHaveAttribute('aria-expanded', 'false');

  // Typing outside the fold sends the whole text: the folded lines are saved untouched.
  await xaml(page).evaluate((t: HTMLTextAreaElement) => {
    const at = t.value.indexOf('Content="OK"') + 'Content="'.length;
    t.focus();
    t.setSelectionRange(at, at + 2);
  });
  await page.keyboard.type('Go');
  await page.keyboard.press('Control+S');
  await expect.poll(() => readFileSync(file, 'utf8')).toContain('Content="Go"');
  expect(readFileSync(file, 'utf8')).toBe(readFileSync(FORM, 'utf8').replace('Content="OK"', 'Content="Go"'));
  await expect(page.locator('#xaml-pane')).toHaveAttribute('data-folds', '1');

  // The caret in the placeholder selects the Grid; typing in it opens the fold instead of changing it.
  await xaml(page).evaluate((t: HTMLTextAreaElement) => {
    const at = t.value.indexOf('<Grid …>') + 3;
    t.focus();
    t.setSelectionRange(at, at);
  });
  await page.keyboard.type('x');
  await expect(page.locator('#xaml-pane')).toHaveAttribute('data-folds', '0');
  await expect(xaml(page)).toHaveValue(/<Grid.ColumnDefinitions>/);
  expect(await xaml(page).inputValue()).not.toContain('Gxrid');
  expect(await xaml(page).inputValue()).not.toContain('…');

  // The toggle folds and unfolds again.
  await page.locator('.xaml-gutter [data-line="6"] .xaml-fold').click();
  await expect(page.locator('#xaml-pane')).toHaveAttribute('data-folds', '1');
  await page.locator('.xaml-gutter [data-line="6"] .xaml-fold').click();
  await expect(page.locator('#xaml-pane')).toHaveAttribute('data-folds', '0');
  await expect(xaml(page)).toHaveValue(readFileSync(file, 'utf8').replace(/\r\n/g, '\n'));
});

test('typing <Bu offers Button, and Enter writes <Button', async ({ page }) => {
  await open(page, readFileSync(FORM, 'utf8'));
  await xaml(page).evaluate((t: HTMLTextAreaElement) => {
    const at = t.value.indexOf('<TextBlock Text="Three"/>') + '<TextBlock Text="Three"/>'.length;
    t.focus();
    t.setSelectionRange(at, at);
  });
  await page.keyboard.press('Enter');
  await page.keyboard.type('<Bu');
  const list = page.locator('#xaml-completion');
  await expect(list).toBeVisible();
  await expect(list.locator('[role="option"]').first()).toHaveText('Button');
  await expect(list.locator('[role="option"][aria-selected="true"]')).toHaveText('Button');
  await page.keyboard.press('Enter');
  await expect(list).toBeHidden();
  await expect(xaml(page)).toHaveValue(/<TextBlock Text="Three"\/>\n<Button\n {4}<\/StackPanel>/);

  // An attribute: Tab accepts, the caret lands between the quotes, and the values follow.
  await page.keyboard.type(' Horizontal');
  await expect(list.locator('[role="option"][aria-selected="true"]')).toHaveText('HorizontalAlignment');
  await page.keyboard.press('Tab');
  await expect(xaml(page)).toHaveValue(/<Button HorizontalAlignment=""\n/);
  await expect(list.locator('[role="option"]')).toHaveText(['Left', 'Center', 'Right', 'Stretch']);
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');
  await page.keyboard.press('End');
  await page.keyboard.type('/>');
  await expect(xaml(page)).toHaveValue(/<Button HorizontalAlignment="Center"\/>\n {4}<\/StackPanel>/);
  // The designer gets it like any typing: a new Button in the StackPanel.
  await expect(page.locator('#outline-tree [role="treeitem"]')).toHaveCount(10);

  // Escape closes the list without writing anything.
  await page.keyboard.press('Enter');
  await page.keyboard.type('<');
  await expect(list).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(list).toBeHidden();
  await expect(xaml(page)).toHaveValue(/<Button HorizontalAlignment="Center"\/>\n<\n/);

  // A list that opened by itself after a space suggests only: Enter still starts a new line.
  await page.keyboard.type('Button ');
  await expect(list).toBeVisible();
  await page.keyboard.press('Enter');
  await expect(list).toBeHidden();
  await expect(xaml(page)).toHaveValue(/\n<Button \n\n/);
});

// Review follow-ups (Phase 16f).

test('collapsing keeps one pane filling the room in every layout, both tabs', async ({ page }) => {
  await open(page, readFileSync(FORM, 'utf8'));
  for (const [orientation, swapped] of [['horizontal', false], ['horizontal', true], ['vertical', false], ['vertical', true]] as const) {
    await page.click(`#split-${orientation}`);
    if ((await page.locator('body').getAttribute('data-split-swapped')) !== String(swapped)) await page.click('#split-swap');
    await expect(page.locator('body')).toHaveAttribute('data-split-swapped', String(swapped));
    const center = await box(page, '#center');
    const what = `${orientation}${swapped ? ', swapped' : ''}`;

    // Design only: the designer takes the whole width.
    await page.click('#split-collapse');
    await expect(page.locator('#xaml-pane')).toBeHidden();
    const design = await box(page, '#workspace');
    expect(Math.abs(design.width - center.width), what).toBeLessThan(2);
    expect(design.height, what).toBeGreaterThan(center.height - 100);

    // XAML only: the XAML takes the whole width.
    await page.click('#split-xaml');
    await expect(page.locator('#workspace')).toBeHidden();
    const pane = await box(page, '#xaml-pane');
    expect(Math.abs(pane.width - center.width), what).toBeLessThan(2);
    expect(pane.height, what).toBeGreaterThan(center.height - 100);

    // Back to the designer tab, then both again.
    await page.click('#split-design');
    await expect(page.locator('#workspace')).toBeVisible();
    await expect(page.locator('#xaml-pane')).toBeHidden();
    await page.locator('#xaml-splitter').dblclick();
    await expect(page.locator('#xaml-pane')).toBeVisible();
    await expect(page.locator('#workspace')).toBeVisible();
  }
});

test('a copy of folded text takes the hidden text, and the pane\'s undo survives folding', async ({ page, context }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  const source = readFileSync(FORM, 'utf8');
  await open(page, source);
  // Type, fold and unfold the Grid: Ctrl+Z still undoes the typing, Ctrl+Y redoes it.
  await xaml(page).evaluate((t: HTMLTextAreaElement) => {
    const at = t.value.indexOf('Content="OK"') + 'Content="'.length;
    t.focus();
    t.setSelectionRange(at, at + 2);
  });
  await page.keyboard.type('Go');
  await page.locator('.xaml-gutter [data-line="6"] .xaml-fold').click();
  await expect(page.locator('#xaml-pane')).toHaveAttribute('data-folds', '1');
  await page.locator('.xaml-gutter [data-line="6"] .xaml-fold').click();
  await expect(page.locator('#xaml-pane')).toHaveAttribute('data-folds', '0');
  await xaml(page).focus();
  await page.keyboard.press('Control+Z');
  await expect(xaml(page)).toHaveValue(source.replace(/\r\n/g, '\n'));
  await page.keyboard.press('Control+Y');
  await expect(xaml(page)).toHaveValue(/Content="Go"/);
  // With the Grid folded, undo keeps the fold.
  await page.locator('.xaml-gutter [data-line="6"] .xaml-fold').click();
  await xaml(page).focus();
  await page.keyboard.press('Control+Z');
  await expect(xaml(page)).toHaveValue(/Content="OK"/);
  await expect(page.locator('#xaml-pane')).toHaveAttribute('data-folds', '1');

  // Copy everything with the Grid folded: the clipboard has the Grid's lines, not the placeholder.
  await page.keyboard.press('Control+A');
  await page.keyboard.press('Control+C');
  const copied = await page.evaluate(() => navigator.clipboard.readText());
  expect(copied).toBe(source.replace(/\r\n/g, '\n'));
  expect(copied).not.toContain('…');
});

test('Escape on a find bar button closes it without changing the selection, and a replace opens no completion', async ({ page }) => {
  const requests: string[] = [];
  page.on('websocket', ws => ws.on('framesent', frame => {
    if (typeof frame.payload === 'string' && frame.payload.includes('"xaml/complete"')) requests.push(frame.payload);
  }));
  await open(page, readFileSync(FORM, 'utf8'));
  // The caret in the Rectangle's tag selects it.
  await xaml(page).evaluate((t: HTMLTextAreaElement) => {
    const at = t.value.indexOf('<Rectangle') + 3;
    t.focus();
    t.setSelectionRange(at, at);
  });
  await page.keyboard.press('ArrowRight');
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e1');
  await page.keyboard.press('Control+H');
  // The keyboard on a button (a click keeps the focus in the text).
  await page.locator('.xaml-find-case').focus();
  await expect(page.locator('.xaml-find-case')).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(page.locator('.xaml-find')).toBeHidden();
  await page.waitForTimeout(300);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e1');

  // A replacement that is a single space in a start tag (where typing a space opens the attribute list): nothing asked.
  await page.keyboard.press('Control+H');
  await page.locator('.xaml-find-query').fill('x:Name="ok" ');
  await page.locator('.xaml-find-replacement').fill(' ');
  await page.click('.xaml-replace-one');
  await expect(xaml(page)).toHaveValue(/<Button  Canvas.Left="20"/);
  await page.waitForTimeout(700);
  expect(requests).toEqual([]);
  await expect(page.locator('#xaml-completion')).toBeHidden();

  // Completion inside a name replaces the whole name: </StackPa|nel> stays </StackPanel>.
  await xaml(page).evaluate((t: HTMLTextAreaElement) => {
    const at = t.value.indexOf('</StackPanel>') + '</StackPa'.length;
    t.focus();
    t.setSelectionRange(at, at);
  });
  await page.keyboard.press('Control+Space');
  await expect(page.locator('#xaml-completion [role="option"]')).toHaveText(['StackPanel']);
  await page.keyboard.press('Enter');
  await expect(xaml(page)).toHaveValue(/\n {4}<\/StackPanel>\n<\/Canvas>/);
});

// Second review: the pane's own undo history.

const placeCaret = (page: Page, marker: string, offset: number, length = 0) => xaml(page).evaluate((t: HTMLTextAreaElement, a: [string, number, number]) => {
  const at = t.value.indexOf(a[0]) + a[1];
  t.focus();
  t.setSelectionRange(at, at + a[2]);
}, [marker, offset, length] as [string, number, number]);

test('the pane\'s undo and redo reach the designer and the file, and the browser\'s undo command is the pane\'s', async ({ page }) => {
  const updates: string[] = [];
  page.on('websocket', ws => ws.on('framesent', frame => {
    if (typeof frame.payload === 'string' && frame.payload.includes('"document/update"')) updates.push(frame.payload);
  }));
  await open(page, readFileSync(FORM, 'utf8'));
  await placeCaret(page, 'Width="100"', 'Width="'.length, 3);
  await page.keyboard.type('160');
  await expect(page.locator('body')).toHaveAttribute('data-dirty', 'true');
  await page.locator('#overlay').click({ position: { x: 150, y: 50 } });
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', '20 20 160 60');
  await expect.poll(() => updates.length).toBe(1);

  // Ctrl+Z in the pane: the text, one more update, and the designer's box is 100 wide again.
  await xaml(page).focus();
  await page.keyboard.press('Control+Z');
  await expect(xaml(page)).toHaveValue(/<Rectangle x:Name="box" Canvas.Left="20" Canvas.Top="20" Width="100"/);
  await expect.poll(() => updates.length).toBe(2);
  expect(updates[1]).toContain('Width=\\"100\\"');
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', '20 20 100 60');
  // Ctrl+Y: 160 again, on the designer and, saved, in the file.
  await page.keyboard.press('Control+Y');
  await expect.poll(() => updates.length).toBe(3);
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', '20 20 160 60');
  await page.keyboard.press('Control+S');
  await expect.poll(() => readFileSync(file, 'utf8')).toContain('Width="160" Height="60" Fill="SteelBlue"');

  // The browser's undo command (Edit > Undo: a beforeinput historyUndo) runs the pane's undo, not the browser's.
  const prevented = await xaml(page).evaluate((t: HTMLTextAreaElement) => {
    const e = new InputEvent('beforeinput', { inputType: 'historyUndo', cancelable: true, bubbles: true });
    t.dispatchEvent(e);
    return e.defaultPrevented;
  });
  expect(prevented).toBe(true);
  await expect(xaml(page)).toHaveValue(/Width="100"/);
});

test('an input method\'s composition is one undo step, and Ctrl+Z waits until it ends', async ({ page }) => {
  await open(page, readFileSync(FORM, 'utf8'));
  await placeCaret(page, 'Content="OK"', 'Content="'.length, 2);
  const cdp = await page.context().newCDPSession(page);
  for (const text of ['k', 'ka', 'kan']) await cdp.send('Input.imeSetComposition', { text, selectionStart: text.length, selectionEnd: text.length });
  await page.keyboard.press('Control+Z'); // during the composition: nothing
  await expect(xaml(page)).toHaveValue(/Content="kan"/);
  await cdp.send('Input.insertText', { text: 'かん' });
  await expect(xaml(page)).toHaveValue(/Content="かん"/);
  await page.keyboard.press('Control+Z');
  await expect(xaml(page)).toHaveValue(/Content="OK"/);
  await page.keyboard.press('Control+Y');
  await expect(xaml(page)).toHaveValue(/Content="かん"/);
  await page.keyboard.press('Control+Z');
  await expect(xaml(page)).toHaveValue(/Content="OK"/);
});

test('a text read before typing in the pane does not replace the typing or its undo', async ({ page }) => {
  // The next document/text answer is held back while the user types.
  let hold = false;
  let asked = false;
  await page.routeWebSocket(/\/ws/, ws => {
    const server = ws.connectToServer();
    ws.onMessage(m => {
      if (hold && String(m).includes('"document/text"')) asked = true;
      server.send(m);
    });
    server.onMessage(m => {
      if (hold && typeof m === 'string' && m.includes('"result"') && m.includes('"path"') && m.includes('"text"')) {
        hold = false;
        setTimeout(() => ws.send(m), 1500);
      } else {
        ws.send(m);
      }
    });
  });
  await open(page, readFileSync(FORM, 'utf8'));
  await page.locator('#overlay').click({ position: { x: 60, y: 50 } });
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e1');
  hold = true;
  await page.keyboard.press('ArrowRight'); // a designer edit: the pane asks for the text
  await expect.poll(() => asked).toBe(true);
  await placeCaret(page, 'Content="OK"', 'Content="'.length, 2);
  await page.keyboard.type('Go');
  await page.waitForTimeout(2000); // the old text has come back by now
  expect(hold).toBe(false);
  await expect(xaml(page)).toHaveValue(/Content="Go"/);
  await xaml(page).focus();
  await page.keyboard.press('Control+Z');
  await expect(xaml(page)).toHaveValue(/Content="OK"/);
});

test('a drag of folded text does not start, a drag that moves text is one step, and a cut across a fold undoes', async ({ page, context }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  const source = readFileSync(FORM, 'utf8').replace(/\r\n/g, '\n');
  await open(page, source);
  await page.locator('.xaml-gutter [data-line="6"] .xaml-fold').click();
  await expect(page.locator('#xaml-pane')).toHaveAttribute('data-folds', '1');
  const dragStarts = (marker: string, length: number) => xaml(page).evaluate((t: HTMLTextAreaElement, a: [string, number]) => {
    const at = t.value.indexOf(a[0]);
    t.focus();
    t.setSelectionRange(at, at + a[1]);
    const e = new DragEvent('dragstart', { cancelable: true, bubbles: true });
    t.dispatchEvent(e);
    return !e.defaultPrevented;
  }, [marker, length] as [string, number]);
  expect(await dragStarts('<Grid …>', 8)).toBe(false);
  expect(await dragStarts('<Button', 7)).toBe(true);

  // A move by drag: its delete and its drop (two inputs) are one undo step.
  await xaml(page).evaluate((t: HTMLTextAreaElement) => {
    const step = (type: string, edit: () => void) => {
      t.dispatchEvent(new InputEvent('beforeinput', { inputType: type, cancelable: true, bubbles: true }));
      edit();
      t.dispatchEvent(new InputEvent('input', { inputType: type, bubbles: true }));
    };
    const at = t.value.indexOf(' Fill="SteelBlue"');
    t.setSelectionRange(at, at + ' Fill="SteelBlue"'.length);
    step('deleteByDrag', () => t.setRangeText('', at, at + ' Fill="SteelBlue"'.length, 'start'));
    const to = t.value.indexOf(' Content="OK"');
    t.setSelectionRange(to, to);
    step('insertFromDrop', () => t.setRangeText(' Fill="SteelBlue"', to, to, 'end'));
  });
  await expect(xaml(page)).toHaveValue(/Height="24" Fill="SteelBlue" Content="OK"/);
  await xaml(page).focus();
  await page.keyboard.press('Control+Z');
  await expect(page.locator('#xaml-pane')).toHaveAttribute('data-folds', '1');
  expect(await xaml(page).inputValue()).toContain('Height="60" Fill="SteelBlue"/>');
  expect(await xaml(page).inputValue()).toContain('Content="OK"/>');

  // A cut from the Button's line to past the folded Grid: the clipboard has the Grid's lines; one Ctrl+Z puts it all back.
  const start = source.indexOf('    <Button');
  const end = source.indexOf('    <Border');
  await xaml(page).evaluate((t: HTMLTextAreaElement) => {
    const from = t.value.indexOf('    <Button');
    t.focus();
    t.setSelectionRange(from, t.value.indexOf('    <Border'));
  });
  await page.keyboard.press('Control+X');
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(source.slice(start, end));
  await expect(xaml(page)).toHaveValue(source.slice(0, start) + source.slice(end));
  await page.keyboard.press('Control+Z');
  await expect(xaml(page)).toHaveValue(source);
});

test('Ctrl+Z in the find bar right after a replace undoes it in the pane; typing in the bar makes it the box\'s again', async ({ page }) => {
  await open(page, readFileSync(FORM, 'utf8'));
  await xaml(page).focus();
  await page.keyboard.press('Control+H');
  await page.locator('.xaml-find-query').fill('TextBlock');
  await page.locator('.xaml-find-replacement').fill('TextBox');
  await page.click('.xaml-replace-all');
  await expect(xaml(page)).not.toHaveValue(/TextBlock/);
  await page.locator('.xaml-find-replacement').focus();
  await page.keyboard.press('Control+Z');
  await expect(xaml(page)).toHaveValue(/<TextBlock Text="One"\/>/);
  await page.keyboard.press('Control+Y');
  await expect(xaml(page)).not.toHaveValue(/TextBlock/);
  // Typed in the box: Ctrl+Z is the box's own.
  await page.keyboard.type('X');
  await expect(page.locator('.xaml-find-replacement')).toHaveValue('TextBoxX');
  await page.keyboard.press('Control+Z');
  await expect(page.locator('.xaml-find-replacement')).toHaveValue('TextBox');
  await expect(xaml(page)).not.toHaveValue(/TextBlock/);
});
