// A tick or a star puts the board in place anew (the base's Swap.js), and the columns and the row of tabs stay where they were scrolled to. Tabs, filters and every other link load their page as links do.
(() => {
  let kept = null;
  const board = () => document.querySelector('.cboard'), tabs = () => document.querySelector('.tab-panel.fill > .tabbar');
  addEventListener('submit', () => {
    kept = { x: board()?.scrollLeft, tabs: tabs()?.scrollLeft, cols: [...document.querySelectorAll('[data-col]')].map(c => [c.dataset.col, c.scrollTop]) };
  }, true);
  new MutationObserver(changes => {
    if (!changes.some(c => [...c.addedNodes].some(n => n.nodeType === 1 && (n.matches('.tab-panel, .swap-part, .task-li') || n.querySelector('.cboard'))))) return;
    ready();
    if (!kept) return;
    for (const [name, top] of kept.cols) { const c = document.querySelector(`[data-col="${CSS.escape(name)}"]`); if (c) c.scrollTop = top; }
    if (board() && kept.x) board().scrollLeft = kept.x;
    if (tabs()) tabs().scrollLeft = kept.tabs;
  }).observe(document.querySelector('main') ?? document.body, { childList: true, subtree: true });

  // Marking several rows (Marking.cs). The base's b-rowgestures ticks the boxes (long press, Ctrl or Shift click, a tap while something is marked); here: the box stands where the base's ground of a marked row
  // reads it (a child of the li, under a list marked data-gestures), Shift takes the range from the row touched last, Escape ends it, and the questions of the bar (day, person, area) get the marked ids.
  let last = null;
  const boxes = () => [...document.querySelectorAll('input[form="bulk"].rg-tick')];
  const marked = () => boxes().filter(b => b.checked);
  const tick = (box, on) => { if (box.checked === on) return; box.checked = on; box.dispatchEvent(new Event('change', { bubbles: true })); };

  function ready() {
    for (const box of boxes()) {
      const li = box.closest('li.task-li');
      if (!li || box.parentElement === li) continue;
      li.prepend(box);
      li.parentElement.setAttribute('data-gestures', '');
    }
    say();
  }

  function say() {
    const ids = marked().map(b => 'id=' + encodeURIComponent(b.value)).join('&');
    for (const a of document.querySelectorAll('b-pillsel a[href^="/items/bulk/"]')) {
      a.dataset.bare ??= a.getAttribute('href');
      a.setAttribute('href', ids ? a.dataset.bare + '&' + ids : a.dataset.bare);
    }
    document.dispatchEvent(new Event('b-selection'));
  }

  addEventListener('change', e => { if (e.target.matches?.('input[form="bulk"].rg-tick')) { last = e.target.value; say(); } });

  // before the row gestures, which only toggle: Shift takes everything from the row touched last to this one, as Windows does
  addEventListener('click', e => {
    if (!e.shiftKey || e.button !== 0) return;
    const box = e.target.closest?.('li.task-li')?.querySelector('input[form="bulk"].rg-tick');
    const all = boxes(), from = all.findIndex(b => b.value === last);
    if (!box || from < 0) return;
    e.preventDefault();
    e.stopPropagation();
    const to = all.indexOf(box), anchor = last;
    all.forEach((b, i) => tick(b, i >= Math.min(from, to) && i <= Math.max(from, to)));
    last = anchor;
  }, true);
  // a Shift click marks rows, it does not select their words
  addEventListener('mousedown', e => { if (e.shiftKey && e.target.closest?.('li.task-li')) e.preventDefault(); });

  addEventListener('keydown', e => {
    if (e.key !== 'Escape' || e.defaultPrevented || document.querySelector('dialog[open], :popover-open') || !marked().length) return;
    for (const box of marked()) tick(box, false);
  });

  ready();
})();
