// Small transport and page-navigation helpers; each workspace owns its editor workflow.
export function createRequest(getSession, onUnauthorized) {
return async function request(path, { method = 'GET', body, raw = false, headers = {} } = {}) {
    const response = await fetch(`/studio/api${path}`, { method, credentials: 'same-origin', cache: 'no-store',
        headers: { ...headers, ...(body !== undefined ? { 'Content-Type': raw ? 'image/png' : 'application/json' } : {}),
            ...(method !== 'GET' ? { 'X-Studio-CSRF': getSession().csrf_token || '' } : {}) },
        body: body === undefined ? undefined : raw ? body : JSON.stringify(body) });
    if (response.status === 204) return null;
    let data; try { data = await response.json(); } catch { data = null; }
    if (!response.ok || data?.success === false) {
        const error = new Error(data?.errors?.map(e => e.message).join(' ') || `Request failed (${response.status}).`);
        error.status = response.status; error.errors = data?.errors || [];
        if (response.status === 401) { onUnauthorized(); }
        throw error;
    }
    return data && Object.hasOwn(data, 'success') ? data.data : data;
}
}

// Hash navigation only changes the phone pane: drafts are retained on Back/Forward.
// Full-document links and browser Back out of the page use the native unload guard.
export function installNavigation(hasWork, isBlocked, report) {
    const route = () => {
        const view = location.hash.slice(1);
        document.body.dataset.view = ['workspace', 'list', 'detail'].includes(view) ? view : 'workspace';
    };
    window.addEventListener('hashchange', route);
    window.addEventListener('pageshow', route);
    window.addEventListener('beforeunload', event => {
        if (hasWork()) { event.preventDefault(); event.returnValue = ''; }
    });
    document.addEventListener('click', event => {
        const link = event.target.closest('a[href]');
        if (!link || link.origin !== location.origin || link.pathname === location.pathname) return;
        if (isBlocked()) { event.preventDefault(); report('Finish or reconcile the current request before changing workspaces.'); }
    });
    function updateKeyboardActions() {
        const editingOnPhone = matchMedia('(max-width: 800px)').matches && ['INPUT', 'SELECT', 'TEXTAREA'].includes(document.activeElement?.tagName);
        const keyboardShrankViewport = window.visualViewport && window.innerHeight - window.visualViewport.height > 120;
        document.body.classList.toggle('keyboard-open', editingOnPhone || keyboardShrankViewport);
    }
    window.visualViewport?.addEventListener('resize', updateKeyboardActions);
    document.addEventListener('focusin', updateKeyboardActions);
    document.addEventListener('focusout', () => queueMicrotask(updateKeyboardActions));
    route();
}

// The workspace owns the edit. Unavailable choices never request a preview or bind an action.
export function createAssetChoice(asset, onSelect, { pending = false, showPath = false, image = true } = {}) {
    const choice = document.createElement('button');
    choice.type = 'button';
    const name = document.createElement('strong');
    name.textContent = asset.display_name;
    choice.append(name);
    if (showPath) {
        const path = document.createElement('small');
        path.textContent = asset.resource_path;
        choice.append(path);
    }
    if (asset.unavailable_reason) {
        choice.disabled = true;
        choice.className = 'unavailable';
        const reason = document.createElement('small');
        reason.textContent = asset.unavailable_reason;
        choice.append(reason);
        return choice;
    }
    if (image) {
        const preview = document.createElement('img');
        preview.loading = 'lazy';
        preview.alt = '';
        preview.width = 48;
        preview.height = 48;
        preview.src = asset.url;
        choice.prepend(preview);
    }
    choice.disabled = pending;
    choice.addEventListener('click', onSelect);
    return choice;
}

// Saved Mob roots and Loot Table saves/previews share the same host report.
export function appendLootReport(host, report, element) {
    if (!report) { host.append(element('p', 'Expected value unavailable.')); return; }
    host.append(element('p', report.valid ? 'Host calculation is valid for this snapshot.' : 'Calculation is invalid; resolve the diagnostics before interpreting these values.', report.valid ? 'muted' : 'message Error'));
    for (const message of report.diagnostics || []) host.append(element('div', `${message.code}: ${message.message}`, `message ${message.severity}`));
    if (!report.valid) return;
    const empty = report.no_drop_probability_if_key_blocked
        ? `Conditional · ${report.no_drop_probability.display} if key eligible, ${report.no_drop_probability_if_key_blocked.display} if blocked`
        : report.no_drop_probability.display;
    host.append(element('p', `Total reference value: ${report.total_reference_value.display} · Chance of no items: ${empty}`));
    host.append(element('p', `Currency injection configured: ${report.currency_injection_configured ? 'yes' : 'no'}. Drop chance means at least once per kill. Quantity is the positive total when dropped.`, 'muted'));
    function drop(row) {
        const chance = row.effective_probability?.display ?? 'Conditional — unavailable';
        if (!row.item_id) return `Selection chance per kill ${chance}`;
        const quantity = row.min_quantity === row.max_quantity ? row.min_quantity : `${row.min_quantity}–${row.max_quantity}`;
        return `Drop chance ${chance} · Quantity ${quantity}`;
    }
    function reportSection(title, rows, describe) {
        const details = element('details'); details.append(element('summary', `${title} (${rows.length})`));
        for (const row of rows) details.append(element('p', describe(row), 'change')); host.append(details);
    }
    reportSection('Item totals', report.item_totals || [], row => `${row.display_name} (${row.item_id}) · ${drop(row)} · Expected value ${row.expected_reference_value.display} · Reference value ${row.reference_value}${row.zero_reference_value ? ' (zero reference value)' : ''}`);
    reportSection('Section totals', report.section_totals || [], row => `${row.section_kind} · Expected value ${row.expected_reference_value.display}`);
    reportSection('Path contributions', report.path_contributions || [], row => `${row.path} · ${row.section_kind} · ${row.display_name || row.item_id || 'Explicit no-drop'} · ${drop(row)} · Expected value ${row.expected_reference_value.display}`);
}
