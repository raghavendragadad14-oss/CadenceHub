// Call bars: start a click-to-call, show its progress, and hand the call to its log form.
// Each bar's log form lives in the bar's scope: the nearest [data-call-scope] (the dialer pad),
// otherwise <main>. The form opts in with <input name="callId" data-call-id>, submit buttons with
// data-call-save, optionally [data-call-notes], and a wrapper [data-call-logform] hidden until a call ends.
(function () {
    function init(bar) {
        if (bar.dataset.ready) return;
        bar.dataset.ready = '1';

        const scope = bar.closest('[data-call-scope]') || document.querySelector('main') || document;
        const $ = sel => bar.querySelector(sel);
        const inScope = sel => [...scope.querySelectorAll(sel)].filter(el =>
            scope.matches('[data-call-scope]') || !el.closest('[data-call-scope]'));
        const token = $('input[name="__RequestVerificationToken"]').value;
        const idle = $('[data-call-idle]'), live = $('[data-call-live]'), errorBox = $('[data-call-error]');
        const label = $('[data-call-label]'), timer = $('[data-call-timer]'), to = $('[data-call-to]');
        const hangup = $('[data-call-hangup]'), start = $('[data-call-start]');
        const idInput = inScope('[data-call-id]')[0];
        const saves = inScope('[data-call-save]');
        const logForm = inScope('[data-call-logform]')[0];
        const notes = inScope('[data-call-notes]')[0];

        let callId = null, poll = null, tick = null, seconds = 0, answered = false;

        const fmt = s => `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
        const showError = msg => { errorBox.textContent = msg; errorBox.classList.remove('d-none'); };
        const lockSave = locked => saves.forEach(b => { b.disabled = locked || b.dataset.blocked === '1'; });

        async function post(url, data) {
            const res = await fetch(url, {
                method: 'POST',
                headers: { 'RequestVerificationToken': token },
                body: new URLSearchParams(data || {}),
            });
            const json = await res.json().catch(() => ({ error: 'Something went wrong. Try again.' }));
            if (!res.ok) throw new Error(json.error || 'Something went wrong. Try again.');
            return json;
        }

        function render(s) {
            label.textContent = s.label;
            bar.dataset.status = s.status;
            if (s.answered && !answered) { answered = true; seconds = s.seconds; }
            if (s.final) seconds = s.seconds;
            timer.textContent = fmt(seconds);
            timer.classList.toggle('invisible', !answered && !s.final);
            if (s.final) finish(s);
        }

        function finish(s) {
            clearInterval(poll); clearInterval(tick);
            hangup.classList.add('d-none');
            live.classList.add('ended');
            const reached = ['Completed', 'NoAnswer', 'Busy'].includes(s.status);
            label.textContent = 'Call ended · ' + s.label;
            if (reached) {
                if (idInput) idInput.value = s.id;
                const radio = inScope(`input[name="outcome"][value="${s.suggested}"]`)[0];
                if (radio) radio.checked = true;
                if (logForm) logForm.classList.remove('d-none');
                if (notes) notes.focus();
            } else if (s.error) {
                showError(s.error);
            }
            lockSave(false);
            idle.classList.remove('d-none');
            idle.querySelectorAll('[data-call-hint]').forEach(h => h.classList.add('d-none'));
            start.textContent = 'Call again';
            bar.dispatchEvent(new CustomEvent('call:ended'));
        }

        async function refresh() {
            try {
                const res = await fetch(`/Calls/Status/${callId}`, { headers: { 'Accept': 'application/json' } });
                if (res.ok) render(await res.json());
            } catch { /* keep polling; the network may blip */ }
        }

        start.addEventListener('click', async () => {
            const picked = bar.querySelector('input[name="call-number"]:checked') || bar.querySelector('input[name="call-number"]');
            errorBox.classList.add('d-none');
            if (!picked.value.trim()) { showError('Type a number to call.'); picked.focus(); return; }
            start.disabled = true;
            try {
                const s = await post('/Calls/Start', {
                    leadId: bar.dataset.lead || '', contactId: bar.dataset.contact || '', stepTaskId: bar.dataset.step || '', number: picked.value,
                });
                callId = s.id; answered = false; seconds = 0;
                if (idInput) idInput.value = '';
                if (logForm) logForm.classList.add('d-none');
                to.textContent = bar.dataset.who ? `${bar.dataset.who} · ${picked.value}` : picked.value;
                idle.classList.add('d-none');
                live.classList.remove('d-none', 'ended');
                hangup.classList.remove('d-none');
                hangup.disabled = false;
                lockSave(true);
                bar.dispatchEvent(new CustomEvent('call:started'));
                render(s);
                poll = setInterval(refresh, 2000);
                tick = setInterval(() => { if (answered) { seconds++; timer.textContent = fmt(seconds); } }, 1000);
            } catch (e) {
                showError(e.message);
            } finally {
                start.disabled = false;
            }
        });

        hangup.addEventListener('click', async () => {
            hangup.disabled = true;
            try {
                render(await post(`/Calls/HangUp/${callId}`));
            } catch (e) {
                showError(e.message);
                hangup.disabled = false;
            }
        });

        window.addEventListener('beforeunload', e => {
            if (callId && !live.classList.contains('ended')) { e.preventDefault(); e.returnValue = ''; }
        });
    }

    // Dialer pad: keypad, and a lookup that says whose number it is before calling.
    function initPad(pad) {
        const input = pad.querySelector('input[name="call-number"]');
        const match = pad.querySelector('[data-dial-match]');
        const start = pad.querySelector('[data-call-start]');
        let timer = null, seq = 0;

        const padBar = pad.querySelector('[data-callbar]');

        function show(html, blocked, who) {
            match.innerHTML = html;
            start.disabled = !!blocked;
            if (who) padBar.dataset.who = who; else delete padBar.dataset.who;
        }

        async function lookup() {
            const value = input.value.trim();
            const mine = ++seq;
            if (value.replace(/\D/g, '').length < 10) { show('', false); return; }
            try {
                const res = await fetch(`/Calls/Lookup?number=${encodeURIComponent(value)}`, { headers: { 'Accept': 'application/json' } });
                const r = await res.json();
                if (mine !== seq) return;
                if (!r.valid) { show('<span class="ch-overdue">That doesn\'t look like a phone number yet.</span>', false); return; }
                if (!r.allowed) { show(`<span class="ch-overdue">${escapeHtml(r.reason)}</span>`, true); return; }
                const who = r.matches.length
                    ? r.matches.map(m => `<a href="${m.url}">${escapeHtml(m.name)}</a> <span class="ch-sub">${m.kind}</span>`).join(', ')
                    : 'Not in CadenceHub yet. The call is saved under My calls.';
                show(`<span class="ch-sub">${escapeHtml(r.e164)}</span><br>${who}`, false, r.matches[0]?.name);
            } catch { /* lookup is a hint only */ }
        }

        const schedule = () => { clearTimeout(timer); timer = setTimeout(lookup, 300); };
        input.addEventListener('input', schedule);
        input.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); start.click(); } });
        pad.querySelectorAll('[data-key]').forEach(k => k.addEventListener('click', () => {
            const key = k.dataset.key;
            input.value = key === 'back' ? input.value.slice(0, -1) : input.value + key;
            input.focus();
            schedule();
        }));
        pad.addEventListener('shown.bs.offcanvas', () => input.focus());
        const bar = pad.querySelector('[data-callbar]');
        bar.addEventListener('call:started', () => { pad.dataset.live = '1'; });
        const keypad = pad.querySelector('.ch-keypad');
        bar.addEventListener('call:ended', () => { delete pad.dataset.live; keypad.classList.add('d-none'); });
        input.addEventListener('focus', () => keypad.classList.remove('d-none'));
        pad.addEventListener('hide.bs.offcanvas', e => {
            if (pad.dataset.live && !confirm('You are on a call. Hide the dialer pad? The call keeps going.')) e.preventDefault();
        });
    }

    function escapeHtml(s) {
        return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    }

    document.querySelectorAll('[data-callbar]').forEach(init);
    document.querySelectorAll('[data-dialpad]').forEach(initPad);
})();
