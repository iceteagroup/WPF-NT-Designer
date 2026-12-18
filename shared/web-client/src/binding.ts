// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

/** Where a binding reads from (Phase 9d). */
export type BindingSource =
  | { kind: 'dataContext' }
  | { kind: 'element'; name: string }
  | { kind: 'self' }
  /** `RelativeSource TemplatedParent`: the control whose template the element is in (Phase 16q). */
  | { kind: 'templatedParent' }
  /** `RelativeSource PreviousData`: the previous item of an items control's data (Phase 16q). */
  | { kind: 'previousData' }
  | { kind: 'ancestor'; type: string; level?: number }
  | { kind: 'resource'; key: string }
  /** Any other source (`{x:Reference name}`, `{x:Static …}`, a literal), written back as it was. */
  | { kind: 'markup'; text: string };

/** A `{Binding …}` as the binding editor edits it. */
export interface BindingSpec {
  path: string;
  source: BindingSource;
  mode?: string;
  updateSourceTrigger?: string;
  /** A resource key: written as `Converter={StaticResource key}`. */
  converter?: string;
  converterParameter?: string;
  stringFormat?: string;
  fallbackValue?: string;
  targetNullValue?: string;
  /** Milliseconds before a target change updates the source (Phase 16q). */
  delay?: string;
  /** 'True' or 'False' when written (Phase 16q). */
  validatesOnDataErrors?: string;
  validatesOnExceptions?: string;
  notifyOnValidationError?: string;
  /** 'True' or 'False' when written. */
  isAsync?: string;
  notifyOnSourceUpdated?: string;
  notifyOnTargetUpdated?: string;
  validatesOnNotifyDataErrors?: string;
  /** A culture name (en-US) for the converter. */
  converterCulture?: string;
  bindingGroupName?: string;
  /** The named arguments the editor does not model (XPath, AsyncState, …), written back as they were. */
  other?: [string, string][];
}

/** The named arguments the binding editor models; the others are kept in {@link BindingSpec.other}. */
const MODELLED = new Set(['Path', 'Source', 'ElementName', 'RelativeSource', 'Mode', 'UpdateSourceTrigger', 'Converter', 'ConverterParameter',
  'StringFormat', 'FallbackValue', 'TargetNullValue', 'Delay', 'ValidatesOnDataErrors', 'ValidatesOnExceptions', 'NotifyOnValidationError',
  'IsAsync', 'NotifyOnSourceUpdated', 'NotifyOnTargetUpdated', 'ValidatesOnNotifyDataErrors', 'ConverterCulture', 'BindingGroupName']);

/** A markup extension's name without its prefix (`Reference` of `x:Reference`). */
function localName(name: string): string {
  return name.slice(name.indexOf(':') + 1);
}

export const BINDING_MODES = ['TwoWay', 'OneWay', 'OneTime', 'OneWayToSource'] as const;
export const UPDATE_TRIGGERS = ['PropertyChanged', 'LostFocus', 'Explicit'] as const;

/** The parts of a markup extension: its name, positional and named arguments (nested extensions kept whole). */
export function parseExtension(text: string): { name: string; positional: string[]; named: [string, string][] } | undefined {
  const t = text.trim();
  if (t.length < 2 || t[0] !== '{' || t[t.length - 1] !== '}' || t.startsWith('{}')) return undefined;
  const body = t.slice(1, -1).trim();
  let i = 0;
  while (i < body.length && !/[\s,]/.test(body[i]!)) i++;
  const name = body.slice(0, i);
  const positional: string[] = [];
  const named: [string, string][] = [];
  for (const part of splitTopLevel(body.slice(i))) {
    const eq = topLevelEquals(part);
    if (eq < 0) positional.push(unquote(part));
    else named.push([part.slice(0, eq).trim(), namedValue(part.slice(eq + 1))]);
  }

  return { name, positional, named };
}

