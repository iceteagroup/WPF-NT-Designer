// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

// Drives the designer page inside Visual Studio (Phase 15d): Visual Studio is started with
// WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9333, and this connects to its WebView2 over CDP.
// Rider works the same with ide.browser.jcef.debug.port=9334 and CDP_PORT=9334.
// Usage: node drive.mjs <step> where step is one of: nudge, save, undo, selectButton, content.
import { chromium } from '@playwright/test';

const step = process.argv[2];
const browser = await chromium.connectOverCDP(`http://127.0.0.1:${process.env.CDP_PORT ?? '9333'}`);
const pages = browser.contexts().flatMap(c => c.pages());
async function page(title) {
  for (const p of pages) if ((await p.title()) === title) return p;
  throw new Error(`No ${title} page among: ${(await Promise.all(pages.map(p => p.title()))).join(', ')}`);
}

const designer = await page('Designer');
const overlay = await designer.locator('#overlay').boundingBox();
const at = (x, y) => [overlay.x + x, overlay.y + y];
const result = {};
switch (step) {
  case 'nudge': {
    // Select the box (20,20 100x60) and nudge it one unit right: a designer edit.
    await designer.mouse.click(...at(60, 50));
    await designer.locator('#surface[data-selection="e1"]').waitFor();
    await designer.keyboard.press('ArrowRight');
    await designer.waitForTimeout(800);
    result.selection = await designer.locator('#surface').getAttribute('data-selection');
    result.info = await designer.locator('#selection-info').textContent();
    break;
  }
  case 'save':
  case 'undo':
    // Ctrl+S / Ctrl+Z in the designer: WebView2 keeps the keys, the client sends them to Visual Studio as commands.
    await designer.locator('#overlay').focus().catch(() => {});
    await designer.keyboard.press(step === 'save' ? 'Control+S' : 'Control+Z');
    await designer.waitForTimeout(1500);
    result.info = await designer.locator('#selection-info').textContent();
    break;
  case 'selectButton':
    await designer.mouse.click(...at(60, 112));
    await designer.locator('#surface[data-selection="e2"]').waitFor();
    await designer.waitForTimeout(800);
    // fall through to read the Properties tool window
  case 'content': {
    const properties = await page('Properties');
    result.target = await properties.locator('#prop-target').textContent();
    result.content = await properties.locator('.prop-row[data-name="Content"] input').inputValue().catch(e => `(${e.message.split('\n')[0]})`);
    break;
  }
  case 'source':
    // The toolbar's XAML button: Visual Studio opens the text editor on the same buffer.
    await designer.locator('#tb-source').click();
    await designer.waitForTimeout(1500);
    result.clicked = 'tb-source';
    break;
  case 'theme': {
    // The theme the designer page and the tool windows use now, and their chrome background.
    for (const title of ['Designer', 'Properties']) {
      const p = await page(title);
      result[title] = await p.evaluate(() => ({
        theme: document.documentElement.dataset.theme ?? null,
        background: getComputedStyle(document.body).backgroundColor,
      }));
    }

    break;
  }
  case 'shot':
    await designer.screenshot({ path: process.argv[3] });
    result.shot = process.argv[3];
    break;
  default:
    throw new Error(`Unknown step ${step}`);
}

console.log(JSON.stringify(result));
await browser.close().catch(() => {});
