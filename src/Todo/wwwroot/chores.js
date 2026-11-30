/* The pages of the chores (milestone 1, docs/ARCHITECTURE.md, section 7):
 *   Heute       what is overdue, due today and in the next 7 days; one tap ticks it off (with undo)
 *   Aufgaben    every chore as a table(), filtered by area, the add button in the actionBar()
 *   one chore   when it is due, the rule, how often in 30/90/365 days, the usual gap, a year by month, the history; entering a forgotten completion
 * Everything from the base's kit (KIT-02); the one part it lacks, the round tick button, is a stopgap in app.css (CODE-07). */
import { t, tp, fmtDay, fmtNumber, locale } from '/base/i18n.js';
import { h, icon, api, openDialog, confirmDialog, actionBar, toast, field, segmented, clearErrors, showErrors, emptyState, badge, errorText, ApiError } from '/base/base.js';
import { table, chips, numberBox, numberStrip, avatar } from '/base/parts.js';

/* ---------- days: the server sends local days as "YYYY-MM-DD"; they are compared as days, never as instants ---------- */

const dayNum = (s) => Math.round(Date.UTC(+s.slice(0, 4), +s.slice(5, 7) - 1, +s.slice(8, 10)) / 86400000);
const dayDate = (s) => new Date(+s.slice(0, 4), +s.slice(5, 7) - 1, +s.slice(8, 10), 12);
const isoDay = (d) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
const addDays = (s, n) => { const d = dayDate(s); d.setDate(d.getDate() + n); return isoDay(d); };
/** A UUID version 7 (time, then random): the page names a completion itself, so a request sent twice makes one completion (docs/ARCHITECTURE.md). */
function uuid7() {
  const b = crypto.getRandomValues(new Uint8Array(16)), ms = Date.now();
  for (let i = 0; i < 6; i++) b[i] = Math.floor(ms / 2 ** (8 * (5 - i))) & 255;
  b[6] = (b[6] & 15) | 0x70; b[8] = (b[8] & 63) | 0x80;
  const x = [...b].map((v) => v.toString(16).padStart(2, '0')).join('');
  return `${x.slice(0, 8)}-${x.slice(8, 12)}-${x.slice(12, 16)}-${x.slice(16, 20)}-${x.slice(20)}`;
}
/** "heute", "gestern", "vor 3 Tagen", "morgen", "in 5 Tagen"; beyond two weeks the date (I18N-01: through the locale of the person). */
function relDay(s, today) {
  const n = dayNum(s) - dayNum(today);
  if (Math.abs(n) > 14) return fmtDay(dayDate(s));
  return new Intl.RelativeTimeFormat(locale(), { numeric: 'auto' }).format(n, 'day');
}
// the short names of the weekdays, Monday first (1 January 2024 was a Monday)
const weekdayNames = () => Array.from({ length: 7 }, (_, i) => new Date(2024, 0, 1 + i, 12).toLocaleDateString(locale(), { weekday: 'short' }));

/** How the chore comes back, in words: "7 Tage nach dem letzten Mal", "alle 2 Wochen", "Mo, Do". */
export function ruleText(r) {
  if (r.kind === 'weekdays') {
    const names = weekdayNames().filter((_, i) => r.days & (1 << i)).join(', ');
    return r.n > 1 ? t('rule.weekdaysEvery', { days: names, n: r.n }) : names;
  }
  return tp(`rule.${r.kind}.${r.unit}`, r.n);
}

/** When it is due, in words, with the tone of a badge. */
function dueBadge(c, today) {
  if (c.paused) return badge(t('state.paused'), '');
  if (c.state === 'overdue') return badge(tp('state.late', c.late), 'danger');
  if (c.state === 'due') return badge(t('state.today'), 'accent');
  return badge(relDay(c.due, today), c.state === 'soon' ? 'tertiary' : '');
}
const lastText = (c, today) => (c.lastOn ? t('chore.last', { when: relDay(c.lastOn, today) }) : t('chore.never'));
const areaMark = (c) => (c.areaName ? avatar({ name: c.areaName, icon: c.areaIcon || 'home', cat: c.areaCat ?? 0, size: 's' }) : null);

