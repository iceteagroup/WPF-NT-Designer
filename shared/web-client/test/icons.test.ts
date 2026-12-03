// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { ICON_KEYS, iconBody, iconKey } from '../src/icons';

describe('icons', () => {
  it('draws one part of every icon in the product colour (class "a")', () => {
    for (const key of ICON_KEYS) {
      expect(iconBody(key), key).toContain('class="a"');
    }
  });

  it('gives an unknown type the generic element icon', () => {
    expect(iconKey('Vendor.Gauge')).toBe('element');
    expect(iconBody('no-such-icon')).toBe(iconBody('element'));
  });
});
