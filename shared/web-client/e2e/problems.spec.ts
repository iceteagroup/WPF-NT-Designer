// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { execFileSync } from 'node:child_process';
import { cpSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 9f: what the designer shows when the XAML cannot be shown, in full or in part. A page in place of the
// surface (a syntax error, a root whose code throws), a strip listing elements shown as placeholders, a banner while
// the surface shows the last text that loaded, and links that open the XAML or the line of code that threw.
const NS = 'xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"';
const SYNTAX = `<UserControl ${NS} Width="400" Height="300">\n  <Grid>\n    <Button Content="OK"\n  </Grid>\n</UserControl>\n`;
const UNKNOWN = `<StackPanel ${NS} Width="400" Height="300">\n  <Button Content="OK"/>\n  <FancyGauge Value="3"/>\n  <TextBlock Text="After"/>\n</StackPanel>\n`;
const GOOD = `<Canvas ${NS} Width="400" Height="300">\n  <Button Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK"/>\n</Canvas>\n`;

let server: RunningServer | undefined;

test.afterEach(async () => {
  await server?.stop();
  server = undefined;
});

function write(name: string, text: string): string {
  const file = join(mkdtempSync(join(tmpdir(), 'designer-problems-')), name);
  writeFileSync(file, text);
  return file;
}

async function open(page: Page, file: string, extra: string[] = []): Promise<void> {
  server = await startServer([...extra, '--file', file]);
  await page.setViewportSize({ width: 1100, height: 700 });
  await page.goto(server.url);
  await expect(page.locator('body')).toHaveAttribute('data-problems', /\d+/);
}

test('a syntax error shows a page with the message and a link to the line', async ({ page }) => {
  const file = write('Broken.xaml', SYNTAX);
  await open(page, file);
  const errorPage = page.locator('#error-page');
  await expect(errorPage).toBeVisible();
  await expect(errorPage).toHaveAttribute('data-kind', 'syntax');
  // the page names the document, says the errors must be resolved, and what kind of problem it is.
  await expect(page.locator('#error-title')).toHaveText('Broken.xaml cannot be shown in the designer');
  await expect(errorPage).toContainText('To prevent possible data loss before loading the designer, the following errors must be resolved:');
  await expect(page.locator('#error-reason')).toHaveText('This XAML has a syntax error');
  // The XAML around the error, the line marked.
  await expect(page.locator('#error-page .error-excerpt .here')).toHaveAttribute('data-line', '4');
  await expect(page.locator('#error-page .error-excerpt .here')).toContainText('</Grid>');
  // The location is the link, not repeated in the message.
  await expect(page.locator('#error-message')).not.toContainText('line 4');
  const link = page.locator('#error-page a.error-location');
  await expect(link).toHaveText('Broken.xaml, line 4, column 3');

  // Standalone, the link opens the XAML view at the line.
  await link.click();
  await expect(page.locator('#source-dialog')).toBeVisible();
  await expect(page.locator('#source-text .source-line.marked')).toHaveAttribute('data-line', '4');
  await expect(page.locator('#source-text .source-line.marked')).toHaveText('  </Grid>');
  await page.locator('#source-dialog header button').click();

  // The page follows the theme: the card is drawn with the chrome colours of light and dark.
  const card = page.locator('#error-page .error-card');
  await expect(card).toHaveCSS('background-color', 'rgb(245, 245, 245)');
  // The page stands in place of the designer: no toolbox, no toolbar (the theme is switched as its menu would).
  await expect(page.locator('#toolbox')).toBeHidden();
  await expect(page.locator('#toolbar')).toBeHidden();
  await page.evaluate(() => (document.documentElement.dataset.theme = 'dark'));
  await expect(card).toHaveCSS('background-color', 'rgb(43, 43, 43)');
  await expect(page.locator('#error-page .error-icon')).toHaveCSS('color', 'rgb(242, 184, 181)');

  // Ignore and Continue says what it costs, then shows the surface with the problem in the strip, until it changes.
  await expect(page.locator('#error-page .error-page-continue')).toContainText('may result in the loss of data');
  await page.click('#error-continue');
  await expect(errorPage).toBeHidden();
  await expect(page.locator('#problems')).toBeVisible();
  await expect(page.locator('body')).not.toHaveAttribute('data-error-page', '');
});

test('elements that cannot be created are listed above the surface and selected from the list', async ({ page }) => {
  const file = write('Unknown.xaml', UNKNOWN);
  await open(page, file);
  await expect(page.locator('#error-page')).toBeHidden();
  await expect(page.locator('#problems')).toBeVisible();
  await expect(page.locator('#problems-summary')).toHaveText('1 element could not be shown');
  await expect(page.locator('#problems-list')).toHaveCount(0);

  await page.click('#problems-toggle');
  const row = page.locator('#problems-list .problem-row');
  await expect(row).toHaveCount(1);
  await expect(row).toHaveAttribute('data-component-id', 'e2');
  await expect(row.locator('.problem-message')).toHaveText("FancyGauge could not be loaded: Cannot create unknown type 'FancyGauge'.");
  await expect(row.locator('a.problems-link')).toHaveText('Unknown.xaml, line 3, column 3');

  // The row selects the placeholder on the surface.
  await row.locator('.problem-message').click();
  await expect(page.locator('#selection-info')).not.toHaveText('No selection');
  await expect(page.locator('#selection-info')).toHaveAttribute('data-bounds', /^0 \d+(\.\d+)? 400 \d+/);
});

// Phase 16r: standalone opens other files too. A problem in a merged dictionary links to that dictionary, whose
// designer opens in a new tab of the same server (as Edit Current does for a template in another file).
test('standalone: a problem in a merged dictionary opens its designer in a new tab', async ({ page }) => {
  const dir = mkdtempSync(join(tmpdir(), 'designer-problems-'));
  const dictionary = join(dir, 'Brushes.xaml');
  writeFileSync(dictionary, `<ResourceDictionary ${NS} xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">\n  <SolidColorBrush x:Key="Accent" Color="NoSuchColor"/>\n</ResourceDictionary>\n`);
  const file = join(dir, 'View.xaml');
  writeFileSync(file, `<Grid ${NS} Width="400" Height="300">\n  <Grid.Resources>\n    <ResourceDictionary>\n      <ResourceDictionary.MergedDictionaries>\n        <ResourceDictionary Source="Brushes.xaml"/>\n      </ResourceDictionary.MergedDictionaries>\n    </ResourceDictionary>\n  </Grid.Resources>\n  <Button Content="OK" Width="80" Height="24"/>\n</Grid>\n`);
  await open(page, file);
  // The problem is reported in the dictionary, at its line.
  await expect(page.locator('#error-message')).toContainText('Brushes.xaml could not be loaded');
  const link = page.locator('#error-page a.error-location');
  await expect(link).toHaveText(/^Brushes\.xaml, line 2/);
  const [tab] = await Promise.all([page.context().waitForEvent('page'), link.click()]);
  // The dictionary's own designer, in the same server: its problem is in the dictionary.
  await expect(tab.locator('body')).toHaveAttribute('data-document-id', /^\d+$/);
  await expect(tab.locator('body')).toHaveAttribute('data-problems', /^[1-9]/);
  await expect(tab.locator('a.problems-link, a.error-location').first()).toHaveAttribute('data-path', dictionary);
  await tab.close();
});

test('text that does not parse shows a banner over the last version that loaded, until it is fixed', async ({ page }) => {
  const file = write('Typed.xaml', GOOD);
  await open(page, file);
  await expect(page.locator('#stale-banner')).toBeHidden();
  const documentId = Number(await page.locator('body').getAttribute('data-document-id'));

  // What an IDE does while the user types: document/update with the buffer's text, from another connection.
  const ide = await connect(server!);
  await ide.request('document/attach', { documentId });
  await ide.request('document/update', { documentId, text: GOOD.replace('Content="OK"/>', 'Content="OK"') });
  await expect(page.locator('#stale-banner')).toBeVisible();
  await expect(page.locator('#stale-banner')).toContainText('The XAML has errors');
  await expect(page.locator('#stale-banner a.problems-link')).toHaveText(/^Typed\.xaml, line 3/);
  // The surface still shows the document: no page.
  await expect(page.locator('#error-page')).toBeHidden();
  // An edit on the surface is refused while the XAML does not parse, and the status line says why.
  const overlay = (await page.locator('#overlay').boundingBox())!;
  await page.mouse.click(overlay.x + 60, overlay.y + 32);
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e1');
  await page.keyboard.press('ArrowRight');
  await expect(page.locator('#status')).toHaveAttribute('data-state', 'error');
  await expect(page.locator('#status')).toContainText('The XAML has errors');

  await ide.request('document/update', { documentId, text: GOOD.replace('OK', 'Fixed') });
  await expect(page.locator('#stale-banner')).toBeHidden();
  await expect(page.locator('body')).toHaveAttribute('data-problems', '0');
  // Once it parses, the refusal is no longer shown.
  await expect(page.locator('#status')).toHaveAttribute('data-state', 'initialized');
  ide.close();
});

test('the panel pages of a XAML file that does not parse at open wait for it, then fill in', async ({ page }) => {
  // the IDE's tool windows (panel pages) of a document without an editor showed an error naming the
  // document's id, and kept it after the XAML was fixed. They say why they are empty, and fill in once it parses.
  const file = write('Broken.xaml', SYNTAX);
  await open(page, file);
  await expect(page.locator('#error-page')).toBeVisible();
  const documentId = Number(await page.locator('body').getAttribute('data-document-id'));
  const panel = async (kind: string): Promise<Page> => {
    const url = new URL(server!.url);
    url.searchParams.delete('file');
    url.searchParams.set('panel', kind);
    url.searchParams.set('document', String(documentId));
    const panelPage = await page.context().newPage();
    await panelPage.setViewportSize({ width: 240, height: 500 });
    await panelPage.goto(url.toString());
    await expect(panelPage.locator('body')).toHaveAttribute('data-panel', kind);
    return panelPage;
  };
  const outline = await panel('outline');
  const toolbox = await panel('toolbox');
  for (const panelPage of [outline, toolbox]) {
    await expect(panelPage.locator('#panel-note')).toHaveText('The XAML has errors: this panel shows the document once they are fixed.');
    await expect(panelPage.locator('#status')).not.toHaveAttribute('data-state', 'error');
    // Wrapped in a narrow tool window, not cut off.
    const note = (await panelPage.locator('#panel-note').boundingBox())!;
    expect(note.width).toBeLessThanOrEqual(240);
    expect(note.height).toBeGreaterThan(20);
  }
  await expect(outline.locator('#outline')).toBeHidden();
  await expect(toolbox.locator('#toolbox')).toBeHidden();

  // The IDE's buffer still has the error: the panels keep waiting.
  const ide = await connect(server!);
  await ide.request('document/attach', { documentId });
  await ide.request('document/update', { documentId, text: SYNTAX.replace('Content="OK"', 'Content="Still"') });
  await expect(page.locator('#error-page')).toBeVisible();
  await expect(outline.locator('#panel-note')).toBeVisible();

  // Fixed in the IDE: the designer shows the view, and the panels the document.
  await ide.request('document/update', { documentId, text: SYNTAX.replace('Content="OK"\n', 'Content="OK"/>\n') });
  await expect(page.locator('#error-page')).toBeHidden();
  await expect(outline.locator('#panel-note')).toHaveCount(0);
  await expect(outline.locator('#outline-tree')).toHaveAttribute('data-nodes', '3');
  await expect(outline.locator('#status')).toHaveAttribute('data-state', 'initialized');
  await expect(toolbox.locator('#panel-note')).toHaveCount(0);
  await expect(toolbox.locator('#toolbox .toolbox-item').first()).toBeVisible();
  // And edit it: a row of the outline selects the button in the designer.
  await outline.locator('.outline-row[data-id="e2"]').click();
  await expect(page.locator('#surface')).toHaveAttribute('data-selection', 'e2');
  ide.close();
});

test.describe('code that throws', () => {
  const repo = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
  const projectDir = join(repo, 'artifacts', 'test-projects', `e2e-problems-${process.pid}`);
  const project = join(projectDir, 'CustomControls.csproj');
  const view = join(projectDir, 'RootView.xaml');
  // The line of the throw statement in Thrower.cs.
  const throwLine = 9;

  test.beforeAll(() => {
    rmSync(projectDir, { recursive: true, force: true });
    mkdirSync(projectDir, { recursive: true });
    cpSync(join(repo, 'samples', 'CustomControls'), projectDir, { recursive: true, filter: src => !/[\\/](bin|obj)$/.test(src) });
    writeFileSync(join(projectDir, 'Thrower.cs'), [
      'namespace CustomControls;',
      '',
      '/// <summary>Fails on purpose.</summary>',
      'public class Thrower : System.Windows.Controls.Control',
      '{',
      '    /// <summary>Throws.</summary>',
      '    public Thrower()',
      '    {',
      '        throw new System.InvalidOperationException("The connection string \'Orders\' is missing.");',
      '    }',
      '}',
      '',
    ].join('\n'));
    writeFileSync(view, `<c:Thrower ${NS}\n           xmlns:c="clr-namespace:CustomControls;assembly=CustomControls" Width="400" Height="300"/>\n`);
    execFileSync('dotnet', ['build', project, '-c', 'Debug', '-nologo', '-v:q'], { stdio: 'inherit' });
  });

  test.afterAll(() => {
    rmSync(projectDir, { recursive: true, force: true });
  });

  // Phase 16p: Visual Studio's "Disable project code" on the artboard menu: the project's controls become placeholders
  // with their name and none of their code runs; the strip's Reload link reloads the designer.
  test('disabling project code shows a throwing project control as a placeholder', async ({ page }) => {
    test.setTimeout(120_000);
    const child = join(projectDir, 'ChildView.xaml');
    writeFileSync(child, `<StackPanel ${NS} xmlns:c="clr-namespace:CustomControls;assembly=CustomControls" Width="400" Height="300">\n  <c:Thrower/>\n</StackPanel>\n`);
    server = await startServer(['--project', project, '--file', child]);
    await page.setViewportSize({ width: 1100, height: 700 });
    await page.goto(server.url);
    await expect(page.locator('#problems')).toBeVisible({ timeout: 60_000 });
    await page.click('#problems-toggle');
    await expect(page.locator('#problems-list')).toContainText("The connection string 'Orders' is missing.");

    await page.click('#tb-artboard');
    const item = page.locator('.context-menu-item[data-command="project-code"]');
    await expect(item).toHaveAttribute('aria-checked', 'false');
    await item.click();
    await expect(page.locator('#tb-artboard')).toHaveAttribute('data-project-code', 'disabled', { timeout: 60_000 });
    await expect(page.locator('#problems-list')).toContainText('Project code is disabled');
    await expect(page.locator('#problems-list')).not.toContainText("The connection string 'Orders' is missing.");
    await expect(page.locator('#problems-list li[data-code="element-load"]')).toContainText('Thrower');

    // Enabled again: the code runs (and throws) again. The strip's Reload link reloads the designer.
    await page.click('#tb-artboard');
    await expect(item).toHaveAttribute('aria-checked', 'true');
    await item.click();
    await expect(page.locator('#tb-artboard')).toHaveAttribute('data-project-code', 'enabled', { timeout: 60_000 });
    await expect(page.locator('#problems-list')).toContainText("The connection string 'Orders' is missing.");
    await page.click('#problems-reload');
    await expect(page.locator('body')).not.toHaveAttribute('data-reloading', 'true', { timeout: 60_000 });
    await expect(page.locator('#problems-list')).toContainText("The connection string 'Orders' is missing.");
  });

  test('a root whose constructor throws shows the exception and links to the line of code, in the IDE', async ({ page }) => {
    test.setTimeout(120_000);
    server = await startServer(['--project', project]);
    const messages = await openInIde(page, server, view);
    await expect(page.locator('#error-page')).toBeVisible({ timeout: 60_000 });
    await expect(page.locator('#error-page')).toHaveAttribute('data-kind', 'code');
    await expect(page.locator('#error-reason')).toHaveText("A control's code threw an exception");
    await expect(page.locator('#error-message')).toHaveText("The connection string 'Orders' is missing.");
    await expect(page.locator('#error-page .error-exception-type')).toHaveText('System.InvalidOperationException');
    const frame = page.locator('#error-page .error-frame a.frame-link');
    await expect(frame).toHaveText(`Thrower constructor — Thrower.cs, line ${throwLine}`);

    // The stack is folded; the user's frame stands out.
    await expect(page.locator('#error-page .error-frames')).toBeHidden();
    await page.click('#error-page .error-stack summary');
    await expect(page.locator('#error-page .error-frames li.user').first()).toContainText('CustomControls.Thrower..ctor');

    // In an IDE the links ask the host to open the file at the line.
    await frame.click();
    await page.locator('#error-page a.error-location').click();
    const sent = await messages();
    expect(sent).toContainEqual({ type: 'reveal', path: join(projectDir, 'Thrower.cs'), line: throwLine, column: 9 });
    expect(sent).toContainEqual({ type: 'reveal', path: view, line: 1, column: 1 });
  });
});

// The client as a VS Code webview page (as idehost.spec.ts does); returns the messages it sent to the host.
async function openInIde(page: Page, running: RunningServer, file: string): Promise<() => Promise<unknown[]>> {
  const token = new URL(running.url).searchParams.get('token')!;
  const config = { url: `ws://127.0.0.1:${running.port}`, token, host: 'vscode', file };
  await page.addInitScript(json => {
    const messages: unknown[] = [];
    (window as unknown as { hostMessages: unknown[] }).hostMessages = messages;
    (window as unknown as { acquireVsCodeApi: () => unknown }).acquireVsCodeApi = () => ({ postMessage: (m: unknown) => messages.push(m) });
    document.addEventListener('readystatechange', () => {
      if (document.readyState !== 'interactive') return;
      const element = document.createElement('script');
      element.type = 'application/json';
      element.id = 'designer-host';
      element.textContent = json;
      document.head.append(element);
    });
  }, JSON.stringify(config));
  await page.setViewportSize({ width: 1100, height: 700 });
  await page.goto(`http://127.0.0.1:${running.port}/`);
  return () => page.evaluate(() => (window as unknown as { hostMessages: unknown[] }).hostMessages);
}

// A second protocol connection (what an IDE's text sync uses).
async function connect(running: RunningServer): Promise<{ request(method: string, params: unknown): Promise<unknown>; close(): void }> {
  const token = new URL(running.url).searchParams.get('token')!;
  const socket = new WebSocket(`ws://127.0.0.1:${running.port}/ws?token=${encodeURIComponent(token)}`);
  await new Promise((ok, fail) => {
    socket.onopen = ok;
    socket.onerror = fail;
  });
  let next = 1;
  const pending = new Map<number, (value: unknown) => void>();
  socket.onmessage = event => {
    if (typeof event.data !== 'string') return;
    const message = JSON.parse(event.data) as { id?: number; result?: unknown; error?: unknown };
    if (message.id !== undefined) pending.get(message.id)?.(message.error ? Promise.reject(new Error(JSON.stringify(message.error))) : message.result);
  };
  const request = (method: string, params: unknown): Promise<unknown> => new Promise(done => {
    const id = next++;
    pending.set(id, done);
    socket.send(JSON.stringify({ jsonrpc: '2.0', id, method, params }));
  });
  await request('session/initialize', { protocolVersion: 1, dpr: 1, theme: 'light', host: 'standalone' });
  return { request, close: () => socket.close() };
}
