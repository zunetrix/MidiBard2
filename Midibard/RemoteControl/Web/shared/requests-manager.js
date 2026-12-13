import { Component, h } from "/vendor/preact/index.js";

import { formatAgo, formatStartsIn, formatTime, startedToast } from "/shared/format.js";

/** Rule fields shown in the settings form (maxSongMinutes is edited in minutes, stored in seconds). */
const SETTING_FIELDS = [
    { key: "maxPendingPerRequester", label: "Requests per person", help: "Pending requests one browser can hold.", min: 1, max: 50 },
    { key: "maxPendingPerAddress", label: "Requests per network", help: "Pending requests one IP address can hold. 0 = no limit.", min: 0, max: 200 },
    { key: "maxQueueSize", label: "Queue size", help: "Total pending requests.", min: 1, max: 500 },
    { key: "requestCooldownSeconds", label: "Wait between requests (s)", help: "How long one person waits before the next request. 0 = no wait.", min: 0, max: 3600 },
    { key: "songCooldownMinutes", label: "Replay cooldown (min)", help: "A song that just played can't be requested again for this long. 0 = off.", min: 0, max: 1440 },
    { key: "maxSongMinutes", label: "Longest song (min)", help: "Songs longer than this can't be requested. 0 = no limit.", min: 0, max: 360, step: 0.5 },
    { key: "votesToPlayNext", label: "Votes to play next", help: "With voting on: votes a request needs before it jumps ahead of the queue order.", min: 2, max: 50 }
];

const QUEUE_ORDERS = [
    { value: "Arrival", label: "Arrival", help: "First come, first served." },
    { value: "Fair", label: "Fair (one per person)", help: "One song per person per round: someone with five requests does not hold up everyone else." },
    { value: "Random", label: "Random", help: "The next request is drawn at random." }
];

const QUEUE_PAUSE_HELP =
    "Queue running: a request starts on its own when nothing is playing and plays after the current song, "
    + "in every play mode (even Single). Next also takes the next request.\n\n"
    + "Queue paused: nothing starts on its own. After a song the play mode decides (or playback stops with "
    + "\u201cPlay only requests\u201d), and Next follows the playlist. Play songs outside the queue, or load a request "
    + "by hand with its play button.\n\n"
    + "New requests are still accepted. The public page shows no pause, it only hides the start times.";

function toForm(settings) {
    return {
        ...settings,
        maxSongMinutes: settings.maxSongDurationSeconds > 0
            ? Math.round(settings.maxSongDurationSeconds / 30) / 2
            : 0
    };
}

function fromForm(form) {
    const settings = { ...form };
    settings.maxSongDurationSeconds = Math.round((Number(form.maxSongMinutes) || 0) * 60);
    delete settings.maxSongMinutes;
    for (const field of SETTING_FIELDS) {
        if (field.key !== "maxSongMinutes") settings[field.key] = Math.round(Number(form[field.key]) || 0);
    }
    return settings;
}

/**
 * Full song-request management (status, share links, queue, rules) for the controller's
 * "Song requests" tab. Server calls go through `onAction(name, path, payload, options)`,
 * which the controller runs with its token, busy state, errors and toasts.
 */
export class RequestsManager extends Component {
    state = { form: null, dirty: false, clock: Date.now() };
    ticker = null;

    static getDerivedStateFromProps(props, state) {
        // Follow server settings unless the user is editing the form.
        if (props.requests?.settings && (!state.form || !state.dirty)) {
            return { form: toForm(props.requests.settings), dirty: false };
        }
        return null;
    }

    componentDidMount() {
        this.ticker = setInterval(() => this.setState({ clock: Date.now() }), 15000);
    }

    componentWillUnmount() {
        if (this.ticker) clearInterval(this.ticker);
    }

    act(name, path, payload, toast) {
        return this.props.onAction(name, "/requests" + path, payload, { toast });
    }

