import { Component, h, render } from "/vendor/preact/index.js";

import { formatStartsIn, formatTime, formatWait } from "/shared/format.js";
import { isTransient, postJson, requestJson, sleep } from "/shared/http.js";
import { readFiltersFromUrl, writeFiltersToUrl } from "/shared/song-filters.js";
import { SongTable, TagChips, appendTagFilter } from "/shared/song-table.js";
import { ConnectionStatus, ErrorBanner, ProgressBar, Toasts, pushToast } from "/shared/ui.js";

const PUBLIC_API = "/api/requests/v1";
const REQUESTER_ID_KEY = "midibard.requests.id";
const NICKNAME_KEY = "midibard.requests.nickname";
const HIDE_COOLDOWN_KEY = "midibard.requests.hideCooldown";
const LONG_POLL_MS = 25000;

function storageGet(storage, key) {
    try { return storage.getItem(key); } catch { return null; }
}

function storageSet(storage, key, value) {
    try {
        if (value == null || value === "") storage.removeItem(key);
        else storage.setItem(key, value);
    } catch {
        // Private mode: keep working for this page view only.
    }
}

/** Random per-browser secret that marks "my" requests. Never shown to other people. */
function loadRequesterId() {
    let id = storageGet(localStorage, REQUESTER_ID_KEY);
    if (!/^[A-Za-z0-9_-]{16,64}$/.test(id || "")) {
        const bytes = new Uint8Array(16);
        crypto.getRandomValues(bytes);
        id = Array.from(bytes, byte => byte.toString(16).padStart(2, "0")).join("");
        storageSet(localStorage, REQUESTER_ID_KEY, id);
    }
    return id;
}

function interpolatedPosition(nowPlaying, receivedAt, clock) {
    if (!nowPlaying) return 0;
    const elapsed = nowPlaying.state === "playing" ? Math.max(0, clock - receivedAt) : 0;
    return Math.min(nowPlaying.durationMs, nowPlaying.positionMs + elapsed);
}

function NowPlayingPanel({ nowPlaying, receivedAt, clock, compact, connectionState }) {
    const position = interpolatedPosition(nowPlaying, receivedAt, clock);
    return h("section", { class: "card request-now-playing" + (compact ? " compact" : "") },
        h("div", { class: "request-now-row" },
            h("div", { class: "equalizer" + (nowPlaying?.state === "playing" ? " active" : ""), "aria-hidden": "true" },
                h("i", null), h("i", null), h("i", null), h("i", null)),
            h("div", { class: "request-now-text" },
                h("p", { class: "eyebrow" }, nowPlaying?.state === "paused" ? "PAUSED" : "NOW PLAYING"),
                h("h1", null, nowPlaying?.name || "Waiting for the next song"),
                nowPlaying?.artist || !nowPlaying
                    ? h("p", { class: "muted" }, nowPlaying?.artist || "Pick something from the list below.")
                    : null,
                // Who asked gets its own line, so a long artist never pushes it out.
                nowPlaying?.requestedBy
                    ? h("p", { class: "request-now-requester" },
                        h("span", { class: "requested-badge" + (nowPlaying.mine ? " mine" : "") },
                            nowPlaying.mine ? "Your request" : "Requested by " + nowPlaying.requestedBy))
                    : null
            ),
            // The page has no top bar: the live status sits in the corner of the now-playing card.
            h(ConnectionStatus, { state: connectionState })
        ),
        nowPlaying
            ? h("div", { class: "request-progress" },
                h(ProgressBar, { value: position, max: nowPlaying.durationMs }),
                h("div", { class: "time-row" },
                    h("span", null, formatTime(position)),
                    h("span", null, formatTime(nowPlaying.durationMs))))
            : null
    );
}

