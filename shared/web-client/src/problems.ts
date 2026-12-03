// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { Diagnostic, DiagnosticFrame } from '../../protocol-ts/src/protocol';

/** A place in a file the user can open: the XAML of an element, or the line of their code that threw. */
export interface SourceLocation {
  path: string;
  line?: number;
  column?: number;
}

export interface ProblemsHost {
  /** Opens a file at a location (the IDE's editor; standalone: the XAML view). */
  reveal(location: SourceLocation): void;
  /** Whether a location can be opened here (standalone opens only the document's XAML). */
  canReveal(location: SourceLocation): boolean;
  /** Selects an element on the surface. */
  select(componentId: string): void;
  /** Shows the document's XAML. */
  showSource(): void;
  /** Reloads the designer: a new surface host loads the document again (Phase 16p, `document/reload`). */
  reload?(): void;
  /** The document's path: the error page's title names it. */
  document?: string;
  /** Reads a file the error page shows lines of (the document's XAML); absent, or failing, shows none. */
  readSource?(path: string): Promise<string>;
}

// Problems that leave nothing to design: the page replaces the surface.
const PAGE_CODES = new Set(['xaml-syntax', 'document-load', 'not-visual']);

/**
 * What went wrong with a document (Phase 9f), from the server's diagnostics:
 * - a page in place of the surface when the document cannot be shown at all (a syntax error, a root that cannot be
 *   created, a root that is not a visual);
 * - a banner while the surface shows the last text that loaded, because the IDE's text does not parse (stale);
 * - a strip listing the rest (elements shown as placeholders, the project not built, App.xaml, extensions), whose
 *   rows select the element and open its XAML.
 * Messages and stack frames are the server's; nothing here reads files.
 */
export class ProblemsView {
  private readonly page: HTMLElement;
  private readonly banner: HTMLElement;
  private readonly strip: HTMLElement;
  private expanded = false;
  private diagnostics: readonly Diagnostic[] = [];
  private stale = false;
  /** The problem the user chose to go on despite (Ignore and Continue): its page stays away while it is the same. */
  private ignored: string | null = null;

  constructor(private readonly center: HTMLElement, private readonly workspace: HTMLElement, private readonly host: ProblemsHost) {
    this.banner = element('div', 'problems-banner');
    this.banner.id = 'stale-banner';
    this.banner.setAttribute('role', 'alert');
    this.banner.hidden = true;
    this.strip = element('div', 'problems-strip');
    this.strip.id = 'problems';
    this.strip.hidden = true;
    this.page = element('section', 'error-page');
    this.page.id = 'error-page';
    this.page.setAttribute('aria-live', 'polite');
    this.page.hidden = true;
    center.insertBefore(this.banner, workspace);
    center.insertBefore(this.strip, workspace);
    workspace.append(this.page);
  }

  /** Whether the page hides the surface (nothing can be designed until the problem is fixed). */
  get blocking(): boolean {
    return !this.page.hidden;
  }

  /**
   * Whether a template is being edited (Phase 15h): a resource dictionary or App.xaml then shows the template on a
   * preview control, so "Nothing to design here" steps aside.
   */
  setTemplateScope(active: boolean): void {
    if (this.templateScope === active) return;
    this.templateScope = active;
    this.update(this.diagnostics, this.stale);
  }

  private templateScope = false;

  update(diagnostics: readonly Diagnostic[], stale: boolean): void {
    this.diagnostics = diagnostics;
    this.stale = stale;
    const textError = stale ? diagnostics.find(d => d.code === 'xaml-syntax') : undefined;
    const found = textError ? undefined : diagnostics.find(d => PAGE_CODES.has(d.code ?? '') && !(this.templateScope && d.code === 'not-visual'));
    // After Ignore and Continue the same problem shows no page: the surface shows what loaded, the strip lists it.
    // Another problem, or none, ends that.
    if (found === undefined || problemKey(found) !== this.ignored) this.ignored = null;
    const fatal = this.ignored === null ? found : undefined;
    const rest = diagnostics.filter(d => d !== textError && d !== fatal);

    this.renderPage(fatal, rest);
    this.renderBanner(textError);
    // With the page up, the rest is listed on it; the strip is for a surface that shows.
    this.renderStrip(fatal ? [] : rest);
    document.body.dataset.problems = String(diagnostics.length);
    document.body.toggleAttribute('data-error-page', fatal !== undefined);
  }

