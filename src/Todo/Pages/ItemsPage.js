// STOPGAP for the base (CODE-07, Table.js): shift-click on a check box of the list chooses the whole range between it and the last one clicked, as a file explorer does.
// Without script the check boxes are plain boxes of the bulk form (PAGE-01); this only adds the range. Told to the base chief chat as a missing part of the table.
(() => {
  let last = null;
  document.addEventListener('click', (e) => {
    const box = e.target instanceof Element ? e.target.closest('b-table input.t-check') : null;
    if (!box) return;
    const table = box.closest('b-table');
    const boxes = [...table.querySelectorAll('tbody input.t-check')];
    if (e.shiftKey && last && boxes.includes(last)) {
      const [from, to] = [boxes.indexOf(last), boxes.indexOf(box)].sort((a, b) => a - b);
      for (let i = from; i <= to; i++) boxes[i].checked = box.checked;
      box.dispatchEvent(new Event('change', { bubbles: true }));
    }
    last = box;
  });
})();

// STOPGAP for the base (CODE-07, Table.js): a right click on a CHOSEN row, with more than one row chosen, opens the menu of the selection (the same acts as the pill: Done, Move, Area, Person, Delete) instead of the row's own menu,
// as the Explorer does. The items are the pill's own buttons (form="bulk-id", name "do"), so the same post and the same server rule run; without script the pill is the way (PAGE-01). Told to the base chief chat as a missing part of the table.
(() => {
  let menu = null;
  const close = () => { if (menu) { try { menu.hidePopover(); } catch { /* already closed */ } menu.remove(); menu = null; } };
  document.addEventListener('contextmenu', (e) => {
    const row = e.target instanceof Element ? e.target.closest('b-table tr.t-row') : null;
    if (!row || e.target.closest('.menu')) return;
    const mine = row.querySelector('input.t-check');
    const table = row.closest('b-table');
    const chosen = table.querySelectorAll('tbody input.t-check:checked');
    if (!mine || !mine.checked || chosen.length < 2) return;
    const buttons = [...document.querySelectorAll('.action-pill button[form][name="do"]')];
    if (buttons.length === 0) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    close();
    menu = document.createElement('div');
    menu.className = 'menu';
    menu.setAttribute('popover', '');
    menu.setAttribute('role', 'menu');
    for (const b of buttons) {
      const item = document.createElement('button');
      item.type = 'submit';
      item.className = 'menu-item' + (b.classList.contains('dgo') ? ' danger' : '');
      item.setAttribute('role', 'menuitem');
      item.setAttribute('form', b.getAttribute('form'));
      item.name = b.name;
      item.value = b.value;
      const icon = b.querySelector('.icon');
      if (icon) item.append(icon.cloneNode(true));
      const word = document.createElement('span');
      word.className = 'grow';
      word.textContent = b.textContent.trim();
      item.append(word);
      menu.append(item);
    }
    document.body.append(menu);
    menu.showPopover();
    menu.style.inset = 'auto';
    menu.style.margin = '0';
    const w = menu.offsetWidth, h = menu.offsetHeight;
    menu.style.left = Math.max(8, Math.min(e.clientX, innerWidth - w - 8)) + 'px';
    menu.style.top = Math.max(8, Math.min(e.clientY, innerHeight - h - 8)) + 'px';
    menu.querySelector('.menu-item')?.focus({ preventScroll: true });
    menu.addEventListener('toggle', (t) => { if (t.newState === 'closed') close(); });
  }, true);
})();