// Public page
class RequestPage extends Component {
    constructor(props) {
        super(props);
        this.requesterId = loadRequesterId();
        this.columns = this.buildColumns();
        const fromUrl = readFiltersFromUrl(this.columns);

        this.state = {
            state: null,
            stateReceivedAt: 0,
            catalog: null,
            nickname: storageGet(localStorage, NICKNAME_KEY) || "",
            hideCooldown: storageGet(localStorage, HIDE_COOLDOWN_KEY) === "1",
            filters: fromUrl.filters,
            quickSearch: fromUrl.quickSearch,
            sortColumn: null,
            sortAscending: true,
            busySongId: null,
            busyRequestId: null,
            // Request whose ⋯ menu is open (own requests: move, cancel), and where it is drawn.
            queueMenuId: null,
            queueMenuPosition: null,
            connectionState: "online",
            clock: Date.now(),
            error: null,
            toasts: []
        };
        this.songStatus = new Map();
        this.cooldownIds = new Set();
        this.cooldownKey = "";
        this.catalogView = null;
    }

    pollGeneration = 0;
    ticker = null;

    componentDidMount() {
        this.ticker = setInterval(() => this.setState({ clock: Date.now() }), 1000);
        this.poll(++this.pollGeneration);
        document.addEventListener("pointerdown", this.onDocumentPointerDown);
        document.addEventListener("keydown", this.onDocumentKeyDown);
        // Capture: also the scrolling queue list. The menu is placed once, so it closes instead of drifting.
        document.addEventListener("scroll", this.closeQueueMenu, true);
        window.addEventListener("resize", this.closeQueueMenu);
    }

    componentWillUnmount() {
        this.pollGeneration++;
        if (this.ticker) clearInterval(this.ticker);
        document.removeEventListener("pointerdown", this.onDocumentPointerDown);
        document.removeEventListener("keydown", this.onDocumentKeyDown);
        document.removeEventListener("scroll", this.closeQueueMenu, true);
        window.removeEventListener("resize", this.closeQueueMenu);
    }

    // The ⋯ menu closes on a click outside it, Escape, scrolling or resizing.
    closeQueueMenu = () => {
        if (this.state.queueMenuId != null) {
            this.setState({ queueMenuId: null, queueMenuPosition: null });
        }
    };

    onDocumentPointerDown = event => {
        if (!event.target.closest(".queue-menu-anchor")) this.closeQueueMenu();
    };

    onDocumentKeyDown = event => {
        if (event.key === "Escape") this.closeQueueMenu();
    };

    /**
     * Opens the ⋯ menu of a request under its button (above it near the bottom of the window). The menu is
     * fixed to the window, so the scrolling queue list does not cut it off.
     */
    toggleQueueMenu(requestId, button) {
        if (this.state.queueMenuId === requestId) {
            this.closeQueueMenu();
            return;
        }

        const rect = button.getBoundingClientRect();
        const menuHeight = 150;
        const openUp = rect.bottom + menuHeight + 8 > window.innerHeight && rect.top > menuHeight + 8;
        this.setState({
            queueMenuId: requestId,
            queueMenuPosition: {
                right: Math.max(8, window.innerWidth - rect.right),
                top: openUp ? null : rect.bottom + 4,
                bottom: openUp ? window.innerHeight - rect.top + 4 : null
            }
        });
    }