  /** The text "Copy details" puts on the clipboard: every problem with its location and exception. */
  details(): string {
    return this.diagnostics.map(d => {
      const lines = [`${d.severity}${d.code ? ` [${d.code}]` : ''}: ${d.message}`];
      const at = describe(d);
      if (at) lines.push(`  at ${at}`);
      if (d.exception) {
        lines.push(`  ${d.exception.type}: ${d.exception.message}`);
        for (const f of d.exception.frames) lines.push(`    at ${f.method}${f.path ? ` in ${f.path}${f.line ? `:line ${f.line}` : ''}` : ''}`);
      }

      return lines.join('\n');
    }).join('\n\n') + (this.stale ? '\n\n(The designer shows the last version of the XAML that loaded.)' : '');
  }

  /**
   * The error page (Phase 9f): over the whole design area, the same page as WinForms NT's designer. What failed
   * and what to do first (View XAML, Reload designer, Copy details), then the error in a card: where it is (a link that
   * opens the place), the lines of XAML around it, what the code threw with its call stack, and help; the other
   * problems folded; and last, apart, Ignore and Continue, which says that data may be lost.
   */
  private renderPage(fatal: Diagnostic | undefined, rest: readonly Diagnostic[]): void {
    this.page.replaceChildren();
    this.page.hidden = fatal === undefined;
    if (!fatal) return;

    const kind = pageKind(fatal);
    const blocking = kind !== 'not-visual';
    this.page.dataset.kind = kind;
    const column = element('div', 'error-page-column');

    const header = element('div', 'error-page-header');
    const icon = element('div', `error-icon ${fatal.severity}`);
    icon.setAttribute('aria-hidden', 'true');
    icon.append(svgIcon(fatal.severity));
    const titles = element('div', 'error-page-titles');
    const title = element('h1', 'error-title');
    title.id = 'error-title';
    const name = this.host.document ? basename(this.host.document) : fatal.path ? basename(fatal.path) : '';
    title.textContent = blocking ? (name ? `${name} cannot be shown in the designer` : 'The document cannot be shown in the designer') : TITLES[kind];
    titles.append(title);
    if (blocking) {
      const lead = element('p', 'error-page-lead');
      lead.textContent = 'To prevent possible data loss before loading the designer, the following errors must be resolved:';
      titles.append(lead);
    }

    const reason = element('p', 'error-page-reason');
    reason.id = 'error-reason';
    reason.textContent = blocking ? TITLES[kind] : HINTS[kind];
    titles.append(reason);
    header.append(icon, titles);

    const actions = element('div', 'error-actions');
    const source = button('View XAML', () => this.host.showSource());
    source.id = 'error-view-source';
    source.className = 'primary';
    actions.append(source);
    if (this.host.reload) {
      const reload = button('Reload designer', () => this.host.reload?.());
      reload.id = 'error-reload';
      actions.append(reload);
    }

    const copy = button('Copy details', () => void copyText(this.details(), copy));
    copy.id = 'error-copy';
    actions.append(copy);
    const why = element('p', 'error-page-why');
    why.hidden = true;
    why.textContent = 'The designer shows a document by loading its XAML and running the constructors and property setters of its controls. When that fails, what it would show is not the document you wrote, and edits made on it could change the XAML around the errors. This page keeps the designer closed until the errors are fixed, unless you choose to go on.';
    if (blocking) {
      const toggle = button('Why am I seeing this page?', () => {
        why.hidden = !why.hidden;
        toggle.setAttribute('aria-expanded', String(!why.hidden));
      });
      toggle.className = 'link';
      toggle.id = 'error-why';
      toggle.setAttribute('aria-expanded', 'false');
      actions.append(toggle);
    }

    column.append(header, actions, why);

    if (blocking) {
      const count = element('h2', 'error-page-count');
      count.textContent = '1 error';
      const list = element('ol', 'error-list');
      list.append(this.errorCard(fatal, kind));
      column.append(count, list);
    }

    if (rest.length > 0) {
      const fold = element('details', 'error-page-others') as HTMLDetailsElement;
      const summary = element('summary');
      summary.textContent = `Other problems (${rest.length})`;
      const list = element('ul', 'error-others');
      for (const d of rest) list.append(this.problemRow(d));
      fold.append(summary, list);
      column.append(fold);
    }

    if (blocking) {
      const risk = element('section', 'error-page-continue');
      const riskIcon = element('span', 'error-page-continue-icon');
      riskIcon.append(svgIcon('warning'));
      const text = element('div');
      const heading = element('h2');
      heading.textContent = 'Continue without fixing the errors';
      const body = element('p');
      body.textContent = 'The designer shows what it could load (the document may be a placeholder). Ignoring the errors may result in the loss of data: edits made in the designer can change or overwrite the XAML around the errors.';
      text.append(heading, body);
      const go = button('Ignore and Continue', () => {
        this.ignored = problemKey(fatal);
        this.update(this.diagnostics, this.stale);
      });
      go.id = 'error-continue';
      go.className = 'risky';
      risk.append(riskIcon, text, go);
      column.append(risk);
    }

    this.page.append(column);
    this.page.scrollTop = 0;
  }