    /** Open / pause toggles change one field and keep unsaved form edits. */
    toggle(key, value, toast) {
        const settings = { ...fromForm(toForm(this.props.requests.settings)), [key]: value };
        const keepForm = this.state.dirty ? { ...this.state.form, [key]: value } : null;
        return Promise.resolve(this.act("request-settings", "/settings", settings, toast)).then(() => {
            if (keepForm) this.setState({ form: keepForm, dirty: true });
        });
    }

    async saveRules() {
        await this.act("request-settings", "/settings", fromForm(this.state.form), "Rules saved.");
        this.setState({ dirty: false });
    }

    copy(text) {
        navigator.clipboard?.writeText(text).then(
            () => this.props.onToast?.("Link copied."),
            () => window.prompt("Copy this link:", text));
    }

    updateForm(key, value) {
        this.setState(state => ({ form: { ...state.form, [key]: value }, dirty: true }));
    }

    renderStatus(requests) {
        const settings = requests.settings;
        const queue = requests.queue || [];
        const totalMs = queue.reduce((sum, item) => sum + (item.durationMs || 0), 0);
        const people = new Set(queue.map(item => item.requesterTag)).size;
        const status = !settings.enabled ? "off" : settings.acceptingRequests ? "open" : "paused";
        const busy = this.props.busy;

        return h("section", { class: "card admin-status" },
            h("div", { class: "admin-status-main" },
                h("span", { class: "status-pill status-" + status },
                    status === "open" ? "● Open" : status === "paused" ? "❚❚ Paused" : "○ Off"),
                settings.enabled && settings.queuePaused
                    ? h("span", { class: "status-pill status-paused", title: "Requests are kept but don't play." }, "❚❚ Queue paused")
                    : null,
                h("div", null,
                    h("h2", null, "Song requests"),
                    h("p", { class: "muted" },
                        status === "off"
                            ? "The public page shows “Requests are closed”."
                            : status === "paused"
                                ? "People can browse but not add songs."
                                : "Anyone with the link can request songs from " + (requests.playlistName || "the active playlist") + ". " +
                                    (settings.requestsOnly
                                        ? "Only requests play: playback stops when the queue is empty."
                                        : "Requests play before the playlist, then it resumes.")))),
            h("div", { class: "admin-status-actions" },
                h("button", {
                    type: "button",
                    class: settings.enabled ? "" : "primary",
                    disabled: busy,
                    onClick: () => this.toggle("enabled", !settings.enabled,
                        settings.enabled ? "Requests turned off." : "Requests are open.")
                }, settings.enabled ? "Turn off" : "Open requests"),
                settings.enabled
                    ? h("button", {
                        type: "button",
                        disabled: busy,
                        title: "Paused requests: the page stays online but nobody can add songs. The queue keeps playing.",
                        onClick: () => this.toggle("acceptingRequests", !settings.acceptingRequests,
                            settings.acceptingRequests ? "Requests paused." : "Requests resumed.")
                    }, settings.acceptingRequests ? "Pause requests" : "Resume requests")
                    : null,
                settings.enabled
                    ? h("button", {
                        type: "button",
                        disabled: busy,
                        title: QUEUE_PAUSE_HELP,
                        onClick: () => this.toggle("queuePaused", !settings.queuePaused,
                            settings.queuePaused ? "Queue resumed." : "Queue paused after the current song.")
                    }, settings.queuePaused ? "Resume queue" : "Pause queue")
                    : null),
            h("div", { class: "admin-stats" },
                h("div", null, h("b", null, queue.length), h("span", null, "in queue")),
                h("div", null, h("b", null, formatTime(totalMs)), h("span", null, "queued time")),
                h("div", null, h("b", null, people), h("span", null, people === 1 ? "person" : "people"))),
            h("div", { class: "admin-playback-toggles" },
                h("label", { class: "toggle-field", title: "When the queue is empty or paused, stop after each song instead of continuing the playlist." },
                    h("input", {
                        type: "checkbox",
                        checked: !!settings.requestsOnly,
                        disabled: busy,
                        onChange: event => this.toggle("requestsOnly", event.currentTarget.checked,
                            event.currentTarget.checked ? "Only requests will play." : "The playlist continues after requests.")
                    }),
                    h("span", null, "Play only requests"))),
            settings.enabled
                ? h("p", { class: "muted" },
                    settings.queuePaused
                        ? "Queue paused: nothing plays on its own and Next follows the playlist. Load requests with ▶ in the queue. The public page shows no pause, only no start times."
                        : "Queue running: requests start on their own when nothing plays, and play after the current song in every play mode.")
                : null,
            this.renderOrder(settings)
        );
    }