    buildColumns() {
        return [
            {
                id: "name",
                label: "Song",
                className: "name-column",
                sortValue: song => (song.name || "").toLowerCase(),
                filter: { type: "text", quickSearch: true, value: song => song.name },
                render: song => h("div", { class: "song-cell" },
                    h("strong", { title: song.name }, song.name),
                    song.artist ? h("small", { class: "show-sm" }, song.artist) : null)
            },
            {
                id: "artist",
                label: "Artist",
                className: "artist-column",
                hideOnMobile: true,
                sortValue: song => (song.artist || "").toLowerCase(),
                filter: { type: "text", quickSearch: true, value: song => song.artist },
                render: (song, tools) => song.artist
                    ? h("button", {
                        type: "button",
                        class: "cell-link",
                        title: "Only show " + song.artist,
                        onClick: () => tools.setFilter("artist", song.artist)
                    }, song.artist)
                    : h("span", { class: "muted" }, "-")
            },
            {
                id: "year",
                label: "Year",
                className: "year-column",
                hideOnMobile: true,
                sortValue: song => song.releaseYear || 0,
                filter: { type: "number", value: song => song.releaseYear || null },
                render: song => song.releaseYear > 0 ? String(song.releaseYear) : h("span", { class: "muted" }, "-")
            },
            {
                id: "tags",
                label: "Tags",
                className: "tags-column",
                hideOnMobile: true,
                sortValue: song => (song.tags || []).join(", ").toLowerCase(),
                filter: { type: "tags", quickSearch: true, value: song => song.tags || [] },
                render: (song, tools) => h(TagChips, {
                    tags: song.tags,
                    onPick: tag => tools.setFilter("tags", appendTagFilter(tools.filters.tags, tag))
                })
            },
            {
                id: "length",
                label: "Length",
                className: "duration-column",
                sortValue: song => song.durationMs || 0,
                filter: { type: "duration", value: song => (song.durationMs || 0) / 1000 },
                render: song => formatTime(song.durationMs)
            },
            {
                id: "action",
                label: "",
                className: "action-column",
                render: song => this.renderRequestAction(song)
            }
        ];
    }

    // Data
    async poll(generation) {
        let since = null;
        let failures = 0;

        while (generation === this.pollGeneration) {
            try {
                const query = since == null ? "" : "?since=" + since + "&timeoutMs=" + LONG_POLL_MS;
                const state = await requestJson(PUBLIC_API + "/state" + query, { requesterId: this.requesterId });
                if (generation !== this.pollGeneration) return;

                failures = 0;
                since = state.version;
                this.applyState(state);

                if (state.enabled && state.catalogSignature !== this.state.catalog?.signature) {
                    await this.loadCatalog();
                }
            } catch (error) {
                if (generation !== this.pollGeneration) return;
                failures++;
                since = null;
                this.setState({
                    connectionState: "reconnecting",
                    error: isTransient(error) ? null : (error.message || String(error))
                });
                await sleep(Math.min(15000, 1000 * failures));
            }
        }
    }

    applyState(state) {
        const status = new Map();
        const you = state.you || {};
        const limits = state.limits || {};

        for (const item of state.queue || []) {
            status.set(item.songId, {
                kind: item.mine ? "mine" : "queued",
                label: (item.mine ? "Yours · #" : "Queued · #") + item.position
            });
        }
        for (const cooldown of state.songCooldowns || []) {
            if (!status.has(cooldown.songId)) {
                status.set(cooldown.songId, {
                    kind: "cooldown",
                    label: "Again in " + formatWait(cooldown.availableInSeconds)
                });
            }
        }
        if (state.nowPlaying?.songId != null) {
            status.set(state.nowPlaying.songId, { kind: "playing", label: "Playing" });
        }

        this.songStatus = status;
        const cooldownIds = (state.songCooldowns || []).map(item => item.songId).sort((a, b) => a - b);
        const cooldownKey = cooldownIds.join(",");
        if (cooldownKey !== this.cooldownKey) {
            this.cooldownKey = cooldownKey;
            this.cooldownIds = new Set(cooldownIds);
        }
        this.youBlocked =
            !state.accepting ? "Requests are paused" :
                you.pending >= limits.maxPendingPerRequester ? "You reached your request limit" :
                    null;

        this.setState({
            state,
            stateReceivedAt: Date.now(),
            connectionState: "online"
        });
    }

    async loadCatalog() {
        try {
            const catalog = await requestJson(PUBLIC_API + "/catalog", { requesterId: this.requesterId });
            this.setState({ catalog });
        } catch (error) {
            if (error.status === 403) return; // closed between the two calls
            throw error;
        }
    }

    async refreshNow() {
        try {
            const state = await requestJson(PUBLIC_API + "/state", { requesterId: this.requesterId });
            this.applyState(state);
        } catch {
            // The long-poll will catch up.
        }
    }

