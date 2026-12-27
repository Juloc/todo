// A tick or a star swaps the board in place: the columns of a computer keep their place (the base keeps the page's only). Stopgap until the base's swap does it for every scrolling part.
(() => {
  let kept = null;
  document.addEventListener('submit', () => {
    const board = document.querySelector('.board');
    kept = board && { x: board.scrollLeft, cols: [...board.querySelectorAll('[data-col]')].map(c => [c.dataset.col, c.scrollTop]), open: !!board.querySelector('.tdb-done[open]') };
  }, true);
  document.addEventListener('base-swapped', () => {
    const board = document.querySelector('.board');
    if (!board || !kept) return;
    const done = board.querySelector('.tdb-done');
    if (done && kept.open) done.open = true;
    for (const [name, top] of kept.cols) { const c = board.querySelector(`[data-col="${name}"]`); if (c) c.scrollTop = top; }
    board.scrollLeft = kept.x;
  });
})();
