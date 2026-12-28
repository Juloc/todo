// Todo's own small additions to the window of a task (Components/TaskForm.cs). Without it the window is its plain form and the server reads the line (Logic/Capture.cs).
// Everything is asked of the document, because the window is laid over a list after this file was read.
//  1. a new task: the words the title names (#area, @label, +person, !1..!3, a day, a time, a rhythm) are marked, and the day and time read stand in their rows (only shown: the server reads the line itself);
//  2. Enter in the title saves, Enter in a step's field opens the next one, the star turns in place;
//  3. a row says what was chosen in it (the kit's own live rows do not read a calendar, a clock or an own rhythm), and a press on "Uhrzeit" shows the clock at once;
//  4. a day chosen on the open calendar waits for "Speichern" instead of sending the form.

// a capture leaves ?added=<id> in the address for the line under the list; a reload must not show it again
if (new URL(location.href).searchParams.has('added')) {
  const url = new URL(location.href);
  url.searchParams.delete('added');
  history.replaceState(history.state, '', url.pathname + url.search + url.hash);
}

const inTask = (e) => (e.target instanceof Element ? e.target.closest('[id^="task-form"]') : null);
const language = () => document.documentElement.lang || 'en';

// ---------- the words of a line ----------
// the weekdays; the short names stand for a day on their own ("do", "so", "sun" only with a dot)
const WD = [['monday', 'montag'], ['tuesday', 'dienstag'], ['wednesday', 'mittwoch'], ['thursday', 'donnerstag'], ['friday', 'freitag'], ['saturday', 'samstag'], ['sunday', 'sonntag']];
const SHORT = [['mo', 'mo.', 'mon', 'mon.'], ['di', 'di.', 'tue', 'tue.', 'tues'], ['mi', 'mi.', 'wed', 'wed.'], ['do.', 'thu', 'thu.', 'thur', 'thurs'], ['fr', 'fr.', 'fri', 'fri.'], ['sa', 'sa.', 'sat', 'sat.'], ['so.', 'sun.']];
const low = (s) => s.toLowerCase();

