/* ==========================================================================
   2012-2016 Retro Satellite Guide & Live Channel Surfing Engine
   Instant channel flipping, Picture-in-Picture EPG, spontaneous schedules,
   real-time mid-episode seeking, and retro commercial / promo breaks.
   ========================================================================== */
(function () {
    'use strict';

    if (window.SUI_SAT_TV) return;

    const ADS_PREF_KEY = 'sui_sat_commercials';
    const CC_PREF_KEY = 'sui_sat_captions';
    const EQ_PREF_KEY = 'sui_sat_audio_eq';

    // TEMPORARY volume knob: it is there to find out how loud Live TV should play. That level then becomes a fixed one,
    // and the commit that added the knob is reverted. 0 dB is the level without the knob.
    const VOLUME_PREF_KEY = 'sui_sat_volume_db';
    const VOLUME_MIN_DB = -40;
    const VOLUME_DEFAULT_DB = -12;

    // Stream UI 2.0.0.0 and earlier saved these settings as nf_*; move them to the new names once
    try {
        [ADS_PREF_KEY, CC_PREF_KEY, EQ_PREF_KEY].forEach(key => {
            const legacyKey = key.replace(/^sui_/, 'nf_');
            const value = localStorage.getItem(legacyKey);
            if (value === null) return;
            if (localStorage.getItem(key) === null) localStorage.setItem(key, value);
            localStorage.removeItem(legacyKey);
        });
    } catch { /* storage unavailable: the defaults apply */ }

    // Client-side broadcast EQ settings (EQ_ON while Vol EQ is on and the shared server-EQ stream is not playing)
    // Both this and the filter of the shared streams play at about -23 LUFS, the usual loudness of TV. The low preGain
    // makes a channel start a little quieter. The browser's compressor adds gain of its own, hence the low makeupGain.
    const EQ_ON = { preGain: 0.5, dialogueGain: 2.5, compressorRatio: 8, makeupGain: 0.335, limiterRatio: 20 };
    const EQ_OFF = { preGain: 1.0, dialogueGain: 0, compressorRatio: 1, makeupGain: 1.0, limiterRatio: 1 };

    const GUIDE_REFRESH_MS = 25000;

    const TUNE_TIMEOUT_MS = 15000;
    // Waits between the automatic attempts for a channel that fails; after the last one the viewer decides
    const RETRY_DELAYS_MS = [1000, 3000, 6000, 12000];
    // A stream that fails after playing this long counts as a new problem, not as one more failed attempt
    const PLAYED_WELL_MS = 10000;

    // Evaluated once: the user agent and touch support do not change during the page's life
    const IS_IOS = /iPad|iPhone|iPod/.test(navigator.userAgent || '')
        || (navigator.platform === 'MacIntel' && (navigator.maxTouchPoints || 0) > 1);

    // Built once (toLocaleTimeString() builds a formatter on every call; the output is the same)
    const TIME_FMT = new Intl.DateTimeFormat([], { hour: 'numeric', minute: '2-digit' });
    const CLOCK_FMT = new Intl.DateTimeFormat([], { hour: 'numeric', minute: '2-digit', second: '2-digit' });

    const FINE_POINTER_QUERY = window.matchMedia ? window.matchMedia('(pointer: fine)') : null;
    const NARROW_QUERY = window.matchMedia ? window.matchMedia('(max-width: 860px)') : null; // as in stream-ui.css

    const PILL_TAP_FOR_SOUND = '&#128263; Tap for Sound';
    const PILL_TAP_TO_PLAY = '&#9654; Tap to Play';

    function loadBoolPref(key, fallback) {
        let v = null;
        try {
            v = localStorage.getItem(key);
        } catch { /* storage unavailable: the default applies */ }
        if (v === '0') return false;
        if (v === '1') return true;
        return fallback;
    }

    const sat = {
        open: false,
        session: 0, // counts up on every close(), so that late responses of an earlier visit are ignored
        viewer: null, // server and access token of the last visit
        mode: 'guide', // 'guide' | 'fullscreen'
        guideData: null,
        channels: [],
        filteredCategory: 'All',
        selectedChannelId: null,
        tunedChannelId: null,
        previousChannelId: null,
        tuneData: null,
        prefetchedTune: null,
        prefetchTimer: null,
        activePlaySessionId: null,
        activeDeviceId: null,
        hlsInstance: null,
        hlsLoadPromise: null,
        iosRotated: false,
        commercialsEnabled: loadBoolPref(ADS_PREF_KEY, true),
        captionsEnabled: loadBoolPref(CC_PREF_KEY, false),
        eqEnabled: loadBoolPref(EQ_PREF_KEY, true),
        volumeDb: loadVolumeDb(),
        volumeHeld: false, // the volume knob is being dragged
        usingServerEq: false,
        muted: false,
        autoMutedByBrowser: false,
        osdTimer: null,
        osdPulsedAt: 0,
        segmentTimer: null,
        fadeOutTimer: null,
        clockTimer: null,
        agcTimer: null,
        audioGraph: null,
        audioGraphFailedFor: null, // video element for which the graph could not be built
        flipTimer: null,
        captionCues: [],
        captionDirectPlay: true,
        captionBaseOffsetSec: 0,
        captionLastHtml: '',
        captionFetchToken: 0,
        burnInFallbackItemId: null,
        mobileView: 'cards', // 'cards' | 'grid' on <= 860px mobile
        searchQuery: '',
        searchTimer: null,
        digitHudTimer: null,
        lastMismatchSyncAt: 0,
        guideFetchedAt: 0,
        cueCache: new Map(),
        hlsLoading: false,
        digitBuffer: '',
        digitTimer: null,
        tuneAbort: null,
        tuneFailures: 0, // failed attempts for the tuned channel since something last played well
        retryTimer: null,
        playingSince: 0,
        sharedRetriedFor: null, // segments (see segmentKey) whose shared stream failed once, ...
        sharedFailedFor: null, // ... and for good
        guideRefreshTimer: null,
        switchToken: 0,
        stallTimer: null,
        deps: null
    };

    function esc(s) {
        if (s === null || s === undefined) return '';
        return String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
    }

    function fmtTime(value) {
        if (!value) return '';
        const d = new Date(value);
        // Intl.DateTimeFormat throws on an invalid date where toLocaleTimeString() returned this text
        return isNaN(d.getTime()) ? 'Invalid Date' : TIME_FMT.format(d);
    }

    function fmtClock(d) {
        return CLOCK_FMT.format(d);
    }

    // Left edge of the "now" line: the 168px channel column plus pct of the programme track
    function nowLineLeft(pct) {
        return `calc(168px + (100% - 168px) * ${pct / 100})`;
    }

    function resumeIfSuspended(ctx) {
        if (ctx && ctx.state === 'suspended') ctx.resume().catch(() => {});
    }

    function showUnmutePill(pill, html) {
        pill.innerHTML = html;
        pill.style.display = 'inline-flex';
    }

    function pushHistory(tag) {
        if (sat.deps && typeof sat.deps.onHistoryPush === 'function') sat.deps.onHistoryPush(tag);
    }

    function viewerKey() {
        return `${sat.deps.getServerBase()}|${sat.deps.getToken()}`;
    }

    // apiFetch() rejects with "HTTP <status> for <path>"; 0 means that there was no answer at all
    function httpStatus(err) {
        const match = /^HTTP (\d{3})\b/.exec((err && err.message) || '');
        return match ? Number(match[1]) : 0;
    }

    // The current tune's segment and its playback info (null/undefined when there is none)
    function currentSegment() {
        const cur = sat.tuneData && sat.tuneData.current;
        return { cur, pb: cur && cur.playback };
    }

    // The broadcast segment a tune response belongs to
    function segmentKey(data) {
        return `${data.channel.id}|${data.current.endUtc}`;
    }

    // The shared stream of a tune, if it is to be used
    function sharedStreamOf(data) {
        const shared = data && data.current && data.current.sharedStream;
        return sat.eqEnabled && shared && shared.url && sat.sharedFailedFor !== segmentKey(data) ? shared : null;
    }

    // What is on the tuned channel: the tune response, or the guide's idea of it while there is none
    function tunedProgramme() {
        if (sat.tuneData) return { ch: sat.tuneData.channel, cur: sat.tuneData.current, up: sat.tuneData.upNext };
        const ch = sat.channels.find(c => c.id === sat.tunedChannelId);
        return ch ? { ch, cur: ch.nowPlaying || { title: ch.name }, up: null } : null;
    }

    // The viewer has already picked another channel, so problems of the stream that still plays don't matter any more
    function isChangingChannel() {
        return !sat.tuneData || sat.tuneData.channel.id !== sat.tunedChannelId;
    }

    function fmtCountdown(sec) {
        const s = Math.max(0, Math.ceil(sec));
        const m = Math.floor(s / 60);
        const r = s % 60;
        return `${m}:${r < 10 ? '0' : ''}${r}`;
    }

    function ensureDom() {
        if (document.getElementById('sui-sat-root')) return;
        const el = document.createElement('div');
        el.id = 'sui-sat-root';
        el.setAttribute('role', 'dialog');
        el.setAttribute('aria-label', '2012 Satellite Live TV Guide');
        document.body.appendChild(el);

        // In the capture phase, so that Escape can be kept from the page behind Live TV
        document.addEventListener('keydown', onKeyDown, true);
        document.addEventListener('visibilitychange', onVisibilityChange);
        document.addEventListener('pointerup', releaseVolumeKnob);
        document.addEventListener('pointercancel', releaseVolumeKnob);
        // Safari before version 14 has no addEventListener here; the periodic refresh catches up then
        NARROW_QUERY?.addEventListener?.('change', onLayoutChange);
    }

    // The button (or slider) that has the keyboard focus, unless it is hidden (the guide in full screen, the closed OSD)
    function focusedControl(tagName) {
        const el = document.activeElement;
        if (!el || el.tagName !== tagName || !el.getClientRects().length) return null;
        return getComputedStyle(el).visibility === 'hidden' ? null : el;
    }

    function onKeyDown(e) {
        if (!sat.open) return;
        // Ctrl, Cmd and Alt combinations belong to the browser (reload, copy, back, ...)
        if (e.ctrlKey || e.metaKey || e.altKey) return;
        if (e.key === 'Escape') e.stopPropagation();
        const onVolumeKnob = e.target.type === 'range';
        if ((e.target.tagName === 'INPUT' && !onVolumeKnob) || e.target.tagName === 'TEXTAREA') return;
        if (e.key !== 'Escape' && !document.getElementById('sui-sat-shell')) return;

        const fullscreen = sat.mode === 'fullscreen';
        if ((e.key === 'Enter' || e.key === ' ') && focusedControl('BUTTON')) {
            // The browser turns this into a click on the button
            if (fullscreen) pulseOsd();
            return;
        }
        if (onVolumeKnob && /^(Arrow|Page|Home|End)/.test(e.key) && focusedControl('INPUT')) {
            // The browser moves the slider
            if (fullscreen) pulseOsd();
            return;
        }

        // Direct channel number typing (e.g. 204), like a 2012 satellite remote
        if (/^[0-9]$/.test(e.key)) {
            sat.digitBuffer = (sat.digitBuffer + e.key).slice(-3);
            showDigitHud(sat.digitBuffer);
            clearTimeout(sat.digitTimer);
            sat.digitTimer = setTimeout(() => {
                const targetNum = parseInt(sat.digitBuffer, 10);
                sat.digitBuffer = '';
                const match = sat.channels.find(c => c.number === targetNum);
                if (match) {
                    tuneChannel(match.id, sat.mode === 'fullscreen');
                }
            }, 950);
            return;
        }

        if (e.key === 'Escape') {
            e.preventDefault();
            if (fullscreen) {
                switchToGuide();
            } else {
                close();
            }
        } else if (e.key === 'g' || e.key === 'G') {
            e.preventDefault();
            if (fullscreen) switchToGuide();
            else if (sat.tunedChannelId) switchToFullscreen();
        } else if (e.key === 'ArrowUp' || e.key === 'PageUp') {
            e.preventDefault();
            stepChannel(-1);
        } else if (e.key === 'ArrowDown' || e.key === 'PageDown') {
            e.preventDefault();
            stepChannel(1);
        } else if (e.key === 'Enter' && !fullscreen && sat.selectedChannelId) {
            e.preventDefault();
            tuneChannel(sat.selectedChannelId, true);
        } else if (e.key === 'm' || e.key === 'M') {
            e.preventDefault();
            toggleMute();
        } else if (e.key === 'r' || e.key === 'R') {
            e.preventDefault();
            randomSurf();
        } else if (e.key === 'l' || e.key === 'L') {
            e.preventDefault();
            recallLastChannel();
        } else if (e.key === 'a' || e.key === 'A') {
            e.preventDefault();
            toggleCommercials();
        } else if (e.key === 'c' || e.key === 'C') {
            e.preventDefault();
            toggleCaptions();
        } else if (e.key === 'e' || e.key === 'E') {
            e.preventDefault();
            toggleAudioEq();
        } else if (e.key === ' ' && fullscreen) {
            e.preventDefault();
            pulseOsd();
        } else if (e.key === 'Tab' && fullscreen) {
            // The focus can only move to the OSD's buttons while they are visible
            pulseOsd();
        }
    }

    async function open(deps) {
        if (sat.open) return;
        if (deps) sat.deps = deps;
        ensureDom();
        sat.open = true;
        sat.mode = 'guide';
        sat.muted = false;
        sat.autoMutedByBrowser = false;
        if (sat.viewer !== viewerKey()) {
            // The last visit's channel, category and layout are only kept for the same viewer
            sat.viewer = viewerKey();
            sat.selectedChannelId = null;
            sat.previousChannelId = null;
            sat.filteredCategory = 'All';
            sat.mobileView = 'cards';
        }
        document.body.classList.add('sui-sat-open');
        pushHistory('sat-guide');

        // Create and close a throwaway AudioContext while still inside the user's tap, meant to unlock audio on mobile.
        // Unverified: the context closes at once, and the EQ graph later creates its own (never on iOS).
        try {
            const AudioCtx = window.AudioContext || window.webkitAudioContext;
            if (AudioCtx && !sat.audioGraph) {
                const warm = new AudioCtx();
                resumeIfSuspended(warm);
                warm.close().catch(() => {});
            }
        } catch { /* ignore */ }

        const root = document.getElementById('sui-sat-root');
        root.classList.add('mounted');
        requestAnimationFrame(() => {
            if (sat.open) root.classList.add('open');
        });

        // Load self-hosted hls.light.min.js (not used on iOS) while the guide loads. The guide is rendered as soon
        // as it arrives; tuneChannel() waits for hls.js before it asks for a tune.
        if (!IS_IOS) ensureHlsLib();
        await loadGuideAndPlay();
    }

    async function loadGuideAndPlay() {
        document.getElementById('sui-sat-root').innerHTML = `
            <div class="sui-sat-loading">
                <div class="sui-sat-spinner"></div>
                <div class="sui-sat-loading-text">ACQUIRING SATELLITE GUIDE...</div>
            </div>
        `;
        const result = await refreshGuide();
        if (result === 'stale') return;
        if (result === 'off') {
            showLiveTvOff();
            return;
        }
        if (result === 'error') {
            showMessageScreen('The guide could not be loaded.', loadGuideAndPlay);
            return;
        }
        if (!sat.channels.length) {
            showMessageScreen('No movies or episodes found for Live TV channels yet.');
            return;
        }

        if (!sat.selectedChannelId || !sat.channels.some(c => c.id === sat.selectedChannelId)) {
            sat.selectedChannelId = sat.channels[0].id;
        }

        renderShell();
        startClock();
        clearInterval(sat.guideRefreshTimer);
        sat.guideRefreshTimer = setInterval(() => {
            if (sat.open && sat.mode === 'guide' && !document.hidden) refreshGuideAndRender();
        }, GUIDE_REFRESH_MS);
        await tuneChannel(sat.selectedChannelId, sat.mode === 'fullscreen');
    }

    function stopEverything() {
        clearTimers();
        clearCaptions();
        teardownAudioEq();
        stopActiveVideo();
        cancelActiveTranscode();
        sat.tuneData = null;
        sat.tunedChannelId = null;
    }

    // Replaces the guide and the player with a message and a way out
    function showMessageScreen(text, onRetry) {
        if (sat.mode === 'fullscreen') switchToGuide();
        stopEverything();
        document.getElementById('sui-sat-root').innerHTML = `
            <div class="sui-sat-loading" role="alert">
                <div class="sui-sat-loading-text">${esc(text)}</div>
                ${onRetry ? '<button class="sui-sat-btn primary" id="sui-sat-msg-retry" type="button">Try Again</button>' : ''}
                <button class="sui-sat-btn ${onRetry ? '' : 'primary'}" id="sui-sat-msg-exit" type="button">Return to Stream UI</button>
            </div>
        `;
        const exitBtn = document.getElementById('sui-sat-msg-exit');
        const retryBtn = document.getElementById('sui-sat-msg-retry');
        exitBtn.addEventListener('click', close);
        if (retryBtn) retryBtn.addEventListener('click', onRetry);
        (retryBtn || exitBtn).focus();
    }

    function showLiveTvOff() {
        showMessageScreen('Live TV is turned off on this server.');
    }

    function close(fromHistoryPop = false) {
        if (!sat.open) return;
        const isFromPop = fromHistoryPop === true;
        const wasFullscreen = sat.mode === 'fullscreen';
        sat.open = false;
        sat.session++;
        sat.autoMutedByBrowser = false;
        stopEverything();
        sat.guideData = null;
        sat.channels = [];
        sat.cueCache.clear();
        sat.burnInFallbackItemId = null;
        sat.tuneFailures = 0;
        sat.sharedRetriedFor = null;
        sat.sharedFailedFor = null;
        sat.searchQuery = '';
        sat.lastMismatchSyncAt = 0;
        sat.iosRotated = false;
        document.body.classList.remove('sui-sat-open');
        const root = document.getElementById('sui-sat-root');
        if (root) {
            const unmount = () => {
                root.classList.remove('mounted');
                root.innerHTML = '';
            };
            root.classList.remove('open');
            if (sat.viewer !== viewerKey()) {
                // Someone else is signed in now: no fade-out of what the last viewer was watching
                unmount();
            } else {
                setTimeout(() => {
                    if (!sat.open) unmount();
                }, 240);
            }
        }
        if (!isFromPop && sat.deps && typeof sat.deps.onHistoryPop === 'function') {
            sat.deps.onHistoryPop(wasFullscreen ? 2 : 1);
        }
        if (sat.deps && typeof sat.deps.onClose === 'function') {
            sat.deps.onClose();
        }
    }

    function clearTimers() {
        clearTimeout(sat.osdTimer);
        clearTimeout(sat.segmentTimer);
        clearTimeout(sat.fadeOutTimer);
        clearTimeout(sat.retryTimer);
        clearTimeout(sat.flipTimer);
        clearInterval(sat.clockTimer);
        clearInterval(sat.guideRefreshTimer);
        clearTimeout(sat.digitTimer);
        clearTimeout(sat.digitHudTimer);
        sat.digitBuffer = '';
        clearTimeout(sat.prefetchTimer);
        clearTimeout(sat.searchTimer);
        sat.prefetchedTune = null;
        if (sat.tuneAbort) {
            sat.tuneAbort.abort();
            sat.tuneAbort = null;
        }
        sat.osdTimer = null;
        sat.osdPulsedAt = 0;
        sat.segmentTimer = null;
        sat.fadeOutTimer = null;
        sat.clockTimer = null;
        sat.guideRefreshTimer = null;
        sat.searchTimer = null;
    }

    function startClock() {
        clearInterval(sat.clockTimer);
        let tick = 0;
        sat.clockTimer = setInterval(() => {
            tick++;
            if (sat.mode === 'guide') {
                const el = document.getElementById('sui-sat-clock');
                if (el) el.textContent = fmtClock(new Date());
                if (tick % 10 === 0 && sat.guideData) {
                    syncNowLineAndAiring();
                }
            }
            const bCount = document.getElementById('sui-sat-bumper-countdown');
            if (bCount && bCount.dataset.endMs) {
                const rem = (parseInt(bCount.dataset.endMs, 10) - Date.now()) / 1000;
                bCount.textContent = fmtCountdown(rem);
            }
        }, 1000);
    }

    function syncNowLineAndAiring() {
        if (!sat.guideData) return;
        const winStart = sat.guideData._winStartMs;
        const winEnd = sat.guideData._winEndMs;
        const nowMs = Date.now();
        const pct = Math.min(100, Math.max(0, ((nowMs - winStart) / Math.max(1, winEnd - winStart)) * 100));
        const nowLine = document.querySelector('.sui-sat-now-line');
        if (nowLine) {
            nowLine.style.left = nowLineLeft(pct);
        }
        document.querySelectorAll('.sui-sat-prog-cell').forEach(cell => {
            const ps = Number(cell.dataset.startMs);
            const pe = Number(cell.dataset.endMs);
            cell.classList.toggle('airing', ps <= nowMs && pe > nowMs);
        });
    }

    async function refreshGuideAndRender() {
        const result = await refreshGuide();
        if (result === 'stale') return;
        if (result === 'off') {
            showLiveTvOff();
            return;
        }
        syncCommercialToggleButtons();
        renderEpgGrid();
        renderInfoPanel();
        if (sat.tuneData) syncTunedCardFromTuneData(sat.tuneData);
    }

    // The periodic guide refresh is skipped while the tab is hidden; catch up once when it is shown again
    function onVisibilityChange() {
        if (document.hidden || !sat.open || sat.mode !== 'guide' || !sat.guideRefreshTimer) return;
        if (Date.now() - sat.guideFetchedAt >= GUIDE_REFRESH_MS) refreshGuideAndRender();
    }

    // The category and the search only filter the narrow layout, see getFilteredChannels()
    function onLayoutChange() {
        renderEpgGrid();
        updateOsd(false);
    }

    // Parse the guide's ISO times once per fetch instead of on every render
    function prepareGuideTimes(data) {
        data._winStartMs = new Date(data.windowStartUtc).getTime();
        data._winEndMs = new Date(data.windowEndUtc).getTime();
        data.channels.forEach(ch => {
            if (!ch || !Array.isArray(ch.programs)) return;
            ch.programs.forEach(p => {
                if (!p) return;
                p._startMs = new Date(p.clampedStartUtc).getTime();
                p._endMs = new Date(p.clampedEndUtc).getTime();
                // Unclamped start (startUtc || clampedStartUtc), used to find the next programme
                p._nextStartMs = p.startUtc ? new Date(p.startUtc).getTime() : p._startMs;
            });
        });
    }

    // The server decides whether there are ad breaks. Only a viewer who turned them off asks for a schedule without them.
    function tuneUrl(channelId) {
        return `/StreamUI/tv/tune/${encodeURIComponent(channelId)}${sat.commercialsEnabled ? '' : '?commercials=false'}`;
    }

    function canToggleAds() {
        const breaks = sat.guideData && sat.guideData.breaks;
        return !!breaks && breaks.viewerToggle === true;
    }

    // Returns 'ok'; 'off' when Live TV is turned off on the server; 'error', which keeps the last guide so that a short
    // hiccup doesn't disturb anyone; or 'stale' when Live TV was closed or the ads setting changed in the meantime.
    async function refreshGuide() {
        const { session, commercialsEnabled } = sat;
        const isStale = () => session !== sat.session || commercialsEnabled !== sat.commercialsEnabled;
        sat.guideFetchedAt = Date.now();
        try {
            const data = await sat.deps.apiFetch(`/StreamUI/tv/guide?hours=4${commercialsEnabled ? '' : '&commercials=false'}`, { cache: 'no-store' });
            if (isStale()) return 'stale';
            if (!data || !Array.isArray(data.channels)) return 'error';
            sat.guideData = data;
            sat.channels = data.channels;
            prepareGuideTimes(data);
            return 'ok';
        } catch (err) {
            if (isStale()) return 'stale';
            return httpStatus(err) === 404 ? 'off' : 'error';
        }
    }

    function toggleCommercials() {
        if (!canToggleAds()) return;
        resumeAudioContextFromGesture();
        sat.commercialsEnabled = !sat.commercialsEnabled;
        try {
            localStorage.setItem(ADS_PREF_KEY, sat.commercialsEnabled ? '1' : '0');
        } catch { /* ignore */ }
        syncCommercialToggleButtons();
        if (!sat.commercialsEnabled) {
            const adPill = document.getElementById('sui-sat-ad-pill');
            if (adPill) adPill.style.display = 'none';
        }
        // The schedule without ads is a different one, so both the guide and the channel change
        sat.lastMismatchSyncAt = Date.now();
        refreshGuideAndRender();
        if (sat.tunedChannelId) tuneChannel(sat.tunedChannelId, sat.mode === 'fullscreen');
    }

    function resumeAudioContextFromGesture() {
        const video = document.getElementById('sui-sat-video');
        if (sat.autoMutedByBrowser && video) {
            sat.autoMutedByBrowser = false;
            sat.muted = false;
            video.muted = false;
            syncMuteButtons();
            const pill = document.getElementById('sui-sat-unmute-pill');
            if (pill) pill.style.display = 'none';
        }
        if (video) ensureAudioEq(video);
        resumeIfSuspended(sat.audioGraph && sat.audioGraph.ctx);
    }

    function setButtonLabel(btn, text) {
        if (!btn) return;
        const lbl = btn.querySelector('.sui-sat-bnav-lbl');
        if (lbl) lbl.textContent = text;
        else btn.textContent = text;
    }

    function syncCommercialToggleButtons() {
        const label = sat.commercialsEnabled ? 'Ads: ON' : 'Ads: OFF';
        ['sui-sat-ads-toggle', 'sui-sat-fs-ads-toggle', 'sui-sat-mob-ads'].forEach(id => {
            const btn = document.getElementById(id);
            if (!btn) return;
            btn.style.display = canToggleAds() ? '' : 'none';
            setButtonLabel(btn, label);
            btn.classList.toggle('ads-on', sat.commercialsEnabled);
            btn.classList.toggle('ads-off', !sat.commercialsEnabled);
        });
    }

    // ----------------------------------------------------------------------
    // Real-Time Broadcast Audio Equalizer / Loudness Normalizer (Web Audio AGC)
    // ----------------------------------------------------------------------
    function ensureAudioEq(video) {
        if (!video) return;
        // iOS WebKit has a known bug where AudioContext.createMediaElementSource() silences/stalls native HLS (.m3u8) streams.
        if (IS_IOS) return;
        const AudioCtx = window.AudioContext || window.webkitAudioContext;
        if (!AudioCtx || sat.audioGraphFailedFor === video) return;

        if (sat.audioGraph && sat.audioGraph.video === video) {
            resumeIfSuspended(sat.audioGraph.ctx);
            return;
        }

        teardownAudioEq();
        let ctx = null;
        try {
            ctx = new AudioCtx();
            const source = ctx.createMediaElementSource(video);
            const eq = sat.eqEnabled && !sat.usingServerEq ? EQ_ON : EQ_OFF;

            // AGC pre-gain: the AGC loop ramps it up to +20 dB (x10) on quiet 5.1 shows and cuts loud commercials down;
            // applyAudioEqMode() clamps it to x4 when it re-applies the EQ
            const preGain = ctx.createGain();
            preGain.gain.value = eq.preGain;

            // 65Hz high-pass keeps sub-bass rumble from pumping the compressor
            const highpass = ctx.createBiquadFilter();
            highpass.type = 'highpass';
            highpass.frequency.value = 65;

            // Gentle dialogue presence boost (2.4 kHz) for TV vocal clarity
            const dialogueEq = ctx.createBiquadFilter();
            dialogueEq.type = 'peaking';
            dialogueEq.frequency.value = 2400;
            dialogueEq.Q.value = 1.1;
            dialogueEq.gain.value = eq.dialogueGain;

            // Broadcast leveling compressor
            const compressor = ctx.createDynamicsCompressor();
            compressor.threshold.value = -24;
            compressor.knee.value = 18;
            compressor.ratio.value = eq.compressorRatio;
            compressor.attack.value = 0.004;
            compressor.release.value = 0.16;

            // Makeup gain sets the final loudness
            const makeupGain = ctx.createGain();
            makeupGain.gain.value = eq.makeupGain;

            // Brickwall safety limiter prevents any clipping/distortion
            const limiter = ctx.createDynamicsCompressor();
            limiter.threshold.value = -1.5;
            limiter.knee.value = 0;
            limiter.ratio.value = eq.limiterRatio;
            limiter.attack.value = 0.001;
            limiter.release.value = 0.04;

            const analyser = ctx.createAnalyser();
            analyser.fftSize = 1024;
            const buf = new Float32Array(analyser.fftSize);

            // Smooth broadcast fade-out / fade-in gain stage for commercial breaks
            const fadeGain = ctx.createGain();
            fadeGain.gain.value = 1.0;

            // The volume knob comes after the analyser, or the automatic gain would undo it, and apart from the fades
            const volumeGain = ctx.createGain();
            volumeGain.gain.value = volumeFactor();

            source.connect(preGain);
            preGain.connect(highpass);
            highpass.connect(dialogueEq);
            dialogueEq.connect(compressor);
            compressor.connect(makeupGain);
            makeupGain.connect(limiter);
            limiter.connect(analyser);
            analyser.connect(fadeGain);
            fadeGain.connect(volumeGain);
            volumeGain.connect(ctx.destination);

            sat.audioGraph = {
                video, ctx, source, preGain, highpass, dialogueEq,
                compressor, makeupGain, limiter, analyser, fadeGain, volumeGain, buf,
                currentGain: eq.preGain
            };
            video.volume = 1; // volumeGain has taken over

            syncAudioAgcTimer();
        } catch {
            sat.audioGraph = null;
            sat.audioGraphFailedFor = video;
            if (ctx) ctx.close().catch(() => {});
        }
    }

    function syncAudioAgcTimer() {
        const needsClientAgc = !!(sat.audioGraph && sat.eqEnabled && !sat.usingServerEq);
        if (needsClientAgc) {
            if (!sat.agcTimer) {
                sat.agcTimer = setInterval(runAudioAgcTick, 100);
            }
        } else if (sat.agcTimer) {
            clearInterval(sat.agcTimer);
            sat.agcTimer = null;
        }
    }

    function runAudioAgcTick() {
        const g = sat.audioGraph;
        // Skip client-side Web Audio AGC when playing a shared stream that already has server-side broadcast EQ baked in
        if (!g || !sat.eqEnabled || sat.usingServerEq || !g.video || g.video.paused || g.video.muted || g.ctx.state !== 'running') return;

        g.analyser.getFloatTimeDomainData(g.buf);
        let sumSq = 0;
        for (let i = 0; i < g.buf.length; i++) {
            const s = g.buf[i];
            sumSq += s * s;
        }
        const rms = Math.sqrt(sumSq / g.buf.length);
        // Ignore pure silence / fades to black so we never amplify background hiss
        if (rms < 0.0006) return;

        const targetRms = 0.0485;
        const ratio = targetRms / rms;
        const desired = Math.min(10.0, Math.max(0.25, g.currentGain * ratio));
        if (!isFinite(desired) || desired <= 0) return;
        // Fast ducking on loud spikes, smooth ramp-up on quiet shows
        const alpha = desired < g.currentGain ? 0.35 : 0.12;
        g.currentGain = g.currentGain + (desired - g.currentGain) * alpha;
        g.preGain.gain.setTargetAtTime(g.currentGain, g.ctx.currentTime, 0.08);
    }

    function triggerBroadcastFadeOut(durationSec = 0.55) {
        const videoBox = document.getElementById('sui-sat-video-box');
        if (videoBox) videoBox.classList.add('ad-fade');
        const g = sat.audioGraph;
        if (g && g.fadeGain && g.ctx && g.ctx.state === 'running') {
            const now = g.ctx.currentTime;
            g.fadeGain.gain.cancelScheduledValues(now);
            g.fadeGain.gain.setValueAtTime(Math.max(0.0001, g.fadeGain.gain.value), now);
            g.fadeGain.gain.exponentialRampToValueAtTime(0.0001, now + Math.max(0.15, durationSec));
        }
    }

    function triggerBroadcastFadeIn(durationSec = 0.50) {
        const videoBox = document.getElementById('sui-sat-video-box');
        if (videoBox) videoBox.classList.remove('ad-fade');
        const g = sat.audioGraph;
        if (g && g.fadeGain && g.ctx) {
            const now = g.ctx.currentTime;
            // Only ramp audio up if we actually faded out at a show/break boundary (keeps back-to-back ads crisp)
            if (g.fadeGain.gain.value < 0.85) {
                g.fadeGain.gain.cancelScheduledValues(now);
                g.fadeGain.gain.setValueAtTime(Math.max(0.0001, g.fadeGain.gain.value), now);
                g.fadeGain.gain.linearRampToValueAtTime(1.0, now + Math.max(0.15, durationSec));
            }
        }
    }

    function resetAudioAgcForNewChannel() {
        const g = sat.audioGraph;
        if (!g) return;
        resumeIfSuspended(g.ctx);
        const gain = (sat.eqEnabled && !sat.usingServerEq) ? EQ_ON.preGain : EQ_OFF.preGain;
        g.currentGain = gain;
        g.preGain.gain.setTargetAtTime(gain, g.ctx.currentTime, 0.05);
    }

    function applyAudioEqMode() {
        const g = sat.audioGraph;
        if (!g) return;
        const now = g.ctx.currentTime;
        const clientEqActive = sat.eqEnabled && !sat.usingServerEq;
        const eq = clientEqActive ? EQ_ON : EQ_OFF;
        g.currentGain = clientEqActive ? Math.max(1.0, Math.min(4.0, g.currentGain || EQ_ON.preGain)) : EQ_OFF.preGain;
        g.preGain.gain.setTargetAtTime(g.currentGain, now, 0.06);
        g.dialogueEq.gain.setTargetAtTime(eq.dialogueGain, now, 0.06);
        g.compressor.ratio.setTargetAtTime(eq.compressorRatio, now, 0.06);
        g.makeupGain.gain.setTargetAtTime(eq.makeupGain, now, 0.06);
        g.limiter.ratio.setTargetAtTime(eq.limiterRatio, now, 0.06);
        syncAudioAgcTimer();
    }

    function teardownAudioEq() {
        clearInterval(sat.agcTimer);
        sat.agcTimer = null;
        if (sat.audioGraph && sat.audioGraph.ctx) {
            try { sat.audioGraph.ctx.close().catch(() => {}); } catch { /* ignore */ }
        }
        sat.audioGraph = null;
    }

    function toggleAudioEq() {
        resumeAudioContextFromGesture();
        sat.eqEnabled = !sat.eqEnabled;
        try { localStorage.setItem(EQ_PREF_KEY, sat.eqEnabled ? '1' : '0'); } catch { /* ignore */ }
        syncEqButtons();
        sat.sharedFailedFor = null;
        // Re-tune cleanly when switching into or out of a server-EQ shared stream (so Vol EQ works the same on iOS)
        if (sat.open && sat.tunedChannelId && (sat.usingServerEq || sharedStreamOf(sat.tuneData))) {
            triggerBroadcastFadeOut(0.2);
            tuneChannel(sat.tunedChannelId, sat.mode === 'fullscreen', { silentSegment: true });
            return;
        }
        applyAudioEqMode();
    }

    function syncEqButtons() {
        const label = sat.eqEnabled ? 'Vol EQ: ON' : 'Vol EQ: OFF';
        ['sui-sat-eq-toggle', 'sui-sat-fs-eq-toggle', 'sui-sat-mob-eq'].forEach(id => {
            const btn = document.getElementById(id);
            if (!btn) return;
            setButtonLabel(btn, id === 'sui-sat-mob-eq' ? (sat.eqEnabled ? 'EQ: ON' : 'EQ: OFF') : label);
            btn.classList.toggle('eq-on', sat.eqEnabled);
        });
    }

    // ----------------------------------------------------------------------
    // TEMPORARY volume knob (see VOLUME_PREF_KEY)
    // ----------------------------------------------------------------------
    function loadVolumeDb() {
        let db = NaN;
        try {
            db = parseInt(localStorage.getItem(VOLUME_PREF_KEY), 10);
        } catch { /* storage unavailable: the default applies */ }
        return db >= VOLUME_MIN_DB && db <= 0 ? db : VOLUME_DEFAULT_DB;
    }

    function volumeFactor() {
        return Math.pow(10, sat.volumeDb / 20);
    }

    function volumeKnobHtml() {
        return `
            <div class="sui-sat-vol-knob" title="Volume of Live TV">
                <input type="range" min="${VOLUME_MIN_DB}" max="0" step="1" aria-label="Live TV volume" data-sat-volume />
                <span class="sui-sat-vol-db" aria-hidden="true"></span>
            </div>
        `;
    }

    function setVolume(db) {
        sat.volumeDb = db;
        try { localStorage.setItem(VOLUME_PREF_KEY, String(db)); } catch { /* ignore */ }
        syncVolumeKnobs();
        const g = sat.audioGraph;
        const video = document.getElementById('sui-sat-video');
        if (g) g.volumeGain.gain.setTargetAtTime(volumeFactor(), g.ctx.currentTime, 0.02);
        else if (video) video.volume = volumeFactor();
    }

    function syncVolumeKnobs() {
        const text = `${sat.volumeDb} dB`;
        document.querySelectorAll('[data-sat-volume]').forEach(input => {
            input.value = String(sat.volumeDb);
            input.setAttribute('aria-valuetext', text);
        });
        document.querySelectorAll('.sui-sat-vol-db').forEach(el => { el.textContent = text; });
    }

    function wireVolumeKnobs() {
        document.querySelectorAll('[data-sat-volume]').forEach(input => {
            input.addEventListener('pointerdown', () => { sat.volumeHeld = true; });
            input.addEventListener('input', () => {
                resumeAudioContextFromGesture();
                setVolume(Number(input.value));
                if (sat.mode === 'fullscreen') pulseOsd();
            });
        });
        syncVolumeKnobs();
        // Until there is an audio graph, and for good where there can't be one. iOS ignores this.
        document.getElementById('sui-sat-video').volume = volumeFactor();
    }

    // Takes the focus from the slider, so that the arrow keys change channels again
    function releaseVolumeKnob() {
        if (!sat.volumeHeld) return;
        sat.volumeHeld = false;
        focusedControl('INPUT')?.blur();
        if (sat.mode === 'fullscreen') pulseOsd();
    }

    // ----------------------------------------------------------------------
    // Live TV Closed Captions (Custom HTML WebVTT Renderer + Burn-in Fallback)
    // ----------------------------------------------------------------------
    function parseVttTimestamp(str) {
        const parts = str.trim().replace(',', '.').split(':');
        if (parts.length === 3) {
            return (parseFloat(parts[0]) || 0) * 3600 + (parseFloat(parts[1]) || 0) * 60 + (parseFloat(parts[2]) || 0);
        }
        if (parts.length === 2) {
            return (parseFloat(parts[0]) || 0) * 60 + (parseFloat(parts[1]) || 0);
        }
        return 0;
    }

    function pickPreferredSubtitle(pb) {
        if (!pb || !Array.isArray(pb.subtitles) || !pb.subtitles.length) return null;
        return pb.subtitles.find(s => s.isText) || pb.subtitles[0];
    }

    function cleanCueText(line) {
        // Strip ASS/SSA override tags like {\an8} and raw HTML tags, then escape safely
        const stripped = line
            .replace(/\{\\[^}]*\}/g, '')
            .replace(/<\/?(?:font|c|v|b|i|u|ruby|rt|lang)[^>]*>/gi, '')
            .replace(/<[^>]+>/g, '')
            .trim();
        return esc(stripped);
    }

    function parseWebVttCues(vttText) {
        if (!vttText) return [];
        const lines = vttText.replace(/\r\n/g, '\n').replace(/\r/g, '\n').split('\n');
        const cues = [];
        const cueTimeRe = /^((?:\d{1,2}:)?\d{1,2}:\d{2}[.,]\d{1,3})\s*-->\s*((?:\d{1,2}:)?\d{1,2}:\d{2}[.,]\d{1,3})/;

        let i = 0;
        while (i < lines.length) {
            const match = cueTimeRe.exec(lines[i].trim());
            if (!match) {
                i++;
                continue;
            }
            const start = parseVttTimestamp(match[1]);
            const end = parseVttTimestamp(match[2]);
            const textLines = [];
            i++;
            while (i < lines.length && lines[i].trim() !== '') {
                const cleaned = cleanCueText(lines[i]);
                if (cleaned) textLines.push(cleaned);
                i++;
            }
            if (end > start && textLines.length > 0) {
                cues.push({ start, end, html: textLines.join('<br>') });
            }
        }
        return cues;
    }

    // When the picture on screen is on air, according to the stream's playlist (NaN when it doesn't say)
    function streamDateMs(video) {
        if (sat.hlsInstance) {
            const date = sat.hlsInstance.playingDate;
            return date ? date.getTime() : NaN;
        }
        return typeof video.getStartDate === 'function' ? video.getStartDate().getTime() + video.currentTime * 1000 : NaN;
    }

    // The position in the programme's file, which the cues are timed to
    function captionPositionSec(video) {
        const playerSec = video.currentTime || 0;
        if (sat.captionDirectPlay) return playerSec;
        const { cur, pb } = currentSegment();
        if (sat.usingServerEq && cur && pb) {
            // The player's clock starts wherever this viewer joined the shared stream, so it takes the time on air:
            // when the segment ends, the programme is at offsetSec + remainingSec
            const sec = pb.offsetSec + cur.remainingSec + (streamDateMs(video) - new Date(cur.endUtc).getTime()) / 1000;
            if (!isNaN(sec)) return sec;
        }
        return sat.captionBaseOffsetSec + playerSec;
    }

    function renderCaptionCueForTime() {
        // Runs on every timeupdate: nothing to show and nothing shown means nothing to do
        if ((!sat.captionsEnabled || !sat.captionCues.length) && sat.captionLastHtml === '') return;
        const box = document.getElementById('sui-sat-cc-overlay');
        if (!box) return;
        const video = document.getElementById('sui-sat-video');
        if (!sat.captionsEnabled || !sat.captionCues.length || !video || video.style.display === 'none') {
            if (sat.captionLastHtml !== '') {
                box.innerHTML = '';
                box.classList.remove('has-cue');
                sat.captionLastHtml = '';
            }
            return;
        }

        const t = captionPositionSec(video);

        const active = [];
        for (let i = 0; i < sat.captionCues.length; i++) {
            const c = sat.captionCues[i];
            if (t >= c.start && t <= c.end) {
                active.push(c.html);
            }
        }

        const html = active.length ? `<span class="sui-sat-cc-line">${active.join('<br>')}</span>` : '';
        if (html !== sat.captionLastHtml) {
            box.innerHTML = html;
            box.classList.toggle('has-cue', !!html);
            sat.captionLastHtml = html;
        }
    }

    function clearCaptions() {
        sat.captionFetchToken++;
        sat.captionCues = [];
        sat.captionLastHtml = '';
        const box = document.getElementById('sui-sat-cc-overlay');
        if (box) {
            box.innerHTML = '';
            box.classList.remove('has-cue');
        }
    }

    async function loadCaptionsForCurrentTune(data, usedDirectPlay) {
        clearCaptions();
        syncCaptionButtons();
        if (!sat.captionsEnabled || !data || !data.current || data.current.isCommercial) return;
        const pb = data.current.playback;
        const sub = pickPreferredSubtitle(pb);
        if (!pb || !pb.itemId || !sub) return;
        // Image-based subtitles (PGS/VobSub) or burn-in fallback are burned in server-side
        if (!sub.isText || sat.burnInFallbackItemId === pb.itemId) return;
        if (!sat.deps || typeof sat.deps.apiFetchText !== 'function') return;

        const token = ++sat.captionFetchToken;
        const targetChannelId = data.channel && data.channel.id;
        const msId = pb.mediaSourceId || pb.itemId;
        const cacheKey = `${pb.itemId}|${msId}|${sub.index}`;
        try {
            // Parsed cues are reused when the same episode comes back (after a break, or on a CC toggle)
            let cues = sat.cueCache.get(cacheKey) || null;
            const rawVtt = cues ? null : await sat.deps.apiFetchText(`/Videos/${pb.itemId}/${msId}/Subtitles/${sub.index}/0/Stream.vtt`);
            if (token !== sat.captionFetchToken || !sat.open || !sat.captionsEnabled || (targetChannelId && sat.tunedChannelId !== targetChannelId)) return;

            if (!cues) {
                cues = parseWebVttCues(rawVtt);
                if (!cues.length) {
                    throw new Error('Empty WebVTT');
                }
            }
            rememberCues(cacheKey, cues);
            sat.captionCues = cues;
            sat.captionDirectPlay = !!usedDirectPlay;
            sat.captionBaseOffsetSec = Number(pb.offsetSec || 0);
            renderCaptionCueForTime();
        } catch {
            // If Jellyfin cannot extract text VTT for this file, fall back to per-viewer burn-in
            if (token === sat.captionFetchToken && sat.open && sat.captionsEnabled && sat.burnInFallbackItemId !== pb.itemId) {
                sat.burnInFallbackItemId = pb.itemId;
                if (sat.tuneData === data) replayTune();
            }
        }
    }

    // Keeps the two most recently used cue lists
    function rememberCues(key, cues) {
        sat.cueCache.delete(key);
        sat.cueCache.set(key, cues);
        if (sat.cueCache.size > 2) sat.cueCache.delete(sat.cueCache.keys().next().value);
    }

    function toggleCaptions() {
        resumeAudioContextFromGesture();
        sat.captionsEnabled = !sat.captionsEnabled;
        try { localStorage.setItem(CC_PREF_KEY, sat.captionsEnabled ? '1' : '0'); } catch { /* ignore */ }

        const { cur, pb } = currentSegment();
        const sub = (!cur || cur.isCommercial) ? null : pickPreferredSubtitle(pb);

        if (sub && (!sub.isText || (pb && sat.burnInFallbackItemId === pb.itemId)) && sat.tunedChannelId) {
            syncCaptionButtons();
            // Image-only subtitle (PGS/VobSub) or burn-in stream: re-tune this viewer only, with burn-in on/off
            triggerBroadcastFadeOut(0.22);
            tuneChannel(sat.tunedChannelId, sat.mode === 'fullscreen');
            return;
        }

        if (sat.captionsEnabled && sat.tuneData) {
            // Clears the overlay and syncs the caption buttons itself
            loadCaptionsForCurrentTune(sat.tuneData, sat.captionDirectPlay);
            return;
        }
        syncCaptionButtons();
        if (!sat.captionsEnabled) clearCaptions();
    }

    // fromTune = false gives the plain ON/OFF state the shell is rendered with (no per-title label or tooltip)
    function syncCaptionButtons(fromTune = true) {
        const { cur, pb } = fromTune ? currentSegment() : { cur: null, pb: null };
        const sub = (!cur || cur.isCommercial) ? null : pickPreferredSubtitle(pb);
        const noSubs = !!(cur && !cur.isCommercial && pb && Array.isArray(pb.subtitles) && pb.subtitles.length === 0);

        const label = noSubs
            ? 'CC: N/A'
            : (sat.captionsEnabled ? 'CC: ON' : 'CC: OFF');
        const tip = noSubs
            ? 'No subtitle track on this title (click still toggles CC for other channels)'
            : (sub ? `Closed Captions (${sub.title}${sub.isText ? '' : ' • Burn-in'}) (C)` : 'Toggle Closed Captions (C)');

        ['sui-sat-cc-toggle', 'sui-sat-fs-cc-toggle', 'sui-sat-mob-cc'].forEach(id => {
            const btn = document.getElementById(id);
            if (!btn) return;
            setButtonLabel(btn, label);
            if (fromTune) btn.title = tip;
            btn.classList.toggle('cc-on', sat.captionsEnabled && !noSubs);
        });
    }

    function getFilteredChannels() {
        // The category tabs and the search box only exist in the narrow layout; a filter nobody can see or clear must not apply
        if (!NARROW_QUERY || !NARROW_QUERY.matches) return sat.channels;
        let list = sat.filteredCategory === 'All'
            ? sat.channels
            : sat.channels.filter(c => c.category === sat.filteredCategory);
        const q = sat.searchQuery.trim().toLowerCase();
        if (q) {
            list = list.filter(c => {
                const nowTitle = (c.nowPlaying && c.nowPlaying.title) || (c.programs && c.programs[0] && c.programs[0].title) || '';
                return String(c.number).includes(q)
                    || (c.callSign || '').toLowerCase().includes(q)
                    || (c.name || '').toLowerCase().includes(q)
                    || nowTitle.toLowerCase().includes(q);
            });
        }
        return list;
    }

    function getCategories() {
        const set = new Set(['All']);
        sat.channels.forEach(c => { if (c.category) set.add(c.category); });
        return Array.from(set);
    }

    function renderShell() {
        const root = document.getElementById('sui-sat-root');
        if (!root) return;

        const cats = getCategories();
        if (!cats.includes(sat.filteredCategory)) sat.filteredCategory = 'All';
        const season = sat.guideData && sat.guideData.season && sat.guideData.season.enabled ? sat.guideData.season : null;
        const iosClass = IS_IOS ? 'is-ios' : '';
        root.innerHTML = `
            <div class="sui-sat-shell ${iosClass}" id="sui-sat-shell">
                <!-- Persistent video stage (PiP inside the guide, or full-screen Live TV) -->
                <div class="sui-sat-stage" id="sui-sat-stage">
                    <div class="sui-sat-video-box" id="sui-sat-video-box">
                        <video id="sui-sat-video" class="sui-sat-video" autoplay playsinline webkit-playsinline="true" poster="data:image/gif;base64,R0lGODlhAQABAIAAAAUEBAAAACwAAAAAAQABAAACAkQBADs="></video>
                        <div class="sui-sat-cc-overlay" id="sui-sat-cc-overlay" aria-live="polite"></div>
                        <div class="sui-sat-bumper-layer" id="sui-sat-bumper"></div>
                        <div class="sui-sat-tune-flash" id="sui-sat-flash"></div>
                        <div class="sui-sat-bug" id="sui-sat-bug"></div>
                        <div class="sui-sat-ad-pill" id="sui-sat-ad-pill" style="display:none;"></div>
                        <button class="sui-sat-unmute-pill" id="sui-sat-unmute-pill" type="button" style="display:none;">${PILL_TAP_FOR_SOUND}</button>
                        <div class="sui-sat-digit-hud" id="sui-sat-digit-hud"></div>
                        <div class="sui-sat-pip-bar">
                            <span class="sui-sat-live-badge"><span class="sui-sat-live-dot"></span> LIVE</span>
                            <span class="sui-sat-pip-ch" id="sui-sat-pip-ch"></span>
                            <button class="sui-sat-pip-expand" id="sui-sat-pip-expand" type="button">Full Screen</button>
                        </div>
                    </div>

                    <!-- 2012 Satellite Full-Screen OSD Info Banner -->
                    <div class="sui-sat-osd" id="sui-sat-osd">
                        <div class="sui-sat-osd-top">
                            <div class="sui-sat-osd-left" id="sui-sat-osd-info"></div>
                            <button class="sui-sat-osd-nextch" id="sui-sat-osd-nextch" type="button" title="Jump to next channel down"></button>
                        </div>
                        <div class="sui-sat-osd-controls">
                            <button class="sui-sat-btn" id="sui-sat-ch-down" title="Previous Channel (ArrowUp)" type="button">CH &#9650;</button>
                            <button class="sui-sat-btn" id="sui-sat-ch-up" title="Next Channel (ArrowDown)" type="button">CH &#9660;</button>
                            <button class="sui-sat-btn primary" id="sui-sat-fs-guide" title="Satellite Guide (G)" type="button">Guide</button>
                            <button class="sui-sat-btn" id="sui-sat-fs-last" title="Last Channel (L)" type="button">Last Ch</button>
                            <button class="sui-sat-btn" id="sui-sat-fs-random" title="Random Channel (R)" type="button">Surf Random</button>
                            <button class="sui-sat-btn" id="sui-sat-fs-ads-toggle" title="Toggle Retro Commercials On/Off (A)" type="button"></button>
                            <button class="sui-sat-btn" id="sui-sat-fs-cc-toggle" title="Toggle Closed Captions (C)" type="button"></button>
                            <button class="sui-sat-btn" id="sui-sat-fs-eq-toggle" title="Toggle Broadcast Volume Equalizer (E)" type="button"></button>
                            ${volumeKnobHtml()}
                            <button class="sui-sat-btn sui-sat-ios-only" id="sui-sat-fs-rotate" title="Rotate Full Screen Landscape" type="button">Rotate &#8635;</button>
                            <button class="sui-sat-btn" id="sui-sat-fs-mute" title="Mute / Unmute (M)" type="button"></button>
                            <button class="sui-sat-btn danger" id="sui-sat-fs-exit" title="Exit Full Screen (Esc)" type="button">Exit</button>
                        </div>
                    </div>
                </div>

                <!-- Retro Satellite Guide Chrome -->
                <div class="sui-sat-guide-layer">
                    <div class="sui-sat-topbar">
                        <div class="sui-sat-brand-group">
                            <span class="sui-sat-guide-logo">SAT GUIDE <span class="sui-sat-hd-tag">HD</span></span>
                            <span class="sui-sat-clock" id="sui-sat-clock">${fmtClock(new Date())}</span>
                            ${season ? `<button class="sui-sat-season-pill" id="sui-sat-season-jump" style="border-color:${esc(season.color)};color:${esc(season.color)};" title="Jump to Ch ${season.channelNumber} (${esc(season.label)})" type="button">${esc(season.label)}</button>` : ''}
                        </div>
                        <!-- The categories are shown <= 860px, the controls on wider screens -->
                        <div class="sui-sat-cat-tabs">
                            ${cats.map(c => `<button class="sui-sat-cat-tab ${c === sat.filteredCategory ? 'active' : ''}" data-sat-cat="${esc(c)}" type="button">${esc(c)}</button>`).join('')}
                        </div>
                        <div class="sui-sat-guide-controls">
                            <button class="sui-sat-btn" id="sui-sat-ads-toggle" title="Toggle Retro Commercials On/Off (A)" type="button"></button>
                            <button class="sui-sat-btn" id="sui-sat-cc-toggle" title="Toggle Closed Captions (C)" type="button"></button>
                            <button class="sui-sat-btn" id="sui-sat-eq-toggle" title="Toggle Broadcast Volume Equalizer (E)" type="button"></button>
                            ${volumeKnobHtml()}
                            <button class="sui-sat-btn" id="sui-sat-last" title="Jump back to previous channel (L)" type="button">Last Ch</button>
                            <button class="sui-sat-btn" id="sui-sat-random" title="Random Channel (R)" type="button">Random Surf</button>
                        </div>
                        <button class="sui-sat-btn danger sui-sat-exit" id="sui-sat-exit" type="button">&times; Exit TV</button>
                    </div>

                    <div class="sui-sat-preview-row">
                        <div class="sui-sat-info-panel" id="sui-sat-info-panel"></div>
                        <div class="sui-sat-pip-slot" id="sui-sat-pip-slot"></div>
                    </div>

                    <!-- Mobile Channel Surfing Remote & Quick Filter (shown <= 860px) -->
                    <div class="sui-sat-mobile-remote">
                        <div class="sui-sat-mob-surf-row">
                            <button class="sui-sat-mob-step" id="sui-sat-mob-ch-down" type="button" aria-label="Previous Channel">&#9664; CH -</button>
                            <button class="sui-sat-mob-now" id="sui-sat-mob-now" type="button" title="Tap for Full Screen">
                                <span class="sui-sat-mob-now-ch" id="sui-sat-mob-now-ch">LIVE TV</span>
                                <span class="sui-sat-mob-now-title" id="sui-sat-mob-now-title">Tap to watch full screen</span>
                            </button>
                            <button class="sui-sat-mob-step" id="sui-sat-mob-ch-up" type="button" aria-label="Next Channel">CH + &#9654;</button>
                        </div>
                        <div class="sui-sat-mob-search-row">
                            <input type="search" id="sui-sat-mob-search" class="sui-sat-mob-search" placeholder="Jump to Ch # (e.g. 246) or search show..." value="${esc(sat.searchQuery)}" autocomplete="off" />
                        </div>
                    </div>

                    <div class="sui-sat-grid-wrap" id="sui-sat-grid-wrap"></div>

                    <!-- Mobile Live TV bottom navigation bar (matches the main Stream UI bottom nav) -->
                    <nav class="sui-sat-mob-bnav" aria-label="Live TV Controls">
                        <button class="sui-sat-bnav-btn" id="sui-sat-mob-cc" type="button">
                            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="2" y="5" width="20" height="14" rx="2"/><path d="M10 10a2.5 2.5 0 1 0 0 4"/><path d="M16 10a2.5 2.5 0 1 0 0 4"/></svg>
                            <span class="sui-sat-bnav-lbl"></span>
                        </button>
                        <button class="sui-sat-bnav-btn" id="sui-sat-mob-eq" type="button">
                            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><line x1="4" y1="21" x2="4" y2="14"/><line x1="4" y1="10" x2="4" y2="3"/><line x1="12" y1="21" x2="12" y2="12"/><line x1="12" y1="8" x2="12" y2="3"/><line x1="20" y1="21" x2="20" y2="16"/><line x1="20" y1="12" x2="20" y2="3"/><line x1="2" y1="14" x2="6" y2="14"/><line x1="10" y1="8" x2="14" y2="8"/><line x1="18" y1="16" x2="22" y2="16"/></svg>
                            <span class="sui-sat-bnav-lbl"></span>
                        </button>
                        <button class="sui-sat-bnav-btn" id="sui-sat-mob-ads" type="button">
                            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="2" y="7" width="20" height="14" rx="2"/><polyline points="17 2 12 7 7 2"/></svg>
                            <span class="sui-sat-bnav-lbl"></span>
                        </button>
                        <button class="sui-sat-bnav-btn" id="sui-sat-mob-view" type="button">
                            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="3" width="7" height="7"/><rect x="14" y="3" width="7" height="7"/><rect x="14" y="14" width="7" height="7"/><rect x="3" y="14" width="7" height="7"/></svg>
                            <span class="sui-sat-bnav-lbl"></span>
                        </button>
                        <button class="sui-sat-bnav-btn sui-sat-bnav-exit" id="sui-sat-mob-exit" type="button">
                            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4"/><polyline points="16 17 21 12 16 7"/><line x1="21" y1="12" x2="9" y2="12"/></svg>
                            <span class="sui-sat-bnav-lbl">Exit</span>
                        </button>
                    </nav>
                </div>
            </div>
        `;

        // Toggle labels and on/off classes come from the same sync functions the toggles use
        syncCommercialToggleButtons();
        syncEqButtons();
        syncCaptionButtons(false);
        syncMuteButtons();
        syncMobileViewToggle();

        renderInfoPanel();
        renderEpgGrid();
        wireShellEvents();
        wireVolumeKnobs();
        positionStageForMode();
    }

    function positionStageForMode(animateFlip = false) {
        const shell = document.getElementById('sui-sat-shell');
        const stage = document.getElementById('sui-sat-stage');
        const videoBox = document.getElementById('sui-sat-video-box');
        const pipSlot = document.getElementById('sui-sat-pip-slot');
        if (!shell || !stage || !videoBox) return;

        const firstRect = animateFlip ? videoBox.getBoundingClientRect() : null;

        shell.classList.toggle('is-fullscreen', sat.mode === 'fullscreen');
        shell.classList.toggle('is-guide', sat.mode === 'guide');

        if (sat.mode === 'guide' && pipSlot) {
            pipSlot.appendChild(stage);
        } else {
            shell.prepend(stage);
            pulseOsd();
        }

        // FLIP zoom animation (transform only) between PiP and full screen
        if (animateFlip && firstRect && firstRect.width > 20 && firstRect.height > 20) {
            const lastRect = videoBox.getBoundingClientRect();
            if (lastRect.width > 20 && lastRect.height > 20) {
                const dx = (firstRect.left + firstRect.width / 2) - (lastRect.left + lastRect.width / 2);
                const dy = (firstRect.top + firstRect.height / 2) - (lastRect.top + lastRect.height / 2);
                const sx = firstRect.width / lastRect.width;
                const sy = firstRect.height / lastRect.height;

                videoBox.style.transition = 'none';
                videoBox.style.transform = `translate3d(${dx.toFixed(1)}px, ${dy.toFixed(1)}px, 0) scale(${sx.toFixed(4)}, ${sy.toFixed(4)})`;
                void videoBox.offsetWidth;
                videoBox.style.transition = 'transform 340ms cubic-bezier(0.22, 1, 0.36, 1), border-radius 340ms ease, box-shadow 340ms ease';
                videoBox.style.transform = 'translate3d(0, 0, 0) scale(1, 1)';
                clearTimeout(sat.flipTimer);
                sat.flipTimer = setTimeout(() => {
                    videoBox.style.transition = '';
                    videoBox.style.transform = '';
                }, 360);
            }
        }
    }

    function renderInfoPanel() {
        const panel = document.getElementById('sui-sat-info-panel');
        if (!panel) return;
        const ch = sat.channels.find(c => c.id === sat.selectedChannelId) || sat.channels[0];
        if (!ch) return;

        const nowMs = Date.now();
        const isSameTuned = sat.tuneData && sat.tuneData.channel && sat.tuneData.channel.id === ch.id;
        const now = (isSameTuned && sat.tuneData.current) || ch.nowPlaying;
        const isComm = now && now.isCommercial;
        const title = now ? now.title : ch.name;
        const upNext = (isSameTuned && sat.tuneData.upNext) || (ch.programs && ch.programs.find(p => p.startUtc && p._nextStartMs > nowMs));
        const epLine = now && (now.episodeCode || now.episodeTitle)
            ? `${now.episodeCode ? esc(now.episodeCode) + ' &bull; ' : ''}${esc(now.episodeTitle || '')}`
            : (isComm && upNext ? `Up Next: ${esc(upNext.title)}${upNext.episodeCode ? ' (' + esc(upNext.episodeCode) + ')' : ''}` : '');
        const timeRange = now && (now.programStartUtc || now.startUtc)
            ? `${fmtTime(now.programStartUtc || now.startUtc)} – ${fmtTime(now.programEndUtc || now.endUtc)}`
            : '';
        const pct = now && typeof now.progressPct === 'number' ? now.progressPct : 0;

        panel.innerHTML = `
            <div class="sui-sat-info-head">
                <span class="sui-sat-ch-pill" style="border-color:${esc(ch.badgeColor)}">
                    <strong>${ch.number}</strong> ${esc(ch.callSign)}
                </span>
                <span class="sui-sat-ch-full">${esc(ch.name)}</span>
                ${isComm ? `<span class="sui-sat-ad-tag">COMMERCIAL BREAK</span>` : `<span class="sui-sat-hd-tag">HD</span>`}
                ${now && now.officialRating ? `<span class="sui-sat-meta-tag">${esc(now.officialRating)}</span>` : ''}
                ${now && now.year ? `<span class="sui-sat-meta-tag">${now.year}</span>` : ''}
                ${now && now.communityRating ? `<span class="sui-sat-star">&#9733; ${Number(now.communityRating).toFixed(1)}</span>` : ''}
            </div>
            <h2 class="sui-sat-info-title">${esc(title)}</h2>
            ${epLine ? `<div class="sui-sat-info-sub">${epLine}</div>` : ''}
            <div class="sui-sat-info-time">
                <span>${timeRange}</span>
                <div class="sui-sat-progress"><div class="sui-sat-progress-fill" style="width:${pct}%"></div></div>
            </div>
            <p class="sui-sat-info-desc">${esc((now && now.overview) || 'Spontaneous 24/7 broadcast from your Jellyfin library.')}</p>
            <div class="sui-sat-info-actions">
                <button class="sui-sat-btn primary" id="sui-sat-tune-btn" type="button">&#9654; Watch Channel ${ch.number} Full Screen</button>
                <button class="sui-sat-btn" id="sui-sat-mute-guide" type="button">${sat.muted ? 'Unmute Audio' : 'Mute Audio'}</button>
            </div>
        `;

        document.getElementById('sui-sat-tune-btn')?.addEventListener('click', () => {
            resumeAudioContextFromGesture();
            if (sat.tunedChannelId === ch.id) switchToFullscreen();
            else tuneChannel(ch.id, true);
        });
        document.getElementById('sui-sat-mute-guide')?.addEventListener('click', toggleMute);
    }

    // Finds the focused grid button again after a re-render
    function focusedGridCell() {
        const el = document.activeElement;
        const row = el && el.closest && el.closest('[data-sat-row]');
        if (!row) return null;
        const id = CSS.escape(row.dataset.satRow);
        if (el.dataset.startMs) return `[data-sat-prog-ch="${id}"][data-start-ms="${el.dataset.startMs}"]`;
        return el.hasAttribute('data-sat-mcard') ? `[data-sat-mcard="${id}"]` : `[data-sat-select="${id}"]`;
    }

    function renderEpgGrid() {
        const wrap = document.getElementById('sui-sat-grid-wrap');
        if (!wrap || !sat.guideData) return;
        const focused = focusedGridCell();

        const winStart = sat.guideData._winStartMs;
        const winEnd = sat.guideData._winEndMs;
        const winSpan = Math.max(1, winEnd - winStart);
        const nowMs = Date.now();
        const nowPct = Math.min(100, Math.max(0, ((nowMs - winStart) / winSpan) * 100));

        // 30-minute time slot headers
        const slots = [];
        for (let t = winStart; t < winEnd; t += 30 * 60 * 1000) {
            slots.push(fmtTime(t));
        }

        const list = getFilteredChannels();
        wrap.innerHTML = `
            <div class="sui-sat-mobile-cards">
                ${list.length ? list.map(ch => {
                    const isSel = ch.id === sat.selectedChannelId;
                    const isTuned = ch.id === sat.tunedChannelId;
                    const progs = ch.programs || [];
                    // The server sends nowPlaying whenever the channel has any segment in the window
                    const nowProg = ch.nowPlaying;
                    const nextProg = progs.find(p => p._nextStartMs > nowMs);
                    const pct = nowProg && typeof nowProg.progressPct === 'number' ? Math.round(nowProg.progressPct) : 0;
                    const epBits = nowProg && (nowProg.episodeCode || nowProg.episodeTitle)
                        ? `${nowProg.episodeCode ? esc(nowProg.episodeCode) : ''}${nowProg.episodeCode && nowProg.episodeTitle ? ' • ' : ''}${nowProg.episodeTitle ? esc(nowProg.episodeTitle) : ''}`
                        : '';
                    return `
                        <button class="sui-sat-mcard ${isSel ? 'selected' : ''} ${isTuned ? 'tuned' : ''}" data-sat-row="${esc(ch.id)}" data-sat-mcard="${esc(ch.id)}" type="button">
                            <div class="sui-sat-mcard-badge" style="border-color:${esc(ch.badgeColor)}">
                                <span class="sui-sat-mcard-num">${ch.number}</span>
                                <span class="sui-sat-mcard-call" style="color:${esc(ch.badgeColor)}">${esc(ch.callSign)}</span>
                            </div>
                            <div class="sui-sat-mcard-body">
                                <div class="sui-sat-mcard-top">
                                    <span class="sui-sat-mcard-title">${esc(nowProg ? nowProg.title : ch.name)}</span>
                                    <span class="sui-sat-mcard-live">ON AIR</span>
                                </div>
                                ${epBits ? `<div class="sui-sat-mcard-ep">${epBits}</div>` : `<div class="sui-sat-mcard-ep">${esc(ch.name)}</div>`}
                                <div class="sui-sat-mcard-prog">
                                    <div class="sui-sat-progress"><div class="sui-sat-progress-fill" style="width:${pct}%"></div></div>
                                    ${nowProg && nowProg.endUtc ? `<span class="sui-sat-mcard-end">until ${fmtTime(nowProg.endUtc)}</span>` : ''}
                                </div>
                                ${nextProg ? `<div class="sui-sat-mcard-next">Next ${fmtTime(nextProg._nextStartMs)}: ${esc(nextProg.title)}</div>` : ''}
                            </div>
                        </button>
                    `;
                }).join('') : `<div class="sui-sat-mob-empty">No channels match "${esc(sat.searchQuery)}"</div>`}
            </div>
            <div class="sui-sat-grid-inner">
                <div class="sui-sat-time-header">
                    <div class="sui-sat-ch-col-head">CHANNELS (${list.length})</div>
                    <div class="sui-sat-time-slots" style="grid-template-columns:repeat(${slots.length}, 1fr);">
                        ${slots.map(s => `<div class="sui-sat-time-slot">${esc(s)}</div>`).join('')}
                    </div>
                </div>
                <div class="sui-sat-rows">
                    <div class="sui-sat-now-line" style="left:${nowLineLeft(nowPct)};"></div>
                    ${list.map(ch => {
                        const isSel = ch.id === sat.selectedChannelId;
                        const isTuned = ch.id === sat.tunedChannelId;
                        const progs = ch.programs || [];
                        return `
                            <div class="sui-sat-row ${isSel ? 'selected' : ''} ${isTuned ? 'tuned' : ''}" data-sat-row="${esc(ch.id)}">
                                <button class="sui-sat-ch-cell" data-sat-select="${esc(ch.id)}" type="button">
                                    <span class="sui-sat-ch-num">${ch.number}</span>
                                    <span class="sui-sat-ch-call" style="color:${esc(ch.badgeColor)}">${esc(ch.callSign)}</span>
                                    <span class="sui-sat-ch-sub">${esc(ch.name)}</span>
                                </button>
                                <div class="sui-sat-prog-track">
                                    ${progs.map(p => {
                                        const ps = p._startMs;
                                        const pe = p._endMs;
                                        const leftPct = Math.max(0, ((ps - winStart) / winSpan) * 100);
                                        const widthPct = Math.max(0.4, ((pe - ps) / winSpan) * 100);
                                        const isAiring = ps <= nowMs && pe > nowMs;
                                        return `
                                            <button class="sui-sat-prog-cell ${isAiring ? 'airing' : ''}" data-sat-prog-ch="${esc(ch.id)}" data-start-ms="${ps}" data-end-ms="${pe}" style="left:${leftPct.toFixed(2)}%;width:${widthPct.toFixed(2)}%;" title="${esc(p.title)}${p.episodeCode ? ' ' + esc(p.episodeCode) : ''}" type="button">
                                                <span class="sui-sat-prog-title">${esc(p.title)}</span>
                                                ${p.episodeCode ? `<span class="sui-sat-prog-ep">${esc(p.episodeCode)}</span>` : ''}
                                            </button>
                                        `;
                                    }).join('')}
                                </div>
                            </div>
                        `;
                    }).join('')}
                </div>
            </div>
        `;
        if (focused) wrap.querySelector(focused)?.focus({ preventScroll: true });
    }

    // After a channel change by key, Enter must not act on the grid button of the channel before
    function moveGridFocusToSelected() {
        const row = document.activeElement && document.activeElement.closest('[data-sat-row]');
        if (!row || row.dataset.satRow === sat.selectedChannelId) return;
        const id = CSS.escape(sat.selectedChannelId);
        const cell = document.querySelector(row.hasAttribute('data-sat-mcard') ? `[data-sat-mcard="${id}"]` : `[data-sat-select="${id}"]`);
        if (cell) cell.focus({ preventScroll: true });
        else document.activeElement.blur();
    }

    function highlightSelectedRow(scrollIntoView = false) {
        let selectedRow = null;
        document.querySelectorAll('[data-sat-row]').forEach(row => {
            const id = row.dataset.satRow;
            const isSel = id === sat.selectedChannelId;
            row.classList.toggle('selected', isSel);
            row.classList.toggle('tuned', id === sat.tunedChannelId);
            // Every channel has a grid row and a card, and the stylesheet hides one of them
            if (isSel && row.getClientRects().length) selectedRow = row;
        });
        if (scrollIntoView && selectedRow) {
            selectedRow.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
        }
    }

    // Select a channel, show its info right away and tune it. tuneChannel() moves the row highlight
    // (and scrolls it into view) before its first await.
    function selectAndTune(id, goFullscreen) {
        sat.selectedChannelId = id;
        renderInfoPanel();
        tuneChannel(id, goFullscreen);
    }

    function recallLastChannel() {
        if (!sat.previousChannelId || !sat.channels.some(c => c.id === sat.previousChannelId)) return;
        selectAndTune(sat.previousChannelId, sat.mode === 'fullscreen');
    }

    function wireShellEvents() {
        document.getElementById('sui-sat-exit')?.addEventListener('click', close);
        // The full-screen exit button returns to the guide and its small preview
        document.getElementById('sui-sat-fs-exit')?.addEventListener('click', switchToGuide);
        document.getElementById('sui-sat-pip-expand')?.addEventListener('click', switchToFullscreen);
        document.getElementById('sui-sat-fs-guide')?.addEventListener('click', switchToGuide);
        document.getElementById('sui-sat-random')?.addEventListener('click', () => { resumeAudioContextFromGesture(); randomSurf(); });
        document.getElementById('sui-sat-fs-random')?.addEventListener('click', () => { resumeAudioContextFromGesture(); randomSurf(); });
        document.getElementById('sui-sat-last')?.addEventListener('click', () => { resumeAudioContextFromGesture(); recallLastChannel(); });
        document.getElementById('sui-sat-fs-last')?.addEventListener('click', () => { resumeAudioContextFromGesture(); recallLastChannel(); });
        document.getElementById('sui-sat-ch-down')?.addEventListener('click', () => { resumeAudioContextFromGesture(); stepChannel(-1); });
        document.getElementById('sui-sat-ch-up')?.addEventListener('click', () => { resumeAudioContextFromGesture(); stepChannel(1); });
        document.getElementById('sui-sat-fs-mute')?.addEventListener('click', toggleMute);
        document.getElementById('sui-sat-ads-toggle')?.addEventListener('click', toggleCommercials);
        document.getElementById('sui-sat-fs-ads-toggle')?.addEventListener('click', toggleCommercials);
        document.getElementById('sui-sat-mob-ads')?.addEventListener('click', toggleCommercials);
        document.getElementById('sui-sat-cc-toggle')?.addEventListener('click', toggleCaptions);
        document.getElementById('sui-sat-fs-cc-toggle')?.addEventListener('click', toggleCaptions);
        document.getElementById('sui-sat-mob-cc')?.addEventListener('click', toggleCaptions);
        document.getElementById('sui-sat-eq-toggle')?.addEventListener('click', toggleAudioEq);
        document.getElementById('sui-sat-fs-eq-toggle')?.addEventListener('click', toggleAudioEq);
        document.getElementById('sui-sat-mob-eq')?.addEventListener('click', toggleAudioEq);
        document.getElementById('sui-sat-fs-rotate')?.addEventListener('click', (e) => {
            e.stopPropagation();
            sat.iosRotated = !sat.iosRotated;
            const shell = document.getElementById('sui-sat-shell');
            if (shell) shell.classList.toggle('is-ios-rotated', sat.iosRotated);
            e.currentTarget.classList.toggle('eq-on', sat.iosRotated);
        });

        // Mobile channel surfing remote & bottom nav events
        document.getElementById('sui-sat-mob-ch-down')?.addEventListener('click', () => { resumeAudioContextFromGesture(); stepChannel(-1); });
        document.getElementById('sui-sat-mob-ch-up')?.addEventListener('click', () => { resumeAudioContextFromGesture(); stepChannel(1); });
        document.getElementById('sui-sat-mob-now')?.addEventListener('click', switchToFullscreen);
        document.getElementById('sui-sat-mob-exit')?.addEventListener('click', close);
        // EPG grid and mobile cards: renderEpgGrid() replaces the wrap's content, so listen on the wrap itself.
        // A click on the tuned channel's cell (or card) goes fullscreen, any other click selects and tunes; so a
        // double-click does both.
        const gridWrap = document.getElementById('sui-sat-grid-wrap');
        gridWrap?.addEventListener('click', (e) => {
            const btn = e.target.closest('[data-sat-select], [data-sat-prog-ch], [data-sat-mcard]');
            if (!btn) return;
            resumeAudioContextFromGesture();
            if (btn.hasAttribute('data-sat-mcard')) {
                const id = btn.dataset.satMcard;
                if (sat.tunedChannelId === id) {
                    switchToFullscreen();
                } else {
                    selectAndTune(id, false);
                }
                return;
            }
            const id = btn.hasAttribute('data-sat-select') ? btn.dataset.satSelect : btn.dataset.satProgCh;
            if (sat.selectedChannelId === id && sat.tunedChannelId === id) {
                switchToFullscreen();
            } else {
                selectAndTune(id, false);
            }
        });

        document.getElementById('sui-sat-mob-view')?.addEventListener('click', () => {
            sat.mobileView = sat.mobileView === 'grid' ? 'cards' : 'grid';
            syncMobileViewToggle();
        });
        document.getElementById('sui-sat-mob-search')?.addEventListener('input', (e) => {
            sat.searchQuery = e.target.value || '';
            // Rebuild the grid once typing pauses instead of on every keystroke
            clearTimeout(sat.searchTimer);
            sat.searchTimer = setTimeout(() => {
                sat.searchTimer = null;
                renderEpgGrid();
            }, 120);
        });
        document.getElementById('sui-sat-season-jump')?.addEventListener('click', () => {
            const seasonNumber = sat.guideData && sat.guideData.season && sat.guideData.season.channelNumber;
            const seasonal = sat.channels.find(c => c.number === seasonNumber);
            if (seasonal) {
                if (sat.filteredCategory !== 'All' && sat.filteredCategory !== seasonal.category) {
                    sat.filteredCategory = 'All';
                    document.querySelectorAll('[data-sat-cat]').forEach(b => b.classList.toggle('active', b.dataset.satCat === 'All'));
                    renderEpgGrid();
                }
                sat.selectedChannelId = seasonal.id;
                tuneChannel(seasonal.id, false);
            }
        });

        document.querySelectorAll('[data-sat-cat]').forEach(btn => {
            btn.addEventListener('click', () => {
                sat.filteredCategory = btn.dataset.satCat;
                document.querySelectorAll('[data-sat-cat]').forEach(b => b.classList.toggle('active', b === btn));
                renderEpgGrid();
            });
        });

        document.getElementById('sui-sat-unmute-pill')?.addEventListener('click', (e) => {
            e.stopPropagation();
            sat.autoMutedByBrowser = false;
            sat.muted = false;
            const v = document.getElementById('sui-sat-video');
            if (v) {
                v.muted = false;
                if (v.paused) v.play().catch(() => {});
            }
            resumeAudioContextFromGesture();
            syncMuteButtons();
            e.currentTarget.style.display = 'none';
        });

        document.getElementById('sui-sat-osd-nextch')?.addEventListener('click', (e) => {
            e.stopPropagation();
            resumeAudioContextFromGesture();
            stepChannel(1);
        });

        // Some browsers send a click after a swipe; it must not count as a tap on the video
        let swipedAt = 0;
        const isSwipeClick = () => Date.now() - swipedAt < 400;
        const videoBox = document.getElementById('sui-sat-video-box');
        videoBox?.addEventListener('click', (e) => {
            if (isSwipeClick() || e.target.closest('button')) return;
            const v = document.getElementById('sui-sat-video');
            if (v && v.paused && v.style.display !== 'none' && (v.currentSrc || v.src)) {
                resumeAudioContextFromGesture();
                v.play().catch(() => {});
            }
            if (sat.mode === 'guide') {
                switchToFullscreen();
            } else {
                toggleOsd();
            }
        });

        const stage = document.getElementById('sui-sat-stage');
        // Clicking anywhere on the stage outside the OSD banner hides the OSD if visible (or shows it if hidden)
        stage?.addEventListener('click', (e) => {
            if (isSwipeClick() || sat.mode !== 'fullscreen') return;
            if (e.target.closest('#sui-sat-osd') || e.target.closest('#sui-sat-video-box') || e.target.closest('button')) return;
            toggleOsd();
        });
        stage?.addEventListener('mousemove', () => {
            // Mouse moves come in bursts; re-arming the OSD hide timer every 250 ms is enough
            if (sat.mode === 'fullscreen' && FINE_POINTER_QUERY && FINE_POINTER_QUERY.matches && Date.now() - sat.osdPulsedAt >= 250) {
                pulseOsd();
            }
        });

        // Mobile touch swipe channel surfing (left/right or up/down in fullscreen, left/right on the sticky mobile video)
        // Non-passive touchmove prevents iOS Safari / WKWebView pull-to-refresh when swiping down to change channels
        let touchStartX = null;
        let touchStartY = null;
        let touchOnStage = false;
        stage?.addEventListener('touchstart', (e) => {
            if (e.touches.length === 1 && !e.target.closest('button') && !e.target.closest('#sui-sat-osd')) {
                touchStartX = e.touches[0].clientX;
                touchStartY = e.touches[0].clientY;
                touchOnStage = true;
            } else {
                touchOnStage = false;
            }
        }, { passive: true });
        stage?.addEventListener('touchmove', (e) => {
            if (!touchOnStage || e.touches.length !== 1) return;
            if (sat.mode === 'fullscreen' || e.target.closest('#sui-sat-video-box')) {
                if (e.cancelable) e.preventDefault();
            }
        }, { passive: false });
        stage?.addEventListener('touchend', (e) => {
            if (!touchOnStage || touchStartX === null || touchStartY === null) return;
            const dx = e.changedTouches[0].clientX - touchStartX;
            const dy = e.changedTouches[0].clientY - touchStartY;
            touchStartX = null;
            touchStartY = null;
            touchOnStage = false;
            if (Math.abs(dx) > 55 && Math.abs(dx) > Math.abs(dy) * 1.25) {
                swipedAt = Date.now();
                resumeAudioContextFromGesture();
                stepChannel(dx < 0 ? 1 : -1);
            } else if (sat.mode === 'fullscreen' && Math.abs(dy) > 55 && Math.abs(dy) > Math.abs(dx) * 1.25) {
                swipedAt = Date.now();
                resumeAudioContextFromGesture();
                stepChannel(dy < 0 ? 1 : -1);
            }
        }, { passive: true });
        stage?.addEventListener('touchcancel', () => {
            touchStartX = null;
            touchStartY = null;
            touchOnStage = false;
        }, { passive: true });
    }

    // Mode switch, history entry and FLIP animation; switchToFullscreen() also refreshes the OSD
    function enterFullscreenMode() {
        sat.mode = 'fullscreen';
        pushHistory('sat-fs');
        positionStageForMode(true);
    }

    function switchToFullscreen() {
        if (sat.mode === 'fullscreen') return;
        enterFullscreenMode();
        updateOsd(true);
    }

    function switchToGuide(fromHistoryPop = false) {
        if (sat.mode === 'guide') return;
        const isFromPop = fromHistoryPop === true;
        sat.mode = 'guide';
        sat.iosRotated = false;
        const shell = document.getElementById('sui-sat-shell');
        if (shell) shell.classList.remove('is-ios-rotated');
        const rotBtn = document.getElementById('sui-sat-fs-rotate');
        if (rotBtn) rotBtn.classList.remove('eq-on');
        if (!isFromPop && sat.deps && typeof sat.deps.onHistoryPop === 'function') {
            sat.deps.onHistoryPop(1);
        }
        positionStageForMode(true);
        renderInfoPanel();
        highlightSelectedRow();
    }

    function stepChannel(delta) {
        const list = getFilteredChannels();
        if (!list.length) return;
        const curIdx = Math.max(0, list.findIndex(c => c.id === (sat.tunedChannelId || sat.selectedChannelId)));
        const nextCh = list[(curIdx + delta + list.length) % list.length];
        selectAndTune(nextCh.id, sat.mode === 'fullscreen');
    }

    function randomSurf() {
        if (!sat.channels.length) return;
        const others = sat.channels.filter(c => c.id !== sat.tunedChannelId);
        const pool = others.length ? others : sat.channels;
        const pick = pool[Math.floor(Math.random() * pool.length)];
        selectAndTune(pick.id, true);
    }

    function syncMobileViewToggle() {
        const grid = sat.mobileView === 'grid';
        setButtonLabel(document.getElementById('sui-sat-mob-view'), grid ? 'Cards' : 'Grid');
        const wrap = document.getElementById('sui-sat-grid-wrap');
        if (wrap) wrap.classList.toggle('mobile-grid-mode', grid);
    }

    function syncMuteButtons() {
        const fsBtn = document.getElementById('sui-sat-fs-mute');
        if (fsBtn) fsBtn.textContent = sat.muted ? 'Unmute' : 'Mute';
        const gBtn = document.getElementById('sui-sat-mute-guide');
        if (gBtn) gBtn.textContent = sat.muted ? 'Unmute Audio' : 'Mute Audio';
    }

    function syncTunedCardFromTuneData(data) {
        if (!data || !data.channel || !data.current) return;
        const card = document.querySelector(`.sui-sat-mcard[data-sat-mcard="${CSS.escape(data.channel.id)}"]`);
        if (!card) return;
        const cur = data.current;
        const titleEl = card.querySelector('.sui-sat-mcard-title');
        const epEl = card.querySelector('.sui-sat-mcard-ep');
        if (titleEl) titleEl.textContent = cur.title || data.channel.name;
        if (epEl) {
            const epText = [cur.episodeCode, cur.episodeTitle].filter(Boolean).join(' • ');
            epEl.textContent = epText || data.channel.name;
        }
    }

    function syncMobileNowBar() {
        const chEl = document.getElementById('sui-sat-mob-now-ch');
        const titleEl = document.getElementById('sui-sat-mob-now-title');
        const tuned = tunedProgramme();
        if (!chEl || !titleEl || !tuned) return;
        const { ch, cur } = tuned;
        chEl.innerHTML = `<strong style="color:${esc(ch.badgeColor)}">${ch.number} ${esc(ch.callSign)}</strong>${cur.isCommercial ? ' <span class="sui-sat-mob-ad-dot">AD</span>' : ''}`;
        titleEl.textContent = cur.title + (cur.episodeCode ? ` • ${cur.episodeCode}` : '');
        syncTunedCardFromTuneData(sat.tuneData);
    }

    function toggleMute() {
        sat.muted = !sat.muted;
        const v = document.getElementById('sui-sat-video');
        if (v) v.muted = sat.muted;
        if (!sat.muted) resumeAudioContextFromGesture();
        syncMuteButtons();
    }

    function hideOsd() {
        const osd = document.getElementById('sui-sat-osd');
        clearTimeout(sat.osdTimer);
        sat.osdTimer = null;
        sat.osdPulsedAt = 0;
        if (osd) osd.classList.remove('visible');
    }

    function toggleOsd() {
        const osd = document.getElementById('sui-sat-osd');
        if (!osd) return;
        if (osd.classList.contains('visible')) {
            hideOsd();
        } else {
            pulseOsd();
        }
    }

    function pulseOsd() {
        const osd = document.getElementById('sui-sat-osd');
        if (!osd) return;
        sat.osdPulsedAt = Date.now();
        osd.classList.add('visible');
        clearTimeout(sat.osdTimer);
        sat.osdTimer = setTimeout(() => {
            if (sat.volumeHeld) pulseOsd(); // the volume knob is held still
            else osd.classList.remove('visible');
        }, 4600);
    }

    function showDigitHud(text) {
        const hud = document.getElementById('sui-sat-digit-hud');
        if (!hud) return;
        hud.textContent = text;
        hud.classList.add('visible');
        clearTimeout(sat.digitHudTimer);
        sat.digitHudTimer = setTimeout(() => hud.classList.remove('visible'), 1600);
    }

    function triggerTuneFlash(channelLabel) {
        const flash = document.getElementById('sui-sat-flash');
        if (flash) {
            flash.classList.remove('active');
            void flash.offsetWidth;
            flash.classList.add('active');
        }
        if (channelLabel) showDigitHud(channelLabel);
    }

    function cancelActiveTranscode() {
        const psid = sat.activePlaySessionId;
        const devId = sat.activeDeviceId;
        sat.activePlaySessionId = null;
        sat.activeDeviceId = null;
        if (!psid || !sat.deps || !sat.deps.apiFetch) return;
        const q = `PlaySessionId=${encodeURIComponent(psid)}${devId ? `&DeviceId=${encodeURIComponent(devId)}` : ''}`;
        sat.deps.apiFetch(`/Videos/ActiveEncodings?${q}`, { method: 'DELETE' }).catch(() => {});
    }

    function ensureHlsLib() {
        if (window.Hls) return Promise.resolve(window.Hls);
        if (sat.hlsLoadPromise) return sat.hlsLoadPromise;
        sat.hlsLoading = true;
        sat.hlsLoadPromise = new Promise((resolve) => {
            const base = (sat.deps && sat.deps.getServerBase) ? sat.deps.getServerBase() : '';
            const s = document.createElement('script');
            s.src = `${base}/StreamUI/assets/hls.light.min.js`;
            s.async = true;
            const done = () => {
                sat.hlsLoading = false;
                resolve(window.Hls || null);
            };
            s.onload = done;
            s.onerror = done;
            document.head.appendChild(s);
            setTimeout(done, 4000);
        });
        return sat.hlsLoadPromise;
    }

    function supportsHevc10Mse() {
        try {
            if (typeof MediaSource === 'undefined' || !MediaSource.isTypeSupported) return false;
            return MediaSource.isTypeSupported('video/mp4; codecs="hvc1.1.6.L93.B0"')
                && MediaSource.isTypeSupported('video/mp4; codecs="hvc1.2.4.L123.B0"');
        } catch {
            return false;
        }
    }

    function stopActiveVideo(clearSrc = true) {
        clearTimeout(sat.stallTimer);
        sat.stallTimer = null;
        sat.playingSince = 0;
        sat.switchToken++;
        if (sat.hlsInstance) {
            try { sat.hlsInstance.destroy(); } catch { /* ignore */ }
            sat.hlsInstance = null;
        }
        const v = document.getElementById('sui-sat-video');
        if (v) {
            v.onloadedmetadata = null;
            v.onloadeddata = null;
            v.oncanplay = null;
            v.onplaying = null;
            v.ontimeupdate = null;
            v.onended = null;
            v.onerror = null;
            v.muted = true;
            v.pause();
            if (clearSrc) {
                v.removeAttribute('src');
                v.load();
            }
        }
    }

    // ----------------------------------------------------------------------
    // Live Broadcast Tuning (Real-Time Mid-Episode Seek + Commercial Breaks)
    // ----------------------------------------------------------------------
    async function tuneChannel(channelId, goFullscreen = false, options = {}) {
        if (!sat.open) return;
        const silentSegment = !!options.silentSegment;
        clearTimeout(sat.segmentTimer);
        clearTimeout(sat.fadeOutTimer);
        clearTimeout(sat.retryTimer);
        if (!silentSegment) {
            sat.tuneFailures = 0;
            sat.sharedRetriedFor = null;
            sat.sharedFailedFor = null;
            clearBumper();
        }
        // Immediately wipe previous channel's captions so stale cues never linger on channel flip
        clearCaptions();

        // Cancel any previous in-flight tune request so rapid channel surfing never races
        if (sat.tuneAbort) {
            sat.tuneAbort.abort();
            sat.tuneAbort = null;
        }
        const controller = new AbortController();
        sat.tuneAbort = controller;

        const videoBox = document.getElementById('sui-sat-video-box');
        if (videoBox && !silentSegment) videoBox.classList.add('switching');

        if (goFullscreen && sat.mode !== 'fullscreen') enterFullscreenMode();

        if (sat.tunedChannelId && sat.tunedChannelId !== channelId) {
            sat.previousChannelId = sat.tunedChannelId;
        }
        sat.tunedChannelId = channelId;
        sat.selectedChannelId = channelId;
        highlightSelectedRow(!silentSegment);
        if (!silentSegment) moveGridFocusToSelected();

        // Flash the target channel badge & OSD at once, only on explicit channel flips (never on automatic ad transitions)
        const quickCh = sat.channels.find(c => c.id === channelId);
        if (quickCh && !silentSegment) {
            triggerTuneFlash(`${quickCh.number}  ${quickCh.callSign}`);
        }

        let timeout = null;
        try {
            if (sat.hlsLoading) {
                // Only while open() is still loading hls.js: the tune then plays exactly as it did when open()
                // waited for hls.js before rendering the guide
                await sat.hlsLoadPromise;
                if (sat.tuneAbort !== controller) return;
            }
            let data = null;
            // Use the prefetched next-channel tune when it is under 8 s old: no tune request for that channel surf
            if (sat.prefetchedTune
                && sat.prefetchedTune.channelId === channelId
                && sat.prefetchedTune.commercials === sat.commercialsEnabled
                && (Date.now() - sat.prefetchedTune.data._receivedMs) < 8000) {
                const pf = sat.prefetchedTune.data;
                sat.prefetchedTune = null;
                if (advanceTuneToNow(pf) && pf.current.remainingSec > 3) data = pf;
            }
            if (!data) {
                timeout = setTimeout(() => controller.abort(), TUNE_TIMEOUT_MS);
                data = await sat.deps.apiFetch(tuneUrl(channelId), { signal: controller.signal, cache: 'no-store' });
                if (data) data._receivedMs = Date.now();
            }
            if (sat.tuneAbort !== controller) return;
            if (!data || !data.channel || !data.current) throw new Error('Empty tune response');
            sat.tuneData = data;

            // Video first: start the new stream before updating the OSD, badges, captions and guide
            applyTunedBroadcast(data);

            requestAnimationFrame(() => {
                if (sat.tuneData !== data) return;
                updateOsd(!silentSegment);
                syncMobileNowBar();
                syncNowLineAndAiring();
                renderInfoPanel();
                syncGuideIfTuneMismatched(data);
            });

            const nextMs = Math.max(1500, Math.ceil((data.current.remainingSec || 30) * 1000) + 250);
            // Smooth 2012-2016 broadcast fade-to-black + audio dip only when entering or leaving a commercial break
            // (never fade out in the middle of back-to-back commercials)
            const isBreakBoundary = (!!data.current.isCommercial) !== (!!data.nextIsCommercial);
            if (isBreakBoundary && nextMs > 1800) {
                sat.fadeOutTimer = setTimeout(() => {
                    if (sat.open && sat.tunedChannelId === channelId) {
                        triggerBroadcastFadeOut(data.current.isCommercial ? 0.42 : 0.62);
                    }
                }, nextMs - 680);
            }
            sat.segmentTimer = setTimeout(() => {
                if (sat.open && sat.tunedChannelId === channelId) {
                    tuneChannel(channelId, sat.mode === 'fullscreen', { silentSegment: true });
                }
            }, nextMs);
        } catch (err) {
            // Unless a newer tune or close() took over
            if (sat.tuneAbort === controller) onTuneFailed(channelId, err);
        } finally {
            clearTimeout(timeout);
        }
    }

    // A tune response describes the moment it was received. This moves it on to now, so that playback which starts later
    // starts at the live position. Returns false when the segment is over by now.
    function advanceTuneToNow(data) {
        const nowMs = Date.now();
        const elapsedSec = Math.max(0, (nowMs - data._receivedMs) / 1000);
        const cur = data.current;
        const pb = cur.playback;
        data._receivedMs = nowMs;
        cur.remainingSec = (cur.remainingSec || 30) - elapsedSec;
        if (pb) {
            pb.offsetSec = (pb.offsetSec || 0) + elapsedSec;
            pb.offsetTicks = Math.round(pb.offsetSec * 10000000);
        }
        return cur.remainingSec > 0;
    }

    // Starts the current tune's playback again, after the caller has ruled out what failed
    function replayTune() {
        if (advanceTuneToNow(sat.tuneData)) applyTunedBroadcast(sat.tuneData);
        else tuneChannel(sat.tunedChannelId, sat.mode === 'fullscreen', { silentSegment: true });
    }

    // Tunes again instead of replaying: the answer also tells when the programme, or Live TV itself, has ended
    function onSharedStreamFailed() {
        const key = segmentKey(sat.tuneData);
        const playedWell = sat.playingSince > 0 && Date.now() - sat.playingSince >= PLAYED_WELL_MS;
        // A stream that was fine until now gets a second chance: the network or the server was gone for a moment
        if (playedWell && sat.sharedRetriedFor !== key) sat.sharedRetriedFor = key;
        else sat.sharedFailedFor = key;
        stopActiveVideo(false);
        tuneChannel(sat.tunedChannelId, sat.mode === 'fullscreen', { silentSegment: true });
    }

    async function onTuneFailed(channelId, err) {
        const attempt = sat.tuneAbort;
        sat.tuneData = null;
        retryTuneLater(channelId);
        if (httpStatus(err) !== 404) return;
        // Live TV was turned off, or the channel is not in the lineup any more; the guide knows
        await refreshGuideAndRender();
        if (sat.tuneAbort !== attempt || !sat.channels.length) return;
        if (!sat.channels.some(c => c.id === channelId)) tuneChannel(sat.channels[0].id, sat.mode === 'fullscreen');
    }

    // Nothing could be played. Stops what is left of the last channel, says so, and tries again by itself a few times.
    function retryTuneLater(channelId) {
        stopActiveVideo();
        cancelActiveTranscode();
        clearCaptions();
        const delay = RETRY_DELAYS_MS[sat.tuneFailures++];
        showChannelProblem(channelId, delay === undefined);
        if (delay === undefined) return;
        sat.retryTimer = setTimeout(() => {
            tuneChannel(channelId, sat.mode === 'fullscreen', { silentSegment: true });
        }, delay);
    }

    function showChannelProblem(channelId, gaveUp) {
        const bumper = document.getElementById('sui-sat-bumper');
        const ch = sat.channels.find(c => c.id === channelId);
        if (!bumper || !ch) return;
        document.getElementById('sui-sat-video').style.display = 'none';
        document.getElementById('sui-sat-ad-pill').style.display = 'none';
        bumper.innerHTML = `
            <div class="sui-sat-bumper-card sui-sat-problem" role="${gaveUp ? 'alert' : 'status'}">
                <div class="sui-sat-bumper-kicker">CH ${ch.number} &bull; ${esc(ch.callSign)}</div>
                <div class="sui-sat-problem-title">${gaveUp ? 'This channel is not available right now.' : 'Reconnecting...'}</div>
                ${gaveUp ? '<button class="sui-sat-btn primary" id="sui-sat-problem-retry" type="button">Try Again</button>' : ''}
            </div>
        `;
        bumper.classList.add('active');
        document.getElementById('sui-sat-video-box').classList.remove('switching');
        document.getElementById('sui-sat-problem-retry')?.addEventListener('click', () => {
            resumeAudioContextFromGesture();
            tuneChannel(channelId, sat.mode === 'fullscreen');
        });
        syncChannelLabels(ch);
        syncMobileNowBar();
        updateOsd(false);
        renderInfoPanel();
    }

    function clearBumper() {
        const bumper = document.getElementById('sui-sat-bumper');
        if (!bumper) return;
        bumper.classList.remove('active');
        bumper.innerHTML = '';
    }

    // The channel's name in the corner of the picture and under the small preview
    function syncChannelLabels(ch) {
        const bug = document.getElementById('sui-sat-bug');
        const pipCh = document.getElementById('sui-sat-pip-ch');
        if (bug) bug.innerHTML = `<span style="color:${esc(ch.badgeColor)}">${esc(ch.callSign)}</span> <span class="sui-sat-bug-hd">HD</span>`;
        if (pipCh) pipCh.textContent = `${ch.number} ${ch.callSign}`;
    }

    function syncGuideIfTuneMismatched(tuneData) {
        if (!tuneData || !tuneData.channel || !tuneData.current || !sat.channels.length) return;
        const cur = tuneData.current;
        if (cur.isCommercial) return;
        const cachedCh = sat.channels.find(c => c.id === tuneData.channel.id);
        if (!cachedCh) return;
        const nowMs = Date.now();
        const cachedNow = (cachedCh.programs || []).find(p => {
            return p._startMs <= nowMs && p._endMs > nowMs;
        }) || cachedCh.nowPlaying;

        const titleMismatch = !cachedNow
            || (cachedNow.title || '') !== (cur.title || '')
            || (cachedNow.episodeCode || '') !== (cur.episodeCode || '');

        if (titleMismatch && (Date.now() - sat.lastMismatchSyncAt) > 5000) {
            sat.lastMismatchSyncAt = Date.now();
            refreshGuideAndRender();
        }
    }

    function renderStationBumperCard(data) {
        const base = sat.deps.getServerBase();
        const video = document.getElementById('sui-sat-video');
        const bumper = document.getElementById('sui-sat-bumper');
        if (!bumper || !data || !data.current) return;
        const cur = data.current;
        const pb = cur.playback || {};
        stopActiveVideo(true);
        if (video) video.style.display = 'none';
        const endMs = Date.now() + Math.max(3000, (cur.remainingSec || 12) * 1000);
        const bgImg = pb.promoItemId
            ? `${base}/Items/${pb.promoItemId}/Images/Backdrop/0?maxWidth=1280&quality=85`
            : '';
        const upNextTitle = data.upNext ? `${data.upNext.title}${data.upNext.episodeCode ? ' (' + data.upNext.episodeCode + ')' : ''}` : data.channel.name;

        bumper.innerHTML = `
            <div class="sui-sat-bumper-bg" style="${bgImg ? `background-image:url('${esc(bgImg)}')` : ''}"></div>
            <div class="sui-sat-bumper-card">
                <div class="sui-sat-bumper-kicker">YOU'RE WATCHING &bull; CH ${data.channel.number}</div>
                <div class="sui-sat-bumper-call" style="color:${esc(data.channel.badgeColor)}">${esc(data.channel.callSign)} HD</div>
                <div class="sui-sat-bumper-sub">${esc(data.channel.name)}</div>
                <div class="sui-sat-bumper-next">
                    <span>COMING UP NEXT</span>
                    <strong>${esc(upNextTitle)}</strong>
                </div>
                <div class="sui-sat-bumper-timer">
                    Returns in <strong id="sui-sat-bumper-countdown" data-end-ms="${endMs}">${fmtCountdown(cur.remainingSec || 10)}</strong>
                </div>
            </div>
        `;
        bumper.classList.add('active');
        document.getElementById('sui-sat-video-box')?.classList.remove('switching');
        sat.tuneFailures = 0;
    }

    function attachSharedHlsStream(video, sharedUrl) {
        sat.usingServerEq = true;
        applyAudioEqMode();
        if (IS_IOS) {
            video.src = sharedUrl;
            attachSeekAndPlay(video, 0, false, { sharedStream: true });
            return true;
        }
        if (window.Hls && window.Hls.isSupported()) {
            attachSeekAndPlay(video, 0, false, { skipLoad: true, sharedStream: true });
            startHls(video, sharedUrl, { startPosition: -1, liveSyncDurationCount: 3, liveMaxLatencyDurationCount: 6 }, onSharedStreamFailed);
            return true;
        }
        return false;
    }

    // hls.js playback for the shared stream and the per-viewer live.m3u8. startConfig holds the options that
    // differ between the two; onFatal runs on an unrecoverable error (one media-error recovery is tried first).
    function startHls(video, url, startConfig, onFatal) {
        const hls = new window.Hls({
            enableWorker: true,
            lowLatencyMode: false,
            ...startConfig,
            maxBufferLength: 18,
            maxMaxBufferLength: 30,
            backBufferLength: 8,
            manifestLoadingTimeOut: 12000,
            fragLoadingTimeOut: 15000,
            startFragPrefetch: true
        });
        sat.hlsInstance = hls;
        let mediaRecovered = false;
        hls.on(window.Hls.Events.MEDIA_ATTACHED, () => {
            if (sat.open && sat.hlsInstance === hls) {
                hls.loadSource(url);
            }
        });
        hls.on(window.Hls.Events.ERROR, (_evt, errData) => {
            if (!errData || !errData.fatal || !sat.open || sat.hlsInstance !== hls || isChangingChannel()) return;
            if (errData.type === window.Hls.ErrorTypes.MEDIA_ERROR && !mediaRecovered) {
                mediaRecovered = true;
                try { hls.recoverMediaError(); return; } catch { /* fall through */ }
            }
            onFatal();
        });
        hls.attachMedia(video);
    }

    // Hand-built Jellyfin transcode URL for the per-viewer paths (iOS live.m3u8, hls.js live.m3u8, stream.mp4).
    // Also records the play session so cancelActiveTranscode() can stop it later.
    function buildTranscodeUrl(base, file, pb, o) {
        const psid = `nftv_${Date.now().toString(36)}_${Math.random().toString(36).slice(2, 7)}`;
        sat.activePlaySessionId = psid;
        sat.activeDeviceId = o.deviceId;
        const params = new URLSearchParams({
            DeviceId: o.deviceId,
            VideoCodec: o.videoCodec,
            AudioCodec: 'aac',
            AudioBitrate: '192000',
            // WAN-friendly bitrate caps: 5 Mbps, or 2.5 Mbps for heavy files the server flags with needsBitrateCap
            VideoBitrate: pb.needsBitrateCap ? '2500000' : '5000000',
            MaxWidth: '1920',
            TranscodingMaxAudioChannels: '2'
        });
        if (o.hls) {
            params.set('SegmentContainer', 'mp4');
            params.set('SegmentLength', '1');
            params.set('MinSegments', '1');
        }
        params.set('EnableAutoStreamCopy', 'true');
        params.set('AllowVideoStreamCopy', o.allowVideoCopy ? 'true' : 'false');
        params.set('AllowAudioStreamCopy', 'true');
        if (o.hls) params.set('BreakOnNonKeyFrames', 'true');
        params.set('StartTimeTicks', String(pb.offsetTicks || 0));
        params.set('PlaySessionId', psid);
        params.set('ApiKey', o.token);
        if (pb.mediaSourceId) params.set('MediaSourceId', pb.mediaSourceId);
        if (typeof pb.audioStreamIndex === 'number') {
            params.set('AudioStreamIndex', String(pb.audioStreamIndex));
        }
        if (o.burnInSub) {
            params.set('SubtitleStreamIndex', String(o.burnInSub.index));
            params.set('SubtitleMethod', 'Encode');
        }
        return `${base}/Videos/${pb.itemId}/${file}?${params.toString()}`;
    }

    function scheduleCaptionLoad(data, usedDirectPlay) {
        setTimeout(() => {
            if (sat.open && sat.tuneData === data) {
                loadCaptionsForCurrentTune(data, usedDirectPlay);
            }
        }, 120);
    }

    function applyTunedBroadcast(data) {
        const video = document.getElementById('sui-sat-video');
        const adPill = document.getElementById('sui-sat-ad-pill');
        if (!video) return;

        const base = sat.deps.getServerBase();
        const token = sat.deps.getToken();
        const cur = data.current;
        const pb = cur.playback || {};
        const shared = sharedStreamOf(data);

        syncChannelLabels(data.channel);

        // Hide & pause the previous segment's video frame at once and stop any stale Jellyfin FFmpeg transcode
        // (keep src intact until reassigned so iOS Safari never flashes the empty-video white/black play button)
        const videoBox = document.getElementById('sui-sat-video-box');
        if (videoBox) videoBox.classList.add('switching');
        stopActiveVideo(false);
        cancelActiveTranscode();

        // Case 1: Commercial / Promo Break
        if (cur.isCommercial) {
            clearCaptions();
            if (adPill) {
                adPill.style.display = 'inline-flex';
                const kindTag = pb.kind === 'file' ? 'AD BREAK' : (pb.kind === 'trailer' ? 'PROMO' : 'BREAK');
                const hostMatch = (cur.title || '').split('•')[1];
                const watchingShow = (hostMatch && hostMatch.trim()) || (data.upNext && data.upNext.title) || '';
                adPill.innerHTML = watchingShow
                    ? `<span class="sui-sat-ad-pill-tag">${esc(kindTag)}</span><span class="sui-sat-ad-pill-show">Currently Watching: ${esc(watchingShow)}</span>`
                    : `<span class="sui-sat-ad-pill-tag">${esc(kindTag)}</span>`;
            }

            if ((pb.kind === 'file' || pb.kind === 'trailer') && !pb._commercialFailed) {
                clearBumper();
                video.style.display = 'block';
                video.muted = sat.muted;
                ensureAudioEq(video);

                // Route commercials through the shared broadcast-EQ HLS stream when Vol EQ is on, so they match show loudness on every device
                if (shared) {
                    resetAudioAgcForNewChannel();
                    if (attachSharedHlsStream(video, `${base}${shared.url}`)) {
                        return;
                    }
                }

                sat.usingServerEq = false;
                applyAudioEqMode();
                resetAudioAgcForNewChannel();
                if (pb.kind === 'file' && typeof pb.commercialIndex === 'number' && pb.commercialIndex >= 0) {
                    video.src = `${base}/StreamUI/tv/commercial/${pb.commercialIndex}?exp=${encodeURIComponent(pb.commercialExp || 0)}&sig=${encodeURIComponent(pb.commercialSig || '')}`;
                    attachSeekAndPlay(video, pb.offsetSec || 0, true);
                    return;
                }
                if (pb.kind === 'trailer' && pb.trailerItemId) {
                    video.src = `${base}/Videos/${pb.trailerItemId}/stream?static=true&ApiKey=${encodeURIComponent(token)}`;
                    attachSeekAndPlay(video, pb.offsetSec || 0, true);
                    return;
                }
            }

            // Built-in 2012 Cable Station Bumper Card (when no local commercial files configured or codec unsupported)
            sat.usingServerEq = false;
            renderStationBumperCard(data);
            return;
        }

        // Case 2: Live Show / Movie Broadcast (Exact Mid-Episode Offset)
        if (adPill) adPill.style.display = 'none';
        if (!pb.itemId) {
            // The title was removed from the library after the schedule was made: show the station card until it is over
            sat.usingServerEq = false;
            renderStationBumperCard(data);
            return;
        }
        clearBumper();
        video.style.display = 'block';
        video.muted = sat.muted;
        ensureAudioEq(video);

        const prefSub = pickPreferredSubtitle(pb);
        const burnInSubs = !!(sat.captionsEnabled && prefSub && (!prefSub.isText || sat.burnInFallbackItemId === pb.itemId));
        const ios = IS_IOS;

        // Shared on-demand per-channel HLS stream with server-side broadcast audio EQ:
        // Used on all devices (iOS, Android, tablets, desktop) when Vol EQ is on and no subtitle burn-in is needed.
        // Later viewers on the same channel join the stream that is already running, and iOS gets the same loudness EQ.
        if (shared && !burnInSubs) {
            sat.captionDirectPlay = false;
            resetAudioAgcForNewChannel();
            if (attachSharedHlsStream(video, `${base}${shared.url}`)) {
                scheduleCaptionLoad(data, false);
                return;
            }
        }

        // Fallback / Vol EQ off / burn-in subtitles path: Jellyfin per-viewer Direct Play, live.m3u8 or stream.mp4
        sat.usingServerEq = false;
        applyAudioEqMode();
        resetAudioAgcForNewChannel();

        const canDirect = ios ? !!(pb.iosDirectPlay) : !!(pb.directPlay);
        const useDirectPlay = !!(canDirect && !burnInSubs);
        // Direct Play (.mp4) reports absolute episode video.currentTime (0..duration);
        // live.m3u8 (iOS + hls.js Desktop/Android) and stream.mp4 both start FFmpeg directly at StartTimeTicks (relative timeline from 0).
        const usesAbsoluteTimeline = useDirectPlay;
        sat.captionDirectPlay = usesAbsoluteTimeline;
        sat.captionBaseOffsetSec = Number(pb.offsetSec || 0);
        const burnInSub = burnInSubs ? prefSub : null;

        if (useDirectPlay) {
            video.src = `${base}/Videos/${pb.itemId}/stream?static=true&ApiKey=${encodeURIComponent(token)}`;
            attachSeekAndPlay(video, pb.offsetSec || 0, true);
        } else if (ios) {
            // iOS AVPlayer: live.m3u8 with StartTimeTicks starts one FFmpeg directly at the live offset (segment 0 is the live position).
            // For 'hev1' HEVC MP4s, 10-bit H.264, DV Profile 7, or post-break resumes, force clean VAAPI H.264
            // transcode so Apple AVPlayer never silently stalls on missing hvcC global headers
            const forceH264 = !!(pb.iosNeedsTranscode || pb._iosForceH264);
            video.src = buildTranscodeUrl(base, 'live.m3u8', pb, {
                deviceId: 'sui_sat_ios',
                videoCodec: forceH264 ? 'h264' : 'hevc,h264',
                hls: true,
                allowVideoCopy: !(cur.isResumeAfterBreak || burnInSubs || forceH264),
                burnInSub,
                token
            });
            attachSeekAndPlay(video, 0, false, { iosHlsRemux: !forceH264 });
        } else if (window.Hls && window.Hls.isSupported() && !pb._forceMp4) {
            // Laptop / Desktop / Android: 1-second live.m3u8 segments via the self-hosted hls.js (starts in ~1 s instead of waiting
            // for 5 s MP4 fragments), HEVC stream copy when the browser supports 10-bit HEVC in MSE, and an 18 s forward buffer.
            const useHevc = supportsHevc10Mse() && !pb._forceH264;
            const hlsUrl = buildTranscodeUrl(base, 'live.m3u8', pb, {
                deviceId: 'sui_sat_web',
                videoCodec: useHevc ? 'hevc,h264' : 'h264',
                hls: true,
                allowVideoCopy: !(cur.isResumeAfterBreak || burnInSubs),
                burnInSub,
                token
            });
            attachSeekAndPlay(video, 0, false, { skipLoad: true });
            startHls(video, hlsUrl, { startPosition: 0 }, () => {
                if (useHevc && !pb._forceH264) {
                    pb._forceH264 = true;
                } else {
                    pb._forceMp4 = true;
                }
                replayTune();
            });
        } else {
            // Fallback: stream.mp4 at exact StartTimeTicks (used only if hls.js is unavailable or hits a fatal error)
            video.src = buildTranscodeUrl(base, 'stream.mp4', pb, {
                deviceId: 'sui_sat_web',
                videoCodec: 'h264',
                hls: false,
                allowVideoCopy: !(cur.isResumeAfterBreak || burnInSubs),
                burnInSub,
                token
            });
            attachSeekAndPlay(video, 0, false);
        }
        scheduleCaptionLoad(data, usesAbsoluteTimeline);
    }

    function attachSeekAndPlay(video, offsetSec, shouldSeek, opts = {}) {
        const skipLoad = !!opts.skipLoad;
        const iosHlsRemux = !!opts.iosHlsRemux;
        const isSharedStream = !!opts.sharedStream;
        const myToken = ++sat.switchToken;
        const videoBox = document.getElementById('sui-sat-video-box');
        let seekApplied = false;
        let switched = false;
        let autoplayBlocked = false;

        const isCurrent = () => sat.open && myToken === sat.switchToken;

        const applyTargetSeek = () => {
            if (!shouldSeek || seekApplied || offsetSec <= 0.5) return;
            if (isFinite(video.duration) && video.duration > 2) {
                const target = Math.min(offsetSec, Math.max(0, video.duration - 1));
                const cur = video.currentTime || 0;
                if (Math.abs(cur - target) > 2.0) {
                    try { video.currentTime = target; } catch { /* ignore */ }
                }
                if (Math.abs((video.currentTime || 0) - target) <= 3.5) {
                    seekApplied = true;
                }
            }
        };

        const finishSwitch = () => {
            if (!isCurrent()) return;
            if (switched) return;
            switched = true;
            sat.playingSince = Date.now();
            clearTimeout(sat.stallTimer);
            sat.stallTimer = null;
            if (videoBox) videoBox.classList.remove('switching');
            triggerBroadcastFadeIn(0.48);
            scheduleNextChannelPrefetch();
        };

        const attemptPlay = () => {
            if (!isCurrent()) return;
            video.muted = sat.muted;
            if (!sat.muted) resumeIfSuspended(sat.audioGraph && sat.audioGraph.ctx);
            video.play().then(() => {
                if (!isCurrent()) return;
                const pill = document.getElementById('sui-sat-unmute-pill');
                if (pill && !sat.muted) pill.style.display = 'none';
                if (video.readyState >= 2) finishSwitch();
            }).catch((err) => {
                if (!isCurrent()) return;
                // Only auto-mute if browser genuinely blocked unmuted autoplay (never on AbortError)
                if (err && err.name === 'NotAllowedError') {
                    const pill = document.getElementById('sui-sat-unmute-pill');
                    if (!video.muted) {
                        sat.muted = true;
                        sat.autoMutedByBrowser = true;
                        video.muted = true;
                        syncMuteButtons();
                        if (pill) showUnmutePill(pill, PILL_TAP_FOR_SOUND);
                        video.play().then(() => {
                            if (isCurrent() && video.readyState >= 2) finishSwitch();
                        }).catch(() => {
                            // Even muted autoplay blocked (e.g. iOS Low Power Mode): show tap-to-play pill cleanly
                            if (!isCurrent()) return;
                            autoplayBlocked = true;
                            if (pill) showUnmutePill(pill, PILL_TAP_TO_PLAY);
                        });
                    } else {
                        autoplayBlocked = true;
                        if (pill) showUnmutePill(pill, PILL_TAP_TO_PLAY);
                    }
                }
            });
        };

        const onLoaded = () => {
            if (!isCurrent()) return;
            applyTargetSeek();
            // Suppress any built-in browser/container textTracks so only our custom synced overlay renders
            for (let i = 0; i < video.textTracks.length; i++) {
                video.textTracks[i].mode = 'disabled';
            }
            renderCaptionCueForTime();
            attemptPlay();
        };

        video.onloadedmetadata = onLoaded;
        video.onloadeddata = () => {
            if (!isCurrent()) return;
            applyTargetSeek();
            if (!video.paused && video.readyState >= 2) finishSwitch();
        };
        video.oncanplay = () => {
            if (!isCurrent()) return;
            applyTargetSeek();
            if (video.paused) attemptPlay();
            else if (video.readyState >= 2) finishSwitch();
        };
        video.ontimeupdate = () => {
            if (!isCurrent()) return;
            if (!video.paused && video.readyState >= 2) finishSwitch();
            if (sat.tuneFailures && sat.playingSince && Date.now() - sat.playingSince >= PLAYED_WELL_MS) sat.tuneFailures = 0;
            renderCaptionCueForTime();
        };
        video.onplaying = () => {
            if (!isCurrent()) return;
            applyTargetSeek();
            renderCaptionCueForTime();
            resumeIfSuspended(sat.audioGraph && sat.audioGraph.ctx);
            finishSwitch();
        };
        // Seamless auto-advance when a commercial or act finishes — wait past exact endUtc so we never re-tune the finishing clip
        video.onended = () => {
            if (!isCurrent() || !sat.tunedChannelId) return;
            clearTimeout(sat.segmentTimer);
            const chId = sat.tunedChannelId;
            const endIso = sat.tuneData && sat.tuneData.current && sat.tuneData.current.endUtc;
            const endMs = endIso ? new Date(endIso).getTime() : 0;
            const waitMs = endMs > 0 ? Math.max(150, Math.min(2500, endMs - Date.now() + 200)) : 200;
            sat.segmentTimer = setTimeout(() => {
                if (sat.open && sat.tunedChannelId === chId) {
                    tuneChannel(chId, sat.mode === 'fullscreen', { silentSegment: true });
                }
            }, waitMs);
        };
        // Rules out what failed and plays the rest, until nothing is left to try
        video.onerror = () => {
            if (!isCurrent() || isChangingChannel()) return;
            const { cur, pb } = currentSegment();
            if (isSharedStream) {
                onSharedStreamFailed();
                return;
            }
            // hls.js recovers from the errors of its streams itself, or reports them to startHls()
            if (skipLoad || !pb) return;
            if (cur.isCommercial) {
                pb._commercialFailed = true;
            } else if (IS_IOS && pb.iosDirectPlay) {
                pb.iosDirectPlay = false;
            } else if (IS_IOS && !pb.iosNeedsTranscode && !pb._iosForceH264) {
                pb._iosForceH264 = true;
            } else if (!IS_IOS && pb.directPlay) {
                pb.directPlay = false;
            } else {
                retryTuneLater(sat.tunedChannelId);
                return;
            }
            replayTune();
        };

        // Silent-stall watchdog for the shared stream (any platform) and the iOS HLS remux: falls back if playback stalls
        // without firing onerror
        clearTimeout(sat.stallTimer);
        sat.stallTimer = null;
        if (isSharedStream || iosHlsRemux) {
            sat.stallTimer = setTimeout(() => {
                // A stream that waits for a tap is fine
                if (!isCurrent() || switched || autoplayBlocked || isChangingChannel()) return;
                if (video.readyState >= 2 && !(video.currentTime === 0 && video.paused)) return;
                if (isSharedStream) {
                    onSharedStreamFailed();
                } else {
                    sat.tuneData.current.playback._iosForceH264 = true;
                    replayTune();
                }
            }, isSharedStream ? 7000 : 4500);
        }

        if (!skipLoad) {
            video.load();
            // On iOS Safari, invoking play() immediately after load() keeps the media element actively loading HLS
            // instead of stalling at HAVE_NOTHING waiting for loadedmetadata
            if (IS_IOS) {
                attemptPlay();
            }
        }
    }

    function scheduleNextChannelPrefetch() {
        clearTimeout(sat.prefetchTimer);
        const session = sat.session;
        sat.prefetchTimer = setTimeout(async () => {
            if (!sat.open || !sat.tunedChannelId) return;
            const list = getFilteredChannels();
            if (list.length < 2) return;
            const idx = list.findIndex(c => c.id === sat.tunedChannelId);
            if (idx < 0) return;
            const nextCh = list[(idx + 1) % list.length];
            if (!nextCh || nextCh.id === sat.tunedChannelId) return;
            try {
                const commercials = sat.commercialsEnabled;
                const data = await sat.deps.apiFetch(tuneUrl(nextCh.id), { cache: 'no-store' });
                if (session === sat.session && data && data.current) {
                    data._receivedMs = Date.now();
                    sat.prefetchedTune = { channelId: nextCh.id, commercials, data };
                }
            } catch { /* silent prefetch */ }
        }, 2500);
    }

    function updateOsd(shouldPulse = true) {
        const info = document.getElementById('sui-sat-osd-info');
        const tuned = tunedProgramme();
        if (!info || !tuned) return;
        const { ch, cur, up } = tuned;
        const epSub = (cur.episodeCode || cur.episodeTitle)
            ? `${cur.episodeCode ? esc(cur.episodeCode) + ' &bull; ' : ''}${esc(cur.episodeTitle || '')}`
            : '';

        info.innerHTML = `
            <div class="sui-sat-osd-ch-badge" style="border-color:${esc(ch.badgeColor)}">
                <div class="sui-sat-osd-num">${ch.number}</div>
                <div class="sui-sat-osd-call" style="color:${esc(ch.badgeColor)}">${esc(ch.callSign)}</div>
            </div>
            <div class="sui-sat-osd-meta">
                <div class="sui-sat-osd-title-row">
                    <span class="sui-sat-osd-title">${esc(cur.title)}</span>
                    <span class="sui-sat-hd-tag">HD</span>
                    ${cur.officialRating ? `<span class="sui-sat-meta-tag">${esc(cur.officialRating)}</span>` : ''}
                    ${cur.isCommercial ? `<span class="sui-sat-ad-tag">AD BREAK</span>` : ''}
                </div>
                ${epSub ? `<div class="sui-sat-osd-ep">${epSub}</div>` : ''}
                <div class="sui-sat-osd-progress-row">
                    <span>${fmtTime(cur.programStartUtc || cur.startUtc)}</span>
                    <div class="sui-sat-progress"><div class="sui-sat-progress-fill" style="width:${Math.round(cur.progressPct || 0)}%"></div></div>
                    <span>${fmtTime(cur.programEndUtc || cur.endUtc)}</span>
                </div>
                ${up ? `<div class="sui-sat-osd-next"><strong>UP NEXT:</strong> ${esc(up.title)}${up.episodeCode ? ' (' + esc(up.episodeCode) + ')' : ''} at ${fmtTime(up.startUtc)}</div>` : ''}
            </div>
        `;

        // Populate Next Channel Down preview card for landscape/wide OSD
        const nextChEl = document.getElementById('sui-sat-osd-nextch');
        if (nextChEl) {
            const list = getFilteredChannels();
            const idx = list.findIndex(c => c.id === ch.id);
            const nextCh = list.length > 1 ? list[(idx + 1) % list.length] : null;
            if (nextCh) {
                const np = nextCh.nowPlaying;
                const npTitle = (np && np.title) || nextCh.name;
                const npEp = np && np.episodeCode ? ` (${np.episodeCode})` : '';
                nextChEl.style.display = '';
                nextChEl.innerHTML = `
                    <div class="sui-sat-nextch-kicker">NEXT CH &#9660; &bull; <strong style="color:${esc(nextCh.badgeColor)}">${nextCh.number} ${esc(nextCh.callSign)}</strong></div>
                    <div class="sui-sat-nextch-title">${esc(npTitle)}${esc(npEp)}</div>
                `;
            } else {
                nextChEl.style.display = 'none';
            }
        }

        if (sat.mode === 'fullscreen' && shouldPulse) pulseOsd();
    }

    window.SUI_SAT_TV = {
        open,
        close,
        isOpen: () => sat.open,
        isFullscreen: () => sat.open && sat.mode === 'fullscreen',
        exitFullscreen: (fromPop = false) => switchToGuide(fromPop)
    };
})();
