// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { HostKind, ThemeKind } from '../../protocol-ts/src/protocol';

/**
 * How an IDE host starts the client (Phase 10): the page it builds carries this as JSON in
 * `<script type="application/json" id="designer-host">`, so no inline script is needed under the webview's content
 * security policy. Standalone mode has none and reads the token and file from the URL.
 */
export interface HostConfig {
  /** The server's WebSocket origin as the webview reaches it, for example `ws://127.0.0.1:5123`. */
  url: string;
  token: string;
  host: HostKind;
  /** The document to open (designer page). */
  file?: string;
  /** A template of the file to edit right away (its key; Phase 15h). */
  template?: string;
  /** The panel to show (panel page) and the document it attaches to. */
  panel?: string;
  document?: number;
  /** `pointer`: the host's web view keeps the browser's drags, so the pointer does them (pointerdrag.ts). */
  drags?: 'pointer';
}

/** Messages the client sends to its host (VS Code: `postMessage` to the extension). */
export type HostMessage =
  | { type: 'opened'; documentId: number; path: string }
  | { type: 'attached'; documentId: number; panel: string }
  | { type: 'error'; message: string }
  /** Undo, redo, save, View Code or F4 (properties) pressed in the designer, for hosts whose webview does not pass these keys to the IDE. */
  | { type: 'command'; name: 'undo' | 'redo' | 'save' | 'showSource' | 'properties' | 'toggleToolbox' | 'toggleOutline' | 'toggleProperties' }
  /** Open a file at a location (Phase 9f): the XAML of a problem, or the line of the user's code that threw. */
  | { type: 'reveal'; path: string; line?: number; column?: number }
  /**
   * Open the code-behind at a location (Phase 16q): a handler just created or picked, or View Code (F7). Hosts show
   * it in the IDE's code editor (VS Code `showTextDocument`, Visual Studio `OpenDocument` and `NavigateTo`, Rider
   * `OpenFileDescriptor`); line and column are 1-based.
   */
  | { type: 'openCode'; path: string; line: number; column: number }
  /**
   * A toolbox item started an HTML drag in a panel page, for hosts whose browsers do not pass drags between views
   * (Rider's JCEF): the host follows the pointer and calls `designerHostApi.dropTool` on the designer under it.
   */
  | { type: 'toolboxDrag'; itemId: string }
  /**
   * A toolbox item's HTML drag ended at a point of the screen (VS Code, whose webviews do not pass drags to each other):
   * the host posts the same message to its designer pages, and the page the drag ended over drops the item there.
   */
  | { type: 'toolboxDrop'; itemId: string; screenX: number; screenY: number }
  /** Choose Toolbox Items opened (Phase 16o), with the number of controls it lists (hosts' tests watch for it). */
  | { type: 'chooseItemsOpened'; count: number }
  /**
   * Edit Template > Edit Current found the control's template in another file (App.xaml or a resource dictionary;
   * Phase 15h): the host opens its designer for that file with `template` set to the key, as Visual Studio does.
   */
  | { type: 'openDesigner'; path: string; templateKey: string }
  /**
   * The designer painted its first full frame (Phase 16i), decoded in the frame worker or, when the page may not start
   * workers, on the main thread. Hosts may ignore it; their tests use it to check the page's policy allows the worker.
   */
  | { type: 'framePainted'; documentId: number; decoder: 'worker' | 'main' };

/** A place in a code file (1-based line and column), as `code/locate` and `event/create` return it. */
export interface CodeLocation {
  path: string;
  line: number;
  column?: number;
}

/** Where the code-behind opens for a handler `event/create` created or found (Phase 16q). */
export function handlerLocation(result: { codePath: string; line: number; column?: number }): CodeLocation {
  return { path: result.codePath, line: result.line, ...(result.column !== undefined ? { column: result.column } : {}) };
}

/** The `openCode` message for a location (Phase 16q); a missing column is the line's start. */
export function openCodeMessage(location: CodeLocation): HostMessage {
  return { type: 'openCode', path: location.path, line: location.line, column: location.column ?? 1 };
}

/**
 * Asks the IDE host to open code at a location (Phase 16q): after a handler is created or picked, View Code (F7), and
 * for later phases a double-click's default handler. Standalone pages show the file themselves (`code.ts`).
 */