    renderOrder(settings) {
        const busy = this.props.busy;
        const order = QUEUE_ORDERS.find(item => item.value === settings.queueOrder) || QUEUE_ORDERS[0];
        return h("div", { class: "admin-order" },
            h("label", { class: "toggle-field", title: order.help + " Changing the order rearranges the pending requests." },
                h("span", null, "Order"),
                h("select", {
                    value: order.value,
                    disabled: busy,
                    onChange: event => {
                        const value = event.currentTarget.value;
                        const label = QUEUE_ORDERS.find(item => item.value === value)?.label || value;
                        this.toggle("queueOrder", value, "Queue order: " + label + ".");
                    }
                }, QUEUE_ORDERS.map(item => h("option", { key: item.value, value: item.value, title: item.help }, item.label)))),
            order.value !== "Random"
                ? h("button", {
                    type: "button",
                    disabled: busy,
                    title: "Rearrange now: one song per person per round (pinned songs stay on top).",
                    onClick: () => this.act("request-rebalance", "/rebalance", {}, "Queue rearranged.")
                }, "Rebalance")
                : null,
            h("label", {
                class: "toggle-field",
                title: "People vote for the request that plays next (one vote each). The most voted request with at least "
                    + settings.votesToPlayNext + " votes goes first; votes reset when a request starts."
            },
                h("input", {
                    type: "checkbox",
                    checked: !!settings.allowVoting,
                    disabled: busy,
                    onChange: event => this.toggle("allowVoting", event.currentTarget.checked,
                        event.currentTarget.checked ? "Voting is on." : "Voting is off.")
                }),
                h("span", null, "Voting")));
    }

    renderRestored(requests) {
        const restored = requests.restored;
        if (!restored) return null;
        const busy = this.props.busy;
        const savedAt = new Date(restored.savedAt);
        return h("section", { class: "info-banner restored-banner" },
            h("p", null,
                h("strong", null, "Queue restored from the last session: "),
                restored.count + (restored.count === 1 ? " request" : " requests")
                    + " (saved " + (isNaN(savedAt) ? restored.savedAt : savedAt.toLocaleString()) + "). It waits until you keep it or start a new one."),
            h("button", {
                type: "button",
                class: "primary",
                disabled: busy,
                onClick: () => this.act("request-keep", "/keep-restored", {}, "Restored queue kept.")
            }, "Continue this queue"),
            h("button", {
                type: "button",
                disabled: busy,
                onClick: () => this.act("request-reset", "/reset", {}, "Started a new queue.")
            }, "Start a new queue"));
    }

