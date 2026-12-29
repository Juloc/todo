// The one thing this script does: a tick or a star puts the board in place anew (the base's Swap.js), and the columns and the row of tabs stay where they were scrolled to. Tabs, filters and every other link load their page as links do.
(() => {
  let kept = null;
  const board = () => document.querySelector('.cboard'), tabs = () => document.querySelector('.tab-panel.fill > .tabbar');
  addEventListener('submit', () => {
    kept = { x: board()?.scrollLeft, tabs: tabs()?.scrollLeft, cols: [...document.querySelectorAll('[data-col]')].map(c => [c.dataset.col, c.scrollTop]) };
  }, true);
  new MutationObserver(changes => {
    if (!kept || !changes.some(c => [...c.addedNodes].some(n => n.nodeType === 1 && (n.matches('.tab-panel, .swap-part') || n.querySelector('.cboard'))))) return;
    for (const [name, top] of kept.cols) { const c = document.querySelector(`[data-col="${CSS.escape(name)}"]`); if (c) c.scrollTop = top; }
    if (board() && kept.x) board().scrollLeft = kept.x;
    if (tabs()) tabs().scrollLeft = kept.tabs;
  }).observe(document.querySelector('main') ?? document.body, { childList: true, subtree: true });
})();
