#!/usr/bin/env python3
"""Turns Google's selfie segmentation model into the small file ApnaRecorder reads.

Only needed to rebuild src/ApnaRecorder/person.model; the app and its build do not use Python.
  pip install tflite numpy
  pip download --no-deps --only-binary=:all: --python-version 311 \
      --platform manylinux_2_28_x86_64 mediapipe==0.10.21      (Apache 2.0)
  unzip mediapipe-*.whl 'mediapipe/modules/selfie_segmentation/*'
  python scripts/convert-person-model.py selfie_segmentation_landscape.tflite person.model
The weights stay exactly as they are (16-bit), only the container format changes.
"""
import struct, sys
import numpy as np
import tflite

data = open(sys.argv[1], "rb").read()
model = tflite.Model.GetRootAsModel(data, 0)
graph = model.Subgraphs(0)
NAMES = {v: k for k, v in vars(tflite.BuiltinOperator).items() if isinstance(v, int)}
KINDS = ["CONV_2D", "DEPTHWISE_CONV_2D", "TRANSPOSE", "RELU", "HARD_SWISH", "LOGISTIC", "MEAN", "MUL", "ADD", "RESIZE_BILINEAR"]

def shape(i):
    s = [int(x) for x in graph.Tensors(i).ShapeAsNumpy()]
    return s

def weights(i):
    return np.frombuffer(model.Buffers(graph.Tensors(i).Buffer()).DataAsNumpy().tobytes(), np.float16).reshape(shape(i))

number, tensors, ops, blob = {}, [], [], []
used = 0

def tensor(i):
    if i not in number:
        n, h, w, c = shape(i)
        assert n == 1
        number[i] = len(tensors)
        tensors.append((h, w, c))
    return number[i]

def store(array):
    global used
    start = used
    blob.append(array.astype(np.float16).ravel())
    used += array.size
    return start

half = {}
tensor(int(graph.InputsAsNumpy()[0]))
for k in range(graph.OperatorsLength()):
    op = graph.Operators(k)
    code = model.OperatorCodes(op.OpcodeIndex())
    custom = code.CustomCode()
    name = "TRANSPOSE" if custom else NAMES[max(code.BuiltinCode(), code.DeprecatedBuiltinCode())]
    inputs = [int(x) for x in op.InputsAsNumpy()]
    if name == "DEQUANTIZE":
        half[op.Outputs(0)] = inputs[0]
        continue
    stride, kh, kw, wo, bo, second = 1, 0, 0, 0, 0, -1
    options = op.BuiltinOptions()
    if name in ("CONV_2D", "DEPTHWISE_CONV_2D"):
        p = tflite.Conv2DOptions() if name == "CONV_2D" else tflite.DepthwiseConv2DOptions()
        p.Init(options.Bytes, options.Pos)
        assert p.FusedActivationFunction() == 0 and p.StrideH() == p.StrideW()
        stride = p.StrideH()
        w = weights(half[inputs[1]])
        kh, kw = w.shape[1], w.shape[2]
        assert p.Padding() == 0 or (kh, kw) == (1, 1)
        wo, bo = store(w), store(weights(half[inputs[2]]))
    elif name == "TRANSPOSE":
        w = weights(half[inputs[1]])
        assert w.shape[:3] == (1, 2, 2)
        stride, kh, kw = 2, 2, 2
        wo, bo = store(w), store(weights(half[inputs[2]]))
    elif name == "RESIZE_BILINEAR":
        p = tflite.ResizeBilinearOptions(); p.Init(options.Bytes, options.Pos)
        assert p.HalfPixelCenters() and not p.AlignCorners()
    elif name in ("ADD", "MUL"):
        second = tensor(inputs[1])
    ops.append((KINDS.index(name), stride, kh, kw, tensor(inputs[0]), second, tensor(op.Outputs(0)), wo, bo))

with open(sys.argv[2], "wb") as f:
    f.write(b"APM1" + struct.pack("<iii", len(tensors), len(ops), used))
    for t in tensors: f.write(struct.pack("<hhh", *t))
    for o in ops: f.write(struct.pack("<BBBBhhhii", *o))
    f.write(np.concatenate(blob).tobytes())
print(len(tensors), "tensors,", len(ops), "layers,", used, "weights")
