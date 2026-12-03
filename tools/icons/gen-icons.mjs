// The icons of the WinForms NT and WPF NT designers (D-NNN): original artwork, simple geometry written here. Nothing is
// copied from any IDE's assets. The same file is in both repositories; PRODUCT picks the designer.
//
//   node tools/icons/gen-icons.mjs            # writes the SVGs and renders the PNGs (Playwright's Chromium)
//   node tools/icons/gen-icons.mjs --svg-only # only the SVGs
//
// WinForms NT = blue, a form window; WPF NT = orange, XAML angle brackets around a diamond. Every pair differs by shape
// as well as colour, so the two stay apart in monochrome (VS Code's activity bar) and for colour-blind users.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createRequire } from 'node:module';

const PRODUCT_KEY = fs.existsSync(new URL('../../WinFormsNT.Designer.slnx', import.meta.url)) ? 'wf' : 'wpf';
const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');

export const PRODUCT = {
  wf: { name: 'WinForms NT', light: '#1F5FBF', dark: '#6FA8FF', tileTop: '#3A7AE0', tileBottom: '#1A4FA8', tileTopDark: '#4D8BF0', tileBottomDark: '#2460C4' },
  wpf: { name: 'WPF NT', light: '#B35400', dark: '#FFA552', tileTop: '#D46E12', tileBottom: '#A84A00', tileTopDark: '#E8822A', tileBottomDark: '#BA5A08' },
};
// Neutral (outline) colour per editor and theme; the product colour is the only accent.
const NEUTRAL = {
  vscode: { light: '#424242', dark: '#C5C5C5' },
  vs: { light: '#424242', dark: '#E8E8E8' },
  rider: { light: '#6C707E', dark: '#CED0D6' },
};

// Where each kind of asset goes in this repository.
const OUT = {
  wf: {
    source: 'tools/icons',
    vscode: 'hosts/vscode/media',
    vs: 'hosts/visualstudio/vsix/images',
    rider: 'hosts/rider/src/main/resources',
  },
  wpf: {
    source: 'tools/icons',
    vscode: 'hosts/vscode/media',
    vs: 'hosts/visualstudio/WpfNT.Designer.VisualStudio/Resources',
    rider: 'hosts/rider/src/rider/main/resources',
  },
}[PRODUCT_KEY];

const written = [];
function write(rel, text) {
  const full = path.join(ROOT, rel);
  fs.mkdirSync(path.dirname(full), { recursive: true });
  fs.writeFileSync(full, text.trim() + '\n');
  written.push(rel);
}
const svg = (w, h, vb, body) => `<svg xmlns="http://www.w3.org/2000/svg" width="${w}" height="${h}" viewBox="${vb}">${body}</svg>`;

// ---------------------------------------------------------------- 16 px marks
const wfMark = (c, n) =>
  `<rect x="1" y="2" width="14" height="3" fill="${c}"/>` +
  `<path d="M1.5 4.5v9h13v-9" fill="none" stroke="${c}"/>` +
  `<rect x="3" y="7" width="5" height="1" fill="${n}"/>` +
  `<rect x="3" y="9" width="3" height="1" fill="${n}"/>` +
  `<rect x="9" y="10" width="4" height="2" fill="${c}"/>`;
const wpfMark = (c) =>
  `<path d="M5 3.5 1.5 8 5 12.5M11 3.5 14.5 8 11 12.5" fill="none" stroke="${c}" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/>` +
  `<path d="M8 5.2 10.8 8 8 10.8 5.2 8Z" fill="${c}"/>`;
const mark = (c, n) => (PRODUCT_KEY === 'wf' ? wfMark(c, n) : wpfMark(c));

// Badges in the bottom-right 7x7 cell: a square with a window cut-out (WinForms NT), a diamond (WPF NT).
const wfBadge = (c, hole = '#FFFFFF') => `<rect x="9" y="9" width="7" height="7" fill="${c}"/>` + (hole === 'none' ? '' : `<rect x="10" y="12" width="5" height="3" fill="${hole}"/>`);
const wpfBadge = (c) => `<path d="M12.5 8.6 16 12.5 12.5 16.4 9 12.5Z" fill="${c}"/>`;
const badge = (c, hole) => (PRODUCT_KEY === 'wf' ? wfBadge(c, hole) : wpfBadge(c));

