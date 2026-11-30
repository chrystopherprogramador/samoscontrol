(function () {
    var body = document.getElementById('tplBody');
    var form = document.getElementById('tplForm');
    if (!body || !form) return;
    var token = form.querySelector('input[name="__RequestVerificationToken"]');
    var style = document.getElementById('styleKey');
    var customer = document.getElementById('pvCustomer');
    var vtimer = null;

    function headers() {
        var h = { 'Content-Type': 'application/json' };
        if (token) h['X-CSRF-TOKEN'] = token.value;
        return h;
    }
    function payload(output) {
        return JSON.stringify({ body: body.value, styleKey: style ? style.value : null, customerId: customer && customer.value ? parseInt(customer.value, 10) : null, output: output });
    }

    function insert(text, selStart, selEnd) {
        var s = body.selectionStart, e = body.selectionEnd;
        body.value = body.value.slice(0, s) + text + body.value.slice(e);
        var pos = s + text.length;
        body.focus();
        body.setSelectionRange(selStart != null ? s + selStart : pos, selEnd != null ? s + selEnd : pos);
        validate();
    }
    function wrap(left, right, placeholder) {
        var s = body.selectionStart, e = body.selectionEnd;
        var sel = body.value.slice(s, e) || placeholder;
        insert(left + sel + right, left.length, left.length + sel.length);
    }
    function linePrefix(prefix) {
        var s = body.selectionStart;
        var ls = body.value.lastIndexOf('\n', s - 1) + 1;
        body.value = body.value.slice(0, ls) + prefix + body.value.slice(ls);
        body.focus(); body.setSelectionRange(s + prefix.length, s + prefix.length);
        validate();
    }

    var actions = {
        bold: function () { wrap('**', '**', 'texto'); },
        italic: function () { wrap('*', '*', 'texto'); },
        underline: function () { wrap('++', '++', 'texto'); },
        h1: function () { linePrefix('# '); },
        h2: function () { linePrefix('## '); },
        ul: function () { linePrefix('- '); },
        ol: function () { linePrefix('1. '); },
        quote: function () { linePrefix('> '); },
        hr: function () { insert('\n\n---\n\n'); },
        table: function () { insert('\n\n| Item | Valor |\n| --- | --- |\n| Exemplo | {mensalidade_valor} |\n\n'); },
        link: function () { wrap('[', '](https://)', 'texto do link'); }
    };
    document.querySelectorAll('.fmt').forEach(function (b) {
        b.addEventListener('click', function () { var a = actions[b.dataset.fmt]; if (a) a(); });
    });

    document.querySelectorAll('.var-item').forEach(function (b) {
        b.addEventListener('click', function () { insert('{' + b.dataset.key + '}'); });
    });
    document.getElementById('varSearch').addEventListener('input', function (e) {
        var q = e.target.value.trim().toLowerCase();
        document.querySelectorAll('.var-item').forEach(function (b) { b.style.display = !q || b.dataset.search.indexOf(q) >= 0 ? '' : 'none'; });
        document.querySelectorAll('.var-cat').forEach(function (c) {
            var n = c.nextElementSibling, any = false;
            while (n && n.classList.contains('var-item')) { if (n.style.display !== 'none') any = true; n = n.nextElementSibling; }
            c.style.display = any ? '' : 'none';
        });
    });

    function validate() {
        clearTimeout(vtimer);
        vtimer = setTimeout(function () {
            fetch('/Templates/Validate', { method: 'POST', headers: headers(), body: payload('html'), credentials: 'same-origin' })
                .then(function (r) { return r.json(); })
                .then(function (r) {
                    var box = document.getElementById('validation'), parts = [];
                    if (r.unknown.length) parts.push('<span class="text-danger">Variáveis desconhecidas: ' + r.unknown.map(function (u) { return '<code>{' + esc(u) + '}</code>'; }).join(', ') + '</span>');
                    if (r.structure.length) parts.push('<span class="text-danger">' + r.structure.map(esc).join(' ') + '</span>');
                    if (r.required.length) parts.push('<span class="text-muted">Obrigatórias usadas: ' + r.required.map(function (m) { return '<code>{' + esc(m.key) + '}</code>'; }).join(', ') + '</span>');
                    box.innerHTML = parts.length ? parts.join('<br>') : '<span class="text-success">Nenhum problema nos marcadores.</span>';
                }).catch(function () { });
        }, 350);
    }
    function esc(s) { return String(s).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }
    body.addEventListener('input', validate);
    validate();

    document.getElementById('pvHtml').addEventListener('click', function () {
        fetch('/Templates/Preview', { method: 'POST', headers: headers(), body: payload('html'), credentials: 'same-origin' })
            .then(function (r) { if (!r.ok) throw new Error('Falha na pré-visualização.'); return r.json(); })
            .then(function (r) {
                document.getElementById('pvCard').classList.remove('d-none');
                document.getElementById('pvBadge').classList.toggle('d-none', !r.demo);
                var p = document.getElementById('pvProblems');
                p.classList.toggle('d-none', r.ok); p.textContent = r.problems || '';
                document.getElementById('pvBody').innerHTML = r.html;
            }).catch(function (e) { alert(e.message); });
    });
    document.getElementById('pvPdf').addEventListener('click', function () {
        fetch('/Templates/Preview', { method: 'POST', headers: headers(), body: payload('pdf'), credentials: 'same-origin' })
            .then(function (r) { if (!r.ok) throw new Error('Falha ao gerar o PDF.'); return r.blob(); })
            .then(function (b) { window.open(URL.createObjectURL(b), '_blank'); })
            .catch(function (e) { alert(e.message); });
    });
})();
