// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

// Binary frames (server to client), little-endian; mirrors the server's FrameCodec:
//   u32 magic 'NTFR'  u16 version  u16 flags  u32 documentId  u32 frameSeq  f32 scale
//   i32 viewportX, viewportY, viewportW, viewportH  u16 rectCount  u8 compression  u8 reserved
//   repeat rectCount: i32 x, y, w, h  u32 payloadLength  payload (BGRA8 premultiplied)

export const FRAME_VERSION = 1;
export const FRAME_HEADER_SIZE = 40;
export const FRAME_RECT_HEADER_SIZE = 20;
const MAGIC = [0x4e, 0x54, 0x46, 0x52]; // 'NTFR'

export const FrameFlags = { none: 0, fullFrame: 1 << 0, preview: 1 << 1, glyphLayer: 1 << 2 } as const;
export const FrameCompression = { none: 0, lz4: 1 } as const;

export interface FrameHeader {
  flags: number;
  documentId: number;
  frameSeq: number;
  scale: number;
  viewportX: number;
  viewportY: number;
  viewportWidth: number;
  viewportHeight: number;
  compression: number;
}

export interface FrameRect {
  x: number;
  y: number;
  width: number;
  height: number;
  /** BGRA8 premultiplied (possibly compressed); a view into the frame buffer. */
  payload: Uint8Array;
}

export interface Frame {
  header: FrameHeader;
  rects: FrameRect[];
}

export class FrameFormatError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'FrameFormatError';
  }
}

export function encodeFrame(header: FrameHeader, rects: readonly FrameRect[]): Uint8Array {
  if (rects.length > 0xffff) throw new FrameFormatError('A frame holds at most 65535 rectangles.');
  let size = FRAME_HEADER_SIZE;
  for (const r of rects) {
    checkRect(r.width, r.height, r.payload.length, header.compression);
    size += FRAME_RECT_HEADER_SIZE + r.payload.length;
  }

  const bytes = new Uint8Array(size);
  const v = new DataView(bytes.buffer);
  bytes.set(MAGIC, 0);
  v.setUint16(4, FRAME_VERSION, true);
  v.setUint16(6, header.flags, true);
  v.setUint32(8, header.documentId, true);
  v.setUint32(12, header.frameSeq, true);
  v.setFloat32(16, header.scale, true);
  v.setInt32(20, header.viewportX, true);
  v.setInt32(24, header.viewportY, true);
  v.setInt32(28, header.viewportWidth, true);
  v.setInt32(32, header.viewportHeight, true);
  v.setUint16(36, rects.length, true);
  v.setUint8(38, header.compression);
  v.setUint8(39, 0);

  let offset = FRAME_HEADER_SIZE;
  for (const r of rects) {
    v.setInt32(offset, r.x, true);
    v.setInt32(offset + 4, r.y, true);
    v.setInt32(offset + 8, r.width, true);
    v.setInt32(offset + 12, r.height, true);
    v.setUint32(offset + 16, r.payload.length, true);
    bytes.set(r.payload, offset + FRAME_RECT_HEADER_SIZE);
    offset += FRAME_RECT_HEADER_SIZE + r.payload.length;
  }

  return bytes;
}

/** Decodes a frame; payloads are views into `data` (no copy). Throws FrameFormatError for invalid data. */
export function decodeFrame(data: Uint8Array): Frame {
  if (data.length < FRAME_HEADER_SIZE) {
    throw new FrameFormatError(`A frame is at least ${FRAME_HEADER_SIZE} bytes; got ${data.length}.`);
  }

  if (MAGIC.some((b, i) => data[i] !== b)) throw new FrameFormatError("The frame does not start with 'NTFR'.");
  const v = new DataView(data.buffer, data.byteOffset, data.byteLength);
  const version = v.getUint16(4, true);
  if (version !== FRAME_VERSION) {
    throw new FrameFormatError(`Unsupported frame version ${version}; expected ${FRAME_VERSION}.`);
  }

  const compression = v.getUint8(38);
  if (compression !== FrameCompression.none && compression !== FrameCompression.lz4) {
    throw new FrameFormatError(`Unknown frame compression ${compression}.`);
  }

  const header: FrameHeader = {
    flags: v.getUint16(6, true),
    documentId: v.getUint32(8, true),
    frameSeq: v.getUint32(12, true),
    scale: v.getFloat32(16, true),
    viewportX: v.getInt32(20, true),
    viewportY: v.getInt32(24, true),
    viewportWidth: v.getInt32(28, true),
    viewportHeight: v.getInt32(32, true),
    compression,
  };

  const count = v.getUint16(36, true);
  const rects: FrameRect[] = [];
  let offset = FRAME_HEADER_SIZE;
  for (let i = 0; i < count; i++) {
    if (data.length - offset < FRAME_RECT_HEADER_SIZE) throw new FrameFormatError(`Rectangle ${i} is truncated.`);
    const x = v.getInt32(offset, true);
    const y = v.getInt32(offset + 4, true);
    const width = v.getInt32(offset + 8, true);
    const height = v.getInt32(offset + 12, true);
    const length = v.getUint32(offset + 16, true);
    offset += FRAME_RECT_HEADER_SIZE;
    if (length > data.length - offset) {
      throw new FrameFormatError(`Rectangle ${i} payload (${length} bytes) runs past the end of the frame.`);
    }

    checkRect(width, height, length, compression);
    rects.push({ x, y, width, height, payload: data.subarray(offset, offset + length) });
    offset += length;
  }

  if (offset !== data.length) {
    throw new FrameFormatError(`${data.length - offset} unexpected bytes after the last rectangle.`);
  }

  return { header, rects };
}

function checkRect(width: number, height: number, payloadLength: number, compression: number): void {
  if (width < 0 || height < 0) throw new FrameFormatError(`Rectangle size ${width}x${height} is negative.`);
  if (compression === FrameCompression.none && width * height * 4 !== payloadLength) {
    throw new FrameFormatError(
      `An uncompressed ${width}x${height} rectangle needs ${width * height * 4} bytes; got ${payloadLength}.`);
  }
}
