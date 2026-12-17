// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import {
  PROTOCOL_VERSION,
  TOKEN_QUERY_PARAMETER,
  WEBSOCKET_PATH,
  type DesignerOptions,
  type HostKind,
  type PropertyLocateResult,
  type ToolboxItem,
} from '../../protocol-ts/src/protocol';
import { FrameFlags } from '../../protocol-ts/src/frames';
import { DesignerConnection } from './connection';
import { readOutline } from './outlineread';
import { sameIds } from './commands';
import { ADDITIONAL_TEMPLATE_LABELS, ContextMenu, menuExtensions, parseAdditionalCommand, surfaceMenu } from './contextmenu';
import { ScrollBars } from './scrollbars';
import { askResource } from './resourcedialog';
import { SplitView, XamlPane } from './xamlpane';
import { Editor, type EditingStats, type SelectionGeometry } from './editor';
import { EditorDialog } from './editordialog';
import { frameRoutes } from './frameroutes';
import { GridRails } from './gridrails';
import { OutlinePanel, scopedNodes, templateScope } from './outline';
import { isPanelKind, PanelClient, type PanelKind } from './panels';
import { DataPanel } from './datapanel';
import { ResourcesPanel } from './resourcespanel';
import { handlerLocation, hostDropsAtScreenPoint, hostFromQuery, hostPassesDrags, hostReceivesKeys, ideOwnsHistory, onHostEnterTemplate, onHostToolDrop, onHostToolScreenDrop, openCode, postToHost, readHostConfig, setHostTheme, type CodeLocation, onHostCommand } from './host';
import { showTextDialog, viewCode } from './code';
import { PropertiesPanel } from './properties';
import { ScreenPoints } from './screenpoint';
import { SmartTagPanel } from './smarttag';
import { TabOrderView } from './taborder';
import { Rulers } from './rulers';
import { rethemeEditorSurfaces, setEditorThemeSource } from './streamedsurface';
import { ideTheme, ThemeManager, type ThemeChoice } from './theme';
import { Toolbar } from './toolbar';
import { fitZoom, frameTransform, stepZoom, View, ZOOM_STEPS } from './view';
import { SurfaceView } from './surface';
import { ProblemsView, type SourceLocation } from './problems';
import { ArtboardMenu } from './artboard';

// Phase 2: connect, open the document named by ?file=, keep the viewport in sync with the window and paint frames.
// Phase 5: selection, glyphs, drags, the toolbox and keyboard shortcuts (editor.ts). Phase 5a: themes, the toolbar,
// rulers and the document outline, shown for editable documents. Phase 9: zoom and scrolling (view.ts).
// Phase 9a: ?panel=properties|outline|toolbox&document=N runs one panel as a page of its own (panels.ts).

type State = 'connecting' | 'initialized' | 'disconnected' | 'error';

/** Timings exposed for tests and diagnostics (window.designerStats). */
interface Stats {
  frames: number;
  /** Milliseconds from sending viewport/set to receiving the full frame it caused. */
  lastFullFrameReceiveMs?: number;
  /**
   * Main-thread milliseconds spent on the last frame: decoding it (small partial frames) or handing it to the worker,
   * then putting its pixels (Phase 16i).
   */
  lastPaintMs?: number;
  /** Milliseconds the worker spent decoding the last frame (when the worker decoded it). */
  lastDecodeMs?: number | undefined;
  /** Milliseconds from receiving the last frame to its pixels being on the canvas. */
  lastPaintLatencyMs?: number;
  /** Where the last frame was decoded. */
  decoder?: 'worker' | 'main';
  /** Where the last full frame was decoded. */
  lastFullFrameDecoder?: 'worker' | 'main';
  lastFrame?: { seq: number; full: boolean; width: number; height: number; rects: number; bytes: number; compressed: boolean };
  editing?: EditingStats;
  overlayPaints?: () => number;
  /** The snapping grid's lines in the last overlay paint (Show snapping grid, Phase 16b). */
  gridLines?: () => { spacing: number; vertical: number; horizontal: number };
  marginLabels?: () => string[];
}

const stats: Stats = { frames: 0 };
(window as unknown as { designerStats: Stats }).designerStats = stats;

const status = document.getElementById('status') as HTMLElement;
const surfaceElement = document.getElementById('surface') as HTMLElement;
const canvas = document.getElementById('frame') as HTMLCanvasElement;
const overlayCanvas = document.getElementById('overlay') as HTMLCanvasElement;
const adornerCanvas = document.getElementById('adorners') as HTMLCanvasElement;
const toolbox = document.getElementById('toolbox-items') as HTMLElement;
const themes = new ThemeManager();
// Streamed editor surfaces (property, category, extended and dialog editors) are drawn in the designer's theme, on the
// designer page and on the property page (an IDE tool window) alike, and again when it changes.
setEditorThemeSource(() => themes.effective);
themes.onChange(rethemeEditorSurfaces);

// The status of the last successful connection or load, shown again when an error it replaced no longer holds.
let readyText = '';

function setState(state: State, text: string): void {
  status.dataset.state = state;
  status.textContent = text;
  if (state === 'initialized') readyText = text;
}

// Whether the document is open: an error after that is a request the user made that failed (a drop with nothing to
// take the control, a refused edit). It holds until the user's next click or key, then the ready status is back.
let documentShown = false;

function clearActionError(): void {
  if (!documentShown || status.dataset.state !== 'error') return;
  // The refusal while the XAML does not parse ends when it parses (diagnostics/update), not on a click.
  if (status.textContent?.startsWith(INVALID_XAML_REFUSAL_PREFIX)) return;
  setState('initialized', readyText);
}

// Capture: before the click or key's own handlers, so an error that the action itself meets is shown, not cleared.
window.addEventListener('pointerdown', clearActionError, true);
window.addEventListener('keydown', clearActionError, true);

/** The server's refusal of designer edits while the XAML does not parse; it ends when the XAML parses. */
export const INVALID_XAML_REFUSAL_PREFIX = 'The XAML has errors:';

async function start(): Promise<void> {
  // An IDE host passes its configuration in the page (host.ts); standalone mode reads it from the URL.
  let config;
  try {
    config = readHostConfig();
  } catch (e) {
    setState('error', e instanceof Error ? e.message : String(e));
    return;
  }

  const query = new URLSearchParams(location.search);
  const token = config?.token ?? query.get(TOKEN_QUERY_PARAMETER);
  const file = config ? config.file ?? null : query.get('file');
  // A template to edit right away (Phase 15h): the designer of the file that holds it, opened from another one.
  const templateKey = config ? config.template ?? null : query.get('template');
  sessionToken = token ?? '';
  const panel = config ? config.panel ?? null : query.get('panel');
  const attachTo = Number(config ? config.document : query.get('document'));
  if (!token) {
    setState('error', 'No session token in the URL. Open the URL the designer server printed.');
    return;
  }

  let origin: string;
  if (config) {
    origin = config.url.replace(/\/$/, '');
  } else {
    // Keep the token out of the address bar and history.
    history.replaceState(null, '', location.pathname);
    origin = `${location.protocol === 'https:' ? 'wss' : 'ws'}://${location.host}`;
  }

  const url = `${origin}${WEBSOCKET_PATH}?${TOKEN_QUERY_PARAMETER}=${encodeURIComponent(token)}`;
  const fromQuery = hostFromQuery(query);
  const host: HostKind = config?.host ?? fromQuery.host;
  if (!config && fromQuery.theme) setHostTheme(fromQuery.theme, fromQuery.colors);
  hostKind = host;
  document.body.dataset.host = host;
  setState('connecting', 'Connecting to the designer server…');
  try {
    const connection = await DesignerConnection.connect(url);
    connection.onClose((code, reason) => setState('disconnected', `Disconnected from the designer server (code ${code}${reason ? `: ${reason}` : ''}).`));
    const result = await connection.request('session/initialize', {
      protocolVersion: PROTOCOL_VERSION,
      dpr: window.devicePixelRatio,
      theme: ideTheme(),
      host,
    });
    document.body.dataset.sessionId = result.sessionId;
    const connected = `Connected: protocol ${result.protocolVersion}, server ${result.serverVersion}, session ${result.sessionId}.`;
    setState('initialized', connected);
    if (isPanelKind(panel) && Number.isInteger(attachTo) && attachTo > 0) {
      await startPanel(connection, panel, attachTo, connected);
    } else if (file) {
      await openDocument(connection, file, connected, templateKey);
    }
  } catch (e) {
    const message = e instanceof Error ? e.message : String(e);
    setState('error', message);
    postToHost({ type: 'error', message });
    if (file && !isPanelKind(panel)) showStartError(file, message);
  }
}

