window.bloodMatchTurnstile = {
    _widgets: {},
    _scriptPromise: null,

    ensureLoaded: function () {
        if (window.turnstile) {
            return Promise.resolve();
        }
        if (this._scriptPromise) {
            return this._scriptPromise;
        }
        this._scriptPromise = new Promise((resolve, reject) => {
            const s = document.createElement('script');
            s.src = 'https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit';
            s.async = true;
            s.defer = true;
            s.onload = () => resolve();
            s.onerror = () => reject(new Error('Failed to load Turnstile script'));
            document.head.appendChild(s);
        });
        return this._scriptPromise;
    },

    render: async function (elementId, siteKey, dotnetHelper) {
        await this.ensureLoaded();
        const container = document.getElementById(elementId);
        if (!container || !window.turnstile) {
            return;
        }
        this.dispose(elementId);
        const widgetId = window.turnstile.render(container, {
            sitekey: siteKey,
            theme: 'light',
            callback: function (token) {
                dotnetHelper.invokeMethodAsync('OnTurnstileVerified', token);
            },
            'expired-callback': function () {
                dotnetHelper.invokeMethodAsync('OnTurnstileExpired');
            },
            'error-callback': function () {
                dotnetHelper.invokeMethodAsync('OnTurnstileExpired');
            }
        });
        this._widgets[elementId] = widgetId;
    },

    reset: function (elementId) {
        const widgetId = this._widgets[elementId];
        if (widgetId !== undefined && window.turnstile) {
            window.turnstile.reset(widgetId);
        }
    },

    dispose: function (elementId) {
        const widgetId = this._widgets[elementId];
        if (widgetId !== undefined && window.turnstile) {
            try { window.turnstile.remove(widgetId); } catch {}
            delete this._widgets[elementId];
        }
    },

    downloadTextFile: function (fileName, content, mimeType) {
        const blob = new Blob([content], { type: mimeType || 'application/json;charset=utf-8' });
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = fileName;
        document.body.appendChild(link);
        link.click();
        document.body.removeChild(link);
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    }
};
