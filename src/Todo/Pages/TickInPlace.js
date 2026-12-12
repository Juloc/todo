// stopgap for base: post a form in the background and swap named parts of the page from the answer, keeping the scroll and showing the answer's toast (CODE-07; see docs/ARCHITECTURE.md).
// Without this script the tick and the toast's "Undo" are plain form posts that lead back to the row (PAGE-01). With it, a tick or the undo button of the toast (one tap, no page that asks) on Today and on All:
//  1. posts the same form in the background (same fields, the session's token, the same origin),
//  2. reads the page the post leads back to (the browser follows the redirect), and puts the parts named in PARTS into the page where they stand,
//  3. shows the toast ("Done", "Taken back") that page carries, and keeps the scroll place.
// Any fault before the post is sent: the form is sent as it is. A fault after it (the post is done): the page the post led to is opened.
const PARTS = ['.today-groups', '.today-side', '.day-line', '.table-bar-head', '.explorer-main', 'b-table'];
const TICK = 'form:has(button.tick-button), form.toast-form';

// a capture leaves ?added=<id> in the address for the line under the field; a reload must not show it again
if (new URL(location.href).searchParams.has('added')) {
  const url = new URL(location.href);
  url.searchParams.delete('added');
  history.replaceState(history.state, '', url.pathname + url.search + url.hash);
}

// the menu's counts (Eingang, Heute: the side menu and the pill of a phone) are not in a part; each link's badge is taken over from the answer (F03, F10); a count that fell to nothing has no badge there, so the old one goes
function syncBadges(next) {
  for (const link of document.querySelectorAll('nav a[href], .tab[href]')) {
    const fresh = [...next.querySelectorAll('nav a[href], .tab[href]')].find((a) => a.getAttribute('href') === link.getAttribute('href') && a.className === link.className);
    if (!fresh) continue;
    const was = link.querySelector('.nav-badge'), now = fresh.querySelector('.nav-badge');
    if (was && now) was.replaceWith(document.importNode(now, true));
    else if (was) was.remove();
    else if (now) (link.querySelector('.tab-pill') ?? link).append(document.importNode(now, true));
  }
}

let busy = false;

addEventListener('submit', async (e) => {
  const form = e.target;
  if (e.defaultPrevented || !(form instanceof HTMLFormElement) || busy || !form.matches(TICK)) return;
  if (typeof DOMParser !== 'function' || typeof fetch !== 'function') return;
  const action = new URL(form.getAttribute('action') || '', location.href);
  if (action.origin !== location.origin) return;
  e.preventDefault();
  busy = true;
  const button = form.querySelector('button.tick-button, button.toast-action');
  button?.setAttribute('disabled', '');
  let answer;
  try {
    answer = await fetch(action, { method: 'POST', body: new URLSearchParams(new FormData(form)), credentials: 'same-origin', headers: { Accept: 'text/html' } });
  } catch {
    busy = false; button?.removeAttribute('disabled');
    form.submit();
    return;
  }
  try {
    const type = answer.headers.get('Content-Type') || '';
    const url = new URL(answer.url);
    if (!answer.ok || !type.includes('text/html') || url.origin !== location.origin) throw new Error('not a page');
    const next = new DOMParser().parseFromString(await answer.text(), 'text/html');
    // the answer must be the page the person is on (a sign-in page or a dialog is not swapped in)
    if (url.pathname !== location.pathname) throw new Error('another page');
    const x = scrollX, y = scrollY;
    let swapped = 0;
    for (const selector of PARTS) {
      const fresh = next.querySelector(selector), old = document.querySelector(selector);
      if (!fresh || !old) continue;
      old.replaceWith(document.importNode(fresh, true));
      swapped++;
    }
    if (!swapped) throw new Error('nothing to swap');
    syncBadges(next);
    const toast = next.querySelector('.toasts');
    if (toast) {
      document.querySelector('.toasts')?.remove();
      document.body.append(document.importNode(toast, true));
    }
    // restore the place now, after the layout of the swapped rows, and once more on the next frame (a later layout, the toast, may have moved it)
    scrollTo(x, y);
    requestAnimationFrame(() => { scrollTo(x, y); requestAnimationFrame(() => scrollTo(x, y)); });
  } catch {
    location.assign(answer.url);
  } finally {
    busy = false;
  }
});