  /** The error's card: its message, where it is with the lines around it, what threw, and help. */
  private errorCard(d: Diagnostic, kind: PageKind): HTMLElement {
    const card = element('li', 'error-item error-card');
    card.dataset.code = d.code ?? '';
    const head = element('div', 'error-item-head');
    const mark = element('span', `severity ${d.severity}`);
    mark.append(svgIcon(d.severity));
    const message = element('h3', 'error-message');
    message.id = 'error-message';
    message.textContent = d.exception && kind === 'code' ? d.exception.message : stripPrefix(d.message);
    head.append(mark, message);
    if (d.code) {
      const code = element('span', 'code');
      code.textContent = d.code;
      head.append(code);
    }

    card.append(head);
    const location = this.locationLink(d, 'error-location');
    if (location) {
      const places = element('div', 'error-instances');
      places.append(location);
      if (d.path && d.line && this.host.readSource) {
        // The XAML around the error, once it is read; nothing when it cannot be.
        const pre = element('pre', 'error-excerpt');
        pre.hidden = true;
        places.append(pre);
        const line = d.line;
        void this.host.readSource(d.path).then(text => (pre.hidden = !renderExcerpt(pre, text, line, d.column)), () => undefined);
      }

      card.append(places);
    }

    if (d.exception) card.append(this.exceptionBlock(d.exception.type, d.exception.frames));
    const help = element('p', 'error-help');
    help.textContent = HINTS[kind];
    card.append(help);
    return card;
  }

  private renderBanner(textError: Diagnostic | undefined): void {
    this.banner.replaceChildren();
    this.banner.hidden = textError === undefined;
    if (!textError) return;

    const icon = element('span', 'problems-icon error');
    icon.append(svgIcon('error'));
    const text = element('span', 'problems-text');
    const strong = element('strong');
    strong.textContent = 'The XAML has errors';
    text.append(strong, ` — showing the last version that loaded. ${stripPrefix(textError.message)}`);
    this.banner.append(icon, text);
    const link = this.locationLink(textError, 'problems-link');
    if (link) this.banner.append(link);
  }

