/* ==========================================================================
   Jellyfin Stream UI Plugin - Modern Cinema Streaming Client Application
   - Smooth micro-animations, radii, shadows & fades
   - Unified Continue Watching + Next Up + Remove from Row
   - In-Player "Next Episode" Countdown Overlay (inside #/video)
   - Curated Categories, "Because You Watched", and Explore All Modal
   - Zero external dependencies; native Web / iOS / Android WebView support
   ========================================================================== */
(function () {
    'use strict';

    if (window.__NF_UI_INITIALIZED__) return;
    window.__NF_UI_INITIALIZED__ = true;

    const CLASSIC_KEY = 'nf_classic_mode';
    const LIKED_KEY = 'nf_liked_ids';
    const DISMISSED_CW_PREFIX = 'nf_dismissed_cw_';
    const TRACK_PREFS_KEY = 'nf_track_prefs_v1';

    // ----------------------------------------------------------------------
    // Inline Crisp SVG Icons
    // ----------------------------------------------------------------------
    const ICONS = {
        play: '<svg width="19" height="19" viewBox="0 0 24 24" fill="currentColor"><path d="M5 3.868v16.264c0 1.24 1.356 2.002 2.416 1.358l13.213-8.132a1.59 1.59 0 0 0 0-2.716L7.416 2.51C6.356 1.866 5 2.628 5 3.868z"/></svg>',
        info: '<svg width="19" height="19" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><line x1="12" y1="16" x2="12" y2="12"/><line x1="12" y1="8" x2="12.01" y2="8"/></svg>',
        plus: '<svg width="19" height="19" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round"><line x1="12" y1="5" x2="12" y2="19"/><line x1="5" y1="12" x2="19" y2="12"/></svg>',
        check: '<svg width="19" height="19" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"><polyline points="20 6 9 17 4 12"/></svg>',
        thumbUp: '<svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M14 9V5a3 3 0 0 0-3-3l-4 9v11h11.28a2 2 0 0 0 2-1.7l1.38-9a2 2 0 0 0-2-2.3H14z"/><path d="M7 22H4a2 2 0 0 1-2-2v-7a2 2 0 0 1 2-2h3"/></svg>',
        thumbUpFill: '<svg width="17" height="17" viewBox="0 0 24 24" fill="currentColor" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M14 9V5a3 3 0 0 0-3-3l-4 9v11h11.28a2 2 0 0 0 2-1.7l1.38-9a2 2 0 0 0-2-2.3H14z"/><path d="M7 22H4a2 2 0 0 1-2-2v-7a2 2 0 0 1 2-2h3"/></svg>',
        chevronDown: '<svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"><polyline points="6 9 12 15 18 9"/></svg>',
        chevronLeft: '<svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 18 9 12 15 6"/></svg>',
        chevronRight: '<svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 18 15 12 9 6"/></svg>',
        search: '<svg width="19" height="19" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.3" stroke-linecap="round"><circle cx="11" cy="11" r="7"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>',
        bell: '<svg width="19" height="19" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M18 8A6 6 0 0 0 6 8c0 7-3 9-3 9h18s-3-2-3-9"/><path d="M13.73 21a2 2 0 0 1-3.46 0"/></svg>',
        volumeOff: '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><line x1="23" y1="9" x2="17" y2="15"/><line x1="17" y1="9" x2="23" y2="15"/></svg>',
        volumeOn: '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/><path d="M19.07 4.93a10 10 0 0 1 0 14.14"/></svg>',
        replay: '<svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polyline points="1 4 1 10 7 10"/><path d="M3.51 15a9 9 0 1 0 2.13-9.36L1 10"/></svg>',
        close: '<svg width="19" height="19" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linecap="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>',
        closeSmall: '<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linecap="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>',
        home: '<svg width="21" height="21" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M3 9.5L12 3l9 6.5V20a1 1 0 0 1-1 1h-5.5v-6.5h-5V21H4a1 1 0 0 1-1-1V9.5z"/></svg>',
        flame: '<svg width="21" height="21" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M8.5 14.5A2.5 2.5 0 0 0 11 12c0-1.38-.5-2-1-3-1.072-2.143-.224-4.054 2-6 .5 2.5 2 4.9 4 6.5 2 1.6 3 3.5 3 5.5a7 7 0 1 1-14 0c0-1.153.433-2.294 1-3a2.5 2.5 0 0 0 2.5 2.5z"/></svg>',
        bookmark: '<svg width="21" height="21" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M19 21l-7-5-7 5V5a2 2 0 0 1 2-2h10a2 2 0 0 1 2 2z"/></svg>',
        grid: '<svg width="21" height="21" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="3" width="7" height="7"/><rect x="14" y="3" width="7" height="7"/><rect x="14" y="14" width="7" height="7"/><rect x="3" y="14" width="7" height="7"/></svg>',
        tv: '<svg width="21" height="21" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><rect x="2" y="7" width="20" height="14" rx="2"/><polyline points="17 2 12 7 7 2"/></svg>',
        eye: '<svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z"/><circle cx="12" cy="12" r="3"/></svg>',
        eyeCheck: '<svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.3" stroke-linecap="round" stroke-linejoin="round"><path d="M22 11.08V12a10 10 0 1 1-5.93-9.14"/><polyline points="22 4 12 14.01 9 11.01"/></svg>',
        film: '<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><rect x="2" y="2" width="20" height="20" rx="2.18"/><line x1="7" y1="2" x2="7" y2="22"/><line x1="17" y1="2" x2="17" y2="22"/><line x1="2" y1="12" x2="22" y2="12"/></svg>'
    };

    // Curated Categories (mapped dynamically to library genres/types)
    const CURATED_CATEGORIES = [
        {
            id: 'binge-tv',
            title: 'Binge-Worthy TV Shows',
            match: (item) => item.Type === 'Series'
        },
        {
            id: 'mind-bending-scifi',
            title: 'Mind-Bending Sci-Fi & Fantasy',
            match: (item) => hasAnyGenre(item, ['Science Fiction', 'Sci-Fi', 'Sci-Fi & Fantasy', 'Fantasy'])
        },
        {
            id: 'action-adventure',
            title: 'Adrenaline-Pumping Action & Adventure',
            match: (item) => hasAnyGenre(item, ['Action', 'Adventure', 'Action & Adventure'])
        },
        {
            id: 'crime-thrillers',
            title: 'Gritty Crime & Thrillers',
            match: (item) => hasAnyGenre(item, ['Crime', 'Thriller', 'Mystery'])
        },
        {
            id: 'acclaimed-dramas',
            title: 'Award-Winning Dramas',
            match: (item) => hasAnyGenre(item, ['Drama', 'History', 'War']) && (item.CommunityRating || 0) >= 7.5
        },
        {
            id: 'animation-anime',
            title: 'Animation & Anime',
            match: (item) => hasAnyGenre(item, ['Animation', 'Anime'])
        },
        {
            id: 'comedies',
            title: 'Laugh-Out-Loud Comedies',
            match: (item) => hasAnyGenre(item, ['Comedy'])
        },
        {
            id: 'horror-supernatural',
            title: 'Horror & Supernatural',
            match: (item) => hasAnyGenre(item, ['Horror'])
        },
        {
            id: 'docs-true',
            title: 'Documentaries & True Stories',
            match: (item) => hasAnyGenre(item, ['Documentary', 'History', 'Biography'])
        },
        {
            id: 'family-feelgood',
            title: 'Family & Feel-Good Favorites',
            match: (item) => hasAnyGenre(item, ['Family', 'Romance', 'Music'])
        }
    ];

    function hasAnyGenre(item, list) {
        const g = item.Genres || [];
        return list.some(target => g.some(x => x.toLowerCase() === target.toLowerCase()));
    }

    function loadLikedIds() {
        try {
            return new Set(JSON.parse(localStorage.getItem(LIKED_KEY) || '[]'));
        } catch {
            return new Set();
        }
    }

    function saveLikedIds(set) {
        try {
            localStorage.setItem(LIKED_KEY, JSON.stringify(Array.from(set)));
        } catch { /* ignore */ }
    }

    function loadTrackPrefs() {
        try {
            return JSON.parse(localStorage.getItem(TRACK_PREFS_KEY) || '{}') || {};
        } catch {
            return {};
        }
    }

    function saveTrackPref(mediaKey, patch) {
        if (!mediaKey) return;
        try {
            const all = loadTrackPrefs();
            all[mediaKey] = Object.assign({}, all[mediaKey] || {}, patch);
            const keys = Object.keys(all);
            if (keys.length > 250) {
                delete all[keys[0]];
            }
            localStorage.setItem(TRACK_PREFS_KEY, JSON.stringify(all));
        } catch { /* ignore */ }
    }

    function getTrackPref(item) {
        if (!item) return null;
        const all = loadTrackPrefs();
        return all[item.SeriesId] || all[item.Id] || null;
    }

    function getStreamsForItem(item) {
        if (!item) return { audio: [], subs: [] };
        const raw = (Array.isArray(item.MediaStreams) && item.MediaStreams.length)
            ? item.MediaStreams
            : (item.MediaSources && item.MediaSources[0] && Array.isArray(item.MediaSources[0].MediaStreams)
                ? item.MediaSources[0].MediaStreams
                : []);
        const audio = raw.filter(s => s && s.Type === 'Audio');
        const subs = raw.filter(s => s && s.Type === 'Subtitle');
        return { audio, subs };
    }

    function formatStreamOptionLabel(s, fallbackIdx) {
        if (!s) return `Track ${fallbackIdx + 1}`;
        if (s.DisplayTitle && s.DisplayTitle.trim()) return s.DisplayTitle.trim();
        const parts = [];
        if (s.Language) parts.push(s.Language.toUpperCase());
        if (s.Title) parts.push(s.Title);
        if (s.Codec) parts.push(s.Codec.toUpperCase());
        if (s.ChannelLayout) parts.push(s.ChannelLayout);
        else if (s.Channels) parts.push(`${s.Channels}ch`);
        return parts.length ? parts.join(' • ') : `Track ${fallbackIdx + 1}`;
    }

    function applyPreferredTracksToNativeDetails(activePage, pref) {
        if (!activePage || !pref) return;
        const pickOption = (sel, wantIndex, wantLang, wantLabel) => {
            if (!sel || !sel.options || !sel.options.length) return;
            const opts = Array.from(sel.options);
            let match = null;
            if (wantIndex !== undefined && wantIndex !== null && wantIndex !== '') {
                match = opts.find(o => String(o.value) === String(wantIndex));
            }
            if (!match && wantLabel) {
                const wl = wantLabel.toLowerCase();
                match = opts.find(o => (o.textContent || '').trim().toLowerCase() === wl);
            }
            if (!match && wantLang) {
                const wl = wantLang.toLowerCase();
                match = opts.find(o => (o.textContent || '').toLowerCase().includes(wl));
            }
            if (match && sel.value !== match.value) {
                sel.value = match.value;
                sel.dispatchEvent(new Event('change', { bubbles: true }));
            }
        };

        if (pref.audioIndex !== undefined && pref.audioIndex !== null) {
            const audioSel = activePage.querySelector('select.selectAudio, select[data-type="audio"], .selectAudioContainer select');
            pickOption(audioSel, pref.audioIndex, pref.audioLang, pref.audioLabel);
        }
        if (pref.subIndex !== undefined && pref.subIndex !== null) {
            const subSel = activePage.querySelector('select.selectSubtitles, select[data-type="subtitle"], .selectSubtitlesContainer select');
            if (String(pref.subIndex) === '-1') {
                pickOption(subSel, '-1', 'off', 'Off');
            } else {
                pickOption(subSel, pref.subIndex, pref.subLang, pref.subLabel);
            }
        }
    }

    function loadDismissedCwIds(uid) {
        if (!uid) return new Set();
        try {
            return new Set(JSON.parse(localStorage.getItem(`${DISMISSED_CW_PREFIX}${uid}`) || '[]'));
        } catch {
            return new Set();
        }
    }

    function saveDismissedCwIds(uid, set) {
        if (!uid) return;
        try {
            localStorage.setItem(`${DISMISSED_CW_PREFIX}${uid}`, JSON.stringify(Array.from(set)));
        } catch { /* ignore */ }
    }

    // ----------------------------------------------------------------------
    // Application State
    // ----------------------------------------------------------------------
    const state = {
        config: {
            enabled: true,
            brandName: 'STREAMUI',
            logoUrl: '',
            accentColor: '#E50914',
            trailerSourceMode: 'Auto',
            enableHeroTrailers: true,
            enableHoverTrailers: true,
            heroTrailerDelayMs: 2200,
            autoMuteTrailers: true,
            showTop10Row: true,
            showMatchScore: true,
            showRatings: true,
            allowClassicToggle: true,
            enableLiveTvMode: true,
            enableCommercialBreaks: true
        },
        user: null,
        active: false,
        loading: false,
        section: 'home', // home | shows | movies | new | mylist | search
        selectedGenre: '',
        searchQuery: '',
        searchResults: [],
        searchTypeFilter: 'all', // all | Movie | Series
        searchDebounceTimer: null,
        preSearchSection: 'home',
        preSearchGenre: '',
        tabScrollTop: {},        // section -> saved scrollTop
        heroPoolKey: '',
        heroAutoTimer: null,
        heroHovering: false,
        items: [],
        itemMap: new Map(), // Full-library O(1) lookup by ItemId
        top10: null,        // Real U.S. Top 10 matched in rank order against full library
        continueItems: [], // Unified Resume + Next Up deduplicated per series
        dismissedCwIds: new Set(),
        latestItems: [],
        becauseYouWatched: null, // { seedTitle, items: [] }
        favoriteIds: new Set(),
        likedIds: loadLikedIds(),
        genres: [],
        rowRegistry: new Map(), // rowKey -> { title, items }
        discoverySeed: Math.floor(Math.random() * 2147483647),
        heroPool: [],
        heroIndex: 0,
        heroMuted: true,
        heroTrailerTimer: null,
        heroCollapseTimer: null,
        heroTrailerActive: false,
        trailerCache: new Map(),
        hoverTimer: null,
        hoverLeaveTimer: null,
        hoverCloseTimer: null,
        hoverItemId: null,
        hoverTrackEl: null,
        hoverTrackScrollStart: 0,
        hoverOpenToken: 0,
        hoverMuted: true,
        modalItem: null,
        modalCloseTimer: null,
        modalMuted: true,
        modalTrailers: [],
        modalActiveTrailerIdx: 0,
        modalSeasons: [],
        modalSelectedSeasonId: null,
        modalEpisodes: [],
        modalSimilar: [],
        exploreState: null, // { title, items, sortBy }
        exploreCloseTimer: null,
        wasOnVideo: false,
        playedFromShell: false,
        returnedFromVideoAt: 0,
        returnModalState: null, // { itemId, seasonId } to restore Show Detail + Season when returning from playback
        uiHistoryDepth: 0,
        ignorePopUntil: 0,
        pendingAutoPlay: false,
        currentPlayingItemId: null,
        nextEpMonitorInterval: null,
        nextEpCloseTimer: null,
        nextEpData: null,
        nextEpDismissedForId: null,
        cwRefreshToken: 0,
        nextEpCountdownTimer: null,
        nextEpShowing: false,
        lastViewportMobile: window.innerWidth < 600
    };

    // ----------------------------------------------------------------------
    // Utility Helpers
    // ----------------------------------------------------------------------
    function esc(str) {
        if (str === null || str === undefined) return '';
        return String(str)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    function isMobileViewport() {
        return window.innerWidth < 600;
    }

    function isDesktopPointer() {
        return window.innerWidth >= 1024 && window.matchMedia && window.matchMedia('(hover: hover) and (pointer: fine)').matches;
    }

    function isTouchOrMobileUi() {
        if (isMobileViewport()) return true;
        if (window.matchMedia && window.matchMedia('(hover: none), (pointer: coarse)').matches) return true;
        return /Android|iPhone|iPad|iPod/i.test(navigator.userAgent || '');
    }

    function getApiClient() {
        return window.ApiClient || null;
    }

    function getServerBase() {
        const api = getApiClient();
        if (api && typeof api.serverAddress === 'function') {
            return api.serverAddress().replace(/\/+$/, '');
        }
        const loc = window.location;
        const idx = loc.pathname.toLowerCase().indexOf('/web');
        const prefix = idx >= 0 ? loc.pathname.slice(0, idx) : '';
        return (loc.origin + prefix).replace(/\/+$/, '');
    }

    function getToken() {
        const api = getApiClient();
        return api && typeof api.accessToken === 'function' ? api.accessToken() : '';
    }

    function getUserId() {
        const api = getApiClient();
        return api && typeof api.getCurrentUserId === 'function' ? api.getCurrentUserId() : '';
    }

    function getServerId() {
        const api = getApiClient();
        return api && typeof api.serverId === 'function' ? api.serverId() : '';
    }

    async function apiFetch(path, options = {}) {
        const base = getServerBase();
        const token = getToken();
        const headers = Object.assign({}, options.headers || {});
        if (token) {
            headers['Authorization'] = `MediaBrowser Token="${token}"`;
        }
        const url = path.startsWith('http') ? path : `${base}${path.startsWith('/') ? '' : '/'}${path}`;
        const res = await fetch(url, Object.assign({}, options, { headers }));
        if (!res.ok) {
            throw new Error(`HTTP ${res.status} for ${path}`);
        }
        const ct = res.headers.get('content-type') || '';
        if (ct.includes('application/json')) {
            return res.json();
        }
        return null;
    }

    async function apiFetchText(path, options = {}) {
        const base = getServerBase();
        const token = getToken();
        const headers = Object.assign({}, options.headers || {});
        if (token) {
            headers['Authorization'] = `MediaBrowser Token="${token}"`;
        }
        const url = path.startsWith('http') ? path : `${base}${path.startsWith('/') ? '' : '/'}${path}`;
        const res = await fetch(url, Object.assign({}, options, { headers }));
        if (!res.ok) {
            throw new Error(`HTTP ${res.status} for ${path}`);
        }
        return res.text();
    }

    function brandRibbonSvg(size = 18) {
        const letter = ((state.config.brandName || 'S').trim()[0] || 'S').toUpperCase();
        return `<svg width="${size}" height="${size}" viewBox="0 0 24 24" aria-hidden="true"><text x="12" y="20" text-anchor="middle" font-family="Impact, 'Arial Black', sans-serif" font-weight="900" font-size="22" fill="var(--nf-accent)">${esc(letter)}</text></svg>`;
    }

    function imgUrl(item, type, maxWidth = 800, quality = 90) {
        if (!item) return '';
        const base = getServerBase();
        const id = item.Id;

        if (type === 'Backdrop') {
            if (item.BackdropImageTags && item.BackdropImageTags.length > 0) {
                return `${base}/Items/${id}/Images/Backdrop/0?tag=${encodeURIComponent(item.BackdropImageTags[0])}&maxWidth=${maxWidth}&quality=${quality}`;
            }
            if (item.ParentBackdropItemId && item.ParentBackdropImageTags && item.ParentBackdropImageTags.length > 0) {
                return `${base}/Items/${item.ParentBackdropItemId}/Images/Backdrop/0?tag=${encodeURIComponent(item.ParentBackdropImageTags[0])}&maxWidth=${maxWidth}&quality=${quality}`;
            }
            if (item.SeriesId) {
                return `${base}/Items/${item.SeriesId}/Images/Backdrop/0?maxWidth=${maxWidth}&quality=${quality}`;
            }
            if (item.ImageTags && item.ImageTags.Thumb) {
                return `${base}/Items/${id}/Images/Thumb?tag=${encodeURIComponent(item.ImageTags.Thumb)}&maxWidth=${maxWidth}&quality=${quality}`;
            }
            if (item.ImageTags && item.ImageTags.Primary) {
                return `${base}/Items/${id}/Images/Primary?tag=${encodeURIComponent(item.ImageTags.Primary)}&maxWidth=${maxWidth}&quality=${quality}`;
            }
            return '';
        }

        if (type === 'Logo') {
            if (item.ImageTags && item.ImageTags.Logo) {
                return `${base}/Items/${id}/Images/Logo?tag=${encodeURIComponent(item.ImageTags.Logo)}&maxWidth=${maxWidth}`;
            }
            if (item.ParentLogoItemId && item.ParentLogoImageTag) {
                return `${base}/Items/${item.ParentLogoItemId}/Images/Logo?tag=${encodeURIComponent(item.ParentLogoImageTag)}&maxWidth=${maxWidth}`;
            }
            return '';
        }

        if (type === 'Primary') {
            if (item.ImageTags && item.ImageTags.Primary) {
                return `${base}/Items/${id}/Images/Primary?tag=${encodeURIComponent(item.ImageTags.Primary)}&maxWidth=${maxWidth}&quality=${quality}`;
            }
            if (item.SeriesId && item.SeriesPrimaryImageTag) {
                return `${base}/Items/${item.SeriesId}/Images/Primary?tag=${encodeURIComponent(item.SeriesPrimaryImageTag)}&maxWidth=${maxWidth}&quality=${quality}`;
            }
            return imgUrl(item, 'Backdrop', maxWidth, quality);
        }

        if (type === 'Thumb') {
            if (item.ImageTags && item.ImageTags.Thumb) {
                return `${base}/Items/${id}/Images/Thumb?tag=${encodeURIComponent(item.ImageTags.Thumb)}&maxWidth=${maxWidth}&quality=${quality}`;
            }
            if (item.Type === 'Episode' && item.ImageTags && item.ImageTags.Primary) {
                return `${base}/Items/${id}/Images/Primary?tag=${encodeURIComponent(item.ImageTags.Primary)}&maxWidth=${maxWidth}&quality=${quality}`;
            }
            return imgUrl(item, 'Backdrop', maxWidth, quality);
        }

        return '';
    }

    function formatRuntime(ticks) {
        if (!ticks || ticks <= 0) return '';
        const mins = Math.round(ticks / 600000000);
        if (mins < 1) return '< 1m';
        if (mins < 60) return `${mins}m`;
        const h = Math.floor(mins / 60);
        const m = mins % 60;
        return m > 0 ? `${h}h ${m}m` : `${h}h`;
    }

    function registerItem(item) {
        if (!item || !item.Id) return item;
        const existing = state.itemMap.get(item.Id);
        if (existing) {
            // Preserve backend-enriched fields (exact non-Special SeasonCount/EpisodeCount, Resolution, IsHdr, AudioBadge, EndYear)
            if (item.SeasonCount == null && existing.SeasonCount != null) item.SeasonCount = existing.SeasonCount;
            if (item.EpisodeCount == null && existing.EpisodeCount != null) item.EpisodeCount = existing.EpisodeCount;
            if (!item.Resolution && existing.Resolution) item.Resolution = existing.Resolution;
            if (!item.IsHdr && existing.IsHdr) item.IsHdr = existing.IsHdr;
            if (!item.AudioBadge && existing.AudioBadge) item.AudioBadge = existing.AudioBadge;
            if (!item.EndYear && existing.EndYear) item.EndYear = existing.EndYear;
            if (!item.Status && existing.Status) item.Status = existing.Status;
        }
        state.itemMap.set(item.Id, item);
        return item;
    }

    function registerItems(list) {
        if (!Array.isArray(list)) return;
        list.forEach(registerItem);
    }

    function formatYearMeta(item) {
        if (!item) return '';
        const start = item.ProductionYear;
        if (!start) return '';
        if (item.Type === 'Series') {
            const status = (item.Status || '').toLowerCase();
            if (status === 'continuing') return `${start}–Present`;
            const endYear = item.EndYear || (item.EndDate ? new Date(item.EndDate).getUTCFullYear() : null);
            if (endYear && endYear > start) return `${start}–${endYear}`;
        }
        return String(start);
    }

    function formatDurationMeta(item, { detailed = false } = {}) {
        if (!item) return '';
        if (item.Type === 'Series') {
            const seasons = item.SeasonCount != null ? item.SeasonCount : (item.ChildCount || 0);
            const episodes = item.EpisodeCount != null ? item.EpisodeCount : 0;
            if (detailed && seasons > 0 && episodes > 0) {
                return `${seasons === 1 ? '1 Season' : `${seasons} Seasons`} • ${episodes === 1 ? '1 Episode' : `${episodes} Episodes`}`;
            }
            if (seasons === 1 && episodes > 0) {
                return episodes === 1 ? '1 Episode' : `${episodes} Episodes`;
            }
            if (seasons > 0) return seasons === 1 ? '1 Season' : `${seasons} Seasons`;
            if (episodes > 0) return `${episodes} Episodes`;
            return 'Series';
        }
        return formatRuntime(item.RunTimeTicks);
    }

    function getUserAffinityGenres() {
        const counts = new Map();
        const addFrom = (id, weight) => {
            const it = state.itemMap.get(id);
            if (!it || !Array.isArray(it.Genres)) return;
            it.Genres.forEach(g => counts.set(g, (counts.get(g) || 0) + weight));
        };
        state.favoriteIds.forEach(id => addFrom(id, 2));
        state.likedIds.forEach(id => addFrom(id, 3));
        return counts;
    }

    function computeMatchScore(item) {
        if (!item) return null;
        const hasComm = typeof item.CommunityRating === 'number' && item.CommunityRating > 0;
        const hasCrit = typeof item.CriticRating === 'number' && item.CriticRating > 0;
        const affinityMap = getUserAffinityGenres();
        let affinityBonus = 0;
        if (affinityMap.size > 0 && Array.isArray(item.Genres) && item.Genres.length > 0) {
            const matches = item.Genres.filter(g => affinityMap.has(g)).length;
            if (matches > 0) affinityBonus = Math.min(7, matches * 3 + (state.likedIds.has(item.Id) ? 4 : 0));
        }
        if (!hasComm && !hasCrit) {
            if (state.likedIds.has(item.Id) || state.favoriteIds.has(item.Id)) return 96;
            return affinityBonus > 0 ? Math.min(94, 78 + affinityBonus * 2) : null;
        }
        let base;
        if (hasCrit && hasComm) {
            base = (item.CriticRating * 0.42) + (item.CommunityRating * 10 * 0.58);
        } else if (hasComm) {
            base = item.CommunityRating * 10 + 4;
        } else {
            base = item.CriticRating;
        }
        return Math.min(99, Math.max(60, Math.round(base + affinityBonus)));
    }

    function getQualityBadges(item) {
        if (!item) return [];
        const badges = [];
        let res = item.Resolution || '';
        let isHdr = !!item.IsHdr;
        let audio = item.AudioBadge || '';

        if (!res && (item.Width || (item.MediaStreams && item.MediaStreams.length))) {
            const vStream = item.MediaStreams && item.MediaStreams.find(s => s.Type === 'Video');
            const w = item.Width || (vStream && vStream.Width) || 0;
            const h = item.Height || (vStream && vStream.Height) || 0;
            if (w >= 3800 || h >= 2100) res = '4K';
            else if (w >= 1200 || h >= 700) res = 'HD';
            else if (w > 0 || h > 0) res = 'SD';
            if (vStream && vStream.VideoRange && !/^(sdr|unknown)$/i.test(String(vStream.VideoRange))) {
                isHdr = true;
            }
        }
        if (!audio && item.MediaStreams && item.MediaStreams.length) {
            const aStreams = item.MediaStreams.filter(s => s.Type === 'Audio');
            let maxCh = 0;
            aStreams.forEach(s => {
                if ((s.Channels || 0) > maxCh) maxCh = s.Channels;
                if (/atmos/i.test(s.DisplayTitle || s.Title || '')) audio = 'Atmos';
            });
            if (!audio) {
                if (maxCh >= 8) audio = '7.1';
                else if (maxCh >= 6) audio = '5.1';
            }
        }

        if (res) badges.push(res);
        if (isHdr) badges.push('HDR');
        if (audio) badges.push(audio);
        return badges;
    }

    function getProgressPercent(item) {
        const pos = item && item.UserData && item.UserData.PlaybackPositionTicks;
        const dur = item && item.RunTimeTicks;
        if (!pos || !dur) return 0;
        return Math.min(98, Math.max(2, Math.round((pos / dur) * 100)));
    }

    function getRemainingLabel(item) {
        const pos = item && item.UserData && item.UserData.PlaybackPositionTicks;
        const dur = item && item.RunTimeTicks;
        if (!pos || !dur) return formatRuntime(dur);
        const rem = Math.max(600000000, dur - pos);
        return `${formatRuntime(rem)} left`;
    }

    function findContinueEntryForItem(item) {
        if (!item) return null;
        return state.continueItems.find(c =>
            c.Id === item.Id || (item.Type === 'Series' && c.SeriesId === item.Id)
        ) || null;
    }

    function getPlayCtaInfo(item) {
        const cw = findContinueEntryForItem(item);
        if (cw) {
            if (cw.Type === 'Episode') {
                const code = `S${cw.ParentIndexNumber || 1}:E${cw.IndexNumber || 1}`;
                const isResume = cw._cwMode === 'resume' && getProgressPercent(cw) > 0;
                return {
                    label: isResume ? `Resume ${code}` : `Play ${code}`,
                    targetItem: cw,
                    resume: isResume
                };
            }
            const isResume = getProgressPercent(cw) > 0;
            return {
                label: isResume ? 'Resume' : 'Play',
                targetItem: cw,
                resume: isResume
            };
        }
        const selfResume = getProgressPercent(item) > 0;
        return {
            label: selfResume ? 'Resume' : 'Play',
            targetItem: item,
            resume: selfResume
        };
    }

    function showToast(msg) {
        const el = document.getElementById('nf-toast');
        if (!el) return;
        el.textContent = msg;
        el.classList.add('visible');
        clearTimeout(showToast._t);
        showToast._t = setTimeout(() => el.classList.remove('visible'), 2600);
    }

    // ----------------------------------------------------------------------
    // Route Detection - Never block Login, Dashboard, Settings, or Playback!
    // ----------------------------------------------------------------------
    function isClassicModePreferred() {
        return localStorage.getItem(CLASSIC_KEY) === '1';
    }

    function getCurrentRoute() {
        const h = (window.location.hash || '').toLowerCase();
        const p = (window.location.pathname || '').toLowerCase();
        return `${p}${h}`;
    }

    function isRestrictedJellyfinRoute() {
        const r = getCurrentRoute();
        const blocked = [
            '/login', '/selectserver', '/addserver', '/wizard', '/forgotpassword',
            '/dashboard', '/configurationpage', '/mypreferences', '/userprofile',
            '/video', '/playback', '/queue', '/edititemmetadata', '/livetv'
        ];
        return blocked.some(seg => r.includes(seg));
    }

    function isAuthenticated() {
        const api = getApiClient();
        return !!(api && typeof api.accessToken === 'function' && api.accessToken() && typeof api.getCurrentUserId === 'function' && api.getCurrentUserId());
    }

    // ----------------------------------------------------------------------
    // Trailer Resolution & Player Engine (Local <video> + YouTube IFrame)
    // ----------------------------------------------------------------------
    async function fetchTrailers(itemId) {
        if (state.trailerCache.has(itemId)) {
            return state.trailerCache.get(itemId);
        }
        try {
            const data = await apiFetch(`/StreamUI/trailers/${itemId}`);
            const list = (data && Array.isArray(data.trailers)) ? data.trailers : [];
            state.trailerCache.set(itemId, list);
            return list;
        } catch {
            state.trailerCache.set(itemId, []);
            return [];
        }
    }

    function buildTrailerElement(trailer, muted, extraClass = '') {
        if (!trailer) return null;
        if (trailer.source === 'local') {
            const video = document.createElement('video');
            video.className = extraClass || 'nf-hero-trailer-video';
            video.autoplay = true;
            video.muted = muted;
            video.playsInline = true;
            video.loop = true;
            video.setAttribute('playsinline', '');
            if (muted) video.setAttribute('muted', '');
            const token = getToken();
            video.src = `${getServerBase()}/Videos/${trailer.itemId}/stream?static=true&api_key=${encodeURIComponent(token)}`;
            return video;
        }

        if (trailer.source === 'youtube' && trailer.videoId) {
            const iframe = document.createElement('iframe');
            iframe.className = extraClass || 'nf-hero-trailer-iframe';
            const params = new URLSearchParams({
                autoplay: '1',
                mute: muted ? '1' : '0',
                controls: '0',
                rel: '0',
                modestbranding: '1',
                iv_load_policy: '3',
                playsinline: '1',
                enablejsapi: '1',
                loop: '1',
                playlist: trailer.videoId,
                origin: window.location.origin
            });
            iframe.src = `https://www.youtube.com/embed/${encodeURIComponent(trailer.videoId)}?${params.toString()}`;
            iframe.allow = 'autoplay; encrypted-media; picture-in-picture';
            iframe.setAttribute('referrerpolicy', 'strict-origin-when-cross-origin');
            iframe.setAttribute('tabindex', '-1');
            iframe.setAttribute('aria-hidden', 'true');
            return iframe;
        }
        return null;
    }

    function attachYouTubePlayingReveal(iframe, onPlaying) {
        let revealed = false;
        const done = () => {
            if (revealed) return;
            revealed = true;
            window.removeEventListener('message', onMsg);
            onPlaying();
        };
        const onMsg = (e) => {
            if (!iframe.contentWindow || e.source !== iframe.contentWindow) return;
            try {
                const data = typeof e.data === 'string' ? JSON.parse(e.data) : e.data;
                if (data && data.event === 'infoDelivery' && data.info && data.info.playerState === 1) {
                    done();
                } else if (data && data.event === 'onStateChange' && data.info === 1) {
                    done();
                }
            } catch { /* ignore */ }
        };
        window.addEventListener('message', onMsg);
        iframe.addEventListener('load', () => {
            try {
                iframe.contentWindow?.postMessage(JSON.stringify({ event: 'listening', id: 1, channel: 'widget' }), '*');
                iframe.contentWindow?.postMessage(JSON.stringify({ event: 'command', func: 'addEventListener', args: ['onStateChange'] }), '*');
            } catch { /* ignore */ }
        }, { once: true });
        setTimeout(() => window.removeEventListener('message', onMsg), 15000);
    }

    function setTrailerMuted(container, muted) {
        if (!container) return;
        const video = container.querySelector('video');
        if (video) {
            video.muted = muted;
            if (!muted) video.volume = 0.85;
            return;
        }
        const iframe = container.querySelector('iframe');
        if (iframe && iframe.contentWindow) {
            try {
                iframe.contentWindow.postMessage(JSON.stringify({
                    event: 'command',
                    func: muted ? 'mute' : 'unMute',
                    args: []
                }), '*');
            } catch { /* ignore */ }
        }
    }

    function clearHeroTrailer() {
        clearTimeout(state.heroTrailerTimer);
        clearTimeout(state.heroCollapseTimer);
        state.heroTrailerTimer = null;
        state.heroCollapseTimer = null;
        state.heroTrailerActive = false;
        const hero = document.getElementById('nf-hero');
        if (hero) hero.classList.remove('trailer-playing');
        const layer = document.querySelector('.nf-hero-trailer-layer');
        if (layer) {
            layer.classList.remove('playing');
            layer.innerHTML = '';
        }
        const status = document.getElementById('nf-hero-trailer-badge');
        if (status) status.style.display = 'none';
    }

    async function scheduleHeroTrailer(item, immediate = false) {
        clearHeroTrailer();
        if (!item || !state.config.enableHeroTrailers || state.modalItem || state.exploreState || document.hidden) return;
        // Skip auto-playing hero trailers on phones, foldables, and touch tablets to prevent WebView flashes
        if (isTouchOrMobileUi() && !immediate) return;

        const targetId = item.Id;
        const delay = immediate ? 80 : (state.config.heroTrailerDelayMs || 2200);

        state.heroTrailerTimer = setTimeout(async () => {
            if (!state.active || state.modalItem || state.exploreState || document.hidden) return;
            const currentHero = state.heroPool[state.heroIndex];
            if (!currentHero || currentHero.Id !== targetId) return;

            const trailers = await fetchTrailers(targetId);
            if (!trailers.length) return;
            const currentHero2 = state.heroPool[state.heroIndex];
            if (!currentHero2 || currentHero2.Id !== targetId || state.modalItem || state.exploreState) return;

            const layer = document.querySelector('.nf-hero-trailer-layer');
            const hero = document.getElementById('nf-hero');
            if (!layer || !hero) return;
            const el = buildTrailerElement(trailers[0], state.heroMuted);
            if (!el) return;

            layer.innerHTML = '';
            layer.appendChild(el);
            state.heroTrailerActive = true;

            const reveal = () => {
                layer.classList.add('playing');
                // Smooth trailer collapse: after 2.6s of playback, gently scale logo & fold synopsis
                clearTimeout(state.heroCollapseTimer);
                state.heroCollapseTimer = setTimeout(() => {
                    if (state.heroTrailerActive && hero.isConnected) {
                        hero.classList.add('trailer-playing');
                    }
                }, 2400);
                const status = document.getElementById('nf-hero-trailer-badge');
                if (status) {
                    status.style.display = 'inline-flex';
                    status.innerHTML = `<span class="nf-live-dot"></span> ${trailers[0].source === 'local' ? 'Local Trailer' : 'Trailer'}`;
                }
            };

            if (el.tagName === 'VIDEO') {
                el.addEventListener('playing', reveal, { once: true });
                el.play().catch(() => {});
            } else {
                attachYouTubePlayingReveal(el, reveal);
            }
        }, delay);
    }

    // ----------------------------------------------------------------------
    // Native Playback Handoff + In-Player "Next Episode" Engine
    // ----------------------------------------------------------------------
    async function playItem(item, { resume = false } = {}) {
        if (!item) return;
        // If launched from inside a Show/Movie Detail modal, remember the exact show & season so Back returns right there!
        if (state.modalItem && state.modalItem.Id) {
            state.returnModalState = {
                itemId: state.modalItem.Id,
                seasonId: state.modalSelectedSeasonId || (item && item.SeasonId) || null
            };
        } else {
            state.returnModalState = null;
        }
        document.body.classList.add('nf-from-shell');
        clearHeroTrailer();
        clearTimeout(state.heroAutoTimer);
        hideHoverPortal(true);
        closeModal(true, true);
        closeExploreModal(true, true);
        hideNextEpisodeOverlay();

        const curtain = document.getElementById('nf-play-curtain');
        if (curtain) curtain.classList.add('visible');

        let targetItem = item;
        let targetId = item.Id;
        const uid = getUserId();

        // Smart TV Series resolution: resume in-progress ep -> Next Up -> S01E01
        if (item.Type === 'Series') {
            const cw = findContinueEntryForItem(item);
            if (cw && cw.Type === 'Episode') {
                targetItem = cw;
                targetId = cw.Id;
                resume = cw._cwMode === 'resume' && getProgressPercent(cw) > 0;
            } else {
                try {
                    const nextUp = await apiFetch(`/Shows/NextUp?SeriesId=${item.Id}&UserId=${uid}&Limit=1`);
                    if (nextUp && nextUp.Items && nextUp.Items.length > 0) {
                        targetItem = nextUp.Items[0];
                        targetId = targetItem.Id;
                    } else {
                        const eps = await apiFetch(`/Shows/${item.Id}/Episodes?UserId=${uid}&Limit=1`);
                        if (eps && eps.Items && eps.Items.length > 0) {
                            targetItem = eps.Items[0];
                            targetId = targetItem.Id;
                        }
                    }
                } catch { /* fallback to series details */ }
            }
        }

        // If user explicitly plays a series/item they previously dismissed from Continue Watching, un-dismiss it!
        if (state.dismissedCwIds.size > 0) {
            let changed = false;
            [item.Id, item.SeriesId, targetId].forEach(k => {
                if (k && state.dismissedCwIds.delete(k)) changed = true;
            });
            if (changed) saveDismissedCwIds(uid, state.dismissedCwIds);
        }

        state.currentPlayingItemId = targetId;
        state.nextEpData = null;
        state.nextEpDismissedForId = null;

        // Preload Next Episode metadata immediately if playing an Episode
        if (targetItem && targetItem.Type === 'Episode') {
            preloadNextEpisode(targetId);
        }

        const serverId = getServerId();
        const startedOnVideo = getCurrentRoute().includes('/video');
        const activeTrackPref = getTrackPref(targetItem) || getTrackPref(item);
        state.playedFromShell = true;
        state.pendingAutoPlay = true;
        deactivateShellForNativeNavigation();

        const routeUrl = `/details?id=${encodeURIComponent(targetId)}${serverId ? `&serverId=${encodeURIComponent(serverId)}` : ''}`;
        if (window.Dashboard && typeof window.Dashboard.navigate === 'function') {
            window.Dashboard.navigate(routeUrl);
        } else {
            window.location.hash = `#${routeUrl}`;
        }

        let attempts = 0;
        let clickedPlay = false;
        let sawDetailsRoute = !startedOnVideo && getCurrentRoute().includes(targetId.toLowerCase());
        let clickedAt = 0;

        const finishToVideo = () => {
            state.pendingAutoPlay = null;
            state.wasOnVideo = true;
            if (curtain) curtain.classList.remove('visible');
            startPlaybackMonitor();
        };

        const poll = setInterval(() => {
            attempts++;
            if (!state.pendingAutoPlay) {
                clearInterval(poll);
                return;
            }
            const curRoute = getCurrentRoute();
            const onTargetDetails = curRoute.includes('/details') && curRoute.includes(targetId.toLowerCase());
            if (onTargetDetails) sawDetailsRoute = true;

            // Only treat /video as playback-ready AFTER we navigated through target /details and clicked play
            // (prevents Next Episode from aborting immediately while still on the previous episode's /video route!)
            if (clickedPlay && curRoute.includes('/video')) {
                const vid = document.querySelector('video');
                const ready = vid && (vid.readyState >= 1 || !vid.paused);
                if (ready || (Date.now() - clickedAt) > 1400) {
                    finishToVideo();
                    clearInterval(poll);
                    return;
                }
            }

            if (!clickedPlay && sawDetailsRoute) {
                const activePage = document.querySelector('#reactRoot .page:not(.hide)') || document.getElementById('reactRoot');
                if (activePage) {
                    const btn = (resume
                        ? (activePage.querySelector('button.btnResume:not(.hide)') || activePage.querySelector('button[data-action="resume"]:not(.hide)'))
                        : null)
                        || activePage.querySelector('button.btnPlay:not(.hide)')
                        || activePage.querySelector('button[data-action="play"]:not(.hide)');
                    if (btn) {
                        if (activeTrackPref) {
                            applyPreferredTracksToNativeDetails(activePage, activeTrackPref);
                        }
                        clickedPlay = true;
                        clickedAt = Date.now();
                        btn.click();
                        return;
                    }
                }
            }

            if (clickedPlay && document.hidden) {
                // Native Android/iOS player (e.g. ExoPlayer) took focus over the WebView!
                state.pendingAutoPlay = false;
                state.wasOnVideo = true;
                if (curtain) curtain.classList.remove('visible');
                clearInterval(poll);
                return;
            }

            if (attempts > 55) {
                state.pendingAutoPlay = false;
                if (curtain) curtain.classList.remove('visible');
                if (curRoute.includes('/video')) {
                    state.wasOnVideo = true;
                    startPlaybackMonitor();
                } else if (clickedPlay) {
                    state.wasOnVideo = true;
                } else {
                    document.body.classList.remove('nf-from-shell');
                }
                clearInterval(poll);
            }
        }, 80);
    }

    async function preloadNextEpisode(episodeId) {
        if (!episodeId) return;
        try {
            const res = await apiFetch(`/StreamUI/next-episode/${episodeId}`);
            if (res && res.hasNext) {
                state.nextEpData = res;
            } else {
                state.nextEpData = null;
            }
        } catch {
            state.nextEpData = null;
        }
    }

    async function resolveNowPlayingEpisodeFromSession() {
        try {
            const sessions = await apiFetch('/Sessions');
            if (!Array.isArray(sessions)) return;
            const uid = getUserId();
            const active = sessions.find(s => s.UserId === uid && s.NowPlayingItem && s.NowPlayingItem.Type === 'Episode');
            if (active && active.NowPlayingItem && active.NowPlayingItem.Id !== state.currentPlayingItemId) {
                state.currentPlayingItemId = active.NowPlayingItem.Id;
                state.nextEpDismissedForId = null;
                await preloadNextEpisode(active.NowPlayingItem.Id);
            }
        } catch { /* ignore */ }
    }

    function applyDefault3MbpsQualityCap() {
        try {
            // Set Jellyfin Web's default streaming bitrate to 3 Mbps once per device/browser
            // (users can still change quality manually anytime in Jellyfin Settings or the player gear menu).
            if (localStorage.getItem('nf_default_bitrate_3mbps_v1') === '1') return;
            localStorage.setItem('enableautobitratebitrate-Video-true', 'false');
            localStorage.setItem('enableautobitratebitrate-Video-false', 'false');
            localStorage.setItem('maxbitrate-Video-true', '3000000');
            localStorage.setItem('maxbitrate-Video-false', '3000000');
            localStorage.setItem('nf_default_bitrate_3mbps_v1', '1');
        } catch { /* ignore */ }
    }

    function exitVideoPlayerToShell() {
        if (!getCurrentRoute().includes('/video')) return;
        const backBtn = document.querySelector('.videoOsdPage button.headerBackButton, #reactRoot button.headerBackButton, .videoOsdPage button[title="Back"], .videoOsdPage .btnBack');
        if (backBtn) {
            backBtn.click();
        } else {
            try { window.history.back(); } catch { /* ignore */ }
        }
        setTimeout(() => {
            if (getCurrentRoute().includes('/video')) {
                try { window.history.back(); } catch { /* ignore */ }
            }
        }, 280);
    }

    function attachIosFullscreenExitHook(video) {
        if (!video || video.__nfIosFsHooked) return;
        video.__nfIosFsHooked = true;
        // On iPhone/iPad, tapping Apple's native top-left 'X' button fires `webkitendfullscreen`
        // without navigating away from Jellyfin's #/video page. Exit cleanly back to Show View / Stream UI!
        let iosFsExitScheduled = false;
        const onIosFsEnd = () => {
            if (iosFsExitScheduled) return;
            iosFsExitScheduled = true;
            setTimeout(() => {
                iosFsExitScheduled = false;
                if (!getCurrentRoute().includes('/video')) return;
                if (video.webkitPresentationMode === 'picture-in-picture') return;
                try { video.pause(); } catch { /* ignore */ }
                exitVideoPlayerToShell();
            }, 140);
        };
        video.addEventListener('webkitendfullscreen', onIosFsEnd);
        video.addEventListener('webkitpresentationmodechanged', () => {
            if (video.webkitPresentationMode === 'inline' && video.paused) {
                onIosFsEnd();
            }
        });
    }

    function startPlaybackMonitor() {
        stopPlaybackMonitor();
        let sessionCheckTick = 0;

        state.nextEpMonitorInterval = setInterval(() => {
            if (!getCurrentRoute().includes('/video')) {
                stopPlaybackMonitor();
                return;
            }

            const activeVideo = document.querySelector('#reactRoot video, video.htmlvideoplayer');
            if (activeVideo) {
                attachIosFullscreenExitHook(activeVideo);
            }

            sessionCheckTick++;
            if (!state.nextEpData && sessionCheckTick % 4 === 1) {
                if (state.currentPlayingItemId) {
                    preloadNextEpisode(state.currentPlayingItemId);
                } else {
                    resolveNowPlayingEpisodeFromSession();
                }
            }

            if (!state.nextEpData || state.nextEpShowing || state.nextEpDismissedForId === state.currentPlayingItemId) {
                return;
            }

            const video = activeVideo;
            if (!video || !video.duration || !isFinite(video.duration)) return;

            const remaining = video.duration - video.currentTime;
            const pct = video.currentTime / video.duration;

            // Trigger in last 25s for full episodes (>=90s), or >=72% for short clips (<90s), or on ended
            const shouldShow = video.ended
                || (video.duration >= 90 ? remaining <= 25 : pct >= 0.72);

            if (shouldShow) {
                showNextEpisodeOverlay(state.nextEpData);
            }
        }, 500);
    }

    function stopPlaybackMonitor() {
        clearInterval(state.nextEpMonitorInterval);
        state.nextEpMonitorInterval = null;
        hideNextEpisodeOverlay();
    }

    function showNextEpisodeOverlay(next) {
        const el = document.getElementById('nf-nextep-overlay');
        if (!el || !next) return;
        clearTimeout(state.nextEpCloseTimer);
        state.nextEpCloseTimer = null;

        state.nextEpShowing = true;
        const base = getServerBase();
        const thumbUrl = next.hasPrimaryImage
            ? `${base}/Items/${next.id}/Images/Primary?maxWidth=360&quality=90`
            : `${base}/Items/${next.seriesId}/Images/Backdrop/0?maxWidth=360&quality=90`;

        el.innerHTML = `
            <div class="nf-nextep-top">
                <img class="nf-nextep-thumb" src="${esc(thumbUrl)}" alt="${esc(next.name)}">
                <div class="nf-nextep-meta">
                    <div class="nf-nextep-kicker">Up Next &bull; S${next.seasonNumber}:E${next.episodeNumber}</div>
                    <h4 class="nf-nextep-title">${esc(next.name)}</h4>
                    <p class="nf-nextep-desc">${esc(next.overview || next.seriesName)}</p>
                </div>
            </div>
            <div class="nf-nextep-actions">
                <button class="nf-nextep-credits-btn" id="nf-nextep-credits" type="button">Watch Credits</button>
                <button class="nf-nextep-play-btn" id="nf-nextep-play" type="button">
                    <span class="nf-nextep-play-fill" id="nf-nextep-fill"></span>
                    <span class="nf-nextep-play-label">${ICONS.play} <span>Next Episode</span></span>
                </button>
            </div>
        `;

        el.classList.add('mounted');
        requestAnimationFrame(() => el.classList.add('visible'));

        document.getElementById('nf-nextep-credits')?.addEventListener('click', () => {
            state.nextEpDismissedForId = state.currentPlayingItemId;
            hideNextEpisodeOverlay();
        });

        document.getElementById('nf-nextep-play')?.addEventListener('click', () => {
            advanceToNextEpisode(next);
        });

        // Smooth 5-second countdown sweep across the white Next Episode button
        const durationMs = 5000;
        const start = Date.now();
        clearInterval(state.nextEpCountdownTimer);
        state.nextEpCountdownTimer = setInterval(() => {
            if (!state.nextEpShowing) {
                clearInterval(state.nextEpCountdownTimer);
                return;
            }
            const elapsed = Date.now() - start;
            const pct = Math.min(100, (elapsed / durationMs) * 100);
            const fill = document.getElementById('nf-nextep-fill');
            if (fill) fill.style.width = `${pct}%`;
            if (elapsed >= durationMs) {
                clearInterval(state.nextEpCountdownTimer);
                advanceToNextEpisode(next);
            }
        }, 60);
    }

    function hideNextEpisodeOverlay() {
        clearInterval(state.nextEpCountdownTimer);
        clearTimeout(state.nextEpCloseTimer);
        state.nextEpCountdownTimer = null;
        state.nextEpCloseTimer = null;
        state.nextEpShowing = false;
        const el = document.getElementById('nf-nextep-overlay');
        if (!el) return;
        el.classList.remove('visible');
        state.nextEpCloseTimer = setTimeout(() => {
            state.nextEpCloseTimer = null;
            if (!el.classList.contains('visible')) {
                el.classList.remove('mounted');
                el.innerHTML = '';
            }
        }, 300);
    }

    function advanceToNextEpisode(next) {
        if (!next) return;
        hideNextEpisodeOverlay();
        playItem({ Id: next.id, Type: 'Episode', Name: next.name, SeriesId: next.seriesId }, { resume: false });
    }

    function navigateNative(route) {
        clearHeroTrailer();
        hideHoverPortal(true);
        closeModal(true);
        closeExploreModal(true);
        deactivateShellForNativeNavigation();
        if (window.Dashboard && typeof window.Dashboard.navigate === 'function') {
            window.Dashboard.navigate(route);
        } else {
            window.location.hash = `#${route}`;
        }
    }

    // ----------------------------------------------------------------------
    // My List (Favorites), Thumbs Up (Jellyfin Native Likes), Watched & CW
    // ----------------------------------------------------------------------
    function syncUserDataField(itemId, field, value) {
        const mapped = state.itemMap.get(itemId);
        if (mapped) {
            if (!mapped.UserData) mapped.UserData = {};
            mapped.UserData[field] = value;
        }
        const inList = state.items.find(i => i.Id === itemId);
        if (inList) {
            if (!inList.UserData) inList.UserData = {};
            inList.UserData[field] = value;
        }
        if (state.modalItem && state.modalItem.Id === itemId) {
            if (!state.modalItem.UserData) state.modalItem.UserData = {};
            state.modalItem.UserData[field] = value;
        }
        const ep = state.modalEpisodes.find(e => e.Id === itemId);
        if (ep) {
            if (!ep.UserData) ep.UserData = {};
            ep.UserData[field] = value;
        }
    }

    function updateProfileMyListCount() {
        const el = document.getElementById('nf-menu-mylist-count');
        if (el) el.textContent = `My List (${state.favoriteIds.size})`;
    }

    async function toggleMyList(itemId, btnEl = null) {
        const uid = getUserId();
        if (!uid || !itemId) return;
        // If called on an Episode, favorite its parent Series so it appears cleanly in My List
        const known = state.itemMap.get(itemId) || state.continueItems.find(c => c.Id === itemId);
        const targetId = (known && known.Type === 'Episode' && known.SeriesId) ? known.SeriesId : itemId;
        const isFav = state.favoriteIds.has(targetId);

        try {
            await apiFetch(`/Users/${uid}/FavoriteItems/${targetId}`, {
                method: isFav ? 'DELETE' : 'POST'
            });
            if (isFav) {
                state.favoriteIds.delete(targetId);
                showToast('Removed from My List');
            } else {
                state.favoriteIds.add(targetId);
                // Ensure item exists in state.items so My List page & row display it immediately!
                if (!state.items.some(i => i.Id === targetId)) {
                    let full = state.itemMap.get(targetId);
                    if (!full) {
                        full = await apiFetch(`/Users/${uid}/Items/${targetId}`).catch(() => null);
                    }
                    if (full && (full.Type === 'Movie' || full.Type === 'Series')) {
                        registerItem(full);
                        state.items.push(full);
                    }
                }
                showToast('Added to My List');
            }
            syncUserDataField(targetId, 'IsFavorite', !isFav);
            updateAllFavoriteButtons(targetId);
            if (itemId !== targetId) updateAllFavoriteButtons(itemId);
            updateModalActionButtons();
            updateProfileMyListCount();

            if (btnEl) {
                btnEl.classList.remove('pop');
                void btnEl.offsetWidth;
                btnEl.classList.add('pop');
            }
            if (state.section === 'mylist') {
                renderMainContent();
            } else if (state.section === 'home' && !state.selectedGenre && !state.modalItem) {
                refreshHomeMyListRow();
            }
        } catch {
            showToast('Could not update My List');
        }
    }

    function refreshHomeContinueWatchingRow() {
        if (state.section !== 'home' || state.selectedGenre) return;
        const existingRow = document.querySelector('.nf-row[data-cw-row="1"]');
        if (!state.continueItems.length) {
            if (existingRow) existingRow.remove();
            return;
        }
        const html = renderRowHtml(`Continue Watching for ${state.user ? state.user.Name : 'You'}`, state.continueItems, {
            variant: 'continue',
            explorable: false
        });
        if (existingRow) {
            const temp = document.createElement('div');
            temp.innerHTML = html;
            const replacement = temp.firstElementChild;
            if (replacement) {
                existingRow.replaceWith(replacement);
                wireRowEvents(replacement);
            }
        } else {
            const container = document.querySelector('.nf-rows-container');
            if (container) {
                const temp = document.createElement('div');
                temp.innerHTML = html;
                const newRow = temp.firstElementChild;
                if (newRow) {
                    container.prepend(newRow);
                    wireRowEvents(newRow);
                }
            }
        }
    }

    function refreshHomeMyListRow() {
        const existingRow = document.querySelector('.nf-row[data-mylist-row="1"]');
        const favs = state.items.filter(i => state.favoriteIds.has(i.Id));
        if (!favs.length) {
            if (existingRow) existingRow.remove();
            return;
        }
        const html = renderRowHtml('My List', favs, { isMyListRow: true });
        if (existingRow) {
            const temp = document.createElement('div');
            temp.innerHTML = html;
            const replacement = temp.firstElementChild;
            if (replacement) {
                existingRow.replaceWith(replacement);
                wireRowEvents(replacement);
            }
        } else {
            const container = document.querySelector('.nf-rows-container');
            if (container) {
                const temp = document.createElement('div');
                temp.innerHTML = html;
                const newRow = temp.firstElementChild;
                if (newRow) {
                    const top10Row = container.querySelector('.nf-row[data-top10-row="1"]');
                    const cwRow = container.querySelector('.nf-row[data-cw-row="1"]');
                    if (top10Row) top10Row.insertAdjacentElement('afterend', newRow);
                    else if (cwRow) cwRow.insertAdjacentElement('afterend', newRow);
                    else container.prepend(newRow);
                    wireRowEvents(newRow);
                }
            }
        }
    }

    async function toggleLike(itemId, btnEl = null) {
        const uid = getUserId();
        if (!uid || !itemId) return;
        const known = state.itemMap.get(itemId) || state.continueItems.find(c => c.Id === itemId);
        const targetId = (known && known.Type === 'Episode' && known.SeriesId) ? known.SeriesId : itemId;
        const wasLiked = state.likedIds.has(targetId);

        try {
            if (wasLiked) {
                await apiFetch(`/Users/${uid}/Items/${targetId}/Rating`, { method: 'DELETE' });
                state.likedIds.delete(targetId);
                syncUserDataField(targetId, 'Likes', null);
                showToast('Removed from liked titles');
            } else {
                await apiFetch(`/Users/${uid}/Items/${targetId}/Rating?likes=true`, { method: 'POST' });
                state.likedIds.add(targetId);
                syncUserDataField(targetId, 'Likes', true);
                showToast('Liked — saved to your profile');
            }
            saveLikedIds(state.likedIds);
            updateAllLikeButtons(targetId);
            if (itemId !== targetId) updateAllLikeButtons(itemId);
            if (btnEl) {
                btnEl.classList.remove('pop');
                void btnEl.offsetWidth;
                btnEl.classList.add('pop');
            }
        } catch {
            showToast('Could not save like rating');
        }
    }

    async function toggleWatched(itemOrId, btnEl = null) {
        const uid = getUserId();
        if (!uid || !itemOrId) return;
        const itemId = typeof itemOrId === 'string' ? itemOrId : itemOrId.Id;
        const item = (typeof itemOrId === 'object' && itemOrId)
            ? itemOrId
            : (state.modalEpisodes.find(e => e.Id === itemId) || state.itemMap.get(itemId) || state.continueItems.find(c => c.Id === itemId));
        if (!itemId) return;

        const isPlayed = !!(item && item.UserData && item.UserData.Played);
        try {
            await apiFetch(`/Users/${uid}/PlayedItems/${itemId}`, {
                method: isPlayed ? 'DELETE' : 'POST'
            });
            const nextPlayed = !isPlayed;
            if (item) {
                if (!item.UserData) item.UserData = {};
                item.UserData.Played = nextPlayed;
                if (nextPlayed) item.UserData.PlaybackPositionTicks = 0;
            }
            syncUserDataField(itemId, 'Played', nextPlayed);
            if (nextPlayed) syncUserDataField(itemId, 'PlaybackPositionTicks', 0);

            updateAllWatchedButtons(itemId, nextPlayed);
            updateModalActionButtons();

            // If marking an entire Series watched/unwatched while its modal is open, refresh visible season episodes too!
            if (state.modalItem && state.modalItem.Id === itemId && state.modalItem.Type === 'Series' && state.modalSelectedSeasonId) {
                state.modalEpisodes.forEach(ep => {
                    if (!ep.UserData) ep.UserData = {};
                    ep.UserData.Played = nextPlayed;
                    if (nextPlayed) ep.UserData.PlaybackPositionTicks = 0;
                });
                const epList = document.getElementById('nf-episode-list');
                if (epList) {
                    epList.innerHTML = renderEpisodeRowsHtml(state.modalEpisodes);
                    wireEpisodeClicks();
                }
            }

            if (btnEl) {
                btnEl.classList.remove('pop');
                void btnEl.offsetWidth;
                btnEl.classList.add('pop');
            }

            showToast(nextPlayed ? 'Marked as watched' : 'Marked as unwatched');

            // Refresh Continue Watching live so marking watched/unwatched updates the CW row immediately (even from desktop hover card!)
            refreshContinueWatchingOnly().then((applied) => {
                if (!applied) return;
                if (state.modalItem) {
                    const playBtn = document.getElementById('nf-modal-play');
                    if (playBtn) {
                        const cta = getPlayCtaInfo(state.modalItem);
                        playBtn.innerHTML = `${ICONS.play} <span>${esc(cta.label)}</span>`;
                    }
                }
                if (state.section === 'home' && !state.selectedGenre) {
                    refreshHomeContinueWatchingRow();
                }
            });
        } catch {
            showToast('Could not update watched state');
        }
    }

    async function removeFromContinueWatching(item) {
        if (!item) return;
        const uid = getUserId();
        const removeId = (item.Type === 'Episode' && item.SeriesId) ? item.SeriesId : item.Id;
        try {
            await apiFetch(`/StreamUI/continue-watching/${uid}/${removeId}`, { method: 'DELETE' });
            state.dismissedCwIds.add(item.Id);
            if (item.SeriesId) state.dismissedCwIds.add(item.SeriesId);
            saveDismissedCwIds(uid, state.dismissedCwIds);
            state.continueItems = state.continueItems.filter(c => c.Id !== item.Id && (!item.SeriesId || c.SeriesId !== item.SeriesId));
            hideHoverPortal(true);
            showToast(`Removed "${item.SeriesName || item.Name}" from Continue Watching`);
            renderMainContent();
        } catch {
            showToast('Could not remove item from Continue Watching');
        }
    }

    function updateAllFavoriteButtons(itemId) {
        const isFav = state.favoriteIds.has(itemId);
        document.querySelectorAll(`[data-nf-fav-btn="${itemId}"]`).forEach(btn => {
            btn.classList.toggle('active', isFav);
            btn.setAttribute('aria-label', isFav ? 'Remove from My List' : 'Add to My List');
            btn.setAttribute('data-tooltip', isFav ? 'Remove from My List' : 'Add to My List');
            if (btn.dataset.nfFavVariant === 'pill') {
                btn.innerHTML = `${isFav ? ICONS.check : ICONS.plus} <span>My List</span>`;
            } else {
                btn.innerHTML = isFav ? ICONS.check : ICONS.plus;
            }
        });
    }

    function updateAllLikeButtons(itemId) {
        const liked = state.likedIds.has(itemId);
        document.querySelectorAll(`[data-nf-like-btn="${itemId}"]`).forEach(b => {
            b.classList.toggle('active', liked);
            b.innerHTML = liked ? ICONS.thumbUpFill : ICONS.thumbUp;
            b.setAttribute('aria-label', liked ? 'Remove Like' : 'I like this');
            b.setAttribute('data-tooltip', liked ? 'Liked' : 'I like this');
        });
    }

    function updateAllWatchedButtons(itemId, isPlayed) {
        document.querySelectorAll(`[data-nf-watched-btn="${itemId}"]`).forEach(b => {
            b.classList.toggle('active', isPlayed);
            b.classList.toggle('watched-active', isPlayed);
            b.innerHTML = isPlayed ? ICONS.eyeCheck : ICONS.eye;
            b.setAttribute('aria-label', isPlayed ? 'Mark unwatched' : 'Mark watched');
            b.setAttribute('data-tooltip', isPlayed ? 'Watched (click to undo)' : 'Mark watched');
            b.setAttribute('title', isPlayed ? 'Watched (click to undo)' : 'Mark watched');
        });
    }

    // ----------------------------------------------------------------------
    // Data Loading (Unified Resume + Next Up + Because You Watched)
    // ----------------------------------------------------------------------
    async function loadPluginConfig() {
        try {
            const cfg = await apiFetch('/StreamUI/config');
            if (cfg) {
                state.config = Object.assign(state.config, cfg);
                state.heroMuted = state.config.autoMuteTrailers !== false;
                state.modalMuted = state.config.autoMuteTrailers !== false;
                state.hoverMuted = true;
                if (state.config.accentColor) {
                    document.documentElement.style.setProperty('--nf-accent', state.config.accentColor);
                }
            }
        } catch { /* defaults */ }
    }

    function mergeContinueWatchingLists(resumeList, nextUpList) {
        const merged = [];
        const seenSeries = new Set();
        const seenIds = new Set();

        (resumeList || []).forEach(item => {
            // If an item has fresh playback progress, always show it even if previously dismissed
            const clone = Object.assign({}, item, { _cwMode: 'resume' });
            if (item.Type === 'Episode' && item.SeriesId) {
                if (seenSeries.has(item.SeriesId)) return;
                seenSeries.add(item.SeriesId);
            }
            seenIds.add(item.Id);
            merged.push(clone);
        });

        (nextUpList || []).forEach(ep => {
            if (state.dismissedCwIds.has(ep.Id) || (ep.SeriesId && state.dismissedCwIds.has(ep.SeriesId))) return;
            if (ep.SeriesId && seenSeries.has(ep.SeriesId)) return;
            if (seenIds.has(ep.Id)) return;
            if (ep.SeriesId) seenSeries.add(ep.SeriesId);
            seenIds.add(ep.Id);
            merged.push(Object.assign({}, ep, { _cwMode: 'upnext' }));
        });

        return merged;
    }

    async function refreshContinueWatchingOnly() {
        const uid = getUserId();
        if (!uid) return false;
        const token = ++state.cwRefreshToken;
        const fields = 'Overview,Genres,OfficialRating,CommunityRating,CriticRating,ProductionYear,RunTimeTicks,ChildCount,PrimaryImageAspectRatio';
        const ts = Date.now();
        try {
            const [resumeRes, nextUpRes] = await Promise.all([
                apiFetch(`/Users/${uid}/Items/Resume?Limit=24&MediaTypes=Video&Fields=${fields}&_t=${ts}`, { cache: 'no-store' }).catch(() => ({ Items: [] })),
                apiFetch(`/Shows/NextUp?UserId=${uid}&Limit=24&Fields=${fields}&_t=${ts}`, { cache: 'no-store' }).catch(() => ({ Items: [] }))
            ]);

            if (token !== state.cwRefreshToken) return false;

            state.continueItems = mergeContinueWatchingLists(
                resumeRes && resumeRes.Items,
                nextUpRes && nextUpRes.Items
            );
            return true;
        } catch {
            return false;
        }
    }

    async function loadLibraryData() {
        if (state.loading) return;
        state.loading = true;
        const uid = getUserId();
        state.dismissedCwIds = loadDismissedCwIds(uid);
        try {
            const fields = [
                'Overview', 'Genres', 'Tags', 'OfficialRating', 'CommunityRating',
                'CriticRating', 'ProductionYear', 'RunTimeTicks', 'ChildCount',
                'DateCreated', 'PrimaryImageAspectRatio'
            ].join(',');

            const [user, fullCatalogRes, resumeRes, nextUpRes, latestRes] = await Promise.all([
                apiFetch(`/Users/${uid}`),
                apiFetch(`/StreamUI/catalog/${uid}`).catch(() => null),
                apiFetch(`/Users/${uid}/Items/Resume?Limit=24&MediaTypes=Video&Fields=${fields}`).catch(() => ({ Items: [] })),
                apiFetch(`/Shows/NextUp?UserId=${uid}&Limit=24&Fields=${fields}`).catch(() => ({ Items: [] })),
                apiFetch(`/Users/${uid}/Items/Latest?Limit=24&IncludeItemTypes=Movie,Series&Fields=${fields}`).catch(() => [])
            ]);

            state.user = user;
            state.itemMap.clear();

            if (fullCatalogRes && Array.isArray(fullCatalogRes.items)) {
                // Full library loaded with zero 350-item cap + exact non-Special season/episode counts + real U.S. Top 10!
                state.items = fullCatalogRes.items;
                state.top10 = fullCatalogRes.top10 || null;
            } else {
                // Safe fallback to native Jellyfin API (no 350 cap)
                const fallback = await apiFetch(`/Users/${uid}/Items?Recursive=true&IncludeItemTypes=Movie,Series&Fields=${fields},EndDate,Status,MediaStreams,RemoteTrailers,LocalTrailerCount&SortBy=CommunityRating,DateCreated&SortOrder=Descending`);
                state.items = (fallback && fallback.Items) ? fallback.Items : [];
                state.top10 = null;
            }

            registerItems(state.items);

            // Hydrate latest items with enriched metadata from itemMap & sort newest-first
            const rawLatest = (Array.isArray(latestRes) ? latestRes : []).map(it => state.itemMap.get(it.Id) || registerItem(it));
            state.latestItems = (rawLatest.length ? rawLatest : state.items.slice(0, 24))
                .slice()
                .sort((a, b) => new Date(b.DateCreated || 0) - new Date(a.DateCreated || 0));

            state.continueItems = mergeContinueWatchingLists(
                resumeRes && resumeRes.Items,
                nextUpRes && nextUpRes.Items
            );

            state.favoriteIds = new Set(
                state.items.filter(i => i.UserData && i.UserData.IsFavorite).map(i => i.Id)
            );

            // Hydrate likedIds from Jellyfin's native server UserData.Likes (true across all devices!)
            const serverLikes = state.items.filter(i => i.UserData && i.UserData.Likes === true).map(i => i.Id);
            state.likedIds = new Set(serverLikes);
            saveLikedIds(state.likedIds);

            // Compute unique raw genres sorted by count across entire library
            const genreCounts = new Map();
            state.items.forEach(item => {
                (item.Genres || []).forEach(g => genreCounts.set(g, (genreCounts.get(g) || 0) + 1));
            });
            state.genres = Array.from(genreCounts.entries())
                .sort((a, b) => b[1] - a[1])
                .map(([g]) => g);

            // Build personalized "Because You Watched <Title>" row
            const seed = (state.continueItems[0] && (state.continueItems[0].Type === 'Episode'
                ? state.itemMap.get(state.continueItems[0].SeriesId)
                : (state.itemMap.get(state.continueItems[0].Id) || state.continueItems[0])))
                || state.items.find(i => state.likedIds.has(i.Id))
                || state.items.find(i => state.favoriteIds.has(i.Id));

            if (seed) {
                try {
                    const sim = await apiFetch(`/Items/${seed.Id}/Similar?UserId=${uid}&Limit=14&Fields=${fields}`);
                    if (sim && sim.Items && sim.Items.length >= 2) {
                        const enrichedSim = sim.Items.map(x => state.itemMap.get(x.Id) || registerItem(x));
                        state.becauseYouWatched = { seedTitle: seed.Name, items: enrichedSim };
                    }
                } catch { state.becauseYouWatched = null; }
            }

            refreshHeroPool();
        } catch (err) {
            console.warn('[StreamUI] Failed to load library data:', err);
        } finally {
            state.loading = false;
        }
    }

    function getFilteredCatalog() {
        let list = state.items;
        if (state.section === 'movies') {
            list = list.filter(i => i.Type === 'Movie');
        } else if (state.section === 'shows') {
            list = list.filter(i => i.Type === 'Series');
        }
        if (state.selectedGenre) {
            const curated = CURATED_CATEGORIES.find(c => c.title === state.selectedGenre);
            if (curated) {
                list = list.filter(curated.match);
            } else {
                list = list.filter(i => (i.Genres || []).includes(state.selectedGenre));
            }
        }
        return list;
    }

    function refreshHeroPool(force = false) {
        const key = `${state.section}:${state.selectedGenre || ''}:${state.items.length}`;
        if (!force && state.heroPoolKey === key && state.heroPool.length > 0) {
            return;
        }
        state.heroPoolKey = key;
        const pool = getFilteredCatalog().slice();
        const scored = pool.map(x => {
            const rating = Math.min(8.8, Math.max(5.5, Number(x.CommunityRating || 6.8)));
            const isPlayed = !!(x.UserData && x.UserData.Played);
            const jitter = hashDiscovery(`hero:${state.section}:${x.Id}`, state.discoverySeed);
            const s = (x.BackdropImageTags && x.BackdropImageTags.length ? 22 : 0)
                + (x.ImageTags && x.ImageTags.Logo ? 10 : 0)
                + ((x.LocalTrailerCount || 0) > 0 ? 8 : 0)
                + ((x.RemoteTrailers && x.RemoteTrailers.length) ? 6 : 0)
                + (rating * 1.4)
                + (isPlayed ? -3.0 : 3.5)
                + (jitter * 14.0);
            return { x, s };
        });
        scored.sort((a, b) => b.s - a.s);
        // Balance movies and shows in the 6 hero spotlight slides on Home!
        const HERO_LIMIT = 6;
        const picked = [];
        if (state.section === 'home') {
            const movies = scored.filter(e => e.x.Type === 'Movie').map(e => e.x);
            const shows = scored.filter(e => e.x.Type === 'Series').map(e => e.x);
            let mi = 0, si = 0;
            while (picked.length < HERO_LIMIT && (mi < movies.length || si < shows.length)) {
                if (picked.length % 2 === 0) {
                    if (mi < movies.length) picked.push(movies[mi++]);
                    else if (si < shows.length) picked.push(shows[si++]);
                } else {
                    if (si < shows.length) picked.push(shows[si++]);
                    else if (mi < movies.length) picked.push(movies[mi++]);
                }
            }
        } else {
            picked.push(...scored.slice(0, HERO_LIMIT).map(e => e.x));
        }
        state.heroPool = picked;
        state.heroIndex = 0;
    }

    // ----------------------------------------------------------------------
    // Shell DOM Mounting & Lifecycle
    // ----------------------------------------------------------------------
    function ensureShellDom() {
        if (document.getElementById('nf-root')) return;

        const root = document.createElement('div');
        root.id = 'nf-root';
        root.style.display = 'none';
        root.innerHTML = `
            <header class="nf-navbar" id="nf-navbar"></header>
            <main id="nf-main"></main>
            <nav class="nf-bottom-nav" id="nf-bottom-nav" aria-label="Primary navigation"></nav>
            <div id="nf-hover-portal" role="dialog" aria-label="Title preview"></div>
            <div id="nf-explore-backdrop" role="dialog" aria-modal="true" aria-label="Category titles">
                <div class="nf-explore-modal" id="nf-explore-modal"></div>
            </div>
            <div id="nf-modal-backdrop" role="dialog" aria-modal="true" aria-label="Title details">
                <div class="nf-modal" id="nf-modal"></div>
            </div>
            <div id="nf-category-sheet" role="dialog" aria-label="Categories"></div>
            <div id="nf-toast" role="status" aria-live="polite"></div>
        `;
        document.body.appendChild(root);

        // Next Episode overlay lives directly on body so it renders cleanly ABOVE Jellyfin's #/video player!
        const nextEp = document.createElement('div');
        nextEp.id = 'nf-nextep-overlay';
        nextEp.setAttribute('role', 'dialog');
        nextEp.setAttribute('aria-label', 'Next episode');
        document.body.appendChild(nextEp);

        const curtain = document.createElement('div');
        curtain.id = 'nf-play-curtain';
        curtain.innerHTML = '<div class="nf-spinner"></div><div style="font-size:15px;font-weight:600;letter-spacing:0.3px">Loading player...</div>';
        document.body.appendChild(curtain);

        const returnBtn = document.createElement('button');
        returnBtn.id = 'nf-classic-return-btn';
        returnBtn.style.display = 'none';
        returnBtn.innerHTML = `${brandRibbonSvg(16)} <span>Switch to Stream UI</span>`;
        returnBtn.addEventListener('click', () => {
            localStorage.removeItem(CLASSIC_KEY);
            returnBtn.style.display = 'none';
            evaluateRouteAndSync(true);
        });
        document.body.appendChild(returnBtn);

        root.addEventListener('scroll', () => {
            const nav = document.getElementById('nf-navbar');
            if (nav) nav.classList.toggle('scrolled', root.scrollTop > 20);
            if (root.scrollTop > 420 && state.heroTrailerActive) clearHeroTrailer();
            checkHoverPortalOffscreen();
        }, { passive: true });

        // Forward horizontal wheel / trackpad / Shift+wheel scrolling over the hover portal to its row track
        const hoverPortal = document.getElementById('nf-hover-portal');
        hoverPortal.addEventListener('wheel', (e) => {
            const track = state.hoverTrackEl;
            if (!track || !track.isConnected) return;
            const dx = Math.abs(e.deltaX) > 0 ? e.deltaX : (e.shiftKey ? e.deltaY : 0);
            if (!dx) return;
            if (!e.shiftKey && Math.abs(e.deltaY) > Math.abs(e.deltaX)) return;
            const deltaPx = e.deltaMode === 1 ? dx * 32 : (e.deltaMode === 2 ? dx * track.clientWidth : dx);
            e.preventDefault();
            const before = track.scrollLeft;
            track.scrollBy({ left: deltaPx, behavior: 'instant' });
            if (track.scrollLeft !== before && Math.abs(track.scrollLeft - state.hoverTrackScrollStart) > 4) {
                hideHoverPortal(false);
            }
        }, { passive: false });

        const modalBackdrop = document.getElementById('nf-modal-backdrop');
        modalBackdrop.addEventListener('click', (e) => {
            if (e.target === modalBackdrop) closeModal();
        });

        const exploreBackdrop = document.getElementById('nf-explore-backdrop');
        exploreBackdrop.addEventListener('click', (e) => {
            if (e.target === exploreBackdrop) closeExploreModal();
        });

        document.addEventListener('keydown', (e) => {
            if (!state.active) return;
            if (e.key === 'Escape') {
                if (document.getElementById('nf-category-sheet').classList.contains('open')) {
                    closeCategorySheet();
                } else if (state.modalItem) {
                    closeModal();
                } else if (state.exploreState) {
                    closeExploreModal();
                } else if (state.section === 'search') {
                    clearSearch();
                }
            }
        });

        root.addEventListener('click', (e) => {
            if (!e.target.closest('.nf-dropdown-wrap')) {
                document.querySelectorAll('.nf-dropdown-wrap.open').forEach(el => el.classList.remove('open'));
            }
        });

        document.addEventListener('visibilitychange', () => {
            if (document.hidden) {
                clearHeroTrailer();
                hideHoverPortal(true);
            } else if ((state.wasOnVideo || state.playedFromShell) && !getCurrentRoute().includes('/video')) {
                // Returning from native Android/iOS player (ExoPlayer) back to the WebView!
                evaluateRouteAndSync(false);
            }
        });

        let resizeTimer = null;
        window.addEventListener('resize', () => {
            clearTimeout(resizeTimer);
            resizeTimer = setTimeout(() => {
                if (!state.active) return;
                const nowMobile = isMobileViewport();
                if (nowMobile !== state.lastViewportMobile) {
                    state.lastViewportMobile = nowMobile;
                    clearHeroTrailer();
                    hideHoverPortal(true);
                    renderNavbar();
                    renderMainContent();
                }
            }, 180);
        });
    }

    function activateShell() {
        ensureShellDom();
        wrapNativeShellExit();
        const root = document.getElementById('nf-root');
        const returnBtn = document.getElementById('nf-classic-return-btn');
        if (returnBtn) returnBtn.style.display = 'none';
        root.style.display = 'block';
        document.documentElement.classList.add('nf-active');
        document.body.classList.add('nf-active');
        document.body.classList.remove('nf-from-shell');
        state.active = true;
        syncBackSentinel();
    }

    function deactivateShellForNativeNavigation() {
        clearHeroTrailer();
        hideHoverPortal(true);
        if (window.NF_SAT_TV && window.NF_SAT_TV.isOpen && window.NF_SAT_TV.isOpen()) {
            window.NF_SAT_TV.close(true);
        }
        const root = document.getElementById('nf-root');
        if (root) root.style.display = 'none';
        document.documentElement.classList.remove('nf-active');
        document.body.classList.remove('nf-active');
        document.body.classList.remove('nf-modal-open');
        state.active = false;
        syncBackSentinel();
    }

    // ----------------------------------------------------------------------
    // Navbar, Categories Popover, Mobile Pills & Bottom Bar
    // ----------------------------------------------------------------------
    function getAvailableCategoryNames() {
        const activeCurated = CURATED_CATEGORIES
            .filter(cat => state.items.some(cat.match))
            .map(cat => cat.title);
        const rawExtras = state.genres.filter(g => !activeCurated.some(c => c.toLowerCase().includes(g.toLowerCase())));
        return [...activeCurated, ...rawExtras];
    }

    function renderNavbar() {
        const nav = document.getElementById('nf-navbar');
        if (!nav) return;

        const cfg = state.config;
        const userName = state.user ? state.user.Name : 'User';
        const isAdmin = !!(state.user && state.user.Policy && state.user.Policy.IsAdministrator);
        const initial = (userName[0] || 'U').toUpperCase();
        const avatarImg = (state.user && state.user.PrimaryImageTag)
            ? `<img src="${getServerBase()}/Users/${state.user.Id}/Images/Primary?tag=${encodeURIComponent(state.user.PrimaryImageTag)}&maxWidth=96" alt="${esc(userName)}">`
            : esc(initial);

        const brandHtml = cfg.logoUrl
            ? `<img class="nf-brand-logo-img" src="${esc(cfg.logoUrl)}" alt="${esc(cfg.brandName)}">`
            : `<span class="nf-brand-wordmark">${esc(cfg.brandName)}</span>`;

        const latestCount = Math.min(state.latestItems.length, 9);
        const allCats = getAvailableCategoryNames();

        nav.innerHTML = `
            <div class="nf-nav-left">
                <button class="nf-brand" id="nf-brand-btn" aria-label="Home">${brandHtml}</button>
                <ul class="nf-nav-links">
                    <li><button class="nf-nav-link ${state.section === 'home' && !state.selectedGenre ? 'active' : ''}" data-section="home">Home</button></li>
                    <li><button class="nf-nav-link ${state.section === 'shows' ? 'active' : ''}" data-section="shows">TV Shows</button></li>
                    <li><button class="nf-nav-link ${state.section === 'movies' ? 'active' : ''}" data-section="movies">Movies</button></li>
                    <li><button class="nf-nav-link ${state.section === 'new' ? 'active' : ''}" data-section="new">New &amp; Popular</button></li>
                    <li><button class="nf-nav-link ${state.section === 'mylist' ? 'active' : ''}" data-section="mylist">My List</button></li>
                    ${cfg.enableLiveTvMode !== false ? `<li><button class="nf-nav-link nf-nav-livetv" id="nf-open-livetv" type="button"><span class="nf-sat-nav-dot"></span>Live TV</button></li>` : ''}
                    <li class="nf-dropdown-wrap" id="nf-cat-wrap">
                        <button class="nf-nav-link ${state.selectedGenre ? 'active' : ''}" id="nf-cat-btn" type="button">
                            ${state.selectedGenre ? esc(state.selectedGenre) : 'Categories'} <span class="nf-caret" style="margin-left:3px;"></span>
                        </button>
                        <div class="nf-dropdown-menu nf-categories-menu">
                            <div class="nf-categories-grid">
                                <button class="nf-cat-pop-btn ${!state.selectedGenre ? 'active' : ''}" data-pick-cat="">All Genres</button>
                                ${allCats.map(c => `<button class="nf-cat-pop-btn ${state.selectedGenre === c ? 'active' : ''}" data-pick-cat="${esc(c)}" title="${esc(c)}">${esc(c)}</button>`).join('')}
                            </div>
                        </div>
                    </li>
                </ul>
            </div>
            <div class="nf-nav-right">
                <div class="nf-search-wrap ${state.section === 'search' || state.searchQuery ? 'open' : ''} ${state.searchQuery ? 'has-query' : ''}" id="nf-search-wrap">
                    <button class="nf-icon-btn" id="nf-search-toggle" aria-label="Search">${ICONS.search}</button>
                    <input type="text" class="nf-search-input" id="nf-search-input" placeholder="Titles, people, genres" value="${esc(state.searchQuery)}" autocomplete="off" />
                    <button class="nf-search-clear" id="nf-search-clear" aria-label="Clear search">&times;</button>
                </div>

                <div class="nf-dropdown-wrap" id="nf-notif-wrap">
                    <button class="nf-icon-btn" id="nf-notif-btn" aria-label="Recently added">
                        ${ICONS.bell}
                        ${latestCount > 0 ? `<span class="nf-notif-badge">${latestCount}</span>` : ''}
                    </button>
                    <div class="nf-dropdown-menu nf-notif-menu" id="nf-notif-menu">
                        ${renderNotificationsList()}
                    </div>
                </div>

                <div class="nf-dropdown-wrap" id="nf-profile-wrap">
                    <button class="nf-avatar-btn" id="nf-profile-btn" aria-label="Account menu">
                        <span class="nf-avatar">${avatarImg}</span>
                        <span class="nf-caret"></span>
                    </button>
                    <div class="nf-dropdown-menu">
                        <div class="nf-dropdown-header">
                            <span class="nf-avatar">${avatarImg}</span>
                            <div><strong>${esc(userName)}</strong>${isAdmin ? 'Administrator' : 'Member'}</div>
                        </div>
                        <button class="nf-dropdown-item" id="nf-menu-mylist-count" data-menu-action="mylist">My List (${state.favoriteIds.size})</button>
                        <button class="nf-dropdown-item" data-menu-action="preferences">Jellyfin Preferences</button>
                        ${isAdmin ? `<button class="nf-dropdown-item" data-menu-action="dashboard">Admin Dashboard</button>` : ''}
                        ${cfg.allowClassicToggle ? `<button class="nf-dropdown-item" data-menu-action="classic">Switch to Classic Jellyfin</button>` : ''}
                        <div class="nf-dropdown-divider"></div>
                        <button class="nf-dropdown-item" data-menu-action="signout">Sign Out</button>
                    </div>
                </div>
            </div>
        `;

        renderMobileChrome();
        wireNavbarEvents();
    }

    function renderNotificationsList() {
        const recent = state.latestItems.slice(0, 7);
        if (!recent.length) {
            return '<div style="padding:18px;text-align:center;color:#999;font-size:13px;">No recent additions yet.</div>';
        }
        return recent.map(item => `
            <button class="nf-notif-item" data-open-modal="${item.Id}">
                <img class="nf-notif-thumb" src="${esc(imgUrl(item, 'Thumb', 320))}" alt="">
                <div class="nf-notif-info">
                    <div class="nf-notif-label">New ${item.Type === 'Series' ? 'Series' : 'Arrival'}</div>
                    <div class="nf-notif-title">${esc(item.Name)}</div>
                    <div class="nf-notif-meta">${item.ProductionYear || ''} ${item.OfficialRating ? '&bull; ' + esc(item.OfficialRating) : ''}</div>
                </div>
            </button>
        `).join('');
    }

    function renderMobileChrome() {
        const bnav = document.getElementById('nf-bottom-nav');
        if (bnav) {
            bnav.innerHTML = `
                <button class="nf-bnav-btn ${state.section === 'home' ? 'active' : ''}" data-section="home">${ICONS.home}<span>Home</span></button>
                <button class="nf-bnav-btn ${state.section === 'new' ? 'active' : ''}" data-section="new">${ICONS.flame}<span>New &amp; Hot</span></button>
                ${state.config.enableLiveTvMode !== false
                    ? `<button class="nf-bnav-btn" id="nf-bnav-livetv" type="button">${ICONS.tv}<span>Live TV</span></button>`
                    : ''}
                <button class="nf-bnav-btn ${state.section === 'mylist' ? 'active' : ''}" data-section="mylist">${ICONS.bookmark}<span>My List</span></button>
                <button class="nf-bnav-btn" id="nf-bnav-categories">${ICONS.grid}<span>Categories</span></button>
            `;
            bnav.querySelectorAll('[data-section]').forEach(btn => {
                btn.addEventListener('click', () => switchSection(btn.dataset.section));
            });
            bnav.querySelector('#nf-bnav-categories')?.addEventListener('click', openCategorySheet);
            bnav.querySelector('#nf-bnav-livetv')?.addEventListener('click', openLiveTvOverlay);
        }
    }

    // ----------------------------------------------------------------------
    // In-App Back Button (Jellyfin Android App, iOS Swipe & Browser History)
    // ----------------------------------------------------------------------
    function hasActiveInAppLayer() {
        if (window.NF_SAT_TV && window.NF_SAT_TV.isOpen && window.NF_SAT_TV.isOpen()) return true;
        if (!state.active) return false;
        if (state.modalItem) return true;
        if (state.exploreState) return true;
        const catSheet = document.getElementById('nf-category-sheet');
        if (catSheet && catSheet.classList.contains('open')) return true;
        if (state.section === 'search' || state.searchQuery) return true;
        if (state.section !== 'home' || state.selectedGenre) return true;
        return false;
    }

    // Jellyfin Android App's appRouter.canGoBack() checks `.dialogContainer` when on `/home` before exiting the app!
    // Keeping a zero-size `.dialogContainer > .dialog.opened` sentinel while any Stream UI layer is open guarantees
    // Jellyfin's inputManager routes Back to our command/popstate handler instead of calling NativeShell.AppHost.exit().
    function syncBackSentinel() {
        let sentinel = document.getElementById('nf-back-sentinel');
        const need = hasActiveInAppLayer();
        if (need && !sentinel) {
            sentinel = document.createElement('div');
            sentinel.id = 'nf-back-sentinel';
            sentinel.className = 'dialogContainer';
            sentinel.style.cssText = 'position:fixed;width:0;height:0;overflow:hidden;pointer-events:none;opacity:0;';
            sentinel.innerHTML = '<div class="dialog opened"></div>';
            document.body.appendChild(sentinel);
        } else if (!need && sentinel) {
            sentinel.remove();
        }
    }

    function wrapNativeShellExit() {
        const host = window.NativeShell && window.NativeShell.AppHost;
        if (!host || typeof host.exit !== 'function' || host.__nfExitWrapped) return;
        const origExit = host.exit.bind(host);
        host.exit = function () {
            if (!getCurrentRoute().includes('/video') && hasActiveInAppLayer() && handleInAppBack(false)) {
                return;
            }
            return origExit();
        };
        host.__nfExitWrapped = true;
    }

    function pushUiHistory(layer) {
        try {
            const nextDepth = ++state.uiHistoryDepth;
            const hashUrl = `#/home?nf=${nextDepth}&v=${encodeURIComponent(layer || 'ui')}`;
            window.history.pushState({ nfUi: layer, nfDepth: nextDepth }, '', hashUrl);
        } catch { /* ignore */ }
        syncBackSentinel();
    }

    function popUiHistory(count = 1) {
        const n = Math.min(count, state.uiHistoryDepth);
        if (n <= 0) {
            syncBackSentinel();
            return;
        }
        state.uiHistoryDepth = Math.max(0, state.uiHistoryDepth - n);
        const match = window.location.hash.match(/[?&]nf=(\d+)/);
        if (!match) {
            syncBackSentinel();
            return;
        }
        const safeStep = Math.min(n, Math.max(1, parseInt(match[1], 10) || 1));
        state.ignorePopUntil = Date.now() + 450;
        try {
            window.history.go(-safeStep);
        } catch {
            state.ignorePopUntil = 0;
        }
        syncBackSentinel();
    }

    function handleInAppBack(alreadyPoppedHistory = true) {
        const finish = (handled) => {
            if (handled && !alreadyPoppedHistory) {
                popUiHistory(1);
            } else {
                syncBackSentinel();
            }
            return handled;
        };

        // 1. Live TV Full Screen -> return to Live TV Guide (small viewer)
        if (window.NF_SAT_TV && window.NF_SAT_TV.isFullscreen && window.NF_SAT_TV.isFullscreen()) {
            window.NF_SAT_TV.exitFullscreen(true);
            return finish(true);
        }
        // 2. Live TV Guide -> close Live TV back to Stream UI
        if (window.NF_SAT_TV && window.NF_SAT_TV.isOpen && window.NF_SAT_TV.isOpen()) {
            window.NF_SAT_TV.close(true);
            return finish(true);
        }
        // 3. Show / Movie Detail Modal -> close modal back to Stream UI
        if (state.modalItem) {
            closeModal(false, true);
            return finish(true);
        }
        // 4. Explore All Modal -> close Explore modal
        if (state.exploreState) {
            closeExploreModal(false, true);
            return finish(true);
        }
        // 5. Categories Sheet -> close sheet
        const catSheet = document.getElementById('nf-category-sheet');
        if (catSheet && catSheet.classList.contains('open')) {
            closeCategorySheet(true);
            return finish(true);
        }
        // 6. Search -> return cleanly to the exact tab/genre you were on before searching!
        if (state.section === 'search' || state.searchQuery) {
            const targetSec = (state.preSearchSection && state.preSearchSection !== 'search') ? state.preSearchSection : 'home';
            const restoreGenre = state.preSearchGenre || '';
            state.selectedGenre = restoreGenre;
            switchSection(targetSec, { fromHistoryPop: true, preserveGenre: !!restoreGenre });
            return finish(true);
        }
        // 7. Genre filter / Non-Home Tab -> return cleanly to Home
        if (state.section !== 'home' || state.selectedGenre) {
            switchSection('home', { fromHistoryPop: true });
            return finish(true);
        }
        return finish(false);
    }

    function openLiveTvOverlay() {
        if (!window.NF_SAT_TV) return;
        clearHeroTrailer();
        clearTimeout(state.heroAutoTimer);
        hideHoverPortal(true);
        closeModal(true, true);
        closeExploreModal(true, true);
        window.NF_SAT_TV.open({
            apiFetch,
            apiFetchText,
            getServerBase,
            getToken,
            onHistoryPush: (tag) => pushUiHistory(tag),
            onHistoryPop: (n) => popUiHistory(n),
            onClose: () => {
                syncBackSentinel();
                if (state.active && state.heroPool[state.heroIndex]) {
                    scheduleHeroTrailer(state.heroPool[state.heroIndex], false);
                }
            }
        }, 'guide');
    }

    function wireNavbarEvents() {
        document.getElementById('nf-brand-btn')?.addEventListener('click', () => switchSection('home'));
        document.querySelectorAll('#nf-navbar [data-section]').forEach(btn => {
            btn.addEventListener('click', () => switchSection(btn.dataset.section));
        });

        document.getElementById('nf-open-livetv')?.addEventListener('click', openLiveTvOverlay);

        // Categories dropdown (Desktop)
        document.getElementById('nf-cat-btn')?.addEventListener('click', (e) => {
            e.stopPropagation();
            const wrap = document.getElementById('nf-cat-wrap');
            document.getElementById('nf-notif-wrap')?.classList.remove('open');
            document.getElementById('nf-profile-wrap')?.classList.remove('open');
            wrap.classList.toggle('open');
        });

        document.querySelectorAll('[data-pick-cat]').forEach(btn => {
            btn.addEventListener('click', () => {
                state.selectedGenre = btn.dataset.pickCat;
                if (state.section === 'search' || state.section === 'mylist' || state.section === 'new') {
                    state.section = 'home';
                }
                document.getElementById('nf-cat-wrap')?.classList.remove('open');
                refreshHeroPool();
                renderNavbar();
                renderMainContent();
            });
        });

        // Search
        const searchWrap = document.getElementById('nf-search-wrap');
        const searchToggle = document.getElementById('nf-search-toggle');
        const searchInput = document.getElementById('nf-search-input');
        const searchClear = document.getElementById('nf-search-clear');

        searchToggle?.addEventListener('click', () => {
            if (!searchWrap.classList.contains('open')) {
                searchWrap.classList.add('open');
                if (state.section !== 'search') {
                    state.preSearchSection = state.section || 'home';
                    state.preSearchGenre = state.selectedGenre || '';
                    const root = document.getElementById('nf-root');
                    if (root && state.section) state.tabScrollTop[state.section] = root.scrollTop;
                    pushUiHistory('search');
                    if (isMobileViewport()) {
                        state.section = 'search';
                        clearHeroTrailer();
                        clearTimeout(state.heroAutoTimer);
                        renderMobileChrome();
                        renderMainContent({ animate: true });
                        if (root) root.scrollTop = 0;
                    }
                }
                searchInput.focus();
            } else if (!searchInput.value.trim()) {
                if (state.section === 'search') {
                    clearSearch();
                } else {
                    searchWrap.classList.remove('open');
                    popUiHistory(1);
                }
            }
        });

        searchInput?.addEventListener('input', () => {
            const q = searchInput.value;
            state.searchQuery = q;
            searchWrap.classList.toggle('has-query', q.length > 0);
            clearTimeout(state.searchDebounceTimer);
            state.searchDebounceTimer = setTimeout(() => {
                state.searchDebounceTimer = null;
                runSearch(q);
            }, 220);
        });

        searchClear?.addEventListener('click', clearSearch);

        document.getElementById('nf-notif-btn')?.addEventListener('click', (e) => {
            e.stopPropagation();
            const wrap = document.getElementById('nf-notif-wrap');
            document.getElementById('nf-profile-wrap')?.classList.remove('open');
            document.getElementById('nf-cat-wrap')?.classList.remove('open');
            wrap.classList.toggle('open');
        });

        document.getElementById('nf-profile-btn')?.addEventListener('click', (e) => {
            e.stopPropagation();
            const wrap = document.getElementById('nf-profile-wrap');
            document.getElementById('nf-notif-wrap')?.classList.remove('open');
            document.getElementById('nf-cat-wrap')?.classList.remove('open');
            wrap.classList.toggle('open');
        });

        document.querySelectorAll('#nf-notif-menu [data-open-modal]').forEach(el => {
            el.addEventListener('click', () => {
                document.getElementById('nf-notif-wrap')?.classList.remove('open');
                openModal(el.dataset.openModal);
            });
        });

        document.querySelectorAll('[data-menu-action]').forEach(btn => {
            btn.addEventListener('click', () => {
                const action = btn.dataset.menuAction;
                document.getElementById('nf-profile-wrap')?.classList.remove('open');
                if (action === 'mylist') {
                    switchSection('mylist');
                } else if (action === 'dashboard') {
                    document.body.classList.remove('nf-from-shell');
                    navigateNative('/dashboard');
                } else if (action === 'preferences') {
                    document.body.classList.remove('nf-from-shell');
                    navigateNative('/mypreferencesmenu');
                } else if (action === 'classic') {
                    document.body.classList.remove('nf-from-shell');
                    localStorage.setItem(CLASSIC_KEY, '1');
                    deactivateShellForNativeNavigation();
                    const ret = document.getElementById('nf-classic-return-btn');
                    if (ret) ret.style.display = 'inline-flex';
                } else if (action === 'signout') {
                    document.body.classList.remove('nf-from-shell');
                    const api = getApiClient();
                    deactivateShellForNativeNavigation();
                    if (api && typeof api.logout === 'function') {
                        api.logout().finally(() => { window.location.hash = '#/login'; });
                    } else {
                        window.location.hash = '#/login';
                    }
                }
            });
        });
    }

    function switchSection(section, options = {}) {
        const fromHistoryPop = !!(options && options.fromHistoryPop);
        const preserveGenre = !!(options && options.preserveGenre);
        const root = document.getElementById('nf-root');
        const wasSearch = state.section === 'search' || !!state.searchQuery;
        const hadGenre = !!state.selectedGenre && !preserveGenre;
        const prevSection = state.section;

        // Always close the search bar UI cleanly when navigating to Home or any non-search tab!
        if (section !== 'search') {
            clearTimeout(state.searchDebounceTimer);
            state.searchDebounceTimer = null;
            state.searchQuery = '';
            state.searchResults = [];
            state.searchTypeFilter = 'all';
            const searchWrap = document.getElementById('nf-search-wrap');
            const searchInput = document.getElementById('nf-search-input');
            if (searchWrap) searchWrap.classList.remove('open', 'has-query');
            if (searchInput) searchInput.value = '';
        }

        // Clicking the ALREADY-ACTIVE tab again (e.g. tapping Home while on Home, with no search/genre filter)
        // smoothly scrolls back to the top instead of resetting mid-scroll!
        if (section === state.section && !wasSearch && !hadGenre) {
            state.tabScrollTop[section] = 0;
            if (root) root.scrollTo({ top: 0, behavior: 'smooth' });
            return;
        }

        // Push a lightweight history entry when leaving Home so phone Back returns to Home instead of exiting Jellyfin!
        if (!fromHistoryPop && prevSection === 'home' && section !== 'home') {
            pushUiHistory(`section:${section}`);
        }

        // Save current tab's scroll position so returning restores right where you left off!
        if (root && state.section && state.section !== 'search') {
            state.tabScrollTop[state.section] = root.scrollTop;
        }

        if (section === 'home' && !preserveGenre) state.selectedGenre = '';
        state.section = section;
        refreshHeroPool(false);
        clearHeroTrailer();
        clearTimeout(state.heroAutoTimer);
        hideHoverPortal(true);
        renderNavbar();
        renderMainContent({ animate: true });
        syncBackSentinel();

        // Restore saved scroll offset for this tab (or 0 if never visited / coming from genre filter)
        const targetScroll = (section === 'search' || hadGenre) ? 0 : (state.tabScrollTop[section] || 0);
        if (root) {
            requestAnimationFrame(() => {
                root.scrollTop = targetScroll;
            });
        }
    }

    async function runSearch(query) {
        const trimmed = (query || '').trim();
        if (!trimmed) {
            state.searchResults = [];
            if (state.section === 'search') {
                if (isMobileViewport()) {
                    renderMainContent();
                } else {
                    const targetSec = (state.preSearchSection && state.preSearchSection !== 'search') ? state.preSearchSection : 'home';
                    switchSection(targetSec);
                }
            }
            return;
        }
        const enteredSearchNow = state.section !== 'search';
        if (enteredSearchNow) {
            state.preSearchSection = state.section || 'home';
            state.preSearchGenre = state.selectedGenre || '';
            const root = document.getElementById('nf-root');
            if (root && state.section) state.tabScrollTop[state.section] = root.scrollTop;
            if (!window.location.hash.includes('v=search')) {
                pushUiHistory('search');
            }
        }
        state.section = 'search';
        clearHeroTrailer();
        clearTimeout(state.heroAutoTimer);
        const uid = getUserId();
        try {
            const fields = 'Overview,Genres,OfficialRating,CommunityRating,CriticRating,ProductionYear,RunTimeTicks,ChildCount';
            const res = await apiFetch(`/Users/${uid}/Items?Recursive=true&IncludeItemTypes=Movie,Series&SearchTerm=${encodeURIComponent(trimmed)}&Fields=${fields}&Limit=60`);
            let found = ((res && res.Items) ? res.Items : []).map(it => state.itemMap.get(it.Id) || registerItem(it));

            const lower = trimmed.toLowerCase();
            const localMatches = state.items.filter(item =>
                (item.Name || '').toLowerCase().includes(lower)
                || (item.Genres || []).some(g => g.toLowerCase().includes(lower))
                || (item.Tags || []).some(t => t.toLowerCase().includes(lower))
                || (item.Studios || []).some(s => (s.Name || '').toLowerCase().includes(lower))
            );
            const seen = new Set(found.map(i => i.Id));
            localMatches.forEach(m => { if (!seen.has(m.Id)) { seen.add(m.Id); found.push(m); } });
            state.searchResults = found;
        } catch {
            const lower = trimmed.toLowerCase();
            state.searchResults = state.items.filter(i => (i.Name || '').toLowerCase().includes(lower));
        }
        renderMobileChrome();
        renderMainContent({ animate: enteredSearchNow });
    }

    function clearSearch() {
        state.searchQuery = '';
        state.searchResults = [];
        const targetSec = (state.preSearchSection && state.preSearchSection !== 'search') ? state.preSearchSection : 'home';
        const restoreGenre = state.preSearchGenre || '';
        state.selectedGenre = restoreGenre;
        switchSection(targetSec, { preserveGenre: !!restoreGenre });
    }

    function openCategorySheet() {
        const sheet = document.getElementById('nf-category-sheet');
        if (!sheet) return;
        const cats = getAvailableCategoryNames();
        sheet.innerHTML = `
            <div class="nf-cat-type-bar">
                <button class="nf-cat-type-pill ${state.section === 'home' && !state.selectedGenre ? 'active' : ''}" data-cat-section="home" type="button">All</button>
                <button class="nf-cat-type-pill ${state.section === 'shows' ? 'active' : ''}" data-cat-section="shows" type="button">TV Shows</button>
                <button class="nf-cat-type-pill ${state.section === 'movies' ? 'active' : ''}" data-cat-section="movies" type="button">Movies</button>
            </div>
            <div class="nf-cat-list">
                <button class="nf-cat-item ${!state.selectedGenre && state.section === 'home' ? 'active' : ''}" data-cat="">All Genres</button>
                ${cats.map(g => `<button class="nf-cat-item ${state.selectedGenre === g ? 'active' : ''}" data-cat="${esc(g)}">${esc(g)}</button>`).join('')}
            </div>
            <button class="nf-cat-close" id="nf-cat-close" aria-label="Close categories">&times;</button>
        `;
        sheet.classList.add('mounted');
        requestAnimationFrame(() => sheet.classList.add('open'));
        pushUiHistory('cats');
        sheet.querySelectorAll('[data-cat-section]').forEach(btn => {
            btn.addEventListener('click', () => {
                const target = btn.dataset.catSection;
                state.selectedGenre = '';
                closeCategorySheet(false);
                switchSection(target);
            });
        });
        sheet.querySelectorAll('[data-cat]').forEach(btn => {
            btn.addEventListener('click', () => {
                state.selectedGenre = btn.dataset.cat;
                if (state.section === 'search' || state.section === 'mylist' || state.section === 'new') {
                    state.section = 'home';
                }
                // Reuse the open 'cats' history entry if a genre filter is selected, or pop it if clearing to All Genres
                closeCategorySheet(!!state.selectedGenre);
                refreshHeroPool(true);
                renderNavbar();
                renderMainContent({ animate: true });
                const root = document.getElementById('nf-root');
                if (root) root.scrollTop = 0;
            });
        });
        document.getElementById('nf-cat-close')?.addEventListener('click', () => closeCategorySheet(false));
    }

    function closeCategorySheet(fromHistoryPop = false) {
        const sheet = document.getElementById('nf-category-sheet');
        if (!sheet || !sheet.classList.contains('open')) return;
        sheet.classList.remove('open');
        if (!fromHistoryPop) popUiHistory(1);
        syncBackSentinel();
        setTimeout(() => {
            if (!sheet.classList.contains('open')) sheet.classList.remove('mounted');
        }, 220);
    }

    // ----------------------------------------------------------------------
    // Main Content Rendering (Home, Movies, TV Shows, New, My List, Search)
    // ----------------------------------------------------------------------
    function renderMainContent(options = {}) {
        const main = document.getElementById('nf-main');
        if (!main) return;
        const animate = !!(options && options.animate);
        const triggerEnterAnim = () => {
            if (!animate) return;
            main.classList.remove('nf-view-enter');
            void main.offsetWidth;
            main.classList.add('nf-view-enter');
        };

        if (!state.items.length) {
            main.innerHTML = `
                <div class="nf-loading-screen">
                    <div class="nf-spinner"></div>
                    <div style="color:#b3b3b3;font-size:15px;">Loading your library...</div>
                </div>
            `;
            return;
        }

        if (state.section === 'search') {
            renderSearchPage(main);
            triggerEnterAnim();
            return;
        }
        if (state.section === 'mylist') {
            renderMyListPage(main);
            triggerEnterAnim();
            return;
        }
        if (state.section === 'new') {
            renderNewAndPopularPage(main);
            triggerEnterAnim();
            return;
        }

        const heroItem = state.heroPool[state.heroIndex] || state.items[0];
        state.rowRegistry.clear();
        const rowsHtml = buildSectionRows();

        const subpageControls = (state.section === 'movies' || state.section === 'shows') ? `
            <div class="nf-subpage-header">
                <div class="nf-subpage-left">
                    <h1 class="nf-subpage-title">${state.section === 'movies' ? 'Movies' : 'TV Shows'}</h1>
                    <select class="nf-genre-select" id="nf-genre-select" aria-label="Filter by genre">
                        <option value="">Genres</option>
                        ${getAvailableCategoryNames().map(g => `<option value="${esc(g)}" ${state.selectedGenre === g ? 'selected' : ''}>${esc(g)}</option>`).join('')}
                    </select>
                </div>
            </div>
        ` : '';

        main.innerHTML = `
            ${heroItem ? renderHeroSection(heroItem) : ''}
            <div class="nf-rows-container ${!heroItem ? 'no-hero' : ''}">
                ${subpageControls}
                ${rowsHtml}
            </div>
        `;

        wireHeroEvents(heroItem);
        wireRowEvents();
        triggerEnterAnim();

        document.getElementById('nf-genre-select')?.addEventListener('change', (e) => {
            state.selectedGenre = e.target.value;
            refreshHeroPool();
            renderMainContent({ animate: true });
        });

        if (heroItem) {
            scheduleHeroTrailer(heroItem, false);
        }
    }

    function renderMetaPillsHtml(item, { compact = false } = {}) {
        const parts = [];
        if (state.config.showMatchScore) {
            const match = computeMatchScore(item);
            if (match !== null) {
                parts.push(`<span class="nf-match">${match}% Match</span>`);
            }
        }
        const yearStr = formatYearMeta(item);
        if (yearStr) {
            parts.push(`<span>${esc(yearStr)}</span>`);
        }
        if (item.OfficialRating) {
            parts.push(`<span class="nf-badge">${esc(item.OfficialRating)}</span>`);
        }
        const dur = formatDurationMeta(item, { detailed: !compact });
        if (dur) {
            parts.push(`<span>${esc(dur)}</span>`);
        }
        const qualityBadges = getQualityBadges(item);
        if (qualityBadges.length) {
            const toShow = compact ? qualityBadges.slice(0, 1) : qualityBadges;
            toShow.forEach(b => parts.push(`<span class="nf-badge nf-badge-hd">${esc(b)}</span>`));
        }
        if (state.config.showRatings && typeof item.CommunityRating === 'number' && item.CommunityRating > 0) {
            parts.push(`<span class="nf-rating-star">&#9733; ${item.CommunityRating.toFixed(1)}</span>`);
        }
        if (state.config.showRatings && typeof item.CriticRating === 'number' && item.CriticRating > 0) {
            parts.push(`<span class="nf-rating-critic">${Math.round(item.CriticRating)}%</span>`);
        }
        return parts.join('');
    }

    function renderHeroSection(item) {
        const isFav = state.favoriteIds.has(item.Id);
        const logo = imgUrl(item, 'Logo', 560);
        const backdrop = imgUrl(item, 'Backdrop', 1920, 92);
        const poster = imgUrl(item, 'Primary', 900, 92);
        const cta = getPlayCtaInfo(item);
        const kickerText = item.Type === 'Series' ? 'SERIES' : 'FILM';
        const genresLine = (item.Genres || []).slice(0, 3).join(' &bull; ');

        if (isMobileViewport()) {
            return `
                <section class="nf-hero" id="nf-hero">
                    <div class="nf-hero-mobile-glow" style="background-image:url('${esc(poster || backdrop)}')"></div>
                    <div class="nf-hero-mobile-card" data-open-modal="${item.Id}">
                        <div class="nf-hero-media">
                            <img class="nf-hero-backdrop" src="${esc(poster || backdrop)}" alt="${esc(item.Name)}">
                            <div class="nf-hero-trailer-layer"></div>
                            <div class="nf-hero-vignette-bottom"></div>
                        </div>
                        <button class="nf-hero-mobile-trailer-btn" id="nf-mobile-trailer-btn" type="button">
                            ${ICONS.film} <span>Preview Trailer</span>
                        </button>
                        <div class="nf-hero-content">
                            <div class="nf-hero-info">
                                ${logo
                                    ? `<img class="nf-hero-logo" src="${esc(logo)}" alt="${esc(item.Name)}">`
                                    : `<h1 class="nf-hero-title">${esc(item.Name)}</h1>`}
                                <div class="nf-meta-row">${renderMetaPillsHtml(item, { compact: true })}</div>
                                ${genresLine ? `<div class="nf-hero-mobile-genres">${genresLine}</div>` : ''}
                                <div class="nf-hero-actions">
                                    <button class="nf-btn nf-btn-play" id="nf-hero-play" type="button">${ICONS.play} <span>${esc(cta.label)}</span></button>
                                    <button class="nf-btn nf-btn-info ${isFav ? 'active' : ''}" id="nf-hero-list" data-nf-fav-btn="${item.Id}" data-nf-fav-variant="pill" type="button">${isFav ? ICONS.check : ICONS.plus} <span>My List</span></button>
                                </div>
                            </div>
                        </div>
                    </div>
                    ${state.heroPool.length > 1 ? `
                        <div class="nf-hero-mobile-dots" aria-label="Featured spotlight slides">
                            ${state.heroPool.map((h, idx) => `<button class="nf-hero-mobile-dot ${idx === state.heroIndex ? 'active' : ''}" data-hero-idx="${idx}" aria-label="Featured ${idx + 1}" type="button"></button>`).join('')}
                        </div>
                    ` : ''}
                </section>
            `;
        }

        return `
            <section class="nf-hero" id="nf-hero">
                <div class="nf-hero-media">
                    <img class="nf-hero-backdrop ken-burns" src="${esc(backdrop || poster)}" alt="${esc(item.Name)}">
                    <div class="nf-hero-trailer-layer"></div>
                    <div class="nf-hero-vignette-left"></div>
                    <div class="nf-hero-vignette-bottom"></div>
                </div>

                ${state.heroPool.length > 1 ? `
                    <button class="nf-hero-nav-btn prev" id="nf-hero-prev" aria-label="Previous featured title">${ICONS.chevronLeft}</button>
                    <button class="nf-hero-nav-btn next" id="nf-hero-next" aria-label="Next featured title">${ICONS.chevronRight}</button>
                    <div class="nf-hero-dots">
                        ${state.heroPool.map((h, idx) => `<button class="nf-hero-dot ${idx === state.heroIndex ? 'active' : ''}" data-hero-idx="${idx}" aria-label="Featured ${idx + 1}"></button>`).join('')}
                    </div>
                ` : ''}

                <div class="nf-hero-content">
                    <div class="nf-hero-info">
                        <div class="nf-hero-kicker">
                            ${brandRibbonSvg(20)}
                            <span>${kickerText}</span>
                        </div>
                        <div class="nf-hero-logo-wrap">
                            ${logo
                                ? `<img class="nf-hero-logo" src="${esc(logo)}" alt="${esc(item.Name)}">`
                                : `<h1 class="nf-hero-title">${esc(item.Name)}</h1>`}
                        </div>
                        <div class="nf-hero-collapsible">
                            <div class="nf-meta-row">${renderMetaPillsHtml(item)}</div>
                            ${item.Overview ? `<p class="nf-hero-overview">${esc(item.Overview)}</p>` : ''}
                        </div>
                        <div class="nf-hero-actions">
                            <button class="nf-btn nf-btn-play" id="nf-hero-play" type="button">${ICONS.play} <span>${esc(cta.label)}</span></button>
                            <button class="nf-btn nf-btn-info" id="nf-hero-info" type="button">${ICONS.info} <span>More Info</span></button>
                            <button class="nf-btn-circle nf-tooltip-btn ${isFav ? 'active' : ''}" id="nf-hero-list" data-nf-fav-btn="${item.Id}" data-tooltip="${isFav ? 'Remove from My List' : 'Add to My List'}" aria-label="${isFav ? 'Remove from My List' : 'Add to My List'}" type="button">
                                ${isFav ? ICONS.check : ICONS.plus}
                            </button>
                        </div>
                    </div>

                    <div class="nf-hero-right">
                        <span class="nf-hero-trailer-status" id="nf-hero-trailer-badge" style="display:none;"></span>
                        <button class="nf-btn-circle nf-tooltip-btn" id="nf-hero-replay" data-tooltip="Replay trailer" aria-label="Replay trailer" type="button">${ICONS.replay}</button>
                        <button class="nf-btn-circle nf-tooltip-btn" id="nf-hero-mute" data-tooltip="Toggle sound" aria-label="Toggle trailer sound" type="button">${state.heroMuted ? ICONS.volumeOff : ICONS.volumeOn}</button>
                        ${item.OfficialRating ? `<div class="nf-maturity-flag">${esc(item.OfficialRating)}</div>` : ''}
                    </div>
                </div>
            </section>
        `;
    }

    function wireHeroEvents(item) {
        if (!item) return;

        document.getElementById('nf-hero-play')?.addEventListener('click', (e) => {
            e.stopPropagation();
            const cta = getPlayCtaInfo(item);
            playItem(cta.targetItem, { resume: cta.resume });
        });

        document.getElementById('nf-hero-info')?.addEventListener('click', (e) => {
            e.stopPropagation();
            openModal(item.Id);
        });

        document.getElementById('nf-hero-list')?.addEventListener('click', (e) => {
            e.stopPropagation();
            toggleMyList(item.Id, e.currentTarget);
        });

        document.getElementById('nf-mobile-trailer-btn')?.addEventListener('click', (e) => {
            e.stopPropagation();
            openModal(item.Id);
        });

        let heroSwiped = false;
        const mobileCard = document.querySelector('.nf-hero-mobile-card');
        mobileCard?.addEventListener('click', (e) => {
            if (heroSwiped) {
                heroSwiped = false;
                e.preventDefault();
                return;
            }
            openModal(item.Id);
        });

        document.getElementById('nf-hero-mute')?.addEventListener('click', () => {
            state.heroMuted = !state.heroMuted;
            const btn = document.getElementById('nf-hero-mute');
            if (btn) btn.innerHTML = state.heroMuted ? ICONS.volumeOff : ICONS.volumeOn;
            setTrailerMuted(document.querySelector('.nf-hero-trailer-layer'), state.heroMuted);
        });

        document.getElementById('nf-hero-replay')?.addEventListener('click', async () => {
            const trailers = await fetchTrailers(item.Id);
            if (!trailers.length) {
                showToast('No trailer available for this title');
                return;
            }
            scheduleHeroTrailer(item, true);
        });

        const swapHeroOnly = () => {
            clearHeroTrailer();
            clearTimeout(state.heroAutoTimer);
            const nextHero = state.heroPool[state.heroIndex];
            const currentHeroEl = document.getElementById('nf-hero');
            if (!nextHero || !currentHeroEl) {
                renderMainContent();
                return;
            }
            const temp = document.createElement('div');
            temp.innerHTML = renderHeroSection(nextHero);
            const replacement = temp.firstElementChild;
            if (replacement) {
                currentHeroEl.replaceWith(replacement);
                wireHeroEvents(nextHero);
                scheduleHeroTrailer(nextHero, false);
            }
        };

        document.getElementById('nf-hero-prev')?.addEventListener('click', () => {
            state.heroIndex = (state.heroIndex - 1 + state.heroPool.length) % state.heroPool.length;
            swapHeroOnly();
        });

        document.getElementById('nf-hero-next')?.addEventListener('click', () => {
            state.heroIndex = (state.heroIndex + 1) % state.heroPool.length;
            swapHeroOnly();
        });

        document.querySelectorAll('[data-hero-idx]').forEach(dot => {
            dot.addEventListener('click', (e) => {
                e.stopPropagation();
                state.heroIndex = parseInt(dot.dataset.heroIdx, 10) || 0;
                swapHeroOnly();
            });
        });

        // Pause auto-scroll while hovering desktop hero or touching mobile hero
        const heroEl = document.getElementById('nf-hero');
        heroEl?.addEventListener('mouseenter', () => { state.heroHovering = true; });
        heroEl?.addEventListener('mouseleave', () => { state.heroHovering = false; });

        // Smooth touch swipe left/right across all 6 featured headline titles on mobile!
        if (mobileCard && state.heroPool.length > 1) {
            let startX = null;
            let startY = null;
            mobileCard.addEventListener('touchstart', (e) => {
                if (e.touches.length === 1) {
                    startX = e.touches[0].clientX;
                    startY = e.touches[0].clientY;
                    state.heroHovering = true;
                }
            }, { passive: true });
            mobileCard.addEventListener('touchend', (e) => {
                state.heroHovering = false;
                if (startX === null || startY === null) return;
                const dx = e.changedTouches[0].clientX - startX;
                const dy = e.changedTouches[0].clientY - startY;
                startX = null;
                startY = null;
                if (Math.abs(dx) > 42 && Math.abs(dx) > Math.abs(dy) * 1.15) {
                    heroSwiped = true;
                    state.heroIndex = (state.heroIndex + (dx < 0 ? 1 : -1) + state.heroPool.length) % state.heroPool.length;
                    swapHeroOnly();
                }
            }, { passive: true });
        }

        // Hero Auto-Scroll (advances every 8s when idle & no trailer/modal/LiveTV active)
        scheduleHeroAutoScroll();
    }

    function scheduleHeroAutoScroll() {
        clearTimeout(state.heroAutoTimer);
        if (state.heroPool.length <= 1) return;
        const scheduleNextTick = () => {
            clearTimeout(state.heroAutoTimer);
            state.heroAutoTimer = setTimeout(() => {
                const root = document.getElementById('nf-root');
                const isBusy = !state.active
                    || state.heroHovering
                    || state.heroTrailerActive
                    || !!state.modalItem
                    || !!state.exploreState
                    || document.body.classList.contains('nf-sat-open')
                    || state.section === 'search'
                    || state.section === 'mylist'
                    || state.section === 'new'
                    || (root && root.scrollTop > 320);
                if (isBusy) {
                    scheduleNextTick();
                    return;
                }
                state.heroIndex = (state.heroIndex + 1) % state.heroPool.length;
                swapHeroOnly();
            }, 8000);
        };
        scheduleNextTick();
    }

    // ----------------------------------------------------------------------
    // Curated Rows & Real U.S. Top 10 Builder
    // ----------------------------------------------------------------------
    function resolveTop10List(kind, fallbackCatalog) {
        const entries = state.top10 && Array.isArray(state.top10[kind]) ? state.top10[kind] : [];
        if (entries.length > 0) {
            const resolved = [];
            entries.forEach(entry => {
                const it = state.itemMap.get(entry.itemId);
                if (it) {
                    resolved.push(Object.assign({}, it, {
                        _usChartRank: entry.usChartRank,
                        _usChartSource: entry.source,
                        _isTop10Fallback: !!entry.isFallback
                    }));
                }
            });
            if (resolved.length > 0) return resolved.slice(0, 10);
        }
        return (fallbackCatalog || [])
            .slice()
            .sort((a, b) => (b.CommunityRating || 0) - (a.CommunityRating || 0))
            .slice(0, 10);
    }

    function hashDiscovery(str, seed) {
        let h = (seed ^ 0x811c9dc5) >>> 0;
        for (let i = 0; i < str.length; i++) {
            h ^= str.charCodeAt(i);
            h = Math.imul(h, 16777619) >>> 0;
        }
        return (h >>> 0) / 4294967296;
    }

    function pickDiscoveryCarousel(matches, rowId, usedIds, limit = 30, balanceTypes = false) {
        if (!matches || !matches.length) return [];

        const scoreItem = (item) => {
            const rating = Math.min(8.6, Math.max(5.5, Number(item.CommunityRating || 7.0)));
            const isPlayed = !!(item.UserData && item.UserData.Played);
            const hasBackdrop = !!(item.BackdropImageTags && item.BackdropImageTags.length);
            const hasThumb = !!(item.ImageTags && item.ImageTags.Thumb);
            const jitter = hashDiscovery(`${rowId}:${item.Id}`, state.discoverySeed);
            // Smooth rating blend + unwatched boost + rich art boost + strong session rotation
            // so huge libraries surface fresh, varied movies & shows instead of the same top 6 forever!
            return (rating * 0.25)
                + (isPlayed ? -1.4 : 1.1)
                + ((hasThumb || hasBackdrop) ? 0.35 : 0)
                + (jitter * 3.8);
        };

        const rankPool = (pool) => pool
            .map(item => ({ item, score: scoreItem(item) }))
            .sort((a, b) => b.score - a.score)
            .map(x => x.item);

        const fresh = matches.filter(i => !usedIds.has(i.Id));
        const rankedFresh = rankPool(fresh);

        let picked = rankedFresh;
        if (balanceTypes && rankedFresh.length >= 6) {
            const movies = rankedFresh.filter(i => i.Type === 'Movie');
            const shows = rankedFresh.filter(i => i.Type === 'Series');
            if (movies.length >= 2 && shows.length >= 2) {
                const mixed = [];
                let mi = 0, si = 0;
                const startWithMovie = hashDiscovery(`mix:${rowId}`, state.discoverySeed) < 0.5;
                while (mixed.length < limit && (mi < movies.length || si < shows.length)) {
                    if ((mixed.length % 2 === 0) === startWithMovie) {
                        if (mi < movies.length) mixed.push(movies[mi++]);
                        else if (si < shows.length) mixed.push(shows[si++]);
                    } else {
                        if (si < shows.length) mixed.push(shows[si++]);
                        else if (mi < movies.length) mixed.push(movies[mi++]);
                    }
                }
                picked = mixed;
            }
        }

        picked = picked.slice(0, limit);

        // Only borrow already-shown items if a tiny niche genre has < 6 unique items left
        if (picked.length < Math.min(6, matches.length)) {
            const pickedSet = new Set(picked.map(i => i.Id));
            const fallback = rankPool(matches.filter(i => !pickedSet.has(i.Id)));
            for (const it of fallback) {
                if (picked.length >= Math.min(limit, Math.max(6, matches.length))) break;
                picked.push(it);
            }
        }

        picked.forEach(it => usedIds.add(it.Id));
        return picked;
    }

    function buildSectionRows() {
        const catalog = getFilteredCatalog();
        const rows = [];
        const usedCarouselIds = new Set();

        const markUsed = (list) => {
            if (!Array.isArray(list)) return;
            list.forEach(it => {
                if (!it) return;
                if (it.Id) usedCarouselIds.add(it.Id);
                if (it.SeriesId) usedCarouselIds.add(it.SeriesId);
            });
        };

        // 1. Unified Continue Watching (Resume + Next Up)
        if (state.section === 'home' && !state.selectedGenre && state.continueItems.length > 0) {
            markUsed(state.continueItems);
            rows.push(renderRowHtml(`Continue Watching for ${state.user ? state.user.Name : 'You'}`, state.continueItems, {
                variant: 'continue',
                explorable: false
            }));
        }

        // 2. Real U.S. Top 10 Ranked Row (matched in strict rank order against full library!)
        if (state.config.showTop10Row && !state.selectedGenre && catalog.length >= 3) {
            const top10Kind = state.section === 'movies' ? 'movies' : (state.section === 'shows' ? 'shows' : 'all');
            const top10 = resolveTop10List(top10Kind, catalog);
            markUsed(top10);
            const label = state.section === 'movies'
                ? 'Top 10 Movies in the U.S. Today'
                : state.section === 'shows'
                    ? 'Top 10 TV Shows in the U.S. Today'
                    : 'Top 10 in the U.S. Today';
            rows.push(renderRowHtml(label, top10, { variant: 'top10', explorable: false, isTop10Row: true }));
        }

        // 3. My List Row
        if (state.section === 'home' && !state.selectedGenre && state.favoriteIds.size > 0) {
            const favs = state.items.filter(i => state.favoriteIds.has(i.Id));
            if (favs.length > 0) {
                markUsed(favs.slice(0, 12));
                rows.push(renderRowHtml('My List', favs, { isMyListRow: true }));
            }
        }

        // 4. New on <BrandName> (Recently Added, always sorted newest-first by DateCreated!)
        if (!state.selectedGenre) {
            const recentSource = state.latestItems.length
                ? state.latestItems
                : catalog.slice().sort((a, b) => new Date(b.DateCreated || 0) - new Date(a.DateCreated || 0));
            const recent = recentSource
                .filter(i => state.section === 'home'
                    || (state.section === 'movies' && i.Type === 'Movie')
                    || (state.section === 'shows' && i.Type === 'Series'))
                .sort((a, b) => new Date(b.DateCreated || 0) - new Date(a.DateCreated || 0))
                .slice(0, 20);
            if (recent.length > 0) {
                markUsed(recent);
                rows.push(renderRowHtml(`New on ${state.config.brandName}`, recent, { badgeRecent: true }));
            }
        }

        // 5. Personalized "Because You Watched <Title>" (deduped against earlier rows when possible)
        if (state.section === 'home' && !state.selectedGenre && state.becauseYouWatched && state.becauseYouWatched.items.length >= 2) {
            const bywFresh = state.becauseYouWatched.items.filter(i => !usedCarouselIds.has(i.Id));
            const bywShow = bywFresh.length >= 4 ? bywFresh : state.becauseYouWatched.items;
            markUsed(bywShow);
            rows.push(renderRowHtml(`Because You Watched ${state.becauseYouWatched.seedTitle}`, state.becauseYouWatched.items, {
                carouselItems: bywShow
            }));
        }

        // 6. If a specific Category / Genre is selected, render clean Explore Grid (entire library!)
        if (state.selectedGenre) {
            rows.push(`
                <section class="nf-row">
                    <div class="nf-row-header">
                        <h2 class="nf-row-title">${esc(state.selectedGenre)} <span class="nf-row-count">${catalog.length} titles</span></h2>
                    </div>
                    <div class="nf-grid">
                        ${catalog.map(item => renderCardHtml(item)).join('')}
                    </div>
                </section>
            `);
            return rows.join('');
        }

        // 7. Curated Categories:
        //    - Cross-row deduplicated so every row surfaces unique, fresh titles from across your whole library!
        //    - Balanced mix of movies & TV shows on Home so one genre/anime never dominates every row!
        //    - Explore All still holds 100% of matching titles in that category.
        const balanceHome = state.section === 'home';
        CURATED_CATEGORIES.forEach(cat => {
            if (state.section === 'movies' && cat.id === 'binge-tv') return;
            const matches = catalog
                .filter(cat.match)
                .sort((a, b) => (b.CommunityRating || 0) - (a.CommunityRating || 0));
            if (matches.length >= 2) {
                const carouselItems = pickDiscoveryCarousel(
                    matches,
                    cat.id,
                    usedCarouselIds,
                    30,
                    balanceHome && cat.id !== 'binge-tv'
                );
                rows.push(renderRowHtml(cat.title, matches, { carouselItems, carouselLimit: 30 }));
            }
        });

        // 8. Hidden Gems You Haven't Watched (fresh unwatched picks that haven't appeared in any row above)
        const hiddenGemsPool = catalog
            .filter(i => !(i.UserData && i.UserData.Played) && (i.CommunityRating || 0) >= 6.8)
            .sort((a, b) => (b.CommunityRating || 0) - (a.CommunityRating || 0));
        if (hiddenGemsPool.length >= 4) {
            const gemPicks = pickDiscoveryCarousel(hiddenGemsPool, 'hidden-gems', usedCarouselIds, 30, balanceHome);
            if (gemPicks.length >= 3) {
                rows.push(renderRowHtml('Hidden Gems to Discover', hiddenGemsPool, { carouselItems: gemPicks, carouselLimit: 30 }));
            }
        }

        // 9. Critically Acclaimed (deduped against rows above so it surfaces fresh acclaimed titles!)
        const acclaimed = catalog
            .filter(i => (i.CommunityRating || 0) >= 8.0)
            .sort((a, b) => (b.CommunityRating || 0) - (a.CommunityRating || 0));
        if (acclaimed.length >= 3) {
            const acclaimedPicks = pickDiscoveryCarousel(acclaimed, 'critically-acclaimed', usedCarouselIds, 30, balanceHome);
            rows.push(renderRowHtml('Critically Acclaimed', acclaimed, { carouselItems: acclaimedPicks, carouselLimit: 30 }));
        }

        // 10. Browse All in Movies / TV Shows tab so 100% of library is reachable in 1 click!
        if (state.section === 'movies' || state.section === 'shows') {
            const sortedAll = catalog.slice().sort((a, b) => (a.Name || '').localeCompare(b.Name || ''));
            rows.push(renderRowHtml(
                state.section === 'movies' ? `All Movies (${sortedAll.length})` : `All TV Shows (${sortedAll.length})`,
                sortedAll,
                { carouselLimit: 30 }
            ));
        }

        return rows.join('');
    }

    function renderRowHtml(title, items, options = {}) {
        if (!items || !items.length) return '';
        const rowKey = `row_${state.rowRegistry.size}`;
        state.rowRegistry.set(rowKey, { title, items });
        const sourceForCarousel = Array.isArray(options.carouselItems) && options.carouselItems.length
            ? options.carouselItems
            : items;
        const visibleItems = (options.carouselLimit && sourceForCarousel.length > options.carouselLimit)
            ? sourceForCarousel.slice(0, options.carouselLimit)
            : sourceForCarousel;
        const explorable = options.explorable !== false;
        const pageCount = Math.min(5, Math.max(1, Math.ceil(visibleItems.length / 5)));

        const cardsHtml = visibleItems.map((item, idx) => {
            if (options.variant === 'top10') return renderTop10CardHtml(item, idx + 1);
            if (options.variant === 'continue') return renderContinueCardHtml(item);
            return renderCardHtml(item, options);
        }).join('');

        const hasMoreInCategory = explorable && items.length > visibleItems.length;
        const seeAllCardHtml = hasMoreInCategory ? `
            <button class="nf-card nf-card-see-all ${isMobileViewport() ? 'nf-card-poster-mobile' : ''}" data-explore-row="${rowKey}" type="button">
                <div class="nf-see-all-inner">
                    <span class="nf-see-all-icon">&rsaquo;</span>
                    <span class="nf-see-all-label">Explore All</span>
                    <span class="nf-see-all-count">${items.length} titles</span>
                </div>
            </button>
        ` : '';

        return `
            <section class="nf-row" data-row-key="${rowKey}" ${options.isMyListRow ? 'data-mylist-row="1"' : ''} ${options.isTop10Row ? 'data-top10-row="1"' : ''} ${options.variant === 'continue' ? 'data-cw-row="1"' : ''}>
                <div class="nf-row-header">
                    ${explorable
                        ? `<button class="nf-row-title-btn" data-explore-row="${rowKey}" type="button">
                               <h2 class="nf-row-title">${esc(title)}</h2>
                               <span class="nf-explore-all">Explore All (${items.length})</span>
                               <span class="nf-explore-chevron">&rsaquo;</span>
                           </button>`
                        : `<h2 class="nf-row-title">${esc(title)}</h2>`}
                    ${pageCount > 1 ? `
                        <div class="nf-row-pager" aria-hidden="true">
                            ${Array.from({ length: pageCount }, (_, i) => `<span class="nf-row-pager-dash ${i === 0 ? 'active' : ''}"></span>`).join('')}
                        </div>
                    ` : ''}
                </div>
                <div class="nf-carousel-wrap">
                    <button class="nf-paddle left" type="button" aria-label="Scroll left">${ICONS.chevronLeft}</button>
                    <div class="nf-carousel-track">${cardsHtml}${seeAllCardHtml}</div>
                    <button class="nf-paddle right" type="button" aria-label="Scroll right">${ICONS.chevronRight}</button>
                </div>
            </section>
        `;
    }

    function renderCardHtml(item, options = {}) {
        const mobile = isMobileViewport();
        const hasTitledThumb = !!(item.ImageTags && item.ImageTags.Thumb);
        const thumb = mobile ? imgUrl(item, 'Primary', 420) : imgUrl(item, 'Thumb', 560);
        const logo = (!mobile && !hasTitledThumb) ? imgUrl(item, 'Logo', 280) : '';

        return `
            <article class="nf-card ${mobile ? 'nf-card-poster-mobile' : ''} ${options.badgeRecent ? 'has-recent-badge' : ''}" data-item-id="${item.Id}" tabindex="0" role="button" aria-label="${esc(item.Name)}">
                <div class="nf-card-thumb-wrap">
                    <img class="nf-card-img" src="${esc(thumb)}" alt="${esc(item.Name)}" loading="lazy">
                    <div class="nf-card-gradient"></div>
                    <span class="nf-card-ribbon">${brandRibbonSvg(18)}</span>
                    ${options.badgeRecent ? `<span class="nf-card-recent-badge">Recently Added</span>` : ''}
                    ${(!mobile && !hasTitledThumb) ? (logo
                        ? `<img class="nf-card-overlay-logo" src="${esc(logo)}" alt="${esc(item.Name)}" loading="lazy">`
                        : `<div class="nf-card-overlay-title">${esc(item.Name)}</div>`) : ''}
                </div>
            </article>
        `;
    }

    function renderContinueCardHtml(item) {
        const thumb = imgUrl(item, 'Thumb', 560);
        const pct = getProgressPercent(item);
        const isEp = item.Type === 'Episode';
        const isUpNext = item._cwMode === 'upnext' || pct === 0;
        const title = isEp ? (item.SeriesName || item.Name) : item.Name;
        const epCode = isEp ? `S${item.ParentIndexNumber || 1}:E${item.IndexNumber || 1}` : '';
        const sub = isEp
            ? (isUpNext ? `${epCode} &bull; ${esc(item.Name)}` : `${epCode} &bull; ${getRemainingLabel(item)}`)
            : getRemainingLabel(item);
        const infoTargetId = (isEp && item.SeriesId) ? item.SeriesId : item.Id;

        return `
            <article class="nf-card nf-cw-card" data-item-id="${item.Id}" data-info-id="${infoTargetId}" data-resume-card="1" tabindex="0" role="button" aria-label="${esc(title)}">
                <div class="nf-card-thumb-wrap">
                    <img class="nf-card-img" src="${esc(thumb)}" alt="${esc(title)}" loading="lazy">
                    <div class="nf-card-gradient"></div>
                    ${isUpNext ? `<span class="nf-cw-upnext-pill">Up Next</span>` : ''}
                    <button class="nf-cw-play-badge" data-cw-play="${item.Id}" type="button" aria-label="${isUpNext ? 'Play next' : 'Resume'} ${esc(title)}">${ICONS.play}</button>
                    <div class="nf-card-overlay-title">${esc(title)}</div>
                </div>
                ${!isUpNext ? `<div class="nf-cw-progress-bar-outer"><div class="nf-progress-fill" style="width:${pct}%"></div></div>` : `<div style="height:10px;"></div>`}
                <div class="nf-cw-footer">
                    <span class="nf-cw-meta">${sub}</span>
                    ${isMobileViewport() ? `
                        <span class="nf-cw-mini-actions">
                            <button class="nf-cw-mini-btn" data-cw-remove="${item.Id}" aria-label="Remove from Continue Watching" title="Remove from Continue Watching" type="button">${ICONS.closeSmall}</button>
                        </span>
                    ` : ''}
                </div>
            </article>
        `;
    }

    function renderTop10CardHtml(item, rank) {
        const poster = imgUrl(item, 'Primary', 400);
        const fontSize = rank === 10 ? 132 : 168;
        const xPos = rank === 10 ? 2 : 14;
        const usRankTag = (!item._isTop10Fallback && item._usChartRank) ? ` (U.S. #${item._usChartRank})` : '';
        return `
            <article class="nf-top10-card" data-item-id="${item.Id}" tabindex="0" role="button" aria-label="Number ${rank}: ${esc(item.Name)}${esc(usRankTag)}" title="#${rank}: ${esc(item.Name)}${esc(usRankTag)}">
                <svg class="nf-top10-rank-svg" viewBox="0 0 110 190" aria-hidden="true">
                    <text x="${xPos}" y="168" font-family="Impact, 'Arial Black', sans-serif" font-weight="900" font-size="${fontSize}" fill="#050505" stroke="#595959" stroke-width="4.5" letter-spacing="-8">${rank}</text>
                </svg>
                <div class="nf-top10-poster-wrap">
                    <img class="nf-top10-poster" src="${esc(poster)}" alt="${esc(item.Name)}" loading="lazy">
                </div>
            </article>
        `;
    }

    function renderMyListPage(main) {
        const favs = state.items.filter(i => state.favoriteIds.has(i.Id));
        main.innerHTML = `
            <div class="nf-rows-container no-hero">
                <div class="nf-subpage-header">
                    <h1 class="nf-subpage-title">My List</h1>
                </div>
                ${favs.length
                    ? `<div class="nf-grid">${favs.map(i => renderCardHtml(i)).join('')}</div>`
                    : `<div class="nf-empty-state"><h3>Your list is empty</h3><p>Click the + icon on any movie or TV show to save it here.</p></div>`}
            </div>
        `;
        wireRowEvents(main);
    }

    function renderNewAndPopularPage(main) {
        state.rowRegistry.clear();
        const topMovies = resolveTop10List('movies', state.items.filter(i => i.Type === 'Movie'));
        const topShows = resolveTop10List('shows', state.items.filter(i => i.Type === 'Series'));
        const newest = state.items.slice().sort((a, b) => (b.ProductionYear || 0) - (a.ProductionYear || 0)).slice(0, 24);

        main.innerHTML = `
            <div class="nf-rows-container no-hero">
                <div class="nf-subpage-header">
                    <h1 class="nf-subpage-title">New &amp; Popular</h1>
                </div>
                ${renderRowHtml(`New on ${state.config.brandName}`, state.latestItems, { badgeRecent: true })}
                ${renderRowHtml('Top 10 Movies in the U.S. Today', topMovies, { variant: 'top10', explorable: false, isTop10Row: true })}
                ${renderRowHtml('Top 10 TV Shows in the U.S. Today', topShows, { variant: 'top10', explorable: false, isTop10Row: true })}
                ${renderRowHtml('Newest Releases', newest)}
            </div>
        `;
        wireRowEvents(main);
    }

    function renderSearchPage(main) {
        const hasQuery = !!(state.searchQuery && state.searchQuery.trim());
        const basePool = hasQuery ? (state.searchResults || []) : state.items;
        const movieCount = basePool.filter(i => i.Type === 'Movie').length;
        const showCount = basePool.filter(i => i.Type === 'Series').length;
        const filtered = state.searchTypeFilter === 'all'
            ? basePool
            : basePool.filter(i => i.Type === state.searchTypeFilter);
        const visibleList = hasQuery ? filtered : filtered.slice(0, 60);

        main.innerHTML = `
            <div class="nf-rows-container no-hero">
                <div class="nf-subpage-header nf-search-header">
                    <div class="nf-search-title-group">
                        <h1 class="nf-subpage-title">${hasQuery ? `Results for &ldquo;${esc(state.searchQuery)}&rdquo;` : 'Browse &amp; Search'}</h1>
                        <span class="nf-row-count">${filtered.length} titles</span>
                    </div>
                    <div class="nf-type-filter-bar">
                        <button class="nf-type-pill ${state.searchTypeFilter === 'all' ? 'active' : ''}" data-search-type="all" type="button">All (${basePool.length})</button>
                        <button class="nf-type-pill ${state.searchTypeFilter === 'Movie' ? 'active' : ''}" data-search-type="Movie" type="button">Movies (${movieCount})</button>
                        <button class="nf-type-pill ${state.searchTypeFilter === 'Series' ? 'active' : ''}" data-search-type="Series" type="button">TV Shows (${showCount})</button>
                    </div>
                </div>
                ${visibleList.length
                    ? `<div class="nf-grid">${visibleList.map(i => renderCardHtml(i)).join('')}</div>`
                    : `<div class="nf-empty-state"><h3>No matches found</h3><p>Try searching by title, genre (Sci-Fi, Crime), or switching between All, Movies, and TV Shows.</p></div>`}
            </div>
        `;
        main.querySelectorAll('[data-search-type]').forEach(btn => {
            btn.addEventListener('click', () => {
                state.searchTypeFilter = btn.dataset.searchType;
                renderSearchPage(main);
            });
        });
        wireRowEvents(main);
    }

    function wireRowEvents(scope = document) {
        // Explore All header buttons
        scope.querySelectorAll('[data-explore-row]').forEach(btn => {
            btn.addEventListener('click', () => {
                const entry = state.rowRegistry.get(btn.dataset.exploreRow);
                if (entry) openExploreModal(entry.title, entry.items);
            });
        });

        // Carousel paddle scrolling + live top-right pagination dashes sync
        const rows = scope.matches && scope.matches('.nf-row') ? [scope] : Array.from(scope.querySelectorAll('.nf-row'));
        rows.forEach(row => {
            const track = row.querySelector('.nf-carousel-track');
            const dashes = Array.from(row.querySelectorAll('.nf-row-pager-dash'));
            if (!track) return;

            const syncPager = () => {
                if (dashes.length <= 1) return;
                const maxScroll = Math.max(1, track.scrollWidth - track.clientWidth);
                const ratio = Math.min(1, Math.max(0, track.scrollLeft / maxScroll));
                const activeIdx = Math.min(dashes.length - 1, Math.round(ratio * (dashes.length - 1)));
                dashes.forEach((d, i) => d.classList.toggle('active', i === activeIdx));
            };

            track.addEventListener('scroll', () => {
                syncPager();
                clearTimeout(state.hoverTimer);
                if (state.hoverTrackEl === track && state.hoverItemId && Math.abs(track.scrollLeft - state.hoverTrackScrollStart) > 8) {
                    hideHoverPortal(false);
                }
            }, { passive: true });
            row.querySelector('.nf-paddle.left')?.addEventListener('click', () => {
                track.scrollBy({ left: -Math.max(460, track.clientWidth * 0.85), behavior: 'smooth' });
            });
            row.querySelector('.nf-paddle.right')?.addEventListener('click', () => {
                track.scrollBy({ left: Math.max(460, track.clientWidth * 0.85), behavior: 'smooth' });
            });
        });

        // Card interactions
        scope.querySelectorAll('[data-item-id]').forEach(card => {
            const itemId = card.dataset.itemId;
            const isResume = card.dataset.resumeCard === '1';

            card.addEventListener('click', (e) => {
                const playBtn = e.target.closest('[data-cw-play]');
                if (playBtn) {
                    e.stopPropagation();
                    const cwItem = state.continueItems.find(i => i.Id === playBtn.dataset.cwPlay);
                    if (cwItem) {
                        playItem(cwItem, { resume: cwItem._cwMode === 'resume' && getProgressPercent(cwItem) > 0 });
                    }
                    return;
                }
                const removeBtn = e.target.closest('[data-cw-remove]');
                if (removeBtn) {
                    e.stopPropagation();
                    const cwItem = state.continueItems.find(i => i.Id === removeBtn.dataset.cwRemove);
                    if (cwItem) removeFromContinueWatching(cwItem);
                    return;
                }
                if (isResume) {
                    const infoId = card.dataset.infoId || itemId;
                    openModal(infoId);
                    return;
                }
                openModal(itemId);
            });

            card.addEventListener('keydown', (e) => {
                if (e.key === 'Enter' || e.key === ' ') {
                    e.preventDefault();
                    openModal(isResume ? (card.dataset.infoId || itemId) : itemId);
                }
            });

            if (isDesktopPointer()) {
                card.addEventListener('mouseenter', () => scheduleHoverPortal(card, itemId, isResume));
                card.addEventListener('mouseleave', () => scheduleHideHoverPortal());
            }
        });
    }

    // ----------------------------------------------------------------------
    // Explore All Category Modal
    // ----------------------------------------------------------------------
    function openExploreModal(title, items) {
        clearTimeout(state.exploreCloseTimer);
        state.exploreCloseTimer = null;
        clearHeroTrailer();
        clearTimeout(state.heroAutoTimer);
        hideHoverPortal(true);
        state.exploreState = { title, items: items.slice(), sortBy: 'suggested', typeFilter: 'all', visibleCount: 80 };
        const backdrop = document.getElementById('nf-explore-backdrop');
        renderExploreModalContent();
        backdrop.classList.add('mounted');
        document.body.classList.add('nf-modal-open');
        pushUiHistory('explore');
        requestAnimationFrame(() => backdrop.classList.add('open'));
    }

    function renderExploreModalContent() {
        const st = state.exploreState;
        const container = document.getElementById('nf-explore-modal');
        if (!st || !container) return;

        const hasMovies = st.items.some(i => i.Type === 'Movie');
        const hasShows = st.items.some(i => i.Type === 'Series');
        const filtered = st.typeFilter === 'all'
            ? st.items.slice()
            : st.items.filter(i => i.Type === st.typeFilter);

        if (st.sortBy === 'year') filtered.sort((a, b) => (b.ProductionYear || 0) - (a.ProductionYear || 0));
        else if (st.sortBy === 'rating') filtered.sort((a, b) => (b.CommunityRating || 0) - (a.CommunityRating || 0));
        else if (st.sortBy === 'az') filtered.sort((a, b) => (a.Name || '').localeCompare(b.Name || ''));

        const shown = filtered.slice(0, st.visibleCount);
        const remaining = Math.max(0, filtered.length - shown.length);

        container.innerHTML = `
            <button class="nf-modal-close" id="nf-explore-close" aria-label="Close">${ICONS.close}</button>
            <div class="nf-explore-head">
                <div class="nf-explore-head-left">
                    <h2 class="nf-explore-title">${esc(st.title)} <span class="nf-row-count">${filtered.length}</span></h2>
                    ${(hasMovies && hasShows) ? `
                        <div class="nf-type-filter-bar">
                            <button class="nf-type-pill ${st.typeFilter === 'all' ? 'active' : ''}" data-exp-type="all" type="button">All</button>
                            <button class="nf-type-pill ${st.typeFilter === 'Movie' ? 'active' : ''}" data-exp-type="Movie" type="button">Movies</button>
                            <button class="nf-type-pill ${st.typeFilter === 'Series' ? 'active' : ''}" data-exp-type="Series" type="button">TV Shows</button>
                        </div>
                    ` : ''}
                </div>
                <select class="nf-genre-select" id="nf-explore-sort" aria-label="Sort titles">
                    <option value="suggested" ${st.sortBy === 'suggested' ? 'selected' : ''}>Suggestions for You</option>
                    <option value="year" ${st.sortBy === 'year' ? 'selected' : ''}>Year Released</option>
                    <option value="rating" ${st.sortBy === 'rating' ? 'selected' : ''}>Highest Rated</option>
                    <option value="az" ${st.sortBy === 'az' ? 'selected' : ''}>A - Z</option>
                </select>
            </div>
            <div class="nf-grid">
                ${shown.map(i => renderCardHtml(i)).join('')}
            </div>
            ${remaining > 0 ? `
                <div class="nf-load-more-wrap">
                    <button class="nf-btn nf-btn-info nf-load-more-btn" id="nf-explore-load-more" type="button">
                        Show More (${remaining} more titles)
                    </button>
                </div>
            ` : ''}
        `;

        document.getElementById('nf-explore-close')?.addEventListener('click', () => closeExploreModal());
        document.getElementById('nf-explore-sort')?.addEventListener('change', (e) => {
            st.sortBy = e.target.value;
            st.visibleCount = 80;
            renderExploreModalContent();
        });
        container.querySelectorAll('[data-exp-type]').forEach(btn => {
            btn.addEventListener('click', () => {
                st.typeFilter = btn.dataset.expType;
                st.visibleCount = 80;
                renderExploreModalContent();
            });
        });
        document.getElementById('nf-explore-load-more')?.addEventListener('click', () => {
            st.visibleCount += 80;
            renderExploreModalContent();
        });
        container.querySelectorAll('[data-item-id]').forEach(card => {
            card.addEventListener('click', () => {
                const id = card.dataset.itemId;
                closeExploreModal(true);
                openModal(id);
            });
        });
    }

    function closeExploreModal(skipHeroResume = false, fromHistoryPop = false) {
        clearTimeout(state.exploreCloseTimer);
        state.exploreCloseTimer = null;
        const backdrop = document.getElementById('nf-explore-backdrop');
        const wasOpen = !!state.exploreState;
        state.exploreState = null;
        if (!backdrop) return;
        backdrop.classList.remove('open');
        if (wasOpen && !fromHistoryPop) popUiHistory(1);
        syncBackSentinel();
        state.exploreCloseTimer = setTimeout(() => {
            state.exploreCloseTimer = null;
            if (!backdrop.classList.contains('open')) {
                backdrop.classList.remove('mounted');
                document.getElementById('nf-explore-modal').innerHTML = '';
                if (!state.modalItem) document.body.classList.remove('nf-modal-open');
            }
        }, 220);
        if (!skipHeroResume && state.active && !state.modalItem && state.heroPool[state.heroIndex]) {
            scheduleHeroTrailer(state.heroPool[state.heroIndex], false);
            scheduleHeroAutoScroll();
        }
    }

    // ----------------------------------------------------------------------
    // Desktop Floating Hover Mini-Modal (Smooth Expand & Shrink)
    // ----------------------------------------------------------------------
    function scheduleHoverPortal(cardEl, itemId, isContinueCard = false) {
        clearTimeout(state.hoverTimer);
        if (state.modalItem || state.exploreState) return;

        const cwItem = isContinueCard ? state.continueItems.find(i => i.Id === itemId) : null;
        const catalogItem = cwItem && cwItem.Type === 'Episode'
            ? (state.itemMap.get(cwItem.SeriesId) || cwItem)
            : (state.itemMap.get(itemId) || cwItem);
        if (!catalogItem) return;

        // Re-entering the same card whose hover portal is already open: just keep it open
        if (state.hoverItemId === catalogItem.Id) {
            clearTimeout(state.hoverLeaveTimer);
            return;
        }

        // Moving directly from one hovered card to a different card: smoothly shrink the old card first
        if (state.hoverItemId && state.hoverItemId !== catalogItem.Id) {
            hideHoverPortal(false);
        } else {
            clearTimeout(state.hoverLeaveTimer);
        }

        state.hoverTimer = setTimeout(() => {
            if (state.modalItem || state.exploreState || !state.active) return;
            showHoverPortal(cardEl, catalogItem, cwItem);
        }, 420);
    }

    function scheduleHideHoverPortal() {
        clearTimeout(state.hoverTimer);
        clearTimeout(state.hoverLeaveTimer);
        state.hoverLeaveTimer = setTimeout(() => hideHoverPortal(false), 150);
    }

    function positionHoverPortalForCard(portal, cardEl) {
        const root = document.getElementById('nf-root');
        if (!portal || !cardEl || !cardEl.isConnected || !root) return false;
        const rect = cardEl.getBoundingClientRect();
        const rootRect = root.getBoundingClientRect();
        const portalW = 344;
        const portalH = Math.max(350, portal.offsetHeight || 365);

        let left = (rect.left - rootRect.left) + (rect.width / 2) - (portalW / 2);
        let originX = 'center';
        if (left < 18) {
            left = Math.max(16, rect.left - rootRect.left);
            originX = 'left';
        } else if (left + portalW > root.clientWidth - 18) {
            left = Math.min(root.clientWidth - portalW - 16, (rect.right - rootRect.left) - portalW);
            originX = 'right';
        }

        // Absolute coordinates inside #nf-root so native browser scrolling moves the portal smoothly with zero JS physics!
        let top = (rect.top - rootRect.top) + root.scrollTop - 52;
        const minTop = root.scrollTop + 72;
        const maxTop = root.scrollTop + Math.max(72, root.clientHeight - portalH - 16);
        top = Math.max(minTop, Math.min(maxTop, top));

        portal.style.left = `${Math.round(left)}px`;
        portal.style.top = `${Math.round(top)}px`;
        portal.style.transformOrigin = `${originX} center`;
        return true;
    }

    function checkHoverPortalOffscreen() {
        const portal = document.getElementById('nf-hover-portal');
        if (!portal || !portal.classList.contains('visible')) return;
        const pRect = portal.getBoundingClientRect();
        if (pRect.bottom < 40 || pRect.top > window.innerHeight - 20) {
            hideHoverPortal(false);
        }
    }

    function hideHoverPortal(immediate) {
        clearTimeout(state.hoverTimer);
        clearTimeout(state.hoverLeaveTimer);
        clearTimeout(state.hoverCloseTimer);
        state.hoverCloseTimer = null;
        state.hoverOpenToken++;
        state.hoverTrackEl = null;
        state.hoverTrackScrollStart = 0;
        const portal = document.getElementById('nf-hover-portal');
        if (!portal) return;
        portal.classList.remove('visible');
        state.hoverItemId = null;
        if (immediate) {
            portal.classList.remove('mounted');
            portal.innerHTML = '';
        } else {
            state.hoverCloseTimer = setTimeout(() => {
                state.hoverCloseTimer = null;
                if (!portal.classList.contains('visible')) {
                    portal.classList.remove('mounted');
                    portal.innerHTML = '';
                }
            }, 220);
        }
    }

    async function showHoverPortal(cardEl, item, cwItem = null) {
        clearTimeout(state.hoverCloseTimer);
        state.hoverCloseTimer = null;
        const portal = document.getElementById('nf-hover-portal');
        if (!portal) return;

        const openToken = ++state.hoverOpenToken;
        const hoverTrack = cardEl ? cardEl.closest('.nf-carousel-track') : null;
        state.hoverTrackEl = hoverTrack;
        state.hoverTrackScrollStart = hoverTrack ? hoverTrack.scrollLeft : 0;

        // Reset to closed state without transition so card-to-card hops always play the full expand animation
        portal.style.transition = 'none';
        portal.classList.remove('visible');

        positionHoverPortalForCard(portal, cardEl);

        const isFav = state.favoriteIds.has(item.Id);
        const isLiked = state.likedIds.has(item.Id);
        const isPlayed = !!(item.UserData && item.UserData.Played);
        const cardImg = cardEl && cardEl.querySelector('img');
        const thumb = (cardImg && cardImg.complete && cardImg.naturalWidth > cardImg.naturalHeight && cardImg.currentSrc)
            ? cardImg.currentSrc
            : imgUrl(item, 'Backdrop', 640);
        const logo = imgUrl(item, 'Logo', 320);
        const cta = getPlayCtaInfo(item);
        const activeCw = cwItem || findContinueEntryForItem(item);
        const cwPct = activeCw ? getProgressPercent(activeCw) : 0;
        const hoverEpLabel = (activeCw && activeCw.Type === 'Episode')
            ? `S${activeCw.ParentIndexNumber || 1}:E${activeCw.IndexNumber || 1}${activeCw.Name ? ' • ' + activeCw.Name : ''}`
            : '';
        const hoverDesc = (activeCw && activeCw.Type === 'Episode' && activeCw.Overview)
            ? activeCw.Overview
            : (item.Overview || '');
        const genres = (item.Genres || []).slice(0, 3)
            .map(g => `<span>${esc(g)}</span>`)
            .join('<span class="nf-genre-dot">&bull;</span>');

        portal.innerHTML = `
            <div class="nf-hover-media" id="nf-hover-media">
                <img class="nf-hover-still" src="${esc(thumb)}" alt="${esc(item.Name)}" decoding="async">
                <div class="nf-hover-trailer" id="nf-hover-trailer"></div>
                <div class="nf-hover-media-gradient"></div>
                ${logo
                    ? `<img class="nf-hover-media-logo" src="${esc(logo)}" alt="${esc(item.Name)}" decoding="async">`
                    : `<div class="nf-hover-media-title">${esc(item.Name)}</div>`}
                <button class="nf-hover-mute" id="nf-hover-mute" style="display:none;" aria-label="Toggle preview sound" type="button">
                    ${state.hoverMuted ? ICONS.volumeOff : ICONS.volumeOn}
                </button>
            </div>
            <div class="nf-hover-body">
                <div class="nf-hover-actions">
                    <button class="nf-hover-play-circle nf-tooltip-btn" id="nf-hover-play" data-tooltip="${esc(cta.label)}" aria-label="${esc(cta.label)}" type="button">${ICONS.play}</button>
                    <button class="nf-btn-circle nf-tooltip-btn ${isFav ? 'active' : ''}" id="nf-hover-list" data-nf-fav-btn="${item.Id}" data-tooltip="${isFav ? 'Remove from My List' : 'Add to My List'}" aria-label="My List" type="button">${isFav ? ICONS.check : ICONS.plus}</button>
                    <button class="nf-btn-circle nf-tooltip-btn ${isLiked ? 'active' : ''}" id="nf-hover-like" data-nf-like-btn="${item.Id}" data-tooltip="${isLiked ? 'Liked' : 'I like this'}" aria-label="Like" type="button">${isLiked ? ICONS.thumbUpFill : ICONS.thumbUp}</button>
                    <button class="nf-btn-circle nf-tooltip-btn ${isPlayed ? 'active watched-active' : ''}" id="nf-hover-watched" data-nf-watched-btn="${item.Id}" data-tooltip="${isPlayed ? 'Watched (click to undo)' : 'Mark watched'}" aria-label="${isPlayed ? 'Mark unwatched' : 'Mark watched'}" type="button">${isPlayed ? ICONS.eyeCheck : ICONS.eye}</button>
                    ${activeCw ? `<button class="nf-btn-circle nf-tooltip-btn" id="nf-hover-remove-cw" data-tooltip="Remove from Row" aria-label="Remove from Continue Watching" type="button">${ICONS.closeSmall}</button>` : ''}
                    <button class="nf-btn-circle nf-tooltip-btn nf-hover-more-circle" id="nf-hover-more" data-tooltip="Episodes &amp; Info" aria-label="More Info" type="button">${ICONS.chevronDown}</button>
                </div>
                ${activeCw && cwPct > 0 ? `
                    <div class="nf-hover-progress-wrap">
                        <div class="nf-progress-track"><div class="nf-progress-fill" style="width:${cwPct}%"></div></div>
                        <span>${activeCw.Type === 'Episode' ? `S${activeCw.ParentIndexNumber || 1}:E${activeCw.IndexNumber || 1} &bull; ` : ''}${getRemainingLabel(activeCw)}</span>
                    </div>
                ` : ''}
                <h4 class="nf-hover-title">${esc(item.Name)}</h4>
                ${hoverEpLabel ? `<div class="nf-hover-ep-sub">${esc(hoverEpLabel)}</div>` : ''}
                <div class="nf-hover-meta">${renderMetaPillsHtml(item, { compact: true })}</div>
                ${hoverDesc ? `<p class="nf-hover-desc">${esc(hoverDesc)}</p>` : ''}
                ${genres ? `<div class="nf-hover-genres">${genres}</div>` : ''}
            </div>
        `;

        state.hoverItemId = item.Id;
        const hoverOpenedAt = Date.now();
        portal.classList.add('mounted');
        // Commit initial scale(0.78) / opacity 0 layout with transition disabled, then re-enable transition
        void portal.offsetWidth;
        portal.style.transition = '';
        // Double-rAF guarantees Chromium commits the initial scale(0.78) GPU layer BEFORE starting the 240ms expand
        requestAnimationFrame(() => {
            requestAnimationFrame(() => {
                if (openToken === state.hoverOpenToken && state.hoverItemId === item.Id && portal.classList.contains('mounted')) {
                    portal.classList.add('visible');
                }
            });
        });

        portal.onmouseenter = () => clearTimeout(state.hoverLeaveTimer);
        portal.onmouseleave = () => scheduleHideHoverPortal();

        document.getElementById('nf-hover-media')?.addEventListener('click', (e) => {
            if (e.target.closest('#nf-hover-mute')) return;
            openModal(item.Id);
        });
        document.getElementById('nf-hover-play')?.addEventListener('click', () => playItem(cta.targetItem, { resume: cta.resume }));
        document.getElementById('nf-hover-list')?.addEventListener('click', (e) => toggleMyList(item.Id, e.currentTarget));
        document.getElementById('nf-hover-like')?.addEventListener('click', (e) => toggleLike(item.Id, e.currentTarget));
        document.getElementById('nf-hover-watched')?.addEventListener('click', (e) => toggleWatched(item, e.currentTarget));
        document.getElementById('nf-hover-remove-cw')?.addEventListener('click', () => removeFromContinueWatching(activeCw));
        document.getElementById('nf-hover-more')?.addEventListener('click', () => openModal(item.Id));

        document.getElementById('nf-hover-mute')?.addEventListener('click', (e) => {
            e.stopPropagation();
            state.hoverMuted = !state.hoverMuted;
            const btn = document.getElementById('nf-hover-mute');
            if (btn) btn.innerHTML = state.hoverMuted ? ICONS.volumeOff : ICONS.volumeOn;
            setTrailerMuted(document.getElementById('nf-hover-trailer'), state.hoverMuted);
        });

        if (state.config.enableHoverTrailers) {
            const trailers = await fetchTrailers(item.Id);
            if (openToken !== state.hoverOpenToken || state.hoverItemId !== item.Id || !trailers.length) return;
            // Let the 240ms GPU expand finish cleanly before mounting a trailer video/iframe so it never hitches!
            const waitMs = 260 - (Date.now() - hoverOpenedAt);
            if (waitMs > 0) {
                await new Promise(r => setTimeout(r, waitMs));
                if (openToken !== state.hoverOpenToken || state.hoverItemId !== item.Id) return;
            }
            const layer = document.getElementById('nf-hover-trailer');
            if (!layer) return;
            const el = buildTrailerElement(trailers[0], state.hoverMuted);
            if (!el) return;
            layer.appendChild(el);
            const muteBtn = document.getElementById('nf-hover-mute');
            if (muteBtn) muteBtn.style.display = 'inline-flex';
            if (el.tagName === 'VIDEO') {
                el.addEventListener('playing', () => layer.classList.add('playing'), { once: true });
                el.play().catch(() => {});
            } else {
                attachYouTubePlayingReveal(el, () => layer.classList.add('playing'));
            }
        }
    }

    // ----------------------------------------------------------------------
    // Rich Details Modal (Smooth Enter/Exit + Shimmer + Episodes)
    // ----------------------------------------------------------------------
    async function openModal(itemId, options = {}) {
        if (!itemId) return;
        clearTimeout(state.modalCloseTimer);
        state.modalCloseTimer = null;
        const preferredSeasonId = (options && options.preferredSeasonId) || null;
        const skipHistory = !!(options && options.skipHistory);
        const immediate = !!(options && options.immediate);
        clearHeroTrailer();
        clearTimeout(state.heroAutoTimer);
        hideHoverPortal(true);

        const uid = getUserId();
        const backdrop = document.getElementById('nf-modal-backdrop');
        const modal = document.getElementById('nf-modal');
        if (!backdrop || !modal) return;

        const alreadyOpen = backdrop.classList.contains('open');
        const openedAt = Date.now();

        let item = state.itemMap.get(itemId) || state.continueItems.find(i => i.Id === itemId);
        if (item) {
            state.modalItem = item;
            renderModalSkeleton(item);
        } else {
            state.modalItem = { Id: itemId };
            modal.dataset.skeletonItemId = '';
            modal.innerHTML = '<div class="nf-loading-screen" style="min-height:420px"><div class="nf-spinner"></div></div>';
        }

        backdrop.classList.add('mounted');
        backdrop.scrollTop = 0;
        document.body.classList.add('nf-modal-open');
        if (!alreadyOpen && !skipHistory) pushUiHistory('modal');
        else syncBackSentinel();
        if (immediate) {
            backdrop.classList.add('nf-instant-open', 'open');
            void backdrop.offsetWidth;
            requestAnimationFrame(() => backdrop.classList.remove('nf-instant-open'));
        } else {
            requestAnimationFrame(() => {
                requestAnimationFrame(() => backdrop.classList.add('open'));
            });
        }

        try {
            const [fullItem, trailers, similarRes] = await Promise.all([
                apiFetch(`/Users/${uid}/Items/${itemId}`),
                fetchTrailers(itemId),
                apiFetch(`/Items/${itemId}/Similar?UserId=${uid}&Limit=9&Fields=Overview,OfficialRating,CommunityRating,CriticRating,ProductionYear,RunTimeTicks`).catch(() => ({ Items: [] }))
            ]);

            if (!backdrop.classList.contains('mounted')) return;
            registerItem(fullItem);
            // Sync live server favorite & like flags from fullItem.UserData
            if (fullItem.UserData) {
                if (fullItem.UserData.IsFavorite) state.favoriteIds.add(fullItem.Id);
                else state.favoriteIds.delete(fullItem.Id);
                if (fullItem.UserData.Likes === true) state.likedIds.add(fullItem.Id);
                else if (fullItem.UserData.Likes === false || fullItem.UserData.Likes === null) state.likedIds.delete(fullItem.Id);
            }
            state.modalItem = fullItem;
            state.modalTrailers = trailers || [];
            state.modalActiveTrailerIdx = 0;
            state.modalSimilar = ((similarRes && similarRes.Items) ? similarRes.Items : []).map(x => state.itemMap.get(x.Id) || registerItem(x));
            state.modalSeasons = [];
            state.modalEpisodes = [];

            if (fullItem.Type === 'Series') {
                const seasonsRes = await apiFetch(`/Shows/${itemId}/Seasons?UserId=${uid}`).catch(() => ({ Items: [] }));
                const rawSeasons = (seasonsRes && seasonsRes.Items) ? seasonsRes.Items : [];
                // Put regular seasons (1, 2, 3...) first and Specials (Season 0) at the end!
                const regularSeasons = rawSeasons.filter(s => (s.IndexNumber ?? 1) > 0);
                const specialSeasons = rawSeasons.filter(s => (s.IndexNumber ?? 1) <= 0);
                state.modalSeasons = [...regularSeasons, ...specialSeasons];
                if (regularSeasons.length > 0 && !fullItem.SeasonCount) {
                    fullItem.SeasonCount = regularSeasons.length;
                }
                if (state.modalSeasons.length > 0) {
                    const cw = findContinueEntryForItem(fullItem);
                    const explicitSeason = preferredSeasonId
                        ? state.modalSeasons.find(s => s.Id === preferredSeasonId)
                        : null;
                    const matchingSeason = explicitSeason
                        || (cw && cw.SeasonId ? state.modalSeasons.find(s => s.Id === cw.SeasonId) : null);
                    state.modalSelectedSeasonId = (matchingSeason || regularSeasons[0] || state.modalSeasons[0]).Id;
                    const epsRes = await apiFetch(`/Shows/${itemId}/Episodes?SeasonId=${state.modalSelectedSeasonId}&UserId=${uid}&Fields=Overview,RunTimeTicks,OfficialRating,CommunityRating,PremiereDate,UserData,MediaStreams,MediaSources`).catch(() => ({ Items: [] }));
                    state.modalEpisodes = (epsRes && epsRes.Items) ? epsRes.Items : [];
                }
            }

            // On phones & foldables/tablets, let the GPU enter transition settle before patching full details & episodes!
            if (isTouchOrMobileUi() && !alreadyOpen && !immediate) {
                const settleMs = isMobileViewport() ? 420 : 280;
                const elapsed = Date.now() - openedAt;
                if (elapsed < settleMs) {
                    await new Promise(r => setTimeout(r, settleMs - elapsed));
                }
            }
            if (!backdrop.classList.contains('mounted') || !state.modalItem || state.modalItem.Id !== fullItem.Id) return;

            renderFullModal();
        } catch {
            if (!item) closeModal(false, true);
        }
    }

    function getModalHeroFallbacks(item) {
        if (!item) return [];
        const urls = [];
        const add = (u) => { if (u && !urls.includes(u)) urls.push(u); };
        add(imgUrl(item, 'Backdrop', 1280));
        add(imgUrl(item, 'Thumb', 1280));
        add(imgUrl(item, 'Primary', 900));
        // If item is a Series/Movie without cached BackdropImageTags yet, try raw Jellyfin endpoints too
        const base = getServerBase();
        add(`${base}/Items/${item.Id}/Images/Backdrop/0?maxWidth=1280&quality=90`);
        add(`${base}/Items/${item.Id}/Images/Thumb?maxWidth=1280&quality=90`);
        add(`${base}/Items/${item.Id}/Images/Primary?maxWidth=900&quality=90`);
        return urls;
    }

    function wireModalHeroFallback(modal, item) {
        const img = modal && modal.querySelector('.nf-modal-hero-img');
        if (!img) return;
        const markLoaded = () => img.classList.add('loaded');
        if (img.complete && img.naturalWidth > 0) {
            markLoaded();
        } else {
            img.addEventListener('load', markLoaded, { once: true });
        }
        const fallbacks = getModalHeroFallbacks(item);
        let idx = Math.max(0, fallbacks.indexOf(img.getAttribute('src')));
        img.addEventListener('error', () => {
            idx++;
            if (idx < fallbacks.length) {
                img.src = fallbacks[idx];
            } else {
                img.style.display = 'none';
            }
        });
    }

    function renderModalSkeleton(item) {
        const modal = document.getElementById('nf-modal');
        const fallbacks = getModalHeroFallbacks(item);
        const backdropImg = fallbacks[0] || '';
        const logo = imgUrl(item, 'Logo', 400);
        modal.dataset.skeletonItemId = item.Id || '';
        modal.innerHTML = `
            <button class="nf-modal-close" id="nf-modal-close" aria-label="Close">${ICONS.close}</button>
            <div class="nf-modal-hero">
                ${backdropImg ? `<img class="nf-modal-hero-img" src="${esc(backdropImg)}" alt="${esc(item.Name)}">` : ''}
                <div class="nf-modal-trailer-layer" id="nf-modal-trailer-layer"></div>
                <div class="nf-modal-hero-gradient"></div>
                <div class="nf-modal-hero-overlay">
                    <div id="nf-modal-hero-left">
                        ${logo ? `<img class="nf-modal-logo" src="${esc(logo)}" alt="${esc(item.Name)}">` : `<h2 class="nf-modal-title">${esc(item.Name)}</h2>`}
                        <div id="nf-modal-hero-actions"></div>
                    </div>
                    <div id="nf-modal-hero-right"></div>
                </div>
            </div>
            <div class="nf-modal-body" id="nf-modal-body">
                <div class="nf-modal-grid">
                    <div>
                        <div class="nf-shimmer-block" style="height:20px;width:55%;margin-bottom:14px;"></div>
                        <div class="nf-shimmer-block" style="height:14px;width:100%;margin-bottom:8px;"></div>
                        <div class="nf-shimmer-block" style="height:14px;width:92%;margin-bottom:8px;"></div>
                        <div class="nf-shimmer-block" style="height:14px;width:72%;"></div>
                    </div>
                    <div>
                        <div class="nf-shimmer-block" style="height:14px;width:85%;margin-bottom:10px;"></div>
                        <div class="nf-shimmer-block" style="height:14px;width:70%;margin-bottom:10px;"></div>
                        <div class="nf-shimmer-block" style="height:14px;width:60%;"></div>
                    </div>
                </div>
            </div>
        `;
        wireModalHeroFallback(modal, item);
        document.getElementById('nf-modal-close')?.addEventListener('click', () => closeModal());
    }

    function renderFullModal() {
        const item = state.modalItem;
        const modal = document.getElementById('nf-modal');
        if (!item || !modal) return;

        const fallbacks = getModalHeroFallbacks(item);
        const backdropImg = fallbacks[0] || '';
        const logo = imgUrl(item, 'Logo', 400);
        const isFav = state.favoriteIds.has(item.Id);
        const isLiked = state.likedIds.has(item.Id);
        const isPlayed = !!(item.UserData && item.UserData.Played);
        const cta = getPlayCtaInfo(item);

        const people = item.People || [];
        const actors = people.filter(p => p.Type === 'Actor').slice(0, 6);
        const directors = people.filter(p => p.Type === 'Director');
        const writers = people.filter(p => p.Type === 'Writer').slice(0, 3);
        const genres = item.Genres || [];
        const studios = (item.Studios || []).map(s => s.Name).filter(Boolean);
        const tagline = (item.Taglines && item.Taglines[0]) || '';

        const actionsHtml = `
            <div class="nf-hero-actions">
                <button class="nf-btn nf-btn-play" id="nf-modal-play" type="button">${ICONS.play} <span>${esc(cta.label)}</span></button>
                <button class="nf-btn-circle nf-tooltip-btn ${isFav ? 'active' : ''}" id="nf-modal-fav" data-nf-fav-btn="${item.Id}" data-tooltip="${isFav ? 'Remove from My List' : 'Add to My List'}" type="button">${isFav ? ICONS.check : ICONS.plus}</button>
                <button class="nf-btn-circle nf-tooltip-btn ${isLiked ? 'active' : ''}" id="nf-modal-like" data-nf-like-btn="${item.Id}" data-tooltip="${isLiked ? 'Liked' : 'I like this'}" type="button">${isLiked ? ICONS.thumbUpFill : ICONS.thumbUp}</button>
                <button class="nf-btn-circle nf-tooltip-btn ${isPlayed ? 'active watched-active' : ''}" id="nf-modal-watched" data-nf-watched-btn="${item.Id}" data-tooltip="${isPlayed ? 'Watched (click to undo)' : 'Mark watched'}" type="button">${isPlayed ? ICONS.eyeCheck : ICONS.eye}</button>
            </div>
        `;
        const rightHtml = state.modalTrailers.length ? `
            <div style="display:flex;gap:8px;">
                <button class="nf-btn-circle nf-tooltip-btn" id="nf-modal-replay" data-tooltip="Replay trailer" type="button">${ICONS.replay}</button>
                <button class="nf-btn-circle nf-tooltip-btn" id="nf-modal-mute" data-tooltip="Toggle sound" type="button">${state.modalMuted ? ICONS.volumeOff : ICONS.volumeOn}</button>
            </div>
        ` : '';
        const bodyHtml = `
            <div>
            <div class="nf-modal-grid">
                <div>
                    <div class="nf-meta-row">${renderMetaPillsHtml(item)}</div>
                    ${tagline ? `<p class="nf-modal-tagline">&ldquo;${esc(tagline)}&rdquo;</p>` : ''}
                    <p class="nf-modal-overview">${esc(item.Overview || 'No description available.')}</p>
                </div>
                <div class="nf-modal-facts">
                    ${actors.length ? `<div><span class="nf-fact-label">Cast: </span>${actors.map(a => `<button class="nf-fact-link" data-search-term="${esc(a.Name)}">${esc(a.Name)}</button>`).join(', ')}</div>` : ''}
                    ${genres.length ? `<div><span class="nf-fact-label">Genres: </span>${genres.map(g => `<button class="nf-fact-link" data-filter-genre="${esc(g)}">${esc(g)}</button>`).join(', ')}</div>` : ''}
                    ${directors.length ? `<div><span class="nf-fact-label">Director: </span>${directors.map(d => esc(d.Name)).join(', ')}</div>` : ''}
                    ${studios.length ? `<div><span class="nf-fact-label">Studio: </span>${esc(studios.slice(0, 2).join(', '))}</div>` : ''}
                </div>
            </div>

            ${renderModalTrackSelectorHtml(item)}

            ${item.Type === 'Series' && state.modalSeasons.length ? renderEpisodesSectionHtml() : ''}
            ${state.modalTrailers.length ? renderTrailersSectionHtml() : ''}
            ${state.modalSimilar.length ? renderSimilarSectionHtml() : ''}

            <div class="nf-modal-section">
                <h3 class="nf-modal-section-title" style="margin-bottom:12px;">About ${esc(item.Name)}</h3>
                <div class="nf-modal-facts">
                    ${directors.length ? `<div><span class="nf-fact-label">Directed by: </span>${directors.map(d => esc(d.Name)).join(', ')}</div>` : ''}
                    ${writers.length ? `<div><span class="nf-fact-label">Writers: </span>${writers.map(w => esc(w.Name)).join(', ')}</div>` : ''}
                    ${actors.length ? `<div><span class="nf-fact-label">Starring: </span>${actors.map(a => esc(a.Name)).join(', ')}</div>` : ''}
                    ${genres.length ? `<div><span class="nf-fact-label">Genres: </span>${genres.map(g => esc(g)).join(', ')}</div>` : ''}
                    ${formatYearMeta(item) ? `<div><span class="nf-fact-label">Release: </span>${esc(formatYearMeta(item))}${item.Status ? ` &bull; ${esc(item.Status)}` : ''}</div>` : ''}
                    ${item.Type === 'Series' && formatDurationMeta(item, { detailed: true }) ? `<div><span class="nf-fact-label">Format: </span>${esc(formatDurationMeta(item, { detailed: true }))}</div>` : ''}
                    ${item.OfficialRating ? `<div><span class="nf-fact-label">Maturity rating: </span><span class="nf-badge">${esc(item.OfficialRating)}</span></div>` : ''}
                </div>
            </div>
            </div>
        `;

        // Preserve already-mounted hero <img> in place so mobile never flashes/re-decodes the backdrop!
        const canPatchInPlace = modal.dataset.skeletonItemId === item.Id
            && modal.querySelector('#nf-modal-hero-actions')
            && modal.querySelector('#nf-modal-body');

        if (canPatchInPlace) {
            modal.querySelector('#nf-modal-hero-actions').innerHTML = actionsHtml;
            const rightSlot = modal.querySelector('#nf-modal-hero-right');
            if (rightSlot) rightSlot.innerHTML = rightHtml;
            modal.querySelector('#nf-modal-body').innerHTML = bodyHtml;
            const existingImg = modal.querySelector('.nf-modal-hero-img');
            if (!existingImg && backdropImg) {
                const hero = modal.querySelector('.nf-modal-hero');
                if (hero) {
                    const img = document.createElement('img');
                    img.className = 'nf-modal-hero-img';
                    img.src = backdropImg;
                    img.alt = item.Name || '';
                    hero.prepend(img);
                    wireModalHeroFallback(modal, item);
                }
            }
        } else {
            modal.dataset.skeletonItemId = item.Id || '';
            modal.innerHTML = `
                <button class="nf-modal-close" id="nf-modal-close" aria-label="Close">${ICONS.close}</button>

                <div class="nf-modal-hero">
                    ${backdropImg ? `<img class="nf-modal-hero-img" src="${esc(backdropImg)}" alt="${esc(item.Name)}">` : ''}
                    <div class="nf-modal-trailer-layer" id="nf-modal-trailer-layer"></div>
                    <div class="nf-modal-hero-gradient"></div>
                    <div class="nf-modal-hero-overlay">
                        <div id="nf-modal-hero-left">
                            ${logo ? `<img class="nf-modal-logo" src="${esc(logo)}" alt="${esc(item.Name)}">` : `<h2 class="nf-modal-title">${esc(item.Name)}</h2>`}
                            <div id="nf-modal-hero-actions">${actionsHtml}</div>
                        </div>
                        <div id="nf-modal-hero-right">${rightHtml}</div>
                    </div>
                </div>

                <div class="nf-modal-body" id="nf-modal-body">${bodyHtml}</div>
            `;
            wireModalHeroFallback(modal, item);
        }

        wireModalEvents();
        // Auto-play embedded modal trailers on desktop pointer devices ONLY; on phones, foldables, and touch tablets
        // auto-mounting a YouTube iframe inside a modal flashes/glitches the hero & background (users can still tap any trailer in Trailers & More).
        if (state.modalTrailers.length && !isTouchOrMobileUi()) {
            playModalTrailer(state.modalActiveTrailerIdx);
        }
    }

    function getModalTrackSourceItem(item) {
        if (!item) return null;
        if (item.Type === 'Series') {
            const cw = findContinueEntryForItem(item);
            if (cw && cw.Id) {
                const cwEp = state.modalEpisodes.find(e => e.Id === cw.Id);
                if (cwEp) return cwEp;
            }
            return state.modalEpisodes[0] || null;
        }
        return item;
    }

    function renderModalTrackSelectorHtml(item) {
        const src = getModalTrackSourceItem(item);
        const { audio, subs } = getStreamsForItem(src);
        if (!audio.length && !subs.length) return '<div id="nf-modal-tracks-slot"></div>';

        const pref = getTrackPref(item) || {};
        const defaultAudio = audio.find(s => s.IsDefault) || audio[0];
        const selectedAudioIdx = (pref.audioIndex !== undefined && pref.audioIndex !== null && audio.some(s => String(s.Index) === String(pref.audioIndex)))
            ? String(pref.audioIndex)
            : (defaultAudio ? String(defaultAudio.Index) : '');

        const defaultSub = subs.find(s => s.IsDefault);
        const selectedSubIdx = (pref.subIndex !== undefined && pref.subIndex !== null && (String(pref.subIndex) === '-1' || subs.some(s => String(s.Index) === String(pref.subIndex))))
            ? String(pref.subIndex)
            : (defaultSub ? String(defaultSub.Index) : '-1');

        return `
            <div id="nf-modal-tracks-slot">
                <div class="nf-track-bar">
                    ${audio.length ? `
                        <label class="nf-track-group">
                            <span class="nf-track-label">Audio</span>
                            <select class="nf-track-select" id="nf-modal-audio-select" aria-label="Audio track">
                                ${audio.map((s, idx) => {
                                    const label = formatStreamOptionLabel(s, idx);
                                    const sel = String(s.Index) === selectedAudioIdx ? 'selected' : '';
                                    return `<option value="${s.Index}" data-lang="${esc(s.Language || '')}" ${sel}>${esc(label)}</option>`;
                                }).join('')}
                            </select>
                        </label>
                    ` : ''}
                    ${subs.length ? `
                        <label class="nf-track-group">
                            <span class="nf-track-label">Subtitles</span>
                            <select class="nf-track-select" id="nf-modal-sub-select" aria-label="Subtitle track">
                                <option value="-1" ${selectedSubIdx === '-1' ? 'selected' : ''}>Off</option>
                                ${subs.map((s, idx) => {
                                    const label = formatStreamOptionLabel(s, idx);
                                    const sel = String(s.Index) === selectedSubIdx ? 'selected' : '';
                                    return `<option value="${s.Index}" data-lang="${esc(s.Language || '')}" ${sel}>${esc(label)}</option>`;
                                }).join('')}
                            </select>
                        </label>
                    ` : ''}
                </div>
            </div>
        `;
    }

    function wireModalTrackSelectors(item) {
        if (!item) return;
        const audioSel = document.getElementById('nf-modal-audio-select');
        const subSel = document.getElementById('nf-modal-sub-select');
        audioSel?.addEventListener('change', () => {
            const opt = audioSel.options[audioSel.selectedIndex];
            saveTrackPref(item.Id, {
                audioIndex: audioSel.value,
                audioLang: opt ? (opt.dataset.lang || '') : '',
                audioLabel: opt ? (opt.textContent || '').trim() : ''
            });
            showToast(`Audio: ${opt ? opt.textContent.trim() : 'Updated'}`);
        });
        subSel?.addEventListener('change', () => {
            const opt = subSel.options[subSel.selectedIndex];
            saveTrackPref(item.Id, {
                subIndex: subSel.value,
                subLang: opt ? (opt.dataset.lang || '') : '',
                subLabel: opt ? (opt.textContent || '').trim() : ''
            });
            showToast(`Subtitles: ${opt ? opt.textContent.trim() : 'Updated'}`);
        });
    }

    function renderEpisodesSectionHtml() {
        return `
            <div class="nf-modal-section">
                <div class="nf-modal-section-head">
                    <h3 class="nf-modal-section-title">Episodes</h3>
                    <select class="nf-genre-select" id="nf-season-select" aria-label="Select season">
                        ${state.modalSeasons.map(s => `<option value="${s.Id}" ${s.Id === state.modalSelectedSeasonId ? 'selected' : ''}>${esc(s.Name)}</option>`).join('')}
                    </select>
                </div>
                <div class="nf-episode-list" id="nf-episode-list">
                    ${renderEpisodeRowsHtml(state.modalEpisodes)}
                </div>
            </div>
        `;
    }

    function formatAirDate(iso) {
        if (!iso) return '';
        const d = new Date(iso);
        if (isNaN(d.getTime())) return '';
        return d.toLocaleDateString([], { month: 'short', day: 'numeric', year: 'numeric' });
    }

    function renderEpisodeRowsHtml(episodes) {
        if (!episodes.length) {
            return '<div style="padding:18px 0;color:#999;">No episodes found in this season.</div>';
        }
        const activeCw = findContinueEntryForItem(state.modalItem);
        return episodes.map((ep, idx) => {
            const thumb = imgUrl(ep, 'Thumb', 360) || imgUrl(state.modalItem, 'Backdrop', 360);
            const pct = getProgressPercent(ep);
            const isPlayed = !!(ep.UserData && ep.UserData.Played);
            const isCurrent = activeCw && activeCw.Id === ep.Id;
            const airStr = formatAirDate(ep.PremiereDate);
            const epRating = (typeof ep.CommunityRating === 'number' && ep.CommunityRating > 0)
                ? `&#9733; ${ep.CommunityRating.toFixed(1)}`
                : '';
            const subBits = [airStr ? esc(airStr) : '', epRating].filter(Boolean).join(' &bull; ');

            return `
                <div class="nf-episode-row ${isCurrent ? 'current-upnext' : ''} ${isPlayed ? 'is-watched' : ''}" data-play-episode="${ep.Id}" role="button" tabindex="0">
                    <div class="nf-episode-num">${ep.IndexNumber || (idx + 1)}</div>
                    <div class="nf-episode-thumb-wrap">
                        <img class="nf-episode-thumb" src="${esc(thumb)}" alt="${esc(ep.Name)}" loading="lazy">
                        <div class="nf-episode-play-icon"><span class="nf-episode-play-ring">${ICONS.play}</span></div>
                        ${pct > 0 ? `<div class="nf-progress-track" style="position:absolute;bottom:0;left:0;right:0;"><div class="nf-progress-fill" style="width:${pct}%"></div></div>` : ''}
                    </div>
                    <div>
                        <div class="nf-episode-head">
                            <span class="nf-episode-name">${esc(ep.Name)}</span>
                            <span class="nf-episode-head-right">
                                <span class="nf-episode-runtime">${formatRuntime(ep.RunTimeTicks)}</span>
                                <button class="nf-ep-watched-btn ${isPlayed ? 'active watched-active' : ''}" data-ep-watched="${ep.Id}" data-nf-watched-btn="${ep.Id}" title="${isPlayed ? 'Watched (click to undo)' : 'Mark episode watched'}" aria-label="${isPlayed ? 'Mark episode unwatched' : 'Mark episode watched'}" type="button">${isPlayed ? ICONS.eyeCheck : ICONS.eye}</button>
                            </span>
                        </div>
                        ${subBits ? `<div class="nf-episode-submeta">${subBits}</div>` : ''}
                        <p class="nf-episode-desc">${esc(ep.Overview || '')}</p>
                    </div>
                </div>
            `;
        }).join('');
    }

    function renderTrailersSectionHtml() {
        return `
            <div class="nf-modal-section">
                <div class="nf-modal-section-head">
                    <h3 class="nf-modal-section-title">Trailers &amp; More</h3>
                </div>
                <div class="nf-trailers-grid">
                    ${state.modalTrailers.slice(0, 6).map((t, idx) => `
                        <button class="nf-trailer-chip ${idx === state.modalActiveTrailerIdx ? 'active' : ''}" data-trailer-idx="${idx}" type="button">
                            <span class="nf-trailer-chip-badge ${t.source === 'youtube' ? 'yt' : ''}">${t.source === 'local' ? 'Local' : 'YT'}</span>
                            <span class="nf-trailer-chip-name">${esc(t.name || 'Official Trailer')}</span>
                        </button>
                    `).join('')}
                </div>
            </div>
        `;
    }

    function renderSimilarSectionHtml() {
        return `
            <div class="nf-modal-section">
                <div class="nf-modal-section-head">
                    <h3 class="nf-modal-section-title">More Like This</h3>
                </div>
                <div class="nf-similar-grid">
                    ${state.modalSimilar.map(sim => {
                        const simMatch = computeMatchScore(sim);
                        return `
                        <div class="nf-similar-card" data-open-similar="${sim.Id}" role="button" tabindex="0">
                            <div class="nf-similar-thumb-wrap">
                                <img class="nf-similar-thumb" src="${esc(imgUrl(sim, 'Backdrop', 440))}" alt="${esc(sim.Name)}" loading="lazy">
                            </div>
                            <div class="nf-similar-body">
                                <div class="nf-similar-meta">
                                    <span>${sim.OfficialRating ? `<span class="nf-badge">${esc(sim.OfficialRating)}</span>` : ''} ${sim.ProductionYear || ''}</span>
                                    ${simMatch !== null ? `<span class="nf-match">${simMatch}%</span>` : ''}
                                </div>
                                <h4 class="nf-similar-title">${esc(sim.Name)}</h4>
                                <p class="nf-similar-desc">${esc(sim.Overview || '')}</p>
                            </div>
                        </div>
                    `; }).join('')}
                </div>
            </div>
        `;
    }

    function playModalTrailer(idx) {
        const layer = document.getElementById('nf-modal-trailer-layer');
        const trailer = state.modalTrailers[idx];
        if (!layer || !trailer) return;
        state.modalActiveTrailerIdx = idx;

        document.querySelectorAll('[data-trailer-idx]').forEach(el => {
            el.classList.toggle('active', parseInt(el.dataset.trailerIdx, 10) === idx);
        });

        layer.classList.remove('playing');
        layer.innerHTML = '';
        const el = buildTrailerElement(trailer, state.modalMuted);
        if (!el) return;
        layer.appendChild(el);

        if (el.tagName === 'VIDEO') {
            el.addEventListener('playing', () => layer.classList.add('playing'), { once: true });
            el.play().catch(() => {});
        } else {
            attachYouTubePlayingReveal(el, () => layer.classList.add('playing'));
        }
    }

    function updateModalActionButtons() {
        const item = state.modalItem;
        if (!item) return;
        const favBtn = document.getElementById('nf-modal-fav');
        if (favBtn) {
            const isFav = state.favoriteIds.has(item.Id);
            favBtn.classList.toggle('active', isFav);
            favBtn.innerHTML = isFav ? ICONS.check : ICONS.plus;
            favBtn.setAttribute('data-tooltip', isFav ? 'Remove from My List' : 'Add to My List');
        }
        const watchedBtn = document.getElementById('nf-modal-watched');
        if (watchedBtn) {
            const isPlayed = !!(item.UserData && item.UserData.Played);
            watchedBtn.classList.toggle('active', isPlayed);
            watchedBtn.classList.toggle('watched-active', isPlayed);
            watchedBtn.innerHTML = isPlayed ? ICONS.eyeCheck : ICONS.eye;
            watchedBtn.setAttribute('data-tooltip', isPlayed ? 'Watched (click to undo)' : 'Mark watched');
        }
    }

    function wireModalEvents() {
        const item = state.modalItem;
        document.getElementById('nf-modal-close')?.addEventListener('click', () => closeModal());
        document.getElementById('nf-modal-play')?.addEventListener('click', () => {
            const cta = getPlayCtaInfo(item);
            playItem(cta.targetItem, { resume: cta.resume });
        });
        document.getElementById('nf-modal-fav')?.addEventListener('click', (e) => toggleMyList(item.Id, e.currentTarget));
        document.getElementById('nf-modal-like')?.addEventListener('click', (e) => toggleLike(item.Id, e.currentTarget));
        document.getElementById('nf-modal-watched')?.addEventListener('click', (e) => toggleWatched(item, e.currentTarget));

        document.getElementById('nf-modal-mute')?.addEventListener('click', () => {
            state.modalMuted = !state.modalMuted;
            const btn = document.getElementById('nf-modal-mute');
            if (btn) btn.innerHTML = state.modalMuted ? ICONS.volumeOff : ICONS.volumeOn;
            setTrailerMuted(document.getElementById('nf-modal-trailer-layer'), state.modalMuted);
        });

        document.getElementById('nf-modal-replay')?.addEventListener('click', () => {
            playModalTrailer(state.modalActiveTrailerIdx);
        });

        document.querySelectorAll('[data-trailer-idx]').forEach(btn => {
            btn.addEventListener('click', () => playModalTrailer(parseInt(btn.dataset.trailerIdx, 10) || 0));
        });

        document.querySelectorAll('[data-open-similar]').forEach(card => {
            card.addEventListener('click', () => openModal(card.dataset.openSimilar));
        });

        document.querySelectorAll('[data-search-term]').forEach(btn => {
            btn.addEventListener('click', () => {
                const term = btn.dataset.searchTerm;
                closeModal(true);
                state.searchQuery = term;
                renderNavbar();
                runSearch(term);
            });
        });

        document.querySelectorAll('[data-filter-genre]').forEach(btn => {
            btn.addEventListener('click', () => {
                state.selectedGenre = btn.dataset.filterGenre;
                state.section = 'home';
                closeModal(true);
                refreshHeroPool();
                renderNavbar();
                renderMainContent();
            });
        });

        document.getElementById('nf-season-select')?.addEventListener('change', async (e) => {
            const seasonId = e.target.value;
            state.modalSelectedSeasonId = seasonId;
            const epList = document.getElementById('nf-episode-list');
            if (epList) epList.innerHTML = '<div style="padding:20px;display:flex;justify-content:center;"><div class="nf-spinner"></div></div>';
            try {
                const res = await apiFetch(`/Shows/${item.Id}/Episodes?SeasonId=${seasonId}&UserId=${getUserId()}&Fields=Overview,RunTimeTicks,OfficialRating,CommunityRating,PremiereDate,UserData,MediaStreams,MediaSources`);
                state.modalEpisodes = (res && res.Items) ? res.Items : [];
                const tracksSlot = document.getElementById('nf-modal-tracks-slot');
                if (tracksSlot) {
                    const tmp = document.createElement('div');
                    tmp.innerHTML = renderModalTrackSelectorHtml(item);
                    if (tmp.firstElementChild) {
                        tracksSlot.replaceWith(tmp.firstElementChild);
                        wireModalTrackSelectors(item);
                    }
                }
                if (epList) {
                    epList.innerHTML = renderEpisodeRowsHtml(state.modalEpisodes);
                    wireEpisodeClicks();
                }
            } catch {
                if (epList) epList.innerHTML = '<div style="padding:16px;color:#999;">Failed to load episodes.</div>';
            }
        });

        wireModalTrackSelectors(item);
        wireEpisodeClicks();
    }

    function wireEpisodeClicks() {
        document.querySelectorAll('[data-ep-watched]').forEach(btn => {
            btn.addEventListener('click', (e) => {
                e.stopPropagation();
                const epId = btn.dataset.epWatched;
                const ep = state.modalEpisodes.find(x => x.Id === epId);
                if (ep) {
                    toggleWatched(ep, btn).then(() => {
                        const row = btn.closest('.nf-episode-row');
                        if (row) row.classList.toggle('is-watched', !!(ep.UserData && ep.UserData.Played));
                    });
                }
            });
        });

        document.querySelectorAll('[data-play-episode]').forEach(row => {
            row.addEventListener('click', (e) => {
                if (e.target.closest('[data-ep-watched]')) return;
                const epId = row.dataset.playEpisode;
                const ep = state.modalEpisodes.find(e => e.Id === epId) || { Id: epId, Type: 'Episode' };
                playItem(ep, { resume: getProgressPercent(ep) > 0 });
            });
        });
    }

    function closeModal(skipHeroResume = false, fromHistoryPop = false) {
        clearTimeout(state.modalCloseTimer);
        state.modalCloseTimer = null;
        const backdrop = document.getElementById('nf-modal-backdrop');
        const modal = document.getElementById('nf-modal');
        const wasOpen = !!state.modalItem;
        state.modalItem = null;
        if (!backdrop) return;
        backdrop.classList.remove('open');
        if (wasOpen && !fromHistoryPop) popUiHistory(1);
        syncBackSentinel();
        state.modalCloseTimer = setTimeout(() => {
            state.modalCloseTimer = null;
            if (!backdrop.classList.contains('open')) {
                backdrop.classList.remove('mounted');
                if (modal) {
                    delete modal.dataset.skeletonItemId;
                    modal.innerHTML = '';
                }
                if (!state.exploreState) document.body.classList.remove('nf-modal-open');
            }
        }, 440);
        if (!skipHeroResume && state.active && !state.exploreState && state.heroPool[state.heroIndex]) {
            scheduleHeroTrailer(state.heroPool[state.heroIndex], false);
            scheduleHeroAutoScroll();
        }
    }

    // ----------------------------------------------------------------------
    // Route Synchronization & Bootstrap Loop
    // ----------------------------------------------------------------------
    async function evaluateRouteAndSync(forceReload = false) {
        if (!state.config.enabled) {
            deactivateShellForNativeNavigation();
            return;
        }

        const route = getCurrentRoute();
        if (state.pendingAutoPlay) return;

        if (route.includes('/video')) {
            state.wasOnVideo = true;
            deactivateShellForNativeNavigation();
            startPlaybackMonitor();
            return;
        } else {
            stopPlaybackMonitor();
        }

        const authed = isAuthenticated();
        const restricted = isRestrictedJellyfinRoute();
        const classic = isClassicModePreferred();

        const returnBtn = document.getElementById('nf-classic-return-btn');
        if (returnBtn) {
            returnBtn.style.display = (classic && authed && !restricted) ? 'inline-flex' : 'none';
        }

        if (!authed || restricted || classic) {
            if (restricted || classic) {
                document.body.classList.remove('nf-from-shell');
            }
            deactivateShellForNativeNavigation();
            return;
        }

        const cameBackFromVideo = state.wasOnVideo;
        const returningFromPlayback = cameBackFromVideo || (state.playedFromShell && !state.pendingAutoPlay && route.includes('/details'));
        const curtain = document.getElementById('nf-play-curtain');
        if (returningFromPlayback) {
            state.wasOnVideo = false;
            state.playedFromShell = false;
            state.returnedFromVideoAt = Date.now();
        }

        // When pressing Back from native video player on mobile/desktop, Jellyfin lands on the intermediate
        // /details?id=... helper route — clean the hash back to #/home so Stream UI resumes immediately!
        if (returningFromPlayback && route.includes('/details')) {
            try { window.history.replaceState(null, '', '#/home'); } catch { /* ignore */ }
        }

        activateShell();
        if (!state.items.length || forceReload) {
            if (returningFromPlayback && curtain) curtain.classList.remove('visible');
            renderNavbar();
            if (!state.items.length) renderMainContent();
            await loadLibraryData();
            if (state.active) {
                renderNavbar();
                renderMainContent();
            }
        } else if (returningFromPlayback) {
            // Restore exact Show/Movie Detail Modal + Season BEFORE lifting the playback curtain so the Home screen never flashes behind it!
            const returnModal = state.returnModalState;
            state.returnModalState = null;

            const syncPostPlayback = async () => {
                await refreshContinueWatchingOnly();
                if (state.active) {
                    refreshHomeContinueWatchingRow();
                }
                if (state.modalItem && state.modalItem.Type === 'Series' && state.modalSelectedSeasonId) {
                    const uid = getUserId();
                    const epsRes = await apiFetch(`/Shows/${state.modalItem.Id}/Episodes?SeasonId=${state.modalSelectedSeasonId}&UserId=${uid}&Fields=Overview,RunTimeTicks,OfficialRating,CommunityRating,PremiereDate,UserData`).catch(() => null);
                    if (epsRes && Array.isArray(epsRes.Items) && state.modalItem) {
                        state.modalEpisodes = epsRes.Items;
                        const epList = document.getElementById('nf-episode-list');
                        if (epList) {
                            epList.innerHTML = renderEpisodeRowsHtml(state.modalEpisodes);
                            wireEpisodeClicks();
                        }
                    }
                }
            };

            if (returnModal && returnModal.itemId) {
                openModal(returnModal.itemId, { preferredSeasonId: returnModal.seasonId, immediate: true });
            }
            if (curtain) curtain.classList.remove('visible');
            await syncPostPlayback();
            // Quiet follow-up sync 950ms later after Jellyfin's async /Sessions/Playing/Stopped commits progress & Next Up!
            setTimeout(() => {
                if (state.active) syncPostPlayback();
            }, 950);
        }
    }

    async function bootstrap() {
        applyDefault3MbpsQualityCap();
        await loadPluginConfig();
        if (!state.config.enabled) return;

        ensureShellDom();
        wrapNativeShellExit();

        // Intercept Jellyfin Android App & TV remote inputManager 'back' commands BEFORE appRouter.back() / NativeShell.AppHost.exit()!
        const onJellyfinCommand = (e) => {
            if (!e || !e.detail || e.detail.command !== 'back') return;
            if (getCurrentRoute().includes('/video')) return;
            if (Date.now() - state.returnedFromVideoAt < 750) {
                e.preventDefault();
                e.stopImmediatePropagation();
                return;
            }
            if (hasActiveInAppLayer() && handleInAppBack(false)) {
                e.preventDefault();
                e.stopImmediatePropagation();
            }
        };
        document.addEventListener('command', onJellyfinCommand, true);
        window.addEventListener('command', onJellyfinCommand, true);

        window.addEventListener('hashchange', () => {
            if (state.wasOnVideo && !getCurrentRoute().includes('/video')) {
                state.returnedFromVideoAt = Date.now();
                activateShell();
            }
            evaluateRouteAndSync(false);
        });
        window.addEventListener('popstate', () => {
            if (Date.now() < state.ignorePopUntil) {
                state.ignorePopUntil = 0;
                return;
            }
            if ((state.wasOnVideo || state.playedFromShell) && !getCurrentRoute().includes('/video')) {
                state.returnedFromVideoAt = Date.now();
                activateShell();
                evaluateRouteAndSync(false);
                return;
            }
            // Ignore any trailing browser popstate from leaving /video so it never closes the restored Show view!
            if (Date.now() - state.returnedFromVideoAt < 750) {
                return;
            }
            if (state.active || (window.NF_SAT_TV && window.NF_SAT_TV.isOpen && window.NF_SAT_TV.isOpen())) {
                if (state.uiHistoryDepth > 0) state.uiHistoryDepth--;
                if (handleInAppBack(true)) return;
            }
            evaluateRouteAndSync(false);
        });

        let lastHref = window.location.href;
        let lastAuthed = isAuthenticated();

        setInterval(() => {
            if (document.hidden) return;
            const href = window.location.href;
            const authed = isAuthenticated();
            const shouldBeActive = authed && !isRestrictedJellyfinRoute() && !isClassicModePreferred() && !state.pendingAutoPlay && state.config.enabled;
            if (href !== lastHref || authed !== lastAuthed || (shouldBeActive && !state.active)) {
                lastHref = href;
                lastAuthed = authed;
                evaluateRouteAndSync(authed && !state.items.length);
            }
        }, 350);

        let bootTries = 0;
        const bootPoll = setInterval(() => {
            bootTries++;
            if (isAuthenticated() || bootTries > 40) {
                clearInterval(bootPoll);
                evaluateRouteAndSync(true);
            }
        }, 150);
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', bootstrap);
    } else {
        bootstrap();
    }
})();
