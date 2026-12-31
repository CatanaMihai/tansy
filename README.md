# Clicky for Windows

This is a standalone Windows-only Clicky repository, extracted from the mixed macOS/Windows project so it can evolve independently.

## Included

- `Clicky.Windows/` - the native Windows desktop companion app
- `worker/` - the Cloudflare Worker proxy used by the Windows app
- `KNOWN_ISSUES_WINDOWS.md` - current Windows-specific gaps and follow-up work
- `AGENTS.md` - coding-agent instructions for this extracted repo

## What Was Excluded

The standalone repo intentionally leaves out:

- macOS source and Xcode project files
- existing build output (`bin/`, `obj/`)
- local Worker secrets (`worker/.dev.vars`)
- local Wrangler state (`worker/.wrangler/`)

## Use Your Own Claude or ChatGPT Subscription

No API keys and no Worker needed. Clicky launches the official CLI you are already signed in to:

| Brain (in Settings) | Uses | One-time setup |
|---|---|---|
| `claude` (default) | Claude Pro/Max | install Claude Code, run `claude`, sign in |
| `codex` | ChatGPT Plus/Pro | `npm install -g @openai/codex`, then `codex login` |
| `worker` | paid API keys | see Worker below |
| `local` | Ollama | run Ollama |

In `claude` and `codex` modes speech recognition is local (whisper.cpp) and the voice is local (Piper, or the Windows voice when the TTS provider is blank). Set the Whisper paths in Settings.

In these modes Clicky is a general assistant and study helper:

- "Explain this" refers to the text you have selected, then what the mouse is on, then the window you are using. Clicky reads the page text as well as a close-up picture of the window, and both are sent to Claude or ChatGPT with your request.
- It speaks while the answer is still being written, puts formulas and study notes in a note (kept in `%LOCALAPPDATA%\Clicky\notes.json` and listed under Notes), and remembers facts you tell it, such as exam dates (stored in `%LOCALAPPDATA%\Clicky\assistant-memory.json`).
- News, scores and similar questions use a separate web search in `claude` mode. It gets the question only, never your screen.
- Press the shortcut to interrupt an answer. Saying "Clicky stop" only works while it is not talking, because it would otherwise react to its own voice.

The default Claude model is `opus`. `sonnet` uses less of your plan's allowance but made more mistakes when checking maths.

Requests count toward your plan's normal usage limits. This is for personal use on your own machine: Anthropic does not allow third-party products to offer Claude subscription login to other people.

## Windows App

### Build

```powershell
dotnet build "Clicky.Windows/Clicky.Windows.csproj"
```

### Run

```powershell
dotnet run --project "Clicky.Windows/Clicky.Windows.csproj"
```

## Worker

### Install

```powershell
cd worker
npm install
```

### Local secrets

Create `worker/.dev.vars` with:

```env
ANTHROPIC_API_KEY=...
ASSEMBLYAI_API_KEY=...
ELEVENLABS_API_KEY=...
```

The Worker also expects `ELEVENLABS_VOICE_ID` in `worker/wrangler.toml`.

### Local dev

```powershell
cd worker
npx wrangler dev
```

## Windows App Configuration

The Windows app checks worker URLs in this order:

1. `CLICKY_WINDOWS_WORKER_BASE_URL`
2. `CLICKY_WORKER_BASE_URL`
3. `%LOCALAPPDATA%\\Clicky\\windows-settings.json`

Example settings file:

```json
{
  "runtimeMode": "worker",
  "workerBaseUrl": "http://localhost:8787"
}
```

## Suggested New Repo Setup

From this folder:

```powershell
git init
git add .
git commit -m "Initial Windows Clicky extraction"
```

## Notes

- The Windows app build was verified successfully from this standalone root before cleanup.
- `worker/.dev.vars` is intentionally excluded. Copy `worker/.dev.vars.example` and fill in your local keys.