  private renderStrip(problems: readonly Diagnostic[]): void {
    this.strip.replaceChildren();
    this.strip.hidden = problems.length === 0;
    if (problems.length === 0) {
      this.expanded = false;
      return;
    }

    const worst = problems.some(d => d.severity === 'error') ? 'error' : problems.some(d => d.severity === 'warning') ? 'warning' : 'info';
    this.strip.dataset.severity = worst;
    const header = element('button', 'problems-header') as HTMLButtonElement;
    header.type = 'button';
    header.id = 'problems-toggle';
    header.setAttribute('aria-expanded', String(this.expanded));
    const icon = element('span', `problems-icon ${worst}`);
    icon.append(svgIcon(worst));
    const summary = element('span', 'problems-text');
    summary.id = 'problems-summary';
    summary.textContent = summarize(problems);
    const chevron = element('span', 'problems-chevron');
    chevron.textContent = this.expanded ? '▾' : '▸';
    header.append(icon, summary, chevron);
    header.addEventListener('click', () => {
      this.expanded = !this.expanded;
      this.renderStrip(problems);
    });
    this.strip.append(header);
    if (this.host.reload) {
      // Visual Studio's "Reload" link: after fixing the code (or the problem went away), load the document again.
      const reload = button('Reload', () => this.host.reload?.());
      reload.id = 'problems-reload';
      reload.className = 'problems-reload';
      reload.title = 'Reload the designer: restart the surface host and load the document again';
      this.strip.append(reload);
    }

    if (this.expanded) {
      const list = element('ul', 'problems-list');
      list.id = 'problems-list';
      for (const d of problems) list.append(this.problemRow(d));
      this.strip.append(list);
    }
  }

  private problemRow(d: Diagnostic): HTMLElement {
    const row = element('li', `problem-row ${d.severity}`);
    row.dataset.code = d.code ?? '';
    if (d.componentId) row.dataset.componentId = d.componentId;
    const icon = element('span', `problems-icon ${d.severity}`);
    icon.append(svgIcon(d.severity));
    const body = element('div', 'problem-body');
    const message = element('span', 'problem-message');
    message.textContent = stripPrefix(d.message);
    body.append(message);
    const links = element('div', 'problem-links');
    const location = this.locationLink(d, 'problems-link');
    if (location) links.append(location);
    const userFrame = d.exception?.frames.find(f => f.user && f.path);
    if (userFrame) links.append(this.frameLink(userFrame));
    if (links.childElementCount > 0) body.append(links);
    if (d.exception) {
      // What the code threw, with its stack, folded.
      const details = element('details', 'problem-exception') as HTMLDetailsElement;
      const summary = element('summary');
      summary.textContent = `${d.exception.type}: ${d.exception.message}`;
      details.append(summary, this.exceptionBlock(d.exception.type, d.exception.frames));
      body.append(details);
    }

    row.append(icon, body);
    if (d.componentId) {
      const id = d.componentId;
      row.classList.add('selectable');
      row.title = 'Select the element';
      row.addEventListener('click', e => {
        if ((e.target as HTMLElement).closest('a, button')) return;
        this.host.select(id);
      });
    }

    return row;
  }

  private exceptionBlock(type: string, frames: readonly DiagnosticFrame[]): HTMLElement {
    const block = element('div', 'error-exception');
    const name = element('code', 'error-exception-type');
    name.textContent = type;
    block.append(name);
    const userFrame = frames.find(f => f.user && f.path);
    if (userFrame) {
      const where = element('p', 'error-frame');
      where.append('Thrown in your code at ', this.frameLink(userFrame));
      block.append(where);
    }

    if (frames.length > 0) {
      const details = element('details', 'error-stack') as HTMLDetailsElement;
      const summary = element('summary');
      summary.textContent = `Call stack (${frames.length} ${frames.length === 1 ? 'frame' : 'frames'})`;
      const list = element('ol', 'error-frames');
      for (const f of frames) {
        const item = element('li', f.user ? 'user' : 'framework');
        const method = element('code');
        method.textContent = f.method;
        item.append(method);
        if (f.path) {
          item.append(' ');
          item.append(this.host.canReveal(locationOf(f)) ? this.frameLink(f, true) : plain(`${basename(f.path)}${f.line ? `:${f.line}` : ''}`));
        }

        list.append(item);
      }

      details.append(summary, list);
      block.append(details);
    }

    return block;
  }

  private frameLink(f: DiagnosticFrame, short = false): HTMLElement {
    const location = locationOf(f);
    const label = short ? `${basename(f.path!)}${f.line ? `:${f.line}` : ''}` : `${shortMethod(f.method)} — ${basename(f.path!)}${f.line ? `, line ${f.line}` : ''}`;
    return this.link(location, label, 'frame-link');
  }

