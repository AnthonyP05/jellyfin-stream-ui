/* ==========================================================================
   Jellyfin Stream UI Plugin - Modern Cinema Streaming Client Application
   - Smooth micro-animations, radii, shadows & fades
   - Unified Continue Watching + Next Up + Remove from Row
   - In-Player "Next Episode" Countdown Overlay (inside #/video)
   - Curated Categories, "Because You Watched", and Explore All Modal
   - No bundled libraries: uses Jellyfin Web's globals (ApiClient, Dashboard) and
     YouTube embeds for remote trailers; native Web / iOS / Android WebView support
   ========================================================================== */
(function () {
    'use strict';

    if (window.__SUI_INITIALIZED__) return;
    window.__SUI_INITIALIZED__ = true;

    const CLASSIC_KEY = 'sui_classic_mode';
    const DISMISSED_CW_PREFIX = 'sui_dismissed_cw_';
    const TRACK_PREFS_KEY = 'sui_track_prefs_v1';

    // Stream UI 2.0.0.0 and earlier saved these as nf_*. Move them to the sui_ names once so classic mode,
    // dismissed Continue Watching titles, track choices and the one-time bitrate default carry over.
    // nf_liked_ids is no longer used (likes come from the server) and is only removed.
    try {
        const moved = /^nf_(classic_mode|track_prefs_v1|default_bitrate_3mbps_v1|dismissed_cw_.+)$/;
        const legacyKeys = [];
        for (let i = 0; i < localStorage.length; i++) {
            const key = localStorage.key(i);
            if (key === 'nf_liked_ids' || moved.test(key)) legacyKeys.push(key);
        }
        legacyKeys.forEach(legacyKey => {
            const value = localStorage.getItem(legacyKey);
            const key = legacyKey.replace(/^nf_/, 'sui_');
            if (value !== null && moved.test(legacyKey) && localStorage.getItem(key) === null) localStorage.setItem(key, value);
            localStorage.removeItem(legacyKey);
        });
    } catch { /* storage unavailable */ }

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
    const isDramaHistoryWar = genreMatcher(['Drama', 'History', 'War']);
    const CURATED_CATEGORIES = [
        {
            id: 'binge-tv',
            title: 'Binge-Worthy TV Shows',
            match: (item) => item.Type === 'Series'
        },
        {
            id: 'mind-bending-scifi',
            title: 'Mind-Bending Sci-Fi & Fantasy',
            match: genreMatcher(['Science Fiction', 'Sci-Fi', 'Sci-Fi & Fantasy', 'Fantasy'])
        },
        {
            id: 'action-adventure',
            title: 'Adrenaline-Pumping Action & Adventure',
            match: genreMatcher(['Action', 'Adventure', 'Action & Adventure'])
        },
        {
            id: 'crime-thrillers',
            title: 'Gritty Crime & Thrillers',
            match: genreMatcher(['Crime', 'Thriller', 'Mystery'])
        },
        {
            id: 'acclaimed-dramas',
            title: 'Award-Winning Dramas',
            match: (item) => isDramaHistoryWar(item) && (item.CommunityRating || 0) >= 7.5
        },
        {
            id: 'animation-anime',
            title: 'Animation & Anime',
            match: genreMatcher(['Animation', 'Anime'])
        },
        {
            id: 'comedies',
            title: 'Laugh-Out-Loud Comedies',
            match: genreMatcher(['Comedy'])
        },
        {
            id: 'horror-supernatural',
            title: 'Horror & Supernatural',
            match: genreMatcher(['Horror'])
        },
        {
            id: 'docs-true',
            title: 'Documentaries & True Stories',
            match: genreMatcher(['Documentary', 'History', 'Biography'])
        },
        {
            id: 'family-feelgood',
            title: 'Family & Feel-Good Favorites',
            match: genreMatcher(['Family', 'Romance', 'Music'])
        }
    ];

    // Lowercased genre Set per item.Genres array (catalog genre arrays are replaced, never edited in place)
    const lowerGenreSets = new WeakMap();
    const NO_GENRES = new Set();

    function lowerGenreSet(item) {
        const g = item.Genres;
        if (!g) return NO_GENRES;
        let set = lowerGenreSets.get(g);
        if (!set) {
            set = new Set(g.map(x => x.toLowerCase()));
            lowerGenreSets.set(g, set);
        }
        return set;
    }

    // Case-insensitive "item has any of these genres" test; the target list is lowercased once
    function genreMatcher(list) {
        const lowerList = list.map(target => target.toLowerCase());
        return (item) => {
            const set = lowerGenreSet(item);
            return lowerList.some(target => set.has(target));
        };
    }

    // Audio and subtitle choices are saved per user. Stream UI 2.0 kept one list per browser; the first user who
    // needs their choices after the update takes that list over, so the usual one-user browser keeps everything.
    function trackPrefsKey() {
        const uid = getUserId();
        if (!uid) return '';
        const key = `${TRACK_PREFS_KEY}_${uid}`;
        const shared = localStorage.getItem(TRACK_PREFS_KEY);
        if (shared !== null) {
            if (localStorage.getItem(key) === null) localStorage.setItem(key, shared);
            localStorage.removeItem(TRACK_PREFS_KEY);
        }
        return key;
    }

    function loadTrackPrefs() {
        try {
            const key = trackPrefsKey();
            return (key && JSON.parse(localStorage.getItem(key) || '{}')) || {};
        } catch {
            return {};
        }
    }

    function saveTrackPref(mediaKey, patch) {
        if (!mediaKey) return;
        try {
            const key = trackPrefsKey();
            if (!key) return;
            const all = loadTrackPrefs();
            all[mediaKey] = Object.assign({}, all[mediaKey] || {}, patch);
            const keys = Object.keys(all);
            if (keys.length > 250) {
                delete all[keys[0]];
            }
            localStorage.setItem(key, JSON.stringify(all));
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
            const audioSel = activePage.querySelector('select.selectAudio, .selectAudioContainer select');
            pickOption(audioSel, pref.audioIndex, pref.audioLang, pref.audioLabel);
        }
        if (pref.subIndex !== undefined && pref.subIndex !== null) {
            const subSel = activePage.querySelector('select.selectSubtitles, .selectSubtitlesContainer select');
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
    // Used until /StreamUI/config has answered, and for a server that doesn't answer it
    const DEFAULT_CONFIG = {
        enabled: true,
        brandName: 'STREAMUI',
        logoUrl: '',
        accentColor: '#E50914',
        enableHeroTrailers: true,
        enableHoverTrailers: true,
        heroTrailerDelayMs: 2200,
        autoMuteTrailers: true,
        showTop10Row: true,
        showMatchScore: true,
        showRatings: true,
        allowClassicToggle: true,
        enableLiveTvMode: true
    };

    // Everything that belongs to the signed-in user. resetSession() replaces all of it when the user or server
    // changes, so a new per-user field only has to be added here.
    function newSessionState() {
        return {
            user: null,
            libraryState: 'loading', // loading | partial (all but the catalog is there) | ready | failed
            libraryRequest: null,    // the running load, shared by everyone who asks for one
            renderPending: false,    // a load finished while the shell was hidden
            section: 'home', // home | shows | movies | new | mylist | search
            selectedGenre: '',
            searchQuery: '',
            searchResults: [],
            searchResultsFor: '',    // the query searchResults belongs to
            searchFailed: false,
            searchTypeFilter: 'all', // all | Movie | Series
            preSearchSection: 'home',
            preSearchGenre: '',
            tabScrollTop: {},        // section -> saved scrollTop
            gridShown: {},           // section -> { key, count }: how much of its long grid is rendered
            heroPoolKey: '',
            heroTouching: false,
            items: [],
            itemMap: new Map(), // Full-library O(1) lookup by ItemId
            top10: null,        // Real U.S. Top 10 matched in rank order against full library
            continueItems: [], // Unified Resume + Next Up deduplicated per series
            dismissedCwIds: new Set(),
            latestItems: [],
            becauseYouWatched: null, // { seedTitle, items: [] }
            favoriteIds: new Set(),
            likedIds: new Set(), // filled from server UserData.Likes in loadLibraryData
            genres: [],
            rowRegistry: new Map(), // rowKey -> { title, items }
            heroPool: [],
            heroIndex: 0,
            heroTrailer: '',         // '' | waiting (planned or loading) | playing
            trailerCache: new Map(),
            hoverItemId: null,
            hoverTrackEl: null,
            hoverTrackScrollStart: 0,
            modalItem: null,
            modalTrailers: [],
            modalActiveTrailerIdx: 0,
            modalSeasons: [],
            modalSelectedSeasonId: null,
            modalEpisodes: [],
            modalSimilar: [],
            exploreState: null, // { title, items, sortBy, typeFilter, visibleCount }
            wasOnVideo: false,
            playedFromShell: false,
            returnedFromVideoAt: 0,
            myListRowStale: false,   // My List changed while the details covered Home
            returnModalState: null, // { itemId, seasonId } to restore Show Detail + Season when returning from playback
            uiHistoryDepth: 0,
            searchEntryDepth: 0,     // depth of the history entry the search has, 0 = none
            pendingAutoPlay: false,
            cancelPlay: null,        // stops waiting for the video
            abandonedPlayUntil: 0,   // a video the user stopped waiting for can still start until then
            currentPlayingItemId: null,
            nextEpData: null,
            nextEpDismissedForId: null,
            nextEpNoneForId: null, // item id the server answered hasNext:false for during this playback
            nextEpShowing: false
        };
    }

    const state = Object.assign({
        config: Object.assign({}, DEFAULT_CONFIG),
        configServer: null,      // server address the config was requested from
        active: false,
        sessionKey: '',          // server and user the state belongs to ('' = nobody signed in)
        sessionEpoch: 0,         // goes up whenever the per-user state is replaced
        signingOutUntil: 0,      // keeps the shell off between "Sign Out" and the end of the session
        leaveTimer: null,        // waits for the Jellyfin page that replaces the shell
        pageBehind: null,        // the Jellyfin page the shell covers
        searchDebounceTimer: null,
        searchToken: 0,          // goes up when the search text changes or the search ends
        heroAutoTimer: null,
        discoverySeed: Math.floor(Math.random() * 2147483647),
        heroMuted: true,
        heroTrailerTimer: null,
        heroTrailerToken: 0,     // goes up whenever the hero trailer is stopped or planned again
        heroCollapseTimer: null,
        lastPointerType: '',
        hoverTimer: null,
        hoverLeaveTimer: null,
        hoverCloseTimer: null,
        hoverOpenToken: 0,
        hoverMuted: true,
        modalToken: 0,           // goes up when the details open or close; a request that sees another value is too late
        modalCloseTimer: null,
        modalMuted: true,
        exploreCloseTimer: null,
        ignorePopUntil: 0,
        nextEpMonitorInterval: null,
        nextEpCloseTimer: null,
        cwRefreshToken: 0,
        nextEpCountdownTimer: null,
        lastViewportMobile: window.innerWidth < 600
    }, newSessionState());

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

    // Shared sort comparators
    const byRatingDesc = (a, b) => (b.CommunityRating || 0) - (a.CommunityRating || 0);
    const byDateCreatedDesc = (a, b) => new Date(b.DateCreated || 0) - new Date(a.DateCreated || 0);
    const byYearDesc = (a, b) => (b.ProductionYear || 0) - (a.ProductionYear || 0);
    const byNameAsc = (a, b) => (a.Name || '').localeCompare(b.Name || '');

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

    // Every caller passes a path starting with '/'
    async function apiRequest(path, options) {
        const base = getServerBase();
        const token = getToken();
        const headers = Object.assign({}, options.headers || {});
        if (token) {
            headers['Authorization'] = `MediaBrowser Token="${token}"`;
        }
        const res = await fetch(`${base}${path}`, Object.assign({}, options, { headers }));
        if (!res.ok) {
            throw new Error(`HTTP ${res.status} for ${path}`);
        }
        return res;
    }

    // Runs a request for the signed-in user. When the user or server changes before it is done, its result or error is
    // handed to whenStale() instead, so the caller never sees an answer that was meant for somebody else.
    async function forCurrentSession(request, whenStale) {
        if (syncSession()) return whenStale();
        const epoch = state.sessionEpoch;
        let result;
        let error = null;
        try {
            result = await request();
        } catch (err) {
            error = err || new Error('Request failed');
        }
        syncSession();
        if (epoch !== state.sessionEpoch) return whenStale();
        if (error) throw error;
        return result;
    }

    // Never settles: whatever was waiting for the previous user's data simply doesn't continue
    const abandon = () => new Promise(() => {});
    const rejectStale = () => Promise.reject(new Error('The signed-in user changed'));

    async function requestJson(path, options) {
        const res = await apiRequest(path, options);
        const ct = res.headers.get('content-type') || '';
        return ct.includes('application/json') ? res.json() : null;
    }

    function apiFetch(path, options = {}) {
        return forCurrentSession(() => requestJson(path, options), abandon);
    }

    // sat-tv.js cleans up after a failed request, so it gets an error instead of a promise that never settles
    const liveTvApi = {
        apiFetch: (path, options = {}) => forCurrentSession(() => requestJson(path, options), rejectStale),
        apiFetchText: (path, options = {}) => forCurrentSession(async () => (await apiRequest(path, options)).text(), rejectStale)
    };

    // Jellyfin can list a picture it then can't deliver. Try the title's other pictures before leaving the place broken.
    const IMAGE_FALLBACKS = { Thumb: ['Backdrop/0', 'Primary'], Backdrop: ['Primary'], Primary: ['Backdrop/0'] };

    function onImageError(e) {
        const img = e.target;
        // The details have a longer list of their own for the large picture
        if (img.tagName !== 'IMG' || !img.closest('#sui-root, #sui-nextep-overlay') || img.matches('.sui-modal-hero-img')) return;
        const parts = (img.getAttribute('src') || '').match(/^(.*\/Items\/[^/]+\/Images\/)(Thumb|Backdrop|Primary)(?:\/0)?\?(.*)$/);
        if (!parts) return;
        const [, item, type, query] = parts;
        const left = img.dataset.suiFallbacks === undefined ? IMAGE_FALLBACKS[type].slice() : img.dataset.suiFallbacks.split(',').filter(Boolean);
        const next = left.shift();
        img.dataset.suiFallbacks = left.join(',');
        if (next) {
            const params = new URLSearchParams(query);
            params.delete('tag'); // belongs to the picture that failed
            img.src = `${item}${next}?${params}`;
        } else if (img.matches('.sui-nextep-thumb, .sui-episode-thumb, .sui-similar-thumb, .sui-notif-thumb')) {
            img.style.visibility = 'hidden'; // the name stands next to it; elsewhere the alternative text shows it
        }
    }

    // For url('...') in a style attribute. The browser undoes esc() before it reads the CSS, so characters that could
    // end the string there are percent-encoded instead.
    function cssUrl(url) {
        const safe = String(url || '').replace(/['"()\\\s]/g, c => '%' + c.charCodeAt(0).toString(16).padStart(2, '0'));
        return `url('${esc(safe)}')`;
    }

    // Every card carries one, so the few different ones are built once
    const brandRibbons = new Map();
    function brandRibbonSvg(size) {
        const letter = ((state.config.brandName || 'S').trim()[0] || 'S').toUpperCase();
        const key = `${size}${letter}`;
        if (!brandRibbons.has(key)) brandRibbons.set(key, buildBrandRibbonSvg(size, letter));
        return brandRibbons.get(key);
    }

    function buildBrandRibbonSvg(size, letter) {
        return `<svg width="${size}" height="${size}" viewBox="0 0 24 24" aria-hidden="true"><text x="12" y="20" text-anchor="middle" font-family="Impact, 'Arial Black', sans-serif" font-weight="900" font-size="22" fill="var(--sui-accent)">${esc(letter)}</text></svg>`;
    }

    function imgUrl(item, type, maxWidth, quality = 90) {
        if (!item) return '';
        const base = getServerBase();
        const id = item.Id;
        // Tagged image URL; every type except Logo also carries the quality parameter
        const tagged = (ownerId, image, tag, withQuality = true) =>
            `${base}/Items/${ownerId}/Images/${image}?tag=${encodeURIComponent(tag)}&maxWidth=${maxWidth}${withQuality ? `&quality=${quality}` : ''}`;

        if (type === 'Backdrop') {
            if (item.BackdropImageTags && item.BackdropImageTags.length > 0) {
                return tagged(id, 'Backdrop/0', item.BackdropImageTags[0]);
            }
            if (item.ParentBackdropItemId && item.ParentBackdropImageTags && item.ParentBackdropImageTags.length > 0) {
                return tagged(item.ParentBackdropItemId, 'Backdrop/0', item.ParentBackdropImageTags[0]);
            }
            if (item.SeriesId) {
                return `${base}/Items/${item.SeriesId}/Images/Backdrop/0?maxWidth=${maxWidth}&quality=${quality}`;
            }
            if (item.ImageTags && item.ImageTags.Thumb) return tagged(id, 'Thumb', item.ImageTags.Thumb);
            if (item.ImageTags && item.ImageTags.Primary) return tagged(id, 'Primary', item.ImageTags.Primary);
            return '';
        }

        if (type === 'Logo') {
            if (item.ImageTags && item.ImageTags.Logo) return tagged(id, 'Logo', item.ImageTags.Logo, false);
            if (item.ParentLogoItemId && item.ParentLogoImageTag) return tagged(item.ParentLogoItemId, 'Logo', item.ParentLogoImageTag, false);
            return '';
        }

        if (type === 'Primary') {
            if (item.ImageTags && item.ImageTags.Primary) return tagged(id, 'Primary', item.ImageTags.Primary);
            if (item.SeriesId && item.SeriesPrimaryImageTag) return tagged(item.SeriesId, 'Primary', item.SeriesPrimaryImageTag);
            return imgUrl(item, 'Backdrop', maxWidth, quality);
        }

        if (type === 'Thumb') {
            if (item.ImageTags && item.ImageTags.Thumb) return tagged(id, 'Thumb', item.ImageTags.Thumb);
            if (item.Type === 'Episode' && item.ImageTags && item.ImageTags.Primary) return tagged(id, 'Primary', item.ImageTags.Primary);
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
            // Preserve backend-enriched fields (exact non-Special SeasonCount/EpisodeCount, Resolution, IsHdr, AudioBadge, EndYear, Status)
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

    // "S1:E3" label for an episode (missing numbers shown as 1)
    function epCode(ep) {
        return `S${ep.ParentIndexNumber || 1}:E${ep.IndexNumber || 1}`;
    }

    // A Continue Watching entry that came from the Resume list with saved progress
    function isResumable(cw) {
        return cw._cwMode === 'resume' && getProgressPercent(cw) > 0;
    }

    function getPlayCtaInfo(item) {
        const cw = findContinueEntryForItem(item);
        if (cw) {
            if (cw.Type === 'Episode') {
                const code = epCode(cw);
                const isResume = isResumable(cw);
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

    // Play icon + label used inside the hero and modal play buttons
    function playLabelHtml(label) {
        return `${ICONS.play} <span>${esc(label)}</span>`;
    }

    function showToast(msg) {
        const el = document.getElementById('sui-toast');
        if (!el) return;
        el.textContent = msg;
        el.classList.add('visible');
        clearTimeout(showToast._t);
        showToast._t = setTimeout(() => el.classList.remove('visible'), 2600);
    }

    // ----------------------------------------------------------------------
    // Route Detection - Never block Login, Dashboard, Settings, or Playback!
    // ----------------------------------------------------------------------
    // Without browser storage the choice lasts until the page is reloaded
    let classicModeInMemory = false;

    function isClassicModePreferred() {
        try {
            return localStorage.getItem(CLASSIC_KEY) === '1';
        } catch {
            return classicModeInMemory;
        }
    }

    function setClassicModePreferred(on) {
        classicModeInMemory = on;
        try {
            if (on) localStorage.setItem(CLASSIC_KEY, '1');
            else localStorage.removeItem(CLASSIC_KEY);
        } catch { /* kept in memory */ }
    }

    // Which page Jellyfin Web shows: 'home', 'details', 'video', 'dashboard', ... ('' before its first navigation).
    // Only the first part of the hash counts. The path in front of it is the server's own and ids or titles follow
    // behind, so looking for a word anywhere in the address could match a normal page.
    function getRoutePage() {
        return (window.location.hash || '').toLowerCase().replace(/^#!?\/*/, '').split(/[/?&#]/)[0];
    }

    function isVideoRoute() {
        return getRoutePage() === 'video';
    }

    function isDetailsRouteOf(itemId) {
        return getRoutePage() === 'details' && window.location.hash.toLowerCase().includes(String(itemId).toLowerCase());
    }

    // Jellyfin Web 12.4 pages that Stream UI has nothing for, so Jellyfin's own page stays visible
    const NATIVE_PAGES = new Set([
        // signing in and setup
        'login', 'selectserver', 'addserver', 'wizard', 'forgotpassword', 'forgotpasswordpin', 'quickconnect',
        // administration
        'dashboard', 'metadata', 'configurationpage',
        // the account (the preference pages are matched by their common start below)
        'userprofile',
        // players
        'video', 'queue', 'lyrics', 'livetv',
        // libraries other than movies and shows
        'music', 'musicvideos', 'homevideos', 'books', 'playlists'
    ]);

    function isRestrictedJellyfinRoute() {
        const page = getRoutePage();
        return NATIVE_PAGES.has(page) || page.startsWith('mypreferences');
    }

    // Whether the shell belongs on screen right now. For a server whose settings aren't loaded yet the answer is yes:
    // evaluateRouteAndSync() loads them first and then decides.
    function canShowShell() {
        return isAuthenticated() && Date.now() >= state.signingOutUntil && !isRestrictedJellyfinRoute()
            && !isClassicModePreferred() && (state.config.enabled || state.configServer !== getServerBase());
    }

    function isAuthenticated() {
        const api = getApiClient();
        return !!(api && typeof api.accessToken === 'function' && api.accessToken() && typeof api.getCurrentUserId === 'function' && api.getCurrentUserId());
    }

    // ----------------------------------------------------------------------
    // Signed-in User
    // ----------------------------------------------------------------------
    // Jellyfin Web signs people out and in, and switches servers, without reloading the page. Everything on screen and
    // in `state` belongs to one user on one server, so it is thrown away as soon as either one changes.

    // Compares the signed-in user and server with the ones the state belongs to and starts over when they differ.
    // Runs before every route sync, before the shell is shown and around every request. Returns true after a change.
    function syncSession() {
        watchAuthChanges();
        const key = isAuthenticated() ? `${getServerId() || getServerBase()}|${getUserId()}` : '';
        if (key === state.sessionKey) return false;
        state.sessionKey = key;
        state.signingOutUntil = 0;
        resetSession();
        return true;
    }

    // Notice a change the moment Jellyfin makes it instead of at the next poll
    function watchAuthChanges() {
        const api = getApiClient();
        if (!api || api.__suiAuthWatched || typeof api.setAuthenticationInfo !== 'function') return;
        const original = api.setAuthenticationInfo;
        api.setAuthenticationInfo = function () {
            const result = original.apply(this, arguments);
            // Nothing that goes wrong here may get in the way of signing in or out
            try { syncSession(); } catch (err) { console.warn('[StreamUI] Could not reset after a user change:', err); }
            return result;
        };
        api.__suiAuthWatched = true;
    }

    // Hides Stream UI and Live TV and drops everything that belongs to the previous user, on screen and in memory.
    // Nothing is animated: a fading layer would still show the previous user's titles.
    function resetSession() {
        state.sessionEpoch++;
        state.cwRefreshToken++;
        state.modalToken++;
        state.searchToken++;
        deactivateShellForNativeNavigation(); // also closes Live TV, which forgets its guide then
        stopPlaybackMonitor();
        [state.searchDebounceTimer, state.modalCloseTimer, state.exploreCloseTimer, state.nextEpCloseTimer, showToast._t]
            .forEach(clearTimeout);

        Object.assign(state, newSessionState());
        state.heroMuted = state.modalMuted = state.config.autoMuteTrailers !== false;
        state.hoverMuted = true;
        categoryNamesCache = null;

        [
            'sui-navbar', 'sui-main', 'sui-bottom-nav', 'sui-hover-portal', 'sui-explore-modal', 'sui-modal',
            'sui-category-sheet', 'sui-toast', 'sui-nextep-overlay', 'sui-sat-root'
        ].forEach(id => {
            const el = document.getElementById(id);
            if (el) el.innerHTML = '';
        });
        [
            'sui-explore-backdrop', 'sui-modal-backdrop', 'sui-category-sheet', 'sui-toast', 'sui-nextep-overlay',
            'sui-play-curtain', 'sui-sat-root'
        ].forEach(id => {
            document.getElementById(id)?.classList.remove('mounted', 'open', 'visible', 'sui-instant-open');
        });
        delete document.getElementById('sui-modal')?.dataset.skeletonItemId;
        document.body.classList.remove('sui-from-shell');
        const root = document.getElementById('sui-root');
        if (root) root.scrollTop = 0;
        syncBackSentinel();
    }

    function signOut() {
        state.signingOutUntil = Date.now() + 15000;
        resetSession();
        // Jellyfin's own sign-out also clears what Jellyfin Web cached for this user, then opens the sign-in page
        if (window.Dashboard && typeof window.Dashboard.logout === 'function') {
            window.Dashboard.logout();
            return;
        }
        const api = getApiClient();
        if (api && typeof api.logout === 'function') {
            api.logout().finally(() => { window.location.hash = '#/login'; });
        } else {
            window.location.hash = '#/login';
        }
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
            return []; // not remembered, so the next look at the title tries again
        }
    }

    function buildTrailerElement(trailer, muted, loop = true) {
        if (!trailer) return null;
        if (trailer.source === 'local') {
            const video = document.createElement('video');
            video.className = 'sui-hero-trailer-video';
            video.autoplay = true;
            video.muted = muted;
            video.playsInline = true;
            video.loop = loop;
            video.setAttribute('playsinline', '');
            if (muted) video.setAttribute('muted', '');
            const token = getToken();
            video.src = `${getServerBase()}/Videos/${trailer.itemId}/stream?static=true&api_key=${encodeURIComponent(token)}`;
            return video;
        }

        if (trailer.source === 'youtube' && trailer.videoId) {
            const iframe = document.createElement('iframe');
            iframe.className = 'sui-hero-trailer-iframe';
            const params = new URLSearchParams({
                autoplay: '1',
                mute: muted ? '1' : '0',
                controls: '0',
                rel: '0',
                modestbranding: '1',
                iv_load_policy: '3',
                playsinline: '1',
                enablejsapi: '1',
                origin: window.location.origin
            });
            if (loop) {
                params.set('loop', '1');
                params.set('playlist', trailer.videoId); // YouTube only loops playlists
            }
            iframe.src = `https://www.youtube.com/embed/${encodeURIComponent(trailer.videoId)}?${params.toString()}`;
            iframe.allow = 'autoplay; encrypted-media; picture-in-picture';
            iframe.setAttribute('referrerpolicy', 'strict-origin-when-cross-origin');
            iframe.setAttribute('tabindex', '-1');
            iframe.setAttribute('aria-hidden', 'true');
            return iframe;
        }
        return null;
    }

    function watchYouTubePlayer(iframe, onPlaying, onEnded) {
        const PLAYING = 1;
        const ENDED = 0;
        let revealed = false;
        const stop = () => window.removeEventListener('message', onMsg);
        const onMsg = (e) => {
            if (!iframe.isConnected) {
                stop();
                return;
            }
            if (!iframe.contentWindow || e.source !== iframe.contentWindow) return;
            let playerState;
            try {
                const data = typeof e.data === 'string' ? JSON.parse(e.data) : e.data;
                if (data && data.event === 'infoDelivery' && data.info) playerState = data.info.playerState;
                else if (data && data.event === 'onStateChange') playerState = data.info;
            } catch { /* not a player message */ }
            if (playerState === PLAYING && !revealed) {
                revealed = true;
                if (!onEnded) stop();
                onPlaying();
            } else if (playerState === ENDED && revealed && onEnded) {
                stop();
                onEnded();
            }
        };
        window.addEventListener('message', onMsg);
        iframe.addEventListener('load', () => {
            try {
                iframe.contentWindow?.postMessage(JSON.stringify({ event: 'listening', id: 1, channel: 'widget' }), '*');
                iframe.contentWindow?.postMessage(JSON.stringify({ event: 'command', func: 'addEventListener', args: ['onStateChange'] }), '*');
            } catch { /* ignore */ }
        }, { once: true });
        setTimeout(() => { if (!revealed) stop(); }, 15000);
    }

    // Start a mounted trailer element; onReveal runs once it is actually playing, onEnded when one that doesn't loop is over
    function startTrailer(el, onReveal, onEnded) {
        if (el.tagName === 'VIDEO') {
            el.addEventListener('playing', onReveal, { once: true });
            if (onEnded) el.addEventListener('ended', onEnded, { once: true });
            el.play().catch(() => {});
        } else {
            watchYouTubePlayer(el, onReveal, onEnded);
        }
    }

    // Flip one of the heroMuted / hoverMuted / modalMuted flags, update its button icon and the playing trailer
    function toggleTrailerMute(flag, btnId, layer) {
        state[flag] = !state[flag];
        const btn = document.getElementById(btnId);
        if (btn) btn.innerHTML = state[flag] ? ICONS.volumeOff : ICONS.volumeOn;
        setTrailerMuted(layer, state[flag]);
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
        state.heroTrailerToken++;
        state.heroTrailer = '';
        const hero = document.getElementById('sui-hero');
        if (hero) hero.classList.remove('trailer-playing');
        const layer = document.querySelector('.sui-hero-trailer-layer');
        if (layer) {
            layer.classList.remove('playing');
            layer.innerHTML = '';
        }
        const status = document.getElementById('sui-hero-trailer-badge');
        if (status) status.style.display = 'none';
    }

    function scheduleHeroTrailer(item, immediate) {
        clearHeroTrailer();
        if (!item || !state.config.enableHeroTrailers || state.modalItem || state.exploreState || document.hidden) return;
        // Closing Live TV asks again
        if (document.body.classList.contains('sui-sat-open')) return;
        // Skip auto-playing hero trailers on phones, foldables, and touch tablets to prevent WebView flashes
        if (isTouchOrMobileUi() && !immediate) return;

        const token = state.heroTrailerToken;
        const isCurrent = () => token === state.heroTrailerToken;
        const delay = immediate ? 80 : (state.config.heroTrailerDelayMs || 2200);
        state.heroTrailer = 'waiting';

        state.heroTrailerTimer = setTimeout(async () => {
            const shown = state.heroPool[state.heroIndex];
            const trailers = state.active && shown && shown.Id === item.Id ? await fetchTrailers(item.Id) : [];
            if (!isCurrent()) return;

            const layer = document.querySelector('.sui-hero-trailer-layer');
            const hero = document.getElementById('sui-hero');
            // The hero moves on when the trailer is over; the only title in the hero repeats its trailer instead
            const loop = state.heroPool.length <= 1;
            const el = trailers.length && layer && hero ? buildTrailerElement(trailers[0], state.heroMuted, loop) : null;
            if (!el) {
                state.heroTrailer = '';
                return;
            }

            layer.innerHTML = '';
            layer.appendChild(el);
            state.heroTrailerTimer = setTimeout(clearHeroTrailer, HERO_TRAILER_START_MS);

            const reveal = () => {
                if (!isCurrent()) return;
                clearTimeout(state.heroTrailerTimer);
                state.heroTrailer = 'playing';
                armHeroAdvance(HERO_TRAILER_MAX_MS);
                layer.classList.add('playing');
                // Smooth trailer collapse: after 2.4s of playback, gently scale logo & fold synopsis
                clearTimeout(state.heroCollapseTimer);
                state.heroCollapseTimer = setTimeout(() => {
                    if (isCurrent() && hero.isConnected) hero.classList.add('trailer-playing');
                }, 2400);
                const status = document.getElementById('sui-hero-trailer-badge');
                if (status) {
                    status.style.display = 'inline-flex';
                    status.innerHTML = `<span class="sui-live-dot"></span> ${trailers[0].source === 'local' ? 'Local Trailer' : 'Trailer'}`;
                }
            };

            startTrailer(el, reveal, loop ? null : () => {
                if (!isCurrent()) return;
                clearHeroTrailer();
                advanceHero();
            });
        }, delay);
    }

    // ----------------------------------------------------------------------
    // Native Playback Handoff + In-Player "Next Episode" Engine
    // ----------------------------------------------------------------------
    const PLAY_SLOW_MS = 5000;           // then the loading screen offers a way back
    const PLAY_PREPARE_MAX_MS = 20000;   // until Jellyfin's player is there
    const PLAY_NATIVE_MAX_MS = 4400;     // the same in an app, whose own player this page can't see
    const PLAY_LOADING_MAX_MS = 120000;  // for the player to get the video
    const PLAY_PLAYER_GONE_MS = 2000;    // Jellyfin may be trying again in another format
    const PLAY_ABANDONED_MS = 180000;    // for a video that starts after the user went back

    async function playItem(item, { resume = false, continued = false } = {}) {
        if (!item) return;
        // If launched from inside a Show/Movie Detail modal, remember the exact show & season so Back returns right there!
        if (state.modalItem && state.modalItem.Id) {
            state.returnModalState = {
                itemId: state.modalItem.Id,
                seasonId: state.modalSelectedSeasonId || item.SeasonId || null
            };
        } else if (!continued) {
            state.returnModalState = null;
        }
        document.body.classList.add('sui-from-shell');
        clearHeroTrailer();
        clearTimeout(state.heroAutoTimer);
        hideHoverPortal(true);
        closeModal(true, true);
        closeExploreModal(true, true);
        hideNextEpisodeOverlay();

        const curtain = document.getElementById('sui-play-curtain');
        const status = document.getElementById('sui-play-status');
        if (curtain) {
            curtain.classList.remove('slow');
            curtain.classList.add('visible');
        }
        if (status) status.textContent = 'Loading player...';
        state.abandonedPlayUntil = 0;

        let targetItem = item;
        let targetId = item.Id;
        const uid = getUserId();

        // Smart TV Series resolution: resume in-progress ep -> Next Up -> S01E01
        if (item.Type === 'Series') {
            const cw = findContinueEntryForItem(item);
            if (cw && cw.Type === 'Episode') {
                targetItem = cw;
                targetId = cw.Id;
                resume = isResumable(cw);
            } else {
                try {
                    const nextUp = await fetchNextUp(uid, item.Id);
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

        setNowPlaying(targetId);

        // Preload Next Episode metadata immediately if playing an Episode
        if (targetItem.Type === 'Episode') {
            preloadNextEpisode(targetId);
        }

        const serverId = getServerId();
        const startedOnVideo = isVideoRoute();
        const activeTrackPref = getTrackPref(targetItem) || getTrackPref(item);
        state.playedFromShell = true;
        state.pendingAutoPlay = true;
        deactivateShellForNativeNavigation();

        goNative(`/details?id=${encodeURIComponent(targetId)}${serverId ? `&serverId=${encodeURIComponent(serverId)}` : ''}`);

        const startedAt = Date.now();
        let clickedAt = 0;
        let sawDetailsRoute = !startedOnVideo && isDetailsRouteOf(targetId);
        let playerSeenAt = 0;

        const stopWaiting = () => {
            clearInterval(poll);
            state.pendingAutoPlay = false;
            state.cancelPlay = null;
        };

        const finishToVideo = () => {
            stopWaiting();
            state.wasOnVideo = true;
            if (curtain) curtain.classList.remove('visible');
            startPlaybackMonitor();
        };

        // Back to where the user came from. Jellyfin has no way to stop a video that hasn't started, so
        // evaluateRouteAndSync() leaves the player if the video starts after all.
        const returnToShell = () => {
            stopWaiting();
            const failed = playerSeenAt && !document.querySelector('video.htmlvideoplayer');
            if (clickedAt && !failed) state.abandonedPlayUntil = Date.now() + PLAY_ABANDONED_MS;
            state.wasOnVideo = true;
            evaluateRouteAndSync(false).finally(() => {
                if (curtain && !state.pendingAutoPlay) curtain.classList.remove('visible');
            });
        };
        state.cancelPlay = returnToShell;

        const poll = setInterval(() => {
            const now = Date.now();
            const player = document.querySelector('video.htmlvideoplayer');
            if (isDetailsRouteOf(targetId)) sawDetailsRoute = true;

            // Only treat /video as playback-ready AFTER we navigated through target /details and clicked play
            // (prevents Next Episode from aborting immediately while still on the previous episode's /video route!)
            if (clickedAt && isVideoRoute()) {
                const ready = player && (player.readyState >= 1 || !player.paused);
                if (ready || now - clickedAt > 1400) finishToVideo();
                return;
            }

            // Back, or any other way out of the page the video is started from
            if (sawDetailsRoute && !isVideoRoute() && !isDetailsRouteOf(targetId)) {
                returnToShell();
                return;
            }

            if (!clickedAt && sawDetailsRoute) {
                const activePage = document.querySelector('#reactRoot .page:not(.hide)') || document.getElementById('reactRoot');
                if (activePage) {
                    const btn = (resume
                        ? activePage.querySelector('button[data-action="resume"]:not(.hide)')
                        : null)
                        || activePage.querySelector('button.btnPlay:not(.hide)')
                        || activePage.querySelector('button[data-action="play"]:not(.hide)');
                    if (btn) {
                        if (activeTrackPref) {
                            applyPreferredTracksToNativeDetails(activePage, activeTrackPref);
                        }
                        clickedAt = now;
                        btn.click();
                        return;
                    }
                }
            }

            if (clickedAt && player) playerSeenAt = now;

            if (clickedAt && !player && document.hidden) {
                // Native Android/iOS player (e.g. ExoPlayer) took focus over the WebView!
                stopWaiting();
                state.wasOnVideo = true;
                if (curtain) curtain.classList.remove('visible');
                return;
            }

            if (curtain && now - startedAt > PLAY_SLOW_MS && !curtain.classList.contains('slow')) {
                curtain.classList.add('slow');
                if (status) status.textContent = 'Still loading...';
            }

            // Jellyfin opens its video page only when the picture moves, which takes long with a slow disk or connection.
            // Its video element is there while it loads and goes away when the video can't be played.
            const waitUntil = playerSeenAt
                ? (player ? clickedAt + PLAY_LOADING_MAX_MS : playerSeenAt + PLAY_PLAYER_GONE_MS)
                : startedAt + (window.NativeShell ? PLAY_NATIVE_MAX_MS : PLAY_PREPARE_MAX_MS);
            if (now > waitUntil) returnToShell();
        }, 80);
    }

    async function preloadNextEpisode(episodeId) {
        if (!episodeId) return;
        const res = await apiFetch(`/StreamUI/next-episode/${episodeId}`).catch(() => null);
        if (episodeId !== state.currentPlayingItemId) return; // something else is playing by now
        state.nextEpData = res && res.hasNext ? res : null;
        // The answer only changes if the library does, so the playback monitor stops asking for this item
        if (res && res.hasNext === false) state.nextEpNoneForId = episodeId;
    }

    // Everything the "Next Episode" card knows is about one item; null when nothing is playing
    function setNowPlaying(itemId) {
        state.currentPlayingItemId = itemId;
        state.nextEpData = null;
        state.nextEpDismissedForId = null;
        state.nextEpNoneForId = null;
    }

    // Asks the server what this browser is playing: for playback that Stream UI didn't start, and when the player moved
    // on to another item by itself
    async function resolveNowPlayingFromSession() {
        const sessions = await apiFetch('/Sessions').catch(() => null);
        if (!Array.isArray(sessions) || !isVideoRoute()) return;
        const uid = getUserId();
        const api = getApiClient();
        const deviceId = api && typeof api.deviceId === 'function' ? api.deviceId() : '';
        // The same user can be watching something else on another device
        const session = sessions.find(s => s.UserId === uid && s.NowPlayingItem && (!deviceId || s.DeviceId === deviceId));
        const playing = session && session.NowPlayingItem;
        if (!playing || playing.Id === state.currentPlayingItemId) return;
        hideNextEpisodeOverlay();
        setNowPlaying(playing.Id);
        if (playing.Type === 'Episode') await preloadNextEpisode(playing.Id);
        else state.nextEpNoneForId = playing.Id;
    }

    // Admin setting "Default streaming quality" (bits/s, 0 = use Jellyfin's own setting). Each browser applies a value
    // once, when it differs from the last value it saw, so a user's own later choice sticks until the admin changes it.
    // Jellyfin Web 12.4 keeps the quality per browser (not per user or server) in these appSettings keys; the
    // "-true"/"-false" suffix is in-network/remote. Setting a cap turns auto-detection off, like picking a value in
    // Jellyfin's own playback settings does.
    const BITRATE_APPLIED_KEY = 'sui_default_bitrate_applied';
    const LEGACY_BITRATE_KEY = 'sui_default_bitrate_3mbps_v1'; // Stream UI 2.0 applied a fixed 3 Mbps once
    // The steps in Jellyfin Web 12.4's quality list. Any other value would show as an empty choice in Jellyfin's
    // playback settings, and saving that page would then switch the quality back to Auto.
    const JELLYFIN_BITRATES = [
        120000000, 80000000, 60000000, 40000000, 20000000, 15000000, 10000000,
        8000000, 6000000, 4000000, 3000000, 1500000, 720000, 420000
    ];

    function applyDefaultStreamingQuality(bitrate) {
        if (bitrate !== 0 && !JELLYFIN_BITRATES.includes(bitrate)) return;
        const value = String(bitrate);
        try {
            if (localStorage.getItem(LEGACY_BITRATE_KEY) === '1' && localStorage.getItem(BITRATE_APPLIED_KEY) === null) {
                localStorage.setItem(BITRATE_APPLIED_KEY, '3000000');
            }
            localStorage.removeItem(LEGACY_BITRATE_KEY);
            const applied = localStorage.getItem(BITRATE_APPLIED_KEY);
            if (applied === value) return;
            if (value === '0') {
                // Take back our own cap, but not a quality the user has picked since. Without the keys it is Auto again.
                ['true', 'false'].forEach(net => {
                    if (!applied || localStorage.getItem(`maxbitrate-Video-${net}`) !== applied
                        || localStorage.getItem(`enableautobitratebitrate-Video-${net}`) !== 'false') return;
                    localStorage.removeItem(`maxbitrate-Video-${net}`);
                    localStorage.removeItem(`enableautobitratebitrate-Video-${net}`);
                });
            } else {
                localStorage.setItem('enableautobitratebitrate-Video-true', 'false');
                localStorage.setItem('enableautobitratebitrate-Video-false', 'false');
                localStorage.setItem('maxbitrate-Video-true', value);
                localStorage.setItem('maxbitrate-Video-false', value);
            }
            // 0 is stored too, so going back to a cap later applies it again
            localStorage.setItem(BITRATE_APPLIED_KEY, value);
        } catch { /* storage unavailable */ }
    }

    function exitVideoPlayerToShell() {
        if (!isVideoRoute()) return;
        const backBtn = document.querySelector('#reactRoot button.headerBackButton');
        if (backBtn) {
            backBtn.click();
        } else {
            try { window.history.back(); } catch { /* ignore */ }
        }
        setTimeout(() => {
            if (isVideoRoute()) {
                try { window.history.back(); } catch { /* ignore */ }
            }
        }, 280);
    }

    function attachIosFullscreenExitHook(video) {
        if (!video || video.__suiIosFsHooked) return;
        video.__suiIosFsHooked = true;
        // On iPhone/iPad, tapping Apple's native top-left 'X' button fires `webkitendfullscreen`
        // without navigating away from Jellyfin's #/video page. Exit cleanly back to Show View / Stream UI!
        let iosFsExitScheduled = false;
        const onIosFsEnd = () => {
            if (iosFsExitScheduled) return;
            iosFsExitScheduled = true;
            setTimeout(() => {
                iosFsExitScheduled = false;
                if (!isVideoRoute()) return;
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
        let lookups = 0;
        let nextLookupAt = 0;
        let lastSrc = '';
        let recheckAt = [];

        state.nextEpMonitorInterval = setInterval(() => {
            if (!isVideoRoute()) {
                stopPlaybackMonitor();
                return;
            }

            const activeVideo = document.querySelector('video.htmlvideoplayer');
            if (activeVideo) {
                attachIosFullscreenExitHook(activeVideo);
            }

            const now = Date.now();
            // A new source is a new item (Jellyfin's own next button or play queue) or the same one in another quality.
            // The server hears about it a moment later, so ask twice.
            const src = activeVideo ? (activeVideo.currentSrc || activeVideo.src) : '';
            if (src && src !== lastSrc) {
                if (lastSrc) recheckAt = [now + 2000, now + 8000];
                lastSrc = src;
            }
            if (recheckAt.length && now >= recheckAt[0]) {
                recheckAt.shift();
                resolveNowPlayingFromSession();
            }

            // Without an answer ask again after 2, 4, 8, ... seconds, at most once a minute
            const answered = state.nextEpData || (state.currentPlayingItemId && state.nextEpNoneForId === state.currentPlayingItemId);
            if (!answered && now >= nextLookupAt) {
                nextLookupAt = now + Math.min(60000, 2000 * 2 ** lookups++);
                if (state.currentPlayingItemId) preloadNextEpisode(state.currentPlayingItemId);
                else resolveNowPlayingFromSession();
            }

            if (!state.nextEpData || state.nextEpShowing || state.nextEpDismissedForId === state.currentPlayingItemId) {
                return;
            }

            if (!activeVideo || !activeVideo.duration || !isFinite(activeVideo.duration)) return;

            const remaining = activeVideo.duration - activeVideo.currentTime;
            const pct = activeVideo.currentTime / activeVideo.duration;

            // Trigger in last 25s for full episodes (>=90s), or >=72% for short clips (<90s), or on ended
            const shouldShow = activeVideo.ended
                || (activeVideo.duration >= 90 ? remaining <= 25 : pct >= 0.72);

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
        const el = document.getElementById('sui-nextep-overlay');
        if (!el || !next) return;
        clearTimeout(state.nextEpCloseTimer);
        state.nextEpCloseTimer = null;

        state.nextEpShowing = true;
        const base = getServerBase();
        const thumbUrl = next.hasPrimaryImage
            ? `${base}/Items/${next.id}/Images/Primary?maxWidth=360&quality=90`
            : `${base}/Items/${next.seriesId}/Images/Backdrop/0?maxWidth=360&quality=90`;

        el.innerHTML = `
            <div class="sui-nextep-top">
                <img class="sui-nextep-thumb" src="${esc(thumbUrl)}" alt="${esc(next.name)}">
                <div class="sui-nextep-meta">
                    <div class="sui-nextep-kicker">Up Next &bull; S${esc(next.seasonNumber)}:E${esc(next.episodeNumber)}</div>
                    <h4 class="sui-nextep-title">${esc(next.name)}</h4>
                    <p class="sui-nextep-desc">${esc(next.overview || next.seriesName)}</p>
                </div>
            </div>
            <div class="sui-nextep-actions">
                <button class="sui-nextep-credits-btn" id="sui-nextep-credits" type="button">Watch Credits</button>
                <button class="sui-nextep-play-btn" id="sui-nextep-play" type="button">
                    <span class="sui-nextep-play-fill" id="sui-nextep-fill"></span>
                    <span class="sui-nextep-play-label">${ICONS.play} <span>Next Episode</span></span>
                </button>
            </div>
        `;

        el.classList.add('mounted');
        requestAnimationFrame(() => {
            if (state.nextEpShowing) el.classList.add('visible');
        });

        document.getElementById('sui-nextep-credits')?.addEventListener('click', () => {
            state.nextEpDismissedForId = state.currentPlayingItemId;
            hideNextEpisodeOverlay();
        });

        document.getElementById('sui-nextep-play')?.addEventListener('click', () => {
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
            const fill = document.getElementById('sui-nextep-fill');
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
        const el = document.getElementById('sui-nextep-overlay');
        // Neither mounted nor visible (never shown or already unmounted): nothing to hide.
        // Skips arming a no-op timer on every route sync.
        if (!el || !(el.classList.contains('mounted') || el.classList.contains('visible'))) return;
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
        // Back still leads to the details playback was started from. The first episode is in another season than the one
        // that was open there, so let the details choose.
        if (state.returnModalState && next.episodeNumber === 1) state.returnModalState.seasonId = null;
        playItem({ Id: next.id, Type: 'Episode', Name: next.name, SeriesId: next.seriesId }, { resume: false, continued: true });
    }

    function navigateNative(route) {
        clearHeroTrailer();
        hideHoverPortal(true);
        closeModal(true);
        closeExploreModal(true);
        goNative(route); // evaluateRouteAndSync() hides Stream UI once the page is there
    }

    function rememberPageBehind() {
        if (state.active && !isRestrictedJellyfinRoute()) state.pageBehind = document.querySelector('.page:not(.hide)');
    }

    // Jellyfin loads a page's code when it is first opened, and the page before it, such as its classic home page, stays
    // on screen until then. So Stream UI covers that one until the new page is there, or for 1.5 seconds if it can't tell.
    function leaveShellForNativePage(until) {
        clearTimeout(state.leaveTimer);
        state.leaveTimer = null;
        if (!state.active || !isRestrictedJellyfinRoute()) return;
        const pages = [...document.querySelectorAll('.page:not(.hide):not(.homePage)')];
        if (Date.now() >= until || pages.some(page => page !== state.pageBehind)) {
            state.pageBehind = null;
            deactivateShellForNativeNavigation();
        } else {
            state.leaveTimer = setTimeout(() => leaveShellForNativePage(until), 15);
        }
    }

    // Navigate Jellyfin Web to a native route (router when available, hash otherwise)
    function goNative(route) {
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
        // The same object can sit in several of these places; the Set visits each object once
        const targets = new Set([
            state.itemMap.get(itemId),
            state.items.find(i => i.Id === itemId),
            state.modalItem && state.modalItem.Id === itemId ? state.modalItem : null,
            state.modalEpisodes.find(e => e.Id === itemId)
        ]);
        targets.forEach(target => {
            if (!target) return;
            if (!target.UserData) target.UserData = {};
            target.UserData[field] = value;
        });
    }

    // My List and likes on an Episode apply to its parent Series
    function resolveSeriesTarget(itemId) {
        const known = state.itemMap.get(itemId) || state.continueItems.find(c => c.Id === itemId);
        return (known && known.Type === 'Episode' && known.SeriesId) ? known.SeriesId : itemId;
    }

    // Restart the button's .pop animation
    function popAnim(el) {
        el.classList.remove('pop');
        void el.offsetWidth;
        el.classList.add('pop');
    }

    function updateProfileMyListCount() {
        const el = document.getElementById('sui-menu-mylist-count');
        if (el) el.textContent = `My List (${state.favoriteIds.size})`;
    }

    async function toggleMyList(itemId, btnEl) {
        const uid = getUserId();
        if (!uid || !itemId) return;
        // If called on an Episode, favorite its parent Series so it appears cleanly in My List
        const targetId = resolveSeriesTarget(itemId);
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
                // (While the library is loading, state.items is empty and the title comes with the others.)
                if (state.items.length && !state.items.some(i => i.Id === targetId)) {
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
            updateProfileMyListCount();

            popAnim(btnEl);
            if (state.section === 'mylist') {
                renderMainContent();
            } else if (state.modalItem) {
                state.myListRowStale = true; // closeModal() refreshes the row
            } else {
                refreshHomeMyListRow();
            }
        } catch {
            showToast('Could not update My List');
        }
    }

    // Click, Enter and Space for an element with role="button". Keys pressed on a real button inside it stay with that button.
    function onActivate(el, handler) {
        el.addEventListener('click', handler);
        el.addEventListener('keydown', (e) => {
            if (e.target !== el || (e.key !== 'Enter' && e.key !== ' ')) return;
            e.preventDefault();
            handler(e);
        });
    }

    function htmlToElement(html) {
        const temp = document.createElement('div');
        temp.innerHTML = html;
        return temp.firstElementChild;
    }

    // Replace a rendered Home row, or add it via insertNewRow(container, row) when it is not on screen yet
    function upsertHomeRow(existingRow, html, insertNewRow) {
        if (existingRow) {
            const replacement = htmlToElement(html);
            if (replacement) {
                existingRow.replaceWith(replacement);
                wireRowEvents(replacement);
            }
            return;
        }
        const container = document.querySelector('.sui-rows-container');
        if (!container) return;
        const newRow = htmlToElement(html);
        if (newRow) {
            insertNewRow(container, newRow);
            wireRowEvents(newRow);
        }
    }

    // "Resume S1:E3" on the hero's play button depends on Continue Watching
    function refreshHeroPlayLabel() {
        const btn = document.getElementById('sui-hero-play');
        const item = state.heroPool[state.heroIndex];
        if (btn && item) btn.innerHTML = playLabelHtml(getPlayCtaInfo(item).label);
    }

    function refreshHomeContinueWatchingRow() {
        if (state.section !== 'home' || state.selectedGenre) return;
        const existingRow = document.querySelector('.sui-row[data-cw-row="1"]');
        if (!state.continueItems.length) {
            if (existingRow) existingRow.remove();
            return;
        }
        const html = renderRowHtml(`Continue Watching for ${state.user ? state.user.Name : 'You'}`, state.continueItems, {
            variant: 'continue',
            explorable: false
        });
        upsertHomeRow(existingRow, html, (container, row) => container.prepend(row));
    }

    function refreshHomeMyListRow() {
        if (state.section !== 'home' || state.selectedGenre) return;
        const existingRow = document.querySelector('.sui-row[data-mylist-row="1"]');
        const favs = state.items.filter(i => state.favoriteIds.has(i.Id));
        if (!favs.length) {
            if (existingRow) existingRow.remove();
            return;
        }
        const html = renderRowHtml('My List', favs, { isMyListRow: true });
        upsertHomeRow(existingRow, html, (container, row) => {
            const top10Row = container.querySelector('.sui-row[data-top10-row="1"]');
            const cwRow = container.querySelector('.sui-row[data-cw-row="1"]');
            if (top10Row) top10Row.insertAdjacentElement('afterend', row);
            else if (cwRow) cwRow.insertAdjacentElement('afterend', row);
            else container.prepend(row);
        });
    }

    async function toggleLike(itemId, btnEl) {
        const uid = getUserId();
        if (!uid || !itemId) return;
        const targetId = resolveSeriesTarget(itemId);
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
            updateAllLikeButtons(targetId);
            if (itemId !== targetId) updateAllLikeButtons(itemId);
            popAnim(btnEl);
        } catch {
            showToast('Could not save like rating');
        }
    }

    async function toggleWatched(item, btnEl) {
        const uid = getUserId();
        if (!uid || !item) return;
        const itemId = item.Id;
        if (!itemId) return;

        const isPlayed = !!(item.UserData && item.UserData.Played);
        try {
            await apiFetch(`/Users/${uid}/PlayedItems/${itemId}`, {
                method: isPlayed ? 'DELETE' : 'POST'
            });
            const nextPlayed = !isPlayed;
            if (!item.UserData) item.UserData = {};
            item.UserData.Played = nextPlayed;
            item.UserData.PlaybackPositionTicks = 0; // Jellyfin forgets the position either way
            syncUserDataField(itemId, 'Played', nextPlayed);
            syncUserDataField(itemId, 'PlaybackPositionTicks', 0);

            updateAllWatchedButtons(itemId, nextPlayed);

            // If marking an entire Series watched/unwatched while its modal is open, refresh visible season episodes too!
            if (state.modalItem && state.modalItem.Id === itemId && state.modalItem.Type === 'Series' && state.modalSelectedSeasonId) {
                state.modalEpisodes.forEach(ep => {
                    if (!ep.UserData) ep.UserData = {};
                    ep.UserData.Played = nextPlayed;
                    ep.UserData.PlaybackPositionTicks = 0;
                });
                const epList = document.getElementById('sui-episode-list');
                if (epList && state.modalEpisodes.length) { // empty while another season is loading
                    epList.innerHTML = renderEpisodeRowsHtml(state.modalEpisodes);
                    wireEpisodeClicks();
                }
            }

            popAnim(btnEl);

            showToast(nextPlayed ? 'Marked as watched' : 'Marked as unwatched');

            // Refresh Continue Watching live so marking watched/unwatched updates the CW row immediately (even from desktop hover card!)
            refreshContinueWatchingOnly().then((applied) => {
                if (!applied) return;
                if (state.modalItem) {
                    const playBtn = document.getElementById('sui-modal-play');
                    if (playBtn) {
                        const cta = getPlayCtaInfo(state.modalItem);
                        playBtn.innerHTML = playLabelHtml(cta.label);
                    }
                }
                refreshHomeContinueWatchingRow();
                refreshHeroPlayLabel();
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
            refreshHomeContinueWatchingRow();
            refreshHeroPlayLabel();
        } catch {
            showToast('Could not remove item from Continue Watching');
        }
    }

    function updateAllFavoriteButtons(itemId) {
        const isFav = state.favoriteIds.has(itemId);
        document.querySelectorAll(`[data-sui-fav-btn="${itemId}"]`).forEach(btn => {
            btn.classList.toggle('active', isFav);
            btn.setAttribute('aria-label', isFav ? 'Remove from My List' : 'Add to My List');
            btn.setAttribute('data-tooltip', isFav ? 'Remove from My List' : 'Add to My List');
            if (btn.dataset.suiFavVariant === 'pill') {
                btn.innerHTML = `${isFav ? ICONS.check : ICONS.plus} <span>My List</span>`;
            } else {
                btn.innerHTML = isFav ? ICONS.check : ICONS.plus;
            }
        });
    }

    function updateAllLikeButtons(itemId) {
        const liked = state.likedIds.has(itemId);
        document.querySelectorAll(`[data-sui-like-btn="${itemId}"]`).forEach(b => {
            b.classList.toggle('active', liked);
            b.innerHTML = liked ? ICONS.thumbUpFill : ICONS.thumbUp;
            b.setAttribute('aria-label', liked ? 'Remove Like' : 'I like this');
            b.setAttribute('data-tooltip', liked ? 'Liked' : 'I like this');
        });
    }

    function updateAllWatchedButtons(itemId, isPlayed) {
        document.querySelectorAll(`[data-sui-watched-btn="${itemId}"]`).forEach(b => {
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
    // Returns true when the server's settings were loaded; on failure the built-in defaults apply. Not tied to a user:
    // the settings are the same for everybody and are needed before anyone has signed in.
    let configRequest = null;
    function loadPluginConfig() {
        if (!configRequest) configRequest = requestPluginConfig().finally(() => { configRequest = null; });
        return configRequest;
    }

    async function requestPluginConfig() {
        const server = getServerBase();
        let cfg = null;
        try {
            cfg = await requestJson('/StreamUI/config', {});
        } catch { /* defaults */ }
        const loaded = !!cfg && typeof cfg === 'object';
        Object.assign(state.config, DEFAULT_CONFIG, loaded ? cfg : null);
        state.configServer = server;
        state.heroMuted = state.config.autoMuteTrailers !== false;
        state.modalMuted = state.config.autoMuteTrailers !== false;
        const accent = state.config.accentColor;
        const isColor = !!accent && (!window.CSS || !CSS.supports || CSS.supports('color', accent));
        document.documentElement.style.setProperty('--sui-accent', isColor ? accent : DEFAULT_CONFIG.accentColor);
        return loaded;
    }

    // One entry per show: the half-watched episode, or the next one if another was finished since
    function mergeContinueWatchingLists(resumeRes, nextUpRes) {
        const merged = [];
        const seenSeries = new Set();
        const seenIds = new Set();
        const nextUpList = ((nextUpRes && nextUpRes.Items) || [])
            .filter(ep => !state.dismissedCwIds.has(ep.Id) && !(ep.SeriesId && state.dismissedCwIds.has(ep.SeriesId)));
        const newer = new Set((nextUpRes && nextUpRes.NewerThanHalfWatched) || []);
        const movedOn = new Set(nextUpList.map(ep => ep.SeriesId).filter(id => newer.has(id)));

        ((resumeRes && resumeRes.Items) || []).forEach(item => {
            if (item.SeriesId && movedOn.has(item.SeriesId)) return;
            // If an item has fresh playback progress, always show it even if previously dismissed
            const clone = Object.assign({}, item, { _cwMode: 'resume' });
            if (item.Type === 'Episode' && item.SeriesId) {
                if (seenSeries.has(item.SeriesId)) return;
                seenSeries.add(item.SeriesId);
            }
            seenIds.add(item.Id);
            merged.push(clone);
        });

        nextUpList.forEach(ep => {
            if (ep.SeriesId && seenSeries.has(ep.SeriesId)) return;
            if (seenIds.has(ep.Id)) return;
            if (ep.SeriesId) seenSeries.add(ep.SeriesId);
            seenIds.add(ep.Id);
            merged.push(Object.assign({}, ep, { _cwMode: 'upnext' }));
        });

        return merged;
    }

    // Fields for list requests whose items feed cards, hero and hover (Continue Watching refresh, search)
    const LIST_ITEM_FIELDS = 'Overview,Genres,OfficialRating,CommunityRating,CriticRating,ProductionYear,RunTimeTicks,ChildCount';
    const EPISODE_FIELDS = 'Overview,RunTimeTicks,OfficialRating,CommunityRating,PremiereDate,UserData';

    // Episodes of one season; withStreams adds the stream info the track selector needs
    function fetchSeasonEpisodes(seriesId, seasonId, uid, withStreams) {
        return apiFetch(`/Shows/${seriesId}/Episodes?SeasonId=${seasonId}&UserId=${uid}&Fields=${EPISODE_FIELDS}${withStreams ? ',MediaStreams,MediaSources' : ''}`);
    }

    // The next episode of every show being watched (or of one show). The plugin's list also has the shows that are
    // being watched again, which Jellyfin's own leaves out.
    function fetchNextUp(uid, seriesId, fetchOptions) {
        const limit = seriesId ? 1 : 24;
        const series = seriesId ? `&seriesId=${seriesId}` : '';
        return apiFetch(`/StreamUI/next-up/${uid}?limit=${limit}${series}`, fetchOptions)
            .catch(() => apiFetch(`/Shows/NextUp?userId=${uid}&limit=${limit}${series}&fields=${LIST_ITEM_FIELDS}`, fetchOptions));
    }

    // The Resume + Next Up pair behind Continue Watching; each falls back to an empty list
    function fetchContinueWatchingLists(uid, fields, fetchOptions) {
        return Promise.all([
            apiFetch(`/Users/${uid}/Items/Resume?Limit=24&MediaTypes=Video&Fields=${fields}`, fetchOptions).catch(() => ({ Items: [] })),
            fetchNextUp(uid, null, fetchOptions).catch(() => ({ Items: [] }))
        ]);
    }

    async function refreshContinueWatchingOnly() {
        const uid = getUserId();
        if (!uid) return false;
        const token = ++state.cwRefreshToken;
        try {
            // cache: 'no-store' always goes to the network, so no cache-busting query parameter is needed
            const [resumeRes, nextUpRes] = await fetchContinueWatchingLists(uid, LIST_ITEM_FIELDS, { cache: 'no-store' });

            if (token !== state.cwRefreshToken) return false;

            state.continueItems = mergeContinueWatchingLists(resumeRes, nextUpRes);
            return true;
        } catch {
            return false;
        }
    }

    function loadLibraryData() {
        if (!state.libraryRequest) {
            state.libraryRequest = requestLibraryData().finally(() => { state.libraryRequest = null; });
        }
        return state.libraryRequest;
    }

    // Loads the library, showing its progress when there is nothing on screen yet
    async function loadAndRenderLibrary() {
        if (state.libraryRequest) {
            // Whoever started the load shows its result. Here somebody came back or opened a title in the meantime.
            if (state.renderPending) renderShellContent();
            return;
        }
        if (!state.items.length) state.libraryState = 'loading';
        renderNavbar();
        if (!state.items.length) renderMainContent();
        await loadLibraryData();
        if (state.active) renderShellContent();
        else state.renderPending = true;
    }

    function renderShellContent() {
        state.renderPending = false;
        hideHoverPortal(true); // its card is about to be replaced
        renderNavbar();
        renderMainContent();
    }

    // Full library + exact non-Special season/episode counts + real U.S. Top 10!
    async function fetchCatalog(uid, fields) {
        const res = await apiFetch(`/StreamUI/catalog/${uid}`).catch(() => null);
        if (res && Array.isArray(res.items)) return { items: res.items, top10: res.top10 || null };
        // Safe fallback to native Jellyfin API
        const fallback = await apiFetch(`/Users/${uid}/Items?Recursive=true&IncludeItemTypes=Movie,Series&Fields=${fields},EndDate,Status,MediaStreams,RemoteTrailers,LocalTrailerCount&SortBy=CommunityRating,DateCreated&SortOrder=Descending`);
        return { items: (fallback && fallback.Items) ? fallback.Items : [], top10: null };
    }

    // The user and the lists that Jellyfin has ready at any time, unlike the catalog
    function applyPersonalData([user, [resumeRes, nextUpRes], latestRes]) {
        state.user = user;
        state.latestItems = (Array.isArray(latestRes) ? latestRes : []).sort(byDateCreatedDesc);
        state.continueItems = mergeContinueWatchingLists(resumeRes, nextUpRes);
    }

    // Favorites and likes come from Jellyfin's native server UserData (true across all devices!)
    function applyUserMarks(items) {
        const marked = (field) => new Set(items.filter(i => i.UserData && i.UserData[field] === true).map(i => i.Id));
        state.favoriteIds = marked('IsFavorite');
        state.likedIds = marked('Likes');
    }

    // The server needs seconds for the catalog when it isn't ready yet, just after a start or a change in the library.
    // Home then begins with the rows that don't need it. The delay is longer than a catalog that is ready takes, so
    // that the page is normally drawn only once.
    const PARTIAL_HOME_DELAY_MS = 150;

    async function showPersonalRowsWhileWaiting(personalRequest, catalogRequest) {
        const personal = await personalRequest;
        const isLate = await forCurrentSession(() => Promise.race([
            catalogRequest.then(() => false, () => false),
            new Promise(resolve => setTimeout(() => resolve(true), PARTIAL_HOME_DELAY_MS))
        ]), abandon);
        if (!isLate) return;

        applyPersonalData(personal);
        registerItems(state.latestItems);
        applyUserMarks(state.latestItems);
        state.libraryState = 'partial';
        if (!state.active) state.renderPending = true;
        else if (state.section === 'home') renderShellContent();
    }

    // Replaces the library in `state` once everything has arrived; a failed load leaves what was there before
    async function requestLibraryData() {
        const uid = getUserId();
        state.dismissedCwIds = loadDismissedCwIds(uid);
        try {
            const fields = [
                'Overview', 'Genres', 'Tags', 'OfficialRating', 'CommunityRating',
                'CriticRating', 'ProductionYear', 'RunTimeTicks', 'ChildCount',
                'DateCreated'
            ].join(',');

            const personalRequest = Promise.all([
                apiFetch(`/Users/${uid}`),
                fetchContinueWatchingLists(uid, fields),
                apiFetch(`/Users/${uid}/Items/Latest?Limit=24&IncludeItemTypes=Movie,Series&Fields=${fields}`).catch(() => [])
            ]);
            const catalogRequest = fetchCatalog(uid, fields);
            if (!state.items.length) {
                showPersonalRowsWhileWaiting(personalRequest, catalogRequest).catch(() => { /* handled below */ });
            }
            const [personal, catalog] = await Promise.all([personalRequest, catalogRequest]);

            // Rows that are on screen already stay as they are: something may have been removed from them since
            if (state.libraryState !== 'partial') applyPersonalData(personal);
            state.items = catalog.items;
            state.top10 = catalog.top10;
            state.itemMap.clear();
            registerItems(state.items);
            applyUserMarks(state.items);

            // Hydrate latest items with enriched metadata from itemMap & sort newest-first
            const latest = state.latestItems.map(it => state.itemMap.get(it.Id) || registerItem(it));
            state.latestItems = (latest.length ? latest : state.items.slice(0, 24)).sort(byDateCreatedDesc);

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

            let becauseYouWatched = null;
            if (seed) {
                try {
                    const sim = await apiFetch(`/Items/${seed.Id}/Similar?UserId=${uid}&Limit=14&Fields=${fields}`);
                    if (sim && sim.Items && sim.Items.length >= 2) {
                        const enrichedSim = sim.Items.map(x => state.itemMap.get(x.Id) || registerItem(x));
                        becauseYouWatched = { seedTitle: seed.Name, items: enrichedSim };
                    }
                } catch { /* no such row */ }
            }
            state.becauseYouWatched = becauseYouWatched;

            refreshHeroPool();
            state.libraryState = 'ready';
        } catch (err) {
            console.warn('[StreamUI] Failed to load library data:', err);
            state.libraryState = state.items.length ? 'ready' : 'failed';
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
        const scored = getFilteredCatalog().map(x => {
            const rating = Math.min(8.8, Math.max(5.5, Number(x.CommunityRating || 6.8)));
            const isPlayed = !!(x.UserData && x.UserData.Played);
            const jitter = hashDiscovery(`hero:${state.section}:${x.Id}`, state.discoverySeed);
            const s = (x.BackdropImageTags && x.BackdropImageTags.length ? 22 : 0)
                + (x.ImageTags && x.ImageTags.Logo ? 10 : 0)
                + ((x.LocalTrailerCount || 0) > 0 ? 8 : 0)
                // RemoteTrailerCount comes from the trimmed /StreamUI/catalog response; native item DTOs carry RemoteTrailers
                + ((x.RemoteTrailerCount || (x.RemoteTrailers && x.RemoteTrailers.length)) ? 6 : 0)
                + (rating * 1.4)
                + (isPlayed ? -3.0 : 3.5)
                + (jitter * 14.0);
            return { x, s };
        });
        scored.sort((a, b) => b.s - a.s);
        // Balance movies and shows in the 6 hero spotlight slides on Home!
        const HERO_LIMIT = 6;
        state.heroPool = state.section === 'home'
            ? interleaveByType(
                scored.filter(e => e.x.Type === 'Movie').map(e => e.x),
                scored.filter(e => e.x.Type === 'Series').map(e => e.x),
                HERO_LIMIT,
                true)
            : scored.slice(0, HERO_LIMIT).map(e => e.x);
        state.heroIndex = 0;
    }

    // Alternate movies and shows (starting with a movie when startWithMovie) until limit;
    // when one list runs out, the other fills the remaining slots
    function interleaveByType(movies, shows, limit, startWithMovie) {
        const mixed = [];
        let mi = 0, si = 0;
        while (mixed.length < limit && (mi < movies.length || si < shows.length)) {
            if ((mixed.length % 2 === 0) === startWithMovie) {
                if (mi < movies.length) mixed.push(movies[mi++]);
                else if (si < shows.length) mixed.push(shows[si++]);
            } else {
                if (si < shows.length) mixed.push(shows[si++]);
                else if (mi < movies.length) mixed.push(movies[mi++]);
            }
        }
        return mixed;
    }

    // ----------------------------------------------------------------------
    // Shell DOM Mounting & Lifecycle
    // ----------------------------------------------------------------------
    function ensureShellDom() {
        if (document.getElementById('sui-root')) return;

        const root = document.createElement('div');
        root.id = 'sui-root';
        root.style.display = 'none';
        root.innerHTML = `
            <header class="sui-navbar" id="sui-navbar"></header>
            <main id="sui-main"></main>
            <nav class="sui-bottom-nav" id="sui-bottom-nav" aria-label="Primary navigation"></nav>
            <div id="sui-hover-portal" role="dialog" aria-label="Title preview"></div>
            <div id="sui-explore-backdrop" role="dialog" aria-modal="true" aria-label="Category titles">
                <div class="sui-explore-modal" id="sui-explore-modal"></div>
            </div>
            <div id="sui-modal-backdrop" role="dialog" aria-modal="true" aria-label="Title details">
                <div class="sui-modal" id="sui-modal"></div>
            </div>
            <div id="sui-category-sheet" role="dialog" aria-label="Categories"></div>
            <div id="sui-toast" role="status" aria-live="polite"></div>
        `;
        document.body.appendChild(root);

        // Next Episode overlay lives directly on body so it renders cleanly ABOVE Jellyfin's #/video player!
        const nextEp = document.createElement('div');
        nextEp.id = 'sui-nextep-overlay';
        nextEp.setAttribute('role', 'dialog');
        nextEp.setAttribute('aria-label', 'Next episode');
        document.body.appendChild(nextEp);

        const curtain = document.createElement('div');
        curtain.id = 'sui-play-curtain';
        curtain.innerHTML = '<div class="sui-spinner"></div><div id="sui-play-status"></div><button class="sui-btn sui-btn-info" id="sui-play-cancel" type="button">Cancel</button>';
        document.body.appendChild(curtain);
        document.getElementById('sui-play-cancel').addEventListener('click', () => state.cancelPlay?.());

        const returnBtn = document.createElement('button');
        returnBtn.id = 'sui-classic-return-btn';
        returnBtn.style.display = 'none';
        returnBtn.innerHTML = `${brandRibbonSvg(16)} <span>Switch to Stream UI</span>`;
        returnBtn.addEventListener('click', () => {
            setClassicModePreferred(false);
            returnBtn.style.display = 'none';
            evaluateRouteAndSync(true);
        });
        document.body.appendChild(returnBtn);

        root.addEventListener('scroll', () => {
            const nav = document.getElementById('sui-navbar');
            if (nav) nav.classList.toggle('scrolled', root.scrollTop > 20);
            if (root.scrollTop > 420 && state.heroTrailer) {
                clearHeroTrailer();
                scheduleHeroAutoScroll();
            }
            checkHoverPortalOffscreen();
        }, { passive: true });

        // Forward horizontal wheel / trackpad / Shift+wheel scrolling over the hover portal to its row track
        const hoverPortal = document.getElementById('sui-hover-portal');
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

        const modalBackdrop = document.getElementById('sui-modal-backdrop');
        modalBackdrop.addEventListener('click', (e) => {
            if (e.target === modalBackdrop) closeModal();
        });

        const exploreBackdrop = document.getElementById('sui-explore-backdrop');
        exploreBackdrop.addEventListener('click', (e) => {
            if (e.target === exploreBackdrop) closeExploreModal();
        });

        document.addEventListener('keydown', (e) => {
            if (!state.active) return;
            if (e.key === 'Escape') {
                if (document.getElementById('sui-category-sheet').classList.contains('open')) {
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

        // In the capture phase, so that buttons which stop their click from going further close the menus too
        root.addEventListener('click', (e) => {
            if (!e.target.closest('.sui-dropdown-wrap')) {
                document.querySelectorAll('.sui-dropdown-wrap.open').forEach(el => el.classList.remove('open'));
            }
        }, true);

        document.addEventListener('error', onImageError, true); // image errors don't bubble

        ['pointerover', 'pointerdown'].forEach(type => {
            document.addEventListener(type, (e) => { state.lastPointerType = e.pointerType; }, { capture: true, passive: true });
        });

        document.addEventListener('visibilitychange', () => {
            if (document.hidden) {
                clearHeroTrailer();
                clearTimeout(state.heroAutoTimer);
                hideHoverPortal(true);
                return;
            }
            if (state.active && document.getElementById('sui-hero')) scheduleHeroAutoScroll();
            if ((state.wasOnVideo || state.playedFromShell) && !isVideoRoute()) {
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
        syncSession();
        ensureShellDom();
        wrapNativeShellExit();
        const root = document.getElementById('sui-root');
        const returnBtn = document.getElementById('sui-classic-return-btn');
        if (returnBtn) returnBtn.style.display = 'none';
        root.style.display = 'block';
        document.documentElement.classList.add('sui-active');
        document.body.classList.add('sui-active');
        document.body.classList.remove('sui-from-shell');
        const wasActive = state.active;
        state.active = true;
        syncBackSentinel();
        // Hero auto-advance is stopped while the shell is hidden; resume it when a kept hero becomes visible again
        if (!wasActive && document.getElementById('sui-hero')) scheduleHeroAutoScroll();
    }

    function deactivateShellForNativeNavigation() {
        state.active = false; // first, so that closing Live TV below doesn't restart the hero
        clearHeroTrailer();
        hideHoverPortal(true);
        if (window.SUI_SAT_TV && window.SUI_SAT_TV.isOpen && window.SUI_SAT_TV.isOpen()) {
            window.SUI_SAT_TV.close(true);
        }
        const root = document.getElementById('sui-root');
        if (root) root.style.display = 'none';
        document.documentElement.classList.remove('sui-active');
        document.body.classList.remove('sui-active');
        document.body.classList.remove('sui-modal-open');
        clearTimeout(state.heroAutoTimer); // activateShell starts it again
        syncBackSentinel();
    }

    // ----------------------------------------------------------------------
    // Navbar, Categories Popover & Bottom Bar
    // ----------------------------------------------------------------------
    // Recomputed only when the catalog or genre list changes (state.items is only ever replaced or appended to)
    let categoryNamesCache = null;

    function getAvailableCategoryNames() {
        const cached = categoryNamesCache;
        if (cached && cached.items === state.items && cached.count === state.items.length && cached.genres === state.genres) {
            return cached.names.slice();
        }
        const activeCurated = CURATED_CATEGORIES
            .filter(cat => state.items.some(cat.match))
            .map(cat => cat.title);
        const rawExtras = state.genres.filter(g => !activeCurated.some(c => c.toLowerCase().includes(g.toLowerCase())));
        const names = [...activeCurated, ...rawExtras];
        categoryNamesCache = { items: state.items, count: state.items.length, genres: state.genres, names };
        return names.slice();
    }

    function renderNavbar() {
        const nav = document.getElementById('sui-navbar');
        if (!nav) return;

        const cfg = state.config;
        const userName = state.user ? state.user.Name : 'User';
        const isAdmin = !!(state.user && state.user.Policy && state.user.Policy.IsAdministrator);
        const initial = (userName[0] || 'U').toUpperCase();
        const avatarImg = (state.user && state.user.PrimaryImageTag)
            ? `<img src="${esc(`${getServerBase()}/Users/${state.user.Id}/Images/Primary?tag=${encodeURIComponent(state.user.PrimaryImageTag)}&maxWidth=96`)}" alt="${esc(userName)}">`
            : esc(initial);

        const brandHtml = cfg.logoUrl
            ? `<img class="sui-brand-logo-img" src="${esc(cfg.logoUrl)}" alt="${esc(cfg.brandName)}">`
            : `<span class="sui-brand-wordmark">${esc(cfg.brandName)}</span>`;

        const latestCount = Math.min(state.latestItems.length, 9);
        const allCats = getAvailableCategoryNames();

        // The library can finish loading while someone types: keep the open search field, its focus and its cursor
        const oldInput = document.getElementById('sui-search-input');
        const typing = !!oldInput && document.activeElement === oldInput
            && document.getElementById('sui-search-wrap')?.classList.contains('open');
        const cursor = typing ? [oldInput.selectionStart, oldInput.selectionEnd] : null;

        nav.innerHTML = `
            <div class="sui-nav-left">
                <button class="sui-brand" id="sui-brand-btn" aria-label="Home">${brandHtml}</button>
                <ul class="sui-nav-links">
                    <li><button class="sui-nav-link ${state.section === 'home' && !state.selectedGenre ? 'active' : ''}" data-section="home">Home</button></li>
                    <li><button class="sui-nav-link ${state.section === 'shows' ? 'active' : ''}" data-section="shows">TV Shows</button></li>
                    <li><button class="sui-nav-link ${state.section === 'movies' ? 'active' : ''}" data-section="movies">Movies</button></li>
                    <li><button class="sui-nav-link ${state.section === 'new' ? 'active' : ''}" data-section="new">New &amp; Popular</button></li>
                    <li><button class="sui-nav-link ${state.section === 'mylist' ? 'active' : ''}" data-section="mylist">My List</button></li>
                    ${cfg.enableLiveTvMode !== false ? `<li><button class="sui-nav-link" id="sui-open-livetv" type="button"><span class="sui-sat-nav-dot"></span>Live TV</button></li>` : ''}
                    <li class="sui-dropdown-wrap" id="sui-cat-wrap">
                        <button class="sui-nav-link ${state.selectedGenre ? 'active' : ''}" id="sui-cat-btn" type="button">
                            <span class="sui-cat-label">${state.selectedGenre ? esc(state.selectedGenre) : 'Categories'}</span> <span class="sui-caret" style="margin-left:3px;"></span>
                        </button>
                        <div class="sui-dropdown-menu sui-categories-menu">
                            <div class="sui-categories-grid">
                                <button class="sui-cat-pop-btn ${!state.selectedGenre ? 'active' : ''}" data-pick-cat="">All Genres</button>
                                ${allCats.map(c => `<button class="sui-cat-pop-btn ${state.selectedGenre === c ? 'active' : ''}" data-pick-cat="${esc(c)}" title="${esc(c)}">${esc(c)}</button>`).join('')}
                            </div>
                        </div>
                    </li>
                </ul>
            </div>
            <div class="sui-nav-right">
                <div class="sui-search-wrap ${state.section === 'search' || state.searchQuery ? 'open' : ''} ${state.searchQuery ? 'has-query' : ''}" id="sui-search-wrap">
                    <button class="sui-icon-btn" id="sui-search-toggle" aria-label="Search">${ICONS.search}</button>
                    <input type="text" class="sui-search-input" id="sui-search-input" placeholder="Titles, people, genres" value="${esc(state.searchQuery)}" autocomplete="off" />
                    <button class="sui-search-clear" id="sui-search-clear" aria-label="Clear search">&times;</button>
                </div>

                <div class="sui-dropdown-wrap" id="sui-notif-wrap">
                    <button class="sui-icon-btn" id="sui-notif-btn" aria-label="Recently added">
                        ${ICONS.bell}
                        ${latestCount > 0 ? `<span class="sui-notif-badge">${latestCount}</span>` : ''}
                    </button>
                    <div class="sui-dropdown-menu sui-notif-menu" id="sui-notif-menu">
                        ${renderNotificationsList()}
                    </div>
                </div>

                <div class="sui-dropdown-wrap" id="sui-profile-wrap">
                    <button class="sui-avatar-btn" id="sui-profile-btn" aria-label="Account menu">
                        <span class="sui-avatar">${avatarImg}</span>
                        <span class="sui-caret"></span>
                    </button>
                    <div class="sui-dropdown-menu">
                        <div class="sui-dropdown-header">
                            <span class="sui-avatar">${avatarImg}</span>
                            <div><strong>${esc(userName)}</strong>${isAdmin ? 'Administrator' : 'Member'}</div>
                        </div>
                        <button class="sui-dropdown-item" id="sui-menu-mylist-count" data-menu-action="mylist">My List (${state.favoriteIds.size})</button>
                        <button class="sui-dropdown-item" data-menu-action="preferences">Jellyfin Preferences</button>
                        ${isAdmin ? `<button class="sui-dropdown-item" data-menu-action="dashboard">Admin Dashboard</button>` : ''}
                        ${cfg.allowClassicToggle ? `<button class="sui-dropdown-item" data-menu-action="classic">Switch to Classic Jellyfin</button>` : ''}
                        <div class="sui-dropdown-divider"></div>
                        <button class="sui-dropdown-item" data-menu-action="signout">Sign Out</button>
                    </div>
                </div>
            </div>
        `;

        renderMobileChrome();
        wireNavbarEvents();

        if (cursor) {
            const input = document.getElementById('sui-search-input');
            document.getElementById('sui-search-wrap').classList.add('open');
            input.focus();
            input.setSelectionRange(cursor[0], cursor[1]);
        }
    }

    function renderNotificationsList() {
        const recent = state.latestItems.slice(0, 7);
        if (!recent.length) {
            return '<div style="padding:18px;text-align:center;color:#999;font-size:13px;">No recent additions yet.</div>';
        }
        return recent.map(item => `
            <button class="sui-notif-item" data-open-modal="${esc(item.Id)}">
                <img class="sui-notif-thumb" src="${esc(imgUrl(item, 'Thumb', 320))}" alt="">
                <div class="sui-notif-info">
                    <div class="sui-notif-label">New ${item.Type === 'Series' ? 'Series' : 'Arrival'}</div>
                    <div class="sui-notif-title">${esc(item.Name)}</div>
                    <div class="sui-notif-meta">${esc(item.ProductionYear)} ${item.OfficialRating ? '&bull; ' + esc(item.OfficialRating) : ''}</div>
                </div>
            </button>
        `).join('');
    }

    function renderMobileChrome() {
        const bnav = document.getElementById('sui-bottom-nav');
        if (bnav) {
            bnav.innerHTML = `
                <button class="sui-bnav-btn ${state.section === 'home' ? 'active' : ''}" data-section="home">${ICONS.home}<span>Home</span></button>
                <button class="sui-bnav-btn ${state.section === 'new' ? 'active' : ''}" data-section="new">${ICONS.flame}<span>New &amp; Hot</span></button>
                ${state.config.enableLiveTvMode !== false
                    ? `<button class="sui-bnav-btn" id="sui-bnav-livetv" type="button">${ICONS.tv}<span>Live TV</span></button>`
                    : ''}
                <button class="sui-bnav-btn ${state.section === 'mylist' ? 'active' : ''}" data-section="mylist">${ICONS.bookmark}<span>My List</span></button>
                <button class="sui-bnav-btn" id="sui-bnav-categories">${ICONS.grid}<span>Categories</span></button>
            `;
            bnav.querySelectorAll('[data-section]').forEach(btn => {
                btn.addEventListener('click', () => switchSection(btn.dataset.section));
            });
            bnav.querySelector('#sui-bnav-categories')?.addEventListener('click', openCategorySheet);
            bnav.querySelector('#sui-bnav-livetv')?.addEventListener('click', openLiveTvOverlay);
        }
    }

    // ----------------------------------------------------------------------
    // In-App Back Button (Jellyfin Android App, iOS Swipe & Browser History)
    // ----------------------------------------------------------------------
    function hasActiveInAppLayer() {
        if (window.SUI_SAT_TV && window.SUI_SAT_TV.isOpen && window.SUI_SAT_TV.isOpen()) return true;
        if (!state.active) return false;
        if (state.modalItem) return true;
        if (state.exploreState) return true;
        const catSheet = document.getElementById('sui-category-sheet');
        if (catSheet && catSheet.classList.contains('open')) return true;
        if (state.section === 'search' || state.searchQuery || state.searchEntryDepth) return true;
        if (state.section !== 'home' || state.selectedGenre) return true;
        return false;
    }

    // Jellyfin Android App's appRouter.canGoBack() checks `.dialogContainer` when on `/home` before exiting the app!
    // Keeping a zero-size `.dialogContainer > .dialog.opened` sentinel while any Stream UI layer is open guarantees
    // Jellyfin's inputManager routes Back to our command/popstate handler instead of calling NativeShell.AppHost.exit().
    function syncBackSentinel() {
        let sentinel = document.getElementById('sui-back-sentinel');
        const need = hasActiveInAppLayer();
        if (need && !sentinel) {
            sentinel = document.createElement('div');
            sentinel.id = 'sui-back-sentinel';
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
        if (!host || typeof host.exit !== 'function' || host.__suiExitWrapped) return;
        const origExit = host.exit.bind(host);
        host.exit = function () {
            if (!isVideoRoute() && hasActiveInAppLayer() && handleInAppBack(false)) {
                return;
            }
            return origExit();
        };
        host.__suiExitWrapped = true;
    }

    function pushUiHistory(layer) {
        try {
            const nextDepth = ++state.uiHistoryDepth;
            const hashUrl = `#/home?sui=${nextDepth}&v=${encodeURIComponent(layer || 'ui')}`;
            window.history.pushState({ suiUi: layer, suiDepth: nextDepth }, '', hashUrl);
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
        const match = window.location.hash.match(/[?&]sui=(\d+)/);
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
        if (window.SUI_SAT_TV && window.SUI_SAT_TV.isFullscreen && window.SUI_SAT_TV.isFullscreen()) {
            window.SUI_SAT_TV.exitFullscreen(true);
            return finish(true);
        }
        // 2. Live TV Guide -> close Live TV back to Stream UI
        if (window.SUI_SAT_TV && window.SUI_SAT_TV.isOpen && window.SUI_SAT_TV.isOpen()) {
            window.SUI_SAT_TV.close(true);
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
        const catSheet = document.getElementById('sui-category-sheet');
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
        // The search field was only opened -> close it
        if (state.searchEntryDepth) {
            state.searchEntryDepth = 0;
            document.getElementById('sui-search-wrap')?.classList.remove('open');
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
        if (!window.SUI_SAT_TV) return;
        clearHeroTrailer();
        clearTimeout(state.heroAutoTimer);
        hideHoverPortal(true);
        closeModal(true, true);
        closeExploreModal(true, true);
        window.SUI_SAT_TV.open({
            apiFetch: liveTvApi.apiFetch,
            apiFetchText: liveTvApi.apiFetchText,
            getServerBase,
            getToken,
            onHistoryPush: (tag) => pushUiHistory(tag),
            onHistoryPop: (n) => popUiHistory(n),
            onClose: () => {
                syncBackSentinel();
                if (state.active && state.heroPool[state.heroIndex]) {
                    scheduleHeroTrailer(state.heroPool[state.heroIndex], false);
                    if (document.getElementById('sui-hero')) scheduleHeroAutoScroll();
                }
            }
        }, 'guide');
    }

    function wireNavbarEvents() {
        document.getElementById('sui-brand-btn')?.addEventListener('click', () => switchSection('home'));
        document.querySelectorAll('#sui-navbar [data-section]').forEach(btn => {
            btn.addEventListener('click', () => switchSection(btn.dataset.section));
        });

        document.getElementById('sui-open-livetv')?.addEventListener('click', openLiveTvOverlay);

        // Navbar dropdowns (categories, notifications, profile): opening one closes the other two
        const toggleDropdown = (wrapId) => (e) => {
            e.stopPropagation();
            ['sui-cat-wrap', 'sui-notif-wrap', 'sui-profile-wrap'].forEach(id => {
                if (id !== wrapId) document.getElementById(id)?.classList.remove('open');
            });
            document.getElementById(wrapId).classList.toggle('open');
        };

        // Categories dropdown (Desktop)
        document.getElementById('sui-cat-btn')?.addEventListener('click', toggleDropdown('sui-cat-wrap'));

        document.querySelectorAll('[data-pick-cat]').forEach(btn => {
            btn.addEventListener('click', () => {
                selectGenreFromMenu(btn.dataset.pickCat);
                trimUiHistory();
                document.getElementById('sui-cat-wrap')?.classList.remove('open');
                refreshHeroPool();
                renderNavbar();
                renderMainContent();
            });
        });

        // Search
        const searchWrap = document.getElementById('sui-search-wrap');
        const searchToggle = document.getElementById('sui-search-toggle');
        const searchInput = document.getElementById('sui-search-input');
        const searchClear = document.getElementById('sui-search-clear');

        searchToggle?.addEventListener('click', () => {
            if (!searchWrap.classList.contains('open')) {
                searchWrap.classList.add('open');
                if (state.section !== 'search') {
                    const root = rememberPreSearchState();
                    pushSearchHistory();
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
                    if (state.searchEntryDepth) popUiHistory(1);
                    state.searchEntryDepth = 0;
                }
            }
        });

        searchInput?.addEventListener('input', () => {
            const q = searchInput.value;
            state.searchQuery = q;
            searchWrap.classList.toggle('has-query', q.length > 0);
            state.searchToken++;
            clearTimeout(state.searchDebounceTimer);
            state.searchDebounceTimer = setTimeout(() => {
                state.searchDebounceTimer = null;
                runSearch(q);
            }, 220);
        });

        searchClear?.addEventListener('click', clearSearch);

        document.getElementById('sui-notif-btn')?.addEventListener('click', toggleDropdown('sui-notif-wrap'));
        document.getElementById('sui-profile-btn')?.addEventListener('click', toggleDropdown('sui-profile-wrap'));

        document.querySelectorAll('#sui-notif-menu [data-open-modal]').forEach(el => {
            el.addEventListener('click', () => {
                document.getElementById('sui-notif-wrap')?.classList.remove('open');
                openModal(el.dataset.openModal);
            });
        });

        document.querySelectorAll('[data-menu-action]').forEach(btn => {
            btn.addEventListener('click', () => {
                const action = btn.dataset.menuAction;
                document.getElementById('sui-profile-wrap')?.classList.remove('open');
                if (action === 'mylist') {
                    switchSection('mylist');
                } else if (action === 'dashboard') {
                    document.body.classList.remove('sui-from-shell');
                    navigateNative('/dashboard');
                } else if (action === 'preferences') {
                    document.body.classList.remove('sui-from-shell');
                    navigateNative('/mypreferencesmenu');
                } else if (action === 'classic') {
                    document.body.classList.remove('sui-from-shell');
                    setClassicModePreferred(true);
                    deactivateShellForNativeNavigation();
                    const ret = document.getElementById('sui-classic-return-btn');
                    if (ret) ret.style.display = 'inline-flex';
                } else if (action === 'signout') {
                    signOut();
                }
            });
        });
    }

    // Forget the search text and results, and any answer that is still on its way
    function resetSearch() {
        clearTimeout(state.searchDebounceTimer);
        state.searchDebounceTimer = null;
        state.searchToken++;
        state.searchQuery = '';
        state.searchResults = [];
        state.searchResultsFor = '';
        state.searchFailed = false;
        state.searchTypeFilter = 'all';
        state.searchEntryDepth = 0;
    }

    function pushSearchHistory() {
        if (state.searchEntryDepth) return;
        pushUiHistory('search');
        state.searchEntryDepth = state.uiHistoryDepth;
    }

    // Home needs no history entry and every other page or genre one, so that Back leads Home in a single step. Drops the
    // entries of places that were left by a click.
    function trimUiHistory() {
        const needed = state.section === 'home' && !state.selectedGenre ? 0 : 1;
        if (state.uiHistoryDepth > needed) popUiHistory(state.uiHistoryDepth - needed);
    }

    // Genre picked in the navbar menu or the mobile category sheet; pages without genre rows fall back to Home
    function selectGenreFromMenu(genre) {
        resetSearch();
        state.selectedGenre = genre;
        if (state.section === 'search' || state.section === 'mylist' || state.section === 'new') {
            state.section = 'home';
        }
    }

    // Remember the tab, genre and scroll position search was opened from (state.section is never empty)
    function rememberPreSearchState() {
        state.preSearchSection = state.section;
        state.preSearchGenre = state.selectedGenre || '';
        const root = document.getElementById('sui-root');
        if (root) state.tabScrollTop[state.section] = root.scrollTop;
        return root;
    }

    function switchSection(section, options = {}) {
        const fromHistoryPop = !!options.fromHistoryPop;
        const preserveGenre = !!options.preserveGenre;
        const root = document.getElementById('sui-root');
        const wasSearch = state.section === 'search' || !!state.searchQuery;
        const hadGenre = !!state.selectedGenre && !preserveGenre;

        // Always close the search bar UI cleanly (callers never switch to 'search' through here)
        resetSearch();
        const searchWrap = document.getElementById('sui-search-wrap');
        const searchInput = document.getElementById('sui-search-input');
        if (searchWrap) searchWrap.classList.remove('open', 'has-query');
        if (searchInput) searchInput.value = '';

        // Clicking the ALREADY-ACTIVE tab again (e.g. tapping Home while on Home, with no search/genre filter)
        // smoothly scrolls back to the top instead of resetting mid-scroll!
        if (section === state.section && !wasSearch && !hadGenre) {
            if (!fromHistoryPop) trimUiHistory();
            state.tabScrollTop[section] = 0;
            if (root) root.scrollTo({ top: 0, behavior: 'smooth' });
            return;
        }

        // Save current tab's scroll position so returning restores right where you left off!
        if (root && state.section && state.section !== 'search') {
            state.tabScrollTop[state.section] = root.scrollTop;
        }

        if ((section === 'home' && !preserveGenre) || options.clearGenre) state.selectedGenre = '';
        state.section = section;
        if (!fromHistoryPop) {
            // A lightweight history entry when leaving Home so phone Back returns to Home instead of exiting Jellyfin!
            if (section !== 'home' && state.uiHistoryDepth === 0) pushUiHistory(`section:${section}`);
            else if (options.historyDepth === undefined) trimUiHistory();
            else if (state.uiHistoryDepth > options.historyDepth) popUiHistory(state.uiHistoryDepth - options.historyDepth);
        }
        refreshHeroPool();
        clearHeroTrailer();
        clearTimeout(state.heroAutoTimer);
        hideHoverPortal(true);
        renderNavbar();
        renderMainContent({ animate: true });
        syncBackSentinel();

        // Restore saved scroll offset for this tab (or 0 if never visited / coming from genre filter)
        const targetScroll = hadGenre ? 0 : (state.tabScrollTop[section] || 0);
        if (root) {
            requestAnimationFrame(() => {
                root.scrollTop = targetScroll;
            });
        }
    }

    async function runSearch(query) {
        const trimmed = (query || '').trim();
        const token = ++state.searchToken;
        if (!trimmed) {
            if (state.section === 'search') {
                if (isMobileViewport()) {
                    resetSearch();
                    renderMainContent();
                } else {
                    clearSearch();
                }
            }
            return;
        }
        const enteredSearchNow = state.section !== 'search';
        if (enteredSearchNow) {
            rememberPreSearchState();
            pushSearchHistory();
        }
        state.section = 'search';
        clearHeroTrailer();
        clearTimeout(state.heroAutoTimer);
        const uid = getUserId();
        let found = [];
        let failed = false;
        try {
            const res = await apiFetch(`/Users/${uid}/Items?Recursive=true&IncludeItemTypes=Movie,Series&SearchTerm=${encodeURIComponent(trimmed)}&Fields=${LIST_ITEM_FIELDS}&Limit=60`);
            found = (res && res.Items) ? res.Items : [];
        } catch (err) {
            console.warn('[StreamUI] Search request failed:', err);
            failed = true;
        }
        if (token !== state.searchToken) return;

        found = found.map(it => state.itemMap.get(it.Id) || registerItem(it));
        const lower = trimmed.toLowerCase();
        const seen = new Set(found.map(i => i.Id));
        state.items.forEach(item => {
            if (seen.has(item.Id)) return;
            if ((item.Name || '').toLowerCase().includes(lower)
                || (item.Genres || []).some(g => g.toLowerCase().includes(lower))
                || (item.Tags || []).some(t => t.toLowerCase().includes(lower))
                || (item.Studios || []).some(s => (s.Name || '').toLowerCase().includes(lower))) {
                found.push(item);
            }
        });
        state.searchResults = found;
        state.searchResultsFor = trimmed;
        state.searchFailed = failed;
        renderMobileChrome();
        renderMainContent({ animate: enteredSearchNow });
    }

    function clearSearch() {
        const restoreGenre = state.preSearchGenre || '';
        const historyDepth = state.searchEntryDepth ? state.searchEntryDepth - 1 : undefined;
        state.selectedGenre = restoreGenre;
        switchSection(state.preSearchSection, { preserveGenre: !!restoreGenre, historyDepth });
    }

    function openCategorySheet() {
        const sheet = document.getElementById('sui-category-sheet');
        if (!sheet) return;
        const cats = getAvailableCategoryNames();
        sheet.innerHTML = `
            <div class="sui-cat-type-bar">
                <button class="sui-cat-type-pill ${state.section === 'home' && !state.selectedGenre ? 'active' : ''}" data-cat-section="home" type="button">All</button>
                <button class="sui-cat-type-pill ${state.section === 'shows' ? 'active' : ''}" data-cat-section="shows" type="button">TV Shows</button>
                <button class="sui-cat-type-pill ${state.section === 'movies' ? 'active' : ''}" data-cat-section="movies" type="button">Movies</button>
            </div>
            <div class="sui-cat-list">
                <button class="sui-cat-item ${!state.selectedGenre && state.section === 'home' ? 'active' : ''}" data-cat="">All Genres</button>
                ${cats.map(g => `<button class="sui-cat-item ${state.selectedGenre === g ? 'active' : ''}" data-cat="${esc(g)}">${esc(g)}</button>`).join('')}
            </div>
            <button class="sui-cat-close" id="sui-cat-close" aria-label="Close categories">&times;</button>
        `;
        sheet.classList.add('mounted');
        requestAnimationFrame(() => {
            if (sheet.classList.contains('mounted')) sheet.classList.add('open');
        });
        pushUiHistory('cats');
        sheet.querySelectorAll('[data-cat-section]').forEach(btn => {
            btn.addEventListener('click', () => {
                const target = btn.dataset.catSection;
                closeCategorySheet(true);
                switchSection(target, { clearGenre: true });
            });
        });
        sheet.querySelectorAll('[data-cat]').forEach(btn => {
            btn.addEventListener('click', () => {
                selectGenreFromMenu(btn.dataset.cat);
                // Reuse the open 'cats' history entry if a genre filter is selected, or pop it if clearing to All Genres
                closeCategorySheet(true);
                trimUiHistory();
                refreshHeroPool(true);
                renderNavbar();
                renderMainContent({ animate: true });
                const root = document.getElementById('sui-root');
                if (root) root.scrollTop = 0;
            });
        });
        document.getElementById('sui-cat-close')?.addEventListener('click', () => closeCategorySheet(false));
    }

    function closeCategorySheet(fromHistoryPop = false) {
        const sheet = document.getElementById('sui-category-sheet');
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
    const LIBRARY_LOADING_HTML = `
        <div class="sui-spinner"></div>
        <div style="color:#b3b3b3;font-size:15px;">Loading your library...</div>
    `;

    // Takes the hero's place until the catalog is there, and its height, so that the rows below stay where they are
    function renderHeroPlaceholder() {
        const centered = 'flex-direction:column;align-items:center;justify-content:center;gap:16px;';
        if (!isMobileViewport()) {
            return `<section class="sui-hero" style="${centered}background:none;animation:none;">${LIBRARY_LOADING_HTML}</section>`;
        }
        return `
            <section class="sui-hero" style="animation:none;">
                <div class="sui-hero-mobile-card" style="${centered}">${LIBRARY_LOADING_HTML}</div>
                <div class="sui-hero-mobile-dots" style="visibility:hidden;"><span class="sui-hero-mobile-dot"></span></div>
            </section>
        `;
    }

    // Shown in place of every page while there are no titles: still loading, failed, or really empty
    function renderNoLibrary(main) {
        if (state.libraryState === 'loading' || state.libraryState === 'partial') {
            main.innerHTML = `<div class="sui-loading-screen">${LIBRARY_LOADING_HTML}</div>`;
            return;
        }
        const failed = state.libraryState === 'failed';
        main.innerHTML = `
            <div class="sui-loading-screen">
                <div class="sui-empty-state" role="${failed ? 'alert' : 'status'}">
                    <h3>${failed ? 'Your library couldn\'t be loaded' : 'There is nothing to watch yet'}</h3>
                    <p>${failed
                        ? 'The server didn\'t answer as expected. Check that it is running and that you are connected to it.'
                        : 'No movies or TV shows were found in the libraries this account can use.'}</p>
                    <button class="sui-btn sui-btn-info" id="sui-library-retry" type="button">${failed ? 'Try again' : 'Check again'}</button>
                </div>
            </div>
        `;
        document.getElementById('sui-library-retry').addEventListener('click', loadAndRenderLibrary);
    }

    function renderMainContent(options = {}) {
        const main = document.getElementById('sui-main');
        if (!main) return;
        stopGridObserver();
        const animate = !!options.animate;
        const triggerEnterAnim = () => {
            if (!animate) return;
            main.classList.remove('sui-view-enter');
            void main.offsetWidth;
            main.classList.add('sui-view-enter');
        };

        // Search results come from the server, so they can be shown without the library, and so can a part of Home
        const showsWithoutLibrary = (state.section === 'search' && state.searchResultsFor)
            || (state.section === 'home' && state.libraryState === 'partial');
        if (!state.items.length && !showsWithoutLibrary) {
            renderNoLibrary(main);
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
            <div class="sui-subpage-header">
                <div class="sui-subpage-left">
                    <h1 class="sui-subpage-title">${state.section === 'movies' ? 'Movies' : 'TV Shows'}</h1>
                    <select class="sui-genre-select" id="sui-genre-select" aria-label="Filter by genre">
                        <option value="">Genres</option>
                        ${getAvailableCategoryNames().map(g => `<option value="${esc(g)}" ${state.selectedGenre === g ? 'selected' : ''}>${esc(g)}</option>`).join('')}
                    </select>
                </div>
            </div>
        ` : '';

        main.innerHTML = `
            ${heroItem ? renderHeroSection(heroItem) : renderHeroPlaceholder()}
            <div class="sui-rows-container">
                ${subpageControls}
                ${rowsHtml}
            </div>
        `;

        wireHeroEvents(heroItem);
        wireRowEvents(main);
        triggerEnterAnim();

        if (state.selectedGenre) wireGrid(main, getFilteredCatalog());

        document.getElementById('sui-genre-select')?.addEventListener('change', (e) => {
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
                parts.push(`<span class="sui-match">${match}% Match</span>`);
            }
        }
        const yearStr = formatYearMeta(item);
        if (yearStr) {
            parts.push(`<span>${esc(yearStr)}</span>`);
        }
        if (item.OfficialRating) {
            parts.push(`<span class="sui-badge">${esc(item.OfficialRating)}</span>`);
        }
        const dur = formatDurationMeta(item, { detailed: !compact });
        if (dur) {
            parts.push(`<span>${esc(dur)}</span>`);
        }
        const qualityBadges = getQualityBadges(item);
        if (qualityBadges.length) {
            const toShow = compact ? qualityBadges.slice(0, 1) : qualityBadges;
            toShow.forEach(b => parts.push(`<span class="sui-badge sui-badge-hd">${esc(b)}</span>`));
        }
        if (state.config.showRatings && typeof item.CommunityRating === 'number' && item.CommunityRating > 0) {
            parts.push(`<span class="sui-rating-star">&#9733; ${item.CommunityRating.toFixed(1)}</span>`);
        }
        if (state.config.showRatings && typeof item.CriticRating === 'number' && item.CriticRating > 0) {
            parts.push(`<span class="sui-rating-critic">${Math.round(item.CriticRating)}%</span>`);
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
        const genresLine = (item.Genres || []).slice(0, 3).map(esc).join(' &bull; ');
        // Shared by the mobile and desktop layouts
        const logoOrTitleHtml = logo
            ? `<img class="sui-hero-logo" src="${esc(logo)}" alt="${esc(item.Name)}">`
            : `<h1 class="sui-hero-title">${esc(item.Name)}</h1>`;
        const playBtnHtml = `<button class="sui-btn sui-btn-play" id="sui-hero-play" type="button">${playLabelHtml(cta.label)}</button>`;

        if (isMobileViewport()) {
            return `
                <section class="sui-hero" id="sui-hero">
                    <div class="sui-hero-mobile-glow" style="background-image:${cssUrl(poster || backdrop)}"></div>
                    <div class="sui-hero-mobile-card">
                        <div class="sui-hero-media">
                            <img class="sui-hero-backdrop" src="${esc(poster || backdrop)}" alt="${esc(item.Name)}">
                            <div class="sui-hero-trailer-layer"></div>
                            <div class="sui-hero-vignette-bottom"></div>
                        </div>
                        <button class="sui-hero-mobile-trailer-btn" id="sui-mobile-trailer-btn" type="button">
                            ${ICONS.film} <span>Preview Trailer</span>
                        </button>
                        <div class="sui-hero-content">
                            <div class="sui-hero-info">
                                ${logoOrTitleHtml}
                                <div class="sui-meta-row">${renderMetaPillsHtml(item, { compact: true })}</div>
                                ${genresLine ? `<div class="sui-hero-mobile-genres">${genresLine}</div>` : ''}
                                <div class="sui-hero-actions">
                                    ${playBtnHtml}
                                    <button class="sui-btn sui-btn-info ${isFav ? 'active' : ''}" id="sui-hero-list" data-sui-fav-btn="${esc(item.Id)}" data-sui-fav-variant="pill" type="button">${isFav ? ICONS.check : ICONS.plus} <span>My List</span></button>
                                </div>
                            </div>
                        </div>
                    </div>
                    ${state.heroPool.length > 1 ? `
                        <div class="sui-hero-mobile-dots" aria-label="Featured spotlight slides">
                            ${state.heroPool.map((h, idx) => `<button class="sui-hero-mobile-dot ${idx === state.heroIndex ? 'active' : ''}" data-hero-idx="${idx}" aria-label="Featured ${idx + 1}" type="button"></button>`).join('')}
                        </div>
                    ` : ''}
                </section>
            `;
        }

        return `
            <section class="sui-hero" id="sui-hero">
                <div class="sui-hero-media">
                    <img class="sui-hero-backdrop" src="${esc(backdrop || poster)}" alt="${esc(item.Name)}">
                    <div class="sui-hero-trailer-layer"></div>
                    <div class="sui-hero-vignette-left"></div>
                    <div class="sui-hero-vignette-bottom"></div>
                </div>

                ${state.heroPool.length > 1 ? `
                    <button class="sui-hero-nav-btn prev" id="sui-hero-prev" aria-label="Previous featured title">${ICONS.chevronLeft}</button>
                    <button class="sui-hero-nav-btn next" id="sui-hero-next" aria-label="Next featured title">${ICONS.chevronRight}</button>
                    <div class="sui-hero-dots">
                        ${state.heroPool.map((h, idx) => `<button class="sui-hero-dot ${idx === state.heroIndex ? 'active' : ''}" data-hero-idx="${idx}" aria-label="Featured ${idx + 1}"></button>`).join('')}
                    </div>
                ` : ''}

                <div class="sui-hero-content">
                    <div class="sui-hero-info">
                        <div class="sui-hero-kicker">
                            ${brandRibbonSvg(20)}
                            <span>${kickerText}</span>
                        </div>
                        <div class="sui-hero-logo-wrap">
                            ${logoOrTitleHtml}
                        </div>
                        <div class="sui-hero-collapsible">
                            <div class="sui-meta-row">${renderMetaPillsHtml(item)}</div>
                            ${item.Overview ? `<p class="sui-hero-overview">${esc(item.Overview)}</p>` : ''}
                        </div>
                        <div class="sui-hero-actions">
                            ${playBtnHtml}
                            <button class="sui-btn sui-btn-info" id="sui-hero-info" type="button">${ICONS.info} <span>More Info</span></button>
                            <button class="sui-btn-circle sui-tooltip-btn ${isFav ? 'active' : ''}" id="sui-hero-list" data-sui-fav-btn="${esc(item.Id)}" data-tooltip="${isFav ? 'Remove from My List' : 'Add to My List'}" aria-label="${isFav ? 'Remove from My List' : 'Add to My List'}" type="button">
                                ${isFav ? ICONS.check : ICONS.plus}
                            </button>
                        </div>
                    </div>

                    <div class="sui-hero-right">
                        <span class="sui-hero-trailer-status" id="sui-hero-trailer-badge" style="display:none;"></span>
                        ${state.config.enableHeroTrailers ? `
                            <button class="sui-btn-circle sui-tooltip-btn" id="sui-hero-replay" data-tooltip="Replay trailer" aria-label="Replay trailer" type="button">${ICONS.replay}</button>
                            <button class="sui-btn-circle sui-tooltip-btn" id="sui-hero-mute" data-tooltip="Toggle sound" aria-label="Toggle trailer sound" type="button">${state.heroMuted ? ICONS.volumeOff : ICONS.volumeOn}</button>
                        ` : ''}
                        ${item.OfficialRating ? `<div class="sui-maturity-flag">${esc(item.OfficialRating)}</div>` : ''}
                    </div>
                </div>
            </section>
        `;
    }

    function wireHeroEvents(item) {
        if (!item) return;

        document.getElementById('sui-hero-play')?.addEventListener('click', (e) => {
            e.stopPropagation();
            const cta = getPlayCtaInfo(item);
            playItem(cta.targetItem, { resume: cta.resume });
        });

        document.getElementById('sui-hero-info')?.addEventListener('click', (e) => {
            e.stopPropagation();
            openModal(item.Id);
        });

        document.getElementById('sui-hero-list')?.addEventListener('click', (e) => {
            e.stopPropagation();
            toggleMyList(item.Id, e.currentTarget);
        });

        document.getElementById('sui-mobile-trailer-btn')?.addEventListener('click', (e) => {
            e.stopPropagation();
            openModal(item.Id, { playTrailer: true });
        });

        let heroSwiped = false;
        const mobileCard = document.querySelector('.sui-hero-mobile-card');
        mobileCard?.addEventListener('click', (e) => {
            if (heroSwiped) {
                heroSwiped = false;
                e.preventDefault();
                return;
            }
            openModal(item.Id);
        });

        document.getElementById('sui-hero-mute')?.addEventListener('click', () => {
            toggleTrailerMute('heroMuted', 'sui-hero-mute', document.querySelector('.sui-hero-trailer-layer'));
        });

        document.getElementById('sui-hero-replay')?.addEventListener('click', async () => {
            const trailers = await fetchTrailers(item.Id);
            if (!trailers.length) {
                showToast('No trailer available for this title');
                return;
            }
            scheduleHeroTrailer(item, true);
        });

        document.getElementById('sui-hero-prev')?.addEventListener('click', () => {
            state.heroIndex = (state.heroIndex - 1 + state.heroPool.length) % state.heroPool.length;
            swapHeroOnly();
        });

        document.getElementById('sui-hero-next')?.addEventListener('click', () => {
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

        state.heroTouching = false;

        // Smooth touch swipe left/right across all 6 featured headline titles on mobile!
        if (mobileCard && state.heroPool.length > 1) {
            let startX = null;
            let startY = null;
            mobileCard.addEventListener('touchstart', (e) => {
                if (e.touches.length === 1) {
                    startX = e.touches[0].clientX;
                    startY = e.touches[0].clientY;
                    state.heroTouching = true;
                }
            }, { passive: true });
            mobileCard.addEventListener('touchcancel', () => { state.heroTouching = false; }, { passive: true });
            mobileCard.addEventListener('touchend', (e) => {
                state.heroTouching = false;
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

        scheduleHeroAutoScroll();
    }

    // Replaces only the hero with state.heroPool[state.heroIndex] (prev/next, dots, swipe and auto-advance)
    function swapHeroOnly() {
        clearHeroTrailer();
        clearTimeout(state.heroAutoTimer);
        const nextHero = state.heroPool[state.heroIndex];
        const currentHeroEl = document.getElementById('sui-hero');
        if (!nextHero || !currentHeroEl) {
            renderMainContent();
            return;
        }
        // Someone stepping through the titles with the keyboard stays on the button they are using
        const focused = currentHeroEl.contains(document.activeElement) ? document.activeElement : null;
        const replacement = htmlToElement(renderHeroSection(nextHero));
        currentHeroEl.replaceWith(replacement);
        wireHeroEvents(nextHero);
        if (focused) {
            const same = focused.dataset.heroIdx !== undefined ? `[data-hero-idx="${state.heroIndex}"]` : (focused.id ? `#${focused.id}` : '');
            if (same) replacement.querySelector(same)?.focus({ preventScroll: true });
        }
        scheduleHeroTrailer(nextHero, false);
    }

    // How long one title stays in the hero
    const HERO_INTERVAL_MS = 8000;       // without a trailer
    const HERO_TRAILER_MAX_MS = 60000;   // with one: until it is over, but not longer than this
    const HERO_TRAILER_START_MS = 8000;  // a trailer that isn't playing by then counts as none

    function scheduleHeroAutoScroll() {
        armHeroAdvance(HERO_INTERVAL_MS);
    }

    // A hidden tab has no timer; becoming visible again starts it
    function armHeroAdvance(ms) {
        clearTimeout(state.heroAutoTimer);
        if (state.heroPool.length <= 1 || document.hidden) return;
        state.heroAutoTimer = setTimeout(advanceHero, ms);
    }

    // Shows the next title, or looks again later while something speaks against it
    function advanceHero() {
        const hero = document.getElementById('sui-hero');
        // The hero is gone (another page is shown): stop; the next render that shows a hero restarts the timer
        if (!hero) return;
        if (state.heroTrailer === 'waiting') {
            armHeroAdvance(1000);
        } else if (isHeroHeld(hero)) {
            armHeroAdvance(HERO_INTERVAL_MS);
        } else if (state.heroPool.length > 1) {
            state.heroIndex = (state.heroIndex + 1) % state.heroPool.length;
            swapHeroOnly();
        }
    }

    // Keyboard focus somewhere inside. A mouse click leaves focus behind as well, but nobody is using that.
    function hasVisibleFocus(el) {
        if (!el.contains(document.activeElement)) return false;
        try {
            return document.activeElement.matches(':focus-visible');
        } catch {
            return true; // browsers that don't know :focus-visible
        }
    }

    // True while the hero can't be seen or somebody is using it
    function isHeroHeld(hero) {
        const root = document.getElementById('sui-root');
        // After a tap, touch screens keep reporting the last touched element as hovered
        const hovered = state.lastPointerType !== 'touch' && hero.matches(':hover');
        return !state.active
            || document.hidden
            || hovered
            || state.heroTouching
            || hasVisibleFocus(hero)
            || !!state.modalItem
            || !!state.exploreState
            || document.body.classList.contains('sui-sat-open')
            || (root && root.scrollTop > 320);
    }

    // ----------------------------------------------------------------------
    // Curated Rows & Real U.S. Top 10 Builder
    // ----------------------------------------------------------------------
    // The chart entries this library has, in chart order. Empty when the admin turned the rows off or the server has no
    // chart: a row named "Top 10 in the U.S. Today" is only shown for a real one.
    function resolveTop10List(kind) {
        const entries = state.config.showTop10Row && state.top10 && Array.isArray(state.top10[kind]) ? state.top10[kind] : [];
        const resolved = [];
        entries.forEach(entry => {
            const it = state.itemMap.get(entry.itemId);
            if (it) {
                resolved.push(Object.assign({}, it, {
                    _usChartRank: entry.usChartRank,
                    _isTop10Fallback: !!entry.isFallback
                }));
            }
        });
        return resolved.slice(0, 10);
    }

    function hashDiscovery(str, seed) {
        let h = (seed ^ 0x811c9dc5) >>> 0;
        for (let i = 0; i < str.length; i++) {
            h ^= str.charCodeAt(i);
            h = Math.imul(h, 16777619) >>> 0;
        }
        return (h >>> 0) / 4294967296;
    }

    function pickDiscoveryCarousel(matches, rowId, usedIds, limit, balanceTypes) {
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
                const startWithMovie = hashDiscovery(`mix:${rowId}`, state.discoverySeed) < 0.5;
                picked = interleaveByType(movies, shows, limit, startWithMovie);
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
        if (!state.selectedGenre && catalog.length >= 3) {
            const top10Kind = state.section === 'movies' ? 'movies' : (state.section === 'shows' ? 'shows' : 'all');
            const top10 = resolveTop10List(top10Kind);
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
                : catalog.slice().sort(byDateCreatedDesc);
            const recent = recentSource
                .filter(i => state.section === 'home'
                    || (state.section === 'movies' && i.Type === 'Movie')
                    || (state.section === 'shows' && i.Type === 'Series'))
                .sort(byDateCreatedDesc)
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
                <section class="sui-row">
                    <div class="sui-row-header">
                        <h2 class="sui-row-title">${esc(state.selectedGenre)} <span class="sui-row-count">${catalog.length} titles</span></h2>
                    </div>
                    ${gridHtml(catalog, `genre:${state.selectedGenre}`)}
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
                .sort(byRatingDesc);
            if (matches.length >= 2) {
                const carouselItems = pickDiscoveryCarousel(
                    matches,
                    cat.id,
                    usedCarouselIds,
                    30,
                    balanceHome && cat.id !== 'binge-tv'
                );
                rows.push(renderRowHtml(cat.title, matches, { carouselItems }));
            }
        });

        // 8. Hidden Gems You Haven't Watched (fresh unwatched picks that haven't appeared in any row above)
        const hiddenGemsPool = catalog
            .filter(i => !(i.UserData && i.UserData.Played) && (i.CommunityRating || 0) >= 6.8)
            .sort(byRatingDesc);
        if (hiddenGemsPool.length >= 4) {
            const gemPicks = pickDiscoveryCarousel(hiddenGemsPool, 'hidden-gems', usedCarouselIds, 30, balanceHome);
            if (gemPicks.length >= 3) {
                rows.push(renderRowHtml('Hidden Gems to Discover', hiddenGemsPool, { carouselItems: gemPicks }));
            }
        }

        // 9. Critically Acclaimed (deduped against rows above so it surfaces fresh acclaimed titles!)
        const acclaimed = catalog
            .filter(i => (i.CommunityRating || 0) >= 8.0)
            .sort(byRatingDesc);
        if (acclaimed.length >= 3) {
            const acclaimedPicks = pickDiscoveryCarousel(acclaimed, 'critically-acclaimed', usedCarouselIds, 30, balanceHome);
            rows.push(renderRowHtml('Critically Acclaimed', acclaimed, { carouselItems: acclaimedPicks }));
        }

        // 10. Browse All in Movies / TV Shows tab so 100% of library is reachable in 1 click!
        if (state.section === 'movies' || state.section === 'shows') {
            const sortedAll = catalog.slice().sort(byNameAsc);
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
            <button class="sui-card sui-card-see-all ${isMobileViewport() ? 'sui-card-poster-mobile' : ''}" data-explore-row="${rowKey}" type="button">
                <div class="sui-see-all-inner">
                    <span class="sui-see-all-icon">&rsaquo;</span>
                    <span class="sui-see-all-label">Explore All</span>
                    <span class="sui-see-all-count">${items.length} titles</span>
                </div>
            </button>
        ` : '';

        return `
            <section class="sui-row" ${options.isMyListRow ? 'data-mylist-row="1"' : ''} ${options.isTop10Row ? 'data-top10-row="1"' : ''} ${options.variant === 'continue' ? 'data-cw-row="1"' : ''}>
                <div class="sui-row-header">
                    ${explorable
                        ? `<button class="sui-row-title-btn" data-explore-row="${rowKey}" type="button">
                               <h2 class="sui-row-title">${esc(title)}</h2>
                               <span class="sui-explore-all">Explore All (${items.length})</span>
                               <span class="sui-explore-chevron">&rsaquo;</span>
                           </button>`
                        : `<h2 class="sui-row-title">${esc(title)}</h2>`}
                    ${pageCount > 1 ? `
                        <div class="sui-row-pager" aria-hidden="true">
                            ${Array.from({ length: pageCount }, (_, i) => `<span class="sui-row-pager-dash ${i === 0 ? 'active' : ''}"></span>`).join('')}
                        </div>
                    ` : ''}
                </div>
                <div class="sui-carousel-wrap">
                    <button class="sui-paddle left" type="button" aria-label="Scroll left">${ICONS.chevronLeft}</button>
                    <div class="sui-carousel-track">${cardsHtml}${seeAllCardHtml}</div>
                    <button class="sui-paddle right" type="button" aria-label="Scroll right">${ICONS.chevronRight}</button>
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
            <article class="sui-card ${mobile ? 'sui-card-poster-mobile' : ''} ${options.badgeRecent ? 'has-recent-badge' : ''}" data-item-id="${esc(item.Id)}" tabindex="0" role="button" aria-label="${esc(item.Name)}">
                <div class="sui-card-thumb-wrap">
                    <img class="sui-card-img" src="${esc(thumb)}" alt="${esc(item.Name)}" loading="lazy">
                    <div class="sui-card-gradient"></div>
                    <span class="sui-card-ribbon">${brandRibbonSvg(18)}</span>
                    ${options.badgeRecent ? `<span class="sui-card-recent-badge">Recently Added</span>` : ''}
                    ${(!mobile && !hasTitledThumb) ? (logo
                        ? `<img class="sui-card-overlay-logo" src="${esc(logo)}" alt="${esc(item.Name)}" loading="lazy">`
                        : `<div class="sui-card-overlay-title">${esc(item.Name)}</div>`) : ''}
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
        const code = isEp ? esc(epCode(item)) : '';
        const sub = isEp
            ? (isUpNext ? `${code} &bull; ${esc(item.Name)}` : `${code} &bull; ${getRemainingLabel(item)}`)
            : getRemainingLabel(item);
        const infoTargetId = (isEp && item.SeriesId) ? item.SeriesId : item.Id;

        return `
            <article class="sui-card sui-cw-card" data-item-id="${esc(item.Id)}" data-info-id="${esc(infoTargetId)}" data-resume-card="1" tabindex="0" role="button" aria-label="${esc(title)}">
                <div class="sui-card-thumb-wrap">
                    <img class="sui-card-img" src="${esc(thumb)}" alt="${esc(title)}" loading="lazy">
                    <div class="sui-card-gradient"></div>
                    ${isUpNext ? `<span class="sui-cw-upnext-pill">Up Next</span>` : ''}
                    <button class="sui-cw-play-badge" data-cw-play="${esc(item.Id)}" type="button" aria-label="${isUpNext ? 'Play next' : 'Resume'} ${esc(title)}">${ICONS.play}</button>
                    <div class="sui-card-overlay-title">${esc(title)}</div>
                </div>
                ${!isUpNext ? `<div class="sui-cw-progress-bar-outer"><div class="sui-progress-fill" style="width:${pct}%"></div></div>` : `<div style="height:10px;"></div>`}
                <div class="sui-cw-footer">
                    <span class="sui-cw-meta">${sub}</span>
                    ${isMobileViewport() ? `
                        <span class="sui-cw-mini-actions">
                            <button class="sui-cw-mini-btn" data-cw-remove="${esc(item.Id)}" aria-label="Remove from Continue Watching" title="Remove from Continue Watching" type="button">${ICONS.closeSmall}</button>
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
            <article class="sui-top10-card" data-item-id="${esc(item.Id)}" tabindex="0" role="button" aria-label="Number ${rank}: ${esc(item.Name)}${esc(usRankTag)}" title="#${rank}: ${esc(item.Name)}${esc(usRankTag)}">
                <svg class="sui-top10-rank-svg" viewBox="0 0 110 190" aria-hidden="true">
                    <text x="${xPos}" y="168" font-family="Impact, 'Arial Black', sans-serif" font-weight="900" font-size="${fontSize}" fill="#050505" stroke="#595959" stroke-width="4.5" letter-spacing="-8">${rank}</text>
                </svg>
                <div class="sui-top10-poster-wrap">
                    <img class="sui-top10-poster" src="${esc(poster)}" alt="${esc(item.Name)}" loading="lazy">
                </div>
            </article>
        `;
    }

    function renderMyListPage(main) {
        const favs = state.items.filter(i => state.favoriteIds.has(i.Id));
        main.innerHTML = `
            <div class="sui-rows-container no-hero">
                <div class="sui-subpage-header">
                    <h1 class="sui-subpage-title">My List</h1>
                </div>
                ${favs.length
                    ? gridHtml(favs, 'mylist')
                    : `<div class="sui-empty-state"><h3>Your list is empty</h3><p>Click the + icon on any movie or TV show to save it here.</p></div>`}
            </div>
        `;
        wireRowEvents(main);
        wireGrid(main, favs);
    }

    function renderNewAndPopularPage(main) {
        state.rowRegistry.clear();
        const topMovies = resolveTop10List('movies');
        const topShows = resolveTop10List('shows');
        const newest = state.items.slice().sort(byYearDesc).slice(0, 24);

        main.innerHTML = `
            <div class="sui-rows-container no-hero">
                <div class="sui-subpage-header">
                    <h1 class="sui-subpage-title">New &amp; Popular</h1>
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
        const wanted = (state.searchQuery || '').trim();
        const hasQuery = !!wanted;
        if (hasQuery && !state.searchResultsFor) {
            // Rendered before the first answer: don't claim that nothing was found
            main.innerHTML = '<div class="sui-loading-screen"><div class="sui-spinner"></div></div>';
            return;
        }
        const basePool = hasQuery ? state.searchResults : state.items;
        const movieCount = basePool.filter(i => i.Type === 'Movie').length;
        const showCount = basePool.filter(i => i.Type === 'Series').length;
        const filtered = state.searchTypeFilter === 'all'
            ? basePool
            : basePool.filter(i => i.Type === state.searchTypeFilter);
        const visibleList = hasQuery ? filtered : filtered.slice(0, 60);

        main.innerHTML = `
            <div class="sui-rows-container no-hero">
                <div class="sui-subpage-header sui-search-header">
                    <div class="sui-search-title-group">
                        <h1 class="sui-subpage-title">${hasQuery ? `Results for &ldquo;${esc(state.searchResultsFor)}&rdquo;` : 'Browse &amp; Search'}</h1>
                        <span class="sui-row-count">${filtered.length} titles</span>
                    </div>
                    ${renderTypePillsHtml(state.searchTypeFilter, 'data-search-type', { all: basePool.length, movies: movieCount, shows: showCount })}
                </div>
                ${visibleList.length
                    ? gridHtml(visibleList, `search:${state.searchTypeFilter}:${hasQuery ? state.searchResultsFor : ''}`)
                    : hasQuery && state.searchFailed
                    ? `<div class="sui-empty-state"><h3>The search didn't work</h3><p>Check the connection to the server and try again.</p><button class="sui-btn sui-btn-info" id="sui-search-retry" type="button">Try again</button></div>`
                    : `<div class="sui-empty-state"><h3>No matches found</h3><p>Try searching by title, genre (Sci-Fi, Crime), or switching between All, Movies, and TV Shows.</p></div>`}
            </div>
        `;
        main.querySelectorAll('[data-search-type]').forEach(btn => {
            btn.addEventListener('click', () => {
                state.searchTypeFilter = btn.dataset.searchType;
                renderMainContent();
            });
        });
        main.querySelector('#sui-search-retry')?.addEventListener('click', () => runSearch(state.searchQuery));
        wireRowEvents(main);
        wireGrid(main, visibleList);
    }

    // Long grids (a genre, My List, search results) start with one batch and grow while scrolling. key says what the grid
    // shows: coming back to the same one renders as much as before, so the saved scroll position still fits.
    const GRID_BATCH = 80;
    let gridObserver = null;

    function gridHtml(items, key) {
        const before = state.gridShown[state.section];
        const count = before && before.key === key ? before.count : GRID_BATCH;
        state.gridShown[state.section] = { key, count };
        return `<div class="sui-grid">${items.slice(0, count).map(i => renderCardHtml(i)).join('')}</div>${showMoreHtml(items.length - count)}`;
    }

    function showMoreHtml(remaining) {
        return remaining > 0 ? `
            <div class="sui-load-more-wrap">
                <button class="sui-btn sui-btn-info sui-load-more-btn" type="button">Show More (${remaining} more titles)</button>
            </div>
        ` : '';
    }

    // Renders the cards from..to and adds them behind the ones that are there; returns the first new card
    function appendCards(grid, items, from, to, wire) {
        const batch = document.createElement('div');
        batch.innerHTML = items.slice(from, to).map(i => renderCardHtml(i)).join('');
        wire(batch);
        const first = batch.firstElementChild;
        grid.append(...batch.children);
        return first;
    }

    function wireGrid(main, items) {
        const more = main.querySelector('.sui-load-more-wrap');
        if (!more) return;
        const grid = main.querySelector('.sui-grid');
        const button = more.querySelector('button');
        const shown = state.gridShown[state.section];

        const loadMore = () => {
            const hadFocus = document.activeElement === button;
            const from = shown.count;
            shown.count = Math.min(items.length, from + GRID_BATCH);
            const first = appendCards(grid, items, from, shown.count, wireRowEvents);
            if (hadFocus) first?.focus({ preventScroll: true });
            const remaining = items.length - shown.count;
            if (remaining > 0) {
                button.textContent = `Show More (${remaining} more titles)`;
            } else {
                stopGridObserver();
                more.remove();
            }
        };
        button.addEventListener('click', () => {
            button.focus();
            loadMore();
        });

        if (!('IntersectionObserver' in window)) return;
        gridObserver = new IntersectionObserver((entries) => {
            if (!entries.some(e => e.isIntersecting) || !more.isConnected) return;
            loadMore();
            if (gridObserver && more.isConnected) {
                // Observing again reports at once if the end is still in sight
                gridObserver.unobserve(more);
                gridObserver.observe(more);
            }
        }, { root: document.getElementById('sui-root'), rootMargin: '0px 0px 900px 0px' });
        gridObserver.observe(more);
    }

    function stopGridObserver() {
        if (gridObserver) gridObserver.disconnect();
        gridObserver = null;
    }

    // All / Movies / TV Shows filter pills (search page with counts, Explore modal without)
    function renderTypePillsHtml(current, attr, counts) {
        const pill = (value, label, count) =>
            `<button class="sui-type-pill ${current === value ? 'active' : ''}" ${attr}="${value}" type="button">${label}${counts ? ` (${count})` : ''}</button>`;
        return `
            <div class="sui-type-filter-bar">
                ${pill('all', 'All', counts && counts.all)}
                ${pill('Movie', 'Movies', counts && counts.movies)}
                ${pill('Series', 'TV Shows', counts && counts.shows)}
            </div>
        `;
    }

    function wireRowEvents(scope) {
        // Explore All header buttons
        scope.querySelectorAll('[data-explore-row]').forEach(btn => {
            btn.addEventListener('click', () => {
                const entry = state.rowRegistry.get(btn.dataset.exploreRow);
                if (entry) openExploreModal(entry.title, entry.items);
            });
        });

        // Carousel paddle scrolling + live top-right pagination dashes sync
        const rows = scope.matches && scope.matches('.sui-row') ? [scope] : Array.from(scope.querySelectorAll('.sui-row'));
        rows.forEach(row => {
            const track = row.querySelector('.sui-carousel-track');
            const dashes = Array.from(row.querySelectorAll('.sui-row-pager-dash'));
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
            row.querySelector('.sui-paddle.left')?.addEventListener('click', () => {
                track.scrollBy({ left: -Math.max(460, track.clientWidth * 0.85), behavior: 'smooth' });
            });
            row.querySelector('.sui-paddle.right')?.addEventListener('click', () => {
                track.scrollBy({ left: Math.max(460, track.clientWidth * 0.85), behavior: 'smooth' });
            });
        });

        // Card interactions (the pointer type cannot change while this loop runs)
        const desktopPointer = isDesktopPointer();
        scope.querySelectorAll('[data-item-id]').forEach(card => {
            const itemId = card.dataset.itemId;
            const isResume = card.dataset.resumeCard === '1';

            onActivate(card, (e) => {
                const playBtn = e.target.closest('[data-cw-play]');
                if (playBtn) {
                    e.stopPropagation();
                    const cwItem = state.continueItems.find(i => i.Id === playBtn.dataset.cwPlay);
                    if (cwItem) {
                        playItem(cwItem, { resume: isResumable(cwItem) });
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

            if (desktopPointer) {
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
        state.exploreState = { title, items: items.slice(), sortBy: 'suggested', typeFilter: 'all', visibleCount: GRID_BATCH };
        const backdrop = document.getElementById('sui-explore-backdrop');
        renderExploreModalContent();
        backdrop.classList.add('mounted');
        document.body.classList.add('sui-modal-open');
        pushUiHistory('explore');
        const opened = state.exploreState;
        requestAnimationFrame(() => {
            if (state.exploreState === opened) backdrop.classList.add('open');
        });
    }

    function renderExploreModalContent() {
        const st = state.exploreState;
        const container = document.getElementById('sui-explore-modal');
        if (!st || !container) return;

        const hasMovies = st.items.some(i => i.Type === 'Movie');
        const hasShows = st.items.some(i => i.Type === 'Series');
        const filtered = st.typeFilter === 'all'
            ? st.items.slice()
            : st.items.filter(i => i.Type === st.typeFilter);

        if (st.sortBy === 'year') filtered.sort(byYearDesc);
        else if (st.sortBy === 'rating') filtered.sort(byRatingDesc);
        else if (st.sortBy === 'az') filtered.sort(byNameAsc);

        const shown = filtered.slice(0, st.visibleCount);
        const remaining = Math.max(0, filtered.length - shown.length);

        container.innerHTML = `
            <button class="sui-modal-close" id="sui-explore-close" aria-label="Close">${ICONS.close}</button>
            <div class="sui-explore-head">
                <div class="sui-explore-head-left">
                    <h2 class="sui-explore-title">${esc(st.title)} <span class="sui-row-count">${filtered.length}</span></h2>
                    ${(hasMovies && hasShows) ? renderTypePillsHtml(st.typeFilter, 'data-exp-type') : ''}
                </div>
                <select class="sui-genre-select" id="sui-explore-sort" aria-label="Sort titles">
                    <option value="suggested" ${st.sortBy === 'suggested' ? 'selected' : ''}>Suggestions for You</option>
                    <option value="year" ${st.sortBy === 'year' ? 'selected' : ''}>Year Released</option>
                    <option value="rating" ${st.sortBy === 'rating' ? 'selected' : ''}>Highest Rated</option>
                    <option value="az" ${st.sortBy === 'az' ? 'selected' : ''}>A - Z</option>
                </select>
            </div>
            <div class="sui-grid">
                ${shown.map(i => renderCardHtml(i)).join('')}
            </div>
            ${remaining > 0 ? `
                <div class="sui-load-more-wrap">
                    <button class="sui-btn sui-btn-info sui-load-more-btn" id="sui-explore-load-more" type="button">
                        Show More (${remaining} more titles)
                    </button>
                </div>
            ` : ''}
        `;

        const wireCards = (scope) => scope.querySelectorAll('[data-item-id]').forEach(card => {
            onActivate(card, () => {
                closeExploreModal(true, true);
                openModal(card.dataset.itemId, { reuseHistory: true });
            });
        });

        document.getElementById('sui-explore-close')?.addEventListener('click', () => closeExploreModal());
        document.getElementById('sui-explore-sort')?.addEventListener('change', (e) => {
            st.sortBy = e.target.value;
            st.visibleCount = GRID_BATCH;
            renderExploreModalContent();
        });
        container.querySelectorAll('[data-exp-type]').forEach(btn => {
            btn.addEventListener('click', () => {
                st.typeFilter = btn.dataset.expType;
                st.visibleCount = GRID_BATCH;
                renderExploreModalContent();
            });
        });
        document.getElementById('sui-explore-load-more')?.addEventListener('click', () => {
            const more = container.querySelector('.sui-load-more-wrap');
            const from = st.visibleCount;
            st.visibleCount += GRID_BATCH;
            const first = appendCards(container.querySelector('.sui-grid'), filtered, from, st.visibleCount, wireCards);
            first?.focus({ preventScroll: true });
            const left = filtered.length - st.visibleCount;
            if (left > 0) more.querySelector('button').textContent = `Show More (${left} more titles)`;
            else more.remove();
        });
        wireCards(container);
    }

    function closeExploreModal(skipHeroResume = false, fromHistoryPop = false) {
        clearTimeout(state.exploreCloseTimer);
        state.exploreCloseTimer = null;
        const backdrop = document.getElementById('sui-explore-backdrop');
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
                document.getElementById('sui-explore-modal').innerHTML = '';
                if (!state.modalItem) document.body.classList.remove('sui-modal-open');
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
    function scheduleHoverPortal(cardEl, itemId, isContinueCard) {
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
        if (state.hoverItemId) {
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
        const root = document.getElementById('sui-root');
        if (!portal || !cardEl || !cardEl.isConnected || !root) return;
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

        // Absolute coordinates inside #sui-root so native browser scrolling moves the portal smoothly with zero JS physics!
        let top = (rect.top - rootRect.top) + root.scrollTop - 52;
        const minTop = root.scrollTop + 72;
        const maxTop = root.scrollTop + Math.max(72, root.clientHeight - portalH - 16);
        top = Math.max(minTop, Math.min(maxTop, top));

        portal.style.left = `${Math.round(left)}px`;
        portal.style.top = `${Math.round(top)}px`;
        portal.style.transformOrigin = `${originX} center`;
    }

    function checkHoverPortalOffscreen() {
        const portal = document.getElementById('sui-hover-portal');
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
        const portal = document.getElementById('sui-hover-portal');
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

    async function showHoverPortal(cardEl, item, cwItem) {
        clearTimeout(state.hoverCloseTimer);
        state.hoverCloseTimer = null;
        const portal = document.getElementById('sui-hover-portal');
        if (!portal) return;

        const openToken = ++state.hoverOpenToken;
        const hoverTrack = cardEl ? cardEl.closest('.sui-carousel-track') : null;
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
            ? `${epCode(activeCw)}${activeCw.Name ? ' • ' + activeCw.Name : ''}`
            : '';
        const hoverDesc = (activeCw && activeCw.Type === 'Episode' && activeCw.Overview)
            ? activeCw.Overview
            : (item.Overview || '');
        const genres = (item.Genres || []).slice(0, 3)
            .map(g => `<span>${esc(g)}</span>`)
            .join('<span class="sui-genre-dot">&bull;</span>');

        portal.innerHTML = `
            <div class="sui-hover-media" id="sui-hover-media">
                <img class="sui-hover-still" src="${esc(thumb)}" alt="${esc(item.Name)}" decoding="async">
                <div class="sui-hover-trailer" id="sui-hover-trailer"></div>
                <div class="sui-hover-media-gradient"></div>
                ${logo
                    ? `<img class="sui-hover-media-logo" src="${esc(logo)}" alt="${esc(item.Name)}" decoding="async">`
                    : `<div class="sui-hover-media-title">${esc(item.Name)}</div>`}
                <button class="sui-hover-mute" id="sui-hover-mute" style="display:none;" aria-label="Toggle preview sound" type="button">
                    ${state.hoverMuted ? ICONS.volumeOff : ICONS.volumeOn}
                </button>
            </div>
            <div class="sui-hover-body">
                <div class="sui-hover-actions">
                    <button class="sui-hover-play-circle sui-tooltip-btn" id="sui-hover-play" data-tooltip="${esc(cta.label)}" aria-label="${esc(cta.label)}" type="button">${ICONS.play}</button>
                    <button class="sui-btn-circle sui-tooltip-btn ${isFav ? 'active' : ''}" id="sui-hover-list" data-sui-fav-btn="${esc(item.Id)}" data-tooltip="${isFav ? 'Remove from My List' : 'Add to My List'}" aria-label="My List" type="button">${isFav ? ICONS.check : ICONS.plus}</button>
                    <button class="sui-btn-circle sui-tooltip-btn ${isLiked ? 'active' : ''}" id="sui-hover-like" data-sui-like-btn="${esc(item.Id)}" data-tooltip="${isLiked ? 'Liked' : 'I like this'}" aria-label="Like" type="button">${isLiked ? ICONS.thumbUpFill : ICONS.thumbUp}</button>
                    <button class="sui-btn-circle sui-tooltip-btn ${isPlayed ? 'active watched-active' : ''}" id="sui-hover-watched" data-sui-watched-btn="${esc(item.Id)}" data-tooltip="${isPlayed ? 'Watched (click to undo)' : 'Mark watched'}" aria-label="${isPlayed ? 'Mark unwatched' : 'Mark watched'}" type="button">${isPlayed ? ICONS.eyeCheck : ICONS.eye}</button>
                    ${activeCw ? `<button class="sui-btn-circle sui-tooltip-btn" id="sui-hover-remove-cw" data-tooltip="Remove from Row" aria-label="Remove from Continue Watching" type="button">${ICONS.closeSmall}</button>` : ''}
                    <button class="sui-btn-circle sui-tooltip-btn sui-hover-more-circle" id="sui-hover-more" data-tooltip="Episodes &amp; Info" aria-label="More Info" type="button">${ICONS.chevronDown}</button>
                </div>
                ${activeCw && cwPct > 0 ? `
                    <div class="sui-hover-progress-wrap">
                        <div class="sui-progress-track"><div class="sui-progress-fill" style="width:${cwPct}%"></div></div>
                        <span>${activeCw.Type === 'Episode' ? `${esc(epCode(activeCw))} &bull; ` : ''}${getRemainingLabel(activeCw)}</span>
                    </div>
                ` : ''}
                <h4 class="sui-hover-title">${esc(item.Name)}</h4>
                ${hoverEpLabel ? `<div class="sui-hover-ep-sub">${esc(hoverEpLabel)}</div>` : ''}
                <div class="sui-hover-meta">${renderMetaPillsHtml(item, { compact: true })}</div>
                ${hoverDesc ? `<p class="sui-hover-desc">${esc(hoverDesc)}</p>` : ''}
                ${genres ? `<div class="sui-hover-genres">${genres}</div>` : ''}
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

        document.getElementById('sui-hover-media')?.addEventListener('click', (e) => {
            if (e.target.closest('#sui-hover-mute')) return;
            openModal(item.Id);
        });
        document.getElementById('sui-hover-play')?.addEventListener('click', () => playItem(cta.targetItem, { resume: cta.resume }));
        document.getElementById('sui-hover-list')?.addEventListener('click', (e) => toggleMyList(item.Id, e.currentTarget));
        document.getElementById('sui-hover-like')?.addEventListener('click', (e) => toggleLike(item.Id, e.currentTarget));
        document.getElementById('sui-hover-watched')?.addEventListener('click', (e) => toggleWatched(item, e.currentTarget));
        document.getElementById('sui-hover-remove-cw')?.addEventListener('click', () => removeFromContinueWatching(activeCw));
        document.getElementById('sui-hover-more')?.addEventListener('click', () => openModal(item.Id));

        document.getElementById('sui-hover-mute')?.addEventListener('click', (e) => {
            e.stopPropagation();
            toggleTrailerMute('hoverMuted', 'sui-hover-mute', document.getElementById('sui-hover-trailer'));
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
            const layer = document.getElementById('sui-hover-trailer');
            if (!layer) return;
            const el = buildTrailerElement(trailers[0], state.hoverMuted);
            if (!el) return;
            layer.appendChild(el);
            const muteBtn = document.getElementById('sui-hover-mute');
            if (muteBtn) muteBtn.style.display = 'inline-flex';
            startTrailer(el, () => layer.classList.add('playing'));
        }
    }

    // ----------------------------------------------------------------------
    // Rich Details Modal (Smooth Enter/Exit + Shimmer + Episodes)
    // ----------------------------------------------------------------------
    async function openModal(itemId, options = {}) {
        if (!itemId) return;
        clearTimeout(state.modalCloseTimer);
        state.modalCloseTimer = null;
        const preferredSeasonId = options.preferredSeasonId || null;
        const immediate = !!options.immediate;
        clearHeroTrailer();
        clearTimeout(state.heroAutoTimer);
        hideHoverPortal(true);

        const uid = getUserId();
        const backdrop = document.getElementById('sui-modal-backdrop');
        const modal = document.getElementById('sui-modal');
        if (!backdrop || !modal) return;

        const token = ++state.modalToken;
        const isCurrent = () => token === state.modalToken;
        const alreadyOpen = !!state.modalItem;
        const openedAt = Date.now();

        // Nothing of the title that was open before may be used while this one loads
        state.modalTrailers = [];
        state.modalActiveTrailerIdx = 0;
        state.modalSimilar = [];
        state.modalSeasons = [];
        state.modalSelectedSeasonId = null;
        state.modalEpisodes = [];

        let item = state.itemMap.get(itemId) || state.continueItems.find(i => i.Id === itemId);
        if (item) {
            state.modalItem = item;
            renderModalSkeleton(item);
        } else {
            state.modalItem = { Id: itemId };
            modal.dataset.skeletonItemId = '';
            modal.innerHTML = '<div class="sui-loading-screen" style="min-height:420px"><div class="sui-spinner"></div></div>';
        }

        backdrop.classList.add('mounted');
        backdrop.scrollTop = 0;
        document.body.classList.add('sui-modal-open');
        if (!alreadyOpen && !options.reuseHistory) pushUiHistory('modal');
        else syncBackSentinel();
        if (immediate) {
            backdrop.classList.add('sui-instant-open', 'open');
            void backdrop.offsetWidth;
            requestAnimationFrame(() => backdrop.classList.remove('sui-instant-open'));
        } else {
            requestAnimationFrame(() => {
                requestAnimationFrame(() => {
                    if (isCurrent()) backdrop.classList.add('open'); // not when it was closed before the first frame
                });
            });
        }

        // A cached Series needs its seasons too: request them alongside the item instead of after it
        const fetchSeasons = () => apiFetch(`/Shows/${itemId}/Seasons?UserId=${uid}`).catch(() => ({ Items: [] }));
        const seasonsPrefetch = (item && item.Type === 'Series') ? fetchSeasons() : null;
        // Jellyfin also calls a show watched when it can't find its episodes
        const fetchWatched = () => apiFetch(`/StreamUI/watched/${uid}/${itemId}`).then(res => res.Played, () => null);
        const watchedPrefetch = (item && item.Type === 'Series') ? fetchWatched() : null;

        try {
            const [fullItem, trailers, similarRes] = await Promise.all([
                apiFetch(`/Users/${uid}/Items/${itemId}`),
                fetchTrailers(itemId),
                apiFetch(`/Items/${itemId}/Similar?UserId=${uid}&Limit=9&Fields=Overview,OfficialRating,CommunityRating,CriticRating,ProductionYear,RunTimeTicks`).catch(() => ({ Items: [] }))
            ]);

            if (!isCurrent()) return;
            registerItem(fullItem);
            // Sync live server favorite & like flags from fullItem.UserData
            if (fullItem.UserData) {
                if (state.favoriteIds.has(fullItem.Id) !== !!fullItem.UserData.IsFavorite) state.myListRowStale = true;
                if (fullItem.UserData.IsFavorite) state.favoriteIds.add(fullItem.Id);
                else state.favoriteIds.delete(fullItem.Id);
                if (fullItem.UserData.Likes === true) state.likedIds.add(fullItem.Id);
                else if (fullItem.UserData.Likes === false || fullItem.UserData.Likes === null) state.likedIds.delete(fullItem.Id);
            }
            state.modalItem = fullItem;
            state.modalTrailers = trailers || [];
            state.modalSimilar = ((similarRes && similarRes.Items) ? similarRes.Items : []).map(x => state.itemMap.get(x.Id) || registerItem(x));

            if (fullItem.Type === 'Series') {
                const [seasonsRes, watched] = await Promise.all([seasonsPrefetch || fetchSeasons(), watchedPrefetch || fetchWatched()]);
                if (!isCurrent()) return;
                if (watched !== null) fullItem.UserData = Object.assign(fullItem.UserData || {}, { Played: watched });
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
                    const epsRes = await fetchSeasonEpisodes(itemId, state.modalSelectedSeasonId, uid, true).catch(() => ({ Items: [] }));
                    if (!isCurrent()) return;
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
            if (!isCurrent()) return;

            renderFullModal();
            if (options.playTrailer) {
                if (!state.modalTrailers.length) showToast('No trailer available for this title');
                else if (isTouchOrMobileUi()) playModalTrailer(0); // elsewhere renderFullModal() has started it
            }
        } catch (err) {
            if (!isCurrent()) return;
            console.warn('[StreamUI] Could not load the details:', err);
            if (item) {
                renderModalLoadError(itemId, options);
            } else {
                closeModal();
                showToast('Could not load this title');
            }
        }
    }

    // Takes the place of the skeleton's shimmer; picture, title and close button stay
    function renderModalLoadError(itemId, options) {
        const body = document.getElementById('sui-modal-body');
        if (!body) return;
        body.innerHTML = `
            <div class="sui-empty-state">
                <h3>The details couldn't be loaded</h3>
                <p>Check the connection to the server and try again.</p>
                <button class="sui-btn sui-btn-info" id="sui-modal-retry" type="button">Try again</button>
            </div>
        `;
        document.getElementById('sui-modal-retry')?.addEventListener('click', () => openModal(itemId, options));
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
        const img = modal && modal.querySelector('.sui-modal-hero-img');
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

    // Modal frame shared by the skeleton and the full render: close button, hero (backdrop, trailer layer,
    // logo or title) with the action and right-hand slots, and the body
    function renderModalFrameHtml(item, actionsHtml, rightHtml, bodyHtml) {
        const backdropImg = getModalHeroFallbacks(item)[0] || '';
        const logo = imgUrl(item, 'Logo', 400);
        return `
            <button class="sui-modal-close" id="sui-modal-close" aria-label="Close">${ICONS.close}</button>
            <div class="sui-modal-hero">
                ${backdropImg ? `<img class="sui-modal-hero-img" src="${esc(backdropImg)}" alt="${esc(item.Name)}">` : ''}
                <div class="sui-modal-trailer-layer" id="sui-modal-trailer-layer"></div>
                <div class="sui-modal-hero-gradient"></div>
                <div class="sui-modal-hero-overlay">
                    <div>
                        ${logo ? `<img class="sui-modal-logo" src="${esc(logo)}" alt="${esc(item.Name)}">` : `<h2 class="sui-modal-title">${esc(item.Name)}</h2>`}
                        <div id="sui-modal-hero-actions">${actionsHtml}</div>
                    </div>
                    <div id="sui-modal-hero-right">${rightHtml}</div>
                </div>
            </div>
            <div class="sui-modal-body" id="sui-modal-body">${bodyHtml}</div>
        `;
    }

    function renderModalSkeleton(item) {
        const modal = document.getElementById('sui-modal');
        modal.dataset.skeletonItemId = item.Id || '';
        modal.innerHTML = renderModalFrameHtml(item, '', '', `
                <div class="sui-modal-grid">
                    <div>
                        <div class="sui-shimmer-block" style="height:20px;width:55%;margin-bottom:14px;"></div>
                        <div class="sui-shimmer-block" style="height:14px;width:100%;margin-bottom:8px;"></div>
                        <div class="sui-shimmer-block" style="height:14px;width:92%;margin-bottom:8px;"></div>
                        <div class="sui-shimmer-block" style="height:14px;width:72%;"></div>
                    </div>
                    <div>
                        <div class="sui-shimmer-block" style="height:14px;width:85%;margin-bottom:10px;"></div>
                        <div class="sui-shimmer-block" style="height:14px;width:70%;margin-bottom:10px;"></div>
                        <div class="sui-shimmer-block" style="height:14px;width:60%;"></div>
                    </div>
                </div>
            `);
        wireModalHeroFallback(modal, item);
        document.getElementById('sui-modal-close')?.addEventListener('click', () => closeModal());
    }

    function renderFullModal() {
        const item = state.modalItem;
        const modal = document.getElementById('sui-modal');
        if (!item || !modal) return;

        const backdropImg = getModalHeroFallbacks(item)[0] || '';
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
            <div class="sui-hero-actions">
                <button class="sui-btn sui-btn-play" id="sui-modal-play" type="button">${playLabelHtml(cta.label)}</button>
                <button class="sui-btn-circle sui-tooltip-btn ${isFav ? 'active' : ''}" id="sui-modal-fav" data-sui-fav-btn="${esc(item.Id)}" data-tooltip="${isFav ? 'Remove from My List' : 'Add to My List'}" type="button">${isFav ? ICONS.check : ICONS.plus}</button>
                <button class="sui-btn-circle sui-tooltip-btn ${isLiked ? 'active' : ''}" id="sui-modal-like" data-sui-like-btn="${esc(item.Id)}" data-tooltip="${isLiked ? 'Liked' : 'I like this'}" type="button">${isLiked ? ICONS.thumbUpFill : ICONS.thumbUp}</button>
                <button class="sui-btn-circle sui-tooltip-btn ${isPlayed ? 'active watched-active' : ''}" id="sui-modal-watched" data-sui-watched-btn="${esc(item.Id)}" data-tooltip="${isPlayed ? 'Watched (click to undo)' : 'Mark watched'}" type="button">${isPlayed ? ICONS.eyeCheck : ICONS.eye}</button>
            </div>
        `;
        const rightHtml = state.modalTrailers.length ? `
            <div style="display:flex;gap:8px;">
                <button class="sui-btn-circle sui-tooltip-btn" id="sui-modal-replay" data-tooltip="Replay trailer" type="button">${ICONS.replay}</button>
                <button class="sui-btn-circle sui-tooltip-btn" id="sui-modal-mute" data-tooltip="Toggle sound" type="button">${state.modalMuted ? ICONS.volumeOff : ICONS.volumeOn}</button>
            </div>
        ` : '';
        const bodyHtml = `
            <div>
            <div class="sui-modal-grid">
                <div>
                    <div class="sui-meta-row">${renderMetaPillsHtml(item)}</div>
                    ${tagline ? `<p class="sui-modal-tagline">&ldquo;${esc(tagline)}&rdquo;</p>` : ''}
                    <p class="sui-modal-overview">${esc(item.Overview || 'No description available.')}</p>
                </div>
                <div class="sui-modal-facts">
                    ${actors.length ? `<div><span class="sui-fact-label">Cast: </span>${actors.map(a => `<button class="sui-fact-link" data-search-term="${esc(a.Name)}">${esc(a.Name)}</button>`).join(', ')}</div>` : ''}
                    ${genres.length ? `<div><span class="sui-fact-label">Genres: </span>${genres.map(g => `<button class="sui-fact-link" data-filter-genre="${esc(g)}">${esc(g)}</button>`).join(', ')}</div>` : ''}
                    ${directors.length ? `<div><span class="sui-fact-label">Director: </span>${directors.map(d => esc(d.Name)).join(', ')}</div>` : ''}
                    ${studios.length ? `<div><span class="sui-fact-label">Studio: </span>${esc(studios.slice(0, 2).join(', '))}</div>` : ''}
                </div>
            </div>

            ${renderModalTrackSelectorHtml(item)}

            ${item.Type === 'Series' && state.modalSeasons.length ? renderEpisodesSectionHtml() : ''}
            ${state.modalTrailers.length ? renderTrailersSectionHtml() : ''}
            ${state.modalSimilar.length ? renderSimilarSectionHtml() : ''}

            <div class="sui-modal-section">
                <h3 class="sui-modal-section-title" style="margin-bottom:12px;">About ${esc(item.Name)}</h3>
                <div class="sui-modal-facts">
                    ${directors.length ? `<div><span class="sui-fact-label">Directed by: </span>${directors.map(d => esc(d.Name)).join(', ')}</div>` : ''}
                    ${writers.length ? `<div><span class="sui-fact-label">Writers: </span>${writers.map(w => esc(w.Name)).join(', ')}</div>` : ''}
                    ${actors.length ? `<div><span class="sui-fact-label">Starring: </span>${actors.map(a => esc(a.Name)).join(', ')}</div>` : ''}
                    ${genres.length ? `<div><span class="sui-fact-label">Genres: </span>${genres.map(g => esc(g)).join(', ')}</div>` : ''}
                    ${formatYearMeta(item) ? `<div><span class="sui-fact-label">Release: </span>${esc(formatYearMeta(item))}${item.Status ? ` &bull; ${esc(item.Status)}` : ''}</div>` : ''}
                    ${item.Type === 'Series' && formatDurationMeta(item, { detailed: true }) ? `<div><span class="sui-fact-label">Format: </span>${esc(formatDurationMeta(item, { detailed: true }))}</div>` : ''}
                    ${item.OfficialRating ? `<div><span class="sui-fact-label">Maturity rating: </span><span class="sui-badge">${esc(item.OfficialRating)}</span></div>` : ''}
                </div>
            </div>
            </div>
        `;

        // Preserve already-mounted hero <img> in place so mobile never flashes/re-decodes the backdrop!
        const canPatchInPlace = modal.dataset.skeletonItemId === item.Id
            && modal.querySelector('#sui-modal-hero-actions')
            && modal.querySelector('#sui-modal-body');

        if (canPatchInPlace) {
            modal.querySelector('#sui-modal-hero-actions').innerHTML = actionsHtml;
            const rightSlot = modal.querySelector('#sui-modal-hero-right');
            if (rightSlot) rightSlot.innerHTML = rightHtml;
            modal.querySelector('#sui-modal-body').innerHTML = bodyHtml;
            const existingImg = modal.querySelector('.sui-modal-hero-img');
            if (!existingImg && backdropImg) {
                const hero = modal.querySelector('.sui-modal-hero');
                if (hero) {
                    const img = document.createElement('img');
                    img.className = 'sui-modal-hero-img';
                    img.src = backdropImg;
                    img.alt = item.Name || '';
                    hero.prepend(img);
                    wireModalHeroFallback(modal, item);
                }
            }
        } else {
            modal.dataset.skeletonItemId = item.Id || '';
            modal.innerHTML = renderModalFrameHtml(item, actionsHtml, rightHtml, bodyHtml);
            wireModalHeroFallback(modal, item);
            // The in-place patch above keeps the skeleton's close button and its listener
            document.getElementById('sui-modal-close')?.addEventListener('click', () => closeModal());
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
        if (!audio.length && !subs.length) return '<div id="sui-modal-tracks-slot"></div>';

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
            <div id="sui-modal-tracks-slot">
                <div class="sui-track-bar">
                    ${audio.length ? `
                        <label class="sui-track-group">
                            <span class="sui-track-label">Audio</span>
                            <select class="sui-track-select" id="sui-modal-audio-select" aria-label="Audio track">
                                ${audio.map((s, idx) => {
                                    const label = formatStreamOptionLabel(s, idx);
                                    const sel = String(s.Index) === selectedAudioIdx ? 'selected' : '';
                                    return `<option value="${esc(s.Index)}" data-lang="${esc(s.Language || '')}" ${sel}>${esc(label)}</option>`;
                                }).join('')}
                            </select>
                        </label>
                    ` : ''}
                    ${subs.length ? `
                        <label class="sui-track-group">
                            <span class="sui-track-label">Subtitles</span>
                            <select class="sui-track-select" id="sui-modal-sub-select" aria-label="Subtitle track">
                                <option value="-1" ${selectedSubIdx === '-1' ? 'selected' : ''}>Off</option>
                                ${subs.map((s, idx) => {
                                    const label = formatStreamOptionLabel(s, idx);
                                    const sel = String(s.Index) === selectedSubIdx ? 'selected' : '';
                                    return `<option value="${esc(s.Index)}" data-lang="${esc(s.Language || '')}" ${sel}>${esc(label)}</option>`;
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
        const audioSel = document.getElementById('sui-modal-audio-select');
        const subSel = document.getElementById('sui-modal-sub-select');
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
            <div class="sui-modal-section">
                <div class="sui-modal-section-head">
                    <h3 class="sui-modal-section-title">Episodes</h3>
                    <select class="sui-genre-select" id="sui-season-select" aria-label="Select season">
                        ${state.modalSeasons.map(s => `<option value="${esc(s.Id)}" ${s.Id === state.modalSelectedSeasonId ? 'selected' : ''}>${esc(s.Name)}</option>`).join('')}
                    </select>
                </div>
                <div class="sui-episode-list" id="sui-episode-list">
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
            const epRating = (state.config.showRatings && typeof ep.CommunityRating === 'number' && ep.CommunityRating > 0)
                ? `&#9733; ${ep.CommunityRating.toFixed(1)}`
                : '';
            const subBits = [airStr ? esc(airStr) : '', epRating].filter(Boolean).join(' &bull; ');

            return `
                <div class="sui-episode-row ${isCurrent ? 'current-upnext' : ''} ${isPlayed ? 'is-watched' : ''}" data-play-episode="${esc(ep.Id)}" role="button" tabindex="0">
                    <div class="sui-episode-num">${esc(ep.IndexNumber || (idx + 1))}</div>
                    <div class="sui-episode-thumb-wrap">
                        <img class="sui-episode-thumb" src="${esc(thumb)}" alt="${esc(ep.Name)}" loading="lazy">
                        <div class="sui-episode-play-icon"><span class="sui-episode-play-ring">${ICONS.play}</span></div>
                        ${pct > 0 ? `<div class="sui-progress-track" style="position:absolute;bottom:0;left:0;right:0;"><div class="sui-progress-fill" style="width:${pct}%"></div></div>` : ''}
                    </div>
                    <div>
                        <div class="sui-episode-head">
                            <span class="sui-episode-name">${esc(ep.Name)}</span>
                            <span class="sui-episode-head-right">
                                <span class="sui-episode-runtime">${formatRuntime(ep.RunTimeTicks)}</span>
                                <button class="sui-ep-watched-btn ${isPlayed ? 'active watched-active' : ''}" data-ep-watched="${esc(ep.Id)}" data-sui-watched-btn="${esc(ep.Id)}" title="${isPlayed ? 'Watched (click to undo)' : 'Mark episode watched'}" aria-label="${isPlayed ? 'Mark episode unwatched' : 'Mark episode watched'}" type="button">${isPlayed ? ICONS.eyeCheck : ICONS.eye}</button>
                            </span>
                        </div>
                        ${subBits ? `<div class="sui-episode-submeta">${subBits}</div>` : ''}
                        <p class="sui-episode-desc">${esc(ep.Overview || '')}</p>
                    </div>
                </div>
            `;
        }).join('');
    }

    function renderTrailersSectionHtml() {
        return `
            <div class="sui-modal-section">
                <div class="sui-modal-section-head">
                    <h3 class="sui-modal-section-title">Trailers &amp; More</h3>
                </div>
                <div class="sui-trailers-grid">
                    ${state.modalTrailers.slice(0, 6).map((t, idx) => `
                        <button class="sui-trailer-chip ${idx === state.modalActiveTrailerIdx ? 'active' : ''}" data-trailer-idx="${idx}" type="button">
                            <span class="sui-trailer-chip-badge ${t.source === 'youtube' ? 'yt' : ''}">${t.source === 'local' ? 'Local' : 'YT'}</span>
                            <span class="sui-trailer-chip-name">${esc(t.name || 'Official Trailer')}</span>
                        </button>
                    `).join('')}
                </div>
            </div>
        `;
    }

    function renderSimilarSectionHtml() {
        return `
            <div class="sui-modal-section">
                <div class="sui-modal-section-head">
                    <h3 class="sui-modal-section-title">More Like This</h3>
                </div>
                <div class="sui-similar-grid">
                    ${state.modalSimilar.map(sim => {
                        const simMatch = state.config.showMatchScore ? computeMatchScore(sim) : null;
                        return `
                        <div class="sui-similar-card" data-open-similar="${esc(sim.Id)}" role="button" tabindex="0">
                            <div class="sui-similar-thumb-wrap">
                                <img class="sui-similar-thumb" src="${esc(imgUrl(sim, 'Backdrop', 440))}" alt="${esc(sim.Name)}" loading="lazy">
                            </div>
                            <div class="sui-similar-body">
                                <div class="sui-similar-meta">
                                    <span>${sim.OfficialRating ? `<span class="sui-badge">${esc(sim.OfficialRating)}</span>` : ''} ${esc(sim.ProductionYear)}</span>
                                    ${simMatch !== null ? `<span class="sui-match">${simMatch}%</span>` : ''}
                                </div>
                                <h4 class="sui-similar-title">${esc(sim.Name)}</h4>
                                <p class="sui-similar-desc">${esc(sim.Overview || '')}</p>
                            </div>
                        </div>
                    `; }).join('')}
                </div>
            </div>
        `;
    }

    function playModalTrailer(idx) {
        const layer = document.getElementById('sui-modal-trailer-layer');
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
        startTrailer(el, () => layer.classList.add('playing'));
    }

    function wireModalEvents() {
        const item = state.modalItem;
        document.getElementById('sui-modal-play')?.addEventListener('click', () => {
            const cta = getPlayCtaInfo(item);
            playItem(cta.targetItem, { resume: cta.resume });
        });
        document.getElementById('sui-modal-fav')?.addEventListener('click', (e) => toggleMyList(item.Id, e.currentTarget));
        document.getElementById('sui-modal-like')?.addEventListener('click', (e) => toggleLike(item.Id, e.currentTarget));
        document.getElementById('sui-modal-watched')?.addEventListener('click', (e) => toggleWatched(item, e.currentTarget));

        document.getElementById('sui-modal-mute')?.addEventListener('click', () => {
            toggleTrailerMute('modalMuted', 'sui-modal-mute', document.getElementById('sui-modal-trailer-layer'));
        });

        document.getElementById('sui-modal-replay')?.addEventListener('click', () => {
            playModalTrailer(state.modalActiveTrailerIdx);
        });

        document.querySelectorAll('[data-trailer-idx]').forEach(btn => {
            btn.addEventListener('click', () => playModalTrailer(parseInt(btn.dataset.trailerIdx, 10) || 0));
        });

        document.querySelectorAll('[data-open-similar]').forEach(card => {
            onActivate(card, () => openModal(card.dataset.openSimilar));
        });

        document.querySelectorAll('[data-search-term]').forEach(btn => {
            btn.addEventListener('click', () => {
                const term = btn.dataset.searchTerm;
                // Going back and adding an entry at the same time isn't reliable, so the search takes over the entry of the
                // details, or goes back to its own
                closeModal(true, true);
                if (state.searchEntryDepth) popUiHistory(state.uiHistoryDepth - state.searchEntryDepth);
                else state.searchEntryDepth = state.uiHistoryDepth;
                state.searchQuery = term;
                renderNavbar();
                runSearch(term);
            });
        });

        document.querySelectorAll('[data-filter-genre]').forEach(btn => {
            btn.addEventListener('click', () => {
                resetSearch();
                state.selectedGenre = btn.dataset.filterGenre;
                state.section = 'home';
                closeModal(true, true);
                trimUiHistory(); // the genre keeps one entry, which can be the one the details had
                refreshHeroPool();
                renderNavbar();
                renderMainContent();
            });
        });

        document.getElementById('sui-season-select')?.addEventListener('change', async (e) => {
            const seasonId = e.target.value;
            const token = state.modalToken;
            const isCurrent = () => token === state.modalToken && state.modalSelectedSeasonId === seasonId;
            state.modalSelectedSeasonId = seasonId;
            state.modalEpisodes = [];
            const epList = document.getElementById('sui-episode-list');
            if (epList) epList.innerHTML = '<div style="padding:20px;display:flex;justify-content:center;"><div class="sui-spinner"></div></div>';
            try {
                const res = await fetchSeasonEpisodes(item.Id, seasonId, getUserId(), true);
                if (!isCurrent()) return;
                state.modalEpisodes = (res && res.Items) ? res.Items : [];
                const tracksSlot = document.getElementById('sui-modal-tracks-slot');
                if (tracksSlot) {
                    const newSlot = htmlToElement(renderModalTrackSelectorHtml(item));
                    if (newSlot) {
                        tracksSlot.replaceWith(newSlot);
                        wireModalTrackSelectors(item);
                    }
                }
                if (epList) {
                    epList.innerHTML = renderEpisodeRowsHtml(state.modalEpisodes);
                    wireEpisodeClicks();
                }
            } catch {
                if (epList && isCurrent()) epList.innerHTML = '<div style="padding:16px;color:#999;">Failed to load episodes.</div>';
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
                        const row = btn.closest('.sui-episode-row');
                        if (row) row.classList.toggle('is-watched', !!(ep.UserData && ep.UserData.Played));
                    });
                }
            });
        });

        document.querySelectorAll('[data-play-episode]').forEach(row => {
            onActivate(row, (e) => {
                if (e.target.closest('[data-ep-watched]')) return;
                const epId = row.dataset.playEpisode;
                const ep = state.modalEpisodes.find(x => x.Id === epId) || { Id: epId, Type: 'Episode' };
                playItem(ep, { resume: getProgressPercent(ep) > 0 });
            });
        });
    }

    function closeModal(skipHeroResume = false, fromHistoryPop = false) {
        clearTimeout(state.modalCloseTimer);
        state.modalCloseTimer = null;
        state.modalToken++;
        const backdrop = document.getElementById('sui-modal-backdrop');
        const modal = document.getElementById('sui-modal');
        const wasOpen = !!state.modalItem;
        state.modalItem = null;
        if (!backdrop) return;
        backdrop.classList.remove('open');
        if (wasOpen && !fromHistoryPop) popUiHistory(1);
        syncBackSentinel();
        if (state.myListRowStale) {
            state.myListRowStale = false;
            refreshHomeMyListRow();
        }
        state.modalCloseTimer = setTimeout(() => {
            state.modalCloseTimer = null;
            if (!backdrop.classList.contains('open')) {
                backdrop.classList.remove('mounted');
                if (modal) {
                    delete modal.dataset.skeletonItemId;
                    modal.innerHTML = '';
                }
                if (!state.exploreState) document.body.classList.remove('sui-modal-open');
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
    async function evaluateRouteAndSync(forceReload) {
        syncSession();
        if (state.pendingAutoPlay) return;

        if (isVideoRoute()) {
            if (Date.now() < state.abandonedPlayUntil) {
                state.abandonedPlayUntil = 0;
                state.returnedFromVideoAt = Date.now();
                exitVideoPlayerToShell();
                return;
            }
            state.wasOnVideo = true;
            deactivateShellForNativeNavigation();
            startPlaybackMonitor();
            return;
        }
        stopPlaybackMonitor();
        setNowPlaying(null);

        const authed = isAuthenticated();
        const restricted = isRestrictedJellyfinRoute();
        const classic = isClassicModePreferred();

        const returnBtn = document.getElementById('sui-classic-return-btn');
        if (returnBtn) {
            returnBtn.style.display = (classic && authed && !restricted) ? 'inline-flex' : 'none';
        }

        if (!authed || restricted || classic) {
            state.abandonedPlayUntil = 0;
            if (restricted || classic) {
                document.body.classList.remove('sui-from-shell');
            }
            // Nothing to return to: without this every later page change would count as coming back from the player
            if (classic) state.wasOnVideo = state.playedFromShell = false;
            if (!authed || !restricted || !state.active) deactivateShellForNativeNavigation();
            else if (!state.leaveTimer) leaveShellForNativePage(Date.now() + 1500);
            return;
        }
        if (Date.now() < state.signingOutUntil) return;
        if (state.configServer !== getServerBase()) {
            // Another server than the one the settings came from: its name, colours and switches apply here
            await loadPluginConfig();
            evaluateRouteAndSync(forceReload);
            return;
        }
        if (!state.config.enabled) return;

        const returningFromPlayback = state.wasOnVideo || (state.playedFromShell && getRoutePage() === 'details');
        const curtain = document.getElementById('sui-play-curtain');
        if (returningFromPlayback) {
            state.wasOnVideo = false;
            state.playedFromShell = false;
            state.returnedFromVideoAt = Date.now();
        }

        // When pressing Back from native video player on mobile/desktop, Jellyfin lands on the intermediate
        // /details?id=... helper route — clean the hash back to #/home so Stream UI resumes immediately!
        if (returningFromPlayback && getRoutePage() === 'details') {
            try { window.history.replaceState(null, '', '#/home'); } catch { /* ignore */ }
        }
        // The entries from before playback are behind this address and don't count any more
        if (returningFromPlayback && !/[?&]sui=\d/.test(window.location.hash)) state.uiHistoryDepth = state.searchEntryDepth = 0;

        activateShell();
        if (!state.items.length || forceReload) {
            if (returningFromPlayback && curtain) curtain.classList.remove('visible');
            await loadAndRenderLibrary();
            return;
        }
        if (state.renderPending) renderShellContent();
        if (returningFromPlayback) {
            // Restore exact Show/Movie Detail Modal + Season BEFORE lifting the playback curtain so the Home screen never flashes behind it!
            const returnModal = state.returnModalState;
            state.returnModalState = null;

            const syncPostPlayback = async () => {
                await refreshContinueWatchingOnly();
                if (state.active) {
                    refreshHomeContinueWatchingRow();
                    refreshHeroPlayLabel();
                }
                if (state.modalItem && state.modalItem.Type === 'Series' && state.modalSelectedSeasonId) {
                    const token = state.modalToken;
                    const seasonId = state.modalSelectedSeasonId;
                    const epsRes = await fetchSeasonEpisodes(state.modalItem.Id, seasonId, getUserId(), false).catch(() => null);
                    if (epsRes && Array.isArray(epsRes.Items) && token === state.modalToken && seasonId === state.modalSelectedSeasonId) {
                        state.modalEpisodes = epsRes.Items;
                        const epList = document.getElementById('sui-episode-list');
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
            const epoch = state.sessionEpoch;
            setTimeout(() => {
                if (state.active && epoch === state.sessionEpoch) syncPostPlayback();
            }, 950);
        }
    }

    async function bootstrap() {
        const configLoaded = await loadPluginConfig();
        if (!state.config.enabled) return;
        // Jellyfin's settings are only touched with the admin's real value, never with the built-in defaults
        if (configLoaded) applyDefaultStreamingQuality(state.config.defaultMaxStreamingBitrate);

        ensureShellDom();
        wrapNativeShellExit();

        // Intercept Jellyfin Android App & TV remote inputManager 'back' commands BEFORE appRouter.back() / NativeShell.AppHost.exit()!
        const onJellyfinCommand = (e) => {
            if (!e || !e.detail || e.detail.command !== 'back') return;
            if (isVideoRoute()) return;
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
            if (state.wasOnVideo && !isVideoRoute() && canShowShell()) state.returnedFromVideoAt = Date.now();
            evaluateRouteAndSync(false);
        });
        window.addEventListener('popstate', () => {
            if (Date.now() < state.ignorePopUntil) {
                state.ignorePopUntil = 0;
                return;
            }
            if ((state.wasOnVideo || state.playedFromShell) && !isVideoRoute()) {
                if (canShowShell()) state.returnedFromVideoAt = Date.now();
                evaluateRouteAndSync(false);
                return;
            }
            // Ignore any trailing browser popstate from leaving /video so it never closes the restored Show view!
            if (Date.now() - state.returnedFromVideoAt < 750) {
                return;
            }
            if (state.active || (window.SUI_SAT_TV && window.SUI_SAT_TV.isOpen && window.SUI_SAT_TV.isOpen())) {
                if (state.uiHistoryDepth > 0) state.uiHistoryDepth--;
                if (handleInAppBack(true)) return;
            }
            evaluateRouteAndSync(false);
        });

        // Jellyfin's router changes the address with these two, and no event tells about it. On the way from Jellyfin's own
        // pages, such as the dashboard, its classic home page would be on screen until the timer below notices. On the way
        // to them Stream UI would stay for as long.
        ['pushState', 'replaceState'].forEach(name => {
            const original = window.history[name];
            window.history[name] = function () {
                const wasNativePage = isRestrictedJellyfinRoute();
                rememberPageBehind();
                const result = original.apply(this, arguments);
                if (wasNativePage && !state.active && canShowShell()) evaluateRouteAndSync(!state.items.length);
                else if (state.active && isRestrictedJellyfinRoute() && !isVideoRoute()) evaluateRouteAndSync(false);
                return result;
            };
        });

        let lastHref = window.location.href;

        setInterval(() => {
            const userChanged = syncSession();
            if (document.hidden) return;
            rememberPageBehind();
            const href = window.location.href;
            if (userChanged || href !== lastHref || (!state.active && !state.pendingAutoPlay && canShowShell())) {
                lastHref = href;
                evaluateRouteAndSync(!state.items.length);
            }
        }, 350);

        let bootTries = 0;
        const bootPoll = setInterval(() => {
            bootTries++;
            if (isAuthenticated() || bootTries > 200) {
                clearInterval(bootPoll);
                evaluateRouteAndSync(true);
            }
        }, 30); // often, because Jellyfin shows its classic home page soon after
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', bootstrap);
    } else {
        bootstrap();
    }
})();
