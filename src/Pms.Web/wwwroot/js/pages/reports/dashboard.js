// Management dashboard (Phase 8): Chart.js charts from data the server put in data-pms-chart (no inline script, no API calls).
(function () {
    'use strict';
    if (!window.Chart) return;

    function data(id) {
        const el = document.getElementById(id);
        if (!el) return null;
        try { return { el: el, d: JSON.parse(el.getAttribute('data-pms-chart')) }; } catch (e) { return null; }
    }

    const style = getComputedStyle(document.documentElement);
    const color = function (name, fallback) { return (style.getPropertyValue(name) || '').trim() || fallback; };
    // The PMS chart palette (site.css, --pms-chart-*): one set for light and one for dark; the last-year line is also dashed.
    const primary = color('--pms-chart-1', '#0f766e');
    const secondary = color('--pms-chart-muted', '#94a3b8');
    const success = color('--pms-chart-2', '#2563eb');
    const warning = color('--pms-chart-3', '#d97706');
    Chart.defaults.color = color('--pms-text-muted', '#5a6478');
    Chart.defaults.borderColor = color('--pms-border', '#e3e7ee');
    Chart.defaults.font.family = color('--pms-font', 'system-ui');
    Chart.defaults.plugins.legend.labels.usePointStyle = true;
    Chart.defaults.plugins.legend.labels.boxWidth = 8;
    Chart.defaults.elements.bar.borderRadius = 4;

    const trend = data('kpi-trend');
    if (trend) {
        new Chart(trend.el, {
            type: 'line',
            data: {
                labels: trend.d.labels,
                datasets: [
                    { label: 'Occupancy %', data: trend.d.occupancy, borderColor: primary, backgroundColor: primary, yAxisID: 'pct', tension: 0.25, spanGaps: false },
                    { label: 'Occupancy % last year', data: trend.d.occupancyLy, borderColor: secondary, backgroundColor: secondary, borderDash: [4, 4], yAxisID: 'pct', tension: 0.25, pointRadius: 0 },
                    { label: 'ADR', data: trend.d.adr, borderColor: success, backgroundColor: success, yAxisID: 'money', tension: 0.25 },
                    { label: 'RevPAR', data: trend.d.revpar, borderColor: warning, backgroundColor: warning, yAxisID: 'money', tension: 0.25 }
                ]
            },
            options: {
                responsive: true,
                interaction: { mode: 'index', intersect: false },
                scales: {
                    pct: { type: 'linear', position: 'left', min: 0, max: 100, title: { display: true, text: '%' } },
                    money: { type: 'linear', position: 'right', beginAtZero: true, grid: { drawOnChartArea: false } }
                }
            }
        });
    }

    const forecast = data('kpi-forecast');
    if (forecast) {
        new Chart(forecast.el, {
            type: 'bar',
            data: { labels: forecast.d.labels, datasets: [{ label: 'Occupancy % on the books', data: forecast.d.occupancy, backgroundColor: primary }] },
            options: {
                responsive: true,
                plugins: {
                    legend: { display: false },
                    tooltip: { callbacks: { afterLabel: function (ctx) { return forecast.d.rooms[ctx.dataIndex] + ' room(s)'; } } }
                },
                scales: { y: { min: 0, max: 100 } }
            }
        });
    }
})();
