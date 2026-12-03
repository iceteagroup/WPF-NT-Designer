// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import type { Glyph } from '../../protocol-ts/src/protocol';
import { Overlay } from '../src/overlay';


describe('Overlay.marginLabel', () => {
  const pin = (active: boolean, width: number, height: number): Glyph => ({ id: 'e1/pin-left', kind: 'alignmentPin', rect: { x: 0, y: 10, width, height }, componentId: 'e1', isPrimary: true, handle: 'left', active, cursor: 'pointer' });

  it('writes the margin of a pinned side, rounded', () => {
    expect(Overlay.marginLabel(pin(true, 12, 0))).toBe('12');
    expect(Overlay.marginLabel(pin(true, 0, 7.256))).toBe('7.26');
  });

  it('writes nothing for an unpinned side or no gap', () => {
    expect(Overlay.marginLabel(pin(false, 12, 0))).toBeUndefined();
    expect(Overlay.marginLabel(pin(true, 0.2, 0))).toBeUndefined();
  });
});