    renderQueue(requests) {
        const queue = requests.queue || [];
        const { busy, canLoad } = this.props;
        const loadHint = canLoad ? null : "Stop the current song first (Next also plays requests first).";
        const settings = requests.settings;
        const voting = !!settings.allowVoting;

        return h("section", { class: "card admin-queue" },
            h("div", { class: "section-heading" },
                h("div", null,
                    h("p", { class: "eyebrow" }, "QUEUE"),
                    h("h2", null, "Pending requests")),
                h("div", { class: "row-actions" },
                    h("button", {
                        type: "button",
                        class: "danger-button",
                        disabled: busy,
                        title: "Drop the pending requests, votes and every song and requester cooldown. Bans and settings stay.",
                        onClick: () => {
                            if (window.confirm("Start a new queue? Pending requests, votes and cooldowns are dropped.")) {
                                this.act("request-reset", "/reset", {}, "Started a new queue.");
                            }
                        }
                    }, "New queue"),
                    h("button", {
                        type: "button",
                        class: "danger-button",
                        disabled: busy || !queue.length,
                        onClick: () => {
                            if (window.confirm("Remove every pending request?")) {
                                this.act("request-clear", "/clear", {}, "Queue cleared.");
                            }
                        }
                    }, "Clear all"))),
            queue.length
                ? h("div", { class: "admin-table-wrap" },
                    h("table", { class: "admin-table" },
                        h("thead", null, h("tr", null,
                            h("th", null, "#"),
                            h("th", null, "Song"),
                            h("th", null, "Requested by"),
                            h("th", { class: "hide-sm" }, "Address"),
                            h("th", { class: "hide-sm" }, "When"),
                            voting ? h("th", null, "Votes") : null,
                            h("th", null, "Starts"),
                            h("th", { class: "action-column" }, ""))),
                        h("tbody", null, queue.map((item, index) => h("tr", { key: item.requestId },
                            h("td", { class: "number-column", title: item.pinned ? "Pinned: plays next, before votes and the queue order" : null },
                                item.pinned ? "📌" : item.position),
                            h("td", { class: "name-column" },
                                h("strong", { title: item.name }, item.name),
                                h("small", null, (item.artist || "-") + " · " + formatTime(item.durationMs))),
                            h("td", null,
                                item.requestedBy,
                                h("small", { class: "requester-tag", title: "Same tag = same browser" }, "#" + item.requesterTag)),
                            h("td", { class: "hide-sm muted" }, item.clientAddress),
                            h("td", { class: "hide-sm muted" }, formatAgo(item.requestedAt, this.state.clock)),
                            voting ? h("td", null, item.votes || "-") : null,
                            h("td", null,
                                settings.queuePaused ? "paused"
                                    : requests.restored ? "on hold"
                                    : settings.queueOrder === "Random" && !item.pinned ? "random"
                                        : formatStartsIn(item.startsInMs)),
                            h("td", { class: "action-column" },
                                h("div", { class: "row-actions" },
                                    h("button", {
                                        type: "button",
                                        class: "play-button",
                                        title: loadHint || "Load and start now (ensemble ready check when you lead the party, otherwise solo)",
                                        disabled: busy || !canLoad,
                                        onClick: () => this.act("request-play", "/load",
                                            { requestId: item.requestId, play: true }, result => startedToast(result, item.name))
                                    }, "▶ Play"),
                                    h("button", {
                                        type: "button",
                                        title: loadHint || "Load only (then use Play or Ensemble)",
                                        disabled: busy || !canLoad,
                                        onClick: () => this.act("request-load", "/load",
                                            { requestId: item.requestId, play: false }, "Loaded “" + item.name + "”.")
                                    }, "Load"),
                                    h("button", {
                                        type: "button",
                                        title: "Play next (pinned: before votes and the queue order)",
                                        disabled: busy || item.pinned,
                                        onClick: () => this.act("request-move", "/move", { requestId: item.requestId, toIndex: 0 })
                                    }, "⤒"),
                                    h("button", {
                                        type: "button",
                                        title: "Move up",
                                        disabled: busy || index === 0,
                                        onClick: () => this.act("request-move", "/move", { requestId: item.requestId, toIndex: index - 1 })
                                    }, "↑"),
                                    h("button", {
                                        type: "button",
                                        title: "Move down",
                                        disabled: busy || index === queue.length - 1,
                                        onClick: () => this.act("request-move", "/move", { requestId: item.requestId, toIndex: index + 1 })
                                    }, "↓"),
                                    h("button", {
                                        type: "button",
                                        class: "danger-button",
                                        title: "Remove",
                                        disabled: busy,
                                        onClick: () => this.act("request-remove", "/remove",
                                            { requestId: item.requestId }, "Removed “" + item.name + "”.")
                                    }, "✕")))
                        )))))
                : h("p", { class: "empty" },
                    requests.settings.enabled
                        ? "No pending requests. Share the request page to get some."
                        : "Requests are turned off."));
    }

