# hosts

Thin IDE adapters that launch the designer server and show the shared web client.

| Folder | Contents | Phase |
| --- | --- | --- |
| `vscode/` | VS Code extension, `CustomTextEditorProvider` (see its README) | 10 |
| `rider/` | ReSharper backend plugin + Kotlin frontend (JCEF), see its README | 11 |
| `visualstudio/` | VSIX (editor factory, WebView2, tool windows), see its README | 12 |

`common/` holds the C# shared by the .NET hosts (server launcher, text sync), compiled into each.