function reader(words) {
  const vocab = { a: [], l: [], p: [], ...words };

  const WD_DE = [['montag', 'mo'], ['dienstag', 'di'], ['mittwoch', 'mi'], ['donnerstag', 'do'], ['freitag', 'fr'], ['samstag', 'sa'], ['sonntag', 'so']];
  const WD_EN = [['monday', 'mon'], ['tuesday', 'tue', 'tues'], ['wednesday', 'wed'], ['thursday', 'thu', 'thur', 'thurs'], ['friday', 'fri'], ['saturday', 'sat'], ['sunday', 'sun']];
  const bare = (s) => low(s).replace(/,+$/, '');
  const weekdayOf = (w, german) => (german ? WD_DE : WD_EN).findIndex((n) => n.includes(bare(w)));
  const monthDay = (w) => { const m = /^(\d{1,2})(\.|st|nd|rd|th)$/.exec(bare(w)); return m && +m[1] >= 1 && +m[1] <= 31 ? +m[1] : null; };
  // the weeks the word after "jeden" / "every" says ("2." to "8.", "zweiten", "second", "other"), or null
  const weeksOf = (w, german) => { if ((german ? ['zweiten'] : ['second', 'other']).includes(w)) return 2; const n = monthDay(w); return n >= 2 && n <= 8 ? n : null; };
  // a weekday followed by "im Monat" / "of the month", or after "am 2." / "on the 2nd", is the n-th weekday of a month: no rule, no day
  function ofTheMonth(w, i) {
    const at = (k) => (k < w.length ? low(w[k].t).replace(/[,.]+$/, '') : '');
    if (weekdayOf(w[i].t, true) < 0 && weekdayOf(w[i].t, false) < 0) return false;
    if (i >= 2 && monthDay(w[i - 1].t) !== null && monthDay(w[i - 1].t) <= 5 && ['am', 'on', 'the'].includes(at(i - 2))) return true;
    return (['im', 'des'].includes(at(i + 1)) && ['monat', 'monats'].includes(at(i + 2)))
      || (at(i + 1) === 'of' && (at(i + 2) === 'month' || (['the', 'each', 'every', 'a'].includes(at(i + 2)) && at(i + 3) === 'month')));
  }
  const afterOrdinal = (w, i) => i >= 2 && ['jeden', 'jede', 'every'].includes(low(w[i - 2].t)) && (monthDay(w[i - 1].t) !== null || ['zweiten', 'second', 'other'].includes(low(w[i - 1].t)));

  // the words of the line with their places: [{ t, from, to }]
  const split = (text) => [...text.matchAll(/\S+/g)].map((m) => ({ t: m[0], from: m.index, to: m.index + m[0].length }));

  // the candidate whose name (with its mark) the words from `at` on say, the longest first: { item, n } or null
  function match(w, at, mark, list, name) {
    let best = null;
    for (const c of list) {
      const parts = name(c).split(/\s+/).filter(Boolean);
      if (!parts.length || at + parts.length > w.length || (best && best.n >= parts.length)) continue;
      let same = low(w[at].t) === low(mark + parts[0]);
      for (let k = 1; same && k < parts.length; k++) same = low(w[at + k].t) === low(parts[k]);
      if (same) best = { item: c, n: parts.length };
    }
    return best;
  }

  function dayOf(word) {
    const x = low(word);
    if (x === 'today' || x === 'heute') return 'today';
    if (x === 'tomorrow' || x === 'morgen') return 'tomorrow';
    if (WD.some((n) => n.includes(x)) || SHORT.some((n) => n.includes(x))) return 'weekday';
    const iso = /^(\d{4})-(\d{2})-(\d{2})$/.exec(x);
    if (iso) { const d = new Date(+iso[1], +iso[2] - 1, +iso[3]); return d.getMonth() === +iso[2] - 1 && d.getDate() === +iso[3] ? 'date' : null; }
    const dm = /^(\d{1,2})\.(\d{1,2})\.$/.exec(x);
    if (dm && +dm[2] >= 1 && +dm[2] <= 12 && +dm[1] >= 1 && +dm[1] <= new Date(2000, +dm[2], 0).getDate()) return 'date';
    return null;
  }

  function timeCore(w, at, used) {
    const x = low(w[at].t).replace(/,+$/, '');
    const m = /^([\d:]*)(.*)$/.exec(x);
    const number = m[1];
    let suffix = m[2], n = 1;
    if (!number) return null;
    // a separate "am" is never the suffix: in German it is the preposition
    if (!suffix && at + 1 < w.length && !used[at + 1] && ['uhr', 'pm'].includes(bare(w[at + 1].t))) { suffix = bare(w[at + 1].t); n = 2; }
    if (!['', 'uhr', 'am', 'pm'].includes(suffix)) return null;
    const parts = number.split(':');
    let hour, minute = 0;
    if (parts.length === 1) { if (!suffix || parts[0].length > 2) return null; hour = +parts[0]; }
    else {
      if (parts.length !== 2 || !parts[0] || parts[0].length > 2 || parts[1].length !== 2) return null;
      hour = +parts[0]; minute = +parts[1];
    }
    if (minute > 59) return null;
    if (suffix === 'am' || suffix === 'pm') { if (hour < 1 || hour > 12) return null; } else if (hour > 23) return null;
    return n;
  }
  function timeAt(w, at, used) {
    if (['morgens', 'mittags', 'abends'].includes(bare(w[at].t))) return 1;
    const free = (k) => at + k < w.length && !used[at + k];
    if (low(w[at].t) === 'in' && free(1) && free(2) && low(w[at + 1].t) === 'the' && ['morning', 'evening'].includes(bare(w[at + 2].t))) return 3;
    if (low(w[at].t) === 'at' && free(1) && bare(w[at + 1].t) === 'noon') return 2;
    if (['um', 'at'].includes(low(w[at].t)) && free(1)) { const n = timeCore(w, at + 1, used); if (n) return n + 1; }
    return timeCore(w, at, used);
  }

  // a size (30min, 1,5 h, 2 Stunden; 1 to 600 minutes): the words it takes, or 0
  function sizeAt(w, at, used) {
    const m = /^(\d(?:[\d.,]*\d)?)(.*)$/.exec(bare(w[at].t));
    if (!m) return 0;
    let suffix = m[2], n = 1;
    if (!suffix && at + 1 < w.length && !used[at + 1]) { suffix = low(w[at + 1].t).replace(/[,.]+$/, ''); n = 2; }
    const factor = ['min', 'mins', 'minute', 'minuten', 'minutes'].includes(suffix) ? 1 : ['h', 'std', 'stunde', 'stunden', 'hour', 'hours', 'hr', 'hrs'].includes(suffix) ? 60 : 0;
    const value = m[1].replace(',', '.');
    if (!factor || !/^\d+(\.\d+)?$/.test(value)) return 0;
    const minutes = Math.round(+value * factor);
    return minutes >= 1 && minutes <= 600 ? n : 0;
  }

  function repeatAt(w, at, used) {
    const free = (k) => at + k < w.length && !used[at + k];
    const w0 = low(w[at].t);
    if (['täglich', 'taeglich', 'daily', 'everyday', 'wöchentlich', 'woechentlich', 'weekly', 'monatlich', 'monthly'].includes(w0)) return 1;
    if (['werktags', 'werktäglich', 'werktaeglich', 'workdays', 'weekdays'].includes(w0)) return 1;
    if (!['jeden', 'jede', 'alle', 'every'].includes(w0) || !free(1)) return 0;
    const w1 = low(w[at + 1].t);
    if (['jeden', 'jede', 'every'].includes(w0) && ['werktag', 'workday', 'weekday'].includes(w1)) return 2;
    if (['jeden', 'every'].includes(w0) && ['monat', 'month'].includes(w1) && free(2) && ['am', 'on'].includes(low(w[at + 2].t))) {
      let k = 3;
      if (free(k) && low(w[at + k].t) === 'the') k++;
      if (free(k + 1) && ofTheMonth(w, at + k + 1)) return 0;
      if (free(k) && monthDay(w[at + k].t) !== null) return k + 1;
    }
    if (['jeden', 'jede', 'every'].includes(w0) && ['tag', 'day', 'woche', 'week', 'monat', 'month'].includes(w1)) return 2;
    if (['alle', 'every'].includes(w0) && free(2) && w1.length <= 3 && /^\d+$/.test(w1) && +w1 >= 1 && +w1 <= 365
      && ['tage', 'tagen', 'tag', 'days', 'day', 'wochen', 'woche', 'weeks', 'week', 'monate', 'monaten', 'monat', 'months', 'month'].includes(low(w[at + 2].t))) return 3;
    const german = w0 === 'jeden';
    if ((german || w0 === 'every') && free(2) && weeksOf(w1, german) && weekdayOf(w[at + 2].t, german) >= 0 && !ofTheMonth(w, at + 2)
      && !(free(4) && ['und', 'and', '&'].includes(low(w[at + 3].t)) && weekdayOf(w[at + 4].t, german) >= 0)
      && !(w[at + 2].t.endsWith(',') && free(3) && weekdayOf(w[at + 3].t, german) >= 0)) return 3;
    if (german || w0 === 'every') {
      let k = 1, any = false;
      while (free(k) && weekdayOf(w[at + k].t, german) >= 0) {
        any = true;
        const last = k; k++;
        if (free(k) && ['und', 'and', '&'].includes(low(w[at + k].t)) && free(k + 1) && weekdayOf(w[at + k + 1].t, german) >= 0) k++;
        else if (!w[at + last].t.endsWith(',')) break;
      }
      if (any) return k;
    }
    return 0;
  }

  // what the text says, as the words each mark uses: { words, marks: [{ kind, from, n, value }] }; every line is read for itself (one line is one item)
  function read(text) {
    const words = split(text), marks = [];
    let start = 0;
    for (const line of text.split('\n')) {
      const w = split(line);
      marks.push(...readLine(w).map((m) => ({ ...m, from: m.from + start })));
      start += w.length;
    }
    return { w: words, marks };
  }

  // the marks of one line (a mirror of Capture.Parse; the first of each kind counts, labels may be several)
  function readLine(w) {
    const used = new Array(w.length).fill(false), marks = [];
    const take = (kind, from, n, value) => { for (let k = 0; k < n; k++) used[from + k] = true; marks.push({ kind, from, n, value }); };
    let person = null, area = null, prio = null, day = null, time = null, repeat = null;
    for (let i = 0; i < w.length && !person; i++)
      if (w[i].t.length > 1 && w[i].t[0] === '+') { const m = match(w, i, '+', vocab.p, (x) => x); if (m) { person = m; take('person', i, m.n, m.item); } }
    for (let i = 0; i < w.length; i++) {
      if (used[i] || w[i].t.length < 2 || w[i].t[0] !== '@') continue;
      const l = vocab.l.length ? match(w, i, '@', vocab.l, (x) => x) : null;
      if (l) take('label', i, l.n, l.item);
      else if (!person) { const m = match(w, i, '@', vocab.p, (x) => x); if (m) { person = m; take('person', i, m.n, m.item); } }
    }
    for (let i = 0; i < w.length && !prio; i++)
      if (!used[i] && /^![1-3]$/.test(w[i].t)) { prio = w[i].t; take('prio', i, 1, w[i].t); }
    for (let i = 0; i < w.length && !area; i++)
      if (w[i].t.length > 1 && w[i].t[0] === '#') { const m = match(w, i, '#', vocab.a.filter((a) => !person || a.h), (x) => x.n); if (m) { area = m; take('area', i, m.n, m.item.n); } }
    for (let i = 0; i < w.length && !repeat; i++)
      if (!used[i]) { const n = repeatAt(w, i, used); if (n) { repeat = n; take('repeat', i, n, null); } }
    for (let i = 0; i < w.length && !time; i++)
      if (!used[i]) { const n = timeAt(w, i, used); if (n) { time = n; take('time', i, n, null); } }
    for (let i = 0; i < w.length && !day; i++)
      if (!used[i] && !afterOrdinal(w, i) && !ofTheMonth(w, i)) {
        const d = dayOf(w[i].t);
        if (!d) continue;
        day = d;
        // the German "am" right before the day goes with it (am Montag)
        const lead = i > 0 && !used[i - 1] && low(w[i - 1].t) === 'am' ? 1 : 0;
        take('day', i - lead, 1 + lead, d);
        marks[marks.length - 1].lead = lead;
      }
    for (let i = 0, size = false; i < w.length && !size; i++)
      if (!used[i]) { const n = sizeAt(w, i, used); if (n) { size = true; take('size', i, n, null); } }
    return marks;
  }

  return read;
}