/**
 * The designer could not open its document: the error page says why, over the design area, as a document that
 * cannot be loaded does, with Reload; not only the status line.
 */
function showStartError(file: string, message: string): void {
  const problems = new ProblemsView(element('center'), element('workspace'), {
    document: file,
    reveal: () => undefined,
    canReveal: () => false,
    select: () => undefined,
    showSource: () => undefined,
    reload: () => location.reload(),
  });
  problems.update([{ severity: 'error', code: 'document-load', message: `The designer could not open the document: ${message}`, path: file }], false);
  document.getElementById('error-view-source')?.remove();
  document.querySelector<HTMLElement>('#error-page .error-page-continue')?.remove();
  document.getElementById('error-reload')?.classList.add('primary');
}

let hostKind: HostKind = 'standalone';

// The surface's zoom and scroll (Phase 9); layout stays in design units, zoom is only a transform.
const designView = new View();
let rootSize = { width: 0, height: 0 };
/** Fits the surface again when the zoom mode is Fit (set by the shell; the root's size changed). */
let refitRoot: (() => void) | undefined;

/**
 * Fit stays chosen until the user zooms or scrolls: the surface is fitted again when it changes size (a resized window,
 * panel or split view) or the root does. Any other change of the view ends it (the tests read data-zoom-mode),
 * and the zoom box shows "Fit" while it lasts.
 */
let fitMode = false;
/** True while Fit itself sets the view (that change keeps Fit). */
let fitting = false;
/** Shows the zoom mode in the zoom box (set by the shell). */
let onFitModeChanged: (() => void) | undefined;

function setFitMode(on: boolean): void {
  if (fitMode === on && element('surface').dataset.zoomMode) return;
  fitMode = on;
  element('surface').dataset.zoomMode = on ? 'fit' : 'manual';
  onFitModeChanged?.();
}


/**
 * Opens the designer of another file on one of its templates (Phase 15h): standalone in a new tab of this server, in
 * IDE hosts through the host, which opens its designer for the file.
 */
function openTemplateFile(path: string, templateKey: string): void {
  if (hostKind !== 'standalone') {
    postToHost({ type: 'openDesigner', path, templateKey });
    return;
  }

  const query = new URLSearchParams({ [TOKEN_QUERY_PARAMETER]: sessionToken, file: path, template: templateKey });
  window.open(`${location.pathname}?${query.toString()}`, '_blank');
}

let sessionToken = '';

/** Tells the problems view whether a template is edited (a dictionary's preview replaces "Nothing to design"). */
let onTemplateScope: ((active: boolean) => void) | undefined;

/** Enters a template of the open document by its key (set once the designer's shell is up). */
let enterTemplate: ((key: string) => Promise<void>) | undefined;

