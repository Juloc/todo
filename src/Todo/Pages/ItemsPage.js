// STOPGAP for the base (CODE-07, Table.js): shift-click on a check box of the list chooses the whole range between it and the last one clicked, as a file explorer does.
// Without script the check boxes are plain boxes of the bulk form (PAGE-01); this only adds the range. Told to the base chief chat as a missing part of the table.
(() => {
  let last = null;
  document.addEventListener('click', (e) => {
    const box = e.target instanceof Element ? e.target.closest('b-table input.t-check') : null;
    if (!box) return;
    const table = box.closest('b-table');
    const boxes = [...table.querySelectorAll('tbody input.t-check')];
    if (e.shiftKey && last && boxes.includes(last)) {
      const [from, to] = [boxes.indexOf(last), boxes.indexOf(box)].sort((a, b) => a - b);
      for (let i = from; i <= to; i++) boxes[i].checked = box.checked;
      box.dispatchEvent(new Event('change', { bubbles: true }));
    }
    last = box;
  });
})();
