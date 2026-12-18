// CadenceHub panel for Outlook. Shows who the person you're emailing is in CadenceHub, their
// cadence, lets you add them, and (when writing) inserts your booking link.
// Runs inside Outlook (Office.js) or, for previews, in a normal browser tab with ?email=.
(() => {
    'use strict';

    const KEY = 'cadencehub.addin.key';
    const app = document.getElementById('app');
    const disconnectBtn = document.getElementById('tp-disconnect');
    const state = { host: null, compose: false, myAddress: '', people: [], selected: null, cadences: null };

    class NeedsConnect extends Error { }

    // ---- Small DOM helper: text is always set with textContent, never as HTML. ----
    function h(tag, props, ...children) {
        const node = document.createElement(tag);
        for (const [k, v] of Object.entries(props || {})) {
            if (v === null || v === undefined || v === false) continue;
            if (k === 'class') node.className = v;
            else if (k.startsWith('on')) node.addEventListener(k.slice(2), v);
            else if (k === 'text') node.textContent = v;
            else node.setAttribute(k, v === true ? '' : v);
        }
        for (const c of children.flat()) {
            if (c === null || c === undefined || c === false) continue;
            node.append(c instanceof Node ? c : document.createTextNode(String(c)));
        }
        return node;
    }

    const show = (...nodes) => app.replaceChildren(...nodes.filter(Boolean));
    const when = iso => new Date(iso).toLocaleString(undefined, { weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
    const day = iso => new Date(iso).toLocaleDateString(undefined, { day: 'numeric', month: 'short' });
    const msg = (text, ok) => h('p', { class: 'tp-msg ' + (ok ? 'tp-msg-ok' : 'tp-msg-err'), role: ok ? 'status' : 'alert', text });

    // ---- API ----
    async function api(path, options = {}) {
        const key = localStorage.getItem(KEY);
        if (!key) throw new NeedsConnect();
        const res = await fetch('/api/v1' + path, {
            ...options,
            headers: { 'Authorization': 'Bearer ' + key, 'Content-Type': 'application/json', 'Accept': 'application/json' },
        });
        if (res.status === 401) { localStorage.removeItem(KEY); throw new NeedsConnect(); }
        const body = res.status === 204 ? null : await res.json().catch(() => null);
        if (!res.ok) {
            const detail = body && (body.title || (body.errors && Object.values(body.errors).flat().join(' ')));
            const err = new Error(detail || 'CadenceHub returned an error (' + res.status + ').');
            err.status = res.status;
            throw err;
        }
        return body;
    }

    // ---- Connecting: a pop-up where the user signs in once and the panel gets its own key. ----
    function connectView(note) {
        disconnectBtn.hidden = true;
        show(h('section', { class: 'tp-card' },
            h('p', { class: 'tp-name', text: 'Connect to CadenceHub' }),
            h('p', { class: 'tp-muted', text: 'Sign in once so this panel can show cadences and add people. The connection lasts 180 days.' }),
            note ? msg(note, false) : null,
            h('p', {}, h('button', { class: 'tp-btn tp-btn-block', type: 'button', onclick: connect, text: 'Connect' }))));
    }

    function saveKey(key) {
        if (typeof key === 'string' && key.startsWith('chk_')) {
            localStorage.setItem(KEY, key);
            return true;
        }
        return false;
    }

    function connect() {
        const url = location.origin + '/addin/connect';
        if (state.host && Office.context.ui && Office.context.ui.displayDialogAsync) {
            Office.context.ui.displayDialogAsync(url, { height: 70, width: 35, promptBeforeOpen: false }, result => {
                if (result.status !== Office.AsyncResultStatus.Succeeded) {
                    connectView('Outlook blocked the sign-in window. Allow pop-ups for Outlook and try again.');
                    return;
                }
                const dialog = result.value;
                dialog.addEventHandler(Office.EventType.DialogMessageReceived, arg => {
                    let data = null;
                    try { data = JSON.parse(arg.message); } catch { /* ignore */ }
                    dialog.close();
                    if (data && saveKey(data.key)) start(); else connectView('The connection didn\'t finish. Try again.');
                });
            });
            return;
        }

        // Preview in a normal browser: the connect window posts the key back to this tab.
        const popup = window.open(url, 'cadencehub-connect', 'width=480,height=640');
        if (!popup) { connectView('Allow pop-ups for this site and try again.'); return; }
        const onMessage = e => {
            if (e.origin !== location.origin || !e.data || !e.data.cadencehubKey) return;
            window.removeEventListener('message', onMessage);
            if (saveKey(e.data.cadencehubKey)) start();
        };
        window.addEventListener('message', onMessage);
    }

    disconnectBtn.addEventListener('click', () => { localStorage.removeItem(KEY); connectView(); });

    // ---- Who the email is with ----
    function fromOutlook() {
        const item = Office.context.mailbox.item;
        state.myAddress = (Office.context.mailbox.userProfile.emailAddress || '').toLowerCase();
        state.compose = !!(item && item.to && typeof item.to.getAsync === 'function');
        if (!item) return Promise.resolve([]);
        if (!state.compose) {
            const list = [item.from, ...(item.to || []), ...(item.cc || [])].filter(Boolean)
                .map(p => ({ address: p.emailAddress, name: p.displayName }));
            return Promise.resolve(list);
        }
        const get = field => new Promise(resolve => item[field].getAsync(r => resolve(r.status === Office.AsyncResultStatus.Succeeded ? r.value : [])));
        return Promise.all([get('to'), get('cc')]).then(([to, cc]) => [...to, ...cc].map(p => ({ address: p.emailAddress, name: p.displayName })));
    }

    function fromPreview() {
        const params = new URLSearchParams(location.search);
        state.compose = params.get('mode') === 'compose';
        const email = params.get('email');
        return Promise.resolve(email ? [{ address: email, name: params.get('name') || '' }] : []);
    }

    async function start() {
        if (!localStorage.getItem(KEY)) { connectView(); return; }
        disconnectBtn.hidden = false;
        const seen = new Set();
        const all = await (state.host ? fromOutlook() : fromPreview());
        state.people = all.filter(p => p.address && p.address.includes('@'))
            .filter(p => { const a = p.address.toLowerCase(); if (a === state.myAddress || seen.has(a)) return false; seen.add(a); return true; });
        state.selected = state.people[0] || null;
        render();
    }

    function peopleBar() {
        if (state.people.length < 2) return null;
        return h('div', { class: 'tp-people', role: 'group', 'aria-label': 'People on this email' },
            state.people.map(p => h('button', {
                class: 'tp-person', type: 'button', 'aria-pressed': String(p === state.selected), title: p.address,
                onclick: () => { state.selected = p; render(); },
                text: p.name || p.address,
            })));
    }

    function bookingBar() {
        if (!state.compose) return null;
        const out = h('div');
        const insert = async () => {
            out.replaceChildren();
            try {
                const me = await api('/me');
                if (!me.bookingLink) { out.append(msg('Set up your booking page in CadenceHub first (My booking page).', false)); return; }
                const html = '<a href="' + me.bookingLink.replace(/"/g, '&quot;') + '">Pick a time that suits you</a>';
                if (state.host) {
                    Office.context.mailbox.item.body.setSelectedDataAsync(html, { coercionType: Office.CoercionType.Html }, r => {
                        out.append(r.status === Office.AsyncResultStatus.Succeeded ? msg('Booking link added to your email.', true) : msg('Couldn\'t insert the link. Click in the email body first.', false));
                    });
                } else {
                    await navigator.clipboard.writeText(me.bookingLink).catch(() => { });
                    out.append(msg('Booking link copied: ' + me.bookingLink, true));
                }
            } catch (e) { handle(e, out); }
        };
        return h('section', { class: 'tp-card' },
            h('h2', { text: 'Your booking link' }),
            h('p', { class: 'tp-muted', text: 'Let them pick a time from your calendar.' }),
            h('p', { style: 'margin:8px 0 0' }, h('button', { class: 'tp-btn tp-btn-outline tp-btn-block', type: 'button', onclick: insert, text: 'Insert my booking link' })),
            state.host ? h('p', { style: 'margin:8px 0 0' }, h('button', { class: 'tp-link', type: 'button', onclick: start, text: 'Refresh recipients' })) : null,
            out);
    }

    async function render() {
        const top = [peopleBar(), bookingBar()];
        if (!state.selected) {
            show(...top, h('section', { class: 'tp-card' },
                h('p', { class: 'tp-muted', text: state.compose ? 'Add a recipient to see them in CadenceHub.' : 'No one else is on this email.' })));
            return;
        }

        show(...top, h('section', { class: 'tp-card' }, h('p', { class: 'tp-muted', text: 'Looking up ' + state.selected.address + '…' })));
        try {
            const person = await api('/prospects/lookup?email=' + encodeURIComponent(state.selected.address));
            show(...top, ...(person.found ? await foundView(person) : [notFoundView(state.selected)]));
        } catch (e) {
            if (e instanceof NeedsConnect) { connectView(); return; }
            show(...top, h('section', { class: 'tp-card' }, msg(e.message, false)));
        }
    }

    function handle(e, target) {
        if (e instanceof NeedsConnect) { connectView(); return; }
        target.append(msg(e.message, false));
    }

    // ---- Someone CadenceHub knows ----
    async function foundView(p) {
        const who = h('section', { class: 'tp-card' },
            h('div', { class: 'tp-row' }, h('span', { class: 'tp-chip', text: p.kind }), p.status ? h('span', { class: 'tp-chip tp-chip-grey', text: p.status }) : null),
            h('p', { class: 'tp-name', style: 'margin-top:6px', text: p.name }),
            h('p', { class: 'tp-muted', text: [p.title, p.company].filter(Boolean).join(' · ') || p.email }),
            p.ownerName ? h('p', { class: 'tp-muted', text: 'Owner: ' + p.ownerName }) : null,
            h('p', { style: 'margin:8px 0 0' }, h('a', { href: p.url, target: '_blank', rel: 'noopener', text: 'Open in CadenceHub' })));

        const c = p.cadence;
        const live = c && (c.status === 'Active' || c.status === 'Paused');
        const cadence = h('section', { class: 'tp-card' }, h('h2', { text: 'Cadence' }));
        if (live) {
            cadence.append(
                h('div', { class: 'tp-row' }, h('strong', { text: c.cadenceName }),
                    h('span', { class: 'tp-chip ' + (c.status === 'Active' ? 'tp-chip-green' : 'tp-chip-grey'), text: c.status })),
                h('p', { class: 'tp-muted', text: 'Step ' + c.step + ' of ' + c.steps }),
                c.nextStep ? h('div', { class: 'tp-step', text: 'Next: ' + c.nextStep + ' (' + c.nextStepType + ') · due ' + when(c.nextDueAt) }) : null);
        } else {
            if (c) cadence.append(h('p', { class: 'tp-muted', text: 'Last cadence: ' + c.cadenceName + (c.endReason ? ' (' + c.endReason + ')' : '') }));
            else cadence.append(h('p', { class: 'tp-muted', text: 'Not in a cadence.' }));
            cadence.append(await addToCadence(p));
        }

        const recent = h('section', { class: 'tp-card' }, h('h2', { text: 'Latest activity' }),
            p.recent.length === 0
                ? h('p', { class: 'tp-muted', text: 'Nothing logged yet.' })
                : h('ul', { class: 'tp-list' }, p.recent.map(a => h('li', {}, h('div', { text: a.subject }), h('div', { class: 'tp-muted', text: a.type + ' · ' + day(a.occurredAt) })))));

        return [who, cadence, recent];
    }

    async function addToCadence(p) {
        const box = h('div');
        try {
            state.cadences = state.cadences || (await api('/cadences')).filter(c => c.status === 'Active');
        } catch (e) { handle(e, box); return box; }
        if (state.cadences.length === 0) { box.append(h('p', { class: 'tp-muted', text: 'There are no active cadences to add them to.' })); return box; }

        const select = h('select', { id: 'tp-cadence' }, state.cadences.map(c => h('option', { value: c.id, text: c.name })));
        const result = h('div');
        const button = h('button', {
            class: 'tp-btn', type: 'button', text: 'Add to cadence',
            onclick: async () => {
                button.disabled = true;
                result.replaceChildren();
                try {
                    const body = p.kind === 'Lead' ? { leadIds: [p.id] } : { contactIds: [p.id] };
                    const r = await api('/cadences/' + select.value + '/enrollments', { method: 'POST', body: JSON.stringify(body) });
                    if (r.enrolled > 0) { render(); return; }
                    result.append(msg(r.alreadyInCadence > 0 ? 'They\'re already in a cadence.' : 'They couldn\'t be added.', false));
                } catch (e) { handle(e, result); }
                button.disabled = false;
            },
        });
        box.append(h('label', { for: 'tp-cadence', text: 'Add to a cadence' }), select, h('p', { style: 'margin:8px 0 0' }, button), result);
        return box;
    }

    // ---- Someone new ----
    function notFoundView(person) {
        const parts = (person.name || '').trim().split(/\s+/).filter(Boolean);
        const domain = person.address.split('@')[1] || '';
        const freeMail = /^(gmail|outlook|hotmail|live|yahoo|icloud|proton|rediffmail|aol|msn)\./i.test(domain);
        const company = freeMail ? '' : domain.split('.')[0].split('-').map(w => w.charAt(0).toUpperCase() + w.slice(1)).join(' ');

        const first = h('input', { id: 'tp-first', value: parts.length > 1 ? parts[0] : '', autocomplete: 'off' });
        const last = h('input', { id: 'tp-last', value: parts.length > 1 ? parts.slice(1).join(' ') : (parts[0] || ''), required: true, autocomplete: 'off' });
        const comp = h('input', { id: 'tp-company', value: company, required: true, autocomplete: 'off' });
        const result = h('div');
        const button = h('button', {
            class: 'tp-btn tp-btn-block', type: 'submit', text: 'Add as a lead',
        });
        const form = h('form', {
            onsubmit: async e => {
                e.preventDefault();
                button.disabled = true;
                result.replaceChildren();
                try {
                    await api('/leads', {
                        method: 'POST', body: JSON.stringify({
                            firstName: first.value.trim() || null, lastName: last.value.trim(), company: comp.value.trim(),
                            email: person.address, leadSource: 'Outlook add-in', assignByRules: true,
                        }),
                    });
                    render();
                    return;
                } catch (err) {
                    if (err.status === 409) { render(); return; }
                    handle(err, result);
                }
                button.disabled = false;
            },
        },
            h('div', { class: 'tp-grid2' },
                h('div', {}, h('label', { for: 'tp-first', text: 'First name' }), first),
                h('div', {}, h('label', { for: 'tp-last', text: 'Last name' }), last)),
            h('label', { for: 'tp-company', text: 'Company' }), comp,
            h('p', { style: 'margin:10px 0 0' }, button), result);

        return h('section', { class: 'tp-card' },
            h('p', { class: 'tp-name', text: person.name || person.address }),
            h('p', { class: 'tp-muted', text: person.address + ' isn\'t in CadenceHub yet.' }),
            form);
    }

    // ---- Start ----
    const begin = host => {
        state.host = host;
        if (host && Office.context.mailbox.addHandlerAsync) {
            // A pinned panel follows the selected email.
            Office.context.mailbox.addHandlerAsync(Office.EventType.ItemChanged, () => start());
        }
        start().catch(e => show(h('section', { class: 'tp-card' }, msg(e.message, false))));
    };
    if (window.Office && Office.onReady) {
        Office.onReady(info => begin(info && info.host === Office.HostType.Outlook ? info.host : null));
    } else {
        begin(null);
    }
})();