async function openDocument(connection: DesignerConnection, file: string, connected: string, templateKey: string | null = null): Promise<void> {
  const opened = await connection.request('document/open', { path: file });
  const documentId = opened.documentId;
  document.body.dataset.documentId = String(documentId);
  const view = new SurfaceView(canvas);
  // The server-rendered glyph layer (custom adorners of design assemblies): replaced whole, never acknowledged.
  const adorners = new SurfaceView(adornerCanvas);
  let viewportSentAt = 0;
  rootSize = { width: opened.rootBounds.width, height: opened.rootBounds.height };

  // What could not be loaded (Phase 9f): a page in place of the surface, a banner, or a strip of problems.
  const problems = new ProblemsView(element('center'), element('workspace'), {
    document: file,
    reveal: location => reveal(connection, documentId, file, location),
    // Standalone opens other files too (Phase 16r): a XAML file's designer in a new tab, any other file read-only.
    canReveal: () => true,
    select: componentId => void connection.request('selection/set', { documentId, componentIds: [componentId] }).catch(e => setState('error', e instanceof Error ? e.message : String(e))),
    showSource: () => void showSource(connection, documentId),
    reload: () => void reloadDesigner(connection, documentId),
    // The error page's lines around an error in the document's own XAML; other files are not read here.
    readSource: async path => {
      const { text, path: own } = await connection.request('document/text', { documentId });
      if (path.replace(/\\/g, '/').toLowerCase() !== own.replace(/\\/g, '/').toLowerCase()) throw new Error('Not the document.');
      return text;
    },
  });
  problems.update(opened.diagnostics, false);
  onTemplateScope = active => problems.setTemplateScope(active);
  connection.onNotification('diagnostics/update', p => {
    if (p.documentId !== documentId) return;
    problems.update(p.diagnostics, p.stale ?? false);
    // The refusal shown while the XAML had errors is no longer true once it parses again.
    if (status.dataset.state === 'error' && status.textContent?.startsWith(INVALID_XAML_REFUSAL_PREFIX)
      && !p.diagnostics.some(d => d.code === 'xaml-syntax')) {
      setState('initialized', readyText);
    }
  });

  connection.onNotification('surface/sizeChanged', p => {
    if (p.documentId !== documentId) return;
    rootSize = { width: p.rootBounds.width, height: p.rootBounds.height };
    refitRoot?.();
  });

  // Until a frame for the current view arrives, the last one is scaled and moved with a CSS transform (instant zoom).
  let frameView = { zoom: 1, scrollX: 0, scrollY: 0 };
  const applyFrameTransform = (): void => {
    const transform = frameTransform(frameView, designView);
    canvas.style.transform = transform;
    adornerCanvas.style.transform = transform;
  };

  connection.onFrame(frame => frameRoutes.get(frame.header.documentId)?.(frame));
  let reportedDecoder = false;
  frameRoutes.set(documentId, frame => {
    if ((frame.header.flags & FrameFlags.glyphLayer) !== 0) {
      const any = frame.rects.length > 0;
      adorners.paint(frame, window.devicePixelRatio, () => {
        surfaceElement.dataset.glyphLayer = String(any);
      });
      return;
    }

    const received = performance.now();
    const full = (frame.header.flags & FrameFlags.fullFrame) !== 0;
    if (full && viewportSentAt > 0) {
      stats.lastFullFrameReceiveMs = received - viewportSentAt;
      viewportSentAt = 0;
    }

    // The frame is painted later when the worker decodes it (Phase 16i); its values are read now.
    const lastFrame = {
      seq: frame.header.frameSeq,
      full,
      width: frame.header.viewportWidth,
      height: frame.header.viewportHeight,
      rects: frame.rects.length,
      bytes: frame.rects.reduce((n, r) => n + r.payload.length, 0),
      compressed: frame.header.compression !== 0,
    };
    const { header } = frame;
    view.paint(frame, window.devicePixelRatio, info => {
      const scale = header.scale || window.devicePixelRatio;
      frameView = { zoom: scale / window.devicePixelRatio, scrollX: header.viewportX / scale, scrollY: header.viewportY / scale };
      applyFrameTransform();
      surfaceElement.dataset.frameZoom = String(Math.round(frameView.zoom * 1000) / 1000);
      stats.lastPaintMs = info.mainThreadMs;
      stats.lastDecodeMs = info.decodeMs;
      stats.lastPaintLatencyMs = performance.now() - received;
      stats.decoder = info.decoder;
      if (full) stats.lastFullFrameDecoder = info.decoder;
      stats.frames++;
      stats.lastFrame = lastFrame;
      surfaceElement.dataset.decoder = info.decoder;
      surfaceElement.dataset.frames = String(stats.frames);
      connection.notify('frame/ack', { documentId, seq: header.frameSeq });
      if (!reportedDecoder && full) {
        // Which path painted the first full frame: hosts' tests check that the worker runs under their page policy.
        reportedDecoder = true;
        postToHost({ type: 'framePainted', documentId, decoder: info.decoder });
      }
    });
  });

  const sendViewport = (): void => {
    // The designer collapsed in the split view (Phase 16f): nothing to render until it shows again.
    if (document.body.dataset.split === 'true' && document.body.dataset.splitCollapsed === 'xaml') return;
    const width = Math.max(1, surfaceElement.clientWidth);
    const height = Math.max(1, surfaceElement.clientHeight);
    viewportSentAt = performance.now();
    void connection.request('viewport/set', {
      documentId,
      zoom: designView.zoom,
      dpr: window.devicePixelRatio,
      scrollX: designView.scrollX,
      scrollY: designView.scrollY,
      width,
      height,
    }).catch(e => setState('error', e instanceof Error ? e.message : String(e)));
  };

  // The server re-renders only after the size or view settles (about 120 ms).
  let resizeTimer: ReturnType<typeof setTimeout> | undefined;
  const settle = (): void => {
    clearTimeout(resizeTimer);
    resizeTimer = setTimeout(sendViewport, 120);
  };
  new ResizeObserver(settle).observe(surfaceElement);
  // A new device pixel ratio (the window moved to another monitor, or the OS scale changed): render again at once.
  // The media query is kept referenced, or it could be collected with its listener.
  let shownDpr = window.devicePixelRatio;
  let dprQuery: MediaQueryList | undefined;
  const dprChanged = (): void => {
    if (window.devicePixelRatio === shownDpr) return;
    shownDpr = window.devicePixelRatio;
    surfaceElement.dataset.dpr = String(shownDpr);
    watchDpr();
    settle();
  };
  const watchDpr = (): void => {
    dprQuery?.removeEventListener('change', dprChanged);
    dprQuery = matchMedia(`(resolution: ${window.devicePixelRatio}dppx)`);
    dprQuery.addEventListener('change', dprChanged);
  };
  surfaceElement.dataset.dpr = String(shownDpr);
  watchDpr();
  window.addEventListener('resize', dprChanged);
  designView.onChange(() => {
    surfaceElement.dataset.zoom = String(designView.zoom);
    // The scroll position in design units, "x,y" (Phases 16e and 16l: wheel scrolling and panning; tests read it).
    surfaceElement.dataset.scroll = `${Math.round(designView.scrollX * 100) / 100},${Math.round(designView.scrollY * 100) / 100}`;
    applyFrameTransform();
    settle();
  });
  surfaceElement.dataset.zoom = '1';
  surfaceElement.dataset.scroll = `${designView.scrollX},${designView.scrollY}`;

  // Ctrl+wheel (and pinch, which browsers report as Ctrl+wheel) zooms at the pointer; the wheel scrolls (Shift:
  // horizontally). Over a selected ScrollViewer, or one holding the selection, it scrolls that content (Phase 16e).
  let contentScroller: ((at: { x: number; y: number }, dx: number, dy: number) => boolean) | undefined;
  surfaceElement.addEventListener('wheel', e => {
    e.preventDefault();
    const r = surfaceElement.getBoundingClientRect();
    if (e.ctrlKey || e.metaKey) {
      setFitMode(false);
      designView.zoomAt(designView.zoom * Math.exp(-e.deltaY * 0.0025), { x: e.clientX - r.left, y: e.clientY - r.top });
      return;
    }

    const dx = e.shiftKey ? e.deltaY : e.deltaX;
    const dy = e.shiftKey ? 0 : e.deltaY;
    if (contentScroller?.(designView.toDesign(e.clientX - r.left, e.clientY - r.top), dx / designView.zoom, dy / designView.zoom)) return;
    designView.scrollBy(dx, dy);
  }, { passive: false });
  sendViewport();

  if (/\.xaml$/i.test(file)) {
    const editor = new Editor(connection, documentId, surfaceElement, overlayCanvas, canvas, message => setState('error', message), designView);
    editor.ideOwnsHistory = ideOwnsHistory(hostKind);
    if (editor.ideOwnsHistory && !hostReceivesKeys(hostKind)) editor.historyCommand = name => postToHost({ type: 'command', name });
    // VS Code focuses its menu bar when Alt is pressed and released with no other key in between; it never sees the
    // webview's mouse. A key event the webview forwards (keyCode 0, bound to nothing) tells it Alt was used with
    // something else, so Alt+click and Alt+drag leave the focus on the surface (Phase 16l).
    if (hostKind === 'vscode') editor.altPointer = () => window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Unidentified', altKey: true }));
    stats.editing = editor.stats;
    contentScroller = (at, dx, dy) => {
      const viewer = editor.scrollViewerAt(at);
      // At the end of the viewer's range the wheel scrolls the surface (after the server says nothing moved).
      if (viewer !== undefined) editor.scrollContent(viewer, dx, dy, (x, y) => designView.scrollBy(x * designView.zoom, y * designView.zoom));
      return viewer !== undefined;
    };
    stats.overlayPaints = () => editor.overlayPaints;
    await editor.fillToolbox(toolbox);
    // Every IDE host has a Toolbox tool window, as Visual Studio does: the page's own toolbox starts hidden there
    // (the toolbar button still shows it). Phase 15d.
    if (hostKind !== 'standalone') element('toolbox').hidden = true;
    onHostToolDrop((itemId, x, y) => editor.dropToolboxAt(itemId, x, y));
    if (hostDropsAtScreenPoint(hostKind)) {
      // A drag from VS Code's toolbox view ended somewhere on the screen: dropped here when that is on the surface.
      const points = new ScreenPoints(window);
      onHostToolScreenDrop((itemId, screenX, screenY) => void points.pagePoint(screenX, screenY).then(at => {
        // A drop the page's own drag and drop placed already (VS Code on Windows passes the drag too) is not placed twice.
        if (at && !editor.droppedNatively(itemId)) editor.dropToolboxAt(itemId, at.x, at.y);
      }));
    }
    await attachShell(connection, documentId, editor);
  }

  documentShown = true;
  setState('initialized', `${connected} Document ${documentId}: ${Math.round(opened.rootBounds.width)}×${Math.round(opened.rootBounds.height)}.`);
  postToHost({ type: 'opened', documentId, path: file });
  if (templateKey) await enterTemplate?.(templateKey);
}

void start();

/** A panel client page (Phase 9a): one panel attached to a document the designer page opened. */
async function startPanel(connection: DesignerConnection, kind: PanelKind, documentId: number, connected: string): Promise<void> {
  document.body.dataset.panel = kind;
  // The product's name too, so a screen reader and a window list tell WPF NT's panels from WinForms NT's.
  document.title = 'WPF NT ' + { properties: 'Properties', outline: 'Outline', toolbox: 'Toolbox', data: 'Data', resources: 'Resources' }[kind];
  if (kind === 'data' || kind === 'resources') {
    // One tab of the designer page's side panel, alone in the page.
    element('side').hidden = false;
    element('side-tabs').hidden = true;
    element('data').hidden = kind !== 'data';
  }

  connection.onFrame(frame => frameRoutes.get(frame.header.documentId)?.(frame));
  const host = element(kind);
  const client = await PanelClient.attach(connection, kind, documentId, host, {
    error: message => setState('error', message),
    closed: () => setState('disconnected', `Document ${documentId} was closed.`),
    openEditor: (componentId, name, owner) => void openEditor(connection, documentId, componentId, name, owner),
    // Go To Source in a panel page goes to the IDE; a standalone panel page has nowhere to show it (disabled there).
    ...(hostKind !== 'standalone' ? { reveal: (location: PropertyLocateResult) => postToHost({ type: 'reveal', path: location.path, line: location.line, column: location.column }) } : {}),
    ...(hostKind !== 'standalone' ? { openHandler: (_handler: string, location: CodeLocation) => openCode(location) } : {}),
    ...(hostDropsAtScreenPoint(hostKind)
      ? { toolDragEnded: (item: ToolboxItem, screenX: number, screenY: number) => postToHost({ type: 'toolboxDrop', itemId: item.id, screenX, screenY }) }
      : hostPassesDrags(hostKind) ? {} : { toolDragStarted: (item: ToolboxItem) => postToHost({ type: 'toolboxDrag', itemId: item.id }) }),
  });
  // Closed while the panel waited for its XAML to parse: the status says so already.
  if (client.isClosed) return;
  document.body.dataset.documentId = String(documentId);
  documentShown = true;
  setState('initialized', `${connected} Attached to document ${documentId}.`);
  postToHost({ type: 'attached', documentId, panel: kind });
}

