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
    const choice = block.querySelector('.mini input:checked')?.value;
    if (!choice) continue;
    const also = (block.dataset.tidyGoogle || '').split(' ');
    for (const tick of block.querySelectorAll('.check input:checked')) {
      if (tick.value.startsWith('r') && choice === 'noday') continue;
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

const ready = () => {
  for (const block of document.querySelectorAll('[data-tidy-block]')) {
    const form = block.closest('form');
    if (form && !form.dataset.tidyReady) {
      form.dataset.tidyReady = '1';
      sum(form);
    }
  }
};

document.addEventListener('change', (e) => {
  const form = e.target instanceof Element ? e.target.closest('form[data-tidy-ready]') : null;
  if (form) sum(form);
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
