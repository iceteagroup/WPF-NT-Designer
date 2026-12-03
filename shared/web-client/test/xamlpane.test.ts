// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import type { OutlineNode } from '../../protocol-ts/src/protocol';
import type { CompletionItem } from '../../protocol-ts/src/protocol';
import { PaneHistory, clampRatio, completionEdit, DEFAULT_SPLIT_LAYOUT, filterCompletions, findMatches, foldableRanges, FoldedText, LineEndings, nodeAt, parseSplitLayout, replaceAllEdit, replacementFor, textChange, tokenize } from '../src/xamlpane';

describe('tokenize', () => {
  it('colours tags, attributes, values, markup extensions and comments', () => {
    const tokens = tokenize('<Button x:Name="ok" Content="{Binding Name}"/><!-- c -->text');
    expect(tokens.filter(t => t.kind !== 'text').map(t => [t.kind, t.text])).toEqual([
      ['punct', '<'], ['tag', 'Button'], ['attr', 'x:Name'], ['punct', '='], ['value', '"ok"'],
      ['attr', 'Content'], ['punct', '='], ['ext', '"{Binding Name}"'], ['punct', '/>'], ['comment', '<!-- c -->'],
    ]);
    expect(tokens.map(t => t.text).join('')).toBe('<Button x:Name="ok" Content="{Binding Name}"/><!-- c -->text');
  });

  it('keeps every character of half-typed XAML', () => {
    for (const s of ['<Grid', '<Grid Width="10', '<!-- open', '</', '<a b=\'1\'>x</a', 'a < b']) {
      expect(tokenize(s).map(t => t.text).join('')).toBe(s);
    }
  });

  it('treats an escaped brace as a value, not a markup extension', () => {
    expect(tokenize('<T Text="{}{x}"/>').find(t => t.kind === 'value' || t.kind === 'ext')!.kind).toBe('value');
  });
});

describe('LineEndings', () => {
  it('maps offsets between CRLF text and the LF text a textarea holds', () => {
    const e = new LineEndings('ab\r\ncd\r\nef');
    expect(e.view).toBe('ab\ncd\nef');
    expect(e.eol).toBe('\r\n');
    // "c" is at 3 in the view and 4 in the source; "e" at 6 and 8.
    expect(e.toSource(3)).toBe(4);
    expect(e.toSource(6)).toBe(8);
    expect(e.toView(4)).toBe(3);
    expect(e.toView(8)).toBe(6);
    expect(e.toView(0)).toBe(0);
  });

  it('leaves LF text alone', () => {
    const e = new LineEndings('a\nb');
    expect(e.eol).toBe('\n');
    expect(e.toSource(2)).toBe(2);
    expect(e.toView(2)).toBe(2);
  });
});

describe('nodeAt', () => {
  const node = (componentId: string, sourceStart: number, sourceLength: number): OutlineNode =>
    ({ componentId, typeName: 'X', isTabStop: false, acceptsChildren: false, sourceStart, sourceLength });
  const nodes = [node('e0', 0, 100), node('e1', 10, 30), node('e2', 15, 5), node('e3', 50, 10)];

  it('finds the innermost element at an offset', () => {
    expect(nodeAt(nodes, 16)?.componentId).toBe('e2');
    expect(nodeAt(nodes, 12)?.componentId).toBe('e1');
    expect(nodeAt(nodes, 45)?.componentId).toBe('e0');
    expect(nodeAt(nodes, 55)?.componentId).toBe('e3');
    expect(nodeAt(nodes, 100)).toBeUndefined();
  });
});

// Phase 16f: find and replace, folding, completion and the split layout of the XAML pane.