/** Reload designer (Phase 16p): a new surface host loads the document again; frames, layout and diagnostics follow. */
async function reloadDesigner(connection: DesignerConnection, documentId: number): Promise<void> {
  document.body.dataset.reloading = 'true';
  try {
    await connection.request('document/reload', { documentId });
  } catch (e) {
    setState('error', e instanceof Error ? e.message : String(e));
  } finally {
    delete document.body.dataset.reloading;
  }
}

function element<T extends HTMLElement>(id: string): T {
  return document.getElementById(id) as T;
}

function formatNumber(n: number): string {
  return String(Math.round(n * 100) / 100);
}

/** The designer shell around an editable document: toolbar, rulers and the document outline. */
async function attachShell(connection: DesignerConnection, documentId: number, editor: Editor): Promise<void> {
  document.body.dataset.editing = 'true';
  const toolbarElement = element('toolbar');
  toolbarElement.hidden = false;

  const rulers = new Rulers(element<HTMLCanvasElement>('ruler-top'), element<HTMLCanvasElement>('ruler-left'), designView);
  const info = element('selection-info');
  const outline = new OutlinePanel(element('outline-tree'), ids => void editor.select(ids), (componentIds, parentId, index) =>
    void connection.request('component/reparent', { documentId, componentIds, parentId, index }).catch(e => setState('error', e instanceof Error ? e.message : String(e))),
  (componentIds, flags) =>
    void connection.request('component/setDesignFlags', { documentId, componentIds, ...flags }).catch(e => setState('error', e instanceof Error ? e.message : String(e))));
  let geometry: SelectionGeometry = { ids: [] };

  const showInfo = (): void => {
    const g = geometry;
    info.dataset.count = String(g.ids.length);
    if (g.ids.length === 0 || !g.primary) {
      info.textContent = 'No selection';
      delete info.dataset.name;
      delete info.dataset.bounds;
    } else if (g.ids.length === 1) {
      const node = outline.node(g.ids[0]!);
      const b = g.primary;
      const what = node ? `${node.name ? `${node.name} ` : ''}(${node.typeName})` : g.ids[0]!;
      info.textContent = `${what}   X ${formatNumber(b.x)}  Y ${formatNumber(b.y)}   W ${formatNumber(b.width)}  H ${formatNumber(b.height)}`;
      info.dataset.name = node?.name ?? '';
      info.dataset.bounds = [b.x, b.y, b.width, b.height].map(formatNumber).join(' ');
    } else {
      info.textContent = `${g.ids.length} controls selected`;
      delete info.dataset.name;
      info.dataset.bounds = g.extent ? [g.extent.x, g.extent.y, g.extent.width, g.extent.height].map(formatNumber).join(' ') : '';
    }

    info.title = info.textContent;
  };

  editor.onSelectionGeometry(g => {
    geometry = g;
    rulers.setExtent(g.extent);
    showInfo();
  });
  // Go To Source and Edit Resource (Phase 16n): the IDE's editor at the line, standalone the split view's XAML with the
  // text selected (set once the XAML pane exists).
  let revealInXaml: (location: PropertyLocateResult) => void = () => undefined;
  const properties = new PropertiesPanel(connection, documentId, element('properties'), message => setState('error', message), (componentId, name, owner) => void openEditor(connection, documentId, componentId, name, owner), location => {
    if (hostKind !== 'standalone') postToHost({ type: 'reveal', path: location.path, line: location.line, column: location.column });
    else revealInXaml(location);
  }, (handler, location) => openHandler(handler, location));
  // The code-behind opens at the handler (Phase 16q): the IDE's editor, or standalone the file read-only.
  function openHandler(handler: string, location: CodeLocation): void {
    if (hostKind !== 'standalone') openCode(location);
    else void viewCode(connection, documentId, hostKind, handler).catch(e => setState('error', e instanceof Error ? e.message : String(e)));
  }
  // Double-clicking an element (Phase 16l): its default event's handler, created like the events tab does, then opened.
  editor.onCreateHandler((componentId, event) => void (async () => {
    try {
      const created = await connection.request('event/create', { documentId, componentId, name: event });
      document.body.dataset.lastHandler = created.handler;
      openHandler(created.handler, handlerLocation(created));
    } catch (e) {
      setState('error', e instanceof Error ? e.message : String(e));
    }
  })());
  editor.onSelectionChanged(ids => {
    outline.setSelection(ids);
    properties.setSelection(ids);
    selected = ids;
    rails.update(ids, nodes);
  });

  const smartTag = new SmartTagPanel(connection, documentId, element('smart-tag'), message => setState('error', message));
  editor.onSmartTag((componentId, at) => void smartTag.open(componentId, at));
  const tabOrder = new TabOrderView(connection, documentId, element('tab-layer'), message => setState('error', message), designView);
  const rails = new GridRails(connection, documentId, element('rail-layer'), message => setState('error', message), designView, ids => void editor.select(ids));
  let selected: readonly string[] = [];
  let nodes: import('../../protocol-ts/src/protocol').OutlineNode[] = [];
  let xamlPane: XamlPane | undefined;
  // Template editing scope (Phase 15g): the breadcrumb above the surface, the dimmed surroundings, and the way back.
  const scopeBar = element('scope-bar');
  const showScope = (scope: import('../../protocol-ts/src/protocol').OutlineNode | undefined): void => {
    scopeBar.hidden = scope === undefined;
    document.body.dataset.templateScope = scope?.componentId ?? '';
    editor.setTemplateScope(scope?.bounds);
    onTemplateScope?.(scope !== undefined);
    if (scope) {
      const type = scope.typeName.replace(/^.*:/, '');
      element('scope-control').textContent = scope.name ? `${scope.name} (${type})` : type;
    }
  };
  const setTemplateScope = async (componentId: string | undefined, key?: string, templateProperty?: string): Promise<void> => {
    try {
      const result = await connection.request('view/templateScope', { documentId, ...(componentId ? { componentId } : {}), ...(key ? { templateKey: key } : {}), ...(templateProperty ? { templateProperty } : {}) });
      // The template is in App.xaml or a resource dictionary: edit it there, as Visual Studio opens the file.
      if (result.path && result.templateKey) openTemplateFile(result.path, result.templateKey);
    } catch (e) {
      setState('error', e instanceof Error ? e.message : String(e));
    }
  };
  enterTemplate = key => setTemplateScope(undefined, key);
  // Only an IDE host asks (its designer for this file was already open); a standalone page takes no messages.
  if (hostKind !== 'standalone') onHostEnterTemplate(key => void setTemplateScope(undefined, key));
  // Return scope, or a click on the control's crumb: back to the document, the control selected.
  element('scope-return').addEventListener('click', () => void setTemplateScope(undefined));
  element('scope-control').addEventListener('click', () => void setTemplateScope(undefined));
  const refreshOutline = async (): Promise<void> => {
    try {
      const result = await readOutline(connection, documentId);
      nodes = result.nodes;
      editor.setNodes(result.nodes);
      xamlPane?.setNodes(result.nodes);
      outline.setNodes(scopedNodes(result.nodes));
      showScope(templateScope(result.nodes));
      tabOrder.update(result.nodes);
      rails.update(selected, result.nodes);
      showInfo();
    } catch (e) {
      setState('error', e instanceof Error ? e.message : String(e));
    }
  };
  editor.onSourceChanged(() => {
    void refreshOutline();
    properties.refresh();
  });
  // A design-time view changed (for example the shown tab): bounds moved, the source did not.
  connection.onNotification('document/viewChanged', p => {
    if (p.documentId !== documentId) return;
    void refreshOutline();
    properties.refresh();
  });

  // Viewport selector: zoom presets and Fit (keyboard: Ctrl+= / Ctrl+- / Ctrl+0 on the surface).
  const zoomSelect = element<HTMLSelectElement>('zoom-select');
  for (const z of ZOOM_STEPS) zoomSelect.append(new Option(`${Math.round(z * 100)}%`, String(z)));
  zoomSelect.append(new Option('Fit', 'fit'));
  setFitMode(false);
  const showZoom = (): void => {
    if (fitMode) {
      zoomSelect.value = 'fit';
      return;
    }

    const value = String(designView.zoom);
    if (![...zoomSelect.options].some(o => o.value === value)) {
      zoomSelect.querySelector('option[data-custom]')?.remove();
      const custom = new Option(`${Math.round(designView.zoom * 100)}%`, value);
      custom.dataset.custom = 'true';
      zoomSelect.prepend(custom);
    }

    zoomSelect.value = value;
  };
  // The whole root with a 16 px margin, scrolled so the margin shows on the top and left. Nothing to fit while the
  // surface has no size (the designer collapsed in the split view) or the root none yet.
  const fit = (): void => {
    const width = surfaceElement.clientWidth;
    const height = surfaceElement.clientHeight;
    if (width <= 0 || height <= 0 || rootSize.width <= 0 || rootSize.height <= 0) return;
    if (document.body.dataset.split === 'true' && document.body.dataset.splitCollapsed === 'xaml') return;
    const z = fitZoom(rootSize, { width, height });
    fitting = true;
    try {
      designView.set(z, -16 / z, -16 / z);
    } finally {
      fitting = false;
    }
  };
  // A view change that is not Fit's own (a scroll by the wheel, the scroll bars or panning; a zoom) ends Fit.
  designView.onChange(() => {
    if (fitMode && !fitting) setFitMode(false);
  });
  zoomSelect.addEventListener('change', () => {
    if (zoomSelect.value === 'fit') {
      setFitMode(true);
      fit();
    } else {
      // Read before Fit ends: ending it shows the current zoom in the box.
      const zoom = Number(zoomSelect.value);
      setFitMode(false);
      designView.set(zoom);
    }

    zoomSelect.blur();
  });
  // In Fit, a new surface size fits again, once per frame however many resize notifications come (the new view then
  // goes to the server like any other, settled).
  let refit = 0;
  const refitSoon = (): void => {
    if (!fitMode || refit) return;
    refit = requestAnimationFrame(() => {
      refit = 0;
      if (fitMode) fit();
    });
  };
  new ResizeObserver(refitSoon).observe(surfaceElement);
  refitRoot = refitSoon;
  // The slider is logarithmic (25% to 800%); the buttons step through the presets.
  const slider = element<HTMLInputElement>('zoom-slider');
  slider.addEventListener('input', () => {
    setFitMode(false);
    designView.set(Math.round(2 ** Number(slider.value) * 100) / 100);
  });
  element('zoom-in').addEventListener('click', () => {
    setFitMode(false);
    designView.set(stepZoom(designView.zoom, 1));
  });
  element('zoom-out').addEventListener('click', () => {
    setFitMode(false);
    designView.set(stepZoom(designView.zoom, -1));
  });
  const showSlider = (): void => {
    if (document.activeElement !== slider) slider.value = String(Math.log2(designView.zoom));
    slider.title = `${Math.round(designView.zoom * 100)}%`;
  };
  designView.onChange(showZoom);
  designView.onChange(showSlider);
  onFitModeChanged = showZoom;
  showZoom();
  showSlider();
  document.addEventListener('keydown', e => {
    const target = e.target as HTMLElement | null;
    if (!(e.ctrlKey || e.metaKey) || (target && ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName))) return;
    if (e.key === '=' || e.key === '+') designView.set(stepZoom(designView.zoom, 1));
    else if (e.key === '-') designView.set(stepZoom(designView.zoom, -1));
    else if (e.key === '0') designView.set(1, 0, 0);
    else return;
    setFitMode(false);
    e.preventDefault();
  });

  // Design size (Phase 9e): d:DesignWidth/d:DesignHeight presets for a root that sets no size of its own.
  setupDesignSize(connection, documentId, editor);

  // Theme: an icon with a menu (Follow IDE, Light, Dark).
  const themeButton = element<HTMLButtonElement>('tb-theme');
  const themeMenu = element('theme-menu');
  const showTheme = (): void => {
    for (const item of themeMenu.querySelectorAll<HTMLElement>('[data-theme]')) item.setAttribute('aria-checked', String(item.dataset.theme === themes.current));
    themeButton.dataset.theme = themes.current;
  };
  const openThemeMenu = (open: boolean): void => {
    themeMenu.hidden = !open;
    themeButton.setAttribute('aria-expanded', String(open));
    if (open) {
      const b = themeButton.getBoundingClientRect();
      const bar = toolbarElement.getBoundingClientRect();
      themeMenu.style.left = `${Math.max(0, b.left - bar.left)}px`;
      themeMenu.querySelector<HTMLElement>('[aria-checked="true"]')?.focus();
    }
  };
  themeButton.addEventListener('click', e => {
    e.stopPropagation();
    openThemeMenu(themeMenu.hidden);
  });
  for (const item of themeMenu.querySelectorAll<HTMLElement>('[data-theme]')) {
    item.addEventListener('click', () => {
      themes.set(item.dataset.theme as ThemeChoice);
      showTheme();
      openThemeMenu(false);
    });
  }

  document.addEventListener('pointerdown', e => {
    if (!themeMenu.hidden && !themeMenu.contains(e.target as Node) && !themeButton.contains(e.target as Node)) openThemeMenu(false);
  });
  themeMenu.addEventListener('keydown', e => {
    if (e.key === 'Escape') {
      openThemeMenu(false);
      themeButton.focus();
    }
  });
  showTheme();
  themes.onChange(() => {
    editor.themeChanged();
    rulers.themeChanged();
  });

  // Panel toggles.
  const toggle = (buttonId: string, panelId: string): void => {
    const button = element<HTMLButtonElement>(buttonId);
    const panel = element(panelId);
    if (hostKind !== 'standalone' && (panelId === 'toolbox' || panelId === 'outline' || panelId === 'properties')) {
      // In an IDE the toolbox, the document outline and the property grid are its own tool windows: the button opens or
      // closes the tool window (the page shows none of them).
      const name = panelId === 'toolbox' ? 'toggleToolbox' : panelId === 'outline' ? 'toggleOutline' : 'toggleProperties';
      button.removeAttribute('aria-pressed');
      button.addEventListener('click', () => postToHost({ type: 'command', name }));
      return;
    }
    button.setAttribute('aria-pressed', String(!panel.hidden));
    button.addEventListener('click', () => {
      panel.hidden = !panel.hidden;
      button.setAttribute('aria-pressed', String(!panel.hidden));
    });
  };
  toggle('tb-toolbox', 'toolbox');
  toggle('tb-data', 'side');
  toggle('tb-outline', 'outline');
  toggle('tb-properties', 'properties');

  // Data (Phase 9d): the design-time data context of the selection; members drag onto the surface like tools.
  const side = element('side');
  const dataHost = element('data');
  const data = new DataPanel(connection, documentId, dataHost, message => setState('error', message), (e, row, item) => editor.startCreateDrag(e, row, item));
  // Resources (Phase 16s): the second tab of the side panel; brushes and styles drag onto elements.
  const resourcesHost = element('resources');
  const resources = new ResourcesPanel(connection, documentId, resourcesHost, message => setState('error', message), {
    pointerDown: (e, key, swatch) => editor.startResourceDrag(e, key, swatch),
    reveal: (location, inDocument) => {
      if (hostKind !== 'standalone') postToHost({ type: 'reveal', path: location.path, line: location.line, column: location.column });
      else if (inDocument) revealInXaml(location);
      else return false;
      return true;
    },
  });
  let dataScope: string | undefined;
  const refreshData = (): void => {
    if (side.hidden) return;
    if (!dataHost.hidden) void data.setScope(dataScope).then(() => data.refresh());
    if (!resourcesHost.hidden) void resources.setScope(dataScope).then(() => resources.refresh());
  };
  editor.onSelectionChanged(ids => {
    dataScope = ids[0];
    if (side.hidden) return;
    if (!dataHost.hidden) void data.setScope(dataScope);
    if (!resourcesHost.hidden) void resources.setScope(dataScope);
  });
  editor.onSourceChanged(refreshData);
  element('tb-data').addEventListener('click', refreshData);
  const showTab = (tab: 'data' | 'resources'): void => {
    dataHost.hidden = tab !== 'data';
    resourcesHost.hidden = tab !== 'resources';
    element('side-tab-data').setAttribute('aria-selected', String(tab === 'data'));
    element('side-tab-resources').setAttribute('aria-selected', String(tab === 'resources'));
    side.dataset.tab = tab;
    refreshData();
  };
  element('side-tab-data').addEventListener('click', () => showTab('data'));
  element('side-tab-resources').addEventListener('click', () => showTab('resources'));
  side.dataset.tab = 'data';
  // Visibility: show (the default) or hide the controls whose source sets Visibility to Hidden or Collapsed. The
  // designer shadows the property, so the source and the property grid keep the written value.
  const visibilityButton = element<HTMLButtonElement>('tb-visibility');
  visibilityButton.addEventListener('click', async () => {
    const show = visibilityButton.getAttribute('aria-pressed') !== 'true';
    try {
      await connection.request('view/options', { documentId, showHiddenElements: show });
      visibilityButton.setAttribute('aria-pressed', String(show));
      element('surface').dataset.showHidden = String(show);
    } catch (e) {
      setState('error', e instanceof Error ? e.message : String(e));
    }
  });
  element('surface').dataset.showHidden = 'true';

  void setupSnapping(connection, editor);

  const tabButton = element<HTMLButtonElement>('tb-taborder');
  tabButton.addEventListener('click', () => {
    tabOrder.setActive(!tabOrder.isActive, nodes);
    tabButton.setAttribute('aria-pressed', String(tabOrder.isActive));
  });
  element('tb-properties').addEventListener('click', () => properties.refresh());

  // XAML code: the IDE opens its text editor; standalone shows the source.
  element('tb-source').addEventListener('click', () => void showSource(connection, documentId));

  // Split view (Phase 15c): the XAML below the designer. Typing updates the designer (document/update), the caret
  // selects its element, the selection highlights its XAML; designer edits update the text.
  const splitButton = element<HTMLButtonElement>('tb-split');
  const paneElement = element('xaml-pane');
  const splitBar = element('xaml-split-bar');
  const xaml = new XamlPane(paneElement, {
    changed: text => void connection.request('document/update', { documentId, text })
      .then(() => refreshOutline())
      .catch(e => setState('error', e instanceof Error ? e.message : String(e))),
    caretIn: id => void editor.select([id]),
    // Completion (Phase 16f): the pane's text goes along, as half-typed XAML never reaches the server.
    complete: (offset, text, explicit) => connection.request('xaml/complete', { documentId, offset, text, ...(explicit ? { explicit } : {}) }),
    ...(ideOwnsHistory(hostKind) ? { ideHistory: hostReceivesKeys(hostKind) ? 'keys' as const : (name: 'undo' | 'redo') => postToHost({ type: 'command', name }) } : {}),
  });
  xamlPane = xaml;
  // The layout buttons at the splitter (Phase 16f): orientation, swap, collapse, and the splitter's ratio, per user.
  new SplitView(element('center'), splitBar, element('xaml-splitter'));
  const loadText = async (): Promise<void> => {
    // A text read while the user edits in the pane is older than the pane's: it is dropped.
    const version = xaml.version;
    try {
      const { text } = await connection.request('document/text', { documentId });
      if (xaml.version === version && !xaml.pending) xaml.setText(text);
    } catch (e) {
      setState('error', e instanceof Error ? e.message : String(e));
    }
  };
  const setSplit = (open: boolean): void => {
    paneElement.hidden = !open;
    splitBar.hidden = !open;
    splitButton.setAttribute('aria-pressed', String(open));
    document.body.dataset.split = String(open);
    if (open) {
      void loadText();
      xaml.setNodes(nodes);
      xaml.select(editor.selectedIds[0]);
    }
  };
  splitButton.addEventListener('click', () => setSplit(paneElement.hidden));
  revealInXaml = location => {
    // The location is always in this document (property/locate looks no further).
    if (paneElement.hidden) setSplit(true);
    void loadText().then(() => xaml.selectRange(location.start, location.length));
  };
  editor.onSourceChanged(() => {
    if (!paneElement.hidden && !xaml.pending) void loadText();
  });
  editor.onSelectionChanged(ids => xaml.select(ids[0]));
  // Ctrl+S in the XAML sends what was typed before saving.
  xaml.textarea.addEventListener('keydown', e => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') xaml.flush();
  }, true);

  // Scroll bars (Phase 15a): they follow the view and the root's size.
  const scrollBars = new ScrollBars(surfaceElement, designView, () => rootSize);
  connection.onNotification('surface/sizeChanged', p => {
    if (p.documentId === documentId) scrollBars.update();
  });

  // The surface's context menu (Phase 15a), and F4 / Shift+F7 as in Visual Studio.
  const menu = new ContextMenu();
  const showProperties = (): void => {
    if (hostKind !== 'standalone') {
      // F4 brings up the IDE's Properties tool window: the page has no grid of its own.
      postToHost({ type: 'command', name: 'properties' });
      return;
    }
    if (element('properties').hidden) element('tb-properties').click();
    element('properties').focus();
  };
  // Edit Style / Edit Template (Phase 15b): the dialog, then one request; the element then uses the new resource.
  // With a template property (Edit Additional Templates; Phase 16q) the resource is that property's: a DataTemplate,
  // an ItemsPanelTemplate or the item container's Style; the server suggests the key.
  const createStyleResource = async (kind: 'styleCopy' | 'styleEmpty' | 'templateCopy' | 'templateEmpty', templateProperty?: string): Promise<void> => {
    const componentId = editor.selectedIds[0];
    const node = nodes.find(n => n.componentId === componentId);
    if (componentId === undefined || !node) return;
    const template = kind.startsWith('template');
    // Edit Template > Edit a Copy copies the whole style, which holds the template, as Visual Studio does.
    const styleOfTemplate = kind === 'templateCopy' && templateProperty === undefined;
    const style = templateProperty === 'ItemContainerStyle';
    const suggested = templateProperty === undefined ? `${node.typeName.replace(/^.*:/, '')}${template && !styleOfTemplate ? 'Template' : 'Style'}1` : '';
    const places = (await connection.request('resource/targets', { documentId, componentId }).catch(() => ({ targets: [] }))).targets;
    const title = templateProperty === undefined
      ? template && !styleOfTemplate ? 'Create ControlTemplate Resource' : 'Create Style Resource'
      : style ? 'Create Style Resource' : templateProperty === 'ItemsPanel' ? 'Create ItemsPanelTemplate Resource' : 'Create DataTemplate Resource';
    const choice = await askResource({ title, key: suggested, canApplyToAll: !template || styleOfTemplate, places, ...(templateProperty !== undefined ? { optionalKey: true } : {}) });
    if (!choice) return;
    try {
      // The suggested key is made unique by the server (ButtonStyle2 when ButtonStyle1 exists).
      await connection.request('resource/create', {
        documentId, componentId, kind,
        key: choice.applyToAll || choice.key === suggested || choice.key === '' ? undefined : choice.key,
        applyToAll: choice.applyToAll || undefined,
        targetPath: choice.targetPath,
        ...(choice.ownerId !== undefined ? { ownerId: choice.ownerId } : {}),
        ...(templateProperty !== undefined ? { templateProperty } : {}),
      });
      // Visual Studio then edits the new template in place (Phase 15g); a template in another file stays as XAML.
      // The new resource comes before the control, so its id changed: find it by name, else as the selection.
      if (template && !style && !choice.targetPath) {
        await refreshOutline();
        const control = (node.name !== undefined ? nodes.find(n => n.name === node.name && n.typeName === node.typeName) : undefined)
          ?? nodes.find(n => n.componentId === editor.selectedIds[0] && n.typeName === node.typeName);
        if (control) await setTemplateScope(control.componentId, undefined, templateProperty);
      } else if ((!template || style) && !choice.applyToAll) {
        // A style copy: the designer has no style scope, so the new style is shown in the XAML, where its
        // setters are edited (as Edit Current shows an item container style).
        await refreshOutline();
        const control = (node.name !== undefined ? nodes.find(n => n.name === node.name && n.typeName === node.typeName) : undefined)
          ?? nodes.find(n => n.componentId === editor.selectedIds[0] && n.typeName === node.typeName);
        if (control) {
          // Where the style is not found (it went to another dictionary the server cannot open) the copy still stands.
          const location = await connection.request('property/locate', { documentId, componentId: control.componentId, name: templateProperty ?? 'Style', resource: true }).catch(() => undefined);
          if (location && hostKind !== 'standalone') postToHost({ type: 'reveal', path: location.path, line: location.line, column: location.column });
          else if (location) revealInXaml(location);
        }
      }
    } catch (e) {
      setState('error', e instanceof Error ? e.message : String(e));
    }
  };
  // Edit Additional Templates (Phase 16q): Edit Current enters a template's scope (a style's XAML is shown instead),
  // Edit a Copy and Create Empty make the resource as Edit Template does.
  const editAdditional = async (property: string, action: 'current' | 'copy' | 'empty'): Promise<void> => {
    const componentId = editor.selectedIds[0];
    if (componentId === undefined) return;
    if (action !== 'current') {
      await createStyleResource(action === 'copy' ? 'templateCopy' : 'templateEmpty', property);
    } else if (property === 'ItemContainerStyle') {
      try {
        const location = await connection.request('property/locate', { documentId, componentId, name: property, resource: true });
        if (hostKind !== 'standalone') postToHost({ type: 'reveal', path: location.path, line: location.line, column: location.column });
        else revealInXaml(location);
      } catch (e) {
        setState('error', `${ADDITIONAL_TEMPLATE_LABELS[property] ?? property}: ${e instanceof Error ? e.message : String(e)}`);
      }
    } else {
      await setTemplateScope(componentId, undefined, property);
    }
  };
  const showCode = (): void => {
    void viewCode(connection, documentId, hostKind).catch(e => setState('error', e instanceof Error ? e.message : String(e)));
  };
  const menuCommand = (command: string): void => {
    const additional = parseAdditionalCommand(command);
    if (additional) void editAdditional(additional.property, additional.action);
    else if (command === 'properties') showProperties();
    else if (command === 'viewCode') showCode();
    else if (command === 'viewSource') void showSource(connection, documentId);
    else if (command.startsWith('resource:')) void createStyleResource(command.slice('resource:'.length) as 'styleCopy');
    else if (command === 'template:edit' && editor.selectedIds[0]) void setTemplateScope(editor.selectedIds[0]);
    else void editor.runCommand(command);
  };
  // The menu with the entries of the selection's context menu providers (Phase 16r), asked for each time it opens;
  // underPointer: the elements under the pointer for the Select submenu (Phase 16l; none from the outline or the keyboard).
  const openMenu = async (x: number, y: number, onCommand: (command: string) => void, underPointer?: readonly string[]): Promise<void> => {
    const selection = [...editor.selectedIds];
    const extensions = await menuExtensions(connection, documentId, selection);
    // The selection changed while the entries were asked for: they belong to another selection, so no menu.
    if (!sameIds(selection, editor.selectedIds)) return;
    menu.open(surfaceMenu({ selection, nodes, canPaste: editor.hasClipboard, hasProperties: true, extensions, underPointer }), x, y, onCommand);
  };
  editor.onContextMenu((at, underPointer) => void openMenu(at.x, at.y, menuCommand, underPointer));
  // The IDE's Layout toolbar and Format menu (Visual Studio): the same commands as the menu's.
  onHostCommand(menuCommand);
  // The document outline has the same menu, for the row under the pointer (selected first unless it already is).
  // Its Select All selects every row (every element but the root).
  element('outline-tree').addEventListener('contextmenu', e => {
    const row = (e.target as HTMLElement).closest<HTMLElement>('[role="treeitem"]');
    if (!row?.dataset.id) return;
    e.preventDefault();
    const id = row.dataset.id;
    void (async () => {
      if (!editor.selectedIds.includes(id)) await editor.select([id]);
      await openMenu(e.clientX, e.clientY, command => menuCommand(command === 'selectAll' ? 'selectEverything' : command));
    })();
  });
  document.addEventListener('keydown', e => {
    const target = e.target as HTMLElement | null;
    if (target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.tagName === 'SELECT' || target.isContentEditable)) return;
    if (e.key === 'F4' && !e.ctrlKey && !e.altKey) {
      e.preventDefault();
      showProperties();
    } else if (e.key === 'F7' && e.shiftKey) {
      e.preventDefault();
      void showSource(connection, documentId);
    } else if (e.key === 'F7' && !e.ctrlKey && !e.altKey) {
      // View Code (Phase 16q), as in Visual Studio.
      e.preventDefault();
      showCode();
    } else if (e.key === 'ContextMenu' || (e.key === 'F10' && e.shiftKey)) {
      // The keyboard's menu key opens the menu at the primary selection.
      e.preventDefault();
      const primary = nodes.find(n => n.componentId === editor.selectedIds[0])?.bounds;
      const r = surfaceElement.getBoundingClientRect();
      const at = primary ? designView.toScreen(primary.x, primary.y + primary.height) : { x: 20, y: 20 };
      void openMenu(r.left + at.x, r.top + at.y, menuCommand);
    }
  });

  // The artboard menu (Phase 16p): checkerboard background, Disable project code, Reload designer.
  new ArtboardMenu(connection, element<HTMLButtonElement>('tb-artboard'), element('surface'), () => reloadDesigner(connection, documentId), message => setState('error', message));
  new Toolbar(toolbarElement, element('toolbar-commands'), element<HTMLButtonElement>('toolbar-more'), element('toolbar-menu'));
  showInfo();
  await refreshOutline();
}

