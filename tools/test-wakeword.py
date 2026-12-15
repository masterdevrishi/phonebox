#!/usr/bin/env python3
"""Checks the phone app's wake word ("Nandi Ji") with the same Vosk model and rule the app uses (WakeWord.kt).

Usage: test-wakeword.py MODEL_DIR WAV_DIR

MODEL_DIR is an unpacked Vosk model. WAV_DIR holds 16 kHz mono 16-bit WAV files named pos-*.wav (the wake phrase is
said) and neg-*.wav (it is not). Every file is fed in 0.1 s blocks, as the phone's microphone loop does, and the rule
in wake_heard() decides. Fails when a negative file wakes the app or fewer than MIN_HIT of the positives do.
"""
import json
import os
import pathlib
import sys
import time
import wave

import vosk

# Kept in step with WakeWordRule.kt (PHRASES, DECOYS, MIN_CONF).
PHRASES = os.environ.get("WAKE_PHRASES", "नन्दी जी").split(",")
DECOYS = os.environ.get("WAKE_DECOYS", "गांधी बिंदी हिंदी आंधी मंडी अंधी नदी नंद नंदन बंदी ठंडी संधि हाँ").split()
MIN_CONF = float(os.environ.get("WAKE_MIN_CONF", "0.5"))
MIN_HIT = 0.6


def grammar(model):
    usable = [p for p in PHRASES if all(model.vosk_model_find_word(w) >= 0 for w in p.split())]
    for p in PHRASES:
        missing = [w for w in p.split() if model.vosk_model_find_word(w) < 0]
        print(f"phrase {p!r}: {'ok' if not missing else 'missing ' + ' '.join(missing)}")
    missing = [w for w in DECOYS if model.vosk_model_find_word(w) < 0]
    if missing:
        sys.exit("decoys not in this model's vocabulary: " + " ".join(missing))
    print(f"decoys: {' '.join(DECOYS) or 'none'}; MIN_CONF {MIN_CONF}")
    return usable


def wake_heard(result, phrases):
    """The app's rule: the phrase's words in a row, each heard with at least MIN_CONF confidence."""
    words = result.get("result") or []
    for p in phrases:
        want = p.split()
        for i in range(len(words) - len(want) + 1):
            run = words[i:i + len(want)]
            if [w["word"] for w in run] == want and all(w.get("conf", 0) >= MIN_CONF for w in run):
                return True
    return False


def said(result):
    """The words with their confidence, for the log."""
    return " ".join(f"{w['word']}:{w.get('conf', 0):.2f}" for w in result.get("result") or []) or result.get("text", "")


def run(model, phrases, path):
    with wave.open(str(path)) as f:
        assert f.getframerate() == 16000 and f.getnchannels() == 1 and f.getsampwidth() == 2, path
        rec = vosk.KaldiRecognizer(model, 16000, json.dumps(phrases + DECOYS + ["[unk]"], ensure_ascii=False))
        rec.SetWords(True)
        heard, texts, seconds = False, [], f.getnframes() / 16000
        while True:
            data = f.readframes(1600)
            if not data:
                break
            if rec.AcceptWaveform(data):
                r = json.loads(rec.Result())
                texts.append(said(r))
                heard = heard or wake_heard(r, phrases)
        r = json.loads(rec.FinalResult())
        texts.append(said(r))
        heard = heard or wake_heard(r, phrases)
    return heard, " | ".join(t for t in texts if t), seconds


def main():
    vosk.SetLogLevel(-1)
    model = vosk.Model(sys.argv[1])
    for w in os.environ.get('WAKE_PROBE', '').split():
        print(f'word {w!r}: {model.vosk_model_find_word(w)}')
    phrases = grammar(model)
    if not phrases:
        sys.exit("no wake phrase is in this model's vocabulary")
    pos = neg = hit = false = 0
    audio = cpu = 0.0
    for path in sorted(pathlib.Path(sys.argv[2]).glob("*.wav")):
        t = time.process_time()
        heard, text, seconds = run(model, phrases, path)
        cpu += time.process_time() - t
        audio += seconds
        if path.name.startswith("pos-"):
            pos += 1
            hit += heard
        else:
            neg += 1
            false += heard
        print(f"{'WAKE' if heard else '    '}  {path.name:44} {text}")
    print(f"\npositives woke {hit}/{pos}, negatives woke {false}/{neg}; "
          f"decoding used {cpu / max(audio, 0.001):.3f} s of CPU per second of audio")
    if false or hit < MIN_HIT * pos:
        sys.exit(1)


if __name__ == "__main__":
    main()
