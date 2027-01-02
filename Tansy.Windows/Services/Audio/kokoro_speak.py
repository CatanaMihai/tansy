"""Speaks each line of standard input as it arrives, as raw 16-bit mono audio at 24 kHz.

Usage: python kokoro_speak.py <folder with the Kokoro files> <voice> <speed>
"""

import os
import re
import sys

import numpy as np
from kokoro_onnx import Kokoro

SAMPLE_RATE = 24_000
SENTENCE_PAUSE_SECONDS = 0.35
CLAUSE_PAUSE_SECONDS = 0.12
# The start of an answer is cut at its first comma, so that speech begins sooner.
SHORTEST_OPENING = 24


def read_lines():
    for line in iter(sys.stdin.readline, ""):
        yield [sentence for sentence in re.split(r"(?<=[.!?])\s+", line.strip()) if re.search(r"\w", sentence)]


def split_opening(sentence):
    for comma in re.finditer(r"[,;:] ", sentence):
        opening, rest = sentence[: comma.end()].strip(), sentence[comma.end():].strip()
        if len(opening) >= SHORTEST_OPENING and len(rest) >= SHORTEST_OPENING:
            return [opening, rest]
    return [sentence]


def main():
    folder, voice, speed = sys.argv[1], sys.argv[2], float(sys.argv[3])
    # British voices start with "b" and American ones with "a".
    language = "en-gb" if voice.startswith("b") else "en-us"
    audio_output = sys.stdout.buffer
    # Anything a library prints must not end up in the audio.
    sys.stdout = sys.stderr

    kokoro = Kokoro(os.path.join(folder, "kokoro-v1.0.onnx"), os.path.join(folder, "voices-v1.0.bin"))
    # The first run is slower than the rest, so do it before there is something to say.
    kokoro.create("Hello there.", voice=voice, speed=speed, lang=language)

    is_opening = True
    written_bytes = 0
    for sentences in read_lines():
        for sentence in sentences:
            parts = split_opening(sentence) if is_opening else [sentence]
            is_opening = False
            for index, part in enumerate(parts):
                samples, _ = kokoro.create(part, voice=voice, speed=speed, lang=language)
                pause = SENTENCE_PAUSE_SECONDS if index == len(parts) - 1 else CLAUSE_PAUSE_SECONDS
                silence = np.zeros(int(SAMPLE_RATE * pause), dtype=np.float32)
                audio = (np.clip(np.concatenate([samples, silence]), -1, 1) * 32767).astype("<i2").tobytes()
                audio_output.write(audio)
                audio_output.flush()
                written_bytes += len(audio)
        # Lets Tansy know which words are being heard. See SpokenTextTracker.cs.
        print(f"line-end {written_bytes}", file=sys.stderr, flush=True)


if __name__ == "__main__":
    main()
