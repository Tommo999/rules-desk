const endpoint = "http://127.0.0.1:42719";

export function readCard(value) {
    if (!value || typeof value.id !== "string"
        || !/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(value.id))
        throw new Error("The card is missing its identifier.");
    const text = (field, maximum) => {
        const entry = value[field];
        if (typeof entry !== "string" || !entry.trim() || entry.length > maximum)
            throw new Error("The card has an invalid title, source, summary, or link.");
        return entry.trim();
    };
    const url = new URL(text("url", 2048));
    if (url.protocol !== "https:" || url.username || url.password)
        throw new Error("Rules Desk links must use HTTPS and contain no credentials.");
    return {
        id: value.id.toLowerCase(),
        title: text("title", 200),
        source: text("source", 200),
        summary: text("summary", 1000),
        url: url.href
    };
}

export class LocalBridge {
    #session;
    #currentWorld;
    #timer;
    #seen = new Set();

    constructor({ world, onCard, onStatus }) {
        this.world = world;
        this.onCard = onCard;
        this.onStatus = onStatus;
    }

    get connected() { return Boolean(this.#session); }

    async connect(code) {
        if (!/^[a-f0-9]{12}$/i.test(code.trim()))
            throw new Error("Enter the 12-character code displayed in Rules Desk.");
        if (this.#session)
            return;
        const world = this.world();
        const result = await this.#request("/pair", { world, code: code.trim() });
        if (!/^[a-f0-9]{64}$/i.test(result.token))
            throw new Error("Rules Desk returned an invalid pairing response.");
        this.#session = result.token;
        this.#currentWorld = world;
        this.#seen.clear();
        this.onStatus("Connected to Rules Desk.");
        this.#schedule();
    }

    async disconnect() {
        const session = this.#session;
        const world = this.#currentWorld;
        this.#reset("Disconnected.");
        if (session) {
            try { await this.#request("/disconnect", { world }, session, true); }
            catch { /* The desktop will expire an unreachable tab. */ }
        }
    }

    #reset(message) {
        clearTimeout(this.#timer);
        this.#session = this.#currentWorld = undefined;
        this.#seen.clear();
        this.onStatus(message);
    }

    #schedule() {
        this.#timer = setTimeout(() => this.#poll(), 1000);
    }

    async #poll() {
        const session = this.#session;
        if (!session)
            return;
        try {
            if (this.world() !== this.#currentWorld) {
                await this.disconnect();
                return;
            }
            const seen = [...this.#seen];
            const result = await this.#request("/poll", { world: this.#currentWorld, seen }, session);
            if (session !== this.#session)
                return;
            for (const id of seen)
                this.#seen.delete(id);
            for (const delivery of result.cards) {
                const card = readCard(delivery.card);
                if (!this.#seen.has(card.id)) {
                    this.#seen.add(card.id);
                    this.onCard(card, delivery.live === true);
                }
            }
            this.#schedule();
        } catch {
            if (session === this.#session)
                this.#reset("Connection ended. Reconnect from the GM window.");
        }
    }

    async #request(path, body, token, keepalive = false) {
        const headers = { "Content-Type": "application/json" };
        if (token)
            headers.Authorization = `Bearer ${token}`;
        let response;
        try {
            response = await fetch(endpoint + path, {
                method: "POST", headers, body: JSON.stringify(body), cache: "no-store", credentials: "omit",
                keepalive, redirect: "error", targetAddressSpace: "loopback", signal: AbortSignal.timeout(5000)
            });
        } catch {
            throw new Error("Cannot reach Rules Desk. Start pairing on the desktop and allow loopback access in this tab, or use Paste card.");
        }
        if (response.status === 401)
            throw new Error("The code or connection expired. Generate a new code on the desktop.");
        if (response.status === 403)
            throw new Error("This Foundry address does not match the address in Rules Desk.");
        if (response.status === 409)
            throw new Error("Another GM tab is paired, or the world has changed.");
        if (!response.ok)
            throw new Error(`Rules Desk returned HTTP ${response.status}.`);
        return response.status === 204 ? null : response.json();
    }
}