function wordsIn(form) {
  try { return JSON.parse(form.querySelector('[data-words]')?.dataset.words || '{}'); } catch { return {}; }
}

  const iso = (d) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
function dayIs(word) {
    const x = low(word), today = new Date();
    today.setHours(0, 0, 0, 0);
    const on = (n) => new Date(today.getFullYear(), today.getMonth(), today.getDate() + n);
    if (x === 'today' || x === 'heute') return iso(today);
    if (x === 'tomorrow' || x === 'morgen') return iso(on(1));
    const wd = [...Array(7).keys()].find((k) => WD[k].includes(x) || SHORT[k].includes(x));
    if (wd !== undefined) return iso(on((wd - (today.getDay() + 6) % 7 + 7) % 7 || 7));
    if (/^\d{4}-\d{2}-\d{2}$/.test(x)) return x;
    const dm = /^(\d{1,2})\.(\d{1,2})\.$/.exec(x);
    if (!dm) return '';
    const d = new Date(today.getFullYear(), +dm[2] - 1, +dm[1]);
    return iso(d >= today ? d : new Date(today.getFullYear() + 1, +dm[2] - 1, +dm[1]));
  }
function timeIs(words) {
    const x = low(words);
    if (/morgens|morning/.test(x)) return '08:00';
    if (/mittags|noon/.test(x)) return '12:00';
    if (/abends|evening/.test(x)) return '18:00';
    const m = /(\d{1,2})(?::(\d{2}))?\s*(uhr|am|pm)?/.exec(x);
    if (!m) return '';
    let hour = +m[1];
    if (m[3] === 'pm' && hour < 12) hour += 12;
    if (m[3] === 'am' && hour === 12) hour = 0;
    return `${String(hour).padStart(2, '0')}:${m[2] || '00'}`;
  }

