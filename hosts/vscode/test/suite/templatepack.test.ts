// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import * as assert from 'node:assert/strict';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { bundledPack, compareVersions, installedVersion, itemArguments, nameProblem, needsInstall, pack, projectArguments } from '../../src/templatepack';

// The bundled template pack: which version is bundled and installed, when to install it, and the dotnet new arguments.

const LISTED = [
  'Currently installed items:',
  '   Microsoft.DotNet.Common.ProjectTemplates.10.0',
  '      Version: 10.0.100',
  '      Details:',
  '         Author: Microsoft',
  `   ${pack.id}`,
  '      Version: 1.0.0-preview.8',
  '      Details:',
  '         Author: Ice Tea Group',
  '      Uninstall Command:',
  `         dotnet new uninstall ${pack.id}`,
].join('\r\n');

describe('template pack', () => {
  it('reads the installed version from dotnet new uninstall', () => {
    assert.equal(installedVersion(LISTED), '1.0.0-preview.8');
    assert.equal(installedVersion(LISTED.replace(`   ${pack.id}`, `   ${pack.id.toLowerCase()}`)), '1.0.0-preview.8');
    assert.equal(installedVersion('Currently installed items:\n   Other.Templates\n      Version: 2.0.0'), undefined);
    const twice = `${LISTED}\r\n   ${pack.id}\r\n      Version: 1.0.0-preview.10\r\n      Details:`;
    assert.equal(installedVersion(twice), '1.0.0-preview.10');
  });

  it('orders NuGet versions, prereleases by their numbers', () => {
    assert.ok(compareVersions('1.0.0-preview.8', '1.0.0-preview.10') < 0);
    assert.ok(compareVersions('1.0.0-preview.10', '1.0.0-preview.9') > 0);
    assert.ok(compareVersions('1.0.0', '1.0.0-preview.9') > 0);
    assert.ok(compareVersions('1.0.1-preview.1', '1.0.0') > 0);
    assert.equal(compareVersions('1.0.0-preview.8', '1.0.0-preview.8'), 0);
  });

  it('installs when none or an older pack is installed, not a newer one', () => {
    assert.equal(needsInstall(undefined, '1.0.0-preview.8'), true);
    assert.equal(needsInstall('1.0.0-preview.7', '1.0.0-preview.8'), true);
    assert.equal(needsInstall('1.0.0-preview.8', '1.0.0-preview.8'), false);
    assert.equal(needsInstall('1.0.0-preview.9', '1.0.0-preview.8'), false);
  });

  it('finds the newest bundled package', () => {
    const folder = mkdtempSync(join(tmpdir(), 'templates-'));
    try {
      assert.equal(bundledPack(folder), undefined);
      writeFileSync(join(folder, `${pack.id}.1.0.0-preview.9.nupkg`), '');
      writeFileSync(join(folder, `${pack.id}.1.0.0-preview.10.nupkg`), '');
      writeFileSync(join(folder, 'Other.Templates.9.0.0.nupkg'), '');
      assert.deepEqual(bundledPack(folder), { version: '1.0.0-preview.10', path: join(folder, `${pack.id}.1.0.0-preview.10.nupkg`) });
    } finally {
      rmSync(folder, { recursive: true, force: true });
    }
    assert.equal(bundledPack(join(tmpdir(), 'no-such-folder-of-templates')), undefined);
  });

  it('refuses names that are no namespace', () => {
    assert.equal(nameProblem('MyApp'), undefined);
    assert.equal(nameProblem('Contoso.Orders'), undefined);
    assert.ok(nameProblem(''));
    assert.ok(nameProblem('1App'));
    assert.ok(nameProblem('My App'));
    assert.ok(nameProblem('My-App'));
  });

  it('passes the app options to dotnet new, the defaults left out', () => {
    assert.deepEqual(projectArguments(pack.app, 'MyApp', '/work/MyApp', { ui: pack.ui[0].value, platforms: [] }),
      ['new', pack.app, '--name', 'MyApp', '--output', '/work/MyApp']);
    assert.deepEqual(projectArguments(pack.app, 'MyApp', '/work/MyApp', { ui: 'markup', platforms: ['android', 'browser', 'nonsense'] }),
      ['new', pack.app, '--name', 'MyApp', '--output', '/work/MyApp', '--ui', 'markup', '--android', '--browser']);
    const library = pack.projects.find(p => p.shortName !== pack.app)!.shortName;
    assert.deepEqual(projectArguments(library, 'Lib', '/work/Lib', { ui: 'markup', platforms: ['ios'] }),
      ['new', library, '--name', 'Lib', '--output', '/work/Lib']);
    assert.deepEqual(itemArguments(pack.items[0].shortName, 'Thing1', '/work/MyApp'),
      ['new', pack.items[0].shortName, '--name', 'Thing1', '--output', '/work/MyApp']);
  });

  it('lists the app first and every template once', () => {
    assert.equal(pack.projects[0].shortName, pack.app);
    const names = [...pack.projects, ...pack.items].map(t => t.shortName);
    assert.equal(new Set(names).size, names.length);
    assert.ok(names.every(n => n.startsWith(pack.app)));
  });
});