describe('findMatches', () => {
  const text = '<Button Content="ok"/>\n<button x:Name="okButton"/>';
  const plain = { matchCase: false, wholeWord: false, regex: false };

  it('finds every match, ignoring case unless asked', () => {
    expect(findMatches(text, 'button', plain).matches).toEqual([{ start: 1, end: 7 }, { start: 24, end: 30 }, { start: 41, end: 47 }]);
    expect(findMatches(text, 'button', { ...plain, matchCase: true }).matches).toEqual([{ start: 24, end: 30 }]);
  });

  it('matches whole words only when asked', () => {
    expect(findMatches(text, 'ok', plain).matches.map(m => text.slice(m.start, m.end + 1))).toEqual(['ok"', 'okB']);
    expect(findMatches(text, 'ok', { ...plain, wholeWord: true }).matches).toEqual([{ start: 17, end: 19 }]);
  });

  it('takes the query literally, or as a regular expression', () => {
    expect(findMatches('a.b axb', 'a.b', plain).matches).toEqual([{ start: 0, end: 3 }]);
    expect(findMatches('a.b axb', 'a.b', { ...plain, regex: true }).matches).toEqual([{ start: 0, end: 3 }, { start: 4, end: 7 }]);
  });

  it('skips empty matches and reports an invalid pattern', () => {
    expect(findMatches('xaax', 'a*', { ...plain, regex: true }).matches).toEqual([{ start: 1, end: 3 }]);
    const bad = findMatches('x', '(', { ...plain, regex: true });
    expect(bad.matches).toEqual([]);
    expect(bad.error).toBeTruthy();
    expect(findMatches('x', '', plain).matches).toEqual([]);
  });
});

describe('replace', () => {
  const plain = { matchCase: false, wholeWord: false, regex: false };

  it('replaces all matches as one edit from the first match to the last', () => {
    const text = 'a <Button/> b <Button/> c';
    const edit = replaceAllEdit(text, 'Button', 'Label', plain)!;
    expect(edit).toEqual({ start: 3, end: 21, text: 'Label/> b <Label' });
    expect(text.slice(0, edit.start) + edit.text + text.slice(edit.end)).toBe('a <Label/> b <Label/> c');
    expect(replaceAllEdit(text, 'Grid', 'x', plain)).toBeUndefined();
  });

  it('expands groups of a regular expression', () => {
    const options = { ...plain, regex: true };
    const text = 'Width="10" Height="20"';
    expect(replacementFor(text, { start: 0, end: 10 }, '(\\w+)="(\\d+)"', '$1="$2$2" $$ $&', options)).toBe('Width="1010" $ Width="10"');
    const edit = replaceAllEdit(text, '"(\\d+)"', '"{$1}"', options)!;
    expect(text.slice(0, edit.start) + edit.text + text.slice(edit.end)).toBe('Width="{10}" Height="{20}"');
    expect(replacementFor(text, { start: 0, end: 5 }, 'Width', '$1', plain)).toBe('$1');
    // $<name> stays as written without named groups (as String.prototype.replace), and is the group with them.
    expect(replacementFor(text, { start: 0, end: 5 }, 'Width', '$<w>', options)).toBe('$<w>');
    expect(replacementFor(text, { start: 0, end: 5 }, '(?<w>Width)', '[$<w>]', options)).toBe('[Width]');
  });

  it('matches ^ and $ at every line, as Visual Studio\'s find does', () => {
    const options = { ...plain, regex: true };
    expect(findMatches('<A/>\n<B/>\n', '^<', options).matches).toEqual([{ start: 0, end: 1 }, { start: 5, end: 6 }]);
    expect(findMatches('<A/>\n<B/>', '>$', options).matches).toEqual([{ start: 3, end: 4 }, { start: 8, end: 9 }]);
  });
});

