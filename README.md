<p align="center">
  <img src="docs/images/icon.png" width="72" alt="">
</p>

<h1 align="center">Clicky for Windows</h1>

<p align="center">
  A voice assistant that sees your screen, explains what you are looking at and does things on your PC.<br>
  It runs on the Claude or ChatGPT subscription you already have.
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/home-dark.png">
    <img src="docs/images/home-light.png" width="820" alt="A conversation with Clicky about a statistics question">
  </picture>
</p>

Say "Clicky", or hold <kbd>Ctrl</kbd> + <kbd>Alt</kbd>, and ask:

- "Explain this." It looks at the text you selected, then what your mouse is on, then the window you are using.
- "Make study notes from this page."
- "Quiz me on what I'm reading."
- "Skip to halfway through the song", "open Edge", "minimise everything".
- "My statistics exam is on 12 May." It remembers what you tell it.

A small orb follows your mouse and shows when Clicky is listening, thinking or pointing at something.

## Notes you can read

Ask for notes and they appear beside your work, with headings, formulas, key ideas and examples set apart. They are saved under Notes to read later.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/notes-dark.png">
    <img src="docs/images/notes-light.png" width="820" alt="The Notes screen showing a note on Bayes' theorem">
  </picture>
</p>

<table>
  <tr>
    <td width="36%" valign="top">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/images/note-dark.png">
        <img src="docs/images/note-light.png" alt="A note in its own small window">
      </picture>
    </td>
    <td width="64%" valign="top">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/images/settings-dark.png">
        <img src="docs/images/settings-light.png" alt="The Settings screen">
      </picture>
    </td>
  </tr>
</table>

## Set it up

You need Windows 10 or 11, a microphone and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

**1. Sign in to the assistant you pay for**

| Subscription | What to do |
|---|---|
| Claude Pro or Max | Install [Claude Code](https://code.claude.com/docs), run `claude` and sign in |
| ChatGPT Plus or Pro | Run `npm install -g @openai/codex`, then `codex login` |

**2. Add speech recognition**

Download [whisper.cpp for Windows](https://github.com/ggml-org/whisper.cpp/releases), and `ggml-small.en.bin` and `ggml-base.en.bin` from the [whisper.cpp models](https://huggingface.co/ggerganov/whisper.cpp/tree/main). Keep both models in one folder. The small one writes down what you say, and the base one checks that you really said "Clicky".

**3. Build and open Clicky**

```powershell
git clone https://github.com/CatanaMihai/clicky-windows.git
cd clicky-windows
dotnet build Clicky.Windows/Clicky.Windows.csproj
.\Clicky.Windows\bin\Debug\net8.0-windows10.0.17763.0\Clicky.Windows.exe
```

**4. Choose your settings**

- Under Advanced, set the speech recognition program (`whisper-cli.exe`) and model (`ggml-small.en.bin`).
- Under Intelligence, choose Claude or ChatGPT.
- Turn on Wake word if you want to say "Clicky". It is off to begin with, and <kbd>Ctrl</kbd> + <kbd>Alt</kbd> always works.

Then choose Save and restart. Closing the window keeps Clicky running by the clock. To quit, right-click its icon there. Add `--background` to a shortcut to start it without a window.

### A more natural voice (optional)

Clicky speaks with the Windows voice unless you add another. Kokoro sounds the most natural, and runs on your PC:

1. Put `kokoro-v1.0.onnx` and `voices-v1.0.bin` from the [kokoro-onnx releases](https://github.com/thewh1teagle/kokoro-onnx/releases) in `C:\tools\kokoro`.
2. In that folder, run `python -m venv venv`, then `venv\Scripts\python -m pip install kokoro-onnx`.
3. Choose Kokoro, a speaker and a speed under Settings.

[Piper](https://github.com/rhasspy/piper/releases) is also supported.

## What leaves your PC

- **Stays on your PC:** the wake word, speech recognition, the Kokoro, Piper and Windows voices, your notes and what Clicky remembers. The last two are in `%LOCALAPPDATA%\Clicky`.
- **Goes to Claude or ChatGPT when you ask something:** your request, relevant memory, a picture of your screen, and text from the window you are using.
- **Your sign-in:** Clicky starts the official Claude Code or Codex program and never reads its login details.

Requests count towards your plan's usual limits. Subscription mode is for personal use on your own PC. Anthropic does not allow products to offer Claude subscription login to other people.

## Good to know

- Clicky can control your PC, so watch what it does. It asks before actions such as closing unsaved work, but it can still make mistakes.
- Clicking inside web pages and some apps is not fully reliable yet. See the [known issues](KNOWN_ISSUES_WINDOWS.md).
- Speech recognition is set up for English.
- While Clicky is talking, use <kbd>Ctrl</kbd> + <kbd>Alt</kbd> to interrupt it.
- The default Claude model is Opus. Sonnet uses less of your allowance, but made more mistakes when checking maths.

## Other ways to run it

- **Local:** answers come from [Ollama](https://ollama.com). Choose it under Intelligence.
- **API keys:** answers come through your own Cloudflare Worker, with Anthropic, AssemblyAI and ElevenLabs keys.

To use the Worker, copy `worker/.dev.vars.example` to `worker/.dev.vars`, fill in your keys, set `ELEVENLABS_VOICE_ID` in `worker/wrangler.toml`, and run:

```powershell
cd worker
npm install
npx wrangler dev
```

Then choose it in Settings with the address `http://localhost:8787`. Calendar and email reading is optional and described in [connectors/nylas-local](connectors/nylas-local/README.md).

## Working on the code

| Folder | What is in it |
|---|---|
| `Clicky.Windows/` | The app (WPF, .NET 8) |
| `worker/` | The optional Cloudflare Worker |
| `connectors/` | The optional calendar and email connector |

[AGENTS.md](AGENTS.md) explains how it fits together.

## Credits

Based on [Clicky](https://github.com/farzaa/clicky) for macOS by Farza. This is an independent Windows version, not the official Clicky app.

Released under the [MIT License](LICENSE).