// ---------- the rows ----------
const rowOf = (form, name) => form.querySelector(`[name="${name}"]`)?.closest('.fr');
function show(row, words, empty = '') {
  const value = row?.querySelector('.fr-v');
  if (!value) return;
  value.classList.toggle('none', !words);
  value.textContent = words || empty;
}
const dayWords = (isoDay) => (isoDay ? new Intl.DateTimeFormat(language(), { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'UTC' }).format(new Date(isoDay + 'T00:00:00Z')).replace(/^(\p{L}+)\./u, '$1').replace(/\.$/, '') : '');
const emptyWords = (form) => form.querySelector('[data-none]')?.dataset.none || '';

document.addEventListener('marks', (e) => {
  const form = inTask(e);
  if (!form || !form.querySelector('[data-words]') || e.target.name !== 'title') return;
  const read = reader(wordsIn(form));
  const { w, marks } = read(e.detail.text);
  for (const m of marks) for (let k = 0; k < m.n; k++) e.detail.marks.push({ from: w[m.from + k].from, length: w[m.from + k].to - w[m.from + k].from });
  if (e.detail.text.split('\n').filter((l) => l.trim()).length > 1) return;
  const said = (kind) => {
    const m = marks.find((x) => x.kind === kind);
    return m ? w.slice(m.from + (m.lead || 0), m.from + m.n).map((x) => x.t).join(' ') : '';
  };
  // shown only where nothing was chosen by hand
  const day = said('day'), time = said('time');
  if (!form.elements.due.value) show(rowOf(form, 'due'), day ? dayWords(dayIs(day)) : '', emptyWords(form));
  if (!form.elements.time.value) show(rowOf(form, 'time'), time ? timeIs(time) : '', emptyWords(form));
});

