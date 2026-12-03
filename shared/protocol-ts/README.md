# protocol-ts

TypeScript side of the designer protocol.

- `src/protocol.ts`: **generated** from the `*.Designer.Protocol` project by `tools/*.Designer.ProtocolTsGen`.
  Never edit it by hand; CI fails when it is out of date.
- `src/validate.ts`, `src/jsonrpc.ts`, `src/frames.ts`: hand-written runtime helpers (schema validation,
  JSON-RPC 2.0 encoding, binary frame codec).
- `fixtures/`: golden files written by the .NET protocol tests (`WPFNT_UPDATE_GOLDEN=1`) and checked by
  `test/` here, so both languages agree byte for byte.
