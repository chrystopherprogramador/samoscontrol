(() => {
    const createDialog = document.getElementById('sp-new');
    const drawer = document.getElementById('sp-drawer');
    const content = drawer?.querySelector('[data-sp-panel-content]');
    let taskUrl;
    let changed = false;
    let saving = false;

    if (createDialog?.dataset.autoOpen === 'true') {
        createDialog.showModal();
        const url = new URL(location.href);
        url.searchParams.delete('novo');
        history.replaceState(null, '', url);
    }

    function updateBlockReason() {
        const status = content.querySelector('[data-sp-status-select]');
        const reason = content.querySelector('[data-sp-block-reason]');
        if (!status || !reason) return;
        reason.hidden = status.value !== 'Bloqueado';
        reason.required = !reason.hidden;
    }

    async function loadTask() {
        const url = new URL(taskUrl);
        url.searchParams.set('panel', 'true');
        const response = await fetch(url, { cache: 'no-store' });
        if (!response.ok || response.redirected) throw new Error('Não foi possível carregar a tarefa.');
        const page = new DOMParser().parseFromString(await response.text(), 'text/html');
        const fragment = page.querySelector('[data-sp-fragment]');
        if (!fragment) throw new Error('Não foi possível carregar a tarefa.');
        content.replaceChildren(fragment);
        updateBlockReason();
    }

    document.addEventListener('click', async event => {
        const close = event.target.closest('[data-sp-close]');
        if (close) {
            close.closest('dialog')?.close();
            return;
        }
        const project = event.target.closest('[data-sp-create-project]');
        if (project && createDialog && !event.metaKey && !event.ctrlKey && !event.shiftKey && !event.altKey) {
            event.preventDefault();
            createDialog.showModal();
            return;
        }
        const open = event.target.closest('[data-sp-open]');
        if (open) {
            const dialog = document.getElementById(open.dataset.spOpen);
            const status = dialog?.querySelector('[name="status"]');
            if (status) status.value = open.dataset.spStatus || '';
            dialog?.showModal();
            return;
        }
        const link = event.target.closest('a[data-sp-task]');
        if (!link || !drawer || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        taskUrl = link.href;
        content.textContent = 'Carregando tarefa…';
        drawer.showModal();
        try { await loadTask(); }
        catch { location.assign(taskUrl); }
    });

    drawer?.addEventListener('change', event => {
        if (event.target.matches('[data-sp-status-select]')) updateBlockReason();
    });

    drawer?.addEventListener('submit', async event => {
        event.preventDefault();
        if (saving) return;
        saving = true;
        const form = event.target;
        const button = event.submitter;
        if (button) button.disabled = true;
        try {
            const response = await fetch(form.action, {
                method: 'POST',
                body: new URLSearchParams(new FormData(form)),
                redirect: 'manual'
            });
            if (!response.ok && response.type !== 'opaqueredirect') throw new Error('Falha ao salvar.');
            changed = true;
            if (drawer.open) await loadTask();
            else location.reload();
        } catch {
            const error = document.createElement('p');
            error.className = 'alert alert-danger';
            error.setAttribute('role', 'alert');
            error.textContent = 'Não foi possível atualizar a tarefa. Confira a página antes de tentar novamente.';
            form.prepend(error);
            if (button) button.disabled = false;
        } finally {
            saving = false;
        }
    });

    drawer?.addEventListener('close', () => {
        if (changed && !saving) location.reload();
    });
})();
