#!/usr/bin/env python3
"""Turns the noise removal network of RNNoise into the text file FFmpeg's "arnndn" filter reads.

Only needed to rebuild src/ApnaRecorder/voice.rnnn; the app and its build do not use Python.
  git clone https://github.com/xiph/rnnoise && git -C rnnoise checkout v0.1.1      (BSD 3-clause)
  python scripts/convert-voice-model.py rnnoise/src/rnn_data.c src/ApnaRecorder/voice.rnnn
The numbers stay exactly as they are.
"""
import re, sys

source = open(sys.argv[1]).read()
arrays = {name: re.findall(r"-?\d+", body) for name, body in
          re.findall(r"static const rnn_weight (\w+)\[\d+\] = \{(.*?)\};", source, re.S)}
kinds = {"ACTIVATION_TANH": 0, "ACTIVATION_SIGMOID": 1, "ACTIVATION_RELU": 2}
out = ["rnnoise-nu model file version 1"]
for name in ("input_dense", "vad_gru", "noise_gru", "denoise_gru", "denoise_output", "vad_output"):
    body = re.search(r"Layer %s = \{(.*?)\};" % name, source, re.S).group(1)
    parts = [p.strip() for p in body.replace("\n", " ").split(",") if p.strip()]
    numbers = [p for p in parts if p.isdigit()]
    kind = next(k for k in kinds if k in body)
    out.append(f"{numbers[0]} {numbers[1]} {kinds[kind]}")
    for part in (name + "_weights", name + "_recurrent_weights", name + "_bias"):
        if part in arrays:
            out.append(" ".join(arrays[part]))
open(sys.argv[2], "w").write("\n".join(out) + "\n")
print(len(out), "lines")
