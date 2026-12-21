/* ==========================================================================
   2012-2016 Retro Satellite Guide & Live Channel Surfing Engine
   Instant channel flipping, Picture-in-Picture EPG, spontaneous schedules,
   real-time mid-episode seeking, and retro commercial / promo breaks.
   ========================================================================== */
(function () {
    'use strict';

    if (window.NF_SAT_TV) return;

    const ADS_PREF_KEY = 'nf_sat_commercials';
    const CC_PREF_KEY = 'nf_sat_captions';
    const EQ_PREF_KEY = 'nf_sat_audio_eq';

    function loadBoolPref(key, fallback) {
        const v = localStorage.getItem(key);
        if (v === '0') return false;
        if (v === '1') return true;
        return fallback;
    }

    const sat = {
        open: false,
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
        usingServerEq: false,
        muted: false,
        autoMutedByBrowser: false,
        osdTimer: null,
        segmentTimer: null,
        fadeOutTimer: null,
        clockTimer: null,
        agcTimer: null,
        audioGraph: null,
        captionCues: [],
        captionDirectPlay: true,
        captionBaseOffsetSec: 0,
        captionLastHtml: '',
        captionFetchToken: 0,
        burnInFallbackItemId: null,
        mobileView: 'cards', // 'cards' | 'grid' on <= 860px mobile
        searchQuery: '',
        digitBuffer: '',
        digitTimer: null,
        tuneAbort: null,
        guideRefreshTimer: null,
        switchToken: 0,
        switchFallbackTimer: null,
        iosStallTimer: null,
        deps: null
    };

    function esc(s) {
        if (s === null || s === undefined) return '';
        return String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
    }

    function fmtTime(iso) {
        if (!iso) return '';
        const d = new Date(iso);
        return d.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' });
    }

    function fmtClock(d) {
        return d.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit', second: '2-digit' });
    }

    function fmtCountdown(sec) {
        const s = Math.max(0, Math.ceil(sec));
        const m = Math.floor(s / 60);
        const r = s % 60;
        return `${m}:${r < 10 ? '0' : ''}${r}`;
    }

    function ensureDom() {
        if (document.getElementById('nf-sat-root')) return;
        const el = document.createElement('div');
        el.id = 'nf-sat-root';
        el.setAttribute('role', 'dialog');
        el.setAttribute('aria-label', '2012 Satellite Live TV Guide');
        document.body.appendChild(el);

        document.addEventListener('keydown', onKeyDown);
    }

    function onKeyDown(e) {
        if (!sat.open) return;
        if (e.target && (e.target.tagName === 'INPUT' || e.target.tagName === 'TEXTAREA')) return;

        // Direct channel number typing (e.g. 204) just like a 2012 satellite remote!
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
            if (sat.mode === 'fullscreen') {
                switchToGuide();
            } else {
                close();
            }
        } else if (e.key === 'g' || e.key === 'G') {
            e.preventDefault();
            if (sat.mode === 'fullscreen') switchToGuide();
            else if (sat.tunedChannelId) switchToFullscreen();
        } else if (e.key === 'ArrowUp' || e.key === 'PageUp') {
            e.preventDefault();
            stepChannel(-1);
        } else if (e.key === 'ArrowDown' || e.key === 'PageDown') {
            e.preventDefault();
            stepChannel(1);
        } else if (e.key === 'Enter' && sat.mode === 'guide' && sat.selectedChannelId) {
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
        } else if (e.key === ' ' && sat.mode === 'fullscreen') {
            e.preventDefault();
            pulseOsd();
        }
    }

    async function open(deps, initialMode = 'guide') {
        if (deps) sat.deps = deps;
        ensureDom();
        sat.open = true;
        sat.mode = initialMode;
        sat.muted = false;
        sat.autoMutedByBrowser = false;
        document.body.classList.add('nf-sat-open');
        if (sat.deps && typeof sat.deps.onHistoryPush === 'function') {
            sat.deps.onHistoryPush('sat-guide');
            if (initialMode === 'fullscreen') sat.deps.onHistoryPush('sat-fs');
        }

        // Synchronously prime Web Audio while still inside the user's tap gesture so mobile never blocks sound!
        try {
            const AudioCtx = window.AudioContext || window.webkitAudioContext;
            if (AudioCtx && !sat.audioGraph) {
                const warm = new AudioCtx();
                if (warm.state === 'suspended') warm.resume().catch(() => {});
                warm.close().catch(() => {});
            }
        } catch { /* ignore */ }

        const root = document.getElementById('nf-sat-root');
        root.classList.add('mounted');
        root.innerHTML = `
            <div class="nf-sat-loading">
                <div class="nf-sat-spinner"></div>
                <div class="nf-sat-loading-text">ACQUIRING SATELLITE GUIDE...</div>
            </div>
        `;
        requestAnimationFrame(() => root.classList.add('open'));

        // Preload self-hosted hls.light.min.js in parallel with /tv/guide on non-iOS browsers
        const hlsPreload = isIosDevice() ? Promise.resolve(null) : ensureHlsLib();
        await Promise.all([refreshGuide(), hlsPreload]);
        if (!sat.open) return;

        if (!sat.channels.length) {
            root.innerHTML = `
                <div class="nf-sat-loading">
                    <div class="nf-sat-loading-text">No movies or episodes found for Live TV channels yet.</div>
                    <button class="nf-sat-btn primary" id="nf-sat-empty-exit" type="button">Return to Stream UI</button>
                </div>
            `;
            document.getElementById('nf-sat-empty-exit')?.addEventListener('click', () => close(false));
            return;
        }

        if (!sat.selectedChannelId || !sat.channels.some(c => c.id === sat.selectedChannelId)) {
            sat.selectedChannelId = sat.channels[0].id;
        }

        renderShell();
        startClock();
        sat.guideRefreshTimer = setInterval(async () => {
            if (sat.open && sat.mode === 'guide') {
                await refreshGuide();
                renderEpgGrid();
                renderInfoPanel();
                if (sat.tuneData) syncTunedCardFromTuneData(sat.tuneData);
            }
        }, 25000);
        await tuneChannel(sat.selectedChannelId, sat.mode === 'fullscreen');
    }

    function close(fromHistoryPop = false) {
        if (!sat.open) return;
        const isFromPop = fromHistoryPop === true;
        const wasFullscreen = sat.mode === 'fullscreen';
        sat.open = false;
        sat.autoMutedByBrowser = false;
        clearTimers();
        clearCaptions();
        teardownAudioEq();
        stopActiveVideo();
        cancelActiveTranscode();
        sat.iosRotated = false;
        document.body.classList.remove('nf-sat-open');
        const root = document.getElementById('nf-sat-root');
        if (root) {
            root.classList.remove('open');
            setTimeout(() => {
                if (!sat.open && !root.classList.contains('open')) {
                    root.classList.remove('mounted');
                    root.innerHTML = '';
                }
            }, 240);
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
        clearInterval(sat.clockTimer);
        clearInterval(sat.agcTimer);
        clearInterval(sat.guideRefreshTimer);
        clearTimeout(sat.digitTimer);
        clearTimeout(sat.prefetchTimer);
        clearTimeout(sat.switchFallbackTimer);
        clearTimeout(sat.iosStallTimer);
        sat.prefetchedTune = null;
        if (sat.tuneAbort) {
            sat.tuneAbort.abort();
            sat.tuneAbort = null;
        }
        sat.osdTimer = null;
        sat.segmentTimer = null;
        sat.fadeOutTimer = null;
        sat.clockTimer = null;
        sat.agcTimer = null;
        sat.guideRefreshTimer = null;
        sat.switchFallbackTimer = null;
        sat.iosStallTimer = null;
    }

    function startClock() {
        clearInterval(sat.clockTimer);
        let tick = 0;
        sat.clockTimer = setInterval(() => {
            tick++;
            if (sat.mode === 'guide') {
                const el = document.getElementById('nf-sat-clock');
                if (el) el.textContent = fmtClock(new Date());
                if (tick % 10 === 0 && sat.guideData) {
                    syncNowLineAndAiring();
                }
            }
            const bCount = document.getElementById('nf-sat-bumper-countdown');
            if (bCount && bCount.dataset.endMs) {
                const rem = (parseInt(bCount.dataset.endMs, 10) - Date.now()) / 1000;
                bCount.textContent = fmtCountdown(rem);
            }
        }, 1000);
    }

    function syncNowLineAndAiring() {
        if (!sat.guideData) return;
        const winStart = new Date(sat.guideData.windowStartUtc).getTime();
        const winEnd = new Date(sat.guideData.windowEndUtc).getTime();
        const nowMs = Date.now();
        const pct = Math.min(100, Math.max(0, ((nowMs - winStart) / Math.max(1, winEnd - winStart)) * 100));
        const nowLine = document.querySelector('.nf-sat-now-line');
        if (nowLine) {
            nowLine.style.left = `calc(168px + (100% - 168px) * ${pct / 100})`;
        }
        document.querySelectorAll('.nf-sat-prog-cell[data-start-ms]').forEach(cell => {
            const ps = Number(cell.dataset.startMs || 0);
            const pe = Number(cell.dataset.endMs || 0);
            cell.classList.toggle('airing', ps <= nowMs && pe > nowMs);
        });
    }

    async function refreshGuide() {
        try {
            const data = await sat.deps.apiFetch(`/StreamUI/tv/guide?hours=4&commercials=${sat.commercialsEnabled ? 'true' : 'false'}&_t=${Date.now()}`, { cache: 'no-store' });
            if (data && Array.isArray(data.channels)) {
                sat.guideData = data;
                sat.channels = data.channels;
            }
        } catch {
            // Keep existing guideData/channels intact on transient refresh errors so live surfing doesn't break
            if (!sat.guideData) sat.channels = [];
        }
    }

    async function toggleCommercials() {
        resumeAudioContextFromGesture();
        sat.commercialsEnabled = !sat.commercialsEnabled;
        try {
            localStorage.setItem(ADS_PREF_KEY, sat.commercialsEnabled ? '1' : '0');
        } catch { /* ignore */ }
        syncCommercialToggleButtons();
        if (!sat.commercialsEnabled) {
            const adPill = document.getElementById('nf-sat-ad-pill');
            if (adPill) adPill.style.display = 'none';
        }
        stopActiveVideo();
        await refreshGuide();
        if (!sat.open) return;
        renderEpgGrid();
        renderInfoPanel();
        if (sat.tunedChannelId) {
            await tuneChannel(sat.tunedChannelId, sat.mode === 'fullscreen');
        }
    }

    function resumeAudioContextFromGesture() {
        const video = document.getElementById('nf-sat-video');
        if (sat.autoMutedByBrowser && video) {
            sat.autoMutedByBrowser = false;
            sat.muted = false;
            video.muted = false;
            syncMuteButtons();
            const pill = document.getElementById('nf-sat-unmute-pill');
            if (pill) pill.style.display = 'none';
        }
        if (video) ensureAudioEq(video);
        if (sat.audioGraph && sat.audioGraph.ctx && sat.audioGraph.ctx.state === 'suspended') {
            sat.audioGraph.ctx.resume().catch(() => {});
        }
    }

    function setButtonLabel(btn, text) {
        if (!btn) return;
        const lbl = btn.querySelector('.nf-sat-bnav-lbl');
        if (lbl) lbl.textContent = text;
        else btn.textContent = text;
    }

    function syncCommercialToggleButtons() {
        const label = sat.commercialsEnabled ? 'Ads: ON' : 'Ads: OFF';
        ['nf-sat-ads-toggle', 'nf-sat-fs-ads-toggle', 'nf-sat-mob-ads'].forEach(id => {
            const btn = document.getElementById(id);
            if (!btn) return;
            setButtonLabel(btn, label);
            btn.classList.toggle('ads-on', sat.commercialsEnabled);
            btn.classList.toggle('ads-off', !sat.commercialsEnabled);
        });
    }

    // ----------------------------------------------------------------------
    // Real-Time Broadcast Audio Equalizer / Loudness Normalizer (Web Audio AGC)
    // ----------------------------------------------------------------------
    function isIosDevice() {
        return /iPad|iPhone|iPod/.test(navigator.userAgent || '')
            || (navigator.platform === 'MacIntel' && (navigator.maxTouchPoints || 0) > 1);
    }

    function ensureAudioEq(video) {
        if (!video) return;
        // iOS WebKit has a known bug where AudioContext.createMediaElementSource() silences/stalls native HLS (.m3u8) streams.
        if (isIosDevice()) return;
        const AudioCtx = window.AudioContext || window.webkitAudioContext;
        if (!AudioCtx) return;

        if (sat.audioGraph && sat.audioGraph.video === video) {
            if (sat.audioGraph.ctx.state === 'suspended') {
                sat.audioGraph.ctx.resume().catch(() => {});
            }
            applyAudioEqMode();
            return;
        }

        teardownAudioEq();
        try {
            const ctx = new AudioCtx();
            const source = ctx.createMediaElementSource(video);

            // AGC pre-gain (ramps up to +20dB on quiet 5.1 shows, cuts loud commercials down)
            const preGain = ctx.createGain();
            preGain.gain.value = sat.eqEnabled ? 1.8 : 1.0;

            // 65Hz high-pass keeps sub-bass rumble from pumping the compressor
            const highpass = ctx.createBiquadFilter();
            highpass.type = 'highpass';
            highpass.frequency.value = 65;

            // Gentle dialogue presence boost (2.4 kHz) for TV vocal clarity
            const dialogueEq = ctx.createBiquadFilter();
            dialogueEq.type = 'peaking';
            dialogueEq.frequency.value = 2400;
            dialogueEq.Q.value = 1.1;
            dialogueEq.gain.value = sat.eqEnabled ? 2.5 : 0;

            // Broadcast leveling compressor
            const compressor = ctx.createDynamicsCompressor();
            compressor.threshold.value = -24;
            compressor.knee.value = 18;
            compressor.ratio.value = sat.eqEnabled ? 8 : 1;
            compressor.attack.value = 0.004;
            compressor.release.value = 0.16;

            // Makeup gain pushes normalized audio to a strong, loud broadcast floor
            const makeupGain = ctx.createGain();
            makeupGain.gain.value = sat.eqEnabled ? 1.45 : 1.0;

            // Brickwall safety limiter prevents any clipping/distortion
            const limiter = ctx.createDynamicsCompressor();
            limiter.threshold.value = -1.5;
            limiter.knee.value = 0;
            limiter.ratio.value = sat.eqEnabled ? 20 : 1;
            limiter.attack.value = 0.001;
            limiter.release.value = 0.04;

            const analyser = ctx.createAnalyser();
            analyser.fftSize = 1024;
            const buf = new Float32Array(analyser.fftSize);

            // Smooth broadcast fade-out / fade-in gain stage for commercial breaks
            const fadeGain = ctx.createGain();
            fadeGain.gain.value = 1.0;

            source.connect(preGain);
            preGain.connect(highpass);
            highpass.connect(dialogueEq);
            dialogueEq.connect(compressor);
            compressor.connect(makeupGain);
            makeupGain.connect(limiter);
            limiter.connect(analyser);
            analyser.connect(fadeGain);
            fadeGain.connect(ctx.destination);

            sat.audioGraph = {
                video, ctx, source, preGain, highpass, dialogueEq,
                compressor, makeupGain, limiter, analyser, fadeGain, buf,
                currentGain: (sat.eqEnabled && !sat.usingServerEq) ? 1.8 : 1.0
            };

            syncAudioAgcTimer();
        } catch {
            sat.audioGraph = null;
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
        // Skip client-side Web Audio AGC when playing a shared stream that already has server-side broadcast EQ baked in!
        if (!g || !sat.eqEnabled || sat.usingServerEq || !g.video || g.video.paused || g.video.muted || g.ctx.state !== 'running') return;

        g.analyser.getFloatTimeDomainData(g.buf);
        let sumSq = 0;
        for (let i = 0; i < g.buf.length; i++) {
            const s = g.buf[i];
            sumSq += s * s;
        }
        const rms = Math.sqrt(sumSq / g.buf.length);
        // Ignore pure silence / fades to black so we never amplify background hiss
        if (rms < 0.0025) return;

        // Strong, consistent broadcast loudness target (~ -13.5 dBFS RMS)
        const targetRms = 0.21;
        const ratio = targetRms / rms;
        const desired = Math.min(10.0, Math.max(0.25, g.currentGain * ratio));
        if (!isFinite(desired) || desired <= 0) return;
        // Fast ducking on loud spikes, smooth ramp-up on quiet shows
        const alpha = desired < g.currentGain ? 0.35 : 0.12;
        g.currentGain = g.currentGain + (desired - g.currentGain) * alpha;
        g.preGain.gain.setTargetAtTime(g.currentGain, g.ctx.currentTime, 0.08);
    }

    function triggerBroadcastFadeOut(durationSec = 0.55) {
        const videoBox = document.getElementById('nf-sat-video-box');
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
        const videoBox = document.getElementById('nf-sat-video-box');
        if (videoBox) videoBox.classList.remove('ad-fade');
        const g = sat.audioGraph;
        if (g && g.fadeGain && g.ctx) {
            const now = g.ctx.currentTime;
            // Only ramp audio up if we actually faded out at a show/break boundary (keeps back-to-back ads crisp!)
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
        if (g.ctx.state === 'suspended') {
            g.ctx.resume().catch(() => {});
        }
        if (sat.eqEnabled && !sat.usingServerEq) {
            g.currentGain = 1.8;
            g.preGain.gain.setTargetAtTime(1.8, g.ctx.currentTime, 0.05);
        } else {
            g.currentGain = 1.0;
            g.preGain.gain.setTargetAtTime(1.0, g.ctx.currentTime, 0.05);
        }
    }

    function applyAudioEqMode() {
        const g = sat.audioGraph;
        if (!g) return;
        const now = g.ctx.currentTime;
        const clientEqActive = sat.eqEnabled && !sat.usingServerEq;
        if (clientEqActive) {
            g.currentGain = Math.max(1.0, Math.min(4.0, g.currentGain || 1.8));
            g.preGain.gain.setTargetAtTime(g.currentGain, now, 0.06);
            g.dialogueEq.gain.setTargetAtTime(2.5, now, 0.06);
            g.compressor.ratio.setTargetAtTime(8, now, 0.06);
            g.makeupGain.gain.setTargetAtTime(1.45, now, 0.06);
            g.limiter.ratio.setTargetAtTime(20, now, 0.06);
        } else {
            g.currentGain = 1.0;
            g.preGain.gain.setTargetAtTime(1.0, now, 0.06);
            g.dialogueEq.gain.setTargetAtTime(0, now, 0.06);
            g.compressor.ratio.setTargetAtTime(1, now, 0.06);
            g.makeupGain.gain.setTargetAtTime(1.0, now, 0.06);
            g.limiter.ratio.setTargetAtTime(1, now, 0.06);
        }
        syncAudioAgcTimer();
    }

    function teardownAudioEq() {
        clearInterval(sat.agcTimer);
        sat.agcTimer = null;
        if (sat.audioGraph && sat.audioGraph.ctx) {
            try { sat.audioGraph.ctx.close(); } catch { /* ignore */ }
        }
        sat.audioGraph = null;
    }

    function toggleAudioEq() {
        resumeAudioContextFromGesture();
        sat.eqEnabled = !sat.eqEnabled;
        try { localStorage.setItem(EQ_PREF_KEY, sat.eqEnabled ? '1' : '0'); } catch { /* ignore */ }
        syncEqButtons();
        const cur = sat.tuneData && sat.tuneData.current;
        const hasShared = !!(cur && cur.sharedStream && cur.sharedStream.url && !cur._disableSharedStream);
        // Re-tune cleanly when switching into or out of a server-EQ shared stream (makes Vol EQ work identically on iOS too!)
        if (sat.open && sat.tunedChannelId && (sat.usingServerEq || (sat.eqEnabled && hasShared))) {
            triggerBroadcastFadeOut(0.2);
            tuneChannel(sat.tunedChannelId, sat.mode === 'fullscreen', { silentSegment: true });
            return;
        }
        applyAudioEqMode();
    }

    function syncEqButtons() {
        const label = sat.eqEnabled ? 'Vol EQ: ON' : 'Vol EQ: OFF';
        ['nf-sat-eq-toggle', 'nf-sat-fs-eq-toggle', 'nf-sat-mob-eq'].forEach(id => {
            const btn = document.getElementById(id);
            if (!btn) return;
            setButtonLabel(btn, id === 'nf-sat-mob-eq' ? (sat.eqEnabled ? 'EQ: ON' : 'EQ: OFF') : label);
            btn.classList.toggle('eq-on', sat.eqEnabled);
        });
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

    function renderCaptionCueForTime() {
        const box = document.getElementById('nf-sat-cc-overlay');
        if (!box) return;
        const video = document.getElementById('nf-sat-video');
        if (!sat.captionsEnabled || !sat.captionCues.length || !video || video.style.display === 'none') {
            if (sat.captionLastHtml !== '') {
                box.innerHTML = '';
                box.classList.remove('has-cue');
                sat.captionLastHtml = '';
            }
            return;
        }

        const t = sat.captionDirectPlay
            ? (video.currentTime || 0)
            : (sat.captionBaseOffsetSec + (video.currentTime || 0));

        const active = [];
        for (let i = 0; i < sat.captionCues.length; i++) {
            const c = sat.captionCues[i];
            if (t >= c.start && t <= c.end) {
                active.push(c.html);
            }
        }

        const html = active.length ? `<span class="nf-sat-cc-line">${active.join('<br>')}</span>` : '';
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
        const box = document.getElementById('nf-sat-cc-overlay');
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
        try {
            const rawVtt = await sat.deps.apiFetchText(`/Videos/${pb.itemId}/${msId}/Subtitles/${sub.index}/0/Stream.vtt`);
            if (token !== sat.captionFetchToken || !sat.open || !sat.captionsEnabled || (targetChannelId && sat.tunedChannelId !== targetChannelId)) return;

            const cues = parseWebVttCues(rawVtt);
            if (!cues.length) {
                throw new Error('Empty WebVTT');
            }
            sat.captionCues = cues;
            sat.captionDirectPlay = !!usedDirectPlay;
            sat.captionBaseOffsetSec = Number(pb.offsetSec || 0);
            renderCaptionCueForTime();
        } catch {
            // If Jellyfin cannot extract text VTT for this file, smoothly fall back to per-viewer burn-in!
            if (token === sat.captionFetchToken && sat.open && sat.captionsEnabled && sat.burnInFallbackItemId !== pb.itemId) {
                sat.burnInFallbackItemId = pb.itemId;
                if (sat.tunedChannelId) {
                    applyTunedBroadcast(data);
                }
            }
        }
    }

    function toggleCaptions() {
        resumeAudioContextFromGesture();
        sat.captionsEnabled = !sat.captionsEnabled;
        try { localStorage.setItem(CC_PREF_KEY, sat.captionsEnabled ? '1' : '0'); } catch { /* ignore */ }
        syncCaptionButtons();

        const cur = sat.tuneData && sat.tuneData.current;
        const pb = cur && cur.playback;
        const sub = (!cur || cur.isCommercial) ? null : pickPreferredSubtitle(pb);

        if (sub && (!sub.isText || (pb && sat.burnInFallbackItemId === pb.itemId)) && sat.tunedChannelId) {
            // Image-only subtitle (PGS/VobSub) or burn-in stream: re-tune THIS viewer only with burn-in on/off
            triggerBroadcastFadeOut(0.22);
            tuneChannel(sat.tunedChannelId, sat.mode === 'fullscreen');
            return;
        }

        if (sat.captionsEnabled) {
            if (sat.tuneData) loadCaptionsForCurrentTune(sat.tuneData, sat.captionDirectPlay);
        } else {
            clearCaptions();
        }
    }

    function syncCaptionButtons() {
        const cur = sat.tuneData && sat.tuneData.current;
        const pb = cur && cur.playback;
        const sub = (!cur || cur.isCommercial) ? null : pickPreferredSubtitle(pb);
        const noSubs = !!(cur && !cur.isCommercial && pb && Array.isArray(pb.subtitles) && pb.subtitles.length === 0);

        const label = noSubs
            ? 'CC: N/A'
            : (sat.captionsEnabled ? 'CC: ON' : 'CC: OFF');
        const tip = noSubs
            ? 'No subtitle track on this title (click still toggles CC for other channels)'
            : (sub ? `Closed Captions (${sub.title}${sub.isText ? '' : ' • Burn-in'}) (C)` : 'Toggle Closed Captions (C)');

        ['nf-sat-cc-toggle', 'nf-sat-fs-cc-toggle', 'nf-sat-mob-cc'].forEach(id => {
            const btn = document.getElementById(id);
            if (!btn) return;
            setButtonLabel(btn, label);
            btn.title = tip;
            btn.classList.toggle('cc-on', sat.captionsEnabled && !noSubs);
        });
    }

    function getFilteredChannels() {
        let list = sat.filteredCategory === 'All'
            ? sat.channels
            : sat.channels.filter(c => c.category === sat.filteredCategory);
        const q = (sat.searchQuery || '').trim().toLowerCase();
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
        const root = document.getElementById('nf-sat-root');
        if (!root) return;

        const cats = getCategories();
        const season = sat.guideData && sat.guideData.season && sat.guideData.season.enabled ? sat.guideData.season : null;
        const iosClass = isIosDevice() ? 'is-ios' : '';
        root.innerHTML = `
            <div class="nf-sat-shell ${sat.mode === 'fullscreen' ? 'is-fullscreen' : 'is-guide'} ${iosClass}" id="nf-sat-shell">
                <!-- Persistent Video Stage (PiP inside Guide OR Full-Screen Live TV!) -->
                <div class="nf-sat-stage" id="nf-sat-stage">
                    <div class="nf-sat-video-box" id="nf-sat-video-box">
                        <video id="nf-sat-video" class="nf-sat-video" autoplay playsinline webkit-playsinline="true" poster="data:image/gif;base64,R0lGODlhAQABAIAAAAUEBAAAACwAAAAAAQABAAACAkQBADs="></video>
                        <div class="nf-sat-cc-overlay" id="nf-sat-cc-overlay" aria-live="polite"></div>
                        <div class="nf-sat-bumper-layer" id="nf-sat-bumper"></div>
                        <div class="nf-sat-tune-flash" id="nf-sat-flash"></div>
                        <div class="nf-sat-bug" id="nf-sat-bug"></div>
                        <div class="nf-sat-ad-pill" id="nf-sat-ad-pill" style="display:none;"></div>
                        <button class="nf-sat-unmute-pill" id="nf-sat-unmute-pill" type="button" style="display:none;">&#128263; Tap for Sound</button>
                        <div class="nf-sat-digit-hud" id="nf-sat-digit-hud"></div>
                        <div class="nf-sat-pip-bar">
                            <span class="nf-sat-live-badge"><span class="nf-sat-live-dot"></span> LIVE</span>
                            <span class="nf-sat-pip-ch" id="nf-sat-pip-ch"></span>
                            <button class="nf-sat-pip-expand" id="nf-sat-pip-expand" type="button">Full Screen</button>
                        </div>
                    </div>

                    <!-- 2012 Satellite Full-Screen OSD Info Banner -->
                    <div class="nf-sat-osd" id="nf-sat-osd">
                        <div class="nf-sat-osd-top">
                            <div class="nf-sat-osd-left" id="nf-sat-osd-info"></div>
                            <button class="nf-sat-osd-nextch" id="nf-sat-osd-nextch" type="button" title="Jump to next channel down"></button>
                        </div>
                        <div class="nf-sat-osd-controls">
                            <button class="nf-sat-btn" id="nf-sat-ch-down" title="Previous Channel (ArrowUp)" type="button">CH &#9650;</button>
                            <button class="nf-sat-btn" id="nf-sat-ch-up" title="Next Channel (ArrowDown)" type="button">CH &#9660;</button>
                            <button class="nf-sat-btn primary" id="nf-sat-fs-guide" title="Satellite Guide (G)" type="button">Guide</button>
                            <button class="nf-sat-btn" id="nf-sat-fs-last" title="Last Channel (L)" type="button">Last Ch</button>
                            <button class="nf-sat-btn" id="nf-sat-fs-random" title="Random Channel (R)" type="button">Surf Random</button>
                            <button class="nf-sat-btn ${sat.commercialsEnabled ? 'ads-on' : 'ads-off'}" id="nf-sat-fs-ads-toggle" title="Toggle Retro Commercials On/Off (A)" type="button">${sat.commercialsEnabled ? 'Ads: ON' : 'Ads: OFF'}</button>
                            <button class="nf-sat-btn ${sat.captionsEnabled ? 'cc-on' : ''}" id="nf-sat-fs-cc-toggle" title="Toggle Closed Captions (C)" type="button">${sat.captionsEnabled ? 'CC: ON' : 'CC: OFF'}</button>
                            <button class="nf-sat-btn ${sat.eqEnabled ? 'eq-on' : ''}" id="nf-sat-fs-eq-toggle" title="Toggle Broadcast Volume Equalizer (E)" type="button">${sat.eqEnabled ? 'Vol EQ: ON' : 'Vol EQ: OFF'}</button>
                            <button class="nf-sat-btn nf-sat-ios-only" id="nf-sat-fs-rotate" title="Rotate Full Screen Landscape" type="button">Rotate &#8635;</button>
                            <button class="nf-sat-btn" id="nf-sat-fs-mute" title="Mute / Unmute (M)" type="button">${sat.muted ? 'Unmute' : 'Mute'}</button>
                            <button class="nf-sat-btn danger" id="nf-sat-fs-exit" title="Exit Live TV" type="button">Exit</button>
                        </div>
                    </div>
                </div>

                <!-- Retro Satellite Guide Chrome -->
                <div class="nf-sat-guide-layer" id="nf-sat-guide-layer">
                    <div class="nf-sat-topbar">
                        <div class="nf-sat-brand-group">
                            <span class="nf-sat-guide-logo">SAT GUIDE <span class="nf-sat-hd-tag">HD</span></span>
                            <span class="nf-sat-clock" id="nf-sat-clock">${fmtClock(new Date())}</span>
                            ${season ? `<button class="nf-sat-season-pill" id="nf-sat-season-jump" style="border-color:${esc(season.color)};color:${esc(season.color)};" title="Jump to Ch ${season.channelNumber} (${esc(season.label)})" type="button">${esc(season.label)}</button>` : ''}
                        </div>
                        <div class="nf-sat-cat-tabs" id="nf-sat-cat-tabs">
                            ${cats.map(c => `<button class="nf-sat-cat-tab ${c === sat.filteredCategory ? 'active' : ''}" data-sat-cat="${esc(c)}" type="button">${esc(c)}</button>`).join('')}
                        </div>
                        <div class="nf-sat-top-actions">
                            <button class="nf-sat-btn ${sat.commercialsEnabled ? 'ads-on' : 'ads-off'}" id="nf-sat-ads-toggle" title="Toggle Retro Commercials On/Off (A)" type="button">${sat.commercialsEnabled ? 'Ads: ON' : 'Ads: OFF'}</button>
                            <button class="nf-sat-btn ${sat.captionsEnabled ? 'cc-on' : ''}" id="nf-sat-cc-toggle" title="Toggle Closed Captions (C)" type="button">${sat.captionsEnabled ? 'CC: ON' : 'CC: OFF'}</button>
                            <button class="nf-sat-btn ${sat.eqEnabled ? 'eq-on' : ''}" id="nf-sat-eq-toggle" title="Toggle Broadcast Volume Equalizer (E)" type="button">${sat.eqEnabled ? 'Vol EQ: ON' : 'Vol EQ: OFF'}</button>
                            <button class="nf-sat-btn" id="nf-sat-last" title="Jump back to previous channel (L)" type="button">Last Ch</button>
                            <button class="nf-sat-btn" id="nf-sat-random" type="button">Random Surf</button>
                            <button class="nf-sat-btn primary" id="nf-sat-watch-fs" type="button">Full Screen</button>
                            <button class="nf-sat-btn danger" id="nf-sat-exit" type="button">&times; Exit TV</button>
                        </div>
                    </div>

                    <div class="nf-sat-preview-row">
                        <div class="nf-sat-info-panel" id="nf-sat-info-panel"></div>
                        <div class="nf-sat-pip-slot" id="nf-sat-pip-slot"></div>
                    </div>

                    <!-- Mobile Channel Surfing Remote & Quick Filter (shown <= 860px) -->
                    <div class="nf-sat-mobile-remote" id="nf-sat-mobile-remote">
                        <div class="nf-sat-mob-surf-row">
                            <button class="nf-sat-mob-step" id="nf-sat-mob-ch-down" type="button" aria-label="Previous Channel">&#9664; CH -</button>
                            <button class="nf-sat-mob-now" id="nf-sat-mob-now" type="button" title="Tap for Full Screen">
                                <span class="nf-sat-mob-now-ch" id="nf-sat-mob-now-ch">LIVE TV</span>
                                <span class="nf-sat-mob-now-title" id="nf-sat-mob-now-title">Tap to watch full screen</span>
                            </button>
                            <button class="nf-sat-mob-step" id="nf-sat-mob-ch-up" type="button" aria-label="Next Channel">CH + &#9654;</button>
                        </div>
                        <div class="nf-sat-mob-search-row">
                            <input type="search" id="nf-sat-mob-search" class="nf-sat-mob-search" placeholder="Jump to Ch # (e.g. 246) or search show..." value="${esc(sat.searchQuery)}" autocomplete="off" />
                        </div>
                    </div>

                    <div class="nf-sat-grid-wrap ${sat.mobileView === 'grid' ? 'mobile-grid-mode' : ''}" id="nf-sat-grid-wrap"></div>

                    <!-- Mobile Live TV Bottom Navigation Bar (matches main Stream UI bottom nav!) -->
                    <nav class="nf-sat-mob-bnav" id="nf-sat-mob-bnav" aria-label="Live TV Controls">
                        <button class="nf-sat-bnav-btn ${sat.captionsEnabled ? 'cc-on' : ''}" id="nf-sat-mob-cc" type="button">
                            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="2" y="5" width="20" height="14" rx="2"/><path d="M10 10a2.5 2.5 0 1 0 0 4"/><path d="M16 10a2.5 2.5 0 1 0 0 4"/></svg>
                            <span class="nf-sat-bnav-lbl">${sat.captionsEnabled ? 'CC: ON' : 'CC: OFF'}</span>
                        </button>
                        <button class="nf-sat-bnav-btn ${sat.eqEnabled ? 'eq-on' : ''}" id="nf-sat-mob-eq" type="button">
                            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><line x1="4" y1="21" x2="4" y2="14"/><line x1="4" y1="10" x2="4" y2="3"/><line x1="12" y1="21" x2="12" y2="12"/><line x1="12" y1="8" x2="12" y2="3"/><line x1="20" y1="21" x2="20" y2="16"/><line x1="20" y1="12" x2="20" y2="3"/><line x1="2" y1="14" x2="6" y2="14"/><line x1="10" y1="8" x2="14" y2="8"/><line x1="18" y1="16" x2="22" y2="16"/></svg>
                            <span class="nf-sat-bnav-lbl">${sat.eqEnabled ? 'EQ: ON' : 'EQ: OFF'}</span>
                        </button>
                        <button class="nf-sat-bnav-btn ${sat.commercialsEnabled ? 'ads-on' : 'ads-off'}" id="nf-sat-mob-ads" type="button">
                            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="2" y="7" width="20" height="14" rx="2"/><polyline points="17 2 12 7 7 2"/></svg>
                            <span class="nf-sat-bnav-lbl">${sat.commercialsEnabled ? 'Ads: ON' : 'Ads: OFF'}</span>
                        </button>
                        <button class="nf-sat-bnav-btn" id="nf-sat-mob-view" type="button">
                            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="3" width="7" height="7"/><rect x="14" y="3" width="7" height="7"/><rect x="14" y="14" width="7" height="7"/><rect x="3" y="14" width="7" height="7"/></svg>
                            <span class="nf-sat-bnav-lbl">${sat.mobileView === 'grid' ? 'Cards' : 'Grid'}</span>
                        </button>
                        <button class="nf-sat-bnav-btn nf-sat-bnav-exit" id="nf-sat-mob-exit" type="button">
                            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4"/><polyline points="16 17 21 12 16 7"/><line x1="21" y1="12" x2="9" y2="12"/></svg>
                            <span class="nf-sat-bnav-lbl">Exit</span>
                        </button>
                    </nav>
                </div>
            </div>
        `;

        renderInfoPanel();
        renderEpgGrid();
        wireShellEvents();
        positionStageForMode();
    }

    function positionStageForMode(animateFlip = false) {
        const shell = document.getElementById('nf-sat-shell');
        const stage = document.getElementById('nf-sat-stage');
        const videoBox = document.getElementById('nf-sat-video-box');
        const pipSlot = document.getElementById('nf-sat-pip-slot');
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

        // Smooth GPU-accelerated FLIP zoom animation between PiP and Full Screen!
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
                setTimeout(() => {
                    videoBox.style.transition = '';
                    videoBox.style.transform = '';
                }, 360);
            }
        }
    }

    function renderInfoPanel() {
        const panel = document.getElementById('nf-sat-info-panel');
        if (!panel) return;
        const ch = sat.channels.find(c => c.id === sat.selectedChannelId) || sat.channels[0];
        if (!ch) return;

        const isSameTuned = sat.tuneData && sat.tuneData.channel && sat.tuneData.channel.id === ch.id;
        const now = (isSameTuned && sat.tuneData.current) || ch.nowPlaying || (ch.programs && ch.programs[0]);
        const isComm = now && now.isCommercial;
        const title = now ? now.title : ch.name;
        const upNext = (isSameTuned && sat.tuneData.upNext) || (ch.programs && ch.programs.find(p => new Date(p.startUtc).getTime() > Date.now()));
        const epLine = now && (now.episodeCode || now.episodeTitle)
            ? `${now.episodeCode ? esc(now.episodeCode) + ' &bull; ' : ''}${esc(now.episodeTitle || '')}`
            : (isComm && upNext ? `Up Next: ${esc(upNext.title)}${upNext.episodeCode ? ' (' + esc(upNext.episodeCode) + ')' : ''}` : '');
        const timeRange = now && (now.programStartUtc || now.startUtc)
            ? `${fmtTime(now.programStartUtc || now.startUtc)} – ${fmtTime(now.programEndUtc || now.endUtc)}`
            : '';
        const pct = now && typeof now.progressPct === 'number' ? now.progressPct : 0;

        panel.innerHTML = `
            <div class="nf-sat-info-head">
                <span class="nf-sat-ch-pill" style="border-color:${esc(ch.badgeColor)}">
                    <strong>${ch.number}</strong> ${esc(ch.callSign)}
                </span>
                <span class="nf-sat-ch-full">${esc(ch.name)}</span>
                ${isComm ? `<span class="nf-sat-ad-tag">COMMERCIAL BREAK</span>` : `<span class="nf-sat-hd-tag">HD</span>`}
                ${now && now.officialRating ? `<span class="nf-sat-meta-tag">${esc(now.officialRating)}</span>` : ''}
                ${now && now.year ? `<span class="nf-sat-meta-tag">${now.year}</span>` : ''}
                ${now && now.communityRating ? `<span class="nf-sat-star">&#9733; ${Number(now.communityRating).toFixed(1)}</span>` : ''}
            </div>
            <h2 class="nf-sat-info-title">${esc(title)}</h2>
            ${epLine ? `<div class="nf-sat-info-sub">${epLine}</div>` : ''}
            <div class="nf-sat-info-time">
                <span>${timeRange}</span>
                <div class="nf-sat-progress"><div class="nf-sat-progress-fill" style="width:${pct}%"></div></div>
            </div>
            <p class="nf-sat-info-desc">${esc((now && now.overview) || 'Spontaneous 24/7 broadcast from your Jellyfin library.')}</p>
            <div class="nf-sat-info-actions">
                <button class="nf-sat-btn primary" id="nf-sat-tune-btn" type="button">&#9654; Watch Channel ${ch.number} Full Screen</button>
                <button class="nf-sat-btn" id="nf-sat-mute-guide" type="button">${sat.muted ? 'Unmute Audio' : 'Mute Audio'}</button>
            </div>
        `;

        document.getElementById('nf-sat-tune-btn')?.addEventListener('click', () => tuneChannel(ch.id, true));
        document.getElementById('nf-sat-mute-guide')?.addEventListener('click', toggleMute);
    }

    function renderEpgGrid() {
        const wrap = document.getElementById('nf-sat-grid-wrap');
        if (!wrap || !sat.guideData) return;

        const winStart = new Date(sat.guideData.windowStartUtc).getTime();
        const winEnd = new Date(sat.guideData.windowEndUtc).getTime();
        const winSpan = Math.max(1, winEnd - winStart);
        const nowMs = Date.now();
        const nowPct = Math.min(100, Math.max(0, ((nowMs - winStart) / winSpan) * 100));

        // 30-minute time slot headers
        const slots = [];
        for (let t = winStart; t < winEnd; t += 30 * 60 * 1000) {
            slots.push(fmtTime(new Date(t).toISOString()));
        }

        const list = getFilteredChannels();
        wrap.classList.toggle('mobile-grid-mode', sat.mobileView === 'grid');
        wrap.innerHTML = `
            <div class="nf-sat-mobile-cards" id="nf-sat-mobile-cards">
                ${list.length ? list.map(ch => {
                    const isSel = ch.id === sat.selectedChannelId;
                    const isTuned = ch.id === sat.tunedChannelId;
                    const progs = ch.programs || [];
                    const nowProg = ch.nowPlaying || progs.find(p => {
                        const ps = new Date(p.clampedStartUtc || p.startUtc).getTime();
                        const pe = new Date(p.clampedEndUtc || p.endUtc).getTime();
                        return ps <= nowMs && pe > nowMs;
                    }) || progs[0];
                    const nextProg = progs.find(p => new Date(p.startUtc || p.clampedStartUtc).getTime() > nowMs);
                    const pct = nowProg && typeof nowProg.progressPct === 'number'
                        ? Math.round(nowProg.progressPct)
                        : (nowProg && nowProg.startUtc && nowProg.endUtc
                            ? Math.min(100, Math.max(0, Math.round(((nowMs - new Date(nowProg.startUtc).getTime()) / Math.max(1, new Date(nowProg.endUtc).getTime() - new Date(nowProg.startUtc).getTime())) * 100)))
                            : 0);
                    const epBits = nowProg && (nowProg.episodeCode || nowProg.episodeTitle)
                        ? `${nowProg.episodeCode ? esc(nowProg.episodeCode) : ''}${nowProg.episodeCode && nowProg.episodeTitle ? ' • ' : ''}${nowProg.episodeTitle ? esc(nowProg.episodeTitle) : ''}`
                        : '';
                    return `
                        <button class="nf-sat-mcard ${isSel ? 'selected' : ''} ${isTuned ? 'tuned' : ''}" data-sat-row="${esc(ch.id)}" data-sat-mcard="${esc(ch.id)}" type="button">
                            <div class="nf-sat-mcard-badge" style="border-color:${esc(ch.badgeColor)}">
                                <span class="nf-sat-mcard-num">${ch.number}</span>
                                <span class="nf-sat-mcard-call" style="color:${esc(ch.badgeColor)}">${esc(ch.callSign)}</span>
                            </div>
                            <div class="nf-sat-mcard-body">
                                <div class="nf-sat-mcard-top">
                                    <span class="nf-sat-mcard-title">${esc(nowProg ? nowProg.title : ch.name)}</span>
                                    <span class="nf-sat-mcard-live">ON AIR</span>
                                </div>
                                ${epBits ? `<div class="nf-sat-mcard-ep">${epBits}</div>` : `<div class="nf-sat-mcard-ep">${esc(ch.name)}</div>`}
                                <div class="nf-sat-mcard-prog">
                                    <div class="nf-sat-progress"><div class="nf-sat-progress-fill" style="width:${pct}%"></div></div>
                                    ${nowProg && nowProg.endUtc ? `<span class="nf-sat-mcard-end">until ${fmtTime(nowProg.endUtc)}</span>` : ''}
                                </div>
                                ${nextProg ? `<div class="nf-sat-mcard-next">Next ${fmtTime(nextProg.startUtc || nextProg.clampedStartUtc)}: ${esc(nextProg.title)}</div>` : ''}
                            </div>
                        </button>
                    `;
                }).join('') : `<div class="nf-sat-mob-empty">No channels match "${esc(sat.searchQuery)}"</div>`}
            </div>
            <div class="nf-sat-grid-inner">
                <div class="nf-sat-time-header">
                    <div class="nf-sat-ch-col-head">CHANNELS (${list.length})</div>
                    <div class="nf-sat-time-slots" style="grid-template-columns:repeat(${slots.length}, 1fr);">
                        ${slots.map(s => `<div class="nf-sat-time-slot">${esc(s)}</div>`).join('')}
                    </div>
                </div>
                <div class="nf-sat-rows" id="nf-sat-rows">
                    <div class="nf-sat-now-line" style="left:calc(168px + (100% - 168px) * ${nowPct / 100});"></div>
                    ${list.map(ch => {
                        const isSel = ch.id === sat.selectedChannelId;
                        const isTuned = ch.id === sat.tunedChannelId;
                        const progs = ch.programs || [];
                        return `
                            <div class="nf-sat-row ${isSel ? 'selected' : ''} ${isTuned ? 'tuned' : ''}" data-sat-row="${esc(ch.id)}">
                                <button class="nf-sat-ch-cell" data-sat-select="${esc(ch.id)}" type="button">
                                    <span class="nf-sat-ch-num">${ch.number}</span>
                                    <span class="nf-sat-ch-call" style="color:${esc(ch.badgeColor)}">${esc(ch.callSign)}</span>
                                    <span class="nf-sat-ch-sub">${esc(ch.name)}</span>
                                </button>
                                <div class="nf-sat-prog-track">
                                    ${progs.map(p => {
                                        const ps = new Date(p.clampedStartUtc).getTime();
                                        const pe = new Date(p.clampedEndUtc).getTime();
                                        const leftPct = Math.max(0, ((ps - winStart) / winSpan) * 100);
                                        const widthPct = Math.max(0.4, ((pe - ps) / winSpan) * 100);
                                        const isAiring = ps <= nowMs && pe > nowMs;
                                        return `
                                            <button class="nf-sat-prog-cell ${isAiring ? 'airing' : ''}" data-sat-prog-ch="${esc(ch.id)}" data-start-ms="${ps}" data-end-ms="${pe}" style="left:${leftPct.toFixed(2)}%;width:${widthPct.toFixed(2)}%;" title="${esc(p.title)}${p.episodeCode ? ' ' + esc(p.episodeCode) : ''}" type="button">
                                                <span class="nf-sat-prog-title">${esc(p.title)}</span>
                                                ${p.episodeCode ? `<span class="nf-sat-prog-ep">${esc(p.episodeCode)}</span>` : ''}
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

        wrap.querySelectorAll('[data-sat-select]').forEach(btn => {
            btn.addEventListener('click', () => {
                resumeAudioContextFromGesture();
                const id = btn.dataset.satSelect;
                if (sat.selectedChannelId === id && sat.tunedChannelId === id) {
                    switchToFullscreen();
                } else {
                    sat.selectedChannelId = id;
                    highlightSelectedRow();
                    renderInfoPanel();
                    tuneChannel(id, false);
                }
            });
            btn.addEventListener('dblclick', () => {
                resumeAudioContextFromGesture();
                tuneChannel(btn.dataset.satSelect, true);
            });
        });

        wrap.querySelectorAll('[data-sat-prog-ch]').forEach(btn => {
            btn.addEventListener('click', () => {
                resumeAudioContextFromGesture();
                const id = btn.dataset.satProgCh;
                if (sat.selectedChannelId === id && sat.tunedChannelId === id) {
                    switchToFullscreen();
                } else {
                    sat.selectedChannelId = id;
                    highlightSelectedRow();
                    renderInfoPanel();
                    tuneChannel(id, false);
                }
            });
            btn.addEventListener('dblclick', () => {
                resumeAudioContextFromGesture();
                tuneChannel(btn.dataset.satProgCh, true);
            });
        });

        wrap.querySelectorAll('[data-sat-mcard]').forEach(btn => {
            btn.addEventListener('click', () => {
                resumeAudioContextFromGesture();
                const id = btn.dataset.satMcard;
                if (sat.tunedChannelId === id) {
                    switchToFullscreen();
                } else {
                    sat.selectedChannelId = id;
                    highlightSelectedRow(false);
                    renderInfoPanel();
                    tuneChannel(id, false);
                }
            });
        });
    }

    function highlightSelectedRow(scrollIntoView = false) {
        let selectedRow = null;
        document.querySelectorAll('[data-sat-row]').forEach(row => {
            const id = row.dataset.satRow;
            const isSel = id === sat.selectedChannelId;
            row.classList.toggle('selected', isSel);
            row.classList.toggle('tuned', id === sat.tunedChannelId);
            if (isSel) selectedRow = row;
        });
        if (scrollIntoView && selectedRow && typeof selectedRow.scrollIntoView === 'function') {
            selectedRow.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
        }
    }

    function recallLastChannel() {
        if (!sat.previousChannelId || !sat.channels.some(c => c.id === sat.previousChannelId)) return;
        const target = sat.previousChannelId;
        sat.selectedChannelId = target;
        highlightSelectedRow(true);
        renderInfoPanel();
        tuneChannel(target, sat.mode === 'fullscreen');
    }

    function wireShellEvents() {
        document.getElementById('nf-sat-exit')?.addEventListener('click', () => close(false));
        // Full-Screen Exit returns cleanly to the Live TV Guide with the small previewer!
        document.getElementById('nf-sat-fs-exit')?.addEventListener('click', () => switchToGuide(false));
        document.getElementById('nf-sat-watch-fs')?.addEventListener('click', switchToFullscreen);
        document.getElementById('nf-sat-pip-expand')?.addEventListener('click', switchToFullscreen);
        document.getElementById('nf-sat-fs-guide')?.addEventListener('click', () => switchToGuide(false));
        document.getElementById('nf-sat-random')?.addEventListener('click', () => { resumeAudioContextFromGesture(); randomSurf(); });
        document.getElementById('nf-sat-fs-random')?.addEventListener('click', () => { resumeAudioContextFromGesture(); randomSurf(); });
        document.getElementById('nf-sat-last')?.addEventListener('click', () => { resumeAudioContextFromGesture(); recallLastChannel(); });
        document.getElementById('nf-sat-fs-last')?.addEventListener('click', () => { resumeAudioContextFromGesture(); recallLastChannel(); });
        document.getElementById('nf-sat-ch-down')?.addEventListener('click', () => { resumeAudioContextFromGesture(); stepChannel(-1); });
        document.getElementById('nf-sat-ch-up')?.addEventListener('click', () => { resumeAudioContextFromGesture(); stepChannel(1); });
        document.getElementById('nf-sat-fs-mute')?.addEventListener('click', toggleMute);
        document.getElementById('nf-sat-ads-toggle')?.addEventListener('click', toggleCommercials);
        document.getElementById('nf-sat-fs-ads-toggle')?.addEventListener('click', toggleCommercials);
        document.getElementById('nf-sat-mob-ads')?.addEventListener('click', toggleCommercials);
        document.getElementById('nf-sat-cc-toggle')?.addEventListener('click', toggleCaptions);
        document.getElementById('nf-sat-fs-cc-toggle')?.addEventListener('click', toggleCaptions);
        document.getElementById('nf-sat-mob-cc')?.addEventListener('click', toggleCaptions);
        document.getElementById('nf-sat-eq-toggle')?.addEventListener('click', toggleAudioEq);
        document.getElementById('nf-sat-fs-eq-toggle')?.addEventListener('click', toggleAudioEq);
        document.getElementById('nf-sat-mob-eq')?.addEventListener('click', toggleAudioEq);
        document.getElementById('nf-sat-fs-rotate')?.addEventListener('click', (e) => {
            e.stopPropagation();
            sat.iosRotated = !sat.iosRotated;
            const shell = document.getElementById('nf-sat-shell');
            if (shell) shell.classList.toggle('is-ios-rotated', sat.iosRotated);
            e.currentTarget.classList.toggle('eq-on', sat.iosRotated);
        });

        // Mobile channel surfing remote & bottom nav events
        document.getElementById('nf-sat-mob-ch-down')?.addEventListener('click', () => { resumeAudioContextFromGesture(); stepChannel(-1); });
        document.getElementById('nf-sat-mob-ch-up')?.addEventListener('click', () => { resumeAudioContextFromGesture(); stepChannel(1); });
        document.getElementById('nf-sat-mob-now')?.addEventListener('click', switchToFullscreen);
        document.getElementById('nf-sat-mob-exit')?.addEventListener('click', () => close(false));
        document.getElementById('nf-sat-mob-view')?.addEventListener('click', () => {
            sat.mobileView = sat.mobileView === 'grid' ? 'cards' : 'grid';
            setButtonLabel(document.getElementById('nf-sat-mob-view'), sat.mobileView === 'grid' ? 'Cards' : 'Grid');
            const wrap = document.getElementById('nf-sat-grid-wrap');
            if (wrap) wrap.classList.toggle('mobile-grid-mode', sat.mobileView === 'grid');
        });
        document.getElementById('nf-sat-mob-search')?.addEventListener('input', (e) => {
            sat.searchQuery = e.target.value || '';
            renderEpgGrid();
        });
        document.getElementById('nf-sat-season-jump')?.addEventListener('click', () => {
            const seasonal = sat.channels.find(c => c.number === 239);
            if (seasonal) {
                if (sat.filteredCategory !== 'All' && sat.filteredCategory !== seasonal.category) {
                    sat.filteredCategory = 'All';
                    document.querySelectorAll('[data-sat-cat]').forEach(b => b.classList.toggle('active', b.dataset.satCat === 'All'));
                    renderEpgGrid();
                }
                sat.selectedChannelId = seasonal.id;
                highlightSelectedRow(true);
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

        document.getElementById('nf-sat-unmute-pill')?.addEventListener('click', (e) => {
            e.stopPropagation();
            sat.autoMutedByBrowser = false;
            sat.muted = false;
            const v = document.getElementById('nf-sat-video');
            if (v) {
                v.muted = false;
                if (v.paused) v.play().catch(() => {});
            }
            resumeAudioContextFromGesture();
            syncMuteButtons();
            e.currentTarget.style.display = 'none';
        });

        document.getElementById('nf-sat-osd-nextch')?.addEventListener('click', (e) => {
            e.stopPropagation();
            resumeAudioContextFromGesture();
            stepChannel(1);
        });

        let satSwipeOccurred = false;
        const videoBox = document.getElementById('nf-sat-video-box');
        videoBox?.addEventListener('click', (e) => {
            if (satSwipeOccurred) {
                satSwipeOccurred = false;
                return;
            }
            if (e.target.closest('button')) return;
            const v = document.getElementById('nf-sat-video');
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

        const stage = document.getElementById('nf-sat-stage');
        // Clicking anywhere on the stage OUTSIDE the OSD banner hides the OSD if visible (or shows it if hidden)
        stage?.addEventListener('click', (e) => {
            if (satSwipeOccurred) {
                satSwipeOccurred = false;
                return;
            }
            if (sat.mode !== 'fullscreen') return;
            if (e.target.closest('#nf-sat-osd') || e.target.closest('#nf-sat-video-box') || e.target.closest('button')) return;
            toggleOsd();
        });
        stage?.addEventListener('mousemove', (e) => {
            if (sat.mode === 'fullscreen' && e.pointerType !== 'touch' && window.matchMedia('(pointer: fine)').matches) {
                pulseOsd();
            }
        });

        // Mobile touch swipe channel surfing (left/right OR up/down in fullscreen, left/right on sticky mobile video!)
        // Non-passive touchmove prevents iOS Safari / WKWebView pull-to-refresh when swiping down to change channels!
        let touchStartX = null;
        let touchStartY = null;
        let touchOnStage = false;
        stage?.addEventListener('touchstart', (e) => {
            if (e.touches.length === 1 && !e.target.closest('button') && !e.target.closest('#nf-sat-osd')) {
                touchStartX = e.touches[0].clientX;
                touchStartY = e.touches[0].clientY;
                touchOnStage = true;
            } else {
                touchOnStage = false;
            }
        }, { passive: true });
        stage?.addEventListener('touchmove', (e) => {
            if (!touchOnStage || e.touches.length !== 1) return;
            if (sat.mode === 'fullscreen' || e.target.closest('#nf-sat-video-box')) {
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
                satSwipeOccurred = true;
                resumeAudioContextFromGesture();
                stepChannel(dx < 0 ? 1 : -1);
            } else if (sat.mode === 'fullscreen' && Math.abs(dy) > 55 && Math.abs(dy) > Math.abs(dx) * 1.25) {
                satSwipeOccurred = true;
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

    function switchToFullscreen() {
        if (sat.mode === 'fullscreen') return;
        sat.mode = 'fullscreen';
        if (sat.deps && typeof sat.deps.onHistoryPush === 'function') {
            sat.deps.onHistoryPush('sat-fs');
        }
        positionStageForMode(true);
        updateOsd(true);
    }

    function switchToGuide(fromHistoryPop = false) {
        if (sat.mode === 'guide') return;
        const isFromPop = fromHistoryPop === true;
        sat.mode = 'guide';
        sat.iosRotated = false;
        const shell = document.getElementById('nf-sat-shell');
        if (shell) shell.classList.remove('is-ios-rotated');
        const rotBtn = document.getElementById('nf-sat-fs-rotate');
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
        sat.selectedChannelId = nextCh.id;
        highlightSelectedRow(true);
        renderInfoPanel();
        tuneChannel(nextCh.id, sat.mode === 'fullscreen');
    }

    function randomSurf() {
        if (!sat.channels.length) return;
        const others = sat.channels.filter(c => c.id !== sat.tunedChannelId);
        const pool = others.length ? others : sat.channels;
        const pick = pool[Math.floor(Math.random() * pool.length)];
        sat.selectedChannelId = pick.id;
        highlightSelectedRow(true);
        renderInfoPanel();
        tuneChannel(pick.id, true);
    }

    function syncMuteButtons() {
        const fsBtn = document.getElementById('nf-sat-fs-mute');
        if (fsBtn) fsBtn.textContent = sat.muted ? 'Unmute' : 'Mute';
        const gBtn = document.getElementById('nf-sat-mute-guide');
        if (gBtn) gBtn.textContent = sat.muted ? 'Unmute Audio' : 'Mute Audio';
    }

    function syncTunedCardFromTuneData(data) {
        if (!data || !data.channel || !data.current) return;
        const card = document.querySelector(`.nf-sat-mcard[data-sat-mcard="${CSS.escape(data.channel.id)}"]`);
        if (!card) return;
        const cur = data.current;
        const titleEl = card.querySelector('.nf-sat-mcard-title');
        const epEl = card.querySelector('.nf-sat-mcard-ep');
        if (titleEl) titleEl.textContent = cur.title || data.channel.name;
        if (epEl) {
            const epText = [cur.episodeCode, cur.episodeTitle].filter(Boolean).join(' • ');
            epEl.textContent = epText || data.channel.name;
        }
    }

    function syncMobileNowBar() {
        const chEl = document.getElementById('nf-sat-mob-now-ch');
        const titleEl = document.getElementById('nf-sat-mob-now-title');
        if (!chEl || !titleEl || !sat.tuneData) return;
        const ch = sat.tuneData.channel;
        const cur = sat.tuneData.current;
        chEl.innerHTML = `<strong style="color:${esc(ch.badgeColor)}">${ch.number} ${esc(ch.callSign)}</strong>${cur.isCommercial ? ' <span class="nf-sat-mob-ad-dot">AD</span>' : ''}`;
        titleEl.textContent = cur.title + (cur.episodeCode ? ` • ${cur.episodeCode}` : '');
        syncTunedCardFromTuneData(sat.tuneData);
    }

    function toggleMute() {
        sat.muted = !sat.muted;
        const v = document.getElementById('nf-sat-video');
        if (v) v.muted = sat.muted;
        if (!sat.muted) resumeAudioContextFromGesture();
        syncMuteButtons();
    }

    function hideOsd() {
        const osd = document.getElementById('nf-sat-osd');
        clearTimeout(sat.osdTimer);
        sat.osdTimer = null;
        if (osd) osd.classList.remove('visible');
    }

    function toggleOsd() {
        const osd = document.getElementById('nf-sat-osd');
        if (!osd) return;
        if (osd.classList.contains('visible')) {
            hideOsd();
        } else {
            pulseOsd();
        }
    }

    function pulseOsd() {
        const osd = document.getElementById('nf-sat-osd');
        if (!osd) return;
        osd.classList.add('visible');
        clearTimeout(sat.osdTimer);
        sat.osdTimer = setTimeout(() => osd.classList.remove('visible'), 4600);
    }

    function showDigitHud(text) {
        const hud = document.getElementById('nf-sat-digit-hud');
        if (!hud) return;
        hud.textContent = text;
        hud.classList.add('visible');
        clearTimeout(showDigitHud._t);
        showDigitHud._t = setTimeout(() => hud.classList.remove('visible'), 1600);
    }

    function triggerTuneFlash(channelLabel) {
        const flash = document.getElementById('nf-sat-flash');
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
        sat.hlsLoadPromise = new Promise((resolve) => {
            const base = (sat.deps && sat.deps.getServerBase) ? sat.deps.getServerBase() : '';
            const s = document.createElement('script');
            s.src = `${base}/StreamUI/assets/hls.light.min.js`;
            s.async = true;
            const done = () => resolve(window.Hls || null);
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
        clearTimeout(sat.switchFallbackTimer);
        clearTimeout(sat.iosStallTimer);
        sat.switchFallbackTimer = null;
        sat.iosStallTimer = null;
        if (sat.hlsInstance) {
            try { sat.hlsInstance.destroy(); } catch { /* ignore */ }
            sat.hlsInstance = null;
        }
        const v = document.getElementById('nf-sat-video');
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
    // Live Broadcast Tuning (Real-Time Mid-Episode Seek + Commercial Breaks!)
    // ----------------------------------------------------------------------
    async function tuneChannel(channelId, goFullscreen = false, options = {}) {
        if (!sat.open) return;
        const silentSegment = !!(options && options.silentSegment);
        clearTimeout(sat.segmentTimer);
        clearTimeout(sat.fadeOutTimer);
        // Immediately wipe previous channel's captions so stale cues never linger on channel flip!
        clearCaptions();

        // Cancel any previous in-flight tune request so rapid channel surfing never races
        if (sat.tuneAbort) {
            sat.tuneAbort.abort();
            sat.tuneAbort = null;
        }
        const controller = new AbortController();
        sat.tuneAbort = controller;

        const videoBox = document.getElementById('nf-sat-video-box');
        if (videoBox && !silentSegment) videoBox.classList.add('switching');

        if (goFullscreen && sat.mode !== 'fullscreen') {
            sat.mode = 'fullscreen';
            if (sat.deps && typeof sat.deps.onHistoryPush === 'function') {
                sat.deps.onHistoryPush('sat-fs');
            }
            positionStageForMode(true);
        }

        if (sat.tunedChannelId && sat.tunedChannelId !== channelId) {
            sat.previousChannelId = sat.tunedChannelId;
        }
        sat.tunedChannelId = channelId;
        sat.selectedChannelId = channelId;
        highlightSelectedRow(!silentSegment);

        // Immediately flash target channel badge & OSD ONLY on explicit channel flips (never on auto ad transitions!)
        const quickCh = sat.channels.find(c => c.id === channelId);
        if (quickCh && !silentSegment) {
            triggerTuneFlash(`${quickCh.number}  ${quickCh.callSign}`);
        }

        try {
            let data = null;
            // Use pre-fetched next-channel tune JSON when fresh (< 8s) for ZERO network round-trip on channel surf!
            if (sat.prefetchedTune
                && sat.prefetchedTune.channelId === channelId
                && sat.prefetchedTune.commercials === sat.commercialsEnabled
                && (Date.now() - sat.prefetchedTune.fetchedAt) < 8000) {
                const elapsedSec = (Date.now() - sat.prefetchedTune.fetchedAt) / 1000;
                const pf = sat.prefetchedTune.data;
                sat.prefetchedTune = null;
                if (pf && pf.current && (pf.current.remainingSec || 0) > elapsedSec + 3) {
                    data = pf;
                    data.current.offsetSec = (data.current.offsetSec || 0) + elapsedSec;
                    data.current.remainingSec = Math.max(1, (data.current.remainingSec || 30) - elapsedSec);
                    if (data.current.playback) {
                        data.current.playback.offsetSec = (data.current.playback.offsetSec || 0) + elapsedSec;
                        data.current.playback.offsetTicks = Math.round(data.current.playback.offsetSec * 10000000);
                    }
                }
            }
            if (!data) {
                data = await sat.deps.apiFetch(`/StreamUI/tv/tune/${encodeURIComponent(channelId)}?commercials=${sat.commercialsEnabled ? 'true' : 'false'}&_t=${Date.now()}`, { signal: controller.signal, cache: 'no-store' });
            }
            if (!sat.open || sat.tunedChannelId !== channelId || controller.signal.aborted) return;
            sat.tuneData = data;

            // Video-first priority: launch the new broadcast video stream IMMEDIATELY before updating OSD, badges, captions, or guide!
            applyTunedBroadcast(data);

            requestAnimationFrame(() => {
                if (!sat.open || sat.tunedChannelId !== channelId) return;
                updateOsd(!silentSegment);
                syncMobileNowBar();
                syncNowLineAndAiring();
                renderInfoPanel();
                syncGuideIfTuneMismatched(data);
            });

            const nextMs = Math.max(1500, Math.min(3600000, Math.ceil((data.current.remainingSec || 30) * 1000) + 250));
            // Smooth 2012-2016 broadcast fade-to-black + audio dip ONLY when entering or leaving a commercial break
            // (never fade out in the middle of back-to-back commercials!)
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
        } catch {
            if (videoBox && sat.tunedChannelId === channelId) videoBox.classList.remove('switching');
        }
    }

    let lastMismatchSyncAt = 0;
    function syncGuideIfTuneMismatched(tuneData) {
        if (!tuneData || !tuneData.channel || !tuneData.current || !sat.channels.length) return;
        const cur = tuneData.current;
        if (cur.isCommercial) return;
        const cachedCh = sat.channels.find(c => c.id === tuneData.channel.id);
        if (!cachedCh) return;
        const nowMs = Date.now();
        const cachedNow = (cachedCh.programs || []).find(p => {
            const ps = new Date(p.clampedStartUtc || p.startUtc).getTime();
            const pe = new Date(p.clampedEndUtc || p.endUtc).getTime();
            return ps <= nowMs && pe > nowMs;
        }) || cachedCh.nowPlaying;

        const titleMismatch = !cachedNow
            || (cachedNow.title || '') !== (cur.title || '')
            || (cachedNow.episodeCode || '') !== (cur.episodeCode || '');

        if (titleMismatch && (Date.now() - lastMismatchSyncAt) > 5000) {
            lastMismatchSyncAt = Date.now();
            refreshGuide().then(() => {
                if (sat.open) {
                    renderEpgGrid();
                    renderInfoPanel();
                    highlightSelectedRow(false);
                }
            });
        }
    }

    function renderStationBumperCard(data, base) {
        const video = document.getElementById('nf-sat-video');
        const bumper = document.getElementById('nf-sat-bumper');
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
            <div class="nf-sat-bumper-bg" style="${bgImg ? `background-image:url('${esc(bgImg)}')` : ''}"></div>
            <div class="nf-sat-bumper-card">
                <div class="nf-sat-bumper-kicker">YOU'RE WATCHING &bull; CH ${data.channel.number}</div>
                <div class="nf-sat-bumper-call" style="color:${esc(data.channel.badgeColor)}">${esc(data.channel.callSign)} HD</div>
                <div class="nf-sat-bumper-sub">${esc(data.channel.name)}</div>
                <div class="nf-sat-bumper-next">
                    <span>COMING UP NEXT</span>
                    <strong>${esc(upNextTitle)}</strong>
                </div>
                <div class="nf-sat-bumper-timer">
                    Returns in <strong id="nf-sat-bumper-countdown" data-end-ms="${endMs}">${fmtCountdown(cur.remainingSec || 10)}</strong>
                </div>
            </div>
        `;
        bumper.classList.add('active');
        document.getElementById('nf-sat-video-box')?.classList.remove('switching');
    }

    function attachSharedHlsStream(video, sharedUrl, cur) {
        sat.usingServerEq = true;
        applyAudioEqMode();
        if (isIosDevice()) {
            video.src = sharedUrl;
            attachSeekAndPlay(video, 0, false, { sharedStream: true });
            return true;
        }
        if (window.Hls && window.Hls.isSupported()) {
            attachSeekAndPlay(video, 0, false, { skipLoad: true, sharedStream: true });
            const hls = new window.Hls({
                enableWorker: true,
                lowLatencyMode: false,
                startPosition: -1,
                liveSyncDurationCount: 3,
                liveMaxLatencyDurationCount: 6,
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
                    hls.loadSource(sharedUrl);
                }
            });
            hls.on(window.Hls.Events.ERROR, (_evt, errData) => {
                if (!errData || !errData.fatal || !sat.open || sat.hlsInstance !== hls) return;
                if (errData.type === window.Hls.ErrorTypes.MEDIA_ERROR && !mediaRecovered) {
                    mediaRecovered = true;
                    try { hls.recoverMediaError(); return; } catch { /* fall through */ }
                }
                cur._disableSharedStream = true;
                applyTunedBroadcast(sat.tuneData);
            });
            hls.attachMedia(video);
            return true;
        }
        sat.usingServerEq = false;
        applyAudioEqMode();
        return false;
    }

    function applyTunedBroadcast(data) {
        if (!sat.open) {
            stopActiveVideo(true);
            return;
        }
        const video = document.getElementById('nf-sat-video');
        const bumper = document.getElementById('nf-sat-bumper');
        const bug = document.getElementById('nf-sat-bug');
        const adPill = document.getElementById('nf-sat-ad-pill');
        const pipCh = document.getElementById('nf-sat-pip-ch');
        if (!video || !bumper) return;

        const base = sat.deps.getServerBase();
        const token = sat.deps.getToken();
        const cur = data.current;
        const pb = cur.playback || {};
        const shared = cur.sharedStream || null;

        if (bug) {
            bug.innerHTML = `<span style="color:${esc(data.channel.badgeColor)}">${esc(data.channel.callSign)}</span> <span class="nf-sat-bug-hd">HD</span>`;
        }
        if (pipCh) {
            pipCh.textContent = `${data.channel.number} ${data.channel.callSign}`;
        }

        // Immediately hide & pause the previous segment's video frame AND kill any stale Jellyfin FFmpeg transcode
        // (keep src intact until reassigned so iOS Safari never flashes the empty-video white/black play button!)
        const videoBox = document.getElementById('nf-sat-video-box');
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
                    ? `<span class="nf-sat-ad-pill-tag">${esc(kindTag)}</span><span class="nf-sat-ad-pill-show">Currently Watching: ${esc(watchingShow)}</span>`
                    : `<span class="nf-sat-ad-pill-tag">${esc(kindTag)}</span>`;
            }

            if ((pb.kind === 'file' || pb.kind === 'trailer') && !pb._commercialFailed) {
                bumper.classList.remove('active');
                bumper.innerHTML = '';
                video.style.display = 'block';
                video.muted = sat.muted;
                ensureAudioEq(video);

                // Route commercials through the shared broadcast-EQ HLS stream when Vol EQ is ON so commercials match show loudness on iOS & all devices!
                if (sat.eqEnabled && shared && shared.url && !cur._disableSharedStream) {
                    resetAudioAgcForNewChannel();
                    if (attachSharedHlsStream(video, `${base}${shared.url}`, cur)) {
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
                    video.src = `${base}/Videos/${pb.trailerItemId}/stream?static=true&api_key=${encodeURIComponent(token)}`;
                    attachSeekAndPlay(video, pb.offsetSec || 0, true);
                    return;
                }
            }

            // Built-in 2012 Cable Station Bumper Card (when no local commercial files configured or codec unsupported)
            sat.usingServerEq = false;
            renderStationBumperCard(data, base);
            return;
        }

        // Case 2: Live Show / Movie Broadcast (Exact Mid-Episode Offset!)
        if (adPill) adPill.style.display = 'none';
        bumper.classList.remove('active');
        bumper.innerHTML = '';
        video.style.display = 'block';
        video.muted = sat.muted;
        ensureAudioEq(video);

        const prefSub = pickPreferredSubtitle(pb);
        const burnInSubs = !!(sat.captionsEnabled && prefSub && (!prefSub.isText || sat.burnInFallbackItemId === pb.itemId));
        const ios = isIosDevice();

        // Shared on-demand per-channel HLS stream with server-side broadcast audio EQ:
        // Used on ALL devices (iOS, Android, tablets, Desktop) when Vol EQ is ON and no image subtitle burn-in is needed!
        // 2nd+ viewers on the same channel join in 0ms with 0 extra GPU load, and iOS gets identical broadcast loudness EQ!
        if (sat.eqEnabled && !burnInSubs && shared && shared.url && !cur._disableSharedStream) {
            sat.captionDirectPlay = false;
            sat.captionBaseOffsetSec = Number(shared.baseOffsetSec ?? pb.offsetSec ?? 0);
            resetAudioAgcForNewChannel();
            if (attachSharedHlsStream(video, `${base}${shared.url}`, cur)) {
                setTimeout(() => {
                    if (sat.open && sat.tuneData === data) {
                        loadCaptionsForCurrentTune(data, false);
                    }
                }, 120);
                return;
            }
        }

        // Fallback / Vol EQ OFF / Burn-in Subtitles path: proven Jellyfin per-viewer Direct Play or live.m3u8
        sat.usingServerEq = false;
        applyAudioEqMode();
        resetAudioAgcForNewChannel();

        const canDirect = ios ? !!(pb.iosDirectPlay) : !!(pb.directPlay);
        const useDirectPlay = !!(canDirect && !burnInSubs);
        // WAN-friendly bitrate caps: <= 5 Mbps remuxes at 0% GPU/CPU; heavy > 5 Mbps movies/shows cap at 2.5 Mbps!
        const targetBitrate = pb.needsBitrateCap ? '2500000' : '5000000';
        // Direct Play (.mp4) reports absolute episode video.currentTime (0..duration);
        // live.m3u8 (iOS + hls.js Desktop/Android) and stream.mp4 both start FFmpeg directly at StartTimeTicks (relative timeline from 0).
        const usesAbsoluteTimeline = useDirectPlay;
        sat.captionDirectPlay = usesAbsoluteTimeline;
        sat.captionBaseOffsetSec = Number(pb.offsetSec || 0);

        if (useDirectPlay) {
            video.src = `${base}/Videos/${pb.itemId}/stream?static=true&api_key=${encodeURIComponent(token)}`;
            attachSeekAndPlay(video, pb.offsetSec || 0, true);
        } else if (ios) {
            // iOS AVPlayer: live.m3u8 with StartTimeTicks starts ONE single FFmpeg directly at live offset (0-segment IS live time!).
            // For 'hev1' HEVC MP4s, 10-bit H.264, DV Profile 7, or post-break resumes, force clean VAAPI H.264
            // transcode so Apple AVPlayer never silently stalls on missing hvcC global headers!
            const forceH264 = !!(pb.iosNeedsTranscode || pb._iosForceH264);
            const psid = `nftv_${Date.now().toString(36)}_${Math.random().toString(36).slice(2, 7)}`;
            sat.activePlaySessionId = psid;
            sat.activeDeviceId = 'nf_sat_ios';
            const params = new URLSearchParams({
                DeviceId: 'nf_sat_ios',
                VideoCodec: forceH264 ? 'h264' : 'hevc,h264',
                AudioCodec: 'aac',
                AudioBitrate: '192000',
                VideoBitrate: targetBitrate,
                MaxWidth: '1920',
                TranscodingMaxAudioChannels: '2',
                SegmentContainer: 'mp4',
                SegmentLength: '1',
                MinSegments: '1',
                EnableAutoStreamCopy: 'true',
                AllowVideoStreamCopy: (cur.isResumeAfterBreak || burnInSubs || forceH264) ? 'false' : 'true',
                AllowAudioStreamCopy: 'true',
                BreakOnNonKeyFrames: 'true',
                StartTimeTicks: String(pb.offsetTicks || 0),
                PlaySessionId: psid,
                ApiKey: token
            });
            if (pb.mediaSourceId) params.set('MediaSourceId', pb.mediaSourceId);
            if (typeof pb.audioStreamIndex === 'number') {
                params.set('AudioStreamIndex', String(pb.audioStreamIndex));
            }
            if (burnInSubs) {
                params.set('SubtitleStreamIndex', String(prefSub.index));
                params.set('SubtitleMethod', 'Encode');
            }
            video.src = `${base}/Videos/${pb.itemId}/live.m3u8?${params.toString()}`;
            attachSeekAndPlay(video, 0, false, { iosHlsRemux: !forceH264 });
        } else if (window.Hls && window.Hls.isSupported() && !pb._forceMp4) {
            // Laptop / Desktop / Android: 1-second live.m3u8 via self-hosted hls.js (starts in ~1s instead of waiting on 5s MP4 fragments,
            // uses hardware HEVC stream-copy when browser supports 10-bit HEVC MSE, and cushions 18s for smooth playback states away!).
            const psid = `nftv_${Date.now().toString(36)}_${Math.random().toString(36).slice(2, 7)}`;
            sat.activePlaySessionId = psid;
            sat.activeDeviceId = 'nf_sat_web';
            const useHevc = supportsHevc10Mse() && !pb._forceH264;
            const params = new URLSearchParams({
                DeviceId: 'nf_sat_web',
                VideoCodec: useHevc ? 'hevc,h264' : 'h264',
                AudioCodec: 'aac',
                AudioBitrate: '192000',
                VideoBitrate: targetBitrate,
                MaxWidth: '1920',
                TranscodingMaxAudioChannels: '2',
                SegmentContainer: 'mp4',
                SegmentLength: '1',
                MinSegments: '1',
                EnableAutoStreamCopy: 'true',
                AllowVideoStreamCopy: (cur.isResumeAfterBreak || burnInSubs) ? 'false' : 'true',
                AllowAudioStreamCopy: 'true',
                BreakOnNonKeyFrames: 'true',
                StartTimeTicks: String(pb.offsetTicks || 0),
                PlaySessionId: psid,
                ApiKey: token
            });
            if (pb.mediaSourceId) params.set('MediaSourceId', pb.mediaSourceId);
            if (typeof pb.audioStreamIndex === 'number') {
                params.set('AudioStreamIndex', String(pb.audioStreamIndex));
            }
            if (burnInSubs) {
                params.set('SubtitleStreamIndex', String(prefSub.index));
                params.set('SubtitleMethod', 'Encode');
            }
            const hlsUrl = `${base}/Videos/${pb.itemId}/live.m3u8?${params.toString()}`;
            attachSeekAndPlay(video, 0, false, { skipLoad: true });
            const hls = new window.Hls({
                enableWorker: true,
                lowLatencyMode: false,
                startPosition: 0,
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
                    hls.loadSource(hlsUrl);
                }
            });
            hls.on(window.Hls.Events.ERROR, (_evt, errData) => {
                if (!errData || !errData.fatal || !sat.open || sat.hlsInstance !== hls) return;
                if (errData.type === window.Hls.ErrorTypes.MEDIA_ERROR && !mediaRecovered) {
                    mediaRecovered = true;
                    try { hls.recoverMediaError(); return; } catch { /* fall through */ }
                }
                if (useHevc && !pb._forceH264) {
                    pb._forceH264 = true;
                    applyTunedBroadcast(sat.tuneData);
                } else {
                    pb._forceMp4 = true;
                    applyTunedBroadcast(sat.tuneData);
                }
            });
            hls.attachMedia(video);
        } else {
            // Fallback: stream.mp4 at exact StartTimeTicks (used only if hls.js is unavailable or hits a fatal error)
            const psid = `nftv_${Date.now().toString(36)}_${Math.random().toString(36).slice(2, 7)}`;
            sat.activePlaySessionId = psid;
            sat.activeDeviceId = 'nf_sat_web';
            const params = new URLSearchParams({
                DeviceId: 'nf_sat_web',
                VideoCodec: 'h264',
                AudioCodec: 'aac',
                AudioBitrate: '192000',
                VideoBitrate: targetBitrate,
                MaxWidth: '1920',
                TranscodingMaxAudioChannels: '2',
                EnableAutoStreamCopy: 'true',
                AllowVideoStreamCopy: (cur.isResumeAfterBreak || burnInSubs) ? 'false' : 'true',
                AllowAudioStreamCopy: 'true',
                StartTimeTicks: String(pb.offsetTicks || 0),
                PlaySessionId: psid,
                api_key: token
            });
            if (pb.mediaSourceId) params.set('MediaSourceId', pb.mediaSourceId);
            if (typeof pb.audioStreamIndex === 'number') {
                params.set('AudioStreamIndex', String(pb.audioStreamIndex));
            }
            if (burnInSubs) {
                params.set('SubtitleStreamIndex', String(prefSub.index));
                params.set('SubtitleMethod', 'Encode');
            }
            video.src = `${base}/Videos/${pb.itemId}/stream.mp4?${params.toString()}`;
            attachSeekAndPlay(video, 0, false);
        }
        setTimeout(() => {
            if (sat.open && sat.tuneData === data) {
                loadCaptionsForCurrentTune(data, usesAbsoluteTimeline);
            }
        }, 120);
    }

    function attachSeekAndPlay(video, offsetSec, shouldSeek, opts = {}) {
        if (!sat.open) {
            stopActiveVideo(true);
            return;
        }
        const skipLoad = !!(opts && opts.skipLoad);
        const iosHlsRemux = !!(opts && opts.iosHlsRemux);
        const isSharedStream = !!(opts && opts.sharedStream);
        const myToken = ++sat.switchToken;
        const videoBox = document.getElementById('nf-sat-video-box');
        let seekApplied = false;
        let switched = false;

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
            clearTimeout(sat.switchFallbackTimer);
            clearTimeout(sat.iosStallTimer);
            sat.switchFallbackTimer = null;
            sat.iosStallTimer = null;
            if (videoBox) videoBox.classList.remove('switching');
            triggerBroadcastFadeIn(0.48);
            scheduleNextChannelPrefetch();
        };

        const attemptPlay = () => {
            if (!isCurrent()) return;
            video.muted = sat.muted;
            if (!sat.muted && sat.audioGraph && sat.audioGraph.ctx.state === 'suspended') {
                sat.audioGraph.ctx.resume().catch(() => {});
            }
            video.play().then(() => {
                if (!isCurrent()) return;
                const pill = document.getElementById('nf-sat-unmute-pill');
                if (pill && !sat.muted) pill.style.display = 'none';
                if (video.readyState >= 2) finishSwitch();
            }).catch((err) => {
                if (!isCurrent()) return;
                // Only auto-mute if browser genuinely blocked unmuted autoplay (NEVER on AbortError!)
                if (err && err.name === 'NotAllowedError') {
                    const pill = document.getElementById('nf-sat-unmute-pill');
                    if (!video.muted) {
                        sat.muted = true;
                        sat.autoMutedByBrowser = true;
                        video.muted = true;
                        syncMuteButtons();
                        if (pill) {
                            pill.innerHTML = '&#128263; Tap for Sound';
                            pill.style.display = 'inline-flex';
                        }
                        video.play().then(() => {
                            if (isCurrent() && video.readyState >= 2) finishSwitch();
                        }).catch(() => {
                            // Even muted autoplay blocked (e.g. iOS Low Power Mode): show tap-to-play pill cleanly
                            if (isCurrent() && pill) {
                                pill.innerHTML = '&#9654; Tap to Play';
                                pill.style.display = 'inline-flex';
                            }
                        });
                    } else if (pill) {
                        pill.innerHTML = '&#9654; Tap to Play';
                        pill.style.display = 'inline-flex';
                    }
                }
            });
        };

        const onLoaded = () => {
            if (!isCurrent()) return;
            applyTargetSeek();
            // Suppress any built-in browser/container textTracks so only our custom synced overlay renders
            if (video.textTracks) {
                for (let i = 0; i < video.textTracks.length; i++) {
                    video.textTracks[i].mode = 'disabled';
                }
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
            if (!switched && !video.paused && video.readyState >= 2) finishSwitch();
            renderCaptionCueForTime();
        };
        video.onplaying = () => {
            if (!isCurrent()) return;
            applyTargetSeek();
            renderCaptionCueForTime();
            if (sat.audioGraph && sat.audioGraph.ctx.state === 'suspended') {
                sat.audioGraph.ctx.resume().catch(() => {});
            }
            finishSwitch();
        };
        // Seamless auto-advance when a commercial or act finishes — wait past exact endUtc so we never re-tune the finishing clip!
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
        video.onerror = () => {
            if (!isCurrent()) return;
            const cur = sat.tuneData && sat.tuneData.current;
            const pb = cur && cur.playback;
            if (!cur || !pb) return;
            if (isSharedStream && !cur._disableSharedStream) {
                cur._disableSharedStream = true;
                applyTunedBroadcast(sat.tuneData);
                return;
            }
            if (cur.isCommercial) {
                pb._commercialFailed = true;
                renderStationBumperCard(sat.tuneData, sat.deps.getServerBase());
                return;
            }
            if (isIosDevice()) {
                if (pb.iosDirectPlay) {
                    pb.iosDirectPlay = false;
                    applyTunedBroadcast(sat.tuneData);
                    return;
                }
                if (!pb.iosNeedsTranscode && !pb._iosForceH264) {
                    pb._iosForceH264 = true;
                    applyTunedBroadcast(sat.tuneData);
                    return;
                }
            } else if (pb.directPlay) {
                pb.directPlay = false;
                applyTunedBroadcast(sat.tuneData);
                return;
            }
        };

        // Silent-stall watchdog for shared stream or iOS HLS remux: automatically falls back if AVPlayer stalls without firing onerror!
        clearTimeout(sat.iosStallTimer);
        sat.iosStallTimer = null;
        if (isSharedStream || iosHlsRemux) {
            sat.iosStallTimer = setTimeout(() => {
                if (!isCurrent() || switched) return;
                if (video.readyState < 2 || (video.currentTime === 0 && video.paused)) {
                    const cur = sat.tuneData && sat.tuneData.current;
                    const pb = cur && cur.playback;
                    if (isSharedStream && cur && !cur._disableSharedStream) {
                        cur._disableSharedStream = true;
                        applyTunedBroadcast(sat.tuneData);
                    } else if (pb && !pb._iosForceH264) {
                        pb._iosForceH264 = true;
                        applyTunedBroadcast(sat.tuneData);
                    }
                }
            }, isSharedStream ? 7000 : 4500);
        }

        if (!skipLoad) {
            video.load();
            // On iOS Safari, invoking play() immediately after load() keeps the media element actively loading HLS
            // instead of stalling at HAVE_NOTHING waiting for loadedmetadata!
            if (isIosDevice()) {
                attemptPlay();
            }
        }
    }

    function scheduleNextChannelPrefetch() {
        clearTimeout(sat.prefetchTimer);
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
                const data = await sat.deps.apiFetch(`/StreamUI/tv/tune/${encodeURIComponent(nextCh.id)}?commercials=${commercials ? 'true' : 'false'}&_t=${Date.now()}`, { cache: 'no-store' });
                if (sat.open && data && data.current) {
                    sat.prefetchedTune = { channelId: nextCh.id, commercials, fetchedAt: Date.now(), data };
                }
            } catch { /* silent prefetch */ }
        }, 2500);
    }

    function updateOsd(shouldPulse = true) {
        const info = document.getElementById('nf-sat-osd-info');
        if (!info || !sat.tuneData) return;
        const ch = sat.tuneData.channel;
        const cur = sat.tuneData.current;
        const up = sat.tuneData.upNext;
        const epSub = (cur.episodeCode || cur.episodeTitle)
            ? `${cur.episodeCode ? esc(cur.episodeCode) + ' &bull; ' : ''}${esc(cur.episodeTitle || '')}`
            : '';

        info.innerHTML = `
            <div class="nf-sat-osd-ch-badge" style="border-color:${esc(ch.badgeColor)}">
                <div class="nf-sat-osd-num">${ch.number}</div>
                <div class="nf-sat-osd-call" style="color:${esc(ch.badgeColor)}">${esc(ch.callSign)}</div>
            </div>
            <div class="nf-sat-osd-meta">
                <div class="nf-sat-osd-title-row">
                    <span class="nf-sat-osd-title">${esc(cur.title)}</span>
                    <span class="nf-sat-hd-tag">HD</span>
                    ${cur.officialRating ? `<span class="nf-sat-meta-tag">${esc(cur.officialRating)}</span>` : ''}
                    ${cur.isCommercial ? `<span class="nf-sat-ad-tag">AD BREAK</span>` : ''}
                </div>
                ${epSub ? `<div class="nf-sat-osd-ep">${epSub}</div>` : ''}
                <div class="nf-sat-osd-progress-row">
                    <span>${fmtTime(cur.programStartUtc)}</span>
                    <div class="nf-sat-progress"><div class="nf-sat-progress-fill" style="width:${Math.round(cur.progressPct || 0)}%"></div></div>
                    <span>${fmtTime(cur.programEndUtc)}</span>
                </div>
                ${up ? `<div class="nf-sat-osd-next"><strong>UP NEXT:</strong> ${esc(up.title)}${up.episodeCode ? ' (' + esc(up.episodeCode) + ')' : ''} at ${fmtTime(up.startUtc)}</div>` : ''}
            </div>
        `;

        // Populate Next Channel Down preview card for landscape/wide OSD!
        const nextChEl = document.getElementById('nf-sat-osd-nextch');
        if (nextChEl) {
            const list = getFilteredChannels();
            const idx = list.findIndex(c => c.id === ch.id);
            const nextCh = list.length > 1 ? list[(idx + 1 + list.length) % list.length] : null;
            if (nextCh) {
                const nowMs = Date.now();
                const progs = nextCh.programs || [];
                const np = nextCh.nowPlaying || progs.find(p => new Date(p.clampedStartUtc || p.startUtc).getTime() <= nowMs && new Date(p.clampedEndUtc || p.endUtc).getTime() > nowMs) || progs[0];
                const npTitle = (np && np.title) || nextCh.name;
                const npEp = np && np.episodeCode ? ` (${np.episodeCode})` : '';
                nextChEl.style.display = '';
                nextChEl.innerHTML = `
                    <div class="nf-sat-nextch-kicker">NEXT CH &#9660; &bull; <strong style="color:${esc(nextCh.badgeColor)}">${nextCh.number} ${esc(nextCh.callSign)}</strong></div>
                    <div class="nf-sat-nextch-title">${esc(npTitle)}${esc(npEp)}</div>
                `;
            } else {
                nextChEl.style.display = 'none';
            }
        }

        if (sat.mode === 'fullscreen' && shouldPulse) pulseOsd();
    }

    window.NF_SAT_TV = {
        open,
        close,
        isOpen: () => sat.open,
        isFullscreen: () => sat.open && sat.mode === 'fullscreen',
        exitFullscreen: (fromPop = false) => switchToGuide(fromPop)
    };
})();
