// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import type { UserSnapLine } from '../../protocol-ts/src/protocol';
import { lineAt } from '../src/usersnaplines';

describe('the snap line under a press on a ruler', () => {
  const lines: UserSnapLine[] = [
    { orientation: 'vertical', position: 100 },
    { orientation: 'vertical', position: 106 },
    { orientation: 'horizontal', position: 50 },
  ];

  it('is the nearest one of the ruler, within a few screen pixels at every zoom', () => {
    expect(lineAt(lines, 'vertical', 102, 1)).toBe(lines[0]);
    expect(lineAt(lines, 'vertical', 104, 1)).toBe(lines[1]);
    expect(lineAt(lines, 'vertical', 50, 1)).toBeUndefined();
    expect(lineAt(lines, 'horizontal', 54, 1)).toBe(lines[2]);
    expect(lineAt(lines, 'horizontal', 54, 2)).toBeUndefined();
  });
});
