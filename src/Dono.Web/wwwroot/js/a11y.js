window.bloodMatchA11y = {
    focusDialog: function (dialogId) {
        const el = document.getElementById(dialogId);
        if (el) {
            el.focus();
        }
    },

    trapTabKey: function (dialogId, event) {
        if (!event || event.key !== 'Tab') {
            return;
        }
        const root = document.getElementById(dialogId);
        if (!root) {
            return;
        }
        const focusable = root.querySelectorAll(
            'a[href], button:not([disabled]), textarea:not([disabled]), input:not([disabled]), select:not([disabled]), [tabindex]:not([tabindex="-1"])'
        );
        if (focusable.length === 0) {
            return;
        }
        const first = focusable[0];
        const last = focusable[focusable.length - 1];
        if (event.shiftKey && document.activeElement === first) {
            event.preventDefault();
            last.focus();
        } else if (!event.shiftKey && document.activeElement === last) {
            event.preventDefault();
            first.focus();
        }
    }
};