function rhythm(form) {
  const row = rowOf(form, 'repeat');
  const chosen = form.querySelector('input[name="repeat"]:checked');
  if (!row || !chosen) return;
  const title = chosen.closest('label')?.querySelector('.choice-title')?.textContent || '';
  if (chosen.value === 'once') return show(row, '', emptyWords(form));
  if (chosen.value !== 'own') return show(row, title);
  const every = form.querySelector('input[name="n"]')?.value || '';
  const unit = form.querySelector('select[name="unit"]');
  const days = [...form.querySelectorAll('input[name="wd"]:checked')].map((b) => b.closest('label').textContent.trim());
  const words = [form.querySelector('label[for="f-n"]')?.textContent, every, unit?.selectedOptions[0]?.textContent];
  if (unit?.value === 'week' && days.length) words.push(row.querySelector('[role="group"]')?.getAttribute('aria-label'), days.join(' '));
  show(row, words.filter(Boolean).join(' '));
}

document.addEventListener('change', (e) => {
  const form = inTask(e);
  if (!form) return;
  if (e.target.name === 'due') show(rowOf(form, 'due'), dayWords(e.target.value), emptyWords(form));
  else if (e.target.name === 'time') show(rowOf(form, 'time'), e.target.value, emptyWords(form));
  else if (['repeat', 'n', 'unit', 'wd'].includes(e.target.name)) rhythm(form);
}, true);

// the clock shows at once when its row opens (toggle does not bubble)
document.addEventListener('toggle', (e) => {
  const row = e.target;
  if (row instanceof HTMLDetailsElement && row.open && row.closest('[id^="task-form"]') && row.querySelector('input[name="time"]')) row.querySelector('.ck-button')?.click();
}, true);

document.addEventListener('click', (e) => {
  const calendar = e.target instanceof Element ? e.target.closest('[id^="task-form"] b-date[data-at-once]') : null;
  if (calendar) calendar.removeAttribute('data-at-once');
}, true);

// a new task starts in its title also with a finger (the window otherwise keeps a phone's keyboard away): when the window takes the focus for itself, hand it on once
const started = new WeakSet();
document.addEventListener('focusin', (e) => {
  const dialog = e.target instanceof HTMLDialogElement ? e.target : null;
  const title = dialog?.querySelector('[id^="task-form"] [data-words] textarea[name="title"]');
  if (!title || started.has(title)) return;
  started.add(title);
  title.focus({ preventScroll: true });
});

// ---------- Enter ----------
// the next step's field: a copy of the one just filled, under the next free number
function nextStep(steps, field) {
  const inputs = [...steps.querySelectorAll('input')];
  const after = field.nextElementSibling?.querySelector('input');
  if (after && !after.value.trim()) return after.focus();
  const prefix = steps.dataset.steps;
  const number = Math.max(...inputs.map((i) => +i.name.slice(prefix.length))) + 1;
  const copy = field.cloneNode(true);
  const input = copy.querySelector('input');
  input.name = prefix + number;
  input.id = 'f-' + prefix + number;
  input.value = '';
  copy.querySelector('label')?.setAttribute('for', input.id);
  field.after(copy);
  input.focus();
}

// ---------- the star turns without a post ----------
document.addEventListener('click', (e) => {
  const key = e.target instanceof Element ? e.target.closest('[id^="task-form"] button[name="flip"]') : null;
  if (!key) return;
  e.preventDefault();
  const box = key.closest('.tdb-star');
  const on = box.classList.toggle('on');
  box.querySelector('input[name="star"]').value = on ? '1' : '0';
  key.setAttribute('aria-pressed', String(on));
});

const touch = matchMedia('(pointer: coarse)');
document.addEventListener('keydown', (e) => {
  const form = inTask(e);
  if (!form || e.key !== 'Enter' || e.shiftKey || e.isComposing || e.defaultPrevented) return;
  const steps = e.target.closest?.('[data-steps]');
  if (steps) {
    e.preventDefault();
    if (e.target.value.trim()) nextStep(steps, e.target.closest('.field'));
  } else if (e.target.name === 'title' && !touch.matches) {
    e.preventDefault();
    if (e.target.value.trim()) form.requestSubmit(document.querySelector('button[form^="task-form"][type="submit"]'));
  }
});