/**
 * The artboard's snapping buttons (Phase 16b; Visual Studio's Snap to gridlines, Snap to snaplines and Show snapping
 * grid). The options are the server's (one value per server): the buttons send `designer/options` and follow
 * `designer/optionsChanged`, so every designer of the server, and the IDE's settings, stay in step.
 */
async function setupSnapping(connection: DesignerConnection, editor: Editor): Promise<void> {
  const buttons = {
    snapToGrid: element<HTMLButtonElement>('tb-snap-grid'),
    snapToSnapLines: element<HTMLButtonElement>('tb-snap-lines'),
    showGrid: element<HTMLButtonElement>('tb-show-grid'),
  } as const;
  // A request's result and the notifications can arrive in either order: options older than the ones shown are stale.
  let shown = -1;
  const show = (options: DesignerOptions): void => {
    if (options.version < shown) return;
    shown = options.version;
    for (const [key, button] of Object.entries(buttons) as [keyof typeof buttons, HTMLButtonElement][]) button.setAttribute('aria-pressed', String(options[key]));
    element('surface').dataset.gridSize = String(options.gridSize);
    editor.setGrid(options.showGrid ? options.gridSize : undefined);
  };
  for (const [key, button] of Object.entries(buttons) as [keyof typeof buttons, HTMLButtonElement][]) {
    button.addEventListener('click', async () => {
      try {
        show(await connection.request('designer/options', { [key]: button.getAttribute('aria-pressed') !== 'true' }));
      } catch (e) {
        setState('error', e instanceof Error ? e.message : String(e));
      }
    });
  }

  connection.onNotification('designer/optionsChanged', p => show(p.options));
  stats.gridLines = () => editor.gridLines;
  stats.marginLabels = () => editor.marginLabels;
  try {
    show(await connection.request('designer/options', {}));
  } catch (e) {
    setState('error', e instanceof Error ? e.message : String(e));
  }
}

