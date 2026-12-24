// Todo's own domain logic on the base's bottom sheet: the words the line names are marked in the field, the chips under it (priority, area) show them and set them, and the day and time read fill the base's picker. The sheet, its opening, Escape and the focus are the base's (BottomSheet.js).
// The field is the base's marked field; without this script it is that form, and the server reads the line (Logic/Capture.cs). This script reads NOTHING the server does not read again on post:
// it only mirrors the token rules of Capture.Parse to colour the words, so a difference between the two is a wrong colour, never a wrong item.
// a capture leaves ?added=<id> in the address for the line under the field; a reload must not show it again
if (new URL(location.href).searchParams.has('added')) {
  const url = new URL(location.href);
  url.searchParams.delete('added');
  history.replaceState(history.state, '', url.pathname + url.search + url.hash);
}

const sheet = document.getElementById('quick-add');
const data = sheet?.querySelector('.qa-data');
const when = sheet?.querySelector('b-whenpick');
const input = sheet?.querySelector('.mf-input');
const form = input?.form;
const chipsEl = sheet?.querySelector('.mf-chips');
function attach(input, chipsEl) {
  let vocab = { a: [], l: [], p: [] };
  try { vocab = { a: [], l: [], p: [], ...JSON.parse(data?.dataset.words || '{}') }; } catch { /* no words: only the marks that need none */ }
  const T = (k, d) => data?.dataset[k] || d;

  const WD = [['monday', 'montag'], ['tuesday', 'dienstag'], ['wednesday', 'mittwoch'], ['thursday', 'donnerstag'], ['friday', 'freitag'], ['saturday', 'samstag'], ['sunday', 'sonntag']];
  // the short names that stand for a day on their own ("do", "so", "sun" only with a dot), and the names of a repeat's weekdays after "jeden" and after "every"
  const SHORT = [['mo', 'mo.', 'mon', 'mon.'], ['di', 'di.', 'tue', 'tue.', 'tues'], ['mi', 'mi.', 'wed', 'wed.'], ['do.', 'thu', 'thu.', 'thur', 'thurs'], ['fr', 'fr.', 'fri', 'fri.'], ['sa', 'sa.', 'sat', 'sat.'], ['so.', 'sun.']];
  const WD_DE = [['montag', 'mo'], ['dienstag', 'di'], ['mittwoch', 'mi'], ['donnerstag', 'do'], ['freitag', 'fr'], ['samstag', 'sa'], ['sonntag', 'so']];
  const WD_EN = [['monday', 'mon'], ['tuesday', 'tue', 'tues'], ['wednesday', 'wed'], ['thursday', 'thu', 'thur', 'thurs'], ['friday', 'fri'], ['saturday', 'sat'], ['sunday', 'sun']];
  const low = (s) => s.toLowerCase();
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

  // the base's marked field asks which words to mark (its mirror paints them); the chips follow the same reading
  input.addEventListener('marks', (e) => {
    const { w, marks } = read(e.detail.text);
    for (const m of marks) for (let k = 0; k < m.n; k++) e.detail.marks.push({ from: w[m.from + k].from, length: w[m.from + k].to - w[m.from + k].from });
    chips(w, marks);
    suggest(w, marks, e.detail.text);
  });

  // the line without the words of one kind, then the new words at its end
  function put(kind, add) {
    const text = input.value, { w, marks } = read(text);
    const cut = marks.filter((m) => m.kind === kind).slice(0, 1);
    let t = text;
    for (const m of cut) t = t.slice(0, w[m.from].from) + t.slice(w[m.from + m.n - 1].to);
    t = t.replace(/[ \t]{2,}/g, ' ').trim();
    input.value = add ? (t ? t + ' ' : '') + add : t;
    input.dispatchEvent(new Event('input'));
    input.focus();
    input.setSelectionRange(input.value.length, input.value.length);
  }

  function chip(icon, text, on, press) {
    const b = document.createElement('button');
    b.type = 'button';
    b.className = 'chip' + (on ? ' on' : '');
    const svg = sheet.querySelector('.qa-icons [data-i="' + icon + '"] svg');
    if (svg) b.append(svg.cloneNode(true));
    b.append(text);
    b.addEventListener('click', press);
    return b;
  }

  function chips(w, marks) {
    const said = (k) => marks.filter((m) => m.kind === k);
    const prio = said('prio')[0], area = said('area')[0];
    const list = [];
    list.push(chip('star', prio ? prio.value : T('tPrio', 'Priority'), !!prio, () => put('prio', !prio ? '!1' : prio.value === '!1' ? '!2' : prio.value === '!2' ? '!3' : '')));
    if (vocab.a.length) list.push(chip('home', area ? area.value : T('tArea', 'Area'), !!area, () => {
      const at = area ? vocab.a.findIndex((a) => a.n === area.value) : -1;
      put('area', at + 1 < vocab.a.length ? '#' + vocab.a[at + 1].n : '');
    }));
    chipsEl.replaceChildren(...list);
  }

  // Enter sends (Shift+Enter is a new line); the field is never sent empty. A phone's keyboard has no Shift+Enter: there Enter is a new line, so several items can be typed, and the plus sends
  const touch = matchMedia('(pointer: coarse)');
  input.addEventListener('keydown', (e) => {
    if (e.key === 'Enter' && !e.shiftKey && !e.isComposing && !touch.matches) { e.preventDefault(); if (input.value.trim()) input.form.requestSubmit(); }
  });

  // the day and the time the line says go into the picker under the field, as a suggestion: what was chosen by hand stays. With several lines the picker is away, each line is read for itself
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
  function suggest(w, marks, text) {
    if (!when) return;
    const several = text.split('\n').filter((l) => l.trim()).length > 1;
    when.hidden = several;
    const day = marks.find((m) => m.kind === 'day'), time = marks.find((m) => m.kind === 'time');
    const read = (m) => w.slice(m.from + (m.lead || 0), m.from + m.n).map((x) => x.t).join(' ');
    when.suggest?.({
      day: several ? '' : (day ? dayIs(read(day)) : '') || form.elements.colday.value,
      time: !several && time ? timeIs(read(time)) : '',
    });
    seen = shownNow();
  }

  // a day or time cleared by hand wins over the words too: the empty field alone says "nothing chosen" to the server, so it is told (noday, notime). A field that was never filled is not cleared.
  const shownNow = () => ({ day: when?.querySelector('.wp-day input')?.value || '', time: when?.querySelector('.wp-time input')?.value || '' });
  let seen = shownNow();
  when?.addEventListener('whenpick', (e) => {
    for (const field of ['day', 'time']) {
      const flag = form.elements['no' + field];
      if (e.detail[field]) flag.value = '';
      else if (seen[field]) flag.value = '1';
    }
    seen = shownNow();
  });

  // the "+" of a column opens this sheet with its day, area or person set; the pill's "New task" opens it with none. Without this script the "+" is a link to the form of a new item.
  document.addEventListener('click', (e) => {
    const box = e.target instanceof Element ? e.target.closest('[data-qa-add]') : null;
    const open = e.target instanceof Element ? e.target.closest('a[href="#quick-add"]') : null;
    if (e.button || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey || (!box && !open)) return;
    if (box) {
      const link = document.querySelector('a[href="#quick-add"]');
      if (!link) return;
      e.preventDefault();
      e.stopPropagation();
      preset(box.dataset, true);
      link.click();
    } else if (e.isTrusted) preset({});
  }, true);
  // a column's "+" starts afresh; the pill only forgets the column: the day and time chosen by hand belong to the text that is still there
  function preset(column, fromColumn) {
    columnOf(column);
    if (fromColumn || !input.value.trim()) {
      form.elements.noday.value = form.elements.notime.value = '';
      when?.reset?.();
    }
    input.dispatchEvent(new Event('input'));
  }
  function columnOf(column) {
    form.elements.colday.value = column.qaAdd || '';
    form.elements.area.value = column.qaArea || '';
    form.elements.person.value = column.qaPerson || '';
    form.elements.household.value = column.qaHousehold || '';
  }
  // the sheet that closes forgets its column, so opening it again in any way (the pill, the keyboard, Back) starts without one; what was typed and chosen by hand stays
  addEventListener('hashchange', () => {
    const e = form.elements;
    if (location.hash === '#quick-add' || !(e.colday.value || e.area.value || e.person.value || e.household.value)) return;
    columnOf({});
    input.dispatchEvent(new Event('input'));
  });

  customElements.whenDefined('b-whenpick').then(() => input.dispatchEvent(new Event('input')));
  input.dispatchEvent(new Event('input'));      // the first marks and chips (the field may have painted before this listened)
}
if (sheet && input && form && chipsEl) attach(input, chipsEl);
