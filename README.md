# Rules Desk

Rules Desk is a Windows 11 x64 desktop companion for Pathfinder 2E Remaster. It listens to your selected mic and the Discord desktop app, transcribes short speech segments with local Whisper, and uses rule names and phrases to suggest references.

The desktop panel sits beside Foundry or your character sheet. Choose a light or dark field journal theme, or switch to **Compact** during play. The **PDF Import** tab uses a local model server to turn named rules from a selectable-text PDF into reviewable entries for the same reference library.

- [Import references from a PDF](#import-rules-from-a-pdf)
- [How matching works and where data goes](docs/reference-library.md)
- [Connect to Foundry](docs/foundry.md)
- [Build and verify](#verify)

## Run it

Open [GitHub Releases](https://github.com/Tommo999/rules-desk/releases/latest) and choose the Windows x64 installer or portable ZIP. The installer checks for updates on startup and from **Updates**. You choose when to download and when to restart. The unsigned installer may show a Windows publisher warning. For the portable ZIP, extract it and open `RulesDesk.exe` in the `RulesDesk` folder. Use **View releases** to check for a newer ZIP.

The installer and portable ZIP include the .NET runtime. To run from source, install the .NET 10 SDK.

```powershell
dotnet restore RulesDesk.csproj --source https://api.nuget.org/v3/index.json
dotnet run --project RulesDesk.csproj --no-restore
```

If Windows reports a missing native runtime, install the [Microsoft Visual C++ x64 Redistributable](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist).

1. Click **Download model**. The 148 MB English model is stored in `%LOCALAPPDATA%\RulesDesk`. Transcription and search work offline after this step.
2. Open Discord desktop and select your microphone in Rules Desk. Let the group know before turning on transcription.
3. Click **Start listening**. The Mic and Discord indicators show which source is receiving sound. Try “Does getting back up trigger Reactive Strike?” from your mic or Discord. The cards show the matched phrase, the audio source, and the elapsed time since the last detected speech.
4. Open a card to read its source in your browser. **Always on top** keeps the panel visible alongside hosted Foundry. Use **Search** to look up a rule manually, including while paused.
5. **Pause** releases both sources and keeps the recent cards and transcript on screen. **Stop** clears them. Rules Desk keeps these session details in memory and sends no audio or transcript to an online service. Discord activity is labeled as one source.

Select **Edit aliases** on a live card to change its spoken phrases, or **Dismiss** to suppress that reference until you stop the session. The display theme, layout, and alias changes are saved locally.

If Discord says **Waiting for Discord desktop**, open its desktop client. For a missing microphone, check Windows microphone access and click **Refresh** in Rules Desk. For in-game sharing, see the [Foundry setup guide](docs/foundry.md).

## Verify

```powershell
dotnet restore checks/RulesDesk.Checks.csproj --source https://api.nuget.org/v3/index.json
dotnet run --project checks/RulesDesk.Checks.csproj --no-restore
```

Pass the [English model](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-base.en.bin) path and a 16 kHz mono PCM WAV of “Does getting back up trigger Reactive Strike?” after `--` to check local recognition. Add `loopback` before those paths to test Windows process capture, isolation, lookup, and cancellation. Append a trial count from 1 to 20 to repeat the loopback benchmark and report its median and 90th percentile.

For a live-call check, use several short questions on each source. Quit and reopen Discord while Rules Desk is listening to check that mic suggestions continue and Discord suggestions return. Open **Timing** in full view before stopping to see the sample count, median, and 90th-percentile latency for each source, along with typical segmentation, queue, and transcription times. Each question that produces a card contributes one sample.

## Import rules from a PDF

Use a Pathfinder 2E Remaster PDF with selectable text. Run OCR before importing a scanned PDF. Start [LM Studio](https://lmstudio.ai/docs/developer/openai-compat/structured-output) or [Ollama](https://docs.ollama.com/api/openai-compatibility) with a model that supports JSON Schema structured output. The default ports are 1234 and 11434 respectively. **Custom local server** accepts an OpenAI-compatible loopback API base URL such as `http://127.0.0.1:8080/v1/`. A context window of 8,192 tokens is a starting point.

1. In Rules Desk’s full layout, open **PDF Import** and browse for the PDF. Optionally enter a page or page range and its Nethys book name. Choose the model server and enter a model ID if multiple chat models are available. Use **Test connection** to check structured output with a synthetic rule.
2. Click **Scan PDF**. Review a rule by selecting its title. Check the source pages, edit the summary or aliases, and choose a candidate link when a match needs review.
3. Check the rows you want and click **Install selected**. The results become available in Live and Search immediately. An imported summary fills the linked starter entry for the same URL, and new aliases become available for matching.

The companion CLI is also included. Open PowerShell in the bundle’s `Importer` folder to use it.

```powershell
.\RulesDesk.Importer.exe test --server ollama --model MODEL_ID
.\RulesDesk.Importer.exe scan "C:\Books\Player Core.pdf" --pages 12-20 --book "Player Core"
.\RulesDesk.Importer.exe install ".\Player Core.p12-20.rulesdesk.json"
```

- `scan` writes a `.rulesdesk.json` file for Rules Desk and a `.review.json` file with PDF page numbers, drafts, and any missing or ambiguous links. Review both before installing. Omit `--pages` to scan the entire PDF. The page numbers are positions in the file, which can differ from printed page numbers.
- `--book` limits matches to the exact Archives of Nethys book name. Omit it for a PDF that draws from several books. Use `--out` to choose an output folder. If more than one model is listed, select one with `--model MODEL_ID`. Use `--server ollama` to choose Ollama or `--server custom --endpoint http://127.0.0.1:8080/v1/` to choose a custom server. Use `--port` to override the LM Studio or Ollama port and set `LM_STUDIO_API_TOKEN` if LM Studio requires authentication.
- PDF excerpts go to the selected loopback model server on this PC. Only extracted rule names go to the public Archives of Nethys search. The importer checks the model's title and supporting phrase against the PDF text, then looks for a unique matching Remaster link by title and category. Review generated summaries for accuracy before using them at the table.
- `install` merges the reviewed file into your local Rules Desk library. Restart the updated Rules Desk app to use the new entries in live suggestions and manual search. Existing entries keep their wording and gain any additional aliases for the same URL.

If the importer cannot reach the model server, confirm that its local server is running and that the port matches. An empty import can still have useful page notes and candidate links in the review file. To rescan the same page range, use a different output directory.

To build the importer from source, run:

```powershell
dotnet restore importer/RulesDesk.Importer.csproj --source https://api.nuget.org/v3/index.json
dotnet run --project importer/RulesDesk.Importer.csproj --no-restore -- --help
```

## License

Rules Desk code and documentation are available under the [MIT license](LICENSE). Pathfinder and its published rules belong to their respective rights holders. Rules Desk is an independent companion. Dependency notices are included with the distributions.

For maintenance and publishing, see the [release guide](docs/releases.md).
