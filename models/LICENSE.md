# Model licence — NON-COMMERCIAL USE ONLY

The files in this folder are **not** covered by the repository's MIT licence.

| File | What it is |
|---|---|
| `birdnet.onnx.part1–3` | BirdNET GLOBAL 6K v2.4 audio classifier, converted from TFLite to ONNX |
| `meta.onnx.part1–2` | BirdNET v2.4 location/season (range) model, converted to ONNX |
| `labels.txt` | BirdNET v2.4 species labels |

**Source:** [BirdNET-Analyzer](https://github.com/birdnet-team/BirdNET-Analyzer) v1.5.1, `birdnet_analyzer/checkpoints/V2.4/`.

**Copyright:** K. Lisa Yang Center for Conservation Bioacoustics, Cornell Lab of Ornithology, and Chemnitz University of Technology.

**Licence:** [Creative Commons Attribution-NonCommercial-ShareAlike 4.0 International (CC BY-NC-SA 4.0)](https://creativecommons.org/licenses/by-nc-sa/4.0/). The full text is in `BIRDNET_LICENSE.txt`.

**Changes made:** the models were converted to ONNX with `tools/convert_birdnet.py`. The classifier's real-part FFT step was rewritten as an equivalent cosine-table matrix multiply. The files were split into pieces under 25 MB for GitHub. The model weights and outputs are otherwise unchanged.

## What this means
- ✅ You may use, share and adapt these models for **non-commercial** purposes such as personal birding, education, research and challenge entries.
- ✅ You must **credit BirdNET** and keep this notice.
- ✅ Anything you share that is derived from these models must use the **same licence** (CC BY-NC-SA 4.0).
- ❌ **No commercial use.** That includes selling this app with the models, using them in a paid product or service, or using them for commercial advantage. For commercial licensing, contact the BirdNET team at the Cornell Lab of Ornithology.

## Citation
Kahl, S., Wood, C. M., Eibl, M., & Klinck, H. (2021). *BirdNET: A deep learning solution for avian diversity monitoring.* Ecological Informatics, 61, 101236. https://doi.org/10.1016/j.ecoinf.2021.101236
