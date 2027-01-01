// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { PointerDrag } from '../src/pointerdrag';

const at = { clientX: 1, clientY: 2, screenX: 11, screenY: 12 };
const element = (name: string) => name as unknown as Element;

/** A drag from 'row' whose events are written down; `prevented` says which are. */
function dragged(prevented: (target: string, type: string) => boolean) {
  const events: string[] = [];
  const drag = new PointerDrag(element('row'), (target, type) => {
    events.push(`${String(target)} ${type}`);
    return prevented(String(target), type);
  });
  return { drag, events };
}

describe('a pointer drag', () => {
  it('raises the drag events in the order of the browser and drops where dragover was accepted', () => {
    const { drag, events } = dragged((target, type) => target === 'b' && type === 'dragover');
    expect(drag.start(at)).toBe(true);
    drag.move(element('a'), at);
    drag.move(element('b'), at);
    drag.end(at, true);
    expect(events).toEqual(['row dragstart', 'a dragenter', 'a dragover', 'b dragenter', 'a dragleave', 'b dragover', 'b drop', 'row dragend']);
  });

  it('does not drop where dragover was refused, nor when it is cancelled', () => {
    const refused = dragged(() => false);
    refused.drag.move(element('a'), at);
    refused.drag.end(at, true);
    expect(refused.events.slice(-2)).toEqual(['a dragleave', 'row dragend']);

    const cancelled = dragged((_, type) => type === 'dragover');
    cancelled.drag.move(element('a'), at);
    cancelled.drag.end(at, false);
    expect(cancelled.events).not.toContain('a drop');
  });

  it('does not start when the source refuses', () => {
    expect(dragged((_, type) => type === 'dragstart').drag.start(at)).toBe(false);
  });
});
