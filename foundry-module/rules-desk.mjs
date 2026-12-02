import { LocalBridge, readCard } from "./bridge.mjs";

const id = "rules-desk";
const journalName = "Rules Desk Shared References";
const pending = new Map();
const autoShared = new Set();
let autoShare = false;
let status = "Disconnected.";
let pairInProgress = false;
let app;
let publishTail = Promise.resolve();

const isGm = () => game.user?.isGM === true;
const journal = () => game.journal.find(entry => entry.getFlag(id, "sharedFeed") === true);
const redraw = () => { if (app?.rendered) void app.render(); };

const bridge = new LocalBridge({
    world: () => game.world.id,
    onStatus(message) {
        status = message;
        if (!bridge.connected) {
            autoShare = false;
            autoShared.clear();
        }
        redraw();
    },
    onCard(card, live) {
        if (!isGm())
            return;
        remember(card);
        if (live && autoShare && !autoShared.has(card.url)) {
            autoShared.add(card.url);
            queuePublish(card, "panel", true);
        }
        redraw();
    }
});

function remember(card) {
    if (!pending.has(card.id))
        pending.set(card.id, card);
    if (pending.size > 50)
        pending.delete(pending.keys().next().value);
}

function makeCardHtml(card) {
    const root = document.createElement("article");
    root.className = "rules-desk-chat-card";
    const source = document.createElement("div");
    source.className = "rules-desk-source";
    source.textContent = card.source;
    const title = document.createElement("a");
    title.textContent = card.title;
    title.href = card.url;
    title.target = "_blank";
    title.rel = "noopener noreferrer";
    const summary = document.createElement("p");
    summary.textContent = card.summary;
    root.append(title, source, summary);
    return root.outerHTML;
}

function queuePublish(card, destination, automatic = false) {
    publishTail = publishTail.then(async () => {
        if (!isGm() || (automatic && (!bridge.connected || !autoShare)))
            return;
        try {
            if (destination !== "panel" && !game.messages.some(message => message.getFlag(id, "cardId") === card.id)) {
                await CONFIG.ChatMessage.documentClass.create({
                    content: makeCardHtml(card), whisper: [],
                    flags: { [id]: { cardId: card.id } }
                });
            }
            if (destination !== "chat") {
                const feed = journal() ?? await CONFIG.JournalEntry.documentClass.create({
                    name: journalName, ownership: { default: CONST.DOCUMENT_OWNERSHIP_LEVELS.OBSERVER },
                    flags: { [id]: { sharedFeed: true } }
                });
                if (!feed.pages.some(page => page.getFlag(id, "card")?.id === card.id)) {
                    await feed.createEmbeddedDocuments("JournalEntryPage", [{
                        name: card.title, type: "text", text: { content: makeCardHtml(card) },
                        flags: { [id]: { card } }
                    }]);
                }
            }
            ui.notifications.info("Rules Desk reference shared.");
        } catch (error) {
            console.warn("Rules Desk publish failed", error);
            ui.notifications.error("Rules Desk could not finish sharing. Check Foundry permissions and try again.");
        }
        redraw();
    });
}

function sharedCards() {
    const feed = journal();
    if (!feed?.testUserPermission(game.user, "OBSERVER"))
        return [];
    return [...feed.pages].reverse().flatMap(page => {
        if (!page.testUserPermission(game.user, "OBSERVER"))
            return [];
        try { return [readCard(page.getFlag(id, "card"))]; }
        catch { return []; }
    }).slice(0, 50);
}

const { ApplicationV2, DialogV2, HandlebarsApplicationMixin } = foundry.applications.api;

class RulesDeskWindow extends HandlebarsApplicationMixin(ApplicationV2) {
    static DEFAULT_OPTIONS = {
        id: "rules-desk-panel",
        classes: ["rules-desk-panel"],
        window: { title: "Rules Desk", icon: "fa-solid fa-book-open", resizable: true },
        position: { width: 450, height: 540 },
        actions: {
            connect: async function () {
                if (!isGm() || pairInProgress)
                    return;
                const input = this.element.querySelector("[name=pair-code]");
                pairInProgress = true;
                const button = this.element.querySelector("[data-action=connect]");
                button.disabled = true;
                try { await bridge.connect(input.value); }
                catch (error) { status = error.message; }
                finally { pairInProgress = false; redraw(); }
            },
            disconnect: function () {
                if (isGm())
                    return bridge.disconnect();
            },
            autoShare: function () {
                if (isGm() && bridge.connected) {
                    autoShare = !autoShare;
                    redraw();
                }
            },
            paste: async function () {
                if (!isGm())
                    return;
                const data = await DialogV2.prompt({
                    window: { title: "Paste Foundry card" },
                    content: '<label for="rules-desk-paste">Card copied from Rules Desk</label><textarea id="rules-desk-paste" name="card" rows="6"></textarea>',
                    ok: { label: "Add to private queue", callback: (_event, button) => button.form.elements.card.value },
                    rejectClose: false
                });
                if (typeof data !== "string")
                    return;
                try {
                    if (data.length > 6000)
                        throw new Error("The pasted card is too large.");
                    remember(readCard(JSON.parse(data)));
                    redraw();
                } catch (error) {
                    ui.notifications.warn("Could not paste a Rules Desk card. Copy it again from Rules Desk.");
                }
            },
            publish: function (_event, target) {
                if (!isGm() || !["chat", "panel", "both"].includes(target.dataset.destination))
                    return;
                const card = pending.get(target.dataset.card);
                if (card)
                    queuePublish(card, target.dataset.destination);
            },
            dismiss: function (_event, target) {
                if (isGm()) {
                    pending.delete(target.dataset.card);
                    redraw();
                }
            }
        }
    };

    static PARTS = { cards: { template: `modules/${id}/window.hbs` } };

    async _prepareContext() {
        const gm = isGm();
        return {
            gm, status, connected: bridge.connected, autoShare,
            privateCards: gm ? [...pending.values()].reverse() : [],
            shared: sharedCards()
        };
    }
}

function openPanel() {
    app ??= new RulesDeskWindow();
    if (app.rendered)
        app.bringToFront();
    else
        void app.render({ force: true });
}

Hooks.once("init", () => {
    game.keybindings.register(id, "open", {
        name: "Open Rules Desk", editable: [{ key: "KeyR", modifiers: ["Alt"] }],
        onDown: () => { openPanel(); return true; }
    });
});

Hooks.on("getSceneControlButtons", controls => {
    const group = controls.tokens ?? Object.values(controls).find(control => control.tools && control.visible !== false);
    if (group?.tools) {
        group.tools.rulesDesk = {
            name: "rulesDesk", title: "Rules Desk", icon: "fa-solid fa-book-open",
            order: Object.keys(group.tools).length, button: true, visible: true, onChange: () => openPanel()
        };
    }
});

for (const event of ["createJournalEntry", "deleteJournalEntry", "createJournalEntryPage", "updateJournalEntryPage", "deleteJournalEntryPage"]) {
    Hooks.on(event, document => {
        if ((document.parent ?? document).getFlag(id, "sharedFeed") === true)
            redraw();
    });
}
window.addEventListener("pagehide", () => { if (bridge.connected) void bridge.disconnect(); });