    // Actions
    async requestSong(song) {
        this.setState({ busySongId: song.songId, error: null });
        try {
            const item = await postJson(
                PUBLIC_API + "/requests",
                { songId: song.songId, nickname: this.state.nickname.trim() || null },
                { requesterId: this.requesterId });
            const eta = this.queueEta(this.state.state || {}, item);
            pushToast(this, "“" + item.name + "” added · #" + item.position + (eta ? " · " + eta : ""), "success");
            await this.refreshNow();
        } catch (error) {
            this.setState({ error: error.message || String(error) });
        } finally {
            this.setState({ busySongId: null });
        }
    }

    async cancelRequest(item) {
        this.setState({ busyRequestId: item.requestId, error: null });
        try {
            await postJson(PUBLIC_API + "/requests/cancel", { requestId: item.requestId }, { requesterId: this.requesterId });
            pushToast(this, "Removed “" + item.name + "”.");
            await this.refreshNow();
        } catch (error) {
            this.setState({ error: error.message || String(error) });
        } finally {
            this.setState({ busyRequestId: null });
        }
    }

    async moveOwnRequest(item, direction) {
        this.setState({ busyRequestId: item.requestId, error: null });
        try {
            await postJson(PUBLIC_API + "/requests/move", { requestId: item.requestId, direction }, { requesterId: this.requesterId });
            await this.refreshNow();
        } catch (error) {
            this.setState({ error: error.message || String(error) });
        } finally {
            this.setState({ busyRequestId: null });
        }
    }

    async vote(item) {
        this.setState({ busyRequestId: item.requestId, error: null });
        try {
            await postJson(PUBLIC_API + "/requests/vote", { requestId: item.requestId }, { requesterId: this.requesterId });
            pushToast(this, item.votedByMe ? "Vote taken back." : "Voted for “" + item.name + "”.");
            await this.refreshNow();
        } catch (error) {
            this.setState({ error: error.message || String(error) });
        } finally {
            this.setState({ busyRequestId: null });
        }
    }

    setNickname(value) {
        this.setState({ nickname: value });
        storageSet(localStorage, NICKNAME_KEY, value.trim());
    }

    setHideCooldown(value) {
        this.setState({ hideCooldown: value });
        storageSet(localStorage, HIDE_COOLDOWN_KEY, value ? "1" : "");
    }

    /**
     * Catalog songs to show. Recomputed only when the catalog, the songs on cooldown or the
     * toggle change, so the table keeps its cached sort/filter between polls.
     */
    visibleCatalogSongs() {
        const songs = this.state.catalog?.songs || [];
        const hide = this.state.hideCooldown && this.cooldownIds.size > 0;
        const view = this.catalogView;
        if (view && view.songs === songs && view.hide === hide && (!hide || view.cooldownKey === this.cooldownKey)) {
            return view.visible;
        }

        const visible = hide ? songs.filter(song => !this.cooldownIds.has(song.songId)) : songs;
        this.catalogView = { songs, hide, cooldownKey: this.cooldownKey, visible };
        return visible;
    }

    renderCooldownToggle() {
        const count = this.cooldownIds.size;
        return h("label", {
            class: "toggle-field hide-cooldown-toggle",
            title: "Hide songs that played recently and can't be requested yet"
        },
            h("input", {
                type: "checkbox",
                checked: this.state.hideCooldown,
                onChange: event => this.setHideCooldown(event.currentTarget.checked)
            }),
            h("span", null, "Hide recently played"),
            count ? h("span", { class: "filter-count" }, count) : null);
    }

    setFilter(columnId, value) {
        const filters = { ...this.state.filters, [columnId]: value };
        if (!value) delete filters[columnId];
        this.setState({ filters });
        writeFiltersToUrl(this.columns, filters, this.state.quickSearch);
    }

    setQuickSearch(value) {
        this.setState({ quickSearch: value });
        writeFiltersToUrl(this.columns, this.state.filters, value);
    }

    clearFilters() {
        this.setState({ filters: {}, quickSearch: "" });
        writeFiltersToUrl(this.columns, {}, "");
    }

