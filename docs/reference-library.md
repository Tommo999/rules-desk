# Reference library

Rules Desk uses the same index for live suggestions and manual search. The starter library contains examples from Archives of Nethys and articles from Paizo. You can extend it by importing a Pathfinder 2E Remaster PDF or by writing entries directly.

## How matching works

Whisper turns short speech segments into text. The app looks for a likely rules question, then compares the transcript with titles and aliases in the library. For example, “Does getting back up trigger Reactive Strike?” can match **Stand** through the alias `getting back up` and **Reactive Strike** through its title.

Matching ignores capitalization and punctuation. Live results show up to three references, and a reference is suppressed for 30 seconds after it appears. Manual search accepts partial names and skips the rules-question check. Results depend on the transcript and the phrases in the index.

**Dismiss** removes a reference from Live for the rest of the listening session. Pausing retains that choice. The rule remains available in Search. **Edit aliases** saves a local replacement list for that rule, and **Reset aliases** restores its bundled and imported aliases. The title stays searchable even if you clear all its aliases.

## Add or edit an entry

The bundled [References.json](../References.json) and the importer's `.rulesdesk.json` files use the same structure. Each entry has a title, a source label, an HTTPS URL, a short summary in `reason`, and an array of aliases. Prefer phrases people actually use at the table.

```json
[
  {
    "title": "Stand",
    "source": "Archives of Nethys · Player Core p. 418",
    "url": "https://2e.aonprd.com/Actions.aspx?ID=2303",
    "reason": "Getting up from prone takes one action and has the move trait.",
    "aliases": ["getting back up", "stand up"]
  }
]
```

Use the importer's `install` command to add entries to `%LOCALAPPDATA%\RulesDesk\ImportedReferences.json`. On restart, the desktop app reads that file alongside its bundled library. When entries share a URL, the first entry supplies the displayed wording and all entries can contribute aliases.

The **PDF Import** tab displays PDF page positions, drafts, matched links, and candidates that need a decision. Edits and selections stay in the review until you install. CLI users get the same review information in a JSON file. Check draft summaries against the cited pages before installing.

## Where the data goes

| Data | Destination |
| --- | --- |
| Microphone and Discord desktop audio | Transcribed on the PC with Whisper while listening is active |
| Recent transcripts and live suggestions | Held in app memory and cleared when you stop or close the app |
| Text from a PDF | Sent to the selected model server on the PC over loopback |
| Extracted rule names | Queried against Archives of Nethys for candidate links |
| Installed reference entries | Saved to the local Rules Desk library |
| Alias overrides and display preferences | Saved as local files under `%LOCALAPPDATA%\RulesDesk` |
| Suggestion timing | Aggregated in memory for the current session |

Internet access is needed for the initial Whisper model download, Archives of Nethys lookups during PDF import, and opening source links in a browser.
