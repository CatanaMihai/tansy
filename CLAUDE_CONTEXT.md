# Claude Context - Clicky Windows

This file is the compact, low-token project context for Claude-based agents working in this repository.

Use this before reading the larger `AGENTS.md` unless the task clearly needs deeper architectural detail.

## What This Repo Is

This is the standalone Windows Clicky repository.

It contains:

- `Clicky.Windows/` - the native Windows assistant app
- `worker/` - the Cloudflare Worker proxy for Anthropic, ElevenLabs, and AssemblyAI

## Product Goal

Clicky should behave like a real desktop assistant on Windows:

- see the current desktop
- understand voice or typed requests
- reason about the active app or page
- interact with Windows apps and browser surfaces
- speak back
- show a visible companion cursor/overlay while acting

## Current Stack

### Windows app

- WPF / .NET 8
- central orchestration in `Core/ConversationOrchestrator.cs`
- MVVM-style UI state flow
- overlay window with an orb beside the mouse for visible assistant presence
- light and dark themes in `Themes/`, screens in `Views/`, typeset notes via `Services/Notes/NoteMarkup.cs` (see `AGENTS.md`)

### AI + speech

- Default: the user's Claude or ChatGPT subscription through the installed CLI (`Services/Chat/Subscription/`), with local Whisper and Kokoro (`Services/Audio/kokoro_speak.py`), backed up by Piper
- The Windows recognizer only notices that something like "clicky" may have been said. Whisper decides (`Services/Speech/WakeWordVerifier.cs`) before any media is paused: songs often score high as "clicky", and a real call over music often comes back as "stop clicky". Do not filter by the recognizer's phrase or score alone.
- The wake word listens to the microphone with the speakers' sound subtracted (`Services/Audio/EchoCanceller.cs`, `EchoCancelledMicrophoneStream.cs`). While a request is recorded, playing media is paused and all outputs are muted
- Subscription modes act in steps: `lookAgain` in a reply makes `ContinueTaskAsync` take a new screenshot and carry on, up to seven looks
- Subscription modes have their own prompt, reading context (selected text, page text, window close-up) and streamed speech; see `AGENTS.md`
- Worker mode only:
- AssemblyAI streaming transcription via Worker
- Anthropic planning/reasoning via Worker
- ElevenLabs TTS via Worker

### Interaction

- Windows UI Automation where possible
- browser/page executors for tabs, clicks, and scrolling
- calibrated visible-target clicking as fallback
- workflow library for app-specific flows

## Most Important Files

### Entry / orchestration

- `Clicky.Windows/App.xaml.cs`
- `Clicky.Windows/MainWindow.xaml`
- `Clicky.Windows/ViewModels/MainWindowViewModel.cs`
- `Clicky.Windows/Core/ConversationOrchestrator.cs`

### Planning / context / memory

- `Clicky.Windows/Services/Assistant/IntentGateService.cs`
- `Clicky.Windows/Services/Assistant/ContextWindowPolicyService.cs`
- `Clicky.Windows/Services/Assistant/MemoryStore.cs`
- `Clicky.Windows/Services/Assistant/SpeechUnderstandingService.cs`
- `Clicky.Windows/Models/Assistant/`
- `Clicky.Windows/Models/Memory/`
- `Clicky.Windows/Models/Desktop/`

### Execution

- `Clicky.Windows/Services/Desktop/DesktopActionExecutor.cs`
- `Clicky.Windows/Services/Desktop/DesktopStateService.cs`
- `Clicky.Windows/Services/Desktop/Executors/BrowserNavigationExecutor.cs`
- `Clicky.Windows/Services/Desktop/Executors/WindowManagementExecutor.cs`
- `Clicky.Windows/Services/Desktop/Executors/TextEntryExecutor.cs`
- `Clicky.Windows/Services/Desktop/Interaction/ApplicationInteractionExecutor.cs`
- `Clicky.Windows/Services/Desktop/Interaction/ApplicationWorkflowLibrary.cs`
- `Clicky.Windows/Services/Desktop/Interaction/WindowsUiAutomationService.cs`

### Overlay

- `Clicky.Windows/Services/Overlay/OverlayPointerService.cs`
- `Clicky.Windows/Services/Overlay/OverlayWindow.xaml`
- `Clicky.Windows/Services/Overlay/OverlayWindowViewModel.cs`

### Worker

- `worker/src/index.ts`
- `worker/wrangler.toml`

## Current Priorities

1. Make Windows interaction reliable across apps and browser content
2. Improve click calibration and verification across displays
3. Reduce Anthropic token waste through scoped context and intent gating
4. Expand study/coding/software-learning workflows

## Current Known Weak Spots

- browser page interaction is still not reliable enough
- visible-target clicks can still miss on some surfaces/layouts
- Outlook workflows vary by Outlook variant and active section
- VS Code visible-target file selection can still miss
- scrolling still needs:
  - scroll to bottom
  - continuous scroll
  - adjustable speed
- browser learning flows like Codecademy study planning are not implemented yet

## Token-Saving Rules

When modifying planning or conversation logic, preserve these principles:

- do not send full rolling conversation history by default
- prefer current turn + compact task summary + current desktop state
- do not call Anthropic for ambient or non-actionable input
- treat context size as a product problem, not just a prompt problem

## Expected Behavior Rules

- Do not claim success if a click or workflow was not verified
- Prefer deterministic workflows over speculative clicking
- Prefer UI Automation first, visible-target clicking second, keyboard fallback last
- Safe actions like scrolling and tab switching should usually auto-run
- Risky external actions like send/save/finalize should still confirm before final commit

## If You Need More Detail

Then read:

1. `AGENTS.md`
2. `KNOWN_ISSUES_WINDOWS.md`
3. the relevant service/executor/workflow files for the task