/* ---------- STOPGAP for the base (CODE-07): bars of counts, one per month. chart() of the base draws smooth areas only, which make bumps
 * between separate monthly counts. Reported to the base chief chat; replace it by the base's bars when the catalogue has them (styles in app.css).
 * data: [{ label, short, title, n }]. Heights are set through the CSSOM (element.style), never as a style attribute (SEC-02). ---------- */
function monthBars({ title, data }) {
  const max = Math.max(1, ...data.map((d) => d.n));
  const summary = data.map((d) => `${d.title}: ${fmtNumber(d.n)}`).join(', ');
  const cols = data.map((d) => {
    const fill = h('span', { class: 'month-bar-fill' + (d.n ? '' : ' none') });
    fill.style.setProperty('--p', String(Math.round((d.n / max) * 100)));
    return h('div', { class: 'month-bar' },
      h('span', { class: 'month-bar-n', text: d.n ? fmtNumber(d.n) : '' }),
      h('span', { class: 'month-bar-track' }, fill),
      h('span', { class: 'month-bar-label' }, h('span', { class: 'm-short', text: d.short }), h('span', { class: 'm-narrow', text: d.label })));
  });
  return h('section', { class: 'card stack s' },
    h('h2', { class: 'card-title', text: title }),
    h('div', { class: 'month-bars', role: 'img', 'aria-label': `${title}: ${summary}` }, cols));
}

/* ---------- STOPGAP for the base (CODE-07): a round button that ticks a row off in one tap. Reported to the base chief chat;
 * replace it by the base's part when the catalogue has one (styles in app.css). ---------- */
function tickButton({ label, run }) {
  const b = h('button', { class: 'tick-button', type: 'button', 'aria-label': label }, icon('check'));
  b.addEventListener('click', async (e) => {
    e.stopPropagation();
    if (b.disabled) return;
    b.disabled = true; b.classList.add('done');
    try { await run(); } catch (err) { b.classList.remove('done'); b.disabled = false; toast(errorText(err), { kind: 'danger' }); }
  });
  return b;
}

