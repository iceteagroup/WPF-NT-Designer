// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { Frame } from '../../protocol-ts/src/frames';

/**
 * Frames go to the surface they belong to: the document, or an open editor surface (a dialog, a category editor or an
 * extended editor in the property grid; Phase 16d). The page routes every frame it receives through this map.
 */
export const frameRoutes = new Map<number, (frame: Frame) => void>();

/** Routes a document's frames to a handler, or with no handler stops routing them. */
export function route(documentId: number, handler: ((frame: Frame) => void) | undefined): void {
  if (handler) frameRoutes.set(documentId, handler);
  else frameRoutes.delete(documentId);
}
