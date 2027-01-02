/* Zeigt in der Jellyfin-Oberfläche, wie weit die eigenen Downloads sind, fragt bei Filmen nach der Qualität und meldet sich,
   wenn eine Seite wissen will, ob ein Mensch davor sitzt. Das Bild dafür kommt aus dem Browser des Downloaders, Klicks gehen dorthin zurück. */
(function () {
    'use strict';
    if (window.AniworldBridge) return;

    // Die Sprache steht in der Adresse, mit der die Seite dieses Skript einbindet
    const german = /[?&]lang=de\b/.test(document.currentScript?.src ?? '');
    const t = (en, de) => german ? de : en;

    const CHECK_EVERY = 10000;
    const LATER = 30 * 60 * 1000;
    // Ausschnitt in der Bildmitte: Dort liegt die Abfrage, außen herum ist nur Werbung
    const CROP = { width: 540, height: 500 };

    const MAX_LINES = 3;

    const later = new Map();
    // Ausgeblendete Downloads. Dass sie fertig sind, wird trotzdem noch einmal gesagt.
    const hidden = new Set();
    let banner = null;
    let strip = null;
    let closeView = null;

    const style = `
        .abCaptcha, .abCaptcha * { box-sizing: border-box; }
        .abCaptcha { color: #fff; font-family: inherit; font-size: 16px; line-height: 1.45; }
        .abCaptcha button { min-height: 44px; padding: 0 1.1em; border: 0; border-radius: 4px; background: #444; color: #fff; font: inherit; font-weight: 600; cursor: pointer; }
        .abCaptcha button.abMain { background: #00a4dc; color: #000; }
        .abCaptcha button:focus-visible { outline: 3px solid #fff; outline-offset: 2px; }
        .abCaptcha [hidden] { display: none !important; }
        .abBanner { position: fixed; z-index: 100000; left: 50%; bottom: calc(1rem + env(safe-area-inset-bottom)); transform: translateX(-50%); width: min(32rem, calc(100vw - 1.5rem)); padding: 1rem; border: 1px solid #00a4dc; border-radius: 8px; background: #1c1c1c; box-shadow: 0 6px 30px rgba(0, 0, 0, .6); }
        .abBanner p { margin: 0 0 .8rem; }
        .abBanner p.abNote { margin-top: -.5rem; color: #ccc; font-size: 14px; }
        .abRow { display: flex; flex-wrap: wrap; gap: .6rem; }
        .abView { position: fixed; z-index: 100001; inset: 0; display: flex; overflow: auto; padding: .75rem; background: rgba(0, 0, 0, .8); }
        .abPanel { width: min(38rem, 100%); margin: auto; padding: 1rem; border-radius: 8px; background: #1c1c1c; }
        .abPanel h2 { margin: 0 0 .4rem; font-size: 1.25rem; }
        .abPanel p { margin: 0 0 .8rem; }
        .abFrame { position: relative; overflow: hidden; width: 100%; margin: 0 auto .8rem; border-radius: 6px; background: #000; cursor: pointer; touch-action: manipulation; }
        .abFrame img { position: absolute; display: block; max-width: none; user-select: none; -webkit-user-drag: none; -webkit-touch-callout: none; }
        .abDot { position: absolute; width: 34px; height: 34px; margin: -17px 0 0 -17px; border: 3px solid #00a4dc; border-radius: 50%; pointer-events: none; animation: abDot .9s ease-out forwards; }
        @keyframes abDot { to { transform: scale(1.7); opacity: 0; } }
        .abBar { overflow: hidden; height: 6px; border-radius: 3px; background: #444; }
        .abBar > div { width: 0; height: 100%; border-radius: 3px; background: #00a4dc; transition: width 1s ease; }
        .abBar.abDone > div { background: #52b54b; }
        .abPanel .abBar { margin: 0 0 .9rem; }
        .abStrip { position: fixed; z-index: 99999; left: .75rem; bottom: .75rem; display: flex; align-items: flex-start; width: min(24rem, calc(100vw - 1.5rem)); padding: .55rem .2rem .7rem .9rem; border: 1px solid #333; border-radius: 8px; background: #1c1c1c; box-shadow: 0 4px 18px rgba(0, 0, 0, .5); font-size: 14px; }
        .abLines { flex: 1; min-width: 0; padding-top: .35rem; }
        .abLine + .abLine { margin-top: .7rem; }
        .abLine p { display: flex; gap: .8rem; justify-content: space-between; margin: 0 0 .35rem; }
        .abLine span:first-child { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .abLine span:last-child { flex: none; color: #ccc; }
        .abCaptcha button.abHide { flex: none; min-width: 44px; padding: 0; background: none; font-size: 20px; }
        .abCaptcha button.abSolve { width: 100%; margin-top: .5rem; }`;

    const signedIn = () => {
        try {
            return !!(window.ApiClient && ApiClient.getCurrentUserId() && ApiClient.accessToken());
        } catch {
            return false;
        }
    };

    const call = (path, method = 'GET', body = undefined) => fetch(ApiClient.getUrl('AniworldBridge/' + path), {
        method,
        cache: 'no-store',
        headers: {
            Authorization: `MediaBrowser Token="${ApiClient.accessToken()}"`,
            ...(body ? { 'Content-Type': 'application/json' } : {})
        },
        body: body && JSON.stringify(body)
    });

    // Titel kommen von außen, deshalb nur textContent und nie innerHTML
    function element(tag, className, text) {
        const node = document.createElement(tag);
        node.className = className;
        if (text) node.textContent = text;
        return node;
    }

    function button(text, onClick, main) {
        const node = element('button', main ? 'abMain' : '', text);
        node.type = 'button';
        node.addEventListener('click', onClick);
        return node;
    }

    function addStyle() {
        if (document.getElementById('abCaptchaStyle')) return;
        const node = document.createElement('style');
        node.id = 'abCaptchaStyle';
        node.textContent = style;
        document.head.append(node);
    }

    function makeBar() {
        const bar = element('div', 'abBar');
        bar.setAttribute('role', 'progressbar');
        bar.setAttribute('aria-valuemin', '0');
        bar.setAttribute('aria-valuemax', '100');
        bar.append(document.createElement('div'));
        const set = (percent, done) => {
            bar.firstChild.style.width = `${percent}%`;
            bar.setAttribute('aria-valuenow', percent);
            bar.classList.toggle('abDone', !!done);
        };
        return { bar, set };
    }

    function hideStrip() {
        strip?.root.remove();
        strip = null;
    }

    function makeStrip() {
        addStyle();
        const root = element('div', 'abCaptcha abStrip');
        const lines = element('div', 'abLines');
        const hide = button('×', () => { strip?.shown.forEach(key => hidden.add(key)); hideStrip(); });
        hide.className = 'abHide';
        hide.setAttribute('aria-label', t('Hide download progress', 'Download-Anzeige ausblenden'));
        root.append(lines, hide);
        document.body.append(root);
        return { root, lines, rows: new Map(), shown: [] };
    }

    const keyOf = item => `${item.RequestId}:${item.State === 'Done' ? 'fertig' : 'lädt'}`;

    function describe(item) {
        if (item.State === 'Done') return t('done', 'fertig');
        if (item.State === 'Captcha') return t('waiting for captcha', 'wartet auf Captcha');
        if (item.State !== 'Downloading' || !item.Total) return t('waiting', 'wartet noch');
        const percent = item.Percent ?? 0;
        if (item.IsMovie) return t(`${percent}%`, `${percent} %`);
        return t(`${item.Done} of ${item.Total} · ${percent}%`, `${item.Done} von ${item.Total} · ${percent} %`);
    }

    function showStrip(items) {
        const open = items.filter(item => !hidden.has(keyOf(item))).slice(0, MAX_LINES);
        if (!open.length) {
            hideStrip();
            return;
        }

        strip ??= makeStrip();
        strip.shown = open.map(keyOf);
        // Die Leiste der Musikwiedergabe liegt am selben Rand
        const player = document.querySelector('.nowPlayingBar:not(.hide)');
        strip.root.style.bottom = `calc(${(player?.offsetHeight ?? 0) + 12}px + env(safe-area-inset-bottom))`;
        for (const [id, row] of strip.rows) {
            if (!open.some(item => item.RequestId === id)) {
                row.line.remove();
                strip.rows.delete(id);
            }
        }

        for (const item of open) {
            let row = strip.rows.get(item.RequestId);
            if (!row) {
                const line = element('div', 'abLine');
                const text = element('p', '');
                const info = element('span', '');
                const progress = makeBar();
                const solve = button(t('Solve captcha', 'Captcha lösen'), () => openFor(item), true);
                solve.classList.add('abSolve');
                text.append(element('span', '', item.Title), info);
                line.append(text, progress.bar, solve);
                strip.lines.append(line);
                row = { line, info, progress, solve };
                strip.rows.set(item.RequestId, row);
            }

            row.info.textContent = describe(item);
            row.solve.hidden = item.State !== 'Captcha';
            row.progress.set(item.Percent ?? 0, item.State === 'Done');
        }
    }

    const openFor = item => open(item.RequestId, item.Title);

    function hideBanner() {
        banner?.remove();
        banner = null;
    }

    // Worum es gehen kann: ein Captcha oder die Qualität eines Films
    const questions = {
        Captcha: item => ({
            lines: [item.Mine
                ? t(`Your request “${item.Title}” is waiting: The site wants to know whether you are human.`, `Deine Anfrage „${item.Title}“ wartet: Die Seite will wissen, ob ein Mensch davor sitzt.`)
                : t(`The request “${item.Title}” is waiting: The site wants to know whether you are human.`, `Die Anfrage „${item.Title}“ wartet: Die Seite will wissen, ob ein Mensch davor sitzt.`)],
            buttons: [button(t('Solve captcha', 'Captcha lösen'), () => openFor(item), true)]
        }),
        Choice: item => ({
            lines: [
                item.Mine
                    ? t(`Which quality would you like for “${item.Title}”?`, `In welcher Qualität möchtest du „${item.Title}“?`)
                    : t(`Which quality should “${item.Title}” come in? Requested by ${item.RequestedBy ?? '?'}.`, `In welcher Qualität soll „${item.Title}“ kommen? Angefragt von ${item.RequestedBy ?? '?'}.`),
                t('Streaming quality downloads right away. Good quality is added by hand, that takes longer.', 'Streaming-Qualität lädt sofort. Gute Qualität wird von Hand besorgt, das dauert länger.')
            ],
            buttons: [
                button(t('Streaming quality', 'Streaming-Qualität'), event => choose(item, 'Streaming', event), true),
                button(t('Good quality', 'Gute Qualität'), event => choose(item, 'Good', event))
            ]
        })
    };

    const questionOf = item => `${item.RequestId}:${item.State}`;

    async function choose(item, quality, event) {
        // Kein zweiter Klick, solange der erste unterwegs ist
        event.target.parentNode.querySelectorAll('button').forEach(node => { node.disabled = true; });
        const response = await call(`Movie/${item.RequestId}/${quality}`, 'POST').catch(() => null);
        // Bis das Plugin sie bearbeitet hat, soll die Frage nicht noch einmal kommen
        if (response?.ok) later.set(questionOf(item), Date.now() + 60000);
        hideBanner();
        check();
    }

    function showBanner(item) {
        const id = questionOf(item);
        if (banner?.dataset.id === id) return;
        hideBanner();
        addStyle();
        const { lines, buttons } = questions[item.State](item);
        banner = element('div', 'abCaptcha abBanner');
        banner.dataset.id = id;
        banner.setAttribute('role', 'status');
        const row = element('div', 'abRow');
        row.append(...buttons, button(t('Later', 'Später'), () => { later.set(id, Date.now() + LATER); hideBanner(); check(); }));
        banner.append(...lines.map((line, index) => element('p', index ? 'abNote' : '', line)), row);
        document.body.append(banner);
    }

    async function check() {
        // Wer gerade schaut, soll nicht gestört werden
        if (document.hidden || closeView) return;
        if (!signedIn() || location.hash.startsWith('#/video')) {
            hideBanner();
            hideStrip();
            return;
        }

        const response = await call('Mine').catch(() => null);
        if (!response?.ok) return;
        const items = await response.json();
        if (closeView) return;
        // Captchas zuerst, die laufen ab
        const waiting = items.filter(item => questions[item.State] && !(later.get(questionOf(item)) > Date.now()));
        const asking = waiting.find(item => item.State === 'Captcha') ?? waiting[0];
        if (asking) {
            hideStrip();
            showBanner(asking);
        } else {
            hideBanner();
            showStrip(items.filter(item => item.State !== 'Choice'));
        }
    }

    function open(id, title) {
        hideBanner();
        hideStrip();
        closeView?.(false);
        addStyle();
        const before = document.activeElement;
        const view = element('div', 'abCaptcha abView');
        const panel = element('div', 'abPanel');
        panel.setAttribute('role', 'dialog');
        panel.setAttribute('aria-modal', 'true');
        panel.setAttribute('aria-label', t('Solve captcha', 'Captcha lösen'));
        const text = element('p', '');
        text.setAttribute('role', 'status');
        const frame = element('div', 'abFrame');
        frame.hidden = true;
        const image = document.createElement('img');
        image.alt = t('The check of the site. Tap the checkboxes.', 'Abfrage der Seite. Tippe die Häkchen an.');
        image.draggable = false;
        frame.append(image);

        const progress = makeBar();
        progress.bar.hidden = true;
        let running = true;
        let timer = 0;
        let whole = false;
        let asked = false;
        let answered = false;

        const opening = t('One moment, the page is opening …', 'Moment, die Seite wird geöffnet …');
        const say = message => { if (text.textContent !== message) text.textContent = message; };
        const again = button(t('Start again', 'Noch einmal starten'), () => start(), true);
        again.hidden = true;
        const size = button(t('Show the whole page', 'Ganze Seite zeigen'), () => {
            whole = !whole;
            size.textContent = whole ? t('Show only the check', 'Nur die Abfrage zeigen') : t('Show the whole page', 'Ganze Seite zeigen');
            layout();
        });
        size.hidden = true;
        const close = button(t('Close', 'Schließen'), () => closeView?.(false));
        const row = element('div', 'abRow');
        row.append(again, size, close);
        panel.append(element('h2', '', title || t('Solve captcha', 'Captcha lösen')), text, progress.bar, frame, row);
        view.append(panel);

        function layout() {
            const width = image.naturalWidth;
            const height = image.naturalHeight;
            if (!width) return;
            const w = whole ? width : Math.min(CROP.width, width);
            const h = whole ? height : Math.min(CROP.height, height);
            frame.style.aspectRatio = `${w} / ${h}`;
            frame.style.maxWidth = `calc(65vh * ${w / h})`;
            image.style.width = `${width / w * 100}%`;
            image.style.left = `${-(width - w) / 2 / w * 100}%`;
            image.style.top = `${-(height - h) / 2 / h * 100}%`;
        }

        image.addEventListener('load', layout);
        frame.addEventListener('click', event => {
            const box = image.getBoundingClientRect();
            if (!image.naturalWidth || !box.width) return;
            const outer = frame.getBoundingClientRect();
            const dot = element('div', 'abDot');
            dot.style.left = `${event.clientX - outer.left}px`;
            dot.style.top = `${event.clientY - outer.top}px`;
            dot.addEventListener('animationend', () => dot.remove());
            frame.append(dot);
            call(`Captcha/${id}/Click`, 'POST', {
                X: Math.round((event.clientX - box.left) / box.width * image.naturalWidth),
                Y: Math.round((event.clientY - box.top) / box.height * image.naturalHeight)
            }).catch(() => {});
            next(400);
        });

        function next(delay) {
            clearTimeout(timer);
            if (running) timer = setTimeout(tick, delay);
        }

        async function start() {
            again.hidden = true;
            say(opening);
            await call(`Captcha/${id}/Start`, 'POST').catch(() => {});
            next(2000);
        }

        async function tick() {
            let delay = 2500;
            try {
                const response = await call(`Captcha/${id}/Image`);
                if (!running) return;
                if (response.ok) {
                    const old = image.src;
                    image.src = URL.createObjectURL(await response.blob());
                    if (old) URL.revokeObjectURL(old);
                    asked = true;
                    frame.hidden = size.hidden = false;
                    again.hidden = progress.bar.hidden = true;
                    say(answered
                        ? t('The site is asking again. Tap the checkboxes once more and then “Weiter”.', 'Die Seite fragt noch einmal nach. Tippe wieder die Häkchen an und dann auf „Weiter“.')
                        : t('Tap the checkboxes in the picture and then “Weiter” (continue). If nothing happens, tap again. You have two minutes.', 'Tippe im Bild die Häkchen an und dann auf „Weiter“. Passiert nichts, tippe noch einmal. Du hast zwei Minuten Zeit.'));
                    delay = 900;
                } else {
                    frame.hidden = size.hidden = true;
                    await explain();
                }
            } catch {
                say(t('No connection. Trying again in a moment …', 'Keine Verbindung. Ich versuche es gleich noch einmal …'));
            }
            next(delay);
        }

        async function explain() {
            const response = await call(`Captcha/${id}`);
            if (!running) return;
            const state = response.ok ? await response.json() : null;
            again.hidden = true;
            progress.bar.hidden = !['Downloading', 'Done'].includes(state?.State);
            progress.set(state?.Percent ?? 0, state?.State === 'Done');
            if (!state) {
                say(t('This request is no longer waiting for you.', 'Diese Anfrage wartet nicht mehr auf dich.'));
            } else if (state.State === 'Captcha' && !state.Active) {
                say(t('Time is up. You can try again right away.', 'Die Zeit ist abgelaufen. Du kannst es gleich noch einmal versuchen.'));
                again.hidden = false;
            } else if (state.State === 'Downloading' && !asked) {
                // Geschafft ist noch nichts: Die Seite fragt meist erst ein paar Sekunden nach dem Start
                say(`${state.Message} ${t('If the site asks for a captcha, it appears here.', 'Fragt die Seite nach einem Captcha, erscheint es hier.')}`);
            } else if (state.State === 'Downloading' || state.State === 'Done') {
                answered = true;
                say(t(
                    `Done! ${state.Message} You can close this window. If the site asks again, Jellyfin will let you know.`,
                    `Geschafft! ${state.Message} Du kannst das Fenster schließen. Fragt die Seite noch einmal, meldet sich Jellyfin wieder.`));
            } else {
                say(['Waiting', 'Sent', 'Captcha'].includes(state.State) ? opening : state.Message);
            }
        }

        const onKey = event => {
            if (event.key !== 'Escape') return;
            event.stopPropagation();
            closeView?.(false);
        };
        // „Zurück“ soll nur das Fenster schließen. Die Android-App ruft dafür eine eigene Funktion auf, im Browser hilft ein Schritt im Verlauf.
        const app = window.NavigationHelper;
        const onBack = () => closeView?.(true);
        closeView = wentBack => {
            running = false;
            closeView = null;
            clearTimeout(timer);
            document.removeEventListener('keydown', onKey, true);
            if (app) {
                delete app.goBack;
            } else {
                window.removeEventListener('popstate', onBack, true);
                if (!wentBack) history.back();
            }

            if (image.src) URL.revokeObjectURL(image.src);
            view.remove();
            before?.focus?.();
            check();
        };
        document.addEventListener('keydown', onKey, true);
        if (app) {
            app.goBack = onBack;
        } else {
            history.pushState(history.state, '', location.href);
            window.addEventListener('popstate', onBack, true);
        }

        document.body.append(view);
        close.focus();

        say(opening);
        call(`Captcha/${id}`).then(r => r.ok ? r.json() : null).then(
            state => state?.State === 'Captcha' && !state.Active ? start() : next(0),
            () => next(0));
    }

    window.AniworldBridge = { openCaptcha: open };
    setInterval(check, CHECK_EVERY);
    document.addEventListener('visibilitychange', check);
    window.addEventListener('hashchange', check);
    setTimeout(check, 3000);
})();
