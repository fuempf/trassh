// Dashboard client: renders the initial snapshot embedded in the page and then
// keeps it up to date over the /dashboard/live WebSocket.
//
// The view provides two JSON script blocks:
//   #dashboard-config -> { range, protocol, pageSize }
//   #dashboard-data   -> the initial DashboardData snapshot
(function () {
    'use strict';

    const config = readJson('dashboard-config');
    if (!config) return;
    const initial = readJson('dashboard-data');

    const RANGE = config.range;
    const PROTOCOL = config.protocol;
    const PAGE_SIZE = config.pageSize;

    // Keep the protocol colors in sync with the badges in site.css.
    const PROTOCOL_COLORS = {
        Ssh: '#0dcaf0', Http: '#ffc107', Ftp: '#0d6efd', Telnet: '#adb5bd',
        Pop3: '#dc3545', Smtp: '#198754', Imap: '#6f42c1', Mqtt: '#fd7e14'
    };
    const PROTOCOL_BADGE = {
        Ssh: 'info', Http: 'warning', Ftp: 'primary', Telnet: 'secondary',
        Pop3: 'danger', Smtp: 'success', Imap: 'dark', Mqtt: 'mqtt'
    };

    function readJson(id) {
        const el = document.getElementById(id);
        if (!el) return null;
        try { return JSON.parse(el.textContent); } catch { return null; }
    }

    const esc = s => String(s ?? '');
    const $id = s => document.getElementById(s);

    // ---------- location helpers ----------
    function locationText(a) {
        if (!a.country && !a.city) return '—';
        if (a.country === 'Local') return 'Local';
        if (!a.city) return a.country || '—';
        if (!a.country) return a.city;
        return `${a.city}, ${a.country}`;
    }
    function formatCoord(v) { return Number(v).toFixed(6); }
    function locationMapUrl(a) {
        return (a.latitude != null && a.longitude != null)
            ? `https://www.openstreetmap.org/?mlat=${formatCoord(a.latitude)}&mlon=${formatCoord(a.longitude)}#map=11/${formatCoord(a.latitude)}/${formatCoord(a.longitude)}`
            : null;
    }

    // ---------- stat cards ----------
    function renderStats(d) {
        $id('statTotal').textContent = d.totalAttempts.toLocaleString();
        $id('statIps').textContent = d.uniqueIps.toLocaleString();
        $id('statUsers').textContent = d.uniqueUsers.toLocaleString();
    }

    // ---------- timeline chart (one line per protocol) ----------
    let chart = null;
    function renderTimeline(d) {
        $id('timelineTitle').textContent = d.timelineTitle;
        const series = d.protocolTimelines || [];
        const labels = series.length ? series[0].points.map(p => p.label) : [];
        const datasets = series.map(s => ({
            label: s.protocol.toUpperCase(),
            data: s.points.map(p => p.count),
            borderColor: PROTOCOL_COLORS[s.protocol] || '#20c997',
            backgroundColor: (PROTOCOL_COLORS[s.protocol] || '#20c997') + '33',
            fill: false,
            tension: 0.25,
            // With few buckets there is no visible line segment,
            // so draw the points instead (e.g. "All time" with one day).
            pointRadius: labels.length <= 31 ? 3 : 0,
            pointHoverRadius: 5,
            pointBackgroundColor: PROTOCOL_COLORS[s.protocol] || '#20c997'
        }));

        if (chart) {
            chart.data.labels = labels;
            chart.data.datasets = datasets;
            chart.update('none');
            return;
        }
        chart = new Chart($id('timelineChart'), {
            type: 'line',
            data: { labels, datasets },
            options: {
                responsive: true,
                maintainAspectRatio: false,
                // Tooltip for the nearest bucket when hovering anywhere on the chart.
                interaction: { mode: 'index', intersect: false },
                scales: {
                    x: {
                        ticks: { maxTicksLimit: 14, color: '#adb5bd' },
                        grid: { color: 'rgba(173, 181, 189, 0.1)' }
                    },
                    y: {
                        beginAtZero: true,
                        ticks: { precision: 0, color: '#adb5bd' },
                        grid: { color: 'rgba(173, 181, 189, 0.1)' }
                    }
                },
                plugins: {
                    legend: { display: true, labels: { color: '#dee2e6', usePointStyle: true, boxWidth: 8 } }
                }
            }
        });
    }

    // ---------- world map (choropleth) ----------
    const map = {
        container: $id('worldMap'),
        tooltip: $id('worldMapTooltip'),
        paths: {},          // id -> path element
        counts: {},         // id -> count
        max: 0,
        ready: false,
        // Deep blue -> blue -> violet -> pink -> red; sqrt scale so small counts stay visible.
        stops: [
            [0.00, [23, 37, 84]],
            [0.22, [37, 99, 235]],
            [0.50, [139, 92, 246]],
            [0.75, [236, 72, 153]],
            [1.00, [239, 68, 68]],
        ],
        colorFor(t) {
            const stops = this.stops;
            for (let i = 1; i < stops.length; i++) {
                if (t <= stops[i][0]) {
                    const [t0, c0] = stops[i - 1];
                    const [t1, c1] = stops[i];
                    const f = (t - t0) / (t1 - t0);
                    const mix = c0.map((v, k) => Math.round(v + (c1[k] - v) * f));
                    return `rgb(${mix[0]} ${mix[1]} ${mix[2]})`;
                }
            }
            return 'rgb(239 68 68)';
        },
        scale(c) { return this.max === 0 ? 0 : Math.sqrt(c / this.max); },
        recolor() {
            for (const [id, path] of Object.entries(this.paths)) {
                path.style.fill = this.colorFor(this.scale(this.counts[id] || 0));
            }
            $id('worldMapMax').textContent = this.max.toLocaleString();
        },
        moveTip(evt) {
            const rect = this.container.getBoundingClientRect();
            this.tooltip.style.left = `${evt.clientX - rect.left}px`;
            this.tooltip.style.top = `${evt.clientY - rect.top}px`;
        },
        load() {
            fetch('/img/world.svg')
                .then(r => r.text())
                .then(text => {
                    const doc = new DOMParser().parseFromString(text, 'image/svg+xml');
                    const svg = doc.documentElement;
                    svg.classList.add('world-map-svg');
                    for (const path of svg.querySelectorAll('path[id]')) {
                        this.paths[path.id] = path;
                        path.style.fill = this.colorFor(0);
                        const name = path.getAttribute('aria-label') || path.id;
                        path.addEventListener('mouseenter', (e) => {
                            const count = this.counts[path.id] || 0;
                            if (!count) return;
                            // SVG has no z-index: re-append so the hover outline is not overdrawn.
                            path.parentNode.appendChild(path);
                            this.tooltip.textContent = `${name} — ${count.toLocaleString()} attempt${count === 1 ? '' : 's'}`;
                            this.tooltip.classList.add('visible');
                            this.moveTip(e);
                        });
                        path.addEventListener('mousemove', (e) => this.moveTip(e));
                        path.addEventListener('mouseleave', () => this.tooltip.classList.remove('visible'));
                    }
                    this.container.appendChild(svg);
                    this.ready = true;
                    this.recolor();
                })
                .catch(() => {
                    this.container.innerHTML = '<div class="text-muted small">World map unavailable.</div>';
                });
        },
        render(d) {
            const byId = {};
            let max = 0;
            for (const c of d.countryCounts || []) {
                const id = window.COUNTRY_CODES[c.name];
                if (!id) continue;
                byId[id] = (byId[id] || 0) + c.count;
                if (byId[id] > max) max = byId[id];
            }
            this.counts = byId;
            this.max = max;
            if (this.ready) this.recolor();
        }
    };
    $id('worldMapLegendBar').style.background =
        `linear-gradient(to right, ${[0, 0.22, 0.5, 0.75, 1].map(t => map.colorFor(t)).join(', ')})`;
    map.load();

    // ---------- top lists ----------
    const TOP_TITLES = {
        topUsernames: 'Top usernames',
        topPasswords: 'Top passwords',
        topIps: 'Top IP addresses',
        topCountries: 'Top countries'
    };
    function renderTopLists(d) {
        for (const [key, title] of Object.entries(TOP_TITLES)) {
            const col = document.querySelector(`#topLists [data-top="${key}"]`);
            const items = d[key] || [];
            // table-layout:fixed makes text-truncate work in all browsers;
            // Firefox collapses max-width:0 auto-layout cells to nothing.
            const rows = items.length
                ? items.map(i => `<tr><td class="ps-3 text-truncate"><code>${esc(i.name)}</code></td><td class="text-end pe-3" style="width:4rem">${i.count}</td></tr>`).join('')
                : '<tr><td class="text-center text-muted py-3">No data yet.</td></tr>';
            col.innerHTML = `<div class="card h-100"><div class="card-header">${title}</div><div class="card-body p-0"><table class="table table-sm mb-0 align-middle" style="table-layout: fixed"><tbody>${rows}</tbody></table></div></div>`;
        }
    }

    // ---------- protocol counts ----------
    function filterUrl(protocolParam, pageParam) {
        const p = new URLSearchParams();
        p.set('range', RANGE);
        if (protocolParam) p.set('protocol', protocolParam);
        if (pageParam) p.set('page', pageParam);
        return '?' + p.toString();
    }
    function renderProtocolCounts(d) {
        const counts = Object.fromEntries((d.protocolCounts || []).map(c => [c.name, c.count]));
        const html = Object.keys(PROTOCOL_COLORS).map(name => {
            const selected = PROTOCOL && PROTOCOL.toLowerCase() === name.toLowerCase();
            const cls = selected ? 'btn-trassh-active' : 'btn-outline-secondary';
            const href = filterUrl(selected ? null : name);
            return `<a href="${href}" class="btn btn-sm ${cls}">${name.toUpperCase()} <span class="fw-bold">${counts[name] || 0}</span></a>`;
        }).join('');
        $id('protocolCounts').innerHTML = html;
    }

    // ---------- attempts table + pagination ----------
    function renderAttempts(d) {
        const body = $id('attemptsBody');
        if (!d.attempts.length) {
            body.innerHTML = '<tr><td colspan="6" class="text-center text-muted py-4">No login attempts captured yet.</td></tr>';
        } else {
            body.innerHTML = d.attempts.map(renderAttemptRow).join('');
        }
        renderPagination(d);
    }

    function renderAttemptRow(a) {
        const badge = PROTOCOL_BADGE[a.protocol] || 'light';
        const loc = esc(locationText(a));
        const url = locationMapUrl(a);
        const locHtml = url
            ? `<a href="${url}" target="_blank" rel="noopener" title="${formatCoord(a.latitude)}, ${formatCoord(a.longitude)}">${loc}</a>`
            : loc;
        return `<tr><td class="ps-3">${esc(a.time)}</td>` +
            `<td><span class="badge text-bg-${badge}">${esc(a.protocol).toUpperCase()}</span></td>` +
            `<td>${esc(a.ip)}</td><td>${locHtml}</td>` +
            `<td><code>${esc(a.username)}</code></td><td><code>${esc(a.password)}</code></td></tr>`;
    }

    function renderPagination(d) {
        const footer = $id('paginationFooter');
        const total = d.totalAttempts, page = d.page, totalPages = d.totalPages;
        footer.hidden = total === 0;
        if (!total) return;

        const from = (page - 1) * PAGE_SIZE + 1;
        const to = Math.min(page * PAGE_SIZE, total);
        $id('paginationInfo').textContent = `Showing ${from}–${to} of ${total.toLocaleString()}`;

        const list = $id('paginationList');
        if (totalPages <= 1) { list.innerHTML = ''; return; }

        // Window of page numbers around the current page.
        let windowStart = Math.max(1, page - 3);
        let windowEnd = Math.min(totalPages, windowStart + 6);
        windowStart = Math.max(1, windowEnd - 6);

        const link = (label, p, disabled = false) =>
            `<li class="page-item ${disabled ? 'disabled' : ''}">` +
            `<a class="page-link" href="${filterUrl(PROTOCOL, p)}">${label}</a></li>`;

        let html = link('&laquo;', 1, page <= 1) + link('&lsaquo;', page - 1, page <= 1);
        if (windowStart > 1) html += '<li class="page-item disabled"><span class="page-link">…</span></li>';
        for (let p = windowStart; p <= windowEnd; p++) {
            html += `<li class="page-item ${p === page ? 'active' : ''}"><a class="page-link" href="${filterUrl(PROTOCOL, p)}">${p}</a></li>`;
        }
        if (windowEnd < totalPages) html += '<li class="page-item disabled"><span class="page-link">…</span></li>';
        html += link('&rsaquo;', page + 1, page >= totalPages) + link('&raquo;', totalPages, page >= totalPages);
        list.innerHTML = html;
    }

    // ---------- render everything ----------
    function render(d) {
        renderStats(d);
        renderTimeline(d);
        map.render(d);
        renderTopLists(d);
        renderProtocolCounts(d);
        renderAttempts(d);
    }

    // ---------- live updates over WebSocket ----------
    const indicator = $id('liveIndicator');
    function setLive(on, text) {
        indicator.classList.toggle('live', on);
        indicator.querySelector('.live-label').textContent = text;
    }

    let reconnectDelay = 1000;
    function connect() {
        const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
        const ws = new WebSocket(`${proto}//${location.host}/dashboard/live`);
        ws.onopen = () => {
            reconnectDelay = 1000;
            setLive(true, 'live');
            ws.send(JSON.stringify({ range: RANGE, protocol: PROTOCOL, page: initial ? initial.page : 1 }));
        };
        ws.onmessage = (evt) => {
            try { render(JSON.parse(evt.data)); } catch { /* ignore malformed frame */ }
        };
        ws.onclose = () => {
            setLive(false, 'reconnecting…');
            setTimeout(connect, reconnectDelay);
            reconnectDelay = Math.min(reconnectDelay * 2, 30000);
        };
        ws.onerror = () => ws.close();
    }

    if (initial) render(initial);
    connect();
})();