/** The design sizes offered: common window and screen sizes. */
export const DESIGN_SIZES: readonly [number, number][] = [
  [640, 480], [800, 600], [1024, 768], [1280, 720], [1280, 800], [1366, 768], [1600, 900], [1920, 1080],
];

function setupDesignSize(connection: DesignerConnection, documentId: number, editor: Editor): void {
  const select = element<HTMLSelectElement>('size-select');
  const swap = element<HTMLButtonElement>('size-swap');
  const fill = (width?: number, height?: number): void => {
    select.replaceChildren(new Option('Auto', 'auto'));
    for (const [w, h] of DESIGN_SIZES) select.append(new Option(`${w} × ${h}`, `${w}x${h}`));
    const current = width !== undefined && height !== undefined ? `${width}x${height}` : 'auto';
    if (current !== 'auto' && ![...select.options].some(o => o.value === current)) select.append(new Option(`${width} × ${height}`, current));
    select.append(new Option('Custom…', 'custom'));
    select.value = current;
    select.dataset.value = current;
  };
  const read = async (): Promise<void> => {
    try {
      const size = await connection.request('document/designSize', { documentId });
      fill(size.width ?? undefined, size.height ?? undefined);
      select.disabled = size.fixed;
      swap.disabled = size.fixed;
      select.title = size.fixed
        ? 'The root sets its own Width or Height; the design size applies to roots sized by their container.'
        : 'Design size (d:DesignWidth and d:DesignHeight)';
    } catch (e) {
      setState('error', e instanceof Error ? e.message : String(e));
    }
  };
  const write = async (width?: number, height?: number): Promise<void> => {
    try {
      await connection.request('document/setDesignSize', width === undefined ? { documentId } : { documentId, width, height });
    } catch (e) {
      setState('error', e instanceof Error ? e.message : String(e));
    }

    await read();
  };
  // Orientation (Phase 16p): swaps d:DesignWidth and d:DesignHeight; with no design size, the root's current size.
  swap.addEventListener('click', () => {
    const [, w, h] = /^(\d+(?:\.\d+)?)x(\d+(?:\.\d+)?)$/.exec(select.dataset.value ?? '') ?? [];
    const width = w !== undefined ? Number(w) : Math.round(rootSize.width);
    const height = h !== undefined ? Number(h) : Math.round(rootSize.height);
    if (width > 0 && height > 0) void write(height, width);
  });
  select.addEventListener('change', () => {
    const value = select.value;
    select.blur();
    if (value === 'auto') void write();
    else if (value === 'custom') openCustomSize(select, (w, h) => void write(w, h), () => {
      select.value = select.dataset.value ?? 'auto';
    });
    else {
      const [w, h] = value.split('x').map(Number);
      void write(w, h);
    }
  });
  editor.onSourceChanged(() => void read());
  void read();
}

