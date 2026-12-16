// Contact us form: hides a field while another field has a given value (the "hiddenWhen" rule
// in Data/ContactForm/contact-form.json). Progressive enhancement only. Without JavaScript the
// field shows, and the server ignores its value when the rule hides it.
(function () {
  'use strict';

  var form = document.querySelector('form[action="/contact"]');
  if (!form) return;

  var targets = form.querySelectorAll('[data-hidden-when-field]');
  if (targets.length === 0) return;

  function selectedValue(name) {
    var checked = form.querySelector('input[name="' + CSS.escape(name) + '"]:checked');
    return checked ? checked.value : null;
  }

  function update() {
    for (var i = 0; i < targets.length; i++) {
      var target = targets[i];
      var field = target.getAttribute('data-hidden-when-field');
      var value = target.getAttribute('data-hidden-when-value');
      target.hidden = selectedValue(field) === value;
    }
  }

  form.addEventListener('change', update);
  update();
})();
