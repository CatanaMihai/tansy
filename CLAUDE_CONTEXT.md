# Claude Context - Tansy Windows

This file is the compact, low-token project context for Claude-based agents working in this repository.

Use this before reading the larger `AGENTS.md` unless the task clearly needs deeper architectural detail.

## What This Repo Is

This is the standalone Windows Tansy repository.

It contains:

- `Tansy.Windows/` - the native Windows assistant app
- `worker/` - the Cloudflare Worker proxy for Anthropic, ElevenLabs, and AssemblyAI

## Product Goal

Tansy should behave like a real desktop assistant on Windows:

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
- light and dark themes in `Themes/` (deep green, with marigold for the flower and the arrow), screens in `Views/`, typeset notes via `Services/Notes/NoteMarkup.cs` (see `AGENTS.md`)
- a drawing board (`Services/Board/`) where an arrow points at what is being said (`Core/BoardNarration.cs`), quizzes, review list, unfinished tasks and undoable action history (`Services/Progress/`), and one search over the user's things (`Services/Search/`); see `AGENTS.md`

### AI + speech

- Default: the user's Claude or ChatGPT subscription through the installed CLI (`Services/Chat/Subscription/`), with local Whisper and Kokoro (`Services/Audio/kokoro_speak.py`), backed up by Piper
- Wake word: `WakeWordService` runs `OpenWakeWordDetector` (only when a trained model for the word is installed) and `WindowsSpeechWakeWordDetector`. They only notice that something may have been said, and Whisper decides (`WakeWordVerifier.cs`). The Windows recognizer's score is never enough, even when Whisper times out (speech scores above 0.9 all day), and its calls are checked again without the name as a hint. Do not filter by their scores alone, and keep the model on one thread, or Whisper becomes four times slower
- `WhisperTranscriber` keeps `whisper-server` running for each model and falls back to `whisper-cli`
- Codex requests go through one running `codex app-server` (`CodexAppServer.cs`). It must switch off every add-on in the user's Codex settings by name, and stops if one starts anyway
- The wake word listens to the microphone with the speakers' sound subtracted (`Services/Audio/EchoCanceller.cs`, `EchoCancelledMicrophone.cs`). The recording of a request shares that microphone, so it includes what was said while the wake word was being checked. Other apps are turned down meanwhile (`OtherAppsVolume.cs`), never paused or muted
- One request per call, unless Tansy asked something or conversation mode is on (`SpokenCommand.cs`). The wake word stays active while Tansy thinks and talks, and interrupts it
- Questions are answered out loud, with `lookUp` for anything that changes. Only an explicit request opens a browser
- Windows and keys: find windows with `WindowFinder`, bring them forward with `WindowActivator.BringToFront`, press keys with `KeyboardInput` (all in `Services/Desktop/`). Windows may refuse to bring a window forward, so never send keys unless `BringToFront` or `IsInFront` returned true: a file name once ended up in a chat and was sent. The planner gets a window list with ids and returns one as `windowHandleHint`
- Subscription modes act in steps: `lookAgain` in a reply makes `ContinueTaskAsync` take a new screenshot and carry on, up to seven looks
- The arrow also points at the user's own screen (`{screen1 x,y name}` marks), and guides and code go one step at a time, with the user typing unless they ask Tansy to write (`guide` and `write_code` in a reply, `StepGuideTracker`, `EditorCaret`); see `AGENTS.md`
- Subscription modes have their own prompt, reading context (selected text, page text, window close-up) and streamed speech; see `AGENTS.md`
- The TV (`control_tv`, `Services/Tv/`) takes up to half a minute to start a film, so the reply is said first and the result afterwards (`IsSlowOnTv`); see `AGENTS.md`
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

- `Tansy.Windows/App.xaml.cs`
- `Tansy.Windows/MainWindow.xaml`
- `Tansy.Windows/ViewModels/MainWindowViewModel.cs`
- `Tansy.Windows/Core/ConversationOrchestrator.cs`

### Planning / context / memory

- `Tansy.Windows/Services/Assistant/IntentGateService.cs`
- `Tansy.Windows/Services/Assistant/ContextWindowPolicyService.cs`
- `Tansy.Windows/Services/Assistant/MemoryStore.cs`
- `Tansy.Windows/Services/Assistant/SpeechUnderstandingService.cs`
- `Tansy.Windows/Models/Assistant/`
- `Tansy.Windows/Models/Memory/`
- `Tansy.Windows/Models/Desktop/`

### Execution

- `Tansy.Windows/Services/Desktop/DesktopActionExecutor.cs`
- `Tansy.Windows/Services/Desktop/DesktopStateService.cs`
- `Tansy.Windows/Services/Desktop/Executors/BrowserNavigationExecutor.cs`
- `Tansy.Windows/Services/Desktop/Executors/WindowManagementExecutor.cs`
- `Tansy.Windows/Services/Desktop/Executors/TextEntryExecutor.cs`
- `Tansy.Windows/Services/Desktop/Interaction/ApplicationInteractionExecutor.cs`
- `Tansy.Windows/Services/Desktop/Interaction/ApplicationWorkflowLibrary.cs`
- `Tansy.Windows/Services/Desktop/Interaction/WindowsUiAutomationService.cs`

### Overlay

- `Tansy.Windows/Services/Overlay/OverlayPointerService.cs`
- `Tansy.Windows/Services/Overlay/OverlayWindow.xaml`
- `Tansy.Windows/Services/Overlay/OverlayWindowViewModel.cs`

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