// A small form below the toolbar for a custom design size.
function openCustomSize(anchor: HTMLElement, apply: (width: number, height: number) => void, cancel: () => void): void {
  document.getElementById('size-custom')?.remove();
  const form = document.createElement('form');
  form.id = 'size-custom';
  form.setAttribute('role', 'dialog');
  form.setAttribute('aria-label', 'Custom design size');
  const box = (label: string, value: string): HTMLInputElement => {
    const input = document.createElement('input');
    input.type = 'number';
    input.min = '1';
    input.step = '1';
    input.required = true;
    input.value = value;
    input.setAttribute('aria-label', label);
    return input;
  };
  const [, current] = /^(\d+)x(\d+)$/.exec(anchor.dataset.value ?? '') ?? [];
  const width = box('Width', current ? anchor.dataset.value!.split('x')[0]! : '800');
  width.id = 'size-width';
  const height = box('Height', current ? anchor.dataset.value!.split('x')[1]! : '600');
  height.id = 'size-height';
  const ok = document.createElement('button');
  ok.type = 'submit';
  ok.textContent = 'Apply';
  const close = document.createElement('button');
  close.type = 'button';
  close.textContent = 'Cancel';
  const done = (): void => form.remove();
  close.addEventListener('click', () => {
    done();
    cancel();
  });
  form.addEventListener('keydown', e => {
    if (e.key === 'Escape') {
      done();
      cancel();
    }
  });
  form.addEventListener('submit', e => {
    e.preventDefault();
    const w = Number(width.value);
    const h = Number(height.value);
    if (!(w > 0 && h > 0)) return;
    done();
    apply(w, h);
  });
  form.append(width, ' × ', height, ok, close);
  const bar = element('toolbar');
  const a = anchor.getBoundingClientRect();
  const b = bar.getBoundingClientRect();
  form.style.left = `${Math.max(0, a.left - b.left)}px`;
  bar.append(form);
  width.focus();
  width.select();
}

