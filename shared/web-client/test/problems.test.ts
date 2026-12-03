// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { excerpt } from '../src/problems';

describe('the error page', () => {
  it('shows the lines around an error, two before and two after, within the text', () => {
    const text = 'a\r\nb\nc\nd\ne\nf';
    expect(excerpt(text, 1)).toEqual([{ line: 1, text: 'a' }, { line: 2, text: 'b' }, { line: 3, text: 'c' }]);
    expect(excerpt(text, 4).map(r => r.line)).toEqual([2, 3, 4, 5, 6]);
    expect(excerpt(text, 6).map(r => r.line)).toEqual([4, 5, 6]);
    expect(excerpt(text, 0)).toEqual([]);
    expect(excerpt(text, 7)).toEqual([]);
  });
});
