import assert from "node:assert/strict";
import { readCard } from "../foundry-module/bridge.mjs";

const makeCard = (number, title) => ({
    id: `00000000-0000-0000-0000-${String(number).padStart(12, "0")}`,
    title, source: "Player Core", summary: "A rules summary.", url: `https://example.test/rule/${number}`
});
assert.throws(() => readCard({ ...makeCard(1, "Invalid"), url: "javascript:alert(1)" }), /HTTPS/);
assert.throws(() => readCard({ ...makeCard(1, "Invalid"), id: "same" }), /identifier/);
assert.deepEqual(Object.keys(readCard({ ...makeCard(1, "Stand"), transcript: "Private" })),
    ["id", "title", "source", "summary", "url"]);

const callbacks = new Map();
const hooks = { once: (key, handler) => callbacks.set(key, handler), on() {} };
const messages = [];
const journals = [];
const notices = [];
let open;
let app;
let delivery = [];
let poll;
class FakeWindow {
    render() { app = this; this.rendered = true; }
    bringToFront() {}
    element = {
        querySelector(query) {
            return query === "[name=pair-code]" ? { value: "0123456789AB" } : { disabled: false };
        }
    };
}
const documentValue = source => ({
    ...source, getFlag: (scope, key) => source.flags?.[scope]?.[key], testUserPermission: () => true
});
Object.assign(globalThis, {
    Hooks: hooks, CONST: { DOCUMENT_OWNERSHIP_LEVELS: { OBSERVER: 2 } },
    foundry: { applications: { api: {
        ApplicationV2: FakeWindow, DialogV2: { prompt: async () => JSON.stringify(makeCard(7, "Clipboard fallback")) },
        HandlebarsApplicationMixin: value => value
    } } },
    game: {
        user: { isGM: true }, world: { id: "disposable" }, messages, journal: journals,
        keybindings: { register: (_id, _key, value) => { open = value.onDown; } }
    },
    CONFIG: {
        ChatMessage: { documentClass: { create: async source => messages.push(documentValue(source)) } },
        JournalEntry: { documentClass: { create: async source => {
            const parent = documentValue(source);
            parent.pages = [];
            parent.createEmbeddedDocuments = async (_type, pages) => parent.pages.push(...pages.map(documentValue));
            journals.push(parent);
            return parent;
        } } }
    },
    ui: { notifications: { info: value => notices.push(value), error: value => assert.fail(value) } },
    window: { addEventListener() {} },
    document: { createElement: tag => ({
        children: [], textContent: "", append(...elements) { this.children.push(...elements); },
        get outerHTML() { return `<${tag}>${this.textContent.replaceAll("<", "&lt;")}${this.children.map(child => child.outerHTML).join("")}</${tag}>`; }
    }) },
    setTimeout: callback => { poll = callback; return 0; }, clearTimeout() { poll = undefined; },
    fetch: async url => {
        if (url.endsWith("/disconnect"))
            return new Response(null, { status: 204 });
        return Response.json(url.endsWith("/pair") ? { token: "A".repeat(64) } : { cards: delivery });
    }
});

await import("../foundry-module/rules-desk.mjs");
callbacks.get("init")();
open();
const actions = app.constructor.DEFAULT_OPTIONS.actions;
await actions.connect.call(app);
const first = makeCard(1, "Stand");
const second = makeCard(2, "Stride");
const third = makeCard(3, "Reactive Strike");
delivery = [first, second, third].map(card => ({ card, live: true }));
await poll();
const flush = () => new Promise(resolve => setImmediate(resolve));
const gm = await app._prepareContext();
assert.equal(gm.privateCards.length, 3);
assert.equal(gm.autoShare, false);
assert.equal(messages.length, 0);
assert.equal(journals.length, 0);

const publish = (card, destination) => actions.publish.call(app, null, { dataset: { card: card.id, destination } });
publish(first, "chat");
publish(second, "panel");
publish(third, "both");
publish(third, "both");
await flush();
assert.deepEqual(messages.map(message => message.getFlag("rules-desk", "cardId")), [first.id, third.id]);
assert.equal(journals[0].ownership.default, 2);
assert.deepEqual(journals[0].pages.map(page => page.getFlag("rules-desk", "card").id), [second.id, third.id]);

actions.autoShare.call(app);
const automatic = makeCard(4, "Prone");
delivery = [{ card: automatic, live: true }, { card: { ...automatic, id: makeCard(5, "Duplicate").id }, live: true },
    { card: makeCard(6, "Manual"), live: false }];
await poll();
await flush();
assert.equal(messages.length, 2);
assert.equal(journals[0].pages.length, 3);
assert.equal(journals[0].pages.at(-1).getFlag("rules-desk", "card").id, automatic.id);
await actions.disconnect.call(app);
await actions.paste.call(app);
assert.equal((await app._prepareContext()).privateCards.some(card => card.title === "Clipboard fallback"), true);
assert.equal(journals[0].pages.length, 3);
await actions.connect.call(app);
assert.equal((await app._prepareContext()).autoShare, false);

for (const player of [{ isGM: false, id: "player-one" }, { isGM: false, id: "player-two" }]) {
    game.user = player;
    const view = await app._prepareContext();
    assert.deepEqual(view.privateCards, []);
    assert.deepEqual(view.shared.map(card => card.id), [automatic.id, third.id, second.id]);
    publish(first, "both");
    assert.equal(journals[0].pages.length, 3);
}
console.log("PASS module fixture: private queue, three destinations, retry dedupe, session auto-share, and two player views");