export function chorePages(pages) {
  // the bar at the bottom belongs to the page that made it: made anew each time the page is drawn, gone when the page changes
  let bar = null;
  const addBar = (actions) => { bar?.close(); bar = actionBar({ actions }); };
  addEventListener('hashchange', () => { bar?.close(); bar = null; });
  const newBar = () => addBar([{ label: t('chore.new'), icon: 'plus', kind: 'primary', run: () => { editChore(null, pages.refresh); return false; } }]);

  /** Ticks a chore off now and offers to undo it. Returns the chore as it is after. */
  async function tick(c, after) {
    const r = await api('POST', `/api/chores/${c.id}/done`, { id: uuid7() });
    toast(t('chore.doneToast', { name: c.name }), { kind: 'ok', action: { label: t('common.undo'), run: async () => {
      try { await api('DELETE', '/api/completions/' + r.completion); await after(); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
    } } });
    await after();
    return r.chore;
  }

  /* ---------- Heute ---------- */
  async function todayPage() {
    const holder = h('div', { class: 'page columns' });
    async function draw() {
      const { today, items } = await api('GET', '/api/today');
      const group = (state) => items.filter((c) => c.state === state);
      const section = (title, list, tone) => (list.length ? h('section', { class: 'card stack s' },
        h('div', { class: 'card-head' }, h('h2', { class: 'card-title', text: title }), badge(fmtNumber(list.length), tone)),
        h('div', { class: 'list' }, list.map((c) => h('div', { class: 'row chore-row' },
          tickButton({ label: t('chore.tickLabel', { name: c.name }), run: () => tick(c, draw) }),
          h('a', { class: 'row-main row-link', href: '#/chores/' + c.id },
            h('span', { class: 'row-title', text: c.name }),
            h('span', { class: 'row-sub', text: [c.areaName, c.state === 'soon' ? relDay(c.due, today) : c.state === 'overdue' ? tp('state.late', c.late) : lastText(c, today)].filter(Boolean).join(' · ') })),
          h('span', { class: 'row-end' }, areaMark(c)))))) : null);
      const open = group('overdue').length + group('due').length;
      holder.replaceChildren(...(items.length ? [
        open ? null : h('section', { class: 'card' }, emptyState({ icon: 'check', title: t('today.clear.title'), text: t('today.clear.text') })),
        section(t('today.overdue'), group('overdue'), 'danger'),
        section(t('today.due'), group('due'), 'accent'),
        section(t('today.soon'), group('soon'), 'tertiary'),
      ].filter(Boolean) : [h('section', { class: 'card' }, emptyState({ icon: 'check', title: t('today.empty.title'), text: t('today.empty.text'),
        action: { label: t('nav.chores'), icon: 'list', run: () => pages.go('/chores') } }))]));
      return today;
    }
    const today = await draw();
    let hiddenAt = 0;
    const back = () => {
      if (document.hidden) { hiddenAt = Date.now(); return; }
      if (!holder.isConnected) { document.removeEventListener('visibilitychange', back); return; }
      if (hiddenAt && Date.now() - hiddenAt > 10 * 60 * 1000) draw().catch(() => {});
    };
    document.addEventListener('visibilitychange', back);
    newBar();
    return { title: t('today.title'), sub: fmtDay(dayDate(today), { dateStyle: 'full' }), body: holder };
  }

  /* ---------- Aufgaben: every chore ---------- */
  async function listPage() {
    const { items: areas } = await api('GET', '/api/areas');
    let area = '', rows = [], next = null, today = '';
    const list = table({
      label: t('chores.title'),
      columns: [
        { key: 'name', label: t('chore.name'), render: (r) => h('a', { href: '#/chores/' + r.id, text: r.name }) },
        { key: 'due', label: t('chore.next'), render: (r) => dueBadge(r, today) },
        { key: 'rule', label: t('chore.rule'), render: (r) => ruleText(r.rule), from: 'm' },
        { key: 'area', label: t('chore.area'), render: (r) => r.areaName || '–', from: 'm' },
        { key: 'last', label: t('chore.lastDone'), render: (r) => (r.lastOn ? relDay(r.lastOn, today) : '–'), from: 'l' },
        { key: 'count30', label: t('stats.30'), render: (r) => fmtNumber(r.count30), align: 'end', from: 'l' },
      ],
      actions: (r) => (r.paused ? [] : [{ label: t('chore.done'), icon: 'check', kind: 'main', run: async () => {
        try { await tick(r, () => load(true)); } catch (e) { toast(errorText(e), { kind: 'danger' }); }
      } }]),
      onRowClick: (r) => pages.go('/chores/' + r.id),
    });
    const holder = h('div', null, list.el);
    const more = h('button', { class: 'btn ghost wide', type: 'button', text: t('common.more'), hidden: true, onclick: () => load(false) });
    async function load(fresh) {
      const page = await api('GET', '/api/chores?limit=100' + (area ? '&area=' + encodeURIComponent(area) : '') + (!fresh && next ? '&cursor=' + encodeURIComponent(next) : ''));
      today = page.today;
      rows = fresh ? page.items : [...rows, ...page.items];
      list.set({ rows });
      next = page.next || null;
      more.hidden = !next;
      holder.replaceChildren(rows.length ? list.el
        : area ? emptyState({ icon: 'search', title: t('chores.noneInArea.title'), text: t('chores.noneInArea.text') })
        : emptyState({ icon: 'list', title: t('chores.empty.title'), text: t('chores.empty.text') }));
    }
    const filter = areas.length ? chips({ label: t('chore.area'), value: '',
      items: [{ value: '', label: t('chores.allAreas') }, ...areas.map((a) => ({ value: a.id, label: a.name, icon: a.icon }))],
      onchange: (v) => { area = v; load(true).catch((e) => toast(errorText(e), { kind: 'danger' })); } }) : null;
    await load(true);
    newBar();
    return { title: t('chores.title'), sub: t('chores.sub'), body: h('div', { class: 'page stack' }, filter, holder, more) };
  }

  /* ---------- one chore ---------- */
  async function chorePage({ id }) {
    const d = await api('GET', '/api/chores/' + encodeURIComponent(id));
    const c = d.chore, today = d.today;
    let history = d.completions, next = d.next;
    const gap = d.usualGap == null ? '–' : tp('stats.days', Math.round(d.usualGap));
    const months = d.months.map((m) => ({ label: dayDate(m.month).toLocaleDateString(locale(), { month: 'narrow' }),
      short: dayDate(m.month).toLocaleDateString(locale(), { month: 'short' }),
      title: dayDate(m.month).toLocaleDateString(locale(), { month: 'long', year: 'numeric' }), n: m.count }));

    const historyList = h('div', { class: 'list' });
    const moreHistory = h('button', { class: 'btn ghost wide', type: 'button', text: t('common.more'), onclick: async () => {
      const page = await api('GET', `/api/chores/${c.id}/completions?limit=50&cursor=${encodeURIComponent(next)}`);
      history = [...history, ...page.items]; next = page.next || null; drawHistory();
    } });
    function drawHistory() {
      moreHistory.hidden = !next;
      historyList.replaceChildren(...(history.length ? history.map((k) => h('div', { class: 'row' },
        h('span', { class: 'row-lead' }, icon(k.source === 'later' ? 'edit' : 'check')),
        h('div', { class: 'row-main' },
          h('span', { class: 'row-title', text: fmtDay(dayDate(k.doneOn), { weekday: 'short', day: 'numeric', month: 'long', year: 'numeric' }) }),
          h('span', { class: 'row-sub', text: [Math.abs(dayNum(k.doneOn) - dayNum(today)) <= 14 ? relDay(k.doneOn, today) : null, k.source === 'later' ? t('history.later') : k.dueOn && dayNum(k.doneOn) > dayNum(k.dueOn) ? tp('history.late', dayNum(k.doneOn) - dayNum(k.dueOn)) : null, k.note || null].filter(Boolean).join(' · ') })),
        h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('history.remove'), onclick: () => removeCompletion(k) }, icon('trash'))))
        : [emptyState({ icon: 'clock', title: t('history.empty.title'), text: t('history.empty.text') })]));
    }
    async function removeCompletion(k) {
      if (!await confirmDialog({ title: t('history.removeTitle'), text: t('history.removeText', { day: fmtDay(dayDate(k.doneOn)) }), confirmLabel: t('history.remove'), danger: true })) return;
      try {
        await api('DELETE', '/api/completions/' + k.id);
        toast(t('history.removed'), { kind: 'ok', action: { label: t('common.undo'), run: async () => {
          try { await api('POST', `/api/completions/${k.id}/restore`); pages.refresh(); }
          catch (e) { toast(errorText(e), { kind: 'danger' }); }
        } } });
        pages.refresh();
      } catch (e) { toast(errorText(e), { kind: 'danger' }); }
    }
    drawHistory();

    const pause = async () => {
      try { await api('PUT', `/api/chores/${c.id}/paused`, { paused: !c.paused }); toast(c.paused ? t('chore.resumed') : t('chore.pausedToast'), { kind: 'ok' }); pages.refresh(); }
      catch (e) { toast(errorText(e), { kind: 'danger' }); }
    };
    const remove = async () => {
      if (!await confirmDialog({ title: t('chore.deleteTitle'), text: tp('chore.deleteText', c.total, { name: c.name }), confirmLabel: t('common.delete'), danger: true })) return;
      try { await api('DELETE', `/api/chores/${c.id}?version=${c.version}`); toast(t('chore.deleted'), { kind: 'ok' }); pages.go('/chores'); }
      catch (e) { toast(errorText(e), { kind: 'danger' }); }
    };
    const doneNow = h('button', { class: 'btn primary', type: 'button', disabled: c.paused, onclick: async (e) => {
      e.currentTarget.disabled = true;
      try { await tick(c, pages.refresh); } catch (err) { e.currentTarget.disabled = false; toast(errorText(err), { kind: 'danger' }); }
    } }, icon('check'), t('chore.done'));

    return {
      title: c.name,
      sub: [c.areaName, ruleText(c.rule)].filter(Boolean).join(' · '),
      back: '#/chores',
      actions: [h('button', { class: 'btn ghost icon-only', type: 'button', 'aria-label': t('common.edit'), onclick: () => editChore(c, pages.refresh) }, icon('edit'))],
      body: h('div', { class: 'page stack' },
        h('section', { class: 'card stack' },
          h('div', { class: 'cluster between' },
            h('div', { class: 'stack s' },
              h('div', { class: 'cluster' }, dueBadge(c, today), c.paused ? null : h('span', { class: 'muted', text: fmtDay(dayDate(c.due), { weekday: 'long', day: 'numeric', month: 'long' }) })),
              h('span', { class: 'muted', text: lastText(c, today) })),
            h('div', { class: 'cluster' },
              h('button', { class: 'btn outline', type: 'button', onclick: () => enterLater(c) }, icon('clock'), t('chore.later')), doneNow)),
          c.note ? h('p', { class: 'pre', text: c.note }) : null),
        // four numbers as a 2×2 grid on a phone, so the usual gap is never hidden behind a sideways scroll (app.css)
        h('div', { class: 'stats-grid' }, numberStrip([
          numberBox({ icon: 'check', value: c.count30, label: t('stats.30') }),
          numberBox({ icon: 'chart', value: c.count90, label: t('stats.90') }),
          numberBox({ icon: 'activity', value: c.count365, label: t('stats.365') }),
          numberBox({ icon: 'clock', value: gap, label: t('stats.gap') }),
        ], t('stats.title'))),
        monthBars({ title: t('stats.months'), data: months }),
        h('section', { class: 'card stack s' }, h('div', { class: 'card-head' }, h('h2', { class: 'card-title', text: t('history.title') }), badge(fmtNumber(c.total), '')),
          historyList, moreHistory),
        h('div', { class: 'cluster between' },
          h('button', { class: 'btn ghost danger', type: 'button', onclick: remove }, icon('trash'), t('common.delete')),
          h('button', { class: 'btn ghost', type: 'button', onclick: pause }, icon(c.paused ? 'play' : 'pause'), c.paused ? t('chore.resume') : t('chore.pause')))),
    };
  }

  /* ---------- a forgotten completion, entered afterwards with its day ---------- */
  function enterLater(c) {
    // the today of the person comes from the server's answers; the browser's day is good enough as the default and the limit of the field
    const today = isoDay(new Date());
    const form = h('form', { class: 'form' },
      h('p', { class: 'muted', text: t('later.text', { name: c.name }) }),
      field({ label: t('later.day'), name: 'on', type: 'date', value: addDays(today, -1), max: today, min: addDays(today, -3 * 365), required: true }),
      field({ label: t('later.note'), name: 'note', type: 'textarea', rows: 2, maxlength: 500, hint: t('later.noteHint') }));
    const dialog = openDialog({ title: t('later.title'), body: form, actions: [
      { label: t('common.cancel'), kind: 'ghost' },
      { label: t('later.save'), kind: 'primary', run: async () => {
        clearErrors(form);
        const on = form.elements.on.value;
        try { await api('POST', `/api/chores/${c.id}/done`, { id: uuid7(), on: on || null, note: form.elements.note.value }); }
        catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return false; }
        toast(t('later.saved', { day: fmtDay(dayDate(on)) }), { kind: 'ok' });
        pages.refresh();
      } }] });
    form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
  }

  return { todayPage, listPage, chorePage };
}