/** Opens a location of a problem: in an IDE its editor at the line; standalone the XAML view at the line. */
function reveal(connection: DesignerConnection, documentId: number, file: string, location: SourceLocation): void {
  if (hostKind !== 'standalone') {
    postToHost({ type: 'reveal', path: location.path, line: location.line, column: location.column });
    return;
  }

  if (samePath(location.path, file)) {
    void showSource(connection, documentId, location.line);
  } else if (/\.xaml$/i.test(location.path)) {
    // Another XAML file (a merged dictionary, App.xaml): its designer in a new tab of this server, as Edit Current
    // opens a template in another file (Phase 15h).
    openDesignerTab(location.path);
  } else {
    // Any other file (code that threw): read-only at the line. The server reads only files its problems name.
    void connection.request('source/read', { documentId, path: location.path })
      .then(({ text }) => showTextDialog(location.path, text, location.line))
      .catch(e => setState('error', e instanceof Error ? e.message : String(e)));
  }
}

/** Opens the designer of another file in a new tab of this server (standalone; Phase 16r). */
function openDesignerTab(path: string): void {
  const query = new URLSearchParams({ [TOKEN_QUERY_PARAMETER]: sessionToken, file: path });
  window.open(`${location.pathname}?${query.toString()}`, '_blank');
}

function samePath(a: string, b: string): boolean {
  const normal = (p: string): string => p.replace(/\\/g, '/').toLowerCase();
  return normal(a) === normal(b);
}

/** Shows the XAML: in an IDE its text editor (beside the designer), standalone a read-only view of the source. */
async function showSource(connection: DesignerConnection, documentId: number, line?: number): Promise<void> {
  if (hostKind !== 'standalone') {
    postToHost({ type: 'command', name: 'showSource' });
    return;
  }

  try {
    const { text, path } = await connection.request('document/text', { documentId });
    showTextDialog(path, text, line);
  } catch (e) {
    setState('error', e instanceof Error ? e.message : String(e));
  }
}

/** Opens a property's streamed editor in a dialog. */
async function openEditor(connection: DesignerConnection, documentId: number, componentId: string, name: string, owner?: string): Promise<void> {
  try {
    await EditorDialog.open(connection, documentId, componentId, name, message => setState('error', message), false, owner);
  } catch (e) {
    setState('error', e instanceof Error ? e.message : String(e));
  }
}