    setSort(columnId) {
        if (this.state.sortColumn === columnId) {
            if (!this.state.sortAscending) this.setState({ sortColumn: null, sortAscending: true });
            else this.setState({ sortAscending: false });
        } else {
            this.setState({ sortColumn: columnId, sortAscending: true });
        }
    }

    // Rendering
    renderRequestAction(song) {
        const state = this.state.state;
        const status = this.songStatus.get(song.songId);
        if (status) {
            return h("span", { class: "song-status status-" + status.kind }, status.label);
        }

        const maxSeconds = state?.limits?.maxSongDurationSeconds || 0;
        if (maxSeconds > 0 && song.durationMs > maxSeconds * 1000) {
            return h("span", { class: "song-status status-cooldown", title: "Longer than " + formatTime(maxSeconds * 1000) }, "Too long");
        }

        const cooldown = this.cooldownSecondsLeft();
        const blocked = this.youBlocked || (cooldown > 0 ? "Wait " + formatWait(cooldown) : null);
        const busy = this.state.busySongId === song.songId;

        return h("button", {
            type: "button",
            class: "request-button",
            disabled: !!blocked || this.state.busySongId != null,
            title: blocked || "Add to the queue",
            onClick: () => this.requestSong(song)
        }, busy ? "Adding..." : "+ Request");
    }

    cooldownSecondsLeft() {
        const seconds = this.state.state?.you?.cooldownSeconds || 0;
        if (seconds <= 0) return 0;
        const elapsed = (this.state.clock - this.state.stateReceivedAt) / 1000;
        return Math.max(0, Math.ceil(seconds - elapsed));
    }

    /** When a queued request should start, in words; null when the performer hides start times. */
    queueEta(state, item) {
        if (state.showStartTimes === false) return null;
        if (state.queueOrder === "Random" && !item.pinned) return "random draw";
        return formatStartsIn(item.startsInMs);
    }

    renderQueueRules(state) {
        const limits = state.limits || {};
        const notes = [];
        if (state.queueOrder === "Fair") notes.push("Fair order: one song per person per round.");
        if (state.queueOrder === "Random") notes.push("The next song is drawn at random.");
        if (limits.allowVoting) {
            notes.push("Vote for the song you want next (one vote each): the most voted song with at least "
                + limits.votesToPlayNext + " votes plays next. Votes reset when a song starts.");
        }
        return notes.length ? h("p", { class: "muted small queue-rules" }, notes.join(" ")) : null;
    }

    renderQueue(state) {
        const queue = state.queue || [];
        const limits = state.limits || {};
        const canReorder = limits.allowReorderOwnRequests && state.queueOrder !== "Random";
        const mineIds = queue.filter(item => item.mine).map(item => item.requestId);
        return h("section", { class: "card queue-card" },
            h("div", { class: "section-heading" },
                h("div", null,
                    h("p", { class: "eyebrow" }, "UP NEXT"),
                    h("h2", null, "Request queue")),
                h("span", { class: "queue-count" }, queue.length + " / " + limits.maxQueueSize)),
            this.renderQueueRules(state),
            queue.length
                ? h("ol", { class: "queue-list" },
                    queue.map(item => this.renderQueueItem(state, item, mineIds, canReorder)))
                : h("p", { class: "empty" }, "Nothing queued yet. Be the first!")
        );
    }

