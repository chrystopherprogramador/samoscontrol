(function () {
    var board = document.getElementById('kanban');
    if (!board) return;
    var token = document.querySelector('input[name="__RequestVerificationToken"]');
    var dragged = null;
    board.addEventListener('dragstart', function (e) {
        var c = e.target.closest('.kanban-card'); if (!c) return;
        dragged = c; e.dataTransfer.effectAllowed = 'move';
    });
    board.addEventListener('dragover', function (e) { if (e.target.closest('.kanban-col')) e.preventDefault(); });
    board.addEventListener('drop', function (e) {
        var col = e.target.closest('.kanban-col'); if (!col || !dragged) return;
        e.preventDefault();
        var status = col.dataset.status, card = dragged; dragged = null;
        var reason = '';
        if (status === 'Bloqueado') { reason = window.prompt('Motivo do bloqueio:') || ''; if (!reason.trim()) return; }
        var body = new URLSearchParams({ id: card.dataset.id, status: status, reason: reason, version: card.dataset.version });
        fetch(board.dataset.url, {
            method: 'POST', credentials: 'same-origin',
            headers: { 'X-Requested-With': 'XMLHttpRequest', 'RequestVerificationToken': token ? token.value : '', 'Content-Type': 'application/x-www-form-urlencoded' },
            body: body.toString()
        }).then(function (r) {
            if (r.ok) { window.location.reload(); return; }
            return r.text().then(function (t) { window.alert(t || 'Não foi possível mover a atividade.'); });
        });
    });
})();
