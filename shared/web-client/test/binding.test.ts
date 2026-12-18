// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { formatBinding, parseBinding, parseExtension, resourceLabel } from '../src/binding';

describe('binding text', () => {
  it('writes the path first, then the source and the options that are set', () => {
    expect(formatBinding({ path: 'Customer.FullName', source: { kind: 'dataContext' } })).toBe('{Binding Customer.FullName}');
    expect(formatBinding({ path: '', source: { kind: 'dataContext' } })).toBe('{Binding}');
    expect(formatBinding({ path: 'Text', source: { kind: 'element', name: 'box' }, mode: 'OneWay' })).toBe('{Binding Text, ElementName=box, Mode=OneWay}');
    expect(formatBinding({ path: 'ActualWidth', source: { kind: 'self' } })).toBe('{Binding ActualWidth, RelativeSource={RelativeSource Self}}');
    expect(formatBinding({ path: 'Title', source: { kind: 'ancestor', type: 'Window', level: 2 } }))
      .toBe('{Binding Title, RelativeSource={RelativeSource AncestorType=Window, AncestorLevel=2}}');
    expect(formatBinding({ path: 'Name', source: { kind: 'resource', key: 'person' }, converter: 'upper', updateSourceTrigger: 'PropertyChanged' }))
      .toBe('{Binding Name, Source={StaticResource person}, UpdateSourceTrigger=PropertyChanged, Converter={StaticResource upper}}');
  });

  it('quotes values that would end or nest an argument, and escapes a format that starts with a brace', () => {
    expect(formatBinding({ path: 'Total', source: { kind: 'dataContext' }, stringFormat: '{0:N2} EUR', fallbackValue: 'n/a', targetNullValue: 'a, b' }))
      .toBe("{Binding Total, StringFormat='{}{0:N2} EUR', FallbackValue=n/a, TargetNullValue='a, b'}");
    expect(formatBinding({ path: 'Total', source: { kind: 'dataContext' }, stringFormat: 'C' })).toBe('{Binding Total, StringFormat=C}');
  });

  it('reads back what it writes, and the usual hand-written forms', () => {
    const specs = [
      { path: 'Customer.FullName', source: { kind: 'dataContext' as const } },
      { path: 'Text', source: { kind: 'element' as const, name: 'box' }, mode: 'TwoWay' },
      { path: 'ActualWidth', source: { kind: 'self' as const } },
      { path: 'Title', source: { kind: 'ancestor' as const, type: 'Window', level: 2 } },
      { path: 'Total', source: { kind: 'dataContext' as const }, stringFormat: '{0:N2} EUR', fallbackValue: 'n/a', converter: 'money' },
    ];
    for (const spec of specs) expect(parseBinding(formatBinding(spec))).toEqual(spec);

    expect(parseBinding('{Binding Path=Name, Mode=OneWay}')).toEqual({ path: 'Name', source: { kind: 'dataContext' }, mode: 'OneWay' });
    expect(parseBinding('{Binding RelativeSource={RelativeSource FindAncestor, AncestorType={x:Type Window}}, Path=Title}'))
      .toEqual({ path: 'Title', source: { kind: 'ancestor', type: 'Window' } });
    expect(parseBinding('{Binding Source={StaticResource person}}')).toEqual({ path: '', source: { kind: 'resource', key: 'person' } });
    expect(parseBinding('{StaticResource brush}')).toBeUndefined();
    expect(parseBinding('Hello')).toBeUndefined();
    expect(parseBinding(undefined)).toBeUndefined();
  });

  it('reads and writes TemplatedParent, PreviousData and the validation settings (Phase 16q)', () => {
    const specs = [
      { path: 'Background', source: { kind: 'templatedParent' as const } },
      { path: 'Total', source: { kind: 'previousData' as const } },
      { path: 'Name', source: { kind: 'dataContext' as const }, delay: '500', validatesOnDataErrors: 'True', validatesOnExceptions: 'True', notifyOnValidationError: 'False' },
    ];
    for (const spec of specs) expect(parseBinding(formatBinding(spec))).toEqual(spec);
    expect(formatBinding(specs[0]!)).toBe('{Binding Background, RelativeSource={RelativeSource TemplatedParent}}');
    expect(formatBinding(specs[1]!)).toBe('{Binding Total, RelativeSource={RelativeSource PreviousData}}');
    expect(formatBinding(specs[2]!)).toBe('{Binding Name, Delay=500, ValidatesOnDataErrors=True, ValidatesOnExceptions=True, NotifyOnValidationError=False}');
    // Hand-written forms: Mode= and a positional mode; neither becomes Self.
    expect(parseBinding('{Binding Path=Width, RelativeSource={RelativeSource Mode=TemplatedParent}}')?.source).toEqual({ kind: 'templatedParent' });
    expect(parseBinding('{Binding RelativeSource={RelativeSource PreviousData}}')?.source).toEqual({ kind: 'previousData' });
    expect(parseBinding('{Binding RelativeSource={RelativeSource Self}}')?.source).toEqual({ kind: 'self' });
  });

  it('keeps every setting of a binding it reads, so writing it back changes nothing (W2)', () => {
    const texts = [
      '{Binding Content, Source={x:Reference ok}, NotifyOnTargetUpdated=True, IsAsync=True}',
      '{Binding Name, Converter={local:Upper}, ConverterParameter={x:Static local:Modes.Short}, ConverterCulture=de-DE}',
      '{Binding Total, FallbackValue={x:Null}, ValidatesOnNotifyDataErrors=False, NotifyOnSourceUpdated=True, BindingGroupName=order}',
      '{Binding XPath=/items, AsyncState=x}',
    ];
    for (const text of texts) expect(formatBinding(parseBinding(text)!)).toBe(text);
    expect(parseBinding('{Binding Content, Source={x:Reference ok}}')?.source).toEqual({ kind: 'markup', text: '{x:Reference ok}' });
    expect(parseBinding('{Binding Source={StaticResource data}}')?.source).toEqual({ kind: 'resource', key: 'data' });
  });

  it('splits markup extensions at the top level only', () => {
    expect(parseExtension("{Binding A, StringFormat='{}{0}, x', Converter={StaticResource c}}")).toEqual({
      name: 'Binding', positional: ['A'], named: [['StringFormat', '{}{0}, x'], ['Converter', '{StaticResource c}']],
    });
    expect(parseExtension('{}{0}')).toBeUndefined();
  });
});

describe('resource suggestions (Phase 16g)', () => {
  it('name the file an application resource is defined in', () => {
    expect(resourceLabel({ typeName: 'UpperCaseConverter' })).toBe('UpperCaseConverter');
    expect(resourceLabel({ typeName: 'UpperCaseConverter', source: 'App.xaml' })).toBe('UpperCaseConverter (App.xaml)');
    expect(resourceLabel({ typeName: 'BoolToVisibility', source: 'Converters.xaml' })).toBe('BoolToVisibility (Converters.xaml)');
  });
});