    /**
     * One queued request in two lines: position, song and ETA, then "artist · by name". On the right,
     * one control: the vote pill on other people's requests, or a ⋯ menu (move, cancel) on your own.
     */
    renderQueueItem(state, item, mineIds, canReorder) {
        const limits = state.limits || {};
        const busy = this.state.busyRequestId === item.requestId;
        const eta = this.queueEta(state, item);
        const voting = !!limits.allowVoting;
        const movable = item.mine && canReorder && mineIds.length > 1;
        const cancelable = item.mine && limits.allowCancelOwnRequests;

        let control = null;
        if (item.mine && (movable || cancelable)) {
            control = this.renderQueueMenu(item, mineIds, movable, cancelable, busy);
        } else if (voting && !item.mine) {
            control = h("button", {
                type: "button",
                class: "vote-button" + (item.votedByMe ? " voted" : ""),
                title: item.votedByMe ? "Take your vote back" : "Vote for this song to play next",
                "aria-pressed": item.votedByMe ? "true" : "false",
                disabled: busy,
                onClick: () => this.vote(item)
            }, "▲ " + (item.votes || 0));
        }

        return h("li", { key: item.requestId, class: "queue-item" + (item.mine ? " mine" : "") },
            h("span", { class: "queue-position", title: item.pinned ? "Picked by the performer: plays next" : null },
                item.pinned ? "📌" : item.position),
            h("div", { class: "queue-text" },
                h("div", { class: "queue-title-row" },
                    h("strong", { title: item.name }, item.name),
                    eta ? h("span", { class: "queue-eta" }, eta) : null),
                item.artist ? h("span", { class: "queue-artist", title: item.artist }, item.artist) : null,
                h("span", { class: "queue-requester", title: "Requested by " + (item.mine ? "you" : item.requestedBy) },
                    h("span", { class: "queue-requester-name" }, "by ", h("b", null, item.mine ? "you" : item.requestedBy)),
                    // Your own request can't be voted for by you, but you see how it is doing.
                    voting && item.mine && item.votes > 0
                        ? h("span", { class: "queue-own-votes", title: "Votes from other people" }, "▲ " + item.votes)
                        : null)),
            control ? h("div", { class: "queue-control" }, control) : null);
    }

    renderQueueMenu(item, mineIds, movable, cancelable, busy) {
        const open = this.state.queueMenuId === item.requestId;
        const position = this.state.queueMenuPosition || {};
        const run = action => {
            this.closeQueueMenu();
            action();
        };
        return h("div", { class: "queue-menu-anchor" },
            h("button", {
                type: "button",
                class: "queue-menu-button" + (open ? " open" : ""),
                title: "Your request: move or cancel",
                "aria-label": "Request options",
                "aria-haspopup": "menu",
                "aria-expanded": open ? "true" : "false",
                disabled: busy,
                onClick: event => this.toggleQueueMenu(item.requestId, event.currentTarget)
            }, "⋯"),
            open
                ? h("div", {
                    class: "queue-menu",
                    role: "menu",
                    style: {
                        right: position.right + "px",
                        top: position.top != null ? position.top + "px" : "auto",
                        bottom: position.bottom != null ? position.bottom + "px" : "auto"
                    }
                },
                    movable
                        ? h("button", {
                            type: "button",
                            role: "menuitem",
                            title: "Play this one before your previous request",
                            disabled: item.pinned || mineIds[0] === item.requestId,
                            onClick: () => run(() => this.moveOwnRequest(item, -1))
                        }, h("span", { class: "queue-menu-icon" }, "↑"), "Play earlier")
                        : null,
                    movable
                        ? h("button", {
                            type: "button",
                            role: "menuitem",
                            title: "Play this one after your next request",
                            disabled: item.pinned || mineIds[mineIds.length - 1] === item.requestId,
                            onClick: () => run(() => this.moveOwnRequest(item, 1))
                        }, h("span", { class: "queue-menu-icon" }, "↓"), "Play later")
                        : null,
                    cancelable
                        ? h("button", {
                            type: "button",
                            role: "menuitem",
                            class: "danger",
                            onClick: () => run(() => this.cancelRequest(item))
                        }, h("span", { class: "queue-menu-icon" }, "✕"), "Cancel request")
                        : null)
                : null);
    }

    renderYou(state) {
        const you = state.you || {};
        const limits = state.limits || {};
        const cooldown = this.cooldownSecondsLeft();
        return h("section", { class: "card you-card" },
            h("label", { class: "field" },
                h("span", null, "Your name ", h("em", null, "(optional)")),
                h("input", {
                    type: "text",
                    maxlength: 24,
                    placeholder: you.defaultName || "Guest",
                    value: this.state.nickname,
                    onInput: event => this.setNickname(event.currentTarget.value)
                })),
            h("div", { class: "you-stats" },
                h("span", null, h("b", null, you.pending || 0), " / ", limits.maxPendingPerRequester, " requests"),
                cooldown > 0 ? h("span", { class: "you-wait" }, "next in " + formatWait(cooldown)) : null),
            h("p", { class: "muted small" },
                "Shown next to your requests. ",
                limits.songCooldownMinutes > 0
                    ? "Songs can be requested again " + limits.songCooldownMinutes + " min after they play."
                    : null)
        );
    }

