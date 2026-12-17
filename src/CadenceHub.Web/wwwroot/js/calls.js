// Call bar: starts a click-to-call, shows its progress, and hands the call to the log form.
// The page's log form opts in with: <input name="callId" data-call-id>, a submit button with
// data-call-save, and optionally a wrapper with data-call-logform (hidden until a call ends).
(function () {
    const bar = document.querySelector('[data-callbar]');
    if (!bar || bar.dataset.ready) return;
    bar.dataset.ready = '1';

    const $ = sel => bar.querySelector(sel);
    const token = $('input[name="__RequestVerificationToken"]').value;
    const idle = $('[data-call-idle]'), live = $('[data-call-live]'), errorBox = $('[data-call-error]');
    const label = $('[data-call-label]'), timer = $('[data-call-timer]'), to = $('[data-call-to]');
    const hangup = $('[data-call-hangup]'), start = $('[data-call-start]');
    const idInput = document.querySelector('[data-call-id]');
    const saves = document.querySelectorAll('[data-call-save]');
    const logForm = document.querySelector('[data-call-logform]');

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
            const radio = document.querySelector(`input[name="outcome"][value="${s.suggested}"]`);
            if (radio) radio.checked = true;
            if (logForm) logForm.classList.remove('d-none');
            const notes = document.querySelector('[data-call-notes]');
            if (notes) notes.focus();
        } else if (s.error) {
            showError(s.error);
        }
        lockSave(false);
        idle.classList.remove('d-none');
        idle.querySelectorAll('.ch-sub').forEach(h => h.classList.add('d-none'));
        start.textContent = 'Call again';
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
        start.disabled = true;
        try {
            const s = await post('/Calls/Start', {
                leadId: bar.dataset.lead, contactId: bar.dataset.contact, stepTaskId: bar.dataset.step, number: picked.value,
            });
            callId = s.id; answered = false; seconds = 0;
            if (idInput) idInput.value = '';
            if (logForm) logForm.classList.add('d-none');
            to.textContent = picked.value;
            idle.classList.add('d-none');
            live.classList.remove('d-none', 'ended');
            hangup.classList.remove('d-none');
            hangup.disabled = false;
            lockSave(true);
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
})();
