# shared

The web client and TypeScript protocol of wpf-nt-designer. `iceteagroup/WinForms-NT-Designer` has its own `shared/`,
written separately with another protocol: never copy one over the other. One npm package:

- `protocol-ts/`: TypeScript protocol types **generated** from the `*.Designer.Protocol` project
  (`tools/*.Designer.ProtocolTsGen`), plus JSON-RPC, frame and schema-validation helpers and the golden
  fixtures both languages test against.
- `web-client/`: the TypeScript client that runs in every IDE's webview (and in a browser in standalone mode).

```bash
npm ci
npm run typecheck && npm test   # unit tests (Vitest)
npm run build                   # web-client/dist, served by the server in standalone mode
DESIGNER_SERVER=<path to the built server .dll> npm run e2e   # Playwright against the real server
```

Nothing here names a C# namespace or repository. Changes are made here and are not copied to winforms-nt-designer; `shared.sha256` at the repository root lists every file's hash (`eng/shared-manifest.sh`) and CI checks
this side against it.
