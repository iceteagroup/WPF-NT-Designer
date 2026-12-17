// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

// The debug targets (debugtargets.ts): which ones a system offers, the variables each sets, the C# extension's
// configuration each launches, and the readers of dotnet's and WSL's output. npm run test:unit.
import * as assert from 'node:assert';
import {
  availableTargets, contributesCoreclr, coreclrConfiguration, csharpExtensionFor, defaultTarget, desktopFramework, frameworkMajor, hasRequiredSdk,
  hasRuntime, isApplicationProject, parseProperties, parseWslProbe, sdkVersions, targetConfiguration, targetEnvironment,
} from '../../src/debugtargets';

describe('the debug targets', () => {
  it('offers each system its own desktop first, the browser and headless; Windows also Linux through WSL', () => {
    assert.deepStrictEqual(availableTargets('win32'), ['windows', 'wsl', 'browser', 'headless']);
    assert.deepStrictEqual(availableTargets('linux'), ['linux', 'browser', 'headless']);
    assert.deepStrictEqual(availableTargets('darwin'), ['macos', 'browser', 'headless']);
    assert.strictEqual(defaultTarget('win32'), 'windows');
    assert.strictEqual(defaultTarget('darwin'), 'macos');
    assert.deepStrictEqual(targetConfiguration('wsl'), { type: 'wpf-nt', request: 'launch', name: 'WPF NT: Linux (WSL)', target: 'wsl' });
  });

  it('sets the backend, the remote address and MCP', () => {
    assert.deepStrictEqual(targetEnvironment('windows', {}), { WPFNT_PLATFORM: 'Windows' });
    assert.deepStrictEqual(targetEnvironment('linux', {}), {});
    assert.deepStrictEqual(targetEnvironment('wsl', { mcp: true }), { WPF_NT_MCP: '1' });
    assert.deepStrictEqual(targetEnvironment('browser', { remote: '127.0.0.1:8091' }), { WPFNT_PLATFORM: 'Remote', WPFNT_REMOTE: '127.0.0.1:8091' });
    assert.deepStrictEqual(targetEnvironment('headless', {}), { WPFNT_PLATFORM: 'Headless', WPF_NT_MCP: '1' });
    assert.deepStrictEqual(targetEnvironment('headless', { mcp: false, env: { A: 'b' } }), { WPFNT_PLATFORM: 'Headless', A: 'b' });
    assert.deepStrictEqual(targetEnvironment('macos', {}), { WPFNT_PLATFORM: 'MacOS' });
  });

  it("launches the built assembly with the C# extension's debugger, in WSL through a pipe", () => {
    const desktop = coreclrConfiguration({ target: 'windows', name: 'WPF NT: Windows', program: 'C:\\a\\bin\\Debug\\net10.0\\App.dll', project: 'C:\\a\\App.csproj', env: { X: '1' } });
    assert.strictEqual(desktop.type, 'coreclr');
    assert.strictEqual(desktop.program, 'C:\\a\\bin\\Debug\\net10.0\\App.dll');
    assert.deepStrictEqual(desktop.env, { X: '1' });
    assert.strictEqual(desktop.pipeTransport, undefined);
    const wsl = coreclrConfiguration({
      target: 'wsl', name: 'n', program: 'C:\\a\\bin\\App.dll', project: 'C:/a/App.csproj', env: {}, args: ['--x'], noDebug: true,
      wsl: { program: '/mnt/c/a/bin/App.dll', cwd: '/mnt/c/a', dotnet: '/home/u/.dotnet/dotnet', debugger: '/home/u/vsdbg/vsdbg' },
    });
    assert.strictEqual(wsl.program, '/home/u/.dotnet/dotnet');
    assert.deepStrictEqual(wsl.args, ['/mnt/c/a/bin/App.dll', '--x']);
    assert.strictEqual(wsl.cwd, '/mnt/c/a');
    assert.strictEqual(wsl.noDebug, true);
    assert.deepStrictEqual(wsl.pipeTransport, { pipeCwd: 'C:/a', pipeProgram: 'wsl.exe', pipeArgs: ['-e', 'bash', '-c'], debuggerPath: '/home/u/vsdbg/vsdbg' });
    assert.throws(() => coreclrConfiguration({ target: 'wsl', name: 'n', program: 'p', project: 'q', env: {} }));
  });

  it('builds a desktop application for its framework without a platform', () => {
    assert.strictEqual(desktopFramework('net10.0', ''), 'net10.0');
    assert.strictEqual(desktopFramework('', 'net10.0-android;net10.0;net10.0-ios'), 'net10.0');
    assert.strictEqual(desktopFramework(undefined, 'net10.0-android'), 'net10.0-android');
    assert.strictEqual(desktopFramework(undefined, undefined), undefined);
    assert.strictEqual(frameworkMajor('net10.0'), 10);
    assert.strictEqual(frameworkMajor(undefined), undefined);
  });

  it("reads dotnet msbuild's properties and the project's output type", () => {
    assert.deepStrictEqual(parseProperties('C:\\a\\App.dll\r\n', ['TargetPath']), { TargetPath: 'C:\\a\\App.dll' });
    assert.deepStrictEqual(parseProperties(`{\n  "Properties": {\n    "TargetFramework": "",\n    "TargetFrameworks": "net10.0;net10.0-android"\n  }\n}`, ['TargetFramework', 'TargetFrameworks']),
      { TargetFramework: '', TargetFrameworks: 'net10.0;net10.0-android' });
    assert.ok(isApplicationProject('<OutputType>WinExe</OutputType>'));
    assert.ok(isApplicationProject('<OutputType> Exe </OutputType>'));
    assert.ok(!isApplicationProject('<OutputType>Library</OutputType>'));
  });

  it('finds the .NET SDK and runtime the applications need', () => {
    const sdks = sdkVersions('8.0.404 [C:\\Program Files\\dotnet\\sdk]\r\n10.0.100 [C:\\Program Files\\dotnet\\sdk]\r\n');
    assert.deepStrictEqual(sdks, ['8.0.404', '10.0.100']);
    assert.ok(hasRequiredSdk(sdks));
    assert.ok(!hasRequiredSdk(['8.0.404', '9.0.100']));
    assert.ok(!hasRequiredSdk([]));
    assert.ok(hasRuntime('Microsoft.AspNetCore.App 10.0.0 [/x]\nMicrosoft.NETCore.App 10.0.1 [/x]'));
    assert.ok(!hasRuntime('Microsoft.NETCore.App 8.0.1 [/x]'));
  });

  it('knows a C# extension by its coreclr debugger, and which one to install', () => {
    assert.ok(contributesCoreclr({ contributes: { debuggers: [{ type: 'clr' }, { type: 'coreclr' }] } }));
    assert.ok(!contributesCoreclr({ contributes: {} }));
    assert.ok(!contributesCoreclr(undefined));
    assert.strictEqual(csharpExtensionFor('vscode'), 'ms-dotnettools.csharp');
    assert.strictEqual(csharpExtensionFor('vscode-insiders'), 'ms-dotnettools.csharp');
    assert.strictEqual(csharpExtensionFor('vscodium'), 'muhammad-sammy.csharp');
    assert.strictEqual(csharpExtensionFor('cursor'), 'muhammad-sammy.csharp');
  });

  it('reads what WSL has', () => {
    const ready = parseWslProbe('dotnet=/home/u/.dotnet/dotnet\nruntime=Microsoft.NETCore.App 10.0.1 [/home/u/.dotnet/shared/Microsoft.NETCore.App]\ndebugger=/home/u/vsdbg/vsdbg\ndisplay=1\n');
    assert.deepStrictEqual(ready, { dotnet: '/home/u/.dotnet/dotnet', runtime: true, debugger: '/home/u/vsdbg/vsdbg', display: true });
    assert.deepStrictEqual(parseWslProbe('dotnet=\n'), { dotnet: undefined, runtime: false, debugger: undefined, display: false });
    assert.strictEqual(parseWslProbe('dotnet=/usr/bin/dotnet\nruntime=Microsoft.NETCore.App 8.0.1 [/usr/lib]\n').runtime, false);
  });
});
