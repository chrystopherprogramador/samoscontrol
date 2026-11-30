(function () {
    var form = document.getElementById('identityForm');
    var img = document.getElementById('pvImg');
    if (!form || !img) return;
    var page = 1, pages = 1, timer = null, current = null;
    var token = document.querySelector('#identityForm input[name="__RequestVerificationToken"]');

    function setPage() {
        document.getElementById('pvPage').textContent = page;
        document.getElementById('pvPages').textContent = pages;
    }

    function render() {
        var fd = new FormData(form);
        var headers = token ? { 'X-CSRF-TOKEN': token.value } : {};
        fetch('/DocumentIdentity/Preview?page=' + page, { method: 'POST', body: fd, headers: headers, credentials: 'same-origin' })
            .then(function (r) {
                if (!r.ok) throw new Error('Falha ao gerar a pré-visualização.');
                pages = parseInt(r.headers.get('X-Pages') || '1', 10);
                return r.blob();
            })
            .then(function (b) {
                if (current) URL.revokeObjectURL(current);
                current = URL.createObjectURL(b);
                img.src = current;
                setPage();
            })
            .catch(function (e) { document.getElementById('pvMsg').textContent = e.message; });
    }

    function schedule() { clearTimeout(timer); timer = setTimeout(function () { page = Math.min(page, pages); render(); }, 450); }

    form.addEventListener('input', schedule);
    form.addEventListener('change', schedule);
    document.querySelectorAll('.color-pick').forEach(function (p) {
        p.addEventListener('input', function () {
            var t = form.querySelector('input[name="' + p.dataset.target + '"]');
            if (t) { t.value = p.value; schedule(); }
        });
    });
    document.getElementById('pvPrev').addEventListener('click', function () { if (page > 1) { page--; render(); } });
    document.getElementById('pvNext').addEventListener('click', function () { if (page < pages) { page++; render(); } });
    render();
})();
