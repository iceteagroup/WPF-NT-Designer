// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

/** The narrowest a side panel gets. */
export const MIN_PANEL_WIDTH = 120;

/** The room a drag leaves the design area. */
const MIN_CENTER_WIDTH = 120;

/** The share of the window a panel may take at most (styles.css caps the panels at the same share). */
const MAX_SHARE = 0.6;

/** The side of a panel its splitter is on: the one toward the design area. */
type Edge = 'left' | 'right';

/** The designer page's side panels: those before the design area widen to the right, those after it to the left. */
const PANELS: readonly (readonly [id: string, edge: Edge, label: string])[] = [
  ['toolbox', 'right', 'Toolbox'],
  ['side', 'right', 'Data and resources'],
  ['outline', 'left', 'Document outline'],
  ['properties', 'left', 'Properties'],
];

/** A panel's width after its splitter moved <c>dx</c> pixels to the right, kept between the narrowest and <c>max</c>. */
export function draggedWidth(start: number, dx: number, edge: Edge, max: number): number {
  const width = edge === 'right' ? start + dx : start - dx;
  return Math.round(Math.max(MIN_PANEL_WIDTH, Math.min(width, max)));
}

// The widths are kept per user; storage can be unavailable, and a width then lasts for this page only.
const storageKey = (id: string): string => `designer.${id}Width`;

function storedWidth(id: string): number {
  try {
    return Number(localStorage.getItem(storageKey(id)));
  } catch {
    return 0;
  }
}

function storeWidth(id: string, width: number | undefined): void {
  try {
    if (width === undefined) localStorage.removeItem(storageKey(id));
    else localStorage.setItem(storageKey(id), String(width));
  } catch {
    // See storedWidth().
  }
}

/**
 * Puts a splitter beside each side panel of the designer page: dragged, or moved with the arrow keys (Shift for larger
 * steps), it resizes the panel; a double-click restores the default width. Not for a panel page, where the IDE's tool
 * window has the size.
 */
export function installSplitters(): void {
  const center = document.getElementById('center')!;
  for (const [id, edge, label] of PANELS) {
    const panel = document.getElementById(id)!;
    const splitter = document.createElement('div');
    splitter.className = 'panel-splitter';
    splitter.dataset.panel = id;
    splitter.tabIndex = 0;
    splitter.title = `Drag to resize ${label} (double-click: default width)`;
    splitter.setAttribute('role', 'separator');
    splitter.setAttribute('aria-orientation', 'vertical');
    splitter.setAttribute('aria-controls', id);
    splitter.setAttribute('aria-label', `Resize ${label}`);
    splitter.setAttribute('aria-valuemin', String(MIN_PANEL_WIDTH));
    if (edge === 'right') panel.after(splitter);
    else panel.before(splitter);

    const width = (): number => panel.getBoundingClientRect().width;
    const max = (): number => Math.round(Math.max(width(), Math.min(window.innerWidth * MAX_SHARE, width() + center.getBoundingClientRect().width - MIN_CENTER_WIDTH)));
    const describe = (): void => {
      splitter.setAttribute('aria-valuemax', String(max()));
      splitter.setAttribute('aria-valuenow', String(Math.round(width())));
    };
    const sync = (): void => {
      splitter.hidden = panel.hidden;
      if (!panel.hidden) describe();
    };

    const saved = storedWidth(id);
    if (saved > 0) panel.style.width = `${Math.max(MIN_PANEL_WIDTH, Math.round(saved))}px`;
    new MutationObserver(sync).observe(panel, { attributes: true, attributeFilter: ['hidden'] });
    sync();

    const resize = (to: number): void => {
      panel.style.width = `${to}px`;
      describe();
    };
    splitter.addEventListener('pointerdown', e => {
      if (e.button !== 0) return;
      // No text selection, and the focus stays where it was (the design surface's keys go on working).
      e.preventDefault();
      splitter.setPointerCapture(e.pointerId);
      splitter.toggleAttribute('data-dragging', true);
      const start = width();
      const widest = max();
      let moved = false;
      const move = (ev: PointerEvent): void => {
        if (!moved && ev.clientX === e.clientX) return;
        moved = true;
        resize(draggedWidth(start, ev.clientX - e.clientX, edge, widest));
      };
      const end = (): void => {
        splitter.removeEventListener('pointermove', move);
        splitter.removeEventListener('lostpointercapture', end);
        splitter.toggleAttribute('data-dragging', false);
        if (moved) storeWidth(id, width());
      };
      splitter.addEventListener('pointermove', move);
      // After the button's release, a cancelled touch, and a panel hidden during the drag.
      splitter.addEventListener('lostpointercapture', end);
    });
    splitter.addEventListener('dblclick', () => {
      panel.style.width = '';
      storeWidth(id, undefined);
      describe();
    });
    splitter.addEventListener('keydown', e => {
      if ((e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') || e.ctrlKey || e.altKey || e.metaKey) return;
      // Not the design surface's: there the arrows move the selection.
      e.preventDefault();
      e.stopPropagation();
      const step = (e.key === 'ArrowRight' ? 1 : -1) * (e.shiftKey ? 50 : 10);
      resize(draggedWidth(width(), step, edge, max()));
      storeWidth(id, width());
    });
  }
}