describe('folding', () => {
  const text = '<Grid>\n  <StackPanel>\n    <Button/>\n  </StackPanel>\n</Grid>';
  const node = (componentId: string, sourceStart: number, sourceLength: number) =>
    ({ componentId, typeName: 'X', isTabStop: false, acceptsChildren: false, sourceStart, sourceLength });
  const stackStart = text.indexOf('<StackPanel>');
  const stackEnd = text.indexOf('</StackPanel>') + '</StackPanel>'.length;
  const nodes = [node('e0', 0, text.length), node('e1', stackStart, stackEnd - stackStart), node('e2', text.indexOf('<Button'), 9)];

  it('offers the elements spanning more than one line, from the outline', () => {
    const folds = foldableRanges(nodes, text);
    expect(folds.map(f => [f.componentId, f.start, f.end, f.line, f.placeholder])).toEqual([
      ['e0', 0, text.length, 0, '<Grid …>'],
      ['e1', stackStart, stackEnd, 1, '<StackPanel …>'],
    ]);
  });

  it('maps outline (source) offsets of a CRLF file to the pane\'s text', () => {
    const crlf = new LineEndings(text.replace(/\n/g, '\r\n'));
    const crlfNodes = [node('e1', crlf.toSource(stackStart), crlf.toSource(stackEnd) - crlf.toSource(stackStart))];
    expect(foldableRanges(crlfNodes, crlf.view, o => crlf.toView(o)).map(f => [f.start, f.end])).toEqual([[stackStart, stackEnd]]);
  });

  it('shows a fold as its placeholder and maps offsets both ways', () => {
    const [, stack] = foldableRanges(nodes, text);
    const folded = new FoldedText(text, []);
    folded.fold(stack!);
    expect(folded.view).toBe('<Grid>\n  <StackPanel …>\n</Grid>');
    expect(folded.toView(stackStart)).toBe(stackStart);
    expect(folded.toView(stackStart + 5)).toBe(stackStart); // inside the fold: at its placeholder
    expect(folded.toView(stackEnd)).toBe(stackStart + '<StackPanel …>'.length);
    expect(folded.toFull(stackStart + 3)).toBe(stackStart);
    expect(folded.toFull(stackStart + '<StackPanel …>'.length + 1)).toBe(stackEnd + 1);
    expect(folded.placeholderIn(stackStart + 2, stackStart + 2)).toBe(folded.folds[0]);
    expect(folded.placeholderIn(stackStart, stackStart)).toBeUndefined(); // typing before it is fine
  });

  it('rebuilds the whole text from typing outside a fold, byte for byte', () => {
    const [outer, stack] = foldableRanges(nodes, text);
    const folded = new FoldedText(text, []);
    folded.fold(stack!);
    // Typing before and after the placeholder.
    expect(folded.applyView(folded.view.replace('<Grid>', '<Grid x:Name="g">'))).toEqual([]);
    expect(folded.full).toBe(text.replace('<Grid>', '<Grid x:Name="g">'));
    expect(folded.applyView(folded.view.replace('</Grid>', '<!-- end -->\n</Grid>'))).toEqual([]);
    expect(folded.full).toBe(text.replace('<Grid>', '<Grid x:Name="g">').replace('</Grid>', '<!-- end -->\n</Grid>'));
    expect(folded.view).toContain('<StackPanel …>');
    expect(folded.full.slice(folded.folds[0]!.start, folded.folds[0]!.end)).toBe(text.slice(stack!.start, stack!.end));
    // A character equal to the placeholder's own next to it still lands outside the fold.
    const at = folded.view.indexOf('…>') + 2;
    expect(folded.applyView(folded.view.slice(0, at) + '>' + folded.view.slice(at))).toEqual([]);
    expect(folded.full).toContain('</StackPanel>>');
    expect(outer).toBeDefined();
  });

  it('takes a pasted copy of a placeholder right before it as text, the fold moving after it', () => {
    const [, stack] = foldableRanges(nodes, text);
    const folded = new FoldedText(text, []);
    folded.fold(stack!);
    const at = folded.view.indexOf('<StackPanel …>');
    // The paste was made at the placeholder's start (the hint): the first copy is the new text.
    expect(folded.applyView(folded.view.slice(0, at) + '<StackPanel …>' + folded.view.slice(at), at)).toEqual([]);
    expect(folded.full).toBe(text.slice(0, stack!.start) + '<StackPanel …>' + text.slice(stack!.start));
    expect(folded.full.slice(folded.folds[0]!.start, folded.folds[0]!.end)).toBe(text.slice(stack!.start, stack!.end));
  });

  it('copies the hidden text of the folds a selection covers', () => {
    const [, stack] = foldableRanges(nodes, text);
    const folded = new FoldedText(text, []);
    folded.fold(stack!);
    const at = folded.view.indexOf('<StackPanel …>');
    const end = at + '<StackPanel …>'.length;
    expect(folded.fullSlice(0, folded.view.length)).toBe(text);
    expect(folded.fullSlice(at, end)).toBe(text.slice(stack!.start, stack!.end));
    // A selection ending inside a placeholder takes the whole fold; starting inside it, from its start.
    expect(folded.fullSlice(0, at + 3)).toBe(text.slice(0, stack!.end));
    expect(folded.fullSlice(at + 3, end + 1)).toBe(text.slice(stack!.start, stack!.end + 1));
  });

  it('reports a fold whose placeholder was edited and leaves the text alone', () => {
    const [, stack] = foldableRanges(nodes, text);
    const folded = new FoldedText(text, []);
    folded.fold(stack!);
    const lost = folded.applyView(folded.view.replace('<StackPanel …>', '<StackPanel>'));
    expect(lost).toEqual([folded.folds[0]]);
    expect(folded.full).toBe(text);
  });

  it('keeps a nested fold inside an outer one, and shows it again when the outer one opens', () => {
    const [outer, stack] = foldableRanges(nodes, text);
    const folded = new FoldedText(text, []);
    folded.fold(stack!);
    folded.fold(outer!);
    expect(folded.view).toBe('<Grid …>');
    expect(folded.unfold(f => f.start === outer!.start)).toBe(true);
    expect(folded.view).toBe('<Grid>\n  <StackPanel …>\n</Grid>');
  });

  it('moves folds with a change before them and opens folds a change touches', () => {
    const [, stack] = foldableRanges(nodes, text);
    const folded = new FoldedText(text, []);
    folded.fold(stack!);
    folded.setFull(text.replace('<Grid>', '<Grid Width="1">'));
    expect(folded.view).toBe('<Grid Width="1">\n  <StackPanel …>\n</Grid>');
    folded.setFull(folded.full.replace('<Button/>', '<Label/>'));
    expect(folded.folds).toEqual([]);
    expect(folded.view).toBe(folded.full);
  });

  it('finds the changed part of two texts', () => {
    expect(textChange('abcd', 'abXcd')).toEqual({ start: 2, oldEnd: 2, newEnd: 3 });
    expect(textChange('aaa', 'aa')).toEqual({ start: 2, oldEnd: 3, newEnd: 2 });
  });
});

