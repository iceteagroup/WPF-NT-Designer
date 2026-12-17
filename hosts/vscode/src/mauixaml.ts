// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

// The MAUI XAML files of the workspace, which the WPF NT Designer does not offer itself on: they are the MAUI NT
// Designer's. Their paths are the context key wpfntDesigner.mauiFiles, which the "Open in WPF NT Designer" menus test
// (`resourcePath not in wpfntDesigner.mauiFiles`). A file is MAUI XAML by the MAUI NT Designer's own rule (its
// src/projects.ts isMauiXaml), so the two designers never both offer themselves on one file.
import { readFileSync } from 'fs';
import * as vscode from 'vscode';

/** The context key with the paths of the MAUI XAML files (package.json `when`). */
export const MAUI_FILES_CONTEXT = 'wpfntDesigner.mauiFiles';

const mauiNamespace = 'http://schemas.microsoft.com/dotnet/2021/maui';
const mauiGlobalNamespace = 'http://schemas.microsoft.com/dotnet/maui/global';
const comments = /<!--[\s\S]*?-->/g;

/** The most XAML files looked at in a workspace. */
const limit = 20_000;

/**
 * Whether a XAML text is MAUI XAML: its root element is in MAUI's namespace or MAUI's global one (the default one, or its
 * prefix's), or it has no prefix and no default namespace (MAUI's implicit xmlns). WPF XAML is not.
 */
export function isMauiXaml(text: string): boolean {
  const root = /<(?![?!])([\w.:-]+)((?:[^>"']|"[^"]*"|'[^']*')*)>?/.exec(text.replace(comments, ''));
  if (!root) return false;
  const name = root[1];
  const prefix = name.includes(':') ? name.slice(0, name.indexOf(':')) : '';
  for (const xmlns of root[2].matchAll(/xmlns(?::([\w.-]+))?\s*=\s*(?:"([^"]*)"|'([^']*)')/g)) {
    if ((xmlns[1] ?? '') === prefix) {
      const uri = xmlns[2] ?? xmlns[3];
      return uri === mauiNamespace || uri === mauiGlobalNamespace;
    }
  }
  // No declaration of the root's namespace: MAUI's implicit xmlns (the global namespace) for an unprefixed root.
  return prefix === '';
}

/** Whether a file is MAUI XAML (its first 8 KB, where the root element is); false when it cannot be read. */
export function isMauiXamlFile(file: string): boolean {
  try {
    return isMauiXaml(readFileSync(file).subarray(0, 8192).toString('utf8'));
  } catch {
    return false;
  }
}

export class MauiFiles implements vscode.Disposable {
  private readonly files = new Set<string>();
  private readonly disposables: vscode.Disposable[] = [];

  constructor() {
    const xaml = vscode.workspace.createFileSystemWatcher('**/*.xaml');
    this.disposables.push(
      xaml,
      xaml.onDidCreate(uri => this.update(uri)),
      xaml.onDidChange(uri => this.update(uri)),
      xaml.onDidDelete(uri => this.remove(uri)),
      vscode.workspace.onDidChangeWorkspaceFolders(() => void this.scan()),
    );
    void this.scan();
  }

  /** Whether a file is MAUI XAML: its path is in the set, or (a file the scan did not reach) it reads as MAUI XAML. */
  has(uri: vscode.Uri): boolean {
    return this.files.has(uri.fsPath) || (uri.scheme === 'file' && isMauiXamlFile(uri.fsPath));
  }

  dispose(): void {
    for (const d of this.disposables) d.dispose();
  }

  private async scan(): Promise<void> {
    const found = await vscode.workspace.findFiles('**/*.xaml', '**/{node_modules,bin,obj,.git}/**', limit);
    this.files.clear();
    for (const uri of found) {
      if (uri.scheme === 'file' && isMauiXamlFile(uri.fsPath)) this.files.add(uri.fsPath);
    }
    await this.publish();
  }

  private update(uri: vscode.Uri): void {
    if (uri.scheme !== 'file') return;
    const was = this.files.has(uri.fsPath);
    const now = isMauiXamlFile(uri.fsPath);
    if (was === now) return;
    if (now) this.files.add(uri.fsPath);
    else this.files.delete(uri.fsPath);
    void this.publish();
  }

  private remove(uri: vscode.Uri): void {
    if (this.files.delete(uri.fsPath)) void this.publish();
  }

  private async publish(): Promise<void> {
    await vscode.commands.executeCommand('setContext', MAUI_FILES_CONTEXT, [...this.files]);
  }
}
