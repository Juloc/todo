/* todo: chores of the household with their history (milestone 1, docs/ARCHITECTURE.md).
 *   the frame from shell(), pages from router(), texts through t() (I18N-01), data through api(), forms with field() and showErrors() (FORM-02).
 *   The pages of the chores stand in chores.js; here are the frame, the time zone and the settings. */
import { addMessages, t } from '/base/i18n.js';
import { h, api, pwa, shell, router, toast, field, prefs, errorText } from '/base/base.js';
import { start } from '/base/auth.js';
import { appearanceCard, securityCard, devicesCard, historyCard, installationCard, aboutCard } from '/base/account.js';
import { peopleCard } from '/base/people.js';
import { hubCard } from '/base/hub.js';
import { chorePages, areasCard } from '/chores.js';
import de from '/i18n/de.js';
import en from '/i18n/en.js';

addMessages('de', de);
addMessages('en', en);
pwa();                                  // installable: the service worker, the quiet offline line, "new version"

start({ icon: 'check', onSignedIn: run });

async function run(me) {
  // "today" is the person's day: the server needs their time zone (docs/ARCHITECTURE.md, section 2). The device tells it once; the settings change it.
  if (!prefs.get('todo.zone')) {
    const zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    if (zone) await prefs.set('todo.zone', zone).catch(() => {});
  }

  const frame = shell({
    app: { name: me.app.name, icon: 'check' },
    nav: [
      { label: t('nav.today'), icon: 'sun', href: '#/' },
      { label: t('nav.chores'), icon: 'list', href: '#/chores' },
      { label: t('shell.settings'), icon: 'sliders', href: '#/settings', foot: true },
    ],
    person: { name: me.user },
    menu: [{ label: t('shell.settings'), icon: 'sliders', href: '#/settings' }],
    // somebody who came through the central sign-in is sent on to its sign-out, which ends its own session and tells the other apps
    onSignOut: async () => { const r = await api('POST', '/api/auth/logout'); if (r && r.hubLogoutUrl) location.assign(r.hubLogoutUrl); else location.reload(); },
  });
  document.body.append(frame.el);
  let pages;
  const chores = chorePages({ go: (path) => pages.go(path), refresh: () => pages.refresh() });
  pages = router({
    '/': chores.todayPage,
    '/chores': chores.listPage,
    '/chores/:id': chores.chorePage,
    '/settings': () => settingsPage(me),
  }, frame);

  /* ---------- settings: the cards of the base, with the app's own in between ---------- */
  function settingsPage() {
    const zones = typeof Intl.supportedValuesOf === 'function' ? Intl.supportedValuesOf('timeZone') : [];
    const current = prefs.get('todo.zone', 'Europe/Berlin');
    const zoneCard = h('section', { class: 'card stack' }, h('h2', { class: 'card-title', text: t('settings.day') }),
      field({ label: t('settings.zone'), name: 'zone', type: 'select', value: current, search: true, hint: t('settings.zoneHint'),
        options: (zones.includes(current) ? zones : [current, ...zones]).map((z) => [z, z.replaceAll('_', ' ')]),
        onchange: (v) => prefs.set('todo.zone', v).then(() => toast(t('common.saved'), { kind: 'ok' })).catch((e) => toast(errorText(e), { kind: 'danger' })) }));
    return {
      title: t('settings.title'),
      body: h('div', { class: 'page columns' }, appearanceCard(), areasCard(), zoneCard, securityCard(me), devicesCard(), historyCard(),
        me.roles.includes('admin') ? peopleCard(me) : null, me.roles.includes('admin') ? hubCard(me) : null,
        me.roles.includes('admin') ? installationCard() : null, aboutCard(me)),
    };
  }
}