export function openCode(location: CodeLocation): void {
  postToHost(openCodeMessage(location));
}

export function readHostConfig(doc: Document = document): HostConfig | undefined {
  const element = doc.getElementById('designer-host');
  if (!element?.textContent) return undefined;
  const value = JSON.parse(element.textContent) as Partial<HostConfig>;
  if (typeof value.url !== 'string' || typeof value.token !== 'string' || typeof value.host !== 'string') {
    throw new Error('The host configuration needs url, token and host.');
  }

  return value as HostConfig;
}

/** Whether the IDE owns undo, redo and save (every host but standalone): the client leaves those keys to it. */
export function ideOwnsHistory(host: HostKind): boolean {
  return host !== 'standalone';
}

/**
 * Whether the host's webview passes unhandled keys to the IDE's keybindings (VS Code does). In Visual Studio
 * (WebView2) and Rider (JCEF) the client sends `command` messages for undo, redo and save instead.
 */
export function hostReceivesKeys(host: HostKind): boolean {
  return host === 'vscode';
}

/**
 * Whether an HTML drag reaches another view of the host (WebView2 passes it through the OS). In Rider each JCEF
 * browser keeps its drags, so the panel page reports `toolboxDrag` and the host does the drop. VS Code never gives a
 * webview's drag to another webview: the toolbox page reports `toolboxDrop` where the drag ended (`hostDropsAtScreenPoint`).
 */
export function hostPassesDrags(host: HostKind): boolean {
  return host !== 'rider' && host !== 'vscode';
}

/** Whether the host carries a toolbox drop to its designer pages as the screen point where the drag ended (VS Code). */
export function hostDropsAtScreenPoint(host: HostKind): boolean {
  return host === 'vscode';
}

const HOST_KINDS: readonly HostKind[] = ['vs', 'vscode', 'rider', 'standalone'];
const THEME_KINDS: readonly ThemeKind[] = ['light', 'dark', 'highContrast'];

/**
 * The IDE theme's own colours (Phase 16j): Visual Studio's environment colours, Rider's look and feel, VS Code's
 * `--vscode-*` variables. The client lays them over its base tokens (theme.ts, `hostColorTokens`), keeping contrast.
 * Values are CSS colours (`#rgb`, `#rrggbb`, `#rrggbbaa`, `rgb()`, `rgba()`); others are ignored.
 */
export interface HostColors {
  /** The tool window (or editor) background. */
  background?: string;
  /** The text on it. */
  foreground?: string;
  /** The theme's accent: selection glyphs and links. */
  accent?: string;
  /** A selected row's background and text. */
  selectionBackground?: string;
  selectionForeground?: string;
  /** Borders between the chrome's parts. */
  border?: string;
}

export const HOST_COLOR_NAMES: readonly (keyof HostColors)[] = ['background', 'foreground', 'accent', 'selectionBackground', 'selectionForeground', 'border'];

/** The host colours in a value from the host (JSON of the URL, or `designerHostApi.setTheme`); undefined when none. */
export function parseHostColors(value: unknown): HostColors | undefined {
  if (typeof value === 'string') {
    try {
      value = JSON.parse(value);
    } catch {
      return undefined;
    }
  }

  if (typeof value !== 'object' || value === null) return undefined;
  const colors: HostColors = {};
  for (const name of HOST_COLOR_NAMES) {
    const color = (value as Record<string, unknown>)[name];
    if (typeof color === 'string' && color.length > 0 && color.length <= 64) colors[name] = color.trim();
  }

  return Object.keys(colors).length > 0 ? colors : undefined;
}

/**
 * Hosts that load the client from the server (Rider) name themselves and their theme in the page URL:
 * `?token=…&host=rider&theme=dark`, with the theme's colours as JSON in `colors` (Phase 16j). Unknown values are
 * ignored. `drags=pointer` is `HostConfig.drags`.
 */
export function hostFromQuery(query: URLSearchParams): { host: HostKind; theme?: ThemeKind; colors?: HostColors; drags?: 'pointer' } {
  const host = query.get('host');
  const theme = query.get('theme');
  const colors = parseHostColors(query.get('colors'));
  return {
    host: HOST_KINDS.includes(host as HostKind) ? (host as HostKind) : 'standalone',
    ...(THEME_KINDS.includes(theme as ThemeKind) ? { theme: theme as ThemeKind } : {}),
    ...(colors ? { colors } : {}),
    ...(query.get('drags') === 'pointer' ? { drags: 'pointer' } : {}),
  };
}