  private locationLink(d: Diagnostic, className: string): HTMLElement | undefined {
    if (!d.path) return undefined;
    const location: SourceLocation = { path: d.path, line: d.line, column: d.column };
    return this.link(location, describe(d)!, className);
  }

  private link(location: SourceLocation, label: string, className: string): HTMLElement {
    if (!this.host.canReveal(location)) {
      const span = plain(label);
      span.className = `${className} disabled`;
      span.title = location.path;
      return span;
    }

    const a = element('a', className) as HTMLAnchorElement;
    a.href = '#';
    a.textContent = label;
    a.title = `Open ${location.path}${location.line ? ` at line ${location.line}` : ''}`;
    a.dataset.path = location.path;
    if (location.line) a.dataset.line = String(location.line);
    a.addEventListener('click', e => {
      e.preventDefault();
      this.host.reveal(location);
    });
    return a;
  }
}

type PageKind = 'syntax' | 'code' | 'load' | 'not-visual';

const TITLES: Record<PageKind, string> = {
  syntax: 'This XAML has a syntax error',
  code: "A control's code threw an exception",
  load: 'This XAML could not be loaded',
  'not-visual': 'Nothing to design here',
};

const HINTS: Record<PageKind, string> = {
  syntax: 'Fix the XAML: the designer reloads as you type.',
  code: 'The designer runs your controls\' constructors and property setters. Fix the code and build the project: the designer reloads after every build.',
  load: 'Fix the XAML, or build the project if it uses controls from it: the designer reloads as you type and after every build.',
  'not-visual': 'This document is not a visual element (for example a ResourceDictionary), so it has no design surface. Edit it as text.',
};

function pageKind(d: Diagnostic): PageKind {
  if (d.code === 'xaml-syntax') return 'syntax';
  if (d.code === 'not-visual') return 'not-visual';
  return d.exception?.frames.some(f => f.user) ? 'code' : 'load';
}

/** What makes a problem the same one again (Ignore and Continue holds while it is). */
function problemKey(d: Diagnostic): string {
  return `${d.code ?? ''}|${d.path ?? ''}|${d.message}`;
}

/** The lines around a line of a text (two before, two after), numbered from 1; [] when the line is not in it. */
export function excerpt(text: string, line: number, around = 2): { line: number; text: string }[] {
  const lines = text.replace(/\r\n?/g, '\n').split('\n');
  if (line < 1 || line > lines.length) return [];
  const first = Math.max(1, line - around);
  const last = Math.min(lines.length, line + around);
  return lines.slice(first - 1, last).map((content, i) => ({ line: first + i, text: content }));
}

