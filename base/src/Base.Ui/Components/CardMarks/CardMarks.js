// <b-cardmarks data-form data-name> (CardMarks, decision 1170): marking task cards. The server wrote a check box of the form into every card that may be marked; this ticks them: Ctrl or Shift and a click, a long press
// (480 ms), a tap while something is marked, Escape, Ctrl+A, the page's start key and a right click. The bar of chosen rows (ActionPill.js) counts the boxes. The listeners are one set for every board of the page.
import { h } from './dom.js';
import { openMenuAt } from './menu-at.js';

const HOLD = 480, SLOP = 9;
const BOX = '.tick-cell > input[type="checkbox"][form]';

let started = null;       // the form whose start key was pressed, at this address
let had = false;          // something was marked since: the last one that goes ends the marking
let at = '';
let anchor = null;        // the value touched last: Shift takes the range from it
let press = 0, from = null, swallow = false, touch = false, menu = null;

const host = (form) => document.querySelector(`b-cardmarks[data-form="${CSS.escape(form)}"]`);
const boxes = (form) => [...document.querySelectorAll('li.task-li ' + BOX)].filter((b) => !form || b.getAttribute('form') === form);
const marked = (form) => boxes(form).filter((b) => b.checked);
const boxOf = (target) => target instanceof Element ? target.closest('li.task-li')?.querySelector(BOX) ?? null : null;
const marking = () => !!started || marked().length > 0;

function tick(box, on) {
  if (box.checked === on) return;
  box.checked = on;
  box.dispatchEvent(new Event('change', { bubbles: true }));
}

function refresh() {
  if (at !== location.pathname) { at = location.pathname; started = null; had = false; anchor = null; }
  const n = marked().length;
  if (n > 0) had = true; else if (had) { had = false; started = null; }
  document.documentElement.toggleAttribute('data-marking', n > 0 || !!started);
  for (const el of document.querySelectorAll('b-cardmarks')) {
    const values = marked(el.dataset.form).map((b) => [el.dataset.name, b.value]);
    for (const a of document.querySelectorAll(`b-pillsel[data-select-form="${CSS.escape(el.dataset.form)}"] a[href]`)) {
      a.dataset.bare ??= a.getAttribute('href');
      const url = new URL(a.dataset.bare, location.href);
      for (const [name, value] of values) url.searchParams.append(name, value);
      a.setAttribute('href', url.pathname + url.search);
    }
  }
  document.dispatchEvent(new Event('b-selection'));
}

// Shift: from the card touched last to this one, and nothing else, as a file list does
function range(box) {
  const all = boxes(box.getAttribute('form')), first = all.findIndex((b) => b.value === anchor), to = all.indexOf(box);
  if (first < 0) { tick(box, true); anchor = box.value; return; }
  const keep = anchor;
  all.forEach((b, i) => tick(b, i >= Math.min(first, to) && i <= Math.max(first, to)));
  anchor = keep;
}

function clear() {
  started = null;
  for (const box of marked()) tick(box, false);
  refresh();
}

function onClick(e) {
  if (!(e.target instanceof Element)) return;
  const start = e.target.closest('a[href$="-marks"]'), form = start?.getAttribute('href').slice(1, -6);
  if (start && form && host(form)) {
    e.preventDefault();
    e.stopPropagation();
    start.closest('[popover]:popover-open')?.hidePopover();
    if (marking()) clear(); else { started = form; at = location.pathname; refresh(); }
    return;
  }
  if (swallow) { swallow = false; e.preventDefault(); e.stopPropagation(); return; }
  const box = boxOf(e.target);
  if (!box || e.target.closest('.menu')) return;
  if (e.target === box) {
    // the box itself (and Space on it): the browser ticked it already
    if (e.shiftKey && anchor) range(box); else anchor = box.value;
    return;
  }
  const own = e.shiftKey || e.ctrlKey || e.metaKey;
  if (!own && !(marking() && e.detail > 0)) return;          // a click of the keyboard opens as ever
  e.preventDefault();
  e.stopPropagation();
  if (e.shiftKey) range(box); else { tick(box, !box.checked); anchor = box.value; }
}

function cancel() { clearTimeout(press); press = 0; from = null; }

function onDown(e) {
  swallow = false;
  touch = e.pointerType !== 'mouse';
  if (e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey) return;
  const box = boxOf(e.target);
  if (!box || e.target === box || e.target.closest('.menu')) return;
  cancel();
  from = [e.clientX, e.clientY];
  press = setTimeout(() => {
    cancel();
    swallow = true;                                           // the release must not follow the link under the finger
    navigator.vibrate?.(15);
    tick(box, !box.checked);
    anchor = box.value;
  }, HOLD);
}

