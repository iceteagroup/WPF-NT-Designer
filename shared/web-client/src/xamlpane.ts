// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { CompletionItem, OutlineNode, XamlCompleteResult } from '../../protocol-ts/src/protocol';

/** One highlighted token of XAML. */
export interface Token {
  kind: 'text' | 'tag' | 'attr' | 'value' | 'ext' | 'comment' | 'punct';
  text: string;
}

/**
 * Splits XAML into tokens for colouring: comments, CDATA, tag names, attribute names, values (markup extensions apart)
 * and text. It never fails: anything it does not recognise is text, so half-typed XAML still shows.
 */
export function tokenize(source: string): Token[] {
  const tokens: Token[] = [];
  const push = (kind: Token['kind'], text: string): void => {
    if (text.length > 0) tokens.push({ kind, text });
  };
  let i = 0;
  while (i < source.length) {
    if (source.startsWith('<!--', i)) {
      const end = source.indexOf('-->', i + 4);
      const stop = end < 0 ? source.length : end + 3;
      push('comment', source.slice(i, stop));
      i = stop;
    } else if (source.startsWith('<![CDATA[', i)) {
      const end = source.indexOf(']]>', i);
      const stop = end < 0 ? source.length : end + 3;
      push('text', source.slice(i, stop));
      i = stop;
    } else if (source[i] === '<') {
      // A tag: < or </ or <?, the name, attributes, then > or />.
      const open = /^<[/?]?/.exec(source.slice(i))![0];
      push('punct', open);
      i += open.length;
      const name = /^[\w:.-]*/.exec(source.slice(i))![0];
      push('tag', name);
      i += name.length;
      while (i < source.length && source[i] !== '>' && !source.startsWith('/>', i) && !source.startsWith('?>', i) && source[i] !== '<') {
        const space = /^\s+/.exec(source.slice(i));
        if (space) {
          push('text', space[0]);
          i += space[0].length;
          continue;
        }

        const attr = /^[\w:.-]+/.exec(source.slice(i));
        if (attr) {
          push('attr', attr[0]);
          i += attr[0].length;
          continue;
        }

        if (source[i] === '"' || source[i] === "'") {
          const quote = source[i]!;
          const end = source.indexOf(quote, i + 1);
          const stop = end < 0 ? source.length : end + 1;
          const value = source.slice(i, stop);
          push(/^["']\{(?!\})/.test(value) ? 'ext' : 'value', value);
          i = stop;
          continue;
        }

        push('punct', source[i]!);
        i++;
      }

      const close = /^(\/>|\?>|>)/.exec(source.slice(i));
      if (close) {
        push('punct', close[0]);
        i += close[0].length;
      }
    } else {
      const next = source.indexOf('<', i);
      const stop = next < 0 ? source.length : next;
      push('text', source.slice(i, stop));
      i = stop;
    }
  }

  return tokens;
}

/** Offsets between a document's text (any line endings) and the same text with LF line endings (a textarea's). */
export class LineEndings {
  private readonly crlfBefore: number[] = [];

  constructor(readonly source: string) {
    // For each \r\n, its offset in the LF text: everything after it shifts by one more.
    let removed = 0;
    for (let i = source.indexOf('\r\n'); i >= 0; i = source.indexOf('\r\n', i + 2)) {
      this.crlfBefore.push(i - removed);
      removed++;
    }
  }

  get eol(): string {
    return this.crlfBefore.length > 0 ? '\r\n' : '\n';
  }

  /** The text with LF line endings. */
  get view(): string {
    return this.source.replace(/\r\n/g, '\n');
  }

  /** A view (LF) offset as a source offset. */
  toSource(offset: number): number {
    let n = 0;
    while (n < this.crlfBefore.length && this.crlfBefore[n]! < offset) n++;
    return offset + n;
  }

  /** A source offset as a view (LF) offset. */
  toView(offset: number): number {
    let n = 0;
    while (n < this.crlfBefore.length && this.crlfBefore[n]! + n < offset) n++;
    return offset - n;
  }
}

/** The innermost element whose source span contains an offset of the document text. */
export function nodeAt(nodes: readonly OutlineNode[], offset: number): OutlineNode | undefined {
  let found: OutlineNode | undefined;
  for (const n of nodes) {
    if (n.sourceStart === undefined || n.sourceLength === undefined) continue;
    if (offset >= n.sourceStart && offset < n.sourceStart + n.sourceLength && (!found || n.sourceStart >= found.sourceStart!)) found = n;
  }

  return found;
}

// ------------------------------------------------------------ find (Phase 16f)

/** The options of the find bar. */
export interface FindOptions {
  matchCase: boolean;
  wholeWord: boolean;
  regex: boolean;
}

/** A range of a text: start inclusive, end exclusive. */
export interface TextRange {
  start: number;
  end: number;
}

function findPattern(query: string, options: FindOptions): RegExp {
  let source = options.regex ? query : query.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  if (options.wholeWord) source = `(?<![\\w])(?:${source})(?![\\w])`;
  // Multiline, as in Visual Studio's find: ^ and $ match at every line.
  return new RegExp(source, options.matchCase ? 'gmu' : 'gimu');
}

/**
 * Every match of the find bar's query in a text, in order. Empty matches (a regex such as <c>a*</c>) are skipped; an
 * invalid regex gives no matches and its error.
 */
export function findMatches(text: string, query: string, options: FindOptions): { matches: TextRange[]; error?: string } {
  if (query.length === 0) return { matches: [] };
  let pattern: RegExp;
  try {
    pattern = findPattern(query, options);
  } catch (e) {
    return { matches: [], error: e instanceof Error ? e.message : String(e) };
  }

  const matches: TextRange[] = [];
  for (let m = pattern.exec(text); m !== null; m = pattern.exec(text)) {
    if (m[0].length === 0) {
      pattern.lastIndex = m.index + 1;
      continue;
    }

    matches.push({ start: m.index, end: m.index + m[0].length });
  }

  return { matches };
}

/** The text that replaces one match: the replacement as typed, or with a regex its $1, $& and $$ expanded. */
export function replacementFor(text: string, match: TextRange, query: string, replacement: string, options: FindOptions): string {
  if (!options.regex) return replacement;
  const pattern = findPattern(query, options);
  pattern.lastIndex = match.start;
  const m = pattern.exec(text);
  if (!m || m.index !== match.start) return replacement;
  return replacement.replace(/\$(\$|&|\d{1,2}|<([^>]+)>)/g, (all, token: string, name: string | undefined) => {
    if (token === '$') return '$';
    if (token === '&') return m[0];
    // As String.prototype.replace: $<name> stays as written when the pattern has no named groups.
    if (name !== undefined) return m.groups ? m.groups[name] ?? '' : all;
    const group = Number(token);
    return group > 0 && group < m.length ? m[group] ?? '' : all;
  });
}

/**
 * Replace All as one edit: the span from the first match to the last, and the text that replaces it (so the pane
 * replaces it with one insertion: one input, one undo step). Undefined when nothing matches.
 */
export function replaceAllEdit(text: string, query: string, replacement: string, options: FindOptions): { start: number; end: number; text: string } | undefined {
  const { matches } = findMatches(text, query, options);
  if (matches.length === 0) return undefined;
  const start = matches[0]!.start;
  const end = matches[matches.length - 1]!.end;
  let result = '';
  let at = start;
  for (const m of matches) {
    result += text.slice(at, m.start) + replacementFor(text, m, query, replacement, options);
    at = m.end;
  }

  return { start, end, text: result };
}

// ------------------------------------------------------------ folding (Phase 16f)

/** A folded range of the pane's text (LF line endings): hidden and shown as its placeholder (<c>&lt;Grid …&gt;</c>). */
export interface Fold {
  start: number;
  end: number;
  placeholder: string;
}

/** An element that can be folded: it spans more than one line. */
export interface Foldable extends Fold {
  componentId: string;
  /** The line (0-based) it starts on. */
  line: number;
}

/**
 * The elements that can be folded, from the outline's source spans: those spanning more than one line, as ranges of
 * the LF text (<paramref name="toText"/> maps a source offset to it). The placeholder is the start tag's name.
 */
export function foldableRanges(nodes: readonly OutlineNode[], text: string, toText: (sourceOffset: number) => number = o => o): Foldable[] {
  const result: Foldable[] = [];
  for (const n of nodes) {
    if (n.sourceStart === undefined || n.sourceLength === undefined) continue;
    const start = toText(n.sourceStart);
    const end = toText(n.sourceStart + n.sourceLength);
    if (end > text.length || !text.slice(start, end).includes('\n')) continue;
    const name = /^<([\w:.-]+)/.exec(text.slice(start, start + 200))?.[1];
    if (!name) continue;
    result.push({ componentId: n.componentId, start, end, placeholder: `<${name} …>`, line: lineOf(text, start) });
  }

  return result.sort((a, b) => a.start - b.start || b.end - a.end);
}

function lineOf(text: string, offset: number): number {
  let line = 0;
  for (let i = text.indexOf('\n'); i >= 0 && i < offset; i = text.indexOf('\n', i + 1)) line++;
  return line;
}

/** Where the common prefix and suffix of two texts end: what changed is old[start, oldEnd) → new[start, newEnd). */
export function textChange(before: string, after: string): { start: number; oldEnd: number; newEnd: number } {
  let start = 0;
  const max = Math.min(before.length, after.length);
  while (start < max && before.charCodeAt(start) === after.charCodeAt(start)) start++;
  let suffix = 0;
  while (suffix < max - start && before.charCodeAt(before.length - 1 - suffix) === after.charCodeAt(after.length - 1 - suffix)) suffix++;
  return { start, oldEnd: before.length - suffix, newEnd: after.length - suffix };
}

/**
 * The pane's text with folds: the whole text (LF) and what the textarea shows, each fold replaced by its placeholder.
 * Offsets map both ways; an offset inside a fold shows at its placeholder. Nested folds stay folded inside an outer
 * one and show again when it is unfolded.
 */
export class FoldedText {
  private shown: { fold: Fold; at: number }[] = [];
  private viewText = '';

  constructor(private fullText: string, private foldList: Fold[] = []) {
    this.build();
  }

  /** The whole text. */
  get full(): string {
    return this.fullText;
  }

  /** What the textarea shows. */
  get view(): string {
    return this.viewText;
  }

  /** Every fold, outer and nested, by start. */
  get folds(): readonly Fold[] {
    return this.foldList;
  }

  /** The folds shown as placeholders, with where each placeholder starts in the view. */
  get placeholders(): readonly { fold: Fold; at: number }[] {
    return this.shown;
  }

  /** Folds a range (an element). */
  fold(range: Fold): void {
    if (this.foldList.some(f => f.start === range.start && f.end === range.end)) return;
    this.foldList.push({ start: range.start, end: range.end, placeholder: range.placeholder });
    this.build();
  }

  /** Unfolds folds: those the predicate picks. */
  unfold(which: (fold: Fold) => boolean): boolean {
    const before = this.foldList.length;
    this.foldList = this.foldList.filter(f => !which(f));
    if (this.foldList.length === before) return false;
    this.build();
    return true;
  }

  /** A view offset as an offset of the whole text (inside a placeholder: the fold's start). */
  toFull(viewOffset: number): number {
    let shift = 0;
    for (const { fold, at } of this.shown) {
      if (viewOffset <= at) break;
      if (viewOffset < at + fold.placeholder.length) return fold.start;
      shift += fold.end - fold.start - fold.placeholder.length;
    }

    return viewOffset + shift;
  }

  /** An offset of the whole text as a view offset (inside a fold: its placeholder's start). */
  toView(fullOffset: number): number {
    let shift = 0;
    for (const { fold, at } of this.shown) {
      if (fullOffset <= fold.start) break;
      if (fullOffset < fold.end) return at;
      shift += fold.end - fold.start - fold.placeholder.length;
    }

    return fullOffset - shift;
  }

  /** The whole text a view range shows (a placeholder in it is its hidden text), as a copy takes it. */
  fullSlice(viewStart: number, viewEnd: number): string {
    const inside = this.shown.find(({ fold, at }) => viewEnd > at && viewEnd < at + fold.placeholder.length);
    return this.fullText.slice(this.toFull(viewStart), inside ? inside.fold.end : this.toFull(viewEnd));
  }

  /** The shown fold whose placeholder a view range touches (a caret strictly inside, or a range overlapping it). */
  placeholderIn(start: number, end: number): Fold | undefined {
    return this.shown.find(({ fold, at }) => start === end ? start > at && start < at + fold.placeholder.length : start < at + fold.placeholder.length && end > at)?.fold;
  }

  /**
   * Takes what the textarea shows after typing: the placeholders are found again (where they were, or moved by the
   * change) and the whole text is rebuilt around their hidden text. Returns the folds whose placeholder is gone (the
   * text is then left as it was; the caller puts the view back).
   */
  applyView(view: string, hint?: number): Fold[] {
    // Where the edit was made (the caret before it), when known: text equal to a placeholder pasted right before it
    // is then the new text, and the placeholder the one that moved.
    const diff = textChange(this.viewText, view);
    const change = { ...diff, start: hint === undefined ? diff.start : Math.min(diff.start, Math.max(0, hint)) };
    const delta = view.length - this.viewText.length;
    const found: { fold: Fold; at: number }[] = [];
    const lost: Fold[] = [];
    for (const { fold, at } of this.shown) {
      const length = fold.placeholder.length;
      const candidates = at + length <= change.start ? [at, at + delta] : [at + delta, at];
      const where = candidates.find(c => c >= 0 && view.startsWith(fold.placeholder, c) && (found.length === 0 || c >= found[found.length - 1]!.at + found[found.length - 1]!.fold.placeholder.length));
      if (where === undefined) lost.push(fold);
      else found.push({ fold, at: where });
    }

    if (lost.length > 0) return lost;
    let full = '';
    let from = 0;
    const moved = new Map<Fold, number>();
    for (const { fold, at } of found) {
      full += view.slice(from, at);
      moved.set(fold, full.length - fold.start);
      full += this.fullText.slice(fold.start, fold.end);
      from = at + fold.placeholder.length;
    }

    full += view.slice(from);
    // Every fold moves with the shown fold it is in, or by the text before it.
    const outer = (f: Fold): Fold | undefined => found.find(s => s.fold.start <= f.start && f.end <= s.fold.end)?.fold;
    const fullChange = textChange(this.fullText, full);
    this.foldList = this.foldList.flatMap(f => {
      const container = outer(f);
      if (container) return [{ ...f, start: f.start + moved.get(container)!, end: f.end + moved.get(container)! }];
      return f.end <= fullChange.start ? [f] : [];
    });
    this.fullText = full;
    this.build();
    return [];
  }

  /**
   * Takes a new whole text (a designer edit, undo, another client): folds before or after the change move with it,
   * folds the change touches open.
   */
  setFull(full: string): void {
    if (full === this.fullText) return;
    const change = textChange(this.fullText, full);
    const delta = full.length - this.fullText.length;
    this.foldList = this.foldList.flatMap(f => {
      if (f.end <= change.start) return [f];
      if (f.start >= change.oldEnd) return [{ ...f, start: f.start + delta, end: f.end + delta }];
      return [];
    });
    this.fullText = full;
    this.build();
  }

  private build(): void {
    this.foldList.sort((a, b) => a.start - b.start || b.end - a.end);
    this.shown = [];
    let view = '';
    let from = 0;
    for (const fold of this.foldList) {
      if (fold.start < from) continue; // inside a fold already shown
      view += this.fullText.slice(from, fold.start);
      this.shown.push({ fold, at: view.length });
      view += fold.placeholder;
      from = fold.end;
    }

    this.viewText = view + this.fullText.slice(from);
  }
}

// ------------------------------------------------------------ completion (Phase 16f)

/** The items that match what was typed: those starting with it first, then those containing it (case ignored). */
export function filterCompletions(items: readonly CompletionItem[], typed: string): CompletionItem[] {
  const t = typed.toLowerCase();
  const starts = items.filter(i => i.label.toLowerCase().startsWith(t));
  const contains = t.length === 0 ? [] : items.filter(i => !i.label.toLowerCase().startsWith(t) && i.label.toLowerCase().includes(t));
  return [...starts, ...contains];
}

/**
 * Accepting an item: the range of the text it replaces (from the typed part's start to the caret), the text, and
 * where the caret goes (in the item's text, between an attribute's quotes, or after it).
 */
export function completionEdit(replaceStart: number, caret: number, item: CompletionItem): { start: number; end: number; text: string; caret: number } {
  return { start: replaceStart, end: caret, text: item.insertText, caret: replaceStart + (item.caretOffset ?? item.insertText.length) };
}

// ------------------------------------------------------------ the pane's undo history (Phase 16f)

/** A state of the pane's text: the whole text and the caret (an offset of it). */
export interface PaneState {
  full: string;
  caret: number;
}

/** The kinds of edit that go on one step while they continue where the last one stopped, within a second. */
const RUNS = ['insertText', 'deleteContentBackward', 'deleteContentForward'];

/**
 * The XAML pane's own undo history: states of the whole text, so showing or hiding a fold, which rewrites the
 * textarea, never loses it. Typing (or deleting) on where the last edit stopped, within a second, is one step; a drag
 * that moves text (its delete and its drop) is one step; every other edit is a step of its own. The history keeps at
 * most <paramref name="limit"/> characters of text, dropping the oldest steps.
 */
export class PaneHistory {
  private undoStack: PaneState[] = [];
  private redoStack: PaneState[] = [];
  private last: { kind: string; time: number; caret: number } | undefined;
  private size = 0;

  constructor(private readonly limit = 16 * 1024 * 1024, private readonly now: () => number = () => Date.now()) {}

  /** The number of steps that can be undone and redone. */
  get counts(): { undo: number; redo: number } {
    return { undo: this.undoStack.length, redo: this.redoStack.length };
  }

  /** The characters of text the history holds. */
  get characters(): number {
    return this.size;
  }

  /** Records an edit: the state before it, its kind (an input type), and the caret after it. */
  record(before: PaneState, kind: string, caretAfter: number): void {
    const now = this.now();
    const last = this.last;
    const recent = last !== undefined && now - last.time < 1000;
    const goesOn = recent && last.kind === kind && RUNS.includes(kind) && last.caret === before.caret;
    const dragMove = recent && last.kind === 'deleteByDrag' && kind === 'insertFromDrop';
    if (!goesOn && !dragMove) this.push(this.undoStack, before);
    this.clearRedo();
    this.last = { kind, time: now, caret: caretAfter };
  }

  /** The state to go back to (the current one goes to redo), or undefined. */
  undo(current: PaneState): PaneState | undefined {
    const state = this.undoStack.pop();
    if (!state) return undefined;
    this.size -= state.full.length;
    this.push(this.redoStack, current);
    this.last = undefined;
    return state;
  }

  /** The state to go forward to (the current one goes to undo), or undefined. */
  redo(current: PaneState): PaneState | undefined {
    const state = this.redoStack.pop();
    if (!state) return undefined;
    this.size -= state.full.length;
    this.push(this.undoStack, current);
    this.last = undefined;
    return state;
  }

  /** Ends the next edit's chance to join the last one (the caret moved, a composition ended). */
  break(): void {
    this.last = undefined;
  }

  /** Forgets everything (a change from elsewhere). */
  clear(): void {
    this.undoStack = [];
    this.redoStack = [];
    this.last = undefined;
    this.size = 0;
  }

  private clearRedo(): void {
    for (const s of this.redoStack) this.size -= s.full.length;
    this.redoStack = [];
  }

  private push(stack: PaneState[], state: PaneState): void {
    stack.push(state);
    this.size += state.full.length;
    // Over the limit: the oldest undo steps go; the newest one always stays.
    while (this.size > this.limit && this.undoStack.length > 1) this.size -= this.undoStack.shift()!.full.length;
  }
}

// ------------------------------------------------------------ layout (Phase 16f)

/** The split view's layout, as Visual Studio's buttons at the splitter set it. */
export interface SplitLayout {
  /** horizontal: the XAML below (or above) the designer; vertical: beside it. */
  orientation: 'horizontal' | 'vertical';
  /** The XAML first: above, or on the left. */
  swapped: boolean;
  /** One pane only: the designer ("Design") or the XAML ("XAML"); none for both. */
  collapsed: 'none' | 'design' | 'xaml';
  /** The designer's share of the room, 0.1 to 0.9. */
  ratio: number;
}

export const DEFAULT_SPLIT_LAYOUT: SplitLayout = { orientation: 'horizontal', swapped: false, collapsed: 'none', ratio: 0.6 };

/** Reads a stored layout; anything missing or wrong falls back to the default. */
export function parseSplitLayout(stored: string | null): SplitLayout {
  let value: Partial<SplitLayout> = {};
  try {
    value = stored ? JSON.parse(stored) as Partial<SplitLayout> : {};
  } catch {
    value = {};
  }

  return {
    orientation: value.orientation === 'vertical' ? 'vertical' : 'horizontal',
    swapped: value.swapped === true,
    collapsed: value.collapsed === 'design' || value.collapsed === 'xaml' ? value.collapsed : 'none',
    ratio: typeof value.ratio === 'number' && Number.isFinite(value.ratio) ? clampRatio(value.ratio) : DEFAULT_SPLIT_LAYOUT.ratio,
  };
}

/** Keeps the designer's share between 10% and 90%. */
export function clampRatio(ratio: number): number {
  return Math.min(0.9, Math.max(0.1, ratio));
}

function escapeHtml(text: string): string {
  return text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}

/** The callbacks of the XAML pane. */
export interface XamlPaneHost {
  /** The user changed the text: the whole document text, in the document's line endings. */
  changed(text: string): void;
  /** The caret moved into an element (its component id). */
  caretIn(componentId: string): void;
  /** Completion at an offset of a text (the pane's whole text, in the document's line endings); explicit for Ctrl+Space. */
  complete?(offset: number, text: string, explicit?: boolean): Promise<XamlCompleteResult>;
  /**
   * Undo and redo are the IDE's (its buffer is the document, and only its own undo makes it clean again): 'keys' when
   * the keys go on to the IDE's keybindings (VS Code), a function when the page sends the command (Visual Studio,
   * Rider). Standalone mode leaves it out: the pane's own history.
   */
  ideHistory?: 'keys' | ((name: 'undo' | 'redo') => void);
}

// A per-user setting (Phase 16f): storage can be unavailable (private windows, blocked storage), and the choice then
// lasts for this page only.
function stored(key: string): string | null {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

function store(key: string, value: string): void {
  try {
    localStorage.setItem(key, value);
  } catch {
    // See stored().
  }
}

const FIND_OPTIONS_KEY = 'wpfnt.designer.xamlFind';
const SPLIT_LAYOUT_KEY = 'wpfnt.designer.splitLayout';

/**
 * The XAML half of the split view (Phase 15c), as in Visual Studio: the document's source with line numbers and
 * colours, editable; typing updates the designer (debounced), the caret selects the element it is in, and the
 * selection on the surface highlights and scrolls to its element. A textarea over a highlighted copy keeps the
 * browser's own editing, undo and IME. Phase 16f adds find and replace, folding and completion without an
 * editor library: the textarea shows the text with folded elements as placeholders (<see cref="FoldedText"/>).
 */
export class XamlPane {
  private readonly gutter: HTMLElement;
  private readonly highlight: HTMLElement;
  private readonly marks: HTMLElement;
  private readonly marker: HTMLElement;
  private readonly scroller: HTMLElement;
  private readonly measure: HTMLElement;
  readonly textarea: HTMLTextAreaElement;
  private endings = new LineEndings('');
  private text = new FoldedText('');
  private nodes: readonly OutlineNode[] = [];
  private foldables: Foldable[] = [];
  private selected: string | undefined;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private lastCaret = -1;
  // The pane's own undo history (Phase 16f): states of the whole text, so folding (which rewrites the
  // textarea) never loses it. Typing in a row is one step.
  private readonly history = new PaneHistory();
  // An input method's composition: one step from its start to its end.
  private composition: PaneState | undefined;
  // When the pane last ran an undo or redo itself (a key): the browser's own undo that may follow is not run again.
  private historyAt = -Infinity;
  private editHint: { kind: string; viewStart: number; caret: number } | undefined;
  private inserting = false;
  private edits = 0;
  private readonly find: FindBar;
  private readonly completion: CompletionList;

  constructor(private readonly root: HTMLElement, private readonly host: XamlPaneHost) {
    root.classList.add('xaml-pane');
    this.gutter = document.createElement('div');
    this.gutter.className = 'xaml-gutter';
    this.scroller = document.createElement('div');
    this.scroller.className = 'xaml-scroller';
    this.marker = document.createElement('div');
    this.marker.className = 'xaml-selected';
    this.marker.hidden = true;
    this.marks = document.createElement('pre');
    this.marks.className = 'xaml-marks';
    this.marks.setAttribute('aria-hidden', 'true');
    this.highlight = document.createElement('pre');
    this.highlight.className = 'xaml-highlight';
    this.highlight.setAttribute('aria-hidden', 'true');
    this.measure = document.createElement('span');
    this.measure.className = 'xaml-measure';
    this.measure.setAttribute('aria-hidden', 'true');
    this.measure.textContent = 'MMMMMMMMMM';
    this.textarea = document.createElement('textarea');
    this.textarea.className = 'xaml-text';
    this.textarea.id = 'xaml-text';
    this.textarea.spellcheck = false;
    this.textarea.wrap = 'off';
    this.textarea.setAttribute('aria-label', 'XAML');
    this.textarea.setAttribute('autocapitalize', 'off');
    this.textarea.setAttribute('autocomplete', 'off');
    this.scroller.append(this.marker, this.marks, this.highlight, this.textarea, this.measure);
    root.append(this.gutter, this.scroller);
    this.find = new FindBar(this);
    this.completion = new CompletionList(this);
    this.scroller.append(this.find.element, this.completion.element);

    this.textarea.addEventListener('beforeinput', e => this.beforeInput(e));
    this.textarea.addEventListener('input', e => {
      if (this.typed(e as InputEvent)) this.completion.typed(e as InputEvent);
    });
    // An input method's composition is one step, recorded when it ends.
    this.textarea.addEventListener('compositionstart', () => {
      this.composition = { full: this.text.full, caret: this.caret };
    });
    this.textarea.addEventListener('compositionend', () => {
      const before = this.composition;
      this.composition = undefined;
      if (before && before.full !== this.text.full) this.history.record(before, 'composition', this.caret);
      this.history.break();
    });
    // A drag of text with a fold in it would drop the placeholder: such a drag does not start (copy and paste take the
    // hidden text).
    this.textarea.addEventListener('dragstart', e => {
      const { selectionStart: start, selectionEnd: end } = this.textarea;
      if (start !== end && this.text.placeholderIn(start, end)) e.preventDefault();
    });
    this.textarea.addEventListener('scroll', () => {
      this.syncScroll();
      // A scrolled list would be away from its caret, so it closes; but a request on its way is kept: the textarea
      // scrolls on its own as the caret follows typing (a new line at the bottom), and that scroll can arrive after the
      // "<" that asked, which then never showed its list.
      if (this.completion.isOpen) this.completion.close();
    });
    for (const type of ['click', 'keyup', 'select'] as const) this.textarea.addEventListener(type, () => this.caretMoved());
    this.textarea.addEventListener('click', () => this.completion.close());
    this.textarea.addEventListener('keydown', e => this.keyDown(e));
    // A copy (or cut) of folded text takes the hidden text, as Visual Studio copies a collapsed region.
    for (const type of ['copy', 'cut'] as const) {
      this.textarea.addEventListener(type, e => {
        const { selectionStart: start, selectionEnd: end } = this.textarea;
        if (start === end || !this.text.placeholderIn(start, end)) return;
        e.preventDefault();
        const text = this.text.fullSlice(start, end);
        e.clipboardData?.setData('text/plain', text);
        if (type === 'cut') {
          const from = this.text.toFull(start);
          this.replaceRange(from, from + text.length, '', from);
        }
      });
    }
    this.textarea.addEventListener('blur', () => {
      this.completion.close();
      this.flush();
    });
    // The gutter's fold toggles.
    this.gutter.addEventListener('mousedown', e => e.preventDefault());
    this.gutter.addEventListener('click', e => {
      const toggle = (e.target as HTMLElement).closest<HTMLElement>('.xaml-fold');
      if (toggle?.dataset.start) this.toggleFold(Number(toggle.dataset.start), Number(toggle.dataset.end));
    });
  }

  /** Whether the user has typed something not sent yet. */
  get pending(): boolean {
    return this.timer !== undefined;
  }

  /** The whole text (LF line endings), folded parts included. */
  get fullText(): string {
    return this.text.full;
  }

  /** The folded ranges (of the whole text). */
  get folds(): readonly Fold[] {
    return this.text.folds;
  }

  /** Goes up with every edit in the pane (typing, its undo and redo): a text read before an edit is stale after it. */
  get version(): number {
    return this.edits;
  }

  /**
   * Shows the document's text (after a designer edit, undo or another client's change); keeps scroll, caret and folds.
   * Ignored while typing is not sent yet (the pane's text is newer).
   */
  setText(source: string): void {
    if (this.pending) return;
    if (source === this.endings.source && this.text.full === this.endings.view) return;
    const { selectionStart, selectionEnd, scrollTop, scrollLeft } = this.textarea;
    const caret = this.text.toFull(selectionStart);
    const caretEnd = this.text.toFull(selectionEnd);
    this.endings = new LineEndings(source);
    if (this.text.full !== this.endings.view) {
      // A change from elsewhere (the designer, its undo, another client) ends the pane's own history, as a reload of
      // the text did before.
      this.history.clear();
    }

    this.text.setFull(this.endings.view);
    this.textarea.value = this.text.view;
    if (document.activeElement === this.textarea) this.textarea.setSelectionRange(this.text.toView(Math.min(caret, this.text.full.length)), this.text.toView(Math.min(caretEnd, this.text.full.length)));
    this.textarea.scrollTop = scrollTop;
    this.textarea.scrollLeft = scrollLeft;
    this.render();
  }

  /** The elements with their source spans (from the outline), after every change. */
  setNodes(nodes: readonly OutlineNode[]): void {
    this.nodes = nodes;
    this.render();
  }

  /** Highlights the primary selection's element and scrolls to it (unless the caret put it there). */
  select(componentId: string | undefined): void {
    this.selected = componentId;
    this.showSelection(document.activeElement !== this.textarea);
  }

  /**
   * Selects a span of the source (Go To Source; Phase 16n) and scrolls it into view. The offsets are the document's
   * (its line endings, nothing folded): folds the span touches are opened first (Phase 16f).
   */
  selectRange(start: number, length: number): void {
    const from = this.endings.toView(start);
    const to = this.endings.toView(start + length);
    this.selectText(from, to, true);
    // The caret is where Go To Source put it: no caret move of the user's selects another element.
    this.lastCaret = this.textarea.selectionStart;
    this.root.dataset.selection = `${start}:${length}`;
  }

  /** Sends what was typed now (before saving or leaving). */
  flush(): void {
    if (this.timer === undefined) return;
    clearTimeout(this.timer);
    this.timer = undefined;
    const text = this.text.full.replace(/\n/g, this.endings.eol);
    if (text === this.endings.source) {
      this.render();
      return;
    }

    this.endings = new LineEndings(text);
    this.host.changed(text);
    this.render();
  }

  /** Opens the find bar (Ctrl+F), or with replace (Ctrl+H). */
  openFind(replace: boolean): void {
    const selected = this.textarea.value.slice(this.textarea.selectionStart, this.textarea.selectionEnd);
    this.find.open(replace, selected.includes('\n') ? '' : selected);
  }

  /** Folds or unfolds the element starting at an offset of the whole text. */
  toggleFold(start: number, end: number): void {
    this.flush();
    if (!this.text.unfold(f => f.start === start && f.end === end)) {
      const foldable = this.foldables.find(f => f.start === start && f.end === end);
      if (!foldable) return;
      this.text.fold(foldable);
    }

    this.showView(this.text.toFull(this.textarea.selectionStart));
  }

  /** Unfolds the folds a range of the whole text touches (a find match, a selection). */
  reveal(start: number, end: number): void {
    const caret = this.text.toFull(this.textarea.selectionStart);
    if (this.text.unfold(f => f.start < end && f.end > start)) this.showView(caret);
  }

  /** Selects a range of the whole text in the textarea (unfolding it) and scrolls it into view. */
  selectText(start: number, end: number, focus: boolean): void {
    this.reveal(start, end);
    if (focus) this.textarea.focus();
    this.textarea.setSelectionRange(this.text.toView(start), this.text.toView(end));
    this.scrollToOffset(this.text.toView(start));
  }

  /** Replaces a range of the whole text as typing would (one input, one undo step), then puts the caret at an offset of the whole text. */
  replaceRange(start: number, end: number, text: string, caret?: number): void {
    this.reveal(start, end);
    this.textarea.focus();
    this.textarea.setSelectionRange(this.text.toView(start), this.text.toView(end));
    this.insert(text, 'replace');

    if (caret !== undefined) {
      const at = this.text.toView(caret);
      this.textarea.setSelectionRange(at, at);
    }
  }

  /** Whether the pane itself is inserting text (a replace, a completion, an indent): not the user's typing. */
  get isInserting(): boolean {
    return this.inserting;
  }

  /** Undoes the pane's last edit (Ctrl+Z in the pane); false when there is none. */
  undo(): boolean {
    if (this.composition) return false;
    this.historyAt = performance.now();
    const state = this.history.undo({ full: this.text.full, caret: this.caret });
    if (!state) return false;
    this.restore(state);
    return true;
  }

  /** Redoes an undone edit (Ctrl+Y, Ctrl+Shift+Z); false when there is none. */
  redo(): boolean {
    if (this.composition) return false;
    this.historyAt = performance.now();
    const state = this.history.redo({ full: this.text.full, caret: this.caret });
    if (!state) return false;
    this.restore(state);
    return true;
  }

  /** The pane's history (for tests and the find bar). */
  get undoCounts(): { undo: number; redo: number } {
    return this.history.counts;
  }

  // Inserts at the selection through the browser's typing path (an input event, sent like typing).
  private insert(text: string, kind: string): void {
    const { selectionStart, selectionEnd } = this.textarea;
    this.inserting = true;
    try {
      this.editHint = { kind, viewStart: selectionStart, caret: this.text.toFull(selectionStart) };
      if (!document.execCommand('insertText', false, text)) {
        this.textarea.setRangeText(text, selectionStart, selectionEnd, 'end');
        this.textarea.dispatchEvent(new Event('input'));
      }
    } finally {
      this.inserting = false;
    }
  }

  private restore(state: { full: string; caret: number }): void {
    this.edits++;
    this.text.setFull(state.full);
    this.completion.close();
    this.showView(Math.min(state.caret, state.full.length));
    this.find.search(false);
    clearTimeout(this.timer);
    this.timer = setTimeout(() => this.flush(), 400);
  }

  /** The selection as offsets of the whole text. */
  get selection(): TextRange {
    return { start: this.text.toFull(this.textarea.selectionStart), end: this.text.toFull(this.textarea.selectionEnd) };
  }

  /** The caret as an offset of the whole text. */
  get caret(): number {
    return this.text.toFull(this.textarea.selectionStart);
  }

  /** The whole text in the document's line endings, with a converter of its offsets (for completion). */
  sourceText(): { text: string; endings: LineEndings } {
    const text = this.text.full.replace(/\n/g, this.endings.eol);
    return { text, endings: new LineEndings(text) };
  }

  /** Where a view offset is drawn, relative to the scroller (for the completion list). */
  caretPoint(viewOffset: number): { x: number; y: number; lineHeight: number } {
    const before = this.textarea.value.slice(0, viewOffset);
    const line = before.split('\n').length - 1;
    const column = viewOffset - (before.lastIndexOf('\n') + 1);
    const style = getComputedStyle(this.textarea);
    const lineHeight = parseFloat(style.lineHeight) || 16;
    const charWidth = this.measure.getBoundingClientRect().width / 10 || 7;
    return {
      x: (parseFloat(style.paddingLeft) || 0) + column * charWidth - this.textarea.scrollLeft,
      y: (parseFloat(style.paddingTop) || 0) + (line + 1) * lineHeight - this.textarea.scrollTop,
      lineHeight,
    };
  }

  /** Re-draws the highlights (after the find bar's matches change). */
  redraw(): void {
    this.render();
  }

  // Escape was the last key: a Tab now moves the focus out of the pane.
  private escaped = false;

  private keyDown(e: KeyboardEvent): void {
    // The input method has the keys while it composes.
    if (e.isComposing || this.composition) return;
    if (this.completion.keyDown(e)) return;
    const ctrl = e.ctrlKey || e.metaKey;
    // Escape, then Tab or Shift+Tab, leaves the pane for the next or previous control, as Tab alone indents.
    const leaving = this.escaped;
    this.escaped = e.key === 'Escape' && !this.find.isOpen;
    if (ctrl && !e.altKey && (e.key.toLowerCase() === 'f' || e.key.toLowerCase() === 'h')) {
      e.preventDefault();
      e.stopPropagation();
      this.openFind(e.key.toLowerCase() === 'h');
    } else if (e.key === 'F3') {
      e.preventDefault();
      this.find.next(e.shiftKey ? -1 : 1, true);
    } else if (ctrl && e.key === ' ') {
      e.preventDefault();
      void this.completion.request(false);
    } else if (ctrl && !e.altKey && (e.key.toLowerCase() === 'z' || e.key.toLowerCase() === 'y') && this.host.ideHistory) {
      // In an IDE the step is undone in its buffer, which then comes back here as the document's text: a pane undo
      // would be a new edit, leaving the IDE's document dirty at its saved text. The browser's own undo of the
      // textarea that the key may also run is not taken as the pane's step.
      const name = e.key.toLowerCase() === 'y' || e.shiftKey ? 'redo' : 'undo';
      this.historyAt = performance.now();
      if (typeof this.host.ideHistory === 'function') {
        e.preventDefault();
        this.host.ideHistory(name);
      }
    } else if (ctrl && !e.altKey && e.key.toLowerCase() === 'z' && !e.shiftKey) {
      e.preventDefault();
      this.undo();
    } else if (ctrl && !e.altKey && (e.key.toLowerCase() === 'y' || (e.key.toLowerCase() === 'z' && e.shiftKey))) {
      e.preventDefault();
      this.redo();
    } else if (e.key === 'Escape' && this.find.isOpen) {
      e.preventDefault();
      e.stopPropagation();
      this.find.close();
    } else if (e.key === 'Tab' && !ctrl && !e.altKey && !leaving) {
      // Tab indents instead of leaving the editor (after Escape it leaves).
      e.preventDefault();
      this.insert('    ', 'indent');
    }
  }

  // Typing into a folded element's placeholder opens it instead (Visual Studio unfolds an edited fold).
  private beforeInput(e: InputEvent): void {
    // The browser's undo (the Edit menu) is the pane's own.
    if (e.inputType === 'historyUndo' || e.inputType === 'historyRedo') {
      e.preventDefault();
      if (this.composition) return;
      if (e.inputType === 'historyUndo') this.undo();
      else this.redo();
      return;
    }

    const { selectionStart: start, selectionEnd: end } = this.textarea;
    const backward = e.inputType.startsWith('delete') && e.inputType.includes('Backward') && start === end;
    const forward = e.inputType.startsWith('delete') && e.inputType.includes('Forward') && start === end;
    const fold = backward ? this.text.placeholderIn(Math.max(0, start - 1), start)
      : forward ? this.text.placeholderIn(start, start + 1)
        : this.text.placeholderIn(start, end);
    if (!this.inserting) {
      const hint = { kind: e.inputType, viewStart: backward ? Math.max(0, start - 1) : start, caret: this.text.toFull(start) };
      this.editHint = hint;
      // An input that does not come (Backspace at the start) must not leave its hint to the next one.
      setTimeout(() => {
        if (this.editHint === hint) this.editHint = undefined;
      });
    }

    if (!fold || !e.cancelable) return;
    e.preventDefault();
    this.editHint = undefined;
    const at = fold.start;
    this.text.unfold(f => f === fold);
    this.showView(at);
  }

  // Takes an input; false when it was not the user's edit (the browser's own undo, put back).
  private typed(e: InputEvent): boolean {
    if (e.inputType === 'historyUndo' || e.inputType === 'historyRedo') {
      // The browser undid by itself (an IDE's Undo command runs execCommand('undo') in the page, with no beforeinput):
      // its change is put back, and the pane's own history takes the step, unless a key of the pane just did.
      this.showView(this.caret);
      if (performance.now() - this.historyAt > 500) {
        if (e.inputType === 'historyUndo') this.undo();
        else this.redo();
      }

      return false;
    }

    const before = this.text.full;
    const hint = this.editHint;
    this.editHint = undefined;
    const lost = this.text.applyView(this.textarea.value, hint?.viewStart);
    if (lost.length > 0) {
      // A placeholder was edited where the browser would not let the pane stop it: put the text back and open the folds.
      const at = lost[0]!.start;
      this.text.unfold(f => lost.includes(f));
      this.showView(at);
      return false;
    }

    this.edits++;
    this.record(before, hint);
    this.render();
    clearTimeout(this.timer);
    this.timer = setTimeout(() => this.flush(), 400);
    return true;
  }

  // An edit is an undo step, unless it goes on typing (or deleting) where the last one stopped, within a second.
  private record(before: string, hint: { kind: string; caret: number } | undefined): void {
    if (before === this.text.full || this.composition) return;
    this.history.record({ full: before, caret: hint?.caret ?? this.caret }, hint?.kind ?? 'edit', this.caret);
  }

  // Shows the folded text again (a fold changed), the caret at an offset of the whole text.
  private showView(caret: number): void {
    const { scrollTop, scrollLeft } = this.textarea;
    this.textarea.value = this.text.view;
    const at = this.text.toView(caret);
    this.textarea.setSelectionRange(at, at);
    this.textarea.scrollTop = scrollTop;
    this.textarea.scrollLeft = scrollLeft;
    this.render();
  }

  private caretMoved(): void {
    const caret = this.textarea.selectionStart;
    if (caret === this.lastCaret || this.pending) return;
    this.lastCaret = caret;
    // At the end of a line or before a space, the caret touches what is before it (the end of a tag).
    const text = this.textarea.value;
    const at = caret > 0 && (caret >= text.length || /\s/.test(text[caret]!)) && !/\s/.test(text[caret - 1]!) ? caret - 1 : caret;
    const node = nodeAt(this.nodes, this.endings.toSource(this.text.toFull(at)));
    if (node && node.componentId !== this.selected) {
      this.selected = node.componentId;
      this.host.caretIn(node.componentId);
    }
  }

  private render(): void {
    const view = this.textarea.value;
    this.highlight.innerHTML = tokenize(view).map(t => t.kind === 'text' ? escapeHtml(t.text) : `<span class="x-${t.kind}">${escapeHtml(t.text)}</span>`).join('') + '\n';
    this.renderMarks(view);
    // Fold toggles only while the outline's spans are those of the text (nothing typed since).
    const inSync = !this.pending && this.text.full === this.endings.view;
    // A span is checked against the text too: the outline can come before or after the text it describes.
    const full = this.text.full;
    this.foldables = inSync ? foldableRanges(this.nodes, full, o => this.endings.toView(o)).filter(f => full[f.end - 1] === '>' && full.startsWith(f.placeholder.slice(0, -3), f.start)) : [];
    this.renderGutter(view);
    this.root.dataset.folds = String(this.text.placeholders.length);
    this.syncScroll();
    this.showSelection(false);
  }

  // The find bar's matches, under the coloured text.
  private renderMarks(view: string): void {
    const matches = this.find.isOpen ? this.find.matches : [];
    if (matches.length === 0) {
      this.marks.textContent = '';
      return;
    }

    let html = '';
    let from = 0;
    matches.forEach((m, i) => {
      if (this.text.toView(m.start) === this.text.toView(m.end)) return; // inside a fold
      const start = this.text.toView(m.start);
      const end = this.text.toView(m.end);
      if (start < from) return;
      html += escapeHtml(view.slice(from, start)) + `<mark${i === this.find.current ? ' class="current"' : ''}>${escapeHtml(view.slice(start, end))}</mark>`;
      from = end;
    });
    this.marks.innerHTML = html + escapeHtml(view.slice(from)) + '\n';
  }

  // Line numbers of the whole text (a folded element's lines are skipped) and fold toggles.
  private renderGutter(view: string): void {
    const full = this.text.full;
    const lines: string[] = [];
    let fullLine = 0;
    let fullAt = 0;
    const viewLines = view.split('\n');
    let viewAt = 0;
    for (const content of viewLines) {
      const start = this.text.toFull(viewAt);
      for (let i = full.indexOf('\n', fullAt); i >= 0 && i < start; i = full.indexOf('\n', i + 1)) fullLine++;
      fullAt = start;
      const lineEnd = this.text.toFull(viewAt + content.length);
      const folded = this.text.placeholders.find(p => p.fold.start >= start && p.fold.start < Math.max(lineEnd, start + 1));
      const foldable = folded ? undefined : this.foldables.find(f => f.start >= start && f.start < lineEnd && !this.text.folds.some(o => o.start < f.start && o.end > f.start));
      const toggle = folded
        ? `<span class="xaml-fold" role="button" aria-label="Unfold" aria-expanded="false" data-start="${folded.fold.start}" data-end="${folded.fold.end}">+</span>`
        : foldable ? `<span class="xaml-fold" role="button" aria-label="Fold" aria-expanded="true" data-start="${foldable.start}" data-end="${foldable.end}">−</span>` : '';
      lines.push(`<div data-line="${fullLine + 1}"><span class="xaml-line" aria-hidden="true">${fullLine + 1}</span>${toggle}</div>`);
      viewAt += content.length + 1;
    }

    const html = lines.join('');
    if (this.gutter.innerHTML !== html) this.gutter.innerHTML = html;
  }

  private syncScroll(): void {
    this.highlight.style.transform = `translate(${-this.textarea.scrollLeft}px, ${-this.textarea.scrollTop}px)`;
    this.marks.style.transform = this.highlight.style.transform;
    this.marker.style.transform = `translateY(${-this.textarea.scrollTop}px)`;
    this.gutter.scrollTop = this.textarea.scrollTop;
  }

  private scrollToOffset(viewOffset: number): void {
    const line = this.textarea.value.slice(0, viewOffset).split('\n').length - 1;
    const lineHeight = parseFloat(getComputedStyle(this.textarea).lineHeight) || 16;
    const top = line * lineHeight;
    const view = this.textarea.clientHeight;
    if (top < this.textarea.scrollTop || top + lineHeight > this.textarea.scrollTop + view) {
      this.textarea.scrollTop = Math.max(0, top - view / 3);
      this.syncScroll();
    }
  }

  // The selected element's lines get a background; scrolls them into view when asked.
  private showSelection(scroll: boolean): void {
    const node = this.nodes.find(n => n.componentId === this.selected);
    if (!node || node.sourceStart === undefined || node.sourceLength === undefined || node.sourceStart + node.sourceLength > this.endings.source.length) {
      this.marker.hidden = true;
      this.root.dataset.selectedLine = '';
      return;
    }

    const full = this.text.full;
    const start = this.endings.toView(node.sourceStart);
    const end = this.endings.toView(node.sourceStart + node.sourceLength);
    // The start tag's lines: up to the first > after the start.
    const tagEnd = full.indexOf('>', start);
    const view = this.textarea.value;
    const viewStart = this.text.toView(start);
    const viewEnd = this.text.toView(tagEnd < 0 || tagEnd > end ? end : tagEnd);
    const firstLine = view.slice(0, viewStart).split('\n').length - 1;
    const lastLine = view.slice(0, viewEnd).split('\n').length - 1;
    const lineHeight = parseFloat(getComputedStyle(this.textarea).lineHeight) || 16;
    const padding = parseFloat(getComputedStyle(this.textarea).paddingTop) || 0;
    this.marker.hidden = false;
    this.marker.style.top = `${padding + firstLine * lineHeight}px`;
    this.marker.style.height = `${(lastLine - firstLine + 1) * lineHeight}px`;
    // The line number is the document's (folded lines count).
    this.root.dataset.selectedLine = String(full.slice(0, start).split('\n').length);
    if (scroll) this.scrollToOffset(viewStart);
  }

  /** @internal The host, for the find bar and the completion list. */
  get paneHost(): XamlPaneHost {
    return this.host;
  }

  /** @internal The scroller the find bar and the completion list sit in. */
  get paneScroller(): HTMLElement {
    return this.scroller;
  }
}

/** The find (and replace) bar of the XAML pane, at its top right as in Visual Studio (Ctrl+F, Ctrl+H). */
class FindBar {
  readonly element: HTMLElement;
  matches: TextRange[] = [];
  current = -1;
  private readonly query: HTMLInputElement;
  private readonly replacement: HTMLInputElement;
  private readonly replaceRow: HTMLElement;
  private readonly count: HTMLElement;
  private readonly options: Record<keyof FindOptions, HTMLButtonElement>;

  constructor(private readonly pane: XamlPane) {
    this.element = document.createElement('div');
    this.element.className = 'xaml-find';
    this.element.setAttribute('role', 'search');
    this.element.setAttribute('aria-label', 'Find and replace');
    this.element.hidden = true;
    const button = (cls: string, label: string, text: string, toggle = false): HTMLButtonElement => {
      const b = document.createElement('button');
      b.type = 'button';
      b.className = cls;
      b.title = label;
      b.setAttribute('aria-label', label);
      if (toggle) b.setAttribute('aria-pressed', 'false');
      b.textContent = text;
      b.addEventListener('mousedown', e => e.preventDefault());
      return b;
    };
    this.query = document.createElement('input');
    this.query.type = 'text';
    this.query.className = 'xaml-find-query';
    this.query.placeholder = 'Find';
    this.query.setAttribute('aria-label', 'Find');
    this.replacement = document.createElement('input');
    this.replacement.type = 'text';
    this.replacement.className = 'xaml-find-replacement';
    this.replacement.placeholder = 'Replace';
    this.replacement.setAttribute('aria-label', 'Replace');
    this.options = {
      matchCase: button('xaml-find-case', 'Match case', 'Aa', true),
      wholeWord: button('xaml-find-word', 'Match whole word', 'ab', true),
      regex: button('xaml-find-regex', 'Use regular expressions', '.*', true),
    };
    this.count = document.createElement('span');
    this.count.className = 'xaml-find-count';
    this.count.setAttribute('aria-live', 'polite');
    const previous = button('xaml-find-previous', 'Previous match (Shift+F3)', '↑');
    const next = button('xaml-find-next', 'Next match (F3)', '↓');
    const close = button('xaml-find-close', 'Close (Escape)', '×');
    const replaceOne = button('xaml-replace-one', 'Replace next', 'Replace');
    const replaceAll = button('xaml-replace-all', 'Replace all', 'All');
    const findRow = document.createElement('div');
    findRow.className = 'xaml-find-row';
    findRow.append(this.query, this.options.matchCase, this.options.wholeWord, this.options.regex, this.count, previous, next, close);
    this.replaceRow = document.createElement('div');
    this.replaceRow.className = 'xaml-find-row';
    this.replaceRow.append(this.replacement, replaceOne, replaceAll);
    this.element.append(findRow, this.replaceRow);

    const saved = parseFindOptions(stored(FIND_OPTIONS_KEY));
    for (const key of Object.keys(this.options) as (keyof FindOptions)[]) {
      this.options[key].setAttribute('aria-pressed', String(saved[key]));
      this.options[key].addEventListener('click', () => {
        this.options[key].setAttribute('aria-pressed', String(this.options[key].getAttribute('aria-pressed') !== 'true'));
        store(FIND_OPTIONS_KEY, JSON.stringify(this.findOptions));
        this.search(true);
      });
    }

    this.query.addEventListener('input', () => this.search(true));
    previous.addEventListener('click', () => this.next(-1, false));
    next.addEventListener('click', () => this.next(1, false));
    close.addEventListener('click', () => this.close());
    replaceOne.addEventListener('click', () => this.replaceNext());
    replaceAll.addEventListener('click', () => this.replaceAll());
    this.element.addEventListener('keydown', e => {
      if (e.key === 'Escape') {
        // Not on to the designer, which would select the parent.
        e.preventDefault();
        e.stopPropagation();
        this.close();
      } else if (e.key === 'F3') {
        e.preventDefault();
        this.next(e.shiftKey ? -1 : 1, false);
      } else if (e.key === 'Enter' && e.target === this.query) {
        e.preventDefault();
        this.next(e.shiftKey ? -1 : 1, false);
      } else if (e.key === 'Enter' && e.target === this.replacement) {
        e.preventDefault();
        if (e.ctrlKey || e.altKey) this.replaceAll();
        else this.replaceNext();
      } else if ((e.ctrlKey || e.metaKey) && (e.key.toLowerCase() === 'f' || e.key.toLowerCase() === 'h')) {
        e.preventDefault();
        this.open(e.key.toLowerCase() === 'h', undefined);
      } else if (this.replaced && (e.ctrlKey || e.metaKey) && !e.altKey && ['z', 'y'].includes(e.key.toLowerCase())) {
        // Right after a replace (nothing typed in the bar since), Ctrl+Z and Ctrl+Y undo and redo it in the pane, as
        // the replace was made from here; once the user types in a box, they are the box's own again.
        e.preventDefault();
        if (e.key.toLowerCase() === 'z' && !e.shiftKey) this.pane.undo();
        else this.pane.redo();
        this.search(false);
      }
    });
    for (const input of [this.query, this.replacement]) input.addEventListener('input', () => {
      this.replaced = false;
    });
    // The pane's text changed (typing, a replace, the designer): the matches follow.
    pane.textarea.addEventListener('input', () => this.search(false));
  }

  get isOpen(): boolean {
    return !this.element.hidden;
  }

  // Whether the bar's last action was a replace, with nothing typed in it since.
  private replaced = false;

  get findOptions(): FindOptions {
    return {
      matchCase: this.options.matchCase.getAttribute('aria-pressed') === 'true',
      wholeWord: this.options.wholeWord.getAttribute('aria-pressed') === 'true',
      regex: this.options.regex.getAttribute('aria-pressed') === 'true',
    };
  }

  open(replace: boolean, text: string | undefined): void {
    this.element.hidden = false;
    this.replaceRow.hidden = !replace;
    this.element.dataset.replace = String(replace);
    if (text) this.query.value = text;
    this.query.focus();
    this.query.select();
    this.search(true);
  }

  close(): void {
    if (!this.isOpen) return;
    this.element.hidden = true;
    this.matches = [];
    this.current = -1;
    this.pane.redraw();
    this.pane.textarea.focus();
  }

  /** Finds the matches again; from the caret when asked (the query or the options changed). */
  search(fromCaret: boolean): void {
    if (!this.isOpen) return;
    const { matches, error } = findMatches(this.pane.fullText, this.query.value, this.findOptions);
    this.matches = matches;
    this.query.setAttribute('aria-invalid', String(error !== undefined));
    this.query.title = error ?? '';
    if (fromCaret || this.current >= matches.length) {
      const caret = this.pane.caret;
      const index = matches.findIndex(m => m.start >= caret);
      this.current = matches.length === 0 ? -1 : index < 0 ? 0 : index;
    }

    this.showCount();
    this.pane.redraw();
  }

  /** Moves to the next (1) or previous (-1) match, wrapping; selects it in the textarea. */
  next(direction: 1 | -1, focusText: boolean): void {
    if (!this.isOpen) {
      if (this.query.value.length === 0) return;
      this.element.hidden = false;
      this.replaceRow.hidden = this.element.dataset.replace !== 'true';
    }

    this.search(false);
    if (this.matches.length === 0) return;
    const caret = this.pane.caret;
    // From the current match (the find bar has the focus, or the match is still what the text has selected), else
    // from the caret.
    const current = this.matches[this.current];
    const selection = this.pane.selection;
    if (current && (!focusText || (selection.start === current.start && selection.end === current.end))) {
      this.current = (this.current + direction + this.matches.length) % this.matches.length;
    } else if (direction === 1) {
      const i = this.matches.findIndex(m => m.start > caret || (m.start === caret && this.current < 0));
      this.current = i < 0 ? 0 : i;
    } else {
      let i = -1;
      this.matches.forEach((m, n) => {
        if (m.start < caret) i = n;
      });
      this.current = i < 0 ? this.matches.length - 1 : i;
    }

    this.show(focusText);
  }

  private show(focusText: boolean): void {
    const match = this.matches[this.current];
    if (!match) return;
    this.pane.selectText(match.start, match.end, focusText);
    this.showCount();
    this.pane.redraw();
  }

  private showCount(): void {
    this.count.textContent = this.matches.length === 0 ? (this.query.value ? 'No results' : '') : `${this.current + 1} of ${this.matches.length}`;
    this.element.dataset.matches = String(this.matches.length);
  }

  // Replaces the current match (selected) and moves to the next, as Visual Studio's Replace Next does.
  private replaceNext(): void {
    this.replaced = true;
    this.search(false);
    const match = this.matches[this.current];
    if (!match) return;
    const text = replacementFor(this.pane.fullText, match, this.query.value, this.replacement.value, this.findOptions);
    this.pane.replaceRange(match.start, match.end, text, match.start + text.length);
    this.search(false);
    const i = this.matches.findIndex(m => m.start >= match.start + text.length);
    this.current = this.matches.length === 0 ? -1 : i < 0 ? 0 : i;
    if (this.current >= 0) this.show(false);
    else this.showCount();
    this.replacement.focus();
  }

  // Replaces every match with one insertion over the span from the first to the last: one undo step.
  private replaceAll(): void {
    this.replaced = true;
    const edit = replaceAllEdit(this.pane.fullText, this.query.value, this.replacement.value, this.findOptions);
    if (!edit) return;
    this.pane.replaceRange(edit.start, edit.end, edit.text, edit.start + edit.text.length);
    this.search(true);
    this.replacement.focus();
  }
}

function parseFindOptions(saved: string | null): FindOptions {
  try {
    const value = saved ? JSON.parse(saved) as Partial<FindOptions> : {};
    return { matchCase: value.matchCase === true, wholeWord: value.wholeWord === true, regex: value.regex === true };
  } catch {
    return { matchCase: false, wholeWord: false, regex: false };
  }
}

/** The completion list (IntelliSense) at the caret: items from the server, filtered as the user types. */
class CompletionList {
  readonly element: HTMLElement;
  private items: CompletionItem[] = [];
  private shown: CompletionItem[] = [];
  private active = 0;
  private replaceStart = -1;
  // What the replaced name has after the caret (</Gr|id>).
  private tail = 0;
  private requestId = 0;
  private requesting = false;
  private soft = false;

  constructor(private readonly pane: XamlPane) {
    this.element = document.createElement('ul');
    this.element.className = 'xaml-completion';
    this.element.id = 'xaml-completion';
    this.element.setAttribute('role', 'listbox');
    this.element.setAttribute('aria-label', 'Completion');
    this.element.hidden = true;
    // A click must not take the focus from the text (leaving it sends the typing).
    this.element.addEventListener('mousedown', e => e.preventDefault());
    this.element.addEventListener('click', e => {
      const li = (e.target as HTMLElement).closest<HTMLElement>('li');
      if (li?.dataset.index) this.accept(Number(li.dataset.index));
    });
  }

  get isOpen(): boolean {
    return !this.element.hidden;
  }

  close(): void {
    this.requestId++;
    this.requesting = false;
    if (this.element.hidden) return;
    this.element.hidden = true;
    this.pane.textarea.removeAttribute('aria-activedescendant');
  }

  /** The keys of an open list: arrows move, Enter and Tab accept, Escape closes. Returns whether the key was taken. */
  keyDown(e: KeyboardEvent): boolean {
    if (!this.isOpen) return false;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      this.soft = false;
      this.active = (this.active + (e.key === 'ArrowDown' ? 1 : -1) + this.shown.length) % this.shown.length;
      this.renderList();
      return true;
    }

    if (e.key === 'Enter' || e.key === 'Tab') {
      // A list that opened by itself with nothing typed yet (after a space) is a suggestion only: Enter and Tab keep
      // their own meaning until an item is chosen with the arrows or something is typed.
      if (this.soft && this.typedText().length === 0) {
        this.close();
        return false;
      }

      e.preventDefault();
      this.accept(this.active);
      return true;
    }

    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      this.close();
      return true;
    }

    return false;
  }

  /** After typing: filters an open list, or opens one after a character that starts something to complete. */
  typed(e: InputEvent): void {
    if (this.isOpen) {
      this.filter();
      if (this.isOpen) return;
    }

    // The pane's own inserts (a replace) open nothing.
    if (this.pane.isInserting) return;
    if (e.inputType !== 'insertText' || !e.data || e.data.length !== 1) return;
    // A character that starts something new (a space, a quote, "<") asks again even with a request on its way: that
    // request's answer is dropped, as the text it completes has ended. Other typing is filtered by the request on its way
    // with the caret it finds when it comes back.
    if (/[<\/ "'{]/.test(e.data)) {
      void this.request(true);
      return;
    }

    if (this.requesting) return;
    const before = this.pane.textarea.value[this.pane.textarea.selectionStart - 2] ?? '';
    if (/[\w]/.test(e.data) && /[<\s"'{\/]/.test(before)) void this.request(true);
  }

  /** Asks the server what completes at the caret; an automatic request shows nothing when nothing matches. */
  async request(auto: boolean): Promise<void> {
    const complete = this.pane.paneHost.complete;
    if (!complete) return;
    const id = ++this.requestId;
    const { text, endings } = this.pane.sourceText();
    const caret = this.pane.caret;
    this.requesting = true;
    let result: XamlCompleteResult;
    try {
      result = await complete.call(this.pane.paneHost, endings.toSource(caret), text, !auto);
    } catch {
      return;
    } finally {
      if (id === this.requestId) this.requesting = false;
    }

    if (id !== this.requestId || document.activeElement !== this.pane.textarea) return;
    this.items = result.items;
    this.replaceStart = endings.toView(result.replaceStart);
    this.tail = Math.max(0, endings.toView(result.replaceStart + result.replaceLength) - caret);
    this.soft = auto;
    if (this.items.length === 0) {
      this.close();
      return;
    }

    this.element.hidden = false;
    this.filter(auto);
  }

  private typedText(): string {
    return this.pane.fullText.slice(this.replaceStart, this.pane.caret);
  }

  private filter(auto = true): void {
    const caret = this.pane.caret;
    const typed = this.typedText();
    if (caret < this.replaceStart || /[^\w:.-]/.test(typed)) {
      this.close();
      return;
    }

    this.shown = filterCompletions(this.items, typed).slice(0, 200);
    if (this.shown.length === 0) {
      if (auto) this.close();
      return;
    }

    this.element.hidden = false;
    this.active = 0;
    this.renderList();
  }

  private renderList(): void {
    this.element.replaceChildren(...this.shown.map((item, i) => {
      const li = document.createElement('li');
      li.id = `xaml-completion-${i}`;
      li.setAttribute('role', 'option');
      li.setAttribute('aria-selected', String(i === this.active));
      li.dataset.index = String(i);
      li.dataset.kind = item.kind;
      li.textContent = item.label;
      if (item.detail) li.title = item.detail;
      return li;
    }));
    this.pane.textarea.setAttribute('aria-activedescendant', `xaml-completion-${this.active}`);
    this.element.children[this.active]?.scrollIntoView({ block: 'nearest' });
    const point = this.pane.caretPoint(this.pane.textarea.selectionStart);
    this.element.style.left = `${Math.max(0, point.x)}px`;
    this.element.style.top = `${Math.max(0, point.y)}px`;
  }

  private accept(index: number): void {
    const item = this.shown[index];
    if (!item) return;
    const edit = completionEdit(this.replaceStart, this.pane.caret + this.tail, item);
    this.close();
    this.pane.replaceRange(edit.start, edit.end, edit.text, edit.caret);
    // An attribute's quotes are open: offer its values, as Visual Studio does.
    if (item.caretOffset !== undefined && item.insertText.endsWith('=""')) void this.request(true);
  }
}

/** The callbacks of the split view's layout. */
export interface SplitViewHost {
  /** The layout changed (the pane may have changed size or visibility). */
  changed?(layout: SplitLayout): void;
}

/**
 * Visual Studio's split buttons at the splitter (Phase 16f): horizontal split, vertical split, swap the panes, collapse
 * one pane (Design or XAML only; a double-click on the splitter restores both), with the splitter's ratio. The layout
 * is the user's, kept in this page's storage, not the document's.
 */
export class SplitView {
  layout: SplitLayout;
  private readonly buttons: Record<'horizontal' | 'vertical' | 'swap' | 'collapse' | 'design' | 'xaml', HTMLButtonElement>;

  constructor(private readonly center: HTMLElement, private readonly bar: HTMLElement, private readonly splitter: HTMLElement, private readonly host: SplitViewHost = {}) {
    this.layout = parseSplitLayout(stored(SPLIT_LAYOUT_KEY));
    const group = document.createElement('div');
    group.className = 'split-buttons';
    group.setAttribute('role', 'group');
    group.setAttribute('aria-label', 'Split view layout');
    const icon = (path: string): string => `<svg viewBox="0 0 16 16" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${path}</svg>`;
    const button = (id: string, label: string, html: string, pressed?: boolean): HTMLButtonElement => {
      const b = document.createElement('button');
      b.type = 'button';
      b.id = id;
      b.className = 'split-button';
      b.title = label;
      b.setAttribute('aria-label', label);
      if (pressed !== undefined) b.setAttribute('aria-pressed', String(pressed));
      b.innerHTML = html;
      return b;
    };
    this.buttons = {
      design: button('split-design', 'Design', 'Design', false),
      xaml: button('split-xaml', 'XAML', 'XAML', false),
      swap: button('split-swap', 'Swap panes', icon('<path d="M5 2v12M2.5 11.5 5 14l2.5-2.5M11 14V2M8.5 4.5 11 2l2.5 2.5"/>')),
      vertical: button('split-vertical', 'Vertical split', icon('<rect x="1.5" y="1.5" width="13" height="13" rx="1"/><path d="M8 1.5v13"/>'), false),
      horizontal: button('split-horizontal', 'Horizontal split', icon('<rect x="1.5" y="1.5" width="13" height="13" rx="1"/><path d="M1.5 8h13"/>'), false),
      collapse: button('split-collapse', 'Collapse pane', icon('<rect x="1.5" y="1.5" width="13" height="13" rx="1"/><path d="M5 7l3 3 3-3"/>'), false),
    };
    group.append(this.buttons.design, this.buttons.xaml, this.buttons.swap, this.buttons.vertical, this.buttons.horizontal, this.buttons.collapse);
    bar.append(group);

    this.buttons.horizontal.addEventListener('click', () => this.set({ orientation: 'horizontal', collapsed: 'none' }));
    this.buttons.vertical.addEventListener('click', () => this.set({ orientation: 'vertical', collapsed: 'none' }));
    this.buttons.swap.addEventListener('click', () => this.set({ swapped: !this.layout.swapped }));
    this.buttons.collapse.addEventListener('click', () => this.set({ collapsed: this.layout.collapsed === 'none' ? 'design' : 'none' }));
    this.buttons.design.addEventListener('click', () => this.set({ collapsed: this.layout.collapsed === 'none' ? 'none' : 'design' }));
    this.buttons.xaml.addEventListener('click', () => this.set({ collapsed: this.layout.collapsed === 'none' ? 'none' : 'xaml' }));

    // Drag the bar (not its buttons), or use the arrow keys on the splitter, to share the room.
    bar.addEventListener('pointerdown', e => {
      if ((e.target as HTMLElement).closest('button') || this.layout.collapsed !== 'none' || e.button !== 0) return;
      e.preventDefault();
      bar.setPointerCapture(e.pointerId);
      const start = this.drag(e.clientX, e.clientY);
      const move = (ev: PointerEvent): void => start(ev.clientX, ev.clientY);
      const up = (): void => {
        bar.removeEventListener('pointermove', move);
        bar.removeEventListener('pointerup', up);
        bar.removeEventListener('pointercancel', up);
        this.save();
      };
      bar.addEventListener('pointermove', move);
      bar.addEventListener('pointerup', up);
      bar.addEventListener('pointercancel', up);
    });
    bar.addEventListener('dblclick', e => {
      if ((e.target as HTMLElement).closest('button')) return;
      this.set({ collapsed: 'none' });
    });
    splitter.addEventListener('keydown', e => {
      const vertical = this.layout.orientation === 'vertical';
      const keys = vertical ? ['ArrowLeft', 'ArrowRight'] : ['ArrowUp', 'ArrowDown'];
      if (!keys.includes(e.key) || this.layout.collapsed !== 'none') return;
      e.preventDefault();
      // The splitter moves with the key; the first pane grows when it moves away from it.
      const step = e.key === keys[1] ? 0.05 : -0.05;
      this.set({ ratio: clampRatio(this.layout.ratio + (this.layout.swapped ? -step : step)) });
    });
    this.apply();
  }

  /** Changes the layout, keeps it, and shows it. */
  set(change: Partial<SplitLayout>): void {
    this.layout = { ...this.layout, ...change, ratio: clampRatio(change.ratio ?? this.layout.ratio) };
    this.save();
    this.apply();
  }

  private save(): void {
    store(SPLIT_LAYOUT_KEY, JSON.stringify(this.layout));
  }

  // A drag from a point: the splitter follows the pointer, the designer and the XAML sharing what they had (the
  // toolbar and the bar keep their size).
  private drag(x0: number, y0: number): (x: number, y: number) => void {
    const vertical = this.layout.orientation === 'vertical';
    const size = (id: string): number => {
      const r = document.getElementById(id)!.getBoundingClientRect();
      return vertical ? r.width : r.height;
    };
    const design = size('workspace');
    const xaml = size('xaml-pane');
    return (x, y) => {
      const moved = (vertical ? x - x0 : y - y0) * (this.layout.swapped ? -1 : 1);
      const total = design + xaml;
      this.layout = { ...this.layout, ratio: total > 0 ? clampRatio((design + moved) / total) : this.layout.ratio };
      this.apply();
    };
  }

  private apply(): void {
    const { orientation, swapped, collapsed, ratio } = this.layout;
    const body = document.body.dataset;
    body.splitOrientation = orientation;
    body.splitSwapped = String(swapped);
    body.splitCollapsed = collapsed;
    this.center.style.setProperty('--split-design', `${ratio}fr`);
    this.center.style.setProperty('--split-xaml', `${1 - ratio}fr`);
    this.splitter.setAttribute('aria-orientation', orientation === 'vertical' ? 'vertical' : 'horizontal');
    this.splitter.setAttribute('aria-valuemin', '10');
    this.splitter.setAttribute('aria-valuemax', '90');
    this.splitter.setAttribute('aria-valuenow', String(Math.round(ratio * 100)));
    this.splitter.setAttribute('aria-valuetext', `Designer ${Math.round(ratio * 100)}%`);
    this.buttons.horizontal.setAttribute('aria-pressed', String(orientation === 'horizontal' && collapsed === 'none'));
    this.buttons.vertical.setAttribute('aria-pressed', String(orientation === 'vertical' && collapsed === 'none'));
    this.buttons.collapse.setAttribute('aria-pressed', String(collapsed !== 'none'));
    this.buttons.collapse.title = collapsed === 'none' ? 'Collapse pane' : 'Expand pane';
    this.buttons.collapse.setAttribute('aria-label', this.buttons.collapse.title);
    this.buttons.design.setAttribute('aria-pressed', String(collapsed === 'design'));
    this.buttons.xaml.setAttribute('aria-pressed', String(collapsed === 'xaml'));
    this.host.changed?.(this.layout);
  }
}
