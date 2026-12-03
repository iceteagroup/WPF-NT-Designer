// XAML views in the Explorer: a badge on each .xaml the designer opens (a Window, Page or UserControl root), with a
// tooltip, on Explorer rows and editor tabs. VS Code gives file icons to the icon theme only, so a decoration marks them
// instead, as the WinForms NT Designer marks its forms. The badge is a diamond in a diamond (U+25C8), the WPF NT mark,
// in the colour wpfNT.viewBadge; WinForms NT uses a square in a square (U+25A3). Setting wpfNT.designer.viewBadge turns
// it off.
import { promises as fs } from 'node:fs';
import * as vscode from 'vscode';

export const viewBadge = '◈';
export const viewTooltip = 'XAML view: opens in the WPF NT Designer';

/** The root elements the designer opens (an Application or a ResourceDictionary is not a view). */
const viewRoots = new Set(['Window', 'Page', 'UserControl']);

/** The root element's local name of a XAML text (the first element after the prolog and comments), or undefined. */
export function rootElement(text: string): string | undefined {
  const match = /<(?![?!])([\w.:-]+)/.exec(text.replace(/<!--[\s\S]*?-->/g, ''));
  return match ? match[1].split(':').pop() : undefined;
}

/** Whether a XAML text is a view the designer opens. */
export function isView(text: string): boolean {
  const root = rootElement(text);
  return root !== undefined && viewRoots.has(root);
}

export function viewBadgeEnabled(): boolean {
  return vscode.workspace.getConfiguration('wpfNT.designer').get<boolean>('viewBadge') ?? true;
}

export class ViewDecorationProvider implements vscode.FileDecorationProvider, vscode.Disposable {
  private readonly changed = new vscode.EventEmitter<vscode.Uri | vscode.Uri[] | undefined>();
  private readonly disposables: vscode.Disposable[] = [this.changed];

  readonly onDidChangeFileDecorations = this.changed.event;

  constructor() {
    // A view's root can change when it is saved; the setting turns every badge on or off.
    const watcher = vscode.workspace.createFileSystemWatcher('**/*.xaml', true, false, true);
    this.disposables.push(
      watcher,
      watcher.onDidChange(uri => this.changed.fire(uri)),
      vscode.workspace.onDidChangeConfiguration(e => {
        if (e.affectsConfiguration('wpfNT.designer.viewBadge')) this.changed.fire(undefined);
      }),
    );
  }

  async provideFileDecoration(uri: vscode.Uri): Promise<vscode.FileDecoration | undefined> {
    if (!uri.path.toLowerCase().endsWith('.xaml') || !viewBadgeEnabled()) return undefined;
    let text: string;
    if (uri.scheme !== 'file') {
      // A remote workspace (Remote SSH, WSL) or another file system: read through VS Code, whole, as there is no
      // partial read there.
      try {
        text = Buffer.from(await vscode.workspace.fs.readFile(uri)).toString('utf8', 0, 4096);
      } catch {
        return undefined;
      }
      return isView(text) ? new vscode.FileDecoration(viewBadge, viewTooltip, new vscode.ThemeColor('wpfNT.viewBadge')) : undefined;
    }
    try {
      // The root element is in the first lines; a large file is not read whole.
      const file = await fs.open(uri.fsPath, 'r');
      try {
        const buffer = Buffer.alloc(4096);
        const { bytesRead } = await file.read(buffer, 0, buffer.length, 0);
        text = buffer.toString('utf8', 0, bytesRead);
      } finally {
        await file.close();
      }
    } catch {
      return undefined;
    }
    return isView(text) ? new vscode.FileDecoration(viewBadge, viewTooltip, new vscode.ThemeColor('wpfNT.viewBadge')) : undefined;
  }

  dispose(): void {
    for (const d of this.disposables) d.dispose();
  }
}