// ---------------------------------------------------------------- tool-window glyphs (bottom-right cell kept free)
const TOOL = {
  toolbox: (n) => `<path d="M5.5 4.5v-2h5v2M8 13.5H1.5v-9h13V8M1.5 8.5H8" fill="none" stroke="${n}"/>`,
  properties: (n) =>
    `<rect x="1" y="2" width="3" height="3" fill="${n}"/><rect x="1" y="6" width="3" height="3" fill="${n}"/><rect x="1" y="10" width="3" height="3" fill="${n}"/>` +
    `<path d="M5.5 3.5h9M5.5 7.5h9M5.5 11.5H8" fill="none" stroke="${n}"/>`,
  outline: (n) =>
    `<rect x="1" y="1" width="5" height="3" fill="${n}"/><path d="M3.5 4v8.5H7M3.5 7.5H8" fill="none" stroke="${n}"/>` +
    `<rect x="8.5" y="6.5" width="5" height="2" fill="none" stroke="${n}"/><rect x="7.5" y="11.5" width="1" height="2" fill="${n}"/>`,
  data: (n) =>
    `<ellipse cx="5" cy="3.5" rx="3.5" ry="1.5" fill="none" stroke="${n}"/><path d="M1.5 3.5v8.5c0 .8 1.6 1.5 3.5 1.5s3.5-.7 3.5-1.5V3.5M1.5 7.8c0 .8 1.6 1.5 3.5 1.5s3.5-.7 3.5-1.5" fill="none" stroke="${n}"/>`,
  // Resources: a swatch card and a brush stroke (styles, brushes, templates).
  resources: (n) =>
    `<rect x="1.5" y="1.5" width="6" height="6" fill="none" stroke="${n}"/><rect x="3" y="3" width="3" height="3" fill="${n}"/>` +
    `<circle cx="11.5" cy="4.5" r="3" fill="none" stroke="${n}"/><path d="M1.5 9.5h6v4h-6z" fill="none" stroke="${n}"/>`,
  designer: (n) =>
    `<path d="M1.5 1.5h5M1.5 1.5v5M1.5 9.5v1" fill="none" stroke="${n}" stroke-dasharray="2 1"/><path d="M4 4l3.2 7.6 1.2-3 3-1.2Z" fill="${n}"/>`,
};
const TOOLS = PRODUCT_KEY === 'wf' ? ['toolbox', 'properties', 'outline'] : ['toolbox', 'properties', 'outline', 'data', 'resources'];

// ---------------------------------------------------------------- file icons
const page = (n) => `<path d="M2.5 1.5h6l3 3v4M2.5 1.5v13H8" fill="none" stroke="${n}"/><path d="M8.5 1.5v3h3" fill="none" stroke="${n}"/>`;
const FILE = PRODUCT_KEY === 'wf' ? {
  form: (c, n) => wfMark(c, n),
  designerCs: (c, n) => page(n) + `<path d="M4 5.5h3M4 7.5h4M4 9.5h3" stroke="${n}"/>` + wfBadge(c),
  resx: (c, n) => page(n) + `<path d="M4 5.5h1M6 5.5h2M4 7.5h1M6 7.5h2M4 9.5h1M6 9.5h1" stroke="${n}"/>` + wfBadge(c),
} : {
  xaml: (c) => wpfMark(c),
  xamlCs: (c, n) => page(n) + `<path d="M4 5.5h3M4 7.5h4M4 9.5h3" stroke="${n}"/>` + wpfBadge(c),
};

// ---------------------------------------------------------------- product tile (128 grid)
const NT = (x, y, h, sw, col) => {
  const w = h * 0.62, g = h * 0.36, t = h * 0.7;
  return `<path d="M${x} ${y + h}V${y}L${x + w} ${y + h}V${y}M${x + w + g} ${y}h${t}M${x + w + g + t / 2} ${y}v${h}" fill="none" stroke="${col}" stroke-width="${sw}" stroke-linejoin="bevel"/>`;
};
function product(dark = false) {
  const p = PRODUCT[PRODUCT_KEY];
  const id = `g${PRODUCT_KEY}${dark ? 'd' : ''}`;
  let s = `<defs><linearGradient id="${id}" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="${dark ? p.tileTopDark : p.tileTop}"/><stop offset="1" stop-color="${dark ? p.tileBottomDark : p.tileBottom}"/></linearGradient></defs>`;
  s += `<rect x="4" y="4" width="120" height="120" rx="26" fill="url(#${id})"/>`;
  if (PRODUCT_KEY === 'wf') {
    s += `<rect x="20" y="24" width="88" height="76" rx="5" fill="#FFFFFF"/>` +
      `<path d="M25 24h78a5 5 0 0 1 5 5v11H20V29a5 5 0 0 1 5-5z" fill="#0E3577"/>` +
      `<rect x="88" y="29" width="13" height="6" rx="1" fill="#FFFFFF" opacity=".85"/>` +
      NT(37, 54, 30, 8, p.light) +
      `<rect x="96" y="88" width="20" height="20" rx="3" fill="#FFFFFF" stroke="#0E3577" stroke-width="4"/>`;
  } else {
    s += `<path d="M34 30 12 64l22 34M94 30l22 34-22 34" fill="none" stroke="#FFFFFF" stroke-width="11" stroke-linecap="round" stroke-linejoin="round"/>` +
      NT(38, 49, 30, 8, '#FFFFFF') +
      `<rect x="96" y="96" width="20" height="20" rx="3" fill="#FFFFFF" stroke="#7A3600" stroke-width="4"/>`;
  }
  return s;
}
const cap = (s) => s[0].toUpperCase() + s.slice(1);

// ---------------------------------------------------------------- emit SVGs
const p = PRODUCT[PRODUCT_KEY];
const png = []; // [svg markup, size, output path]