/** Reads a `{Binding …}` attribute value, or undefined when the value is not a binding. */
export function parseBinding(text: string | undefined): BindingSpec | undefined {
  const ext = text === undefined ? undefined : parseExtension(text);
  if (!ext || ext.name !== 'Binding') return undefined;
  const get = (key: string): string | undefined => ext.named.find(([k]) => k === key)?.[1];
  const spec: BindingSpec = { path: get('Path') ?? ext.positional[0] ?? '', source: { kind: 'dataContext' } };
  const element = get('ElementName');
  const relative = get('RelativeSource');
  const source = get('Source');
  if (element !== undefined) {
    spec.source = { kind: 'element', name: element };
  } else if (relative !== undefined) {
    const r = parseExtension(relative);
    const mode = r?.named.find(([k]) => k === 'Mode')?.[1] ?? r?.positional[0];
    const type = r?.named.find(([k]) => k === 'AncestorType')?.[1];
    const level = r?.named.find(([k]) => k === 'AncestorLevel')?.[1];
    if (type !== undefined || mode === 'FindAncestor') {
      spec.source = { kind: 'ancestor', type: typeName(type ?? ''), ...(level !== undefined ? { level: Number(level) } : {}) };
    } else if (mode === 'TemplatedParent') {
      spec.source = { kind: 'templatedParent' };
    } else if (mode === 'PreviousData') {
      spec.source = { kind: 'previousData' };
    } else {
      spec.source = { kind: 'self' };
    }
  } else if (source !== undefined) {
    // Only Source={StaticResource key} is a resource source; any other source ({x:Reference}, {x:Static}) is kept as written.
    const s = parseExtension(source);
    spec.source = s && localName(s.name) === 'StaticResource'
      ? { kind: 'resource', key: s.positional[0] ?? s.named.find(([k]) => k === 'ResourceKey')?.[1] ?? source }
      : { kind: 'markup', text: source };
  }

  const optional = (key: string, value: string | undefined): void => {
    if (value !== undefined) (spec as unknown as Record<string, string>)[key] = value;
  };
  optional('mode', get('Mode'));
  optional('updateSourceTrigger', get('UpdateSourceTrigger'));
  const converter = get('Converter');
  // A {StaticResource key} converter is its key; inline markup ({local:Upper}) stays as written.
  const converterExtension = converter === undefined ? undefined : parseExtension(converter);
  if (converter !== undefined) spec.converter = converterExtension && localName(converterExtension.name) === 'StaticResource' ? converterExtension.positional[0] ?? converter : converter;
  optional('converterParameter', get('ConverterParameter'));
  optional('stringFormat', stripEscape(get('StringFormat')));
  optional('fallbackValue', get('FallbackValue'));
  optional('targetNullValue', get('TargetNullValue'));
  optional('delay', get('Delay'));
  optional('validatesOnDataErrors', get('ValidatesOnDataErrors'));
  optional('validatesOnExceptions', get('ValidatesOnExceptions'));
  optional('notifyOnValidationError', get('NotifyOnValidationError'));
  optional('isAsync', get('IsAsync'));
  optional('notifyOnSourceUpdated', get('NotifyOnSourceUpdated'));
  optional('notifyOnTargetUpdated', get('NotifyOnTargetUpdated'));
  optional('validatesOnNotifyDataErrors', get('ValidatesOnNotifyDataErrors'));
  optional('converterCulture', get('ConverterCulture'));
  optional('bindingGroupName', get('BindingGroupName'));
  const other = ext.named.filter(([k]) => !MODELLED.has(k));
  if (other.length > 0) spec.other = other;
  return spec;
}

/** Writes a binding as XAML: the path first (positional), then the source, then the options that are set. */
export function formatBinding(spec: BindingSpec): string {
  const parts: string[] = [];
  const path = spec.path.trim();
  if (path !== '') parts.push(path);
  const s = spec.source;
  if (s.kind === 'element') parts.push(`ElementName=${s.name}`);
  else if (s.kind === 'self') parts.push('RelativeSource={RelativeSource Self}');
  else if (s.kind === 'templatedParent') parts.push('RelativeSource={RelativeSource TemplatedParent}');
  else if (s.kind === 'previousData') parts.push('RelativeSource={RelativeSource PreviousData}');
  else if (s.kind === 'ancestor') parts.push(`RelativeSource={RelativeSource AncestorType=${s.type}${s.level && s.level > 1 ? `, AncestorLevel=${s.level}` : ''}}`);
  else if (s.kind === 'resource') parts.push(`Source={StaticResource ${s.key}}`);
  else if (s.kind === 'markup') parts.push(`Source=${argument(s.text)}`);
  if (spec.mode) parts.push(`Mode=${spec.mode}`);
  if (spec.updateSourceTrigger) parts.push(`UpdateSourceTrigger=${spec.updateSourceTrigger}`);
  if (spec.converter) parts.push(`Converter=${spec.converter.trim().startsWith('{') ? spec.converter : `{StaticResource ${spec.converter}}`}`);
  if (spec.converterParameter) parts.push(`ConverterParameter=${argument(spec.converterParameter)}`);
  if (spec.converterCulture) parts.push(`ConverterCulture=${quote(spec.converterCulture)}`);
  if (spec.stringFormat) parts.push(`StringFormat=${quote(spec.stringFormat.startsWith('{') ? `{}${spec.stringFormat}` : spec.stringFormat)}`);
  if (spec.fallbackValue) parts.push(`FallbackValue=${argument(spec.fallbackValue)}`);
  if (spec.targetNullValue) parts.push(`TargetNullValue=${argument(spec.targetNullValue)}`);
  if (spec.delay) parts.push(`Delay=${quote(spec.delay)}`);
  if (spec.validatesOnDataErrors) parts.push(`ValidatesOnDataErrors=${spec.validatesOnDataErrors}`);
  if (spec.validatesOnExceptions) parts.push(`ValidatesOnExceptions=${spec.validatesOnExceptions}`);
  if (spec.notifyOnValidationError) parts.push(`NotifyOnValidationError=${spec.notifyOnValidationError}`);
  if (spec.validatesOnNotifyDataErrors) parts.push(`ValidatesOnNotifyDataErrors=${spec.validatesOnNotifyDataErrors}`);
  if (spec.notifyOnSourceUpdated) parts.push(`NotifyOnSourceUpdated=${spec.notifyOnSourceUpdated}`);
  if (spec.notifyOnTargetUpdated) parts.push(`NotifyOnTargetUpdated=${spec.notifyOnTargetUpdated}`);
  if (spec.isAsync) parts.push(`IsAsync=${spec.isAsync}`);
  if (spec.bindingGroupName) parts.push(`BindingGroupName=${quote(spec.bindingGroupName)}`);
  for (const [key, value] of spec.other ?? []) parts.push(`${key}=${argument(value)}`);
  return parts.length === 0 ? '{Binding}' : `{Binding ${parts.join(', ')}}`;
}