/* ---------- make or change a chore: one form in a dialog ---------- */
export async function editChore(c, done) {
  const { items: areas } = await api('GET', '/api/areas');
  const rule = c ? c.rule : { kind: 'after', n: 7, unit: 'day', days: 0 };
  let kind = rule.kind;
  const today = isoDay(new Date());
  const unitOptions = (n) => [['day', tp('unit.day', n)], ['week', tp('unit.week', n)], ['month', tp('unit.month', n)]];

  const areaField = field({ label: t('chore.area'), name: 'areaId', type: 'select', value: c?.areaId || '',
    options: [['', t('chore.noArea')], ...areas.map((a) => [a.id, a.name]), ['new', t('chore.newArea')]],
    onchange: (v) => { newArea.hidden = v !== 'new'; if (v === 'new') newArea.querySelector('input').focus(); } });
  const newArea = field({ label: t('area.name'), name: 'newArea', maxlength: 60, autocomplete: 'off', placeholder: t('area.placeholder') });
  newArea.hidden = true;

  const nField = field({ label: t('chore.n'), name: 'n', type: 'number', value: String(rule.n), min: 1, max: 365, inputmode: 'numeric', required: true });
  const unitField = field({ label: t('chore.unit'), name: 'unit', type: 'select', value: rule.unit === 'week' && kind === 'weekdays' ? 'week' : rule.unit, options: unitOptions(rule.n) });
  const names = weekdayNames();
  const dayChips = chips({ label: t('chore.days'), multiple: true, value: names.map((_, i) => String(i)).filter((i) => rule.days & (1 << i)),
    items: names.map((n, i) => ({ value: String(i), label: n })) });
  const daysField = h('div', { class: 'field', dataset: { field: 'days' } }, h('span', { class: 'field-label', text: t('chore.days') }), dayChips,
    h('p', { class: 'field-error', hidden: true }));
  const everyRow = h('div', { class: 'rule-row' }, nField, unitField);
  const kindHint = h('p', { class: 'field-hint' });
  const startField = field({ label: t('chore.startsOn'), name: 'startsOn', type: 'date', value: c?.startsOn || today, required: true });
  const sync = () => {
    unitField.hidden = kind === 'weekdays';
    daysField.hidden = kind !== 'weekdays';
    nField.querySelector('label').textContent = kind === 'weekdays' ? t('chore.nWeeks') : t('chore.n');
    kindHint.textContent = t('rule.hint.' + kind);
    startField.querySelector('label').textContent = kind === 'after' ? t('chore.startsOnAfter') : t('chore.startsOn');
  };
  const kindSeg = segmented({ name: 'kind', label: t('chore.kind'), value: kind,
    options: [['after', t('rule.kind.after')], ['every', t('rule.kind.every')], ['weekdays', t('rule.kind.weekdays')]],
    onchange: (v) => { kind = v; sync(); } });
  nField.querySelector('input').addEventListener('input', (e) => {
    const n = Math.max(1, +e.target.value || 1), dd = unitField.querySelector('.dd');
    if (dd && dd.setOptions) dd.setOptions(unitOptions(n));
  });

  const form = h('form', { class: 'form' },
    field({ label: t('chore.name'), name: 'name', value: c?.name || '', maxlength: 120, required: true, autocomplete: 'off', placeholder: t('chore.namePlaceholder') }),
    areaField, newArea,
    h('div', { class: 'field', dataset: { field: 'kind' } }, h('span', { class: 'field-label', text: t('chore.kind') }), kindSeg, kindHint),
    everyRow, daysField, startField,
    field({ label: t('chore.note'), name: 'note', type: 'textarea', rows: 3, value: c?.note || '', maxlength: 2000, hint: t('chore.noteHint') }));
  sync();

  const save = async () => {
    clearErrors(form);
    const v = form.elements;
    try {
      let areaId = v.areaId.value || null;
      if (areaId === 'new') {
        try { areaId = (await api('POST', '/api/areas', { name: v.newArea.value })).id; }
        catch (e) { if (e instanceof ApiError && e.fields && e.fields.name) e.fields = { newArea: e.fields.name }; throw e; }
      }
      const days = dayChips.get().reduce((s, i) => s | (1 << +i), 0);
      const body = { name: v.name.value, note: v.note.value, areaId, kind, n: +v.n.value || null, unit: kind === 'weekdays' ? 'week' : v.unit.value,
        days: kind === 'weekdays' ? days || null : 0, startsOn: v.startsOn.value || null, paused: c ? c.paused : false, version: c ? c.version : null };
      const saved = c ? await api('PUT', '/api/chores/' + c.id, body) : await api('POST', '/api/chores', body);
      toast(c ? t('chore.saved') : t('chore.added', { name: saved.name }), { kind: 'ok' });
    } catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return false; }
    done();
  };
  const dialog = openDialog({ title: c ? t('chore.edit') : t('chore.new'), body: form,
    actions: [{ label: t('common.cancel'), kind: 'ghost' }, { label: c ? t('common.save') : t('chore.add'), kind: 'primary', run: save }] });
  form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
}

