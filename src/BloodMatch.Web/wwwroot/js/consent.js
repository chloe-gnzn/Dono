window.bloodMatchConsent = {
    observeScroll: function (element, dotNetRef, clauseKey) {
        if (!element) {
            return;
        }

        const check = function () {
            if (element.scrollTop + element.clientHeight >= element.scrollHeight - 8) {
                dotNetRef.invokeMethodAsync("OnClauseScrolledToEnd", clauseKey);
                element.removeEventListener("scroll", check);
                return true;
            }
            return false;
        };

        if (!check()) {
            element.addEventListener("scroll", check, { passive: true });
        }
    }
};
