// The words of an opened task that are changed where they stand (TaskSheet.Title, Note; decision 1031): Enter in the title leaves it, which saves (AutoSave.js); a browser without field-sizing gets the height from here.
// Loaded by the page the task opens over (TaskRow), because a card brings no scripts of its own.
import './AutoSave.js';
import { onPage } from './dom.js';

const WORDS = '.ts-title, .ts-note';
const grow = (a) => { a.style.height = 'auto'; a.style.height = a.scrollHeight + 'px'; };

if (typeof document !== 'undefined') {
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Enter' && !e.isComposing && e.target.matches?.('.ts-title')) { e.preventDefault(); e.target.blur(); }
  });
  if (!CSS.supports('field-sizing', 'content')) {
    document.addEventListener('input', (e) => { if (e.target.matches?.(WORDS)) grow(e.target); });
    const all = () => { for (const a of document.querySelectorAll(WORDS)) if (a.offsetWidth) grow(a); };
    onPage(all);
    document.addEventListener('base:card', all);
  }
}
