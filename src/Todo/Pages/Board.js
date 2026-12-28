// A tick, a star or another tab puts the board in place anew: the columns of a computer and the row of tabs keep their place (the base keeps the page's only), and what stands outside the tabs (the search's form, the new task, the keys) learns the chosen tab.
(() => {
  let kept = null;
  const keep = () => {
    const board = document.querySelector('.board'), tabs = document.querySelector('.tdb-tabs > .tabbar');
    if (!board && !tabs) return;
    kept = {
      x: board?.scrollLeft, tabs: tabs?.scrollLeft,
      tab: tabs?.querySelector('[aria-current]')?.getAttribute('href'),
      cols: [...document.querySelectorAll('[data-col]')].map(c => [c.dataset.col, c.scrollTop]),
    };
  };
  const restore = () => {
    if (!kept) return;
    const board = document.querySelector('.board'), tabs = document.querySelector('.tdb-tabs > .tabbar');
    const current = tabs?.querySelector('[aria-current]');
    if (tabs) {
      tabs.scrollLeft = kept.tabs;
      // another tab was chosen: it is seen whole, beside the keys; a tick or a star leaves the row where it was
      const row = tabs.getBoundingClientRect(), at = current?.getAttribute('href') === kept.tab ? null : current?.getBoundingClientRect();
      if (at && at.left < row.left + 88) tabs.scrollLeft -= row.left + 88 - at.left;
      else if (at && at.right > row.right - 88) tabs.scrollLeft += at.right - row.right + 88;
    }
    // another tab is another board: it starts at its own beginning
    if (current?.getAttribute('href') !== kept.tab) return;
    for (const [name, top] of kept.cols) { const c = document.querySelector(`[data-col="${CSS.escape(name)}"]`); if (c) c.scrollTop = top; }
    if (board) board.scrollLeft = kept.x;
  };
  addEventListener('click', e => { if (e.target.closest?.('.tdb-tabs a')) keep(); }, true);
  addEventListener('submit', keep, true);
  new MutationObserver(changes => {
    if (!changes.some(c => [...c.addedNodes].some(n => n.nodeType === 1 && (n.matches('.tab-panel, .swap-part') || n.querySelector('.board'))))) return;
    restore();
    // the key of the head that changes an area learns the chosen one
    const edit = document.querySelector('.tdb-tabs')?.dataset.edit;
    if (edit) for (const a of document.querySelectorAll('a[href^="/settings/areas/"]:not([href$="/new"])')) if (!a.closest('.tdb-tabs, dialog')) a.href = edit;
  }).observe(document.querySelector('main') ?? document.body, { childList: true, subtree: true });

  // the chosen tab of the address, for what stands outside the panel
  const here = () => location.pathname + location.search;
  const tell = () => {
    const tab = new URLSearchParams(location.search).get('t') ?? '';
    for (const input of document.querySelectorAll('.fbar input[type=hidden][name=t]')) input.value = tab;
    for (const form of document.querySelectorAll('.fbar form')) if (tab && !form.querySelector('input[name=t]')) { const f = document.createElement('input'); f.type = 'hidden'; f.name = 't'; f.value = tab; form.prepend(f); }
    for (const input of document.querySelectorAll('#quick-form input[name=next]')) input.value = here();
  };
  for (const type of ['input', 'change', 'submit']) addEventListener(type, tell, true);
  // a chip or a cross of a filter keeps the chosen tab too
  addEventListener('click', e => {
    const off = e.target.closest?.('.fbar a[href^="/"]');
    const tab = new URLSearchParams(location.search).get('t');
    if (!off || !tab) return;
    const url = new URL(off.href);
    url.searchParams.set('t', tab);
    off.href = url.pathname + url.search;
  }, true);
  // the panel of the search and the filters on a phone closes where the list was: "#" alone would jump to the top
  const shut = () => { const y = scrollY; location.replace('#'); scrollTo(0, y); };
  addEventListener('click', e => { if (e.target.closest?.('.tdb-shut, .tdb-x a')) { e.preventDefault(); shut(); } });
  addEventListener('keydown', e => { if (e.key === 'Escape' && !e.defaultPrevented && document.querySelector('.fbar .list-bar-search:target') && !document.querySelector('.fbar .dd.open')) shut(); });
  addEventListener('click', e => {
    const link = e.target.closest?.('a[href*="from="]');
    if (!link || link.closest('.tdb-tabs')) return;
    const url = new URL(link.href);
    url.searchParams.set('from', here());
    link.href = url.pathname + url.search;
  }, true);
})();
