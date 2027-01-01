// The window "Aufräumen": the line over the key says what would change and the key says how many; the keys 1 to 4 work one by one.
// The window is put into the page by the base's DialogHost, so everything listens on the document. Without this script the key says "Change" and works.
// the choice of a block: the AI's way a select in its head, by age the keys under it
const groupOf = (block) => block.querySelector('select[name^="c-"], .fold-under input:checked')?.value || '';

const pickOf = (task) => task.querySelector('select[name^="w-"]');

// the marks of a card follow its fields, and its title is the new one
const marks = (task) => {
  const id = pickOf(task).name.slice(2);
  const field = (name) => task.querySelector(`[name="e-${name}-${id}"]`);
  // "value" is what the field holds: the spark stays while it is what the AI filled in
  const put = (name, text, value) => {
    const mark = task.querySelector(`[data-mark="${name}"]`);
    mark.hidden = !text;
    mark.querySelector(':scope > span').textContent = text;
    mark.classList.toggle('by-ai', !task.querySelector('input[name^="o-"]') && value === mark.dataset.ai);
  };
  const was = field('t0').value;
  const title = field('t').value.trim() || was;
  task.querySelector('summary').textContent = title;
  // a day of the person's own: the choice says "day" and a mark says which
  const day = field('d');
  const on = day.value && pickOf(task).value === 'day';
  put('d', on ? task.querySelector('[data-mark="d"]').dataset.word.replace('{x}', () => new Date(`${day.value}T12:00`).toLocaleDateString(document.documentElement.lang, { weekday: 'short', day: 'numeric', month: 'numeric' })) : '', day.value);
  put('t', title === was ? '' : task.querySelector('[data-mark="t"]').dataset.word.replace('{x}', () => (was.length <= 24 ? was : `${was.slice(0, 23).trimEnd()}…`)), title);
  const area = field('a');
  if (area) {
    const words = task.querySelector('[data-mark="a"]').dataset;
    let said = '';
    if (area.value !== field('a0').value) {
      const name = area.value === 'new' ? field('n').value.trim() : '';
      const same = [...area.options].find((o) => o.value && o.value !== 'new' && o.text.toLowerCase() === name.toLowerCase());
      if (area.value !== 'new') said = area.value ? words.word.replace('{x}', () => area.selectedOptions[0].text) : words.none;
      else if (name) said = (same ? words.word : words.new).replace('{x}', () => (same ? same.text : name));
    }
    put('a', said, area.value === 'new' ? `new:${field('n').value.trim()}` : area.value);
  }
  // the rhythm says itself what it holds (p/Rhythm.js)
  const rhythm = task.querySelector('[data-rhythm]');
  const text = rhythm?.dataset.text;
  if (text !== undefined) put('r', text === field('r0').value ? '' : text === 'once' ? task.querySelector('[data-mark="r"]').dataset.once : rhythm.dataset.words, text);
};

// a field of a card was changed: a card left unticked is ticked and keeps its day (never "done" by that)
const edited = (task, form, back, name) => {
  const tick = task.querySelector('.check input');
  const pick = pickOf(task);
  const day = task.querySelector(`[name="e-d-${pick.name.slice(2)}"]`);
  if (name?.startsWith('e-d-')) pick.value = day.value ? 'day' : task.dataset.tidyTask;
  else if (!tick.checked && !back) pick.value = 'keep';
  // taking one value back never ticks a card; every other change makes the card the person's and ticks it
  if (!back) {
    own(task, pick);
    tick.checked = true;
  }
  marks(task);
  sum(form);
  note(form);
};

const sum = (form) => {
  const box = form.closest('dialog');
  const line = box?.querySelector('[data-tidy-sum]');
  const key = box?.querySelector('.sheet-foot button[form]');
  if (!line || !key) return;
  const n = { today: 0, monday: 0, noday: 0, day: 0, done: 0, keep: 0 };
  let google = 0;
  let all = 0;
  for (const block of form.querySelectorAll('[data-tidy-block]')) {
    const group = groupOf(block);
    const also = (block.dataset.tidyGoogle || '').split(' ');
    for (const tick of block.querySelectorAll('.check input:checked')) {
      // the AI's way: the task's own choice; by age: the block's
      const task = tick.closest('[data-tidy-task]');
      const choice = task ? pickOf(task).value : group;
      // "keep" changes something only with a changed field
      if (choice === 'keep' && !task.querySelector('[data-mark]:not([hidden])')) continue;
      if (!choice || (tick.value.startsWith('r') && choice === 'noday')) continue;
      n[choice]++;
      all++;
      if (also.includes(tick.value.replace(/^r/, ''))) google++;
    }
  }
  const fill = (text, k) => text.replace('{n}', String(k));
  line.textContent = Object.entries({ ...n, google }).filter(([, k]) => k).map(([word, k]) => fill(line.dataset[word], k)).join(' · ');
  key.disabled = !all;
  key.textContent = !all ? line.dataset.none : all === 1 ? line.dataset.one : fill(line.dataset.many, all);
};

