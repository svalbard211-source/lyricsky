# tools

Scripts used to build `src/vocals.onnx`. You don't need them to build or run LyricSky: the converted model is already in the repository.

`vocals.onnx` is the vocals half of Spleeter's pretrained **2stems** model, rewritten in PyTorch (`unet.py`) and exported to ONNX with float16 weights (`export.py`). The exported graph does not output audio: for each spectrogram frame it returns two numbers, the energy of the voice and the energy of the whole mix, which is all LyricSky needs to tell when someone is singing.

To rebuild it:

1. Download `2stems.tar.gz` from the [Spleeter releases](https://github.com/deezer/spleeter/releases) and extract it (you get a folder with `checkpoint` and `model.*` files).
2. `pip install -r requirements.txt` (Python 3.10 or later)
3. `python export.py path/to/2stems` (or set `SPLEETER_2STEMS`)

It writes `vocals.onnx` in the current folder.

The dragon model (`src/web/dragon.bin`) was converted from the original glTF file by a one-off script that is not included here; see `THIRD-PARTY-NOTICES.md` for its source and license.
