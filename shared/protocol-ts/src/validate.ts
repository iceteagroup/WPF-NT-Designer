// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { schema, type FieldSchema } from './protocol';

/**
 * Checks a JSON value against a protocol type from the generated schema. Returns the problems found (empty when
 * valid). Unknown members are problems too, so a renamed member on either side is caught.
 */
export function validate(typeName: string, value: unknown): string[] {
  const problems: string[] = [];
  checkObject(typeName, value, typeName, problems);
  return problems;
}

function checkObject(typeName: string, value: unknown, path: string, problems: string[]): void {
  const fields = schema[typeName];
  if (fields === undefined) {
    problems.push(`${path}: unknown protocol type ${typeName}`);
    return;
  }

  if (typeof value !== 'object' || value === null || Array.isArray(value)) {
    problems.push(`${path}: expected an object of type ${typeName}`);
    return;
  }

  const record = value as Record<string, unknown>;
  for (const [name, field] of Object.entries(fields)) {
    const member = record[name];
    if (member === undefined) {
      if (field.optional !== true) {
        problems.push(`${path}.${name}: required member is missing`);
      }
    } else {
      checkField(field, member, `${path}.${name}`, problems);
    }
  }

  for (const name of Object.keys(record)) {
    if (!(name in fields)) {
      problems.push(`${path}.${name}: not a member of ${typeName}`);
    }
  }
}

function checkField(field: FieldSchema, value: unknown, path: string, problems: string[]): void {
  switch (field.kind) {
    case 'integer':
      if (!Number.isInteger(value)) problems.push(`${path}: expected an integer`);
      break;
    case 'number':
      if (typeof value !== 'number' || !Number.isFinite(value)) problems.push(`${path}: expected a number`);
      break;
    case 'string':
      if (typeof value !== 'string') problems.push(`${path}: expected a string`);
      break;
    case 'boolean':
      if (typeof value !== 'boolean') problems.push(`${path}: expected a boolean`);
      break;
    case 'json':
      break;
    case 'enum':
      if (typeof value !== 'string' || !field.values.includes(value)) {
        problems.push(`${path}: expected one of ${field.values.join(', ')}`);
      }
      break;
    case 'object':
      checkObject(field.type, value, path, problems);
      break;
    case 'array':
      if (!Array.isArray(value)) {
        problems.push(`${path}: expected an array`);
      } else {
        value.forEach((item, i) => checkField(field.items, item, `${path}[${i}]`, problems));
      }
      break;
  }
}