/** Fills an element with the lines around an error's line, the line marked, its column underlined from there. */
function renderExcerpt(pre: HTMLElement, text: string, line: number, column?: number): boolean {
  const rows = excerpt(text, line);
  if (rows.length === 0) return false;
  // The common indentation goes: the excerpt shows the markup, not how deep it sits in the file.
  const indents = rows.filter(r => r.text.trim()).map(r => r.text.length - r.text.trimStart().length);
  const cut = indents.length > 0 ? Math.min(...indents) : 0;
  const width = String(rows[rows.length - 1]!.line).length;
  pre.replaceChildren();
  for (const row of rows) {
    const lineElement = element('span', 'excerpt-line');
    lineElement.dataset.line = String(row.line);
    const number = element('span', 'ln');
    number.textContent = String(row.line).padStart(width, ' ');
    const code = row.text.slice(Math.min(cut, row.text.length - row.text.trimStart().length));
    lineElement.append(number);
    const at = row.line === line && column ? Math.max(0, Math.min(code.length, column - 1 - cut)) : -1;
    if (row.line === line) lineElement.classList.add('here');
    if (at >= 0) {
      // The text from the column to the end of its word; past the end of the line, a space.
      const mark = element('span', 'mark');
      const end = 1 + code.slice(at + 1).search(/[\s>"]|$/);
      mark.textContent = at < code.length ? code.slice(at, at + end) : '\u00a0';
      lineElement.append(code.slice(0, at), mark, `${code.slice(at + (at < code.length ? mark.textContent.length : 0))}\n`);
    } else {
      lineElement.append(`${code}\n`);
    }

    pre.append(lineElement);
  }

  return true;
}

function summarize(problems: readonly Diagnostic[]): string {
  const elements = problems.filter(d => d.code === 'element-load').length;
  const others = problems.length - elements;
  const parts: string[] = [];
  if (elements > 0) parts.push(elements === 1 ? '1 element could not be shown' : `${elements} elements could not be shown`);
  if (others > 0) parts.push(others === 1 ? (elements > 0 ? '1 other problem' : stripPrefix(problems.find(d => d.code !== 'element-load')!.message)) : `${others} ${elements > 0 ? 'other ' : ''}problems`);
  return parts.join(', ');
}

function describe(d: Diagnostic): string | undefined {
  if (!d.path) return undefined;
  const parts = [basename(d.path)];
  if (d.line) parts.push(`line ${d.line}`);
  if (d.line && d.column) parts.push(`column ${d.column}`);
  return parts.join(', ');
}

function locationOf(f: DiagnosticFrame): SourceLocation {
  return { path: f.path!, line: f.line, column: f.column };
}

// Messages for people: without the prefix the page's title already says, the location the link already shows, and
// XAML's {namespace}Type notation.
function stripPrefix(message: string): string {
  return message
    .replace(/^The document could not be loaded: /, '')
    .replace(/\s*\(line \d+, column \d+\)\.?$/, '')
    .replace(/\s*Line number '\d+' and line position '\d+'\.?/g, '')
    .replace(/'\{[^}]*\}([^']+)'/g, "'$1'")
    .replace(/: '(.*)'$/s, ': $1')
    .trim();
}

function basename(path: string): string {
  return path.split(/[\\/]/).pop() ?? path;
}

function shortMethod(method: string): string {
  const parts = method.split('.');
  // Namespace.Type..ctor → Type constructor; Namespace.Type.Method → Type.Method
  if (method.endsWith('..ctor')) return `${parts[parts.length - 3]} constructor`;
  return parts.slice(-2).join('.');
}

async function copyText(text: string, source: HTMLButtonElement): Promise<void> {
  try {
    await navigator.clipboard.writeText(text);
    source.textContent = 'Copied';
  } catch {
    source.textContent = 'Copy failed';
  }

  setTimeout(() => (source.textContent = 'Copy details'), 1500);
}

function element(tag: string, className?: string): HTMLElement {
  const e = document.createElement(tag);
  if (className) e.className = className;
  return e;
}

function plain(text: string): HTMLElement {
  const span = document.createElement('span');
  span.textContent = text;
  return span;
}

function button(label: string, onClick: () => void): HTMLButtonElement {
  const b = document.createElement('button');
  b.type = 'button';
  b.textContent = label;
  b.addEventListener('click', onClick);
  return b;
}

const SVG = 'http://www.w3.org/2000/svg';

function svgIcon(severity: string): SVGElement {
  const svg = document.createElementNS(SVG, 'svg');
  svg.setAttribute('viewBox', '0 0 16 16');
  svg.setAttribute('width', '16');
  svg.setAttribute('height', '16');
  svg.setAttribute('aria-hidden', 'true');
  const path = document.createElementNS(SVG, 'path');
  path.setAttribute('fill', 'none');
  path.setAttribute('stroke', 'currentColor');
  path.setAttribute('stroke-width', '1.3');
  path.setAttribute('stroke-linecap', 'round');
  path.setAttribute('stroke-linejoin', 'round');
  path.setAttribute('d', severity === 'error'
    ? 'M8 1.5a6.5 6.5 0 1 0 0 13 6.5 6.5 0 0 0 0-13zM5.7 5.7l4.6 4.6M10.3 5.7l-4.6 4.6'
    : severity === 'warning'
      ? 'M8 1.8 15 14H1zM8 6.2v3.6M8 11.6v.1'
      : 'M8 1.5a6.5 6.5 0 1 0 0 13 6.5 6.5 0 0 0 0-13zM8 7.2v4.3M8 4.6v.1');
  svg.append(path);
  return svg;
}