// A value with characters that end or nest an argument is written in single quotes.
function quote(value: string): string {
  return /[,{}=\s']/.test(value) ? `'${value.replace(/'/g, "\\'")}'` : value;
}

// A value of a named argument: a markup extension (`{StaticResource key}`, `{x:Null}`) is written as it is, other text
// quoted where needed. Text that starts with a brace is marked by a `{}` prefix (see namedValue) and written quoted.
function argument(value: string): string {
  if (value.startsWith('{}')) return quote(value.slice(2));
  return value.trim().startsWith('{') ? value : quote(value);
}

// A named argument's value as read: quoted text that starts with a brace keeps the `{}` mark of literal text, so that
// it is not written back as a nested markup extension.
function namedValue(raw: string): string {
  const v = unquote(raw);
  return !raw.trim().startsWith('{') && v.startsWith('{') && !v.startsWith('{}') ? `{}${v}` : v;
}

function unquote(value: string): string {
  const v = value.trim();
  return v.length >= 2 && (v[0] === "'" || v[0] === '"') && v[v.length - 1] === v[0] ? v.slice(1, -1).replace(/\\'/g, "'") : v;
}

function stripEscape(value: string | undefined): string | undefined {
  return value?.startsWith('{}') ? value.slice(2) : value;
}

// {x:Type Window} or Window
function typeName(value: string): string {
  const ext = parseExtension(value);
  return ext ? (ext.positional[0] ?? ext.named.find(([k]) => k === 'TypeName')?.[1] ?? value) : value;
}

function splitTopLevel(text: string): string[] {
  const parts: string[] = [];
  let depth = 0;
  let quoteChar = '';
  let start = 0;
  for (let i = 0; i < text.length; i++) {
    const c = text[i]!;
    if (quoteChar) {
      if (c === '\\') i++;
      else if (c === quoteChar) quoteChar = '';
      continue;
    }

    if (c === "'" || c === '"') quoteChar = c;
    else if (c === '{') depth++;
    else if (c === '}') depth--;
    else if (c === ',' && depth === 0) {
      const piece = text.slice(start, i).trim();
      if (piece) parts.push(piece);
      start = i + 1;
    }
  }

  const last = text.slice(start).trim();
  if (last) parts.push(last);
  return parts;
}

function topLevelEquals(part: string): number {
  let depth = 0;
  for (let i = 0; i < part.length; i++) {
    const c = part[i];
    if (c === '{') depth++;
    else if (c === '}') depth--;
    else if (c === "'" || c === '"') return -1;
    else if (c === '=' && depth === 0) return i;
  }

  return -1;
}

/**
 * The label of a resource in the binding editor's suggestions: its type, and the file it is defined in when that is not
 * this document (App.xaml or a dictionary merged into it, Phase 16g).
 */
export function resourceLabel(resource: { typeName: string; source?: string }): string {
  return resource.source ? `${resource.typeName} (${resource.source})` : resource.typeName;
}
