(function () {
    'use strict';

    // Progressive enhancement for deleting a whole email template. Without JavaScript the "Delete
    // template" link opens a confirmation page. With it, the link opens a native <dialog> instead,
    // moves focus into it, and puts focus back on the link when the dialog closes (Cancel, the
    // close button or Esc).

    function init() {
        var trigger = document.getElementById('delete-template-button');
        var dialog = document.getElementById('delete-template-modal');
        if (!trigger || !dialog || typeof dialog.showModal !== 'function') return;

        trigger.addEventListener('click', function (evt) {
            evt.preventDefault();
            dialog.showModal();
            var cancel = dialog.querySelector('[data-testid="delete-template-cancel"]');
            if (cancel) cancel.focus();
        });

        var closers = dialog.querySelectorAll('[data-modal-close]');
        for (var i = 0; i < closers.length; i++) {
            closers[i].addEventListener('click', function () {
                dialog.close();
            });
        }

        // Fires for every way of closing, including Esc.
        dialog.addEventListener('close', function () {
            trigger.focus();
        });
    }

    document.addEventListener('DOMContentLoaded', init);
})();
