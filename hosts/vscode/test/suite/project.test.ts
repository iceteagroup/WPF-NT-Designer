// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import * as assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { findProject } from '../../src/server';

// The project a view's designer server is started for: the nearest .csproj or, for a Visual Basic project, .vbproj.
describe('project lookup', () => {
  let root: string;

  beforeEach(() => {
    root = mkdtempSync(join(tmpdir(), 'wpfnt-vscode-project-'));
  });

  afterEach(() => {
    rmSync(root, { recursive: true, force: true });
  });

  function write(...segments: string[]): string {
    const file = join(root, ...segments);
    mkdirSync(join(file, '..'), { recursive: true });
    writeFileSync(file, '');
    return file;
  }

  it('finds a .vbproj above a VB view, and a .csproj first in one folder', () => {
    const view = write('VbApp', 'Views', 'MainWindow.xaml');
    write('VbApp', 'Views', 'MainWindow.xaml.vb');
    const vbproj = write('VbApp', 'VbApp.vbproj');
    assert.equal(findProject(view), vbproj);
    const csproj = write('VbApp', 'Other.csproj');
    assert.equal(findProject(view), csproj);
  });
});