interface VsCodeApi {
  postMessage(message: unknown): void;
}

/** What other hosts (Rider's JCEF) use: they install `designerHostBridge` and drain `designerHostQueue`. */
interface HostGlobals {
  acquireVsCodeApi?: () => VsCodeApi;
  /** WebView2 (Visual Studio): `chrome.webview.postMessage` reaches the host's WebMessageReceived. */
  chrome?: { webview?: { postMessage(message: unknown): void; addEventListener?(type: 'message', listener: (e: { data: unknown }) => void): void } };
  designerHostBridge?: (message: HostMessage) => void;
  designerHostQueue?: HostMessage[];
  designerHostApi?: { setTheme(theme: ThemeKind, colors?: HostColors | string): void; dropTool(itemId: string, x: number, y: number): boolean; enterTemplate(key: string): void; chooseToolboxItems(): void; runCommand(command: string): void };
}

const globals = globalThis as HostGlobals;
let vscodeApi: VsCodeApi | null | undefined;

/**
 * Sends a message to the host. In VS Code through `acquireVsCodeApi`; in WebView2 (Visual Studio) through
 * `chrome.webview.postMessage`; elsewhere (Rider) through `designerHostBridge` when the host installed it, else into
 * `designerHostQueue`, which the host drains when it installs the bridge.
 */
export function postToHost(message: HostMessage): void {
  if (vscodeApi === undefined) vscodeApi = globals.acquireVsCodeApi?.() ?? null;
  if (vscodeApi) {
    vscodeApi.postMessage(message);
  } else if (globals.chrome?.webview) {
    globals.chrome.webview.postMessage(message);
  } else if (globals.designerHostBridge) {
    globals.designerHostBridge(message);
  } else {
    (globals.designerHostQueue ??= []).push(message);
  }
}

let hostTheme: ThemeKind | undefined;
let hostColors: HostColors | undefined;
const themeListeners: (() => void)[] = [];

/** The theme the host passed (URL or `designerHostApi.setTheme`), if any. */
export function currentHostTheme(): ThemeKind | undefined {
  return hostTheme;
}

/** The theme's colours the host passed with it (Phase 16j), if any. */
export function currentHostColors(): HostColors | undefined {
  return hostColors;
}

/**
 * Sets the host's theme and its colours; hosts call `window.designerHostApi.setTheme(kind, colors)` when the IDE theme
 * changes (a theme without colours clears the earlier ones).
 */
export function setHostTheme(theme: ThemeKind | undefined, colors?: HostColors): void {
  hostTheme = theme;
  hostColors = colors;
  for (const l of themeListeners) l();
}

export function onHostThemeChanged(listener: () => void): void {
  themeListeners.push(listener);
}

type ToolDropListener = (itemId: string, x: number, y: number) => boolean;
let templateListener: ((key: string) => void) | undefined;

/**
 * Handles a host's request to edit one of this document's templates (Phase 15h): its designer was already open when
 * another designer's Edit Current found the template here. Rider calls `designerHostApi.enterTemplate(key)`; VS Code
 * and WebView2 post `{ type: 'enterTemplate', templateKey }`.
 */
export function onHostEnterTemplate(listener: (key: string) => void): void {
  templateListener = listener;
}

let chooseListener: (() => void) | undefined;

/**
 * Handles a host's request to open Choose Toolbox Items (Phase 16o), from a menu of the IDE's toolbox tool window:
 * VS Code and WebView2 post `{ type: 'chooseToolboxItems' }`; Rider calls `designerHostApi.chooseToolboxItems()`.
 */
export function onHostChooseToolboxItems(listener: () => void): void {
  chooseListener = listener;
}

let commandListener: ((command: string) => void) | undefined;

/**
 * The IDE's own commands for the designer (Visual Studio's Layout toolbar and Format menu): the host calls
 * `designerHostApi.runCommand(command)` with a command of the surface's context menu (`align:left`, `size:width`,
 * `order:front`, ...).
 */
export function onHostCommand(listener: (command: string) => void): void {
  commandListener = listener;
}

