// The one list: the older tasks stand above today. Script shows them and puts the line over today at the top, so nothing is loaded and nothing jumps later.
(() => {
  const root = document.documentElement;
  const start = () => {
    if (!document.querySelector('[data-one-list]')) return;
    const line = document.querySelector('.al-older ~ .al-line');
    root.classList.add('al-js');
    if (line && !location.hash && !(history.state && history.state.alSeen)) {
      // today stands at the top also when little comes after it: the room it needs is added under the last part, never between two
      const grid = line.closest('.al-grid'), room = innerHeight - (grid.getBoundingClientRect().bottom - line.getBoundingClientRect().top);
      if (room > 0) grid.style.paddingBottom = Math.ceil(room) + 'px';
      line.scrollIntoView({ block: 'start' });
    }
    if (matchMedia('(min-width: 1300px)').matches) { const none = document.querySelector('.al-noday'); if (none) none.open = true; }
  };
  document.addEventListener('click', e => {
    const line = e.target.closest('.al-older ~ .al-line');
    if (!line) return;
    e.preventDefault();
    const rows = document.querySelectorAll('.al-older .task-row');
    if (rows.length) rows[rows.length - 1].scrollIntoView({ block: 'center' });
  });
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
})();
