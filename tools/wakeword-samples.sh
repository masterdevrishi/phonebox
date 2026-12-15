#!/usr/bin/env bash
# Makes test speech for tools/test-wakeword.py: pos-*.wav say the wake phrase, neg-*.wav do not.
# Needs espeak-ng and ffmpeg. Synthetic voices only show that the rule works; the real check is a person's voice.
set -euo pipefail
out=${1:?output folder}
mkdir -p "$out"
say() { # name voice speed pitch text
  espeak-ng -v "$2" -s "$3" -p "$4" -w "$out/tmp.wav" "$5"
  # half a second of quiet on both sides, as a person pauses around the phrase; then the phone's format
  ffmpeg -loglevel error -y -i "$out/tmp.wav" -af "adelay=500,apad=pad_dur=0.8" -ar 16000 -ac 1 -sample_fmt s16 "$out/$1.wav"
}
i=0
for v in hi hi+f3 hi+m3 en-in hi+klatt; do
  for s in 120 150 180; do
    for p in 35 60; do
      i=$((i+1))
      say "pos-$i-$v-$s-$p" "$v" "$s" "$p" "नंदी जी"
      say "pos-$i-$v-$s-$p-question" "$v" "$s" "$p" "नंदी जी. सर्वर का हाल बताओ"
    done
  done
done
j=0
while IFS= read -r line; do
  [ -z "$line" ] && continue
  for v in hi en-in; do
    j=$((j+1)); say "neg-$j-$v" "$v" 150 50 "$line"
  done
done <<'TEXT'
आज मौसम कैसा है
चाय बना दो और खिड़की बंद कर दो
नदी के किनारे बहुत ठंड है
गांधी जी का जन्मदिन दो अक्टूबर को है
मंडी में सब्जी सस्ती है
अंधी दौड़ में मत भागो
हाँ जी, ठीक है, मैं आता हूँ
बिंदी लगा लो और जल्दी चलो
Hello, how are you doing today
Please send the invoice to the client by Monday
The server is running fine and the backup finished
Candy and handy are nice words
पंडित जी को बुलाओ
शिंदे जी से बात करो
नंदू भैया कहाँ हो
सुंदर जी आ गए
कुंडी लगा दो और भिंडी लाओ
मंदी का दौर चल रहा है
चांदी के दाम बढ़ गए
जी हाँ, बिल्कुल
TEXT
# room noise with no speech
ffmpeg -loglevel error -y -f lavfi -i "anoisesrc=d=6:c=pink:a=0.05" -ar 16000 -ac 1 -sample_fmt s16 "$out/neg-noise-pink.wav"
ffmpeg -loglevel error -y -f lavfi -i "sine=f=220:d=4" -ar 16000 -ac 1 -sample_fmt s16 "$out/neg-noise-hum.wav"
rm -f "$out/tmp.wav"