// the AI's way. A task follows its block until the person sets it himself: then a hidden "o-<id>" says so. Its box says whether it changes.
const follow = (block) => {
  const group = groupOf(block);
  const name = block.dataset.tidyBlock.slice(3);
  for (const task of block.querySelectorAll('[data-tidy-task]')) {
    if (task.querySelector('input[name^="o-"]')) continue;
    const tick = task.querySelector('.check input');
    const pick = pickOf(task);
    const proposed = task.dataset.tidyTask;
    if (group === (name === 'unsure' ? '' : name)) {
      pick.value = proposed;
      tick.checked = name !== 'done' && name !== 'unsure';
    } else if ([...pick.options].some((o) => o.value === group)) {
      pick.value = group;
      tick.checked = true;
    } else tick.checked = false;
  }
};
const own = (task, input) => {
  const pick = pickOf(task);
  if (input === pick) task.querySelector('.check input').checked = true;
  const id = pick.name.slice(2);
  if (!task.querySelector(`input[name="o-${id}"]`)) {
    const mark = document.createElement('input');
    mark.type = 'hidden';
    mark.name = `o-${id}`;
    mark.value = '1';
    task.append(mark);
  }
  // from now on it is the person's: no sign of the AI, no reason of the AI
  const why = task.querySelector('.rv-why');
  if (why) why.textContent = task.dataset.mine;
  for (const m of task.querySelectorAll('.by-ai')) m.classList.remove('by-ai');
};

const ready = () => {
  for (const block of document.querySelectorAll('[data-tidy-block]')) {
    const form = block.closest('form');
    if (form && !form.dataset.tidyReady) {
      form.dataset.tidyReady = '1';
      // back from elsewhere the blocks may hold a choice of the person's: the tasks not set by him show it
      for (const b of form.querySelectorAll('[data-tidy-block^="ai-"]')) follow(b);
      sum(form);
    }
  }
};

document.addEventListener('change', (e) => {
  const form = e.target instanceof Element ? e.target.closest('form[data-tidy-ready]') : null;
  if (!form) return;
  const task = e.target.closest('[data-tidy-task]');
  // the rhythm's fields come in as its own event
  if (task && e.target.closest('[data-rhythm]')) return;
  if (task && e.target.name?.startsWith('e-')) return edited(task, form, e.target.dataset.back, e.target.name);
  if (task) {
    own(task, e.target);
    // another choice than "day" drops the day chosen before; "day" without one opens nothing by itself
    const day = task.querySelector('[name^="e-d-"]');
    if (e.target === pickOf(task)) {
      if (e.target.value !== 'day') day.value = '';
      marks(task);
    }
  }
  else if (e.target.matches('select[name^="c-ai-"]')) {
    const block = e.target.closest('[data-tidy-block^="ai-"]');
    if (block) follow(block);
  }
  sum(form);
  if (form.querySelector('[data-tidy-task]')) note(form);
});

document.addEventListener('input', (e) => {
  const task = e.target instanceof HTMLInputElement && e.target.name.startsWith('e-') ? e.target.closest('form[data-tidy-ready] [data-tidy-task]') : null;
  if (task) edited(task, e.target.form, e.target.dataset.back, e.target.name);
});

// a mark's × puts its field back to what it showed
document.addEventListener('click', (e) => {
  const key = e.target instanceof Element ? e.target.closest('form[data-tidy-ready] button[name="reset"]') : null;
  // "back to the suggestion / the original" goes to the server, which knows both
  if (!key || /^(ai|orig|r)\./.test(key.value)) return;
  e.preventDefault();
  const task = key.closest('[data-tidy-task]');
  const [name, id] = key.value.split('.');
  const field = task.querySelector(`[name="e-${name}-${id}"]`);
  field.value = task.querySelector(`[name="e-${name}0-${id}"]`).value;
  // taking back never ticks a card
  field.dataset.back = '1';
  field.dispatchEvent(new Event('change', { bubbles: true }));
  delete field.dataset.back;
});

// Enter in a field does not press the form's first button
document.addEventListener('keydown', (e) => {
  if (e.key !== 'Enter' || !(e.target instanceof HTMLInputElement) || !e.target.name.startsWith('e-')) return;
  e.preventDefault();
  e.target.blur();
});

// the AI's way: every change is kept on the server at once (one request at a time, the last state wins), so nothing is lost by leaving
let busy = false;
let next = null;
const note = async (form) => {
  if (busy) { next = form; return; }
  busy = true;
  const body = new URLSearchParams(new FormData(form));
  try { await fetch('/tidy/note', { method: 'POST', body, redirect: 'manual', keepalive: String(body).length < 60000 }); } catch { /* the next change sends it again */ }
  busy = false;
  if (next) { const form2 = next; next = null; note(form2); }
};
addEventListener('pagehide', () => { if (next) navigator.sendBeacon('/tidy/note', new URLSearchParams(new FormData(next))); });

// "Change everything else" opens the edit window, leaving the window for a page: sent the plain way, not into the dialog
document.addEventListener('click', (e) => {
  const key = e.target instanceof Element ? e.target.closest('form[data-tidy-ready] button[name="go"]') : null;
  if (!key) return;
  e.preventDefault();
  const field = document.createElement('input');
  field.type = 'hidden';
  field.name = key.name;
  field.value = key.value;
  key.form.append(field);
  // Back from the edit window leads into this window again, not to the list behind it
  const here = new URL(key.form.action);
  history.replaceState(history.state, '', here.pathname + here.search);
  key.form.submit();
});

document.addEventListener('keydown', (e) => {
  if (e.ctrlKey || e.metaKey || e.altKey || e.repeat || !'1234'.includes(e.key)) return;
  if (e.target instanceof Element && e.target.closest('input:not([type=radio], [type=checkbox]), textarea, select')) return;
  const what = ['today', 'monday', 'noday', 'done'][Number(e.key) - 1];
  const key = document.querySelector(`dialog[open] button[name="do"][value="${what}"]`);
  if (key) {
    e.preventDefault();
    key.click();
  }
});

new MutationObserver(ready).observe(document.documentElement, { childList: true, subtree: true });
ready();

document.addEventListener('rhythm', (e) => {
  const task = e.target.closest('form[data-tidy-ready] [data-tidy-task]');
  if (task) edited(task, e.target.closest('form'), false, 'rhythm');
});
