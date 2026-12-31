<p align="center">
  <img src="docs/images/icon.png" width="72" alt="">
</p>

<h1 align="center">Tansy for Windows</h1>

<p align="center">
  A voice assistant that sees your screen, explains what you are looking at and does things on your PC.<br>
  It runs on the Claude or ChatGPT subscription you already have.
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/home-dark.png">
    <img src="docs/images/home-light.png" width="820" alt="A conversation with Tansy about a statistics question">
  </picture>
</p>

Say "Tansy", or hold <kbd>Ctrl</kbd> + <kbd>Alt</kbd>, and ask:

- "Explain this." It looks at the text you selected, then what your mouse is on, then the window you are using.
- "Make study notes from this page."
- "Quiz me on what I'm reading."
- "Skip to halfway through the song", "open Edge", "minimise everything".
- "What's the weather tonight?" It looks things up in the background and tells you. It only opens a browser when you ask it to.
- "My statistics exam is on 12 May." It gets to know you as you talk, so "what's the weather on Friday?" means where you live. Settings shows everything it remembers.

You can say it in one breath: "Tansy, pause the music". Other apps get quieter while it listens and talks, then go back to how they were. It answers one request and waits to be called again, unless it asked you something. Say the wake word while it talks to ask something else, or "Tansy, stop" to end it. For a back-and-forth, say "conversation mode" and then "stop" when you are done.

A small orb follows your mouse and shows when Tansy is listening, thinking or pointing at something.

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

Download [whisper.cpp for Windows](https://github.com/ggml-org/whisper.cpp/releases), and `ggml-small.en.bin` and `ggml-base.en.bin` from the [whisper.cpp models](https://huggingface.co/ggerganov/whisper.cpp/tree/main). Keep both models in one folder. The small one writes down what you say, and the base one checks that you really said the wake word.

**3. Build and open Tansy**

```powershell
git clone https://github.com/CatanaMihai/tansy.git
cd tansy
dotnet build Tansy.Windows/Tansy.Windows.csproj
.\Tansy.Windows\bin\Debug\Tansy.Windows.exe
```

**4. Choose your settings**

- Under Advanced, set the speech recognition program (`whisper-cli.exe`) and model (`ggml-small.en.bin`).
- Under Intelligence, choose Claude or ChatGPT.
- Turn on Wake word if you want to say "Tansy". It is off to begin with, and <kbd>Ctrl</kbd> + <kbd>Alt</kbd> always works. You can choose another word.

Then choose Save and restart. Closing the window keeps Tansy running by the clock. To quit, right-click its icon there. Add `--background` to a shortcut to start it without a window.

### Better hearing over music and TV (optional)

"Jarvis" is much easier to hear than other wake words, because there is a trained model for it:

1. Download `melspectrogram.onnx`, `embedding_model.onnx` and `hey_jarvis_v0.1.onnx` from the [openWakeWord releases](https://github.com/dscripka/openWakeWord/releases) to `C:\tools\wake-word`. The models are for non-commercial use.
2. Set the wake word to `jarvis` in Settings.

### A more natural voice (optional)

Tansy speaks with the Windows voice unless you add another. Kokoro sounds the most natural, and runs on your PC:

1. Put `kokoro-v1.0.onnx` and `voices-v1.0.bin` from the [kokoro-onnx releases](https://github.com/thewh1teagle/kokoro-onnx/releases) in `C:\tools\kokoro`.
2. In that folder, run `python -m venv venv`, then `venv\Scripts\python -m pip install kokoro-onnx`.
3. Choose Kokoro, a speaker and a speed under Settings.

[Piper](https://github.com/rhasspy/piper/releases) is also supported.

## What leaves your PC

- **Stays on your PC:** the wake word, speech recognition, the Kokoro, Piper and Windows voices, your notes and what Tansy remembers. The last two are in `%LOCALAPPDATA%\Tansy`.
- **Goes to Claude or ChatGPT when you ask something:** your request, relevant memory, a picture of your screen, and text from the window you are using.
- **Your sign-in:** Tansy starts the official Claude Code or Codex program and never reads its login details.

Requests count towards your plan's usual limits. Subscription mode is for personal use on your own PC. Anthropic does not allow products to offer Claude subscription login to other people.

## Good to know

- Tansy can control your PC, so watch what it does. It asks before actions such as closing unsaved work, but it can still make mistakes.
- Clicking inside web pages and some apps is not fully reliable yet. See the [known issues](KNOWN_ISSUES_WINDOWS.md).
- Speech recognition is set up for English.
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
| `Tansy.Windows/` | The app (WPF, .NET 8) |
| `worker/` | The optional Cloudflare Worker |
| `connectors/` | The optional calendar and email connector |

[AGENTS.md](AGENTS.md) explains how it fits together.

## Credits

Based on [Clicky](https://github.com/farzaa/clicky) for macOS by Farza, under the MIT licence. Tansy is an independent project and is not affiliated with Clicky.

Released under the [MIT License](LICENSE).