describe('completion', () => {
  const item = (label: string, insertText = label, caretOffset?: number): CompletionItem =>
    ({ kind: 'element', label, insertText, ...(caretOffset === undefined ? {} : { caretOffset }) });
  const items = [item('Border'), item('Button'), item('local:Badge'), item('ToggleButton')];

  it('lists the items starting with what was typed first, then those containing it', () => {
    expect(filterCompletions(items, 'bu').map(i => i.label)).toEqual(['Button', 'ToggleButton']);
    expect(filterCompletions(items, '').map(i => i.label)).toEqual(['Border', 'Button', 'local:Badge', 'ToggleButton']);
    expect(filterCompletions(items, 'local:b').map(i => i.label)).toEqual(['local:Badge']);
  });

  it('replaces the typed part and puts the caret after the item, or between an attribute\'s quotes', () => {
    // <Bu| with the typed part starting after the <.
    const text = '<Grid><Bu';
    const edit = completionEdit(7, 9, items[1]!);
    expect(text.slice(0, edit.start) + edit.text + text.slice(edit.end)).toBe('<Grid><Button');
    expect(edit.caret).toBe(13);
    const attribute = completionEdit(14, 14, item('Width', 'Width=""', 7));
    expect(attribute).toEqual({ start: 14, end: 14, text: 'Width=""', caret: 21 });
  });
});

