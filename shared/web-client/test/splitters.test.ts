// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { draggedWidth, MIN_PANEL_WIDTH } from '../src/splitters';

describe('draggedWidth', () => {
  it('widens a panel toward the design area', () => {
    expect(draggedWidth(160, 40, 'right', 600)).toBe(200);
    expect(draggedWidth(160, -20, 'right', 600)).toBe(140);
    expect(draggedWidth(260, -40, 'left', 600)).toBe(300);
    expect(draggedWidth(260, 40, 'left', 600)).toBe(220);
  });

  it('keeps the width within its limits, the narrowest first', () => {
    expect(draggedWidth(160, -500, 'right', 600)).toBe(MIN_PANEL_WIDTH);
    expect(draggedWidth(260, -900, 'left', 600)).toBe(600);
    expect(draggedWidth(160, 10, 'right', 50)).toBe(MIN_PANEL_WIDTH);
  });
});
