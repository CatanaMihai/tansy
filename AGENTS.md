# Clicky Windows - Agent Instructions

## Overview

This repository contains the standalone Windows Clicky system.

It includes:

- `Clicky.Windows/` - the WPF desktop assistant app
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
- **Overlay**: a small orb beside the mouse that grows while listening or answering, becomes a ring when pointing, and shows the answer in a bubble. It never takes clicks or focus. Its windows are only as large as the orb and bubble, and `FrameClock` moves them once per displayed frame: do not go back to screen-sized windows or a `DispatcherTimer`, which made it stutter
- **Look**: `Themes/Light.xaml` and `Themes/Dark.xaml` hold the same colour keys (keep text contrast at 4.5:1 or better), `Themes/Controls.xaml` the control styles. Views use `DynamicResource` for colours so `ThemeService` can switch them while running. The three screens are in `Views/`
- **Notes**: models write notes in the small markup described by `NoteMarkup.WritingGuide`; `NoteMarkup` parses it and `NoteDocumentBuilder` typesets it. Change the three together. `NotesStore` saves notes to `%LOCALAPPDATA%\Clicky\notes.json`
- **Automation**: Windows UI Automation, calibrated visible-target clicks, browser/page executors, workflow library
- **Memory**: scoped turn/task/preference memory with context-window trimming

## Key Directories

- `Clicky.Windows/Configuration/` - settings and runtime config
- `Clicky.Windows/Contracts/` - service contracts
- `Clicky.Windows/Core/` - main orchestration
- `Clicky.Windows/Views/` - screens, the note reader, and the orb
- `Clicky.Windows/Models/` - planning, desktop, assistant, and memory models
- `Clicky.Windows/Services/` - assistant, chat, automation, overlay, transcription, and execution services
- `worker/src/` - Worker proxy implementation

## Build & Run

### Windows app

```powershell
dotnet build "Clicky.Windows/Clicky.Windows.csproj"
dotnet run --project "Clicky.Windows/Clicky.Windows.csproj"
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