/* ---------- the areas, a card of the settings ---------- */
export function areasCard() {
  const list = h('div', { class: 'list' });
  const card = h('section', { class: 'card stack' },
    h('div', { class: 'card-head' }, h('h2', { class: 'card-title', text: t('areas.title') }),
      h('button', { class: 'btn ghost', type: 'button', onclick: () => editArea(null) }, icon('plus'), t('areas.add'))),
    h('p', { class: 'muted small', text: t('areas.text') }), list);
  async function load() {
    try {
      const { items } = await api('GET', '/api/areas');
      list.replaceChildren(...(items.length ? items.map((a) => h('button', { class: 'row', type: 'button', onclick: () => editArea(a) },
        avatar({ name: a.name, icon: a.icon, cat: a.cat }),
        h('span', { class: 'row-main' }, h('span', { class: 'row-title', text: a.name }), h('span', { class: 'row-sub', text: tp('areas.count', a.chores) })),
        h('span', { class: 'row-end' }, icon('right'))))
        : [h('p', { class: 'muted', text: t('areas.none') })]));
    } catch (e) { list.replaceChildren(h('p', { class: 'muted', text: errorText(e) })); }
  }
  const ICONS = ['home', 'drop', 'flame', 'shirt', 'cart', 'coffee', 'paw', 'child', 'car', 'heart', 'pill', 'school', 'briefcase', 'gift', 'bag', 'plug', 'sun', 'star', 'list', 'folder'];
  function editArea(a) {
    let chosenIcon = a?.icon || 'home', chosenCat = a?.cat ?? 0;
    const icons = chips({ label: t('area.icon'), value: chosenIcon, items: ICONS.map((i) => ({ value: i, label: '', icon: i })), onchange: (v) => { chosenIcon = v; } });
    icons.querySelectorAll('.chip').forEach((el, i) => el.setAttribute('aria-label', ICONS[i]));
    const cats = chips({ label: t('area.colour'), value: String(chosenCat), items: Array.from({ length: 10 }, (_, i) => ({ value: String(i), label: String(i + 1) })),
      onchange: (v) => { chosenCat = +v; } });
    cats.querySelectorAll('.chip').forEach((el, i) => { el.classList.add('cat-' + i, 'cat-soft'); });
    const form = h('form', { class: 'form' },
      field({ label: t('area.name'), name: 'name', value: a?.name || '', maxlength: 60, required: true, autocomplete: 'off', placeholder: t('area.placeholder') }),
      h('div', { class: 'field' }, h('span', { class: 'field-label', text: t('area.icon') }), icons),
      h('div', { class: 'field' }, h('span', { class: 'field-label', text: t('area.colour') }), cats));
    const save = async () => {
      clearErrors(form);
      const body = { name: form.elements.name.value, icon: chosenIcon, cat: chosenCat };
      try { a ? await api('PUT', '/api/areas/' + a.id, body) : await api('POST', '/api/areas', body); }
      catch (e) { if (!(e instanceof ApiError)) throw e; showErrors(form, e); return false; }
      toast(t('common.saved'), { kind: 'ok' });
      load();
    };
    const remove = async () => {
      if (!await confirmDialog({ title: t('area.deleteTitle'), text: tp('area.deleteText', a.chores, { name: a.name }), confirmLabel: t('common.delete'), danger: true })) return false;
      try { await api('DELETE', '/api/areas/' + a.id); toast(t('area.deleted'), { kind: 'ok' }); load(); }
      catch (e) { toast(errorText(e), { kind: 'danger' }); return false; }
    };
    const dialog = openDialog({ title: a ? t('area.edit') : t('areas.add'), body: form, actions: [
      a ? { label: t('common.delete'), kind: 'ghost danger', side: 'start', run: remove } : null,
      { label: t('common.cancel'), kind: 'ghost' }, { label: t('common.save'), kind: 'primary', run: save }].filter(Boolean) });
    form.addEventListener('submit', (e) => { e.preventDefault(); dialog.el.querySelector('.dialog-foot .btn.primary').click(); });
  }
  load();
  return card;
}
