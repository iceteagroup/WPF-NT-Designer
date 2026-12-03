// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

/** Width kept free for the selection info before commands start moving into the overflow menu. */
export const SELECTION_INFO_MIN_PIXELS = 160;

/**
 * The toolbar: commands on the left, the selection info after them, and an overflow button at the right end.
 * Commands that do not fit move, in order from the right, into the overflow menu, where they keep working (the
 * same elements are moved, not copied).
 */
export class Toolbar {
  private readonly items: HTMLElement[];

  constructor(
    private readonly bar: HTMLElement,
    private readonly commands: HTMLElement,
    private readonly more: HTMLButtonElement,
    private readonly menu: HTMLElement,
  ) {
    this.items = [...commands.querySelectorAll<HTMLElement>(':scope > .tb-item')];
    more.addEventListener('click', e => {
      e.stopPropagation();
      this.setMenuOpen(menu.hidden);
    });
    document.addEventListener('pointerdown', e => {
      if (!menu.hidden && !menu.contains(e.target as Node) && e.target !== more) this.setMenuOpen(false);
    });
    document.addEventListener('keydown', e => {
      if (e.key === 'Escape' && !menu.hidden) this.setMenuOpen(false);
    });
    new ResizeObserver(() => this.layout()).observe(bar);
    this.layout();
  }

  /** Re-fits the commands; call after a command's width changes. */
  layout(): void {
    for (const item of this.items) this.commands.append(item);
    this.more.hidden = true;
    const style = getComputedStyle(this.bar);
    const gap = parseFloat(getComputedStyle(this.commands).columnGap) || 0;
    const width = this.bar.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
    const widths = this.items.map(i => i.getBoundingClientRect().width);
    const total = widths.reduce((a, w) => a + w + gap, 0);
    if (total <= width - SELECTION_INFO_MIN_PIXELS) {
      this.setMenuOpen(false);
      this.bar.dataset.overflow = '0';
      return;
    }

    this.more.hidden = false;
    const available = width - SELECTION_INFO_MIN_PIXELS - this.more.getBoundingClientRect().width - gap;
    let used = 0;
    let fit = 0;
    while (fit < this.items.length && used + widths[fit]! + gap <= available) {
      used += widths[fit]! + gap;
      fit++;
    }

    for (const item of this.items.slice(fit)) this.menu.append(item);
    this.bar.dataset.overflow = String(this.items.length - fit);
  }

  private setMenuOpen(open: boolean): void {
    this.menu.hidden = !open;
    this.more.setAttribute('aria-expanded', String(open));
  }
}
