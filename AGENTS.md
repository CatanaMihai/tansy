# Tansy Windows - Agent Instructions

## Overview

This repository contains the standalone Windows Tansy system.

It includes:

- `Tansy.Windows/` - the WPF desktop assistant app
- `worker/` - the Cloudflare Worker proxy used for Anthropic, ElevenLabs, and AssemblyAI access

## Architecture

- **Desktop App**: WPF / .NET 8 Windows application
- **Pattern**: MVVM-style state flow with a central `ConversationOrchestrator`
- **Runtime Modes**: `claude` and `codex` (the user's own subscription, via the installed CLI), `worker` (API keys behind the Worker), `local` (Ollama)
- **Subscription Modes**: `Services/Chat/Subscription/` launches the unmodified `claude -p` or `codex exec` with all tools disabled (except a separate web-search call that never sees the screen) and API-key variables removed. Never read, copy, or forward the CLI login tokens. `ClaudeCodeCliRunner` keeps one process started ahead of time to cut reply latency
- **Subscription Assistant**: `SubscriptionAssistantPrompt` holds the instructions, `ReadingContextService` collects the selected text, visible text and window close-up, and `SubscriptionReplyParser` reads the reply. `actions` must stay before `spokenResponse` in the JSON, because `StreamingSpeech` starts talking only once it knows there are no actions. Do not ask for the model's private reasoning in the reply: Claude refuses those requests
- **Speech-to-Text**: AssemblyAI streaming via Worker, plus local fallback providers
- **Planning/Reasoning**: Anthropic via Worker `/plan` and `/chat`
- **Text-to-Speech**: ElevenLabs via Worker `/tts`
- **Overlay**: a small golden flower (`OrbView`) beside the mouse that grows while listening or answering, becomes an arrow with its tip on the thing it points at, and shows the answer in a bubble. It never takes clicks or focus. Its windows are only as large as the orb and bubble, and `FrameClock` moves them once per displayed frame: do not go back to screen-sized windows or a `DispatcherTimer`, which made it stutter
- **Look**: `Themes/Light.xaml` and `Themes/Dark.xaml` hold the same colour keys (keep text contrast at 4.5:1 or better), `Themes/Controls.xaml` the control styles. Views use `DynamicResource` for colours so `ThemeService` can switch them while running. The five screens are in `Views/`
- **Notes**: models write notes in the small markup described by `NoteMarkup.WritingGuide`; `NoteMarkup` parses it and `NoteDocumentBuilder` typesets it. Change the three together. `NotesStore` saves notes to `%LOCALAPPDATA%\Tansy\notes.json`
- **Automation**: Windows UI Automation, calibrated visible-target clicks, browser/page executors, workflow library
- **Board** (subscription modes): `BoardReplyReader.DrawingGuide` tells the model how to draw and `BoardReplyReader` reads it, also while it is still arriving. Change the two together. A page is 1200 wide and grows downwards, and follow-up questions add to it. `BoardService.Describe` tells the model what is on the page, where there is room, and what the user points at or marked. `Services/Board/` holds the window, canvas and `BoardStore` (`board.json`). `BoardSpacing` moves later items down when a formula or table turns out taller than the model planned. `BoardSymbolFinder` finds the single letter under the mouse, also inside fractions and roots (`MathLayout`)
- **Pointing while explaining**: marks such as `{a4 φ_1}` in `spokenResponse` say what each sentence is about. `BoardPointerReader` takes them out, `BoardNarration` holds a sentence back until its item is drawn and moves the arrow when the voice gets there (`ISpeechPlaybackClient.CharactersSpoken`)
- **Pointing at the user's own screen**: marks such as `{screen1 640,210 Insert}` work the same way without the board. The numbers are pixels in the named picture, a whole screen or the `close-up` of the window in use, so `BoardNarration.UseScreens` must get the same pictures as the request. `NamedPlaceFinder` then moves the arrow to the exact middle when something with that name is near
- **Step by step**: `guide` in a reply starts, moves or ends a `StepGuide` (`StepGuideTracker`, shown by `StepGuideWindow`). One step for each reply. Its Next step button is an ordinary request. `code` in it is what the card shows for the user to type. An open guide is also an unfinished task, and the arrow waits at its target until the mouse gets there
- **Writing code**: Tansy is for people who want to learn, so they type and it guides. It writes only when asked to. `write_code` goes through `TextEntryExecutor.WriteCodeAsync` and `EditorCaret`. It always gets another look, so that the new lines are checked and explained. Never press Enter or paste without knowing what has the keyboard: pasted code runs in a terminal, and Enter once pressed the button of a sign-in window. That is why `EditorCaret` waits for the line number box of VS Code and refuses terminals
- **Effort**: requests about the board or to explain something use `SubscriptionOptions.CarefulEffort`, everything else `UsualEffort`. Careful drawings are clearly better but take 20 to 30 seconds to begin with Codex and up to a minute with Claude, so Tansy says it is working on it
- **Progress** (subscription modes): `AssistantProgress` holds the review list, unfinished tasks and action history, each in its own file. `ProgressReplyReader` reads the `review` and `tasks` reply fields described in `SubscriptionAssistantPrompt`. A new desktop action needs a line in `ActionReversal.Describe`, and in `Reverse` only if it can be put back exactly
- **Quizzes** (subscription modes): `QuizReplyReader.WritingGuide` tells the model how to write a quiz or practice material and `QuizReplyReader` reads it. Change the two together. The model always puts the right option first and the reader shuffles them. `QuizList` keeps the quizzes and scores (`quizzes.json`), and `QuizView` is the screen
- **Search**: `PersonalSearch` covers files, notes, drawings and open pages; `DocumentReader` reads documents with the text readers built into Windows. Results return through `DesktopExecutionResult.Findings`, which gives the model another look. `open_file` only opens the document and media types in its list, never programs
- **Lights**: `GoveeLightService` calls Govee's service; `GoveeKeyStore` keeps the key encrypted with DPAPI. Never log the key or put it in a prompt
- **TV**: `LgTvService` controls an LG webOS TV over the home network (`Services/Tv/`). `LgTvStore` keeps the pairing encrypted with DPAPI. Never log the access key or put it in a prompt. `NetflixTitleFinder` turns a title into Netflix's number through Wikidata, or a web search when it is not there, and the TV opens `m=https://www.netflix.com/watch/{number}`. Press OK only after `TvScreenReader` has read a play or resume button as the chosen one in a picture of the TV: what is chosen differs, and OK on the wrong thing starts a trailer or picks a profile. Wikidata blocks bursts of requests, so leave gaps between lookups in tests. Just after the TV turns on, Netflix can drop the film link and open its front page, so `PlayOnNetflixAsync` sends the link again. In Netflix the pause and play commands both toggle, so `SetPlayingAsync` compares pictures first to see whether the film is moving. `TvHomeWatcher` opens the user's own start screen (My Home, `com.tansy.app.tvhome`) when the TV goes from off to on, only over Live TV, and never because Tansy started or reconnected. With Quick Start+ the TV can answer while it is off, so it asks for the power state. Never make the TV start on an app with `eim/addDevice`: that has left an LG TV stuck on a black screen
- **Memory**: scoped turn/task/preference memory with context-window trimming

## Key Directories

- `Tansy.Windows/Configuration/` - settings and runtime config
- `Tansy.Windows/Contracts/` - service contracts
- `Tansy.Windows/Core/` - main orchestration
- `Tansy.Windows/Views/` - screens, the note reader, and the orb
- `Tansy.Windows/Models/` - planning, desktop, assistant, and memory models
- `Tansy.Windows/Services/` - assistant, chat, automation, overlay, transcription, and execution services
- `worker/src/` - Worker proxy implementation

## Build & Run

### Windows app

```powershell
dotnet build "Tansy.Windows/Tansy.Windows.csproj"
dotnet run --project "Tansy.Windows/Tansy.Windows.csproj"
```

### Worker

```powershell
cd worker
npm install
npx wrangler dev
```

## Worker Secrets

Local Worker development uses `worker/.dev.vars`:

```env
ANTHROPIC_API_KEY=...
ASSEMBLYAI_API_KEY=...
ELEVENLABS_API_KEY=...
```

`worker/wrangler.toml` also contains:

- `ELEVENLABS_VOICE_ID`

## Current Priorities

1. Windows interaction reliability across apps and browsers
2. Cross-display click calibration and verification
3. Context scoping and token reduction
4. Richer study/coding flows

## Current Known Gaps

- browser scrolling and visible-target clicking still need deeper hardening
- Outlook workflows still need more live reliability work across variants
- VS Code visible target selection can still miss in some layouts
- browser-learning flows like Codecademy study planning are not implemented yet

## Conventions

- Prefer clarity over brevity in names
- Use `apply_patch` for manual file edits
- Keep changes tightly scoped to the request
- Verify Windows changes with `dotnet build`
- Do not commit local secrets or `.dev.vars`
