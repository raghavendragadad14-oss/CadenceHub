// Reports: custom date toggle and the daily chart's hover tooltip.
(() => {
    const form = document.querySelector('[data-report-filters]');
    if (form) {
        const range = form.querySelector('[data-range]');
        const dates = form.querySelector('[data-dates]');
        range.addEventListener('change', () => {
            dates.classList.toggle('d-none', range.value !== 'custom');
            if (range.value !== 'custom') form.submit();
        });
    }

    document.querySelectorAll('[data-chart]').forEach(chart => {
        const svg = chart.querySelector('svg');
        const tip = chart.querySelector('[data-tip]');
        // On narrow screens the chart scrolls sideways: start at the most recent days.
        const wrap = chart.querySelector('.ch-chart-wrap');
        const toEnd = () => { wrap.scrollLeft = wrap.scrollWidth; };
        toEnd();
        window.addEventListener('load', toEnd);
        let active = null;
        const show = hit => {
            if (active) active.classList.remove('is-hover');
            active = hit;
            hit.classList.add('is-hover');
            const d = hit.dataset;
            const total = ['emails', 'calls', 'linkedin', 'tasks'].reduce((n, k) => n + Number(d[k]), 0);
            tip.innerHTML = `<strong>${d.date}</strong>` +
                [['emails', 'Emails'], ['calls', 'Calls'], ['linkedin', 'LinkedIn'], ['tasks', 'Tasks']]
                    .map(([k, n]) => `<div><span class="ch-swatch ch-s-${k}"></span>${n}<b>${d[k]}</b></div>`).join('') +
                `<div class="ch-tip-total">Total<b>${total}</b></div>`;
            tip.hidden = false;
            const r = hit.getBoundingClientRect();
            const w = wrap.getBoundingClientRect();
            let left = r.left - w.left + wrap.scrollLeft + r.width / 2 + 10;
            if (left + tip.offsetWidth > wrap.scrollLeft + w.width) left -= tip.offsetWidth + 20;
            tip.style.left = Math.max(0, left) + 'px';
            tip.style.top = '8px';
        };
        const hide = () => { tip.hidden = true; if (active) active.classList.remove('is-hover'); active = null; };
        svg.addEventListener('mouseover', e => { if (e.target.classList.contains('ch-hit')) show(e.target); });
        svg.addEventListener('click', e => { if (e.target.classList.contains('ch-hit')) show(e.target); });
        svg.addEventListener('mouseleave', hide);
    });
})();