describe('split layout', () => {
  it('reads a stored layout, falling back to the default for anything wrong', () => {
    expect(parseSplitLayout(null)).toEqual(DEFAULT_SPLIT_LAYOUT);
    expect(parseSplitLayout('not json')).toEqual(DEFAULT_SPLIT_LAYOUT);
    expect(parseSplitLayout('{"orientation":"vertical","swapped":true,"collapsed":"xaml","ratio":0.3}'))
      .toEqual({ orientation: 'vertical', swapped: true, collapsed: 'xaml', ratio: 0.3 });
    expect(parseSplitLayout('{"orientation":"diagonal","collapsed":"all","ratio":5}')).toEqual({ ...DEFAULT_SPLIT_LAYOUT, ratio: 0.9 });
    expect(clampRatio(0)).toBe(0.1);
  });
});

describe('the pane\'s undo history', () => {
  const clock = { t: 0 };
  const history = (limit?: number) => new PaneHistory(limit, () => clock.t);
  const state = (full: string, caret = full.length) => ({ full, caret });

  it('makes typing on where the last edit stopped, within a second, one step', () => {
    clock.t = 0;
    const h = history();
    h.record(state('', 0), 'insertText', 1);
    clock.t = 999;
    h.record(state('a', 1), 'insertText', 2);
    expect(h.counts.undo).toBe(1);
    // A second's pause (exactly) starts a new step.
    clock.t = 1999;
    h.record(state('ab', 2), 'insertText', 3);
    expect(h.counts.undo).toBe(2);
    // Typing elsewhere (the caret moved) starts one too, and so does another kind of edit.
    clock.t = 2000;
    h.record(state('abc', 0), 'insertText', 1);
    expect(h.counts.undo).toBe(3);
    clock.t = 2100;
    h.record(state('xabc', 1), 'deleteContentBackward', 0);
    expect(h.counts.undo).toBe(4);
    expect(h.undo(state('abc', 0))).toEqual(state('xabc', 1));
  });

  it('clears redo with a new edit', () => {
    clock.t = 0;
    const h = history();
    h.record(state('a'), 'insertFromPaste', 2);
    expect(h.undo(state('ab'))).toEqual(state('a'));
    expect(h.counts).toEqual({ undo: 0, redo: 1 });
    h.record(state('a'), 'insertFromPaste', 2);
    expect(h.counts).toEqual({ undo: 1, redo: 0 });
    expect(h.redo(state('ac'))).toBeUndefined();
  });

  it('makes a drag that moves text one step', () => {
    clock.t = 0;
    const h = history();
    h.record(state('abc', 1), 'deleteByDrag', 1);
    clock.t = 10;
    h.record(state('ac', 2), 'insertFromDrop', 3);
    expect(h.counts.undo).toBe(1);
    expect(h.undo(state('acb'))).toEqual(state('abc', 1));
  });

  it('keeps at most its limit of characters, dropping the oldest steps', () => {
    clock.t = 0;
    const h = history(10);
    h.record(state('1234'), 'replace', 0);
    h.record(state('5678'), 'replace', 0);
    expect(h.characters).toBe(8);
    h.record(state('9abc'), 'replace', 0);
    expect(h.counts.undo).toBe(2);
    expect(h.characters).toBe(8);
    expect(h.undo(state('x'))).toEqual(state('9abc'));
    expect(h.undo(state('9abc'))).toEqual(state('5678'));
    expect(h.undo(state('5678'))).toBeUndefined();
    // One step larger than the limit is still kept (the newest always stays).
    h.clear();
    h.record(state('0123456789abcdef'), 'replace', 0);
    expect(h.counts.undo).toBe(1);
  });
});