function onMove(e) { if (from && Math.hypot(e.clientX - from[0], e.clientY - from[1]) > SLOP) cancel(); }

// the right click: the card's own menu; on a marked card the acts of the bar, as a table's selection has them
function onContext(e) {
  const box = boxOf(e.target);
  if (!box || e.target.closest('.menu')) return;
  e.preventDefault();
  if (touch && e.clientX !== 0) return;                        // a finger's long press marks, it opens no list
  const words = host(box.getAttribute('form'))?.dataset;
  if (!words) return;
  const row = box.closest('li.task-li');
  const items = [];
  const add = (label, run) => {
    const item = h('button', { class: 'menu-item', type: 'button', role: 'menuitem' }, h('span', { class: 'grow' }, label));
    item.addEventListener('click', () => { closeMenu(); run(); });
    items.push(item);
  };
  if (box.checked) {
    const seen = new Set();                // the bar holds its delete key twice: in its "⋮" and beside it
    for (const key of document.querySelector(`b-pillsel[data-select-form="${CSS.escape(box.getAttribute('form'))}"]`)?.querySelectorAll('a[href], button[form][name]') ?? []) {
      const id = key.getAttribute('href') ?? key.name + '=' + key.value;
      if (seen.has(id)) continue;
      seen.add(id);
      const item = key.cloneNode(true);
      item.className = key.matches('.dgo, .solid, .danger-ink, .danger') ? 'menu-item danger' : 'menu-item';
      item.setAttribute('role', 'menuitem');
      item.removeAttribute('title');
      if (!item.querySelector('.act-label') && !item.textContent.trim()) item.append(h('span', { class: 'grow' }, key.getAttribute('aria-label') ?? ''));
      items.push(item);
    }
    add(words.off, () => tick(box, false));
  } else {
    add(words.start, () => { tick(box, true); anchor = box.value; });
    const link = row.querySelector('a.tick-main');
    if (link) add(words.open, () => link.click());
  }
  closeMenu();
  const details = h('details', { class: 'menu-wrap' }, h('summary', { hidden: '' }), h('div', { class: 'menu', role: 'menu' }, ...items));
  menu = h('b-menu', { class: 'card-menu' }, details);
  document.body.append(menu);
  details.addEventListener('toggle', () => { if (!details.open) closeMenu(); });
  const r = row.getBoundingClientRect();
  openMenuAt(details, e.clientX || r.left + 24, e.clientY || r.bottom);
}

function closeMenu() { const m = menu; menu = null; if (m) setTimeout(() => m.remove()); }

function onKey(e) {
  if (e.defaultPrevented || document.querySelector('dialog[open], [popover]:popover-open, details[open] > .menu')) return;
  if (e.key === 'Escape' && marking()) { clear(); return; }
  if (e.key.toLowerCase() === 'a' && (e.ctrlKey || e.metaKey) && marking() && !e.target.closest?.('input:not([type="checkbox"]), textarea, select, [contenteditable]')) {
    e.preventDefault();
    for (const box of boxes()) tick(box, true);
  }
}

let listening = false;
function listen() {
  if (listening) return;
  listening = true;
  document.addEventListener('click', onClick, true);
  document.addEventListener('pointerdown', onDown, true);
  document.addEventListener('pointermove', onMove, true);
  document.addEventListener('pointerup', cancel, true);
  document.addEventListener('pointercancel', cancel, true);
  document.addEventListener('scroll', cancel, true);
  document.addEventListener('contextmenu', onContext);
  document.addEventListener('keydown', onKey);
  // a Shift click marks cards, it does not select their words; a drag of the link ends the long press
  document.addEventListener('mousedown', (e) => { if (e.shiftKey && boxOf(e.target)) e.preventDefault(); });
  document.addEventListener('dragstart', cancel);
  document.addEventListener('change', (e) => { if (e.target instanceof HTMLInputElement && e.target.matches(BOX)) refresh(); });
}

class BCardMarks extends HTMLElement {
  // also after a swap of the part it stands in: the new boxes are counted anew
  connectedCallback() { listen(); queueMicrotask(refresh); }

  disconnectedCallback() { queueMicrotask(refresh); }
}

customElements.define('b-cardmarks', BCardMarks);
