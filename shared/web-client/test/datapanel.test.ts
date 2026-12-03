// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { dataItemId, expandKey } from '../src/datapanel';

describe('data panel (Phase 16q)', () => {
  it('expands objects at their path and collections of objects at their item, with the current-item step', () => {
    expect(expandKey({ name: 'Customer', typeName: 'Customer', kind: 'object', isReadOnly: false }, 'Customer')).toBe('Customer');
    expect(expandKey({ name: 'Lines', typeName: 'ObservableCollection<OrderLine>', kind: 'collection', itemTypeName: 'OrderLine', isReadOnly: true }, 'Lines')).toBe('Lines/');
    // Collections of plain values and scalars do not expand.
    expect(expandKey({ name: 'Tags', typeName: 'List<string>', kind: 'collection', itemTypeName: 'string', isReadOnly: true }, 'Tags')).toBeUndefined();
    expect(expandKey({ name: 'Number', typeName: 'string', kind: 'scalar', isReadOnly: false }, 'Number')).toBeUndefined();
    // An item member drops with its current-item path, which the server rebases into the item template.
    expect(dataItemId('e0', 'Lines/Product')).toBe('data:e0:Lines/Product');
  });
});
