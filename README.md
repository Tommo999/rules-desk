# Rules Desk

Rules Desk is a Windows 11 x64 desktop companion for Pathfinder 2E Remaster. It listens to your selected mic and the Discord desktop app, transcribes short speech segments with local Whisper, and uses rule names and phrases to suggest references.

The desktop panel sits beside Foundry or your character sheet. Its optional PDF importer uses LM Studio to turn named rules from a selectable-text PDF into reviewable suggestions for the same reference library.

- [Import references from a PDF](#import-rules-from-a-pdf)
- [How matching works and where data goes](docs/reference-library.md)
- [Build and verify](#verify)

## Run it

Install the x64 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0), then open `RulesDesk.exe` in the bundle's `RulesDesk` folder. To run from source, use the .NET 10 SDK instead.

```powershell
dotnet restore RulesDesk.csproj --source https://api.nuget.org/v3/index.json
dotnet run --project RulesDesk.csproj --no-restore
```

If Windows reports a missing native runtime, install the [Microsoft Visual C++ x64 Redistributable](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist).

1. Click **Download model**. The 148 MB English model is stored in `%LOCALAPPDATA%\RulesDesk`. Transcription and search work offline after this step.
2. Open Discord desktop and select your microphone in Rules Desk. Let the group know before turning on transcription.
3. Click **Start listening**. Try “Does getting back up trigger Reactive Strike?” from your mic or Discord. The cards show their audio source and the elapsed time since the last detected speech.
4. Open a card to read its source in your browser. **Always on top** keeps the panel visible alongside hosted Foundry. Use **Search** to look up a rule manually, including while paused.
5. **Pause** releases both sources and keeps the recent cards and transcript on screen. **Stop** clears them. Rules Desk keeps these session details in memory and sends no audio or transcript to an online service. Discord activity is labeled as one source.

If Discord says **Waiting for Discord desktop**, open its desktop client. For a missing microphone, check Windows microphone access and click **Refresh** in Rules Desk. The panel works alongside a hosted Foundry game without a Foundry module.

## Verify

```powershell
dotnet restore checks/RulesDesk.Checks.csproj --source https://api.nuget.org/v3/index.json
dotnet run --project checks/RulesDesk.Checks.csproj --no-restore
```

Pass the [English model](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-base.en.bin) path and a 16 kHz mono PCM WAV of “Does getting back up trigger Reactive Strike?” after `--` to check local recognition. Add `loopback` before those paths to play the sample on the default output device and test Windows process capture, isolation, lookup, and cancellation.

For a live-call check, test a question on each source, then quit and reopen Discord while Rules Desk is listening. Check that mic suggestions continue and Discord suggestions return after reconnecting. Compare the timing on several short questions against the initial three-second target.

## Import rules from a PDF

The companion **Rules Desk PDF Importer** runs from PowerShell. Use a Pathfinder 2E Remaster PDF with selectable text. Run OCR before importing a scanned PDF. In [LM Studio](https://lmstudio.ai/docs/developer/openai-compat/structured-output), load a chat model that supports JSON structured output and start the local server. A context window of 8,192 tokens is a starting point.

Extract the Windows bundle, then open PowerShell in its `Importer` folder. Start with a few pages to check the quality of the summaries and aliases.

```powershell
.\RulesDesk.Importer.exe scan "C:\Books\Player Core.pdf" --pages 12-20 --book "Player Core"
.\RulesDesk.Importer.exe install ".\Player Core.p12-20.rulesdesk.json"
```

- `scan` writes a `.rulesdesk.json` file for Rules Desk and a `.review.json` file with PDF page numbers, drafts, and any missing or ambiguous links. Review both before installing. Omit `--pages` to scan the entire PDF. The page numbers are positions in the file, which can differ from printed page numbers.
- `--book` limits matches to the exact Archives of Nethys book name. Omit it for a PDF that draws from several books. Use `--out` to choose an output folder. If more than one model is listed, select one with `--model MODEL_ID`. Use `--port` for a non-default server port, and set `LM_STUDIO_API_TOKEN` if the server requires authentication.
- PDF excerpts go to LM Studio on this PC. Only extracted rule names go to the public Archives of Nethys search. The importer checks the model's title and supporting phrase against the PDF text, then looks for a unique matching Remaster link by title and category. Review generated summaries for accuracy before using them at the table.
- `install` merges the reviewed file into your local Rules Desk library. Restart the updated Rules Desk app to use the new entries in live suggestions and manual search. Existing entries keep their wording and gain any additional aliases for the same URL.

If the importer cannot reach LM Studio, confirm that its local server is running and that the port matches. An empty import can still have useful page notes and candidate links in the review file. To rescan the same page range, use a different output directory.

To build the importer from source, run:

```powershell
dotnet restore importer/RulesDesk.Importer.csproj --source https://api.nuget.org/v3/index.json
dotnet run --project importer/RulesDesk.Importer.csproj --no-restore -- --help
```