    renderLinks(requests) {
        const links = requests.links || {};
        const row = (label, url, hint) => h("div", { class: "share-row" },
            h("div", { class: "share-text" },
                h("span", null, label),
                url ? h("code", null, url) : h("em", { class: "muted" }, hint)),
            url
                ? h("div", { class: "share-actions" },
                    h("button", { type: "button", onClick: () => this.copy(url) }, "Copy"),
                    h("a", { class: "button-link", href: url, target: "_blank", rel: "noopener" }, "Open"))
                : null);

        return h("section", { class: "card share-card" },
            h("p", { class: "eyebrow" }, "SHARE THE REQUEST PAGE"),
            row("Public link", links.publicUrl, "Enable the tunnel in MidiBard settings to get a public link."),
            row("This computer", links.localUrl));
    }

    renderRules() {
        const form = this.state.form;
        if (!form) return null;
        const busy = this.props.busy;

        return h("section", { class: "card admin-settings" },
            h("div", { class: "section-heading" },
                h("div", null,
                    h("p", { class: "eyebrow" }, "RULES"),
                    h("h2", null, "Limits & cooldowns")),
                this.state.dirty ? h("span", { class: "unsaved" }, "Unsaved changes") : null),
            h("form", {
                class: "settings-grid",
                onSubmit: event => { event.preventDefault(); this.saveRules(); }
            },
                SETTING_FIELDS.map(field => h("label", { class: "field", key: field.key },
                    h("span", null, field.label),
                    h("input", {
                        type: "number",
                        min: field.min,
                        max: field.max,
                        step: field.step || 1,
                        value: form[field.key],
                        onInput: event => this.updateForm(field.key, event.currentTarget.value)
                    }),
                    h("small", null, field.help))),
                h("label", { class: "field checkbox-field" },
                    h("input", {
                        type: "checkbox",
                        checked: !!form.allowCancelOwnRequests,
                        onChange: event => this.updateForm("allowCancelOwnRequests", event.currentTarget.checked)
                    }),
                    h("span", null, "People can cancel their own requests")),
                h("label", { class: "field checkbox-field", title: "Only among their own places in the queue: nobody passes anyone else." },
                    h("input", {
                        type: "checkbox",
                        checked: !!form.allowReorderOwnRequests,
                        onChange: event => this.updateForm("allowReorderOwnRequests", event.currentTarget.checked)
                    }),
                    h("span", null, "People can reorder their own requests")),
                h("div", { class: "settings-actions" },
                    h("button", {
                        type: "button",
                        disabled: busy || !this.state.dirty,
                        onClick: () => this.setState({ form: toForm(this.props.requests.settings), dirty: false })
                    }, "Discard"),
                    h("button", { type: "submit", class: "primary", disabled: busy || !this.state.dirty },
                        "Save rules"))));
    }

    render() {
        const requests = this.props.requests;
        if (!requests) {
            return h("section", { class: "card requests-unavailable" },
                h("p", { class: "empty" }, "Song requests are not available in this MidiBard version."));
        }

        return h("div", { class: "requests-manager" },
            this.renderRestored(requests),
            this.renderStatus(requests),
            h("div", { class: "admin-grid" },
                h("div", { class: "admin-main" }, this.renderQueue(requests)),
                h("div", { class: "admin-side" },
                    this.renderLinks(requests),
                    this.renderRules())));
    }
}
