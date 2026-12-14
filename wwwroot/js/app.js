(function () {
    var taskbar = document.getElementById('taskbar');
    var taskbarToggle = document.getElementById('taskbarToggle');
    if (taskbar && taskbarToggle) {
        taskbarToggle.addEventListener('click', function () {
            var open = taskbar.classList.toggle('is-open');
            taskbarToggle.setAttribute('aria-expanded', open ? 'true' : 'false');
        });
    }

    var themeSelect = document.getElementById('theme');
    if (themeSelect) {
        themeSelect.addEventListener('change', function () {
            var value = themeSelect.value === 'dark' ? 'dark' : 'light';
            document.documentElement.setAttribute('data-theme', value);
            if (themeSelect.form) themeSelect.form.submit();
        });
    }

    var principalSearch = document.getElementById('principalSearch');
    var principalId = document.getElementById('principalId');
    var principalSearchForm = document.getElementById('principalSearchForm');
    var principalOptionsList = document.getElementById('principalOptions');
    if (principalSearch && principalId && principalSearchForm && principalOptionsList) {
        var options = principalOptionsList.querySelectorAll('option');
        var searchUrl = principalSearch.getAttribute('data-search-url');
        var timer = null;
        var requestSeq = 0;

        var idsByLabel = {};
        for (var i = 0; i < options.length; i++) {
            idsByLabel[options[i].value.toLowerCase()] = options[i].getAttribute('data-id');
        }

        function sync() {
            var id = idsByLabel[principalSearch.value.trim().toLowerCase()];
            principalId.value = id || '';
            principalSearch.setCustomValidity('');
        }

        function resizeGrantTable() {
            var wrap = document.querySelector('.grant-table-wrap');
            if (!wrap) return;

            var rect = wrap.getBoundingClientRect();
            var viewportHeight = window.innerHeight || document.documentElement.clientHeight;
            var bottomPadding = 24;
            var available = Math.floor(viewportHeight - rect.top - bottomPadding);
            var minHeight = 180;
            wrap.style.maxHeight = Math.max(minHeight, available) + 'px';
        }

        function addOption(item) {
            var label = item.displayName || item.objectId;
            var key = label.toLowerCase();

            if (idsByLabel[key] === item.objectId) return;
            if (idsByLabel[key]) {
                label = label + ' [' + item.objectId + ']';
                key = label.toLowerCase();
                if (idsByLabel[key]) return;
            }

            var option = document.createElement('option');
            option.value = label;
            option.setAttribute('data-id', item.objectId);
            principalOptionsList.appendChild(option);
            idsByLabel[key] = item.objectId;
        }

        function searchServer() {
            if (!searchUrl) return;

            var term = principalSearch.value.trim();
            if (term.length < 2 || idsByLabel[term.toLowerCase()]) return;

            var seq = ++requestSeq;
            fetch(searchUrl + '?q=' + encodeURIComponent(term), {
                credentials: 'same-origin',
                headers: { 'Accept': 'application/json' }
            })
                .then(function (r) { return r.ok ? r.json() : []; })
                .then(function (items) {
                    if (seq !== requestSeq) return;
                    for (var i = 0; i < items.length; i++) addOption(items[i]);
                    sync();
                })
                .catch(function () { });
        }

        principalSearch.addEventListener('input', function () {
            sync();
            clearTimeout(timer);
            timer = setTimeout(searchServer, 250);
        });

        principalSearch.addEventListener('change', sync);

        principalSearchForm.addEventListener('submit', function (e) {
            sync();
            if (!principalId.value) {
                e.preventDefault();
                principalSearch.setCustomValidity('Select a person from the list.');
                principalSearch.reportValidity();
            }
        });

        window.addEventListener('resize', resizeGrantTable);

        sync();
        resizeGrantTable();
    }

    document.addEventListener('submit', function (event) {
        var form = event.target;
        if (!(form instanceof HTMLFormElement)) return;

        var message = form.getAttribute('data-confirm');
        if (!message) return;

        if (!window.confirm(message)) {
            event.preventDefault();
        }
    });
})();
