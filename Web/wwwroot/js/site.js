// Please see documentation at https://learn.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

// Live honeypot status indicators in the navbar: one dot + label per protocol.
(function () {
    const wrapper = document.getElementById('honeypot-status');
    if (!wrapper) return;

    async function refresh() {
        let services = null;
        let fetchError = '';
        try {
            const res = await fetch('/Dashboard/Status', { headers: { 'Accept': 'application/json' } });
            if (!res.ok) throw new Error('HTTP ' + res.status);
            const data = await res.json();
            services = data.services || [];
        } catch {
            fetchError = 'Status endpoint unreachable - the web server may be down.';
        }

        wrapper.innerHTML = '';
        wrapper.removeAttribute('title');

        if (fetchError) {
            wrapper.title = fetchError;
            const item = document.createElement('span');
            item.className = 'honeypot-indicator';
            const dot = document.createElement('span');
            dot.className = 'status-dot status-down';
            const label = document.createElement('span');
            label.textContent = 'Status';
            item.append(dot, label);
            wrapper.appendChild(item);
            return;
        }

        if (services.length === 0) {
            wrapper.textContent = 'No honeypots configured';
            return;
        }

        for (const svc of services) {
            const item = document.createElement('span');
            item.className = 'honeypot-indicator';
            if (!svc.enabled) {
                item.classList.add('honeypot-disabled');
            }

            const dot = document.createElement('span');
            dot.className = 'status-dot ' +
                (!svc.enabled ? 'status-disabled' : (svc.listening ? 'status-ok' : 'status-down'));

            const label = document.createElement('span');
            label.textContent = svc.protocol.toUpperCase();

            const parts = [];
            if (!svc.enabled) {
                parts.push('Disabled');
            } else if (svc.listening) {
                parts.push(`Listening on port ${svc.port}`);
                parts.push(`${svc.connections} connection(s) since startup`);
                parts.push(svc.lastAttemptAt
                    ? `Last attempt: ${new Date(svc.lastAttemptAt).toLocaleString()}`
                    : 'No attempts captured yet');
            } else {
                parts.push(svc.error ? `Down: ${svc.error}` : 'Down');
            }
            item.title = parts.join('\n');

            item.append(dot, label);
            wrapper.appendChild(item);
        }
    }

    refresh();
    setInterval(refresh, 5000);
})();
