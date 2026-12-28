// The new label of the task's window is made with the ticks as they stand on the card: they travel with the name, so none is lost. Without this script the saved labels stay.
document.addEventListener('submit', (e) => {
  const form = e.target;
  const card = form.closest?.('[data-pick-many]');
  if (!card || !form.closest('[data-new]')) return;
  form.querySelectorAll('input[data-tick]').forEach((i) => i.remove());
  const add = (name, value) => {
    const i = document.createElement('input');
    i.type = 'hidden'; i.name = name; i.value = value; i.dataset.tick = '';
    form.append(i);
  };
  add('ticks', '1');
  card.querySelectorAll('input[name="value"]:checked').forEach((box) => add('value', box.value));
}, true);