write(`${OUT.source}/product.svg`, svg(128, 128, '0 0 128 128', product()));
write(`${OUT.source}/product_dark.svg`, svg(128, 128, '0 0 128 128', product(true)));

// VS Code
const act = PRODUCT_KEY === 'wf'
  ? `<rect x="3" y="4" width="18" height="4.5" fill="#000"/><path d="M3.75 8v11.25h16.5V8" fill="none" stroke="#000" stroke-width="1.5"/><rect x="6" y="11" width="7" height="1.5" fill="#000"/><rect x="6" y="14" width="4" height="1.5" fill="#000"/><rect x="13" y="15" width="5" height="2.5" fill="#000"/>`
  : `<path d="M7.5 5.5 2.75 12l4.75 6.5M16.5 5.5l4.75 6.5-4.75 6.5" fill="none" stroke="#000" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/><path d="M12 8.2 15.8 12 12 15.8 8.2 12Z" fill="#000"/>`;
write(`${OUT.vscode}/activitybar.svg`, svg(24, 24, '0 0 24 24', act));
for (const t of TOOLS) {
  write(`${OUT.vscode}/view-${t}.svg`, svg(24, 24, '0 0 16 16', TOOL[t]('#000') + badge('#000', 'none')));
}
for (const theme of ['light', 'dark']) {
  write(`${OUT.vscode}/designer-${theme}.svg`, svg(16, 16, '0 0 16 16', mark(p[theme], NEUTRAL.vscode[theme])));
  write(`${OUT.vscode}/open-designer-${theme}.svg`, svg(16, 16, '0 0 16 16', TOOL.designer(NEUTRAL.vscode[theme]) + badge(p[theme])));
}
png.push([svg(128, 128, '0 0 128 128', product()), 128, `${OUT.vscode}/icon.png`]);

// Visual Studio: the light set only; the extension adds them to the image service as themable images, so Visual
// Studio inverts their lightness on dark themes (as it does for its own image library).
png.push([svg(90, 90, '0 0 128 128', product()), 90, `${OUT.vs}/Icon90.png`]);
png.push([svg(200, 200, '0 0 128 128', product()), 200, `${OUT.vs}/Preview200.png`]);
const vsN = NEUTRAL.vs.light;
for (const t of TOOLS) {
  png.push([svg(32, 32, '0 0 16 16', TOOL[t](vsN) + badge(p.light)), 32, `${OUT.vs}/ToolWindow${cap(t)}32.png`]);
}
png.push([svg(32, 32, '0 0 16 16', badge(p.light)), 32, `${OUT.vs}/Badge32.png`]);

// Rider: 16 px editor and file icons, 13 px tool windows (classic UI) and 20 px (new UI, through the icon mapping).
for (const theme of ['light', 'dark']) {
  const c = p[theme], n = NEUTRAL.rider[theme], sfx = theme === 'dark' ? '_dark' : '';
  write(`${OUT.rider}/META-INF/pluginIcon${sfx}.svg`, svg(40, 40, '0 0 128 128', product(theme === 'dark')));
  write(`${OUT.rider}/icons/designer${sfx}.svg`, svg(16, 16, '0 0 16 16', mark(c, n)));
  write(`${OUT.rider}/icons/openDesigner${sfx}.svg`, svg(16, 16, '0 0 16 16', TOOL.designer(n) + badge(c)));
  for (const t of TOOLS) {
    write(`${OUT.rider}/icons/toolWindow${cap(t)}${sfx}.svg`, svg(13, 13, '0 0 16 16', TOOL[t](n) + badge(c)));
    write(`${OUT.rider}/icons/expui/toolWindow${cap(t)}${sfx}.svg`, svg(20, 20, '-2 -2 20 20', TOOL[t](n) + badge(c)));
  }
  for (const [k, f] of Object.entries(FILE)) {
    write(`${OUT.rider}/icons/file${cap(k)}${sfx}.svg`, svg(16, 16, '0 0 16 16', f(c, n)));
  }
}

console.log(`${written.length} SVG files`);

// ---------------------------------------------------------------- render PNGs
if (!process.argv.includes('--svg-only')) {
  const require = createRequire(import.meta.url);
  let chromium;
  for (const name of ['playwright', '@playwright/test']) {
    try { ({ chromium } = require(name)); break; } catch { /* next */ }
  }
  if (!chromium) {
    throw new Error('Playwright is needed for the PNGs (npm i -g playwright, or run with --svg-only).');
  }
  const browser = await chromium.launch();
  const pageHandle = await browser.newPage({ deviceScaleFactor: 1 });
  for (const [markup, size, rel] of png) {
    await pageHandle.setViewportSize({ width: size, height: size });
    await pageHandle.setContent(`<html><body style="margin:0;background:transparent">${markup.replace('<svg ', `<svg style="display:block;width:${size}px;height:${size}px" `)}</body></html>`);
    const full = path.join(ROOT, rel);
    fs.mkdirSync(path.dirname(full), { recursive: true });
    await pageHandle.screenshot({ path: full, omitBackground: true, clip: { x: 0, y: 0, width: size, height: size } });
  }
  await browser.close();
  console.log(`${png.length} PNG files`);
}
