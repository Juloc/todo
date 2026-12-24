// On a phone a project's "New step" is a line of the bar's "⋮". Pressed with nothing typed the browser puts the cursor in the field (it is required), but the open menu would stay over it: it is closed first.
// Without this script the menu stays until the next tap, and everything else works.
document.addEventListener('invalid', (e) => {
  if (e.target.form?.id === 'line-form') document.querySelector('.head-more-menu:popover-open')?.hidePopover();
}, true);
