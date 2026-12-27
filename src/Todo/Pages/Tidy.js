// The window "Aufräumen": the line over the key says what would change and the key says how many; the keys 1 to 4 work one by one.
// The window is put into the page by the base's DialogHost, so everything listens on the document. Without this script the key says "Change" and works.
const sum = (form) => {
  const box = form.closest('dialog');
  const line = box?.querySelector('[data-tidy-sum]');
  const key = box?.querySelector('.sheet-foot button[form]');
  if (!line || !key) return;
  const n = { today: 0, monday: 0, noday: 0, done: 0 };
  let google = 0;
  let all = 0;
  for (const block of form.querySelectorAll('[data-tidy-block]')) {
    const group = block.querySelector('.fold-under input:checked')?.value;
    const also = (block.dataset.tidyGoogle || '').split(' ');
    for (const tick of block.querySelectorAll('.check input:checked')) {
      // the AI's way: the task's own choice; by age: the block's
      const task = tick.closest('[data-tidy-task]');
      const choice = task ? task.querySelector('.mini input:checked')?.value : group;
      if (!choice || choice === 'leave' || (tick.value.startsWith('r') && choice === 'noday')) continue;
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

// the AI's way. A task follows its block until the person sets it himself: then a hidden "o-<id>" says so.
const parts = (task) => ({ tick: task.querySelector('.check input'), choices: [...task.querySelectorAll('.mini input')] });
const set = (task, what, on = what !== 'leave') => {
  const { tick, choices } = parts(task);
  for (const c of choices) c.checked = c.value === what;
  tick.checked = on;
};
const say = (form) => {
  const line = form.closest('dialog')?.querySelector('[data-tidy-sum]');
  if (!line) return;
  for (const task of form.querySelectorAll('[data-tidy-task]')) {
    const { tick, choices } = parts(task);
    const what = (tick.checked && choices.find((c) => c.checked)?.value) || 'leave';
    task.querySelector('[data-tidy-to]').textContent = line.getAttribute(`data-to-${what}`);
  }
};
const follow = (block) => {
  const group = block.querySelector('.fold-under input:checked')?.value || '';
  const name = block.dataset.tidyBlock.slice(3);
  for (const task of block.querySelectorAll('[data-tidy-task]')) {
    if (task.querySelector('input[name^="o-"]')) continue;
    const proposed = task.dataset.tidyTask;
    if (group === (name === 'unsure' ? '' : name)) set(task, proposed, proposed !== 'leave' && proposed !== 'done');
    else if (!group || !parts(task).choices.some((c) => c.value === group)) set(task, 'leave');
    else set(task, group);
  }
};
const own = (task, input) => {
  const { tick, choices } = parts(task);
  if (input === tick) {
    const proposed = task.dataset.tidyTask;
    const group = task.closest('[data-tidy-block]').querySelector('.fold-under input:checked')?.value;
    set(task, tick.checked ? (proposed !== 'leave' ? proposed : group || 'today') : 'leave');
  } else tick.checked = input.value !== 'leave';
  const id = choices[0].name.slice(2);
  if (!task.querySelector(`input[name="o-${id}"]`)) {
    const mark = document.createElement('input');
    mark.type = 'hidden';
    mark.name = `o-${id}`;
    mark.value = '1';
    task.append(mark);
  }
};

const ready = () => {
  for (const block of document.querySelectorAll('[data-tidy-block]')) {
    const form = block.closest('form');
    if (form && !form.dataset.tidyReady) {
      form.dataset.tidyReady = '1';
      // back from elsewhere the blocks may hold a choice of the person's: the tasks not set by him show it
      for (const b of form.querySelectorAll('[data-tidy-block^="ai-"]')) follow(b);
      say(form);
      sum(form);
    }
  }
};

document.addEventListener('change', (e) => {
  const form = e.target instanceof Element ? e.target.closest('form[data-tidy-ready]') : null;
  if (!form) return;
  const task = e.target.closest('[data-tidy-task]');
  if (task) own(task, e.target);
  else if (e.target.closest('.fold-under')) {
    const block = e.target.closest('[data-tidy-block^="ai-"]');
    if (block) follow(block);
  }
  say(form);
  sum(form);
});

// "Ändern" and "Unterpunkte" leave the window for a page: sent the plain way, not into the dialog
document.addEventListener('click', (e) => {
  const key = e.target instanceof Element ? e.target.closest('form[data-tidy-ready] button[name="go"]') : null;
  if (!key) return;
  e.preventDefault();
  const field = document.createElement('input');
  field.type = 'hidden';
  field.name = key.name;
  field.value = key.value;
  key.form.append(field);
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
