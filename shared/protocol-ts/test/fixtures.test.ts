// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import { schema } from '../src/protocol';
import { validate } from '../src/validate';

const folder = join(__dirname, '..', 'fixtures', 'messages');
const files = readdirSync(folder).filter(f => f.endsWith('.json')).sort();

describe('message fixtures written by the .NET protocol tests', () => {
  it('cover every protocol type, full and minimal', () => {
    const expected = Object.keys(schema).flatMap(t => [`${t}.full.json`, `${t}.minimal.json`]).sort();
    expect(files).toEqual(expected);
  });

  for (const file of files) {
    const [typeName, variant] = file.split('.') as [string, string];
    it(`${file} matches the generated schema`, () => {
      const text = readFileSync(join(folder, file), 'utf8');
      const value: unknown = JSON.parse(text);
      expect(validate(typeName, value)).toEqual([]);

      // Full fixtures set every member: the schema has no member the .NET side does not write.
      if (variant === 'full') {
        expect(Object.keys(value as object).sort()).toEqual(Object.keys(schema[typeName]!).sort());
      }

      // Round trip: re-serializing gives the same text.
      expect(JSON.stringify(value, null, 2) + '\n').toBe(text);
    });
  }
});

describe('validate', () => {
  it('reports missing, extra and mistyped members', () => {
    const problems = validate('InitializeParams', { protocolVersion: 1.5, theme: 'sepia', host: 'vscode', extra: 1 });
    expect(problems).toEqual([
      'InitializeParams.protocolVersion: expected an integer',
      'InitializeParams.dpr: required member is missing',
      'InitializeParams.theme: expected one of light, dark, highContrast',
      'InitializeParams.extra: not a member of InitializeParams',
    ]);
  });

  it('checks nested objects and arrays', () => {
    expect(validate('ComponentDeleteParams', { documentId: 1, componentIds: ['a', 2] }))
      .toEqual(['ComponentDeleteParams.componentIds[1]: expected a string']);
    expect(validate('SurfaceSizeChangedParams', { documentId: 1, rootBounds: { x: 0, y: 0, width: 1 } }))
      .toEqual(['SurfaceSizeChangedParams.rootBounds.height: required member is missing']);
  });

  it('rejects unknown types and non-objects', () => {
    expect(validate('Nope', {})).toEqual(['Nope: unknown protocol type Nope']);
    expect(validate('Rect', [])).toEqual(['Rect: expected an object of type Rect']);
  });
});