/** The surface commands the IDE may run (HOST_COMMANDS): alignment, same size and order. */
export const HOST_COMMANDS: readonly string[] = [
  'align:left', 'align:center', 'align:right', 'align:top', 'align:middle', 'align:bottom',
  'size:width', 'size:height', 'size:both',
  'order:front', 'order:forward', 'order:backward', 'order:back',
];

type ScreenDropListener = (itemId: string, screenX: number, screenY: number) => void;
let screenDropListener: ScreenDropListener | undefined;

/**
 * Handles a toolbox drag that ended at a point of the screen (VS Code posts `{ type: 'toolboxDrop', itemId, screenX,
 * screenY }` to every designer page it shows): the page drops the item when the point is on its surface.
 */
export function onHostToolScreenDrop(listener: ScreenDropListener): void {
  screenDropListener = listener;
}

function hostMessage(data: unknown): void {
  const m = data as { type?: unknown; templateKey?: unknown; itemId?: unknown; screenX?: unknown; screenY?: unknown } | null;
  if (m?.type === 'enterTemplate' && typeof m.templateKey === 'string') templateListener?.(m.templateKey);
  if (m?.type === 'chooseToolboxItems') chooseListener?.();
  if (m?.type === 'toolboxDrop' && typeof m.itemId === 'string' && typeof m.screenX === 'number' && Number.isFinite(m.screenX) && typeof m.screenY === 'number' && Number.isFinite(m.screenY)) {
    screenDropListener?.(m.itemId, m.screenX, m.screenY);
  }
}

if (typeof window !== 'undefined') {
  window.addEventListener('message', e => hostMessage(e.data));
  globals.chrome?.webview?.addEventListener?.('message', e => hostMessage(e.data));
}
let toolDropListener: ToolDropListener | undefined;

/**
 * Handles `designerHostApi.dropTool(itemId, x, y)`: the host drops a toolbox item at a point of the page (CSS
 * pixels from the viewport's top left). The listener returns whether the point was on the surface.
 */
export function onHostToolDrop(listener: ToolDropListener): void {
  toolDropListener = listener;
}

globals.designerHostApi = {
  setTheme: (theme, colors) => {
    if (THEME_KINDS.includes(theme)) setHostTheme(theme, parseHostColors(colors));
  },
  dropTool: (itemId, x, y) =>
    typeof itemId === 'string' && Number.isFinite(x) && Number.isFinite(y) && (toolDropListener?.(itemId, x, y) ?? false),
  enterTemplate: key => hostMessage({ type: 'enterTemplate', templateKey: key }),
  chooseToolboxItems: () => hostMessage({ type: 'chooseToolboxItems' }),
  runCommand: command => {
    if (typeof command === 'string' && HOST_COMMANDS.includes(command)) commandListener?.(command);
  },
};

/** The theme a VS Code webview shows, from the classes VS Code puts on the body; undefined elsewhere. */
export function vscodeTheme(body: HTMLElement | null = document.body): 'light' | 'dark' | 'highContrast' | undefined {
  const classes = body?.classList;
  if (!classes) return undefined;
  if (classes.contains('vscode-high-contrast') || classes.contains('vscode-high-contrast-light')) return 'highContrast';
  if (classes.contains('vscode-dark')) return 'dark';
  if (classes.contains('vscode-light')) return 'light';
  return undefined;
}

/**
 * VS Code's own colours for the designer (Phase 16j), from the `--vscode-*` variables VS Code sets on a webview's root
 * element: the editor's background and text, the focus border as the accent, the list selection and the panel border.
 * Undefined outside VS Code (no editor background).
 */
export function vscodeColors(style: Pick<CSSStyleDeclaration, 'getPropertyValue'>): HostColors | undefined {
  const read = (name: string): string | undefined => style.getPropertyValue(`--vscode-${name}`).trim() || undefined;
  if (!read('editor-background')) return undefined;
  return parseHostColors({
    background: read('editor-background'),
    foreground: read('editor-foreground') ?? read('foreground'),
    accent: read('focusBorder'),
    selectionBackground: read('list-activeSelectionBackground'),
    selectionForeground: read('list-activeSelectionForeground'),
    border: read('panel-border') ?? read('widget-border'),
  });
}
