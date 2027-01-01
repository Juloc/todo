// The rhythm's line (Components/RhythmFields): what is written into its field is read by the server (/repeat/read, the quick entry's own understanding) and put into the line at once; the months' choices follow the day.
// Without script the server reads the written field when the form is saved.
const scopeOf = (el) => (el instanceof Element ? el.closest('[data-rhythm]') : null);
const named = (scope, name) => scope.querySelectorAll(`[name="${name}${scope.dataset.rhythm}"]`);

const ask = async (query) => {
  const answer = await fetch('/repeat/read?' + new URLSearchParams(query), { headers: { Accept: 'text/html' } });
  if (!answer.ok) return null;
  const box = document.createElement('template');
  box.innerHTML = await answer.text();
  return box.content.querySelector('[data-day-label]');
};

const set = (scope, name, value) => {
  for (const el of named(scope, name)) {
    if (el.type === 'radio') { if (el.value !== value || el.checked) continue; el.checked = true; }
    else if (el.type === 'checkbox') { const on = value.split(' ').includes(el.value); if (el.checked === on) continue; el.checked = on; }
    else { if (el.value === value) continue; el.value = value; }
    el.dispatchEvent(new Event('change', { bubbles: true }));
  }
};

const dayOf = (scope) => {
  const day = scope.closest('form, dialog')?.querySelector(`[name="due"], [name="e-d-${scope.dataset.rhythm.slice(1)}"]`);
  return day?.value || '';
};

const months = (scope, read) => {
  const [first, nth] = named(scope, 'month');
  if (!first || !nth) return;
  first.closest('label').lastChild.textContent = read.dataset.dayLabel;
  nth.closest('label').lastChild.textContent = read.dataset.codeLabel;
  nth.value = read.dataset.code;
};

let turn = 0;
let filling = false;
const write = async (field) => {
  const scope = scopeOf(field);
  const mine = ++turn;
  const read = await ask({ say: field.value, day: dayOf(scope) });
  if (!read || mine !== turn) return;
  const said = scope.querySelector('[data-said]');
  if (said) said.textContent = read.dataset.ok ? read.textContent : '';
  // read once, the line holds it: the server reads the field only where no script did
  if (!read.dataset.ok) return;
  field.removeAttribute('name');
  filling = true;
  months(scope, read);
  const due = scope.closest('form, dialog')?.querySelector('[name="due"]');
  if (read.dataset.start && due) { due.value = read.dataset.start; due.dispatchEvent(new Event('change', { bubbles: true })); }
  set(scope, 'repeat', read.dataset.repeats);
  set(scope, 'n', read.dataset.n);
  set(scope, 'unit', read.dataset.unit);
  set(scope, 'wd', read.dataset.wd);
  set(scope, 'month', read.dataset.month === '0' ? '0' : read.dataset.code);
  set(scope, 'from', read.dataset.from);
  filling = false;
  let hidden = scope.querySelector(`input[name="wrote${scope.dataset.rhythm}"]`);
  if (!hidden) {
    hidden = Object.assign(document.createElement('input'), { type: 'hidden', name: `wrote${scope.dataset.rhythm}`, value: '1' });
    scope.append(hidden);
  }
};

let wait = 0;
document.addEventListener('input', (e) => {
  if (!(e.target instanceof HTMLInputElement) || !e.target.classList.contains('say-rhythm')) return;
  clearTimeout(wait);
  wait = setTimeout(() => write(e.target), 250);
});

document.addEventListener('change', async (e) => {
  if (filling || !(e.target instanceof HTMLInputElement)) return;
  // a day chosen above: the months' choices name it
  if (e.target.name === 'due' || e.target.name?.startsWith('e-d-')) {
    for (const scope of e.target.closest('form, dialog')?.querySelectorAll('[data-rhythm]') || []) {
      const read = await ask({ r: 'once', day: e.target.value });
      if (read) months(scope, read);
    }
  }
});

// Enter in the written field reads it and does not send the form
document.addEventListener('keydown', (e) => {
  if (e.key !== 'Enter' || !(e.target instanceof HTMLInputElement) || !e.target.classList.contains('say-rhythm')) return;
  e.preventDefault();
  clearTimeout(wait);
  write(e.target);
});

// what the line says now, as the server words it, in the row's head
const textOf = (scope) => {
  const one = (name) => [...named(scope, name)].find((el) => el.type !== 'radio' || el.checked)?.value || '';
  if (named(scope, 'repeat').length && one('repeat') !== 'own') return 'once';
  let n = Number.parseInt(one('n'), 10) || 1;
  let unit = one('unit') || 'week';
  if (unit === 'year') { n *= 12; unit = 'month'; }
  const days = [...named(scope, 'wd')].filter((b) => b.checked).reduce((mask, b) => mask | (1 << (Number(b.value) - 1)), 0);
  const mask = unit === 'week' ? days : unit === 'month' ? Number(one('month')) || 0 : 0;
  return `${n}-${unit}${mask ? `-${mask}` : ''}${!mask && one('from') === 'after' ? '-after' : ''}`;
};

const head = async (scope) => {
  const r = textOf(scope);
  const read = r === 'once' ? null : await ask({ r });
  scope.dataset.text = r;
  scope.dataset.words = read ? read.textContent : '';
  // in the task window the row's head says it; a card of "Aufräumen" listens
  scope.dispatchEvent(new CustomEvent('rhythm', { bubbles: true }));
  const value = scope.closest('details.fr, [id^="task-form"] details')?.querySelector('summary .fr-v');
  if (!value) return;
  value.classList.toggle('none', !read);
  value.textContent = read ? read.textContent : scope.closest('form')?.querySelector('[data-none]')?.dataset.none || '';
};

for (const kind of ['change', 'input']) {
  document.addEventListener(kind, (e) => {
    const scope = scopeOf(e.target);
    if (scope && !e.target.classList?.contains('say-rhythm')) setTimeout(() => head(scope), 0);
  });
}
