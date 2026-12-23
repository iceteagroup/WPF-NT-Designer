// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { execFileSync } from 'node:child_process';
import { cpSync, existsSync, mkdirSync, mkdtempSync, symlinkSync } from 'node:fs';
import { createServer } from 'node:net';
import { homedir, tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { runTests } from '@vscode/test-electron';

// Runs the extension's tests in a real VS Code (downloaded once into .vscode-test/). On Linux without a display, run
// under xvfb (`xvfb-run -a npm test`). WPFNT_DESIGNER_SERVER points at the built WpfNT.Designer.Server.dll; without it
// the tests use the server bundled in server/ (`npm run package`), which tests the package as shipped.
async function main(): Promise<void> {
  const root = resolve(__dirname, '..', '..');
  const server = process.env.WPFNT_DESIGNER_SERVER;
  if (!server && !existsSync(join(root, 'server', 'WpfNT.Designer.Server.dll'))) {
    throw new Error('Set WPFNT_DESIGNER_SERVER to the built WpfNT.Designer.Server.dll, or bundle it with npm run package.');
  }


  // A copy of the fixture, so the tests' edits and saves never touch the repository.
  const workspace = mkdtempSync(join(tmpdir(), 'wpfnt-vscode-'));
  cpSync(join(root, 'test', 'fixture'), workspace, { recursive: true });
  // The views' project, and the App folder's with App.xaml (Phase 16g): the bundled server loads WPF NT from the
  // project's restore, and a design-time build needs its assets file.
  for (const project of [join(workspace, 'Views.csproj'), join(workspace, 'App', 'App.csproj')]) {
    execFileSync('dotnet', ['restore', project, '-v', 'q'], { stdio: 'inherit' });
  }
  // The designer's settings (Choose Items, toolbox.json) in a folder of the tests' own, so the results never depend
  // on (or change) the toolbox chosen on this machine.
  const settings = mkdtempSync(join(tmpdir(), 'wpfnt-vscode-settings-'));
  // A home folder of the tests' own: the designer server registers its MCP launcher and agent skill in the agents'
  // user configs (~/.claude.json, ~/.copilot, ~/.cursor, ~/.claude/skills…) and Install Templates writes the .NET
  // template engine's ~/.templateengine, none of which may be the user's. NuGet keeps its real package folder.
  const home = mkdtempSync(join(tmpdir(), 'wpfnt-vscode-home-'));
  if (process.platform === 'darwin') {
    // macOS looks for the login keychain under HOME; without one VS Code waits at start for a system dialog.
    mkdirSync(join(home, 'Library'));
    symlinkSync(join(homedir(), 'Library', 'Keychains'), join(home, 'Library', 'Keychains'));
  }
  const isolatedHome = {
    HOME: home,
    USERPROFILE: home,
    DOTNET_CLI_HOME: home,
    NUGET_PACKAGES: process.env.NUGET_PACKAGES ?? join(homedir(), '.nuget', 'packages'),
  };
  // A DevTools port on 127.0.0.1, so a test can drive the designer's webview as a user would (keys in the page).
  const debugPort = await new Promise<number>(resolve => {
    const probe = createServer().listen(0, '127.0.0.1', () => {
      const { port } = probe.address() as { port: number };
      probe.close(() => resolve(port));
    });
  });
  await runTests({
    version: process.env.VSCODE_TEST_VERSION ?? '1.101.2',
    extensionDevelopmentPath: root,
    extensionTestsPath: join(__dirname, 'suite', 'index.js'),
    launchArgs: [workspace, '--disable-extensions', '--disable-workspace-trust', '--skip-welcome', '--skip-release-notes', '--use-inmemory-secretstorage', `--remote-debugging-port=${debugPort}`],
    extensionTestsEnv: { ...(server ? { WPFNT_DESIGNER_SERVER: server } : {}), ...isolatedHome, WPFNT_DESIGNER_SETTINGS_DIR: settings, WPFNT_TEST_DEBUG_PORT: String(debugPort) },
  });
}

main().catch(e => {
  console.error(e instanceof Error ? e.message : e);
  process.exit(1);
});
