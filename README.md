<p align="center">
  <img src="docs/images/icon.png" width="88" alt="">
</p>

<h1 align="center">Tansy</h1>

<p align="center">
  <b>A study companion for people who don't learn well from slides and textbooks.</b><br>
  Ask out loud. Tansy draws the answer on a board, talks you through it and points at each part as it goes.
</p>

<p align="center">
  <img src="docs/images/board.gif" width="820" alt="Tansy explains standard deviation on a board, drawing a graph and a table and pointing at each part as it talks about it">
</p>

<p align="center">
  <a href="docs/videos/board.mp4">Watch it with sound</a>
</p>

Lectures often go one way: a wall of text, at one speed, with no chance to stop and ask. That works for some people. If you need to see it, hear it, try it or ask the same thing three times, Tansy is for you.

- **You need to see it.** It draws graphs, tables and worked examples instead of reading you a definition.
- **You lose your place.** It points at the exact part it is talking about.
- **One symbol stops you.** Point at the letter and ask. Nobody is waiting and no question is too small.
- **Reading doesn't stick.** Talk to it, practise, and come back to what you got wrong.
- **You get interrupted.** It remembers where you stopped, even after a restart.

It runs on Windows with the Claude or ChatGPT subscription you already have.

## Point at what you don't understand

Put your mouse on a letter in a formula, a line on a graph or a number in a table, and ask "what does this mean?" The letter lights up so you know what Tansy will explain. The answer is added to the same page, with a small example of its own.

<p align="center">
  <img src="docs/images/letter.gif" width="820" alt="The mouse points at the letter sigma in a formula, and Tansy adds an explanation of it below">
</p>

<p align="center">
  <a href="docs/videos/letter.mp4">Watch it with sound</a>
</p>

You can draw on the board too, move things around, circle something with the pen and ask about it. Each topic gets its own page, and the pages are kept.

## Learn by doing, one step at a time

It works outside the board too. Ask about the code, app or page in front of you, and the arrow points at each part on your own screen while Tansy explains it.

- **Learning an app:** "How do I make a chart from this?" Tansy shows you where to click, one step at a time, and waits for you.
- **Learning to code:** "Help me write a function that counts words." You do the typing. Tansy explains what each line has to do, shows its shape with gaps to fill in, and checks what you wrote.

A small card lists the steps. Click **Next step** when you are done, or **I'm stuck** for a simpler explanation and a bigger hint. Before moving on, Tansy looks at your screen to see whether the step worked.

<p align="center">
  <img src="docs/images/guide.gif" width="820" alt="Someone types a total that starts at 1. Tansy points at the 1, asks what the total should be before anything is added, and moves on once it is 0">
</p>

<p align="center">
  <a href="docs/videos/guide.mp4">Watch the whole guide with sound</a>
</p>

Tansy writes code only if you ask, as in "write it for me". That is most exact in VS Code and Cursor. In other editors it finds the line by sight, so check where it landed. <kbd>Ctrl</kbd> + <kbd>Z</kbd> takes a piece out again.

## Find out what you really know

Ask for a quiz on a topic, a file or the page you are reading. Click your answers and see your results by topic. Then practise only what you missed, and take a new quiz that shows whether you improved.

<p align="center">
  <img src="docs/images/quiz.gif" width="820" alt="Answering a quiz, seeing the results by topic, practising the weak topic and doing better in a second quiz">
</p>

<p align="center">
  <a href="docs/videos/quiz.mp4">Watch the whole quiz</a>
</p>

What you get wrong comes back a few days later, so it doesn't fade.

## Things to say

Say "Tansy", or hold <kbd>Ctrl</kbd> + <kbd>Alt</kbd>, and ask:

| When | Say |
|---|---|
| Something makes no sense | "Explain this." It looks at the text you selected, then what your mouse is on, then the window you are using. |
| You want to see it | "Explain it on the board, with an example." |
| You are learning an app | "Show me how to do this, step by step." |
| You are coding | "What does this error mean?" or "Help me write this, step by step." |
| You want it slower | "Explain that again, more simply." |
| You are stuck on a problem | "Can you check my working?" It points to the first line that goes wrong. |
| You want to practise | "Make me a quiz on chapter 4", or "quiz me out loud". |
| You need notes | "Make study notes from this page." |
| You can't find something | "Find my notes on the French Revolution." One search covers your files, notes, board and open pages. |
| You come back later | "Where were we?" |

It can also look things up, and do things on your PC: "open Edge", "pause the music", "dim the lights to 30 percent". Other apps get quieter while it listens and talks.

You can say it in one breath: "Tansy, pause the music". It answers one request and waits to be called again, unless it asked you something. Say the wake word while it talks to ask something else, or "Tansy, stop" to end it. For a back-and-forth, say "conversation mode" and then "stop" when you are done.

A small golden flower follows your mouse and shows when Tansy is listening, thinking or talking.

The board, quizzes and everything it remembers need a Claude or ChatGPT subscription.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/home-dark.png">
    <img src="docs/images/home-light.png" width="820" alt="A conversation with Tansy about standard deviation">
  </picture>
</p>

## Notes you can read

Ask for notes and they appear beside your work, with headings, formulas, key ideas and examples set apart. They are saved under Notes to read later.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/notes-dark.png">
    <img src="docs/images/notes-light.png" width="820" alt="The Notes screen showing a note on standard deviation">
  </picture>
</p>

The Activity screen lists what is waiting to be reviewed and everything Tansy did on your computer. Many of those actions can be undone there, or by saying "undo that", until Tansy restarts.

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

### Govee lights (optional)

1. In the Govee Home app, open Profile, Settings, then Apply for API Key. Govee emails you a free key.
2. Paste it under Lights in Settings and choose Connect.

This works with a Claude or ChatGPT subscription, not with the local or API key modes.

## What leaves your PC

- **Stays on your PC:** the wake word, speech recognition, the Kokoro, Piper and Windows voices, your notes, drawings, quizzes, review list, unfinished tasks, activity list and what Tansy remembers. Everything Tansy saves about you is in `%LOCALAPPDATA%\Tansy`.
- **Goes to Claude or ChatGPT when you ask something:** your request, relevant memory, a picture of your screen, and text from the window you are using. That includes the board when it is open, your recent quiz results, review list, unfinished tasks and Tansy's recent actions. When you ask for something of yours, it also includes the search results and the text of the file it reads.
- **Goes to Govee, if you connect your lights:** your key and what to change. The key is kept encrypted for your Windows account in `%LOCALAPPDATA%\Tansy`. Claude or ChatGPT gets the names of your lights, never the key.
- **Your sign-in:** Tansy starts the official Claude Code or Codex program and never reads its login details.

Requests count towards your plan's usual limits. Subscription mode is for personal use on your own PC. Anthropic does not allow products to offer Claude subscription login to other people.

## Good to know

- Tansy can be wrong. Check anything important against your course material, and follow your school's rules on using AI.
- A full explanation on the board takes 20 to 30 seconds to begin with ChatGPT and up to a minute with Claude, because Tansy works out how to show it first. The videos here have that wait shortened, and everything in them is made up for the demo.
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