    render() {
        const { state, catalog } = this.state;
        // No top bar: this is the only page the public sees; the connection status is on the now-playing card.
        if (!state) {
            return h("div", null,
                h("main", { class: "page request-page" },
                    h(ErrorBanner, { message: this.state.error, onDismiss: () => this.setState({ error: null }) }),
                    h("div", { class: "card loading" }, "Connecting...")));
        }

        if (!state.enabled) {
            return h("div", null,
                h("main", { class: "page request-page" },
                    h("section", { class: "card closed-card" },
                        h("div", { class: "closed-icon", "aria-hidden": "true" }, "♪"),
                        h("h1", null, "Requests are closed"),
                        h("p", { class: "muted" }, "The performer is not taking requests right now. This page updates by itself when they open."))));
        }

        return h("div", null,
            h("main", { class: "page request-page" },
                h(Toasts, { toasts: this.state.toasts }),
                h(ErrorBanner, { message: this.state.error, onDismiss: () => this.setState({ error: null }) }),
                !state.accepting
                    ? h("div", { class: "info-banner" }, h("strong", null, "Requests are paused."), h("span", null, " You can still browse; requests reopen soon."))
                    : null,
                state.location
                    ? h("div", { class: "location-banner" },
                        h("span", { class: "location-icon", "aria-hidden": "true" }, "📍"),
                        h("span", { class: "location-label" }, "Live at"),
                        h("strong", { class: "location-text" }, state.location))
                    : null,

                h(NowPlayingPanel, {
                    nowPlaying: state.nowPlaying,
                    receivedAt: this.state.stateReceivedAt,
                    clock: this.state.clock,
                    connectionState: this.state.connectionState
                }),

                h("div", { class: "request-layout" },
                    h("section", { class: "card catalog-card" },
                        h("div", { class: "section-heading" },
                            h("div", null,
                                h("p", { class: "eyebrow" }, "SONG LIST"),
                                h("h2", null, state.playlistName || "Playlist")),
                            state.limits?.songCooldownMinutes > 0 ? this.renderCooldownToggle() : null),
                        catalog
                            ? h(SongTable, {
                                songs: this.visibleCatalogSongs(),
                                columns: this.columns,
                                viewKey: catalog.signature,
                                renderKey: state.version + ":" + (this.state.busySongId ?? "") + ":" + this.cooldownSecondsLeft(),
                                rowKey: song => song.songId,
                                rowClass: song => this.songStatus.get(song.songId)?.kind === "playing" ? "loaded" : "",
                                filters: this.state.filters,
                                quickSearch: this.state.quickSearch,
                                sortColumn: this.state.sortColumn,
                                sortAscending: this.state.sortAscending,
                                tableClass: "request-table",
                                rowHeight: 54,
                                searchPlaceholder: "Search song, artist or tag...",
                                emptyText: this.state.hideCooldown && catalog.songs.length
                                    ? "Every song played recently. Untick “Hide recently played” to see them."
                                    : "This playlist is empty.",
                                onSort: columnId => this.setSort(columnId),
                                onFilterChange: (columnId, value) => this.setFilter(columnId, value),
                                onQuickSearchChange: value => this.setQuickSearch(value),
                                onClearFilters: () => this.clearFilters()
                            })
                            : h("div", { class: "loading" }, "Loading songs...")),

                    h("aside", { class: "request-sidebar" },
                        this.renderYou(state),
                        this.renderQueue(state))
                )
            ));
    }
}

const root = document.getElementById("app");
render(h(RequestPage), root);
