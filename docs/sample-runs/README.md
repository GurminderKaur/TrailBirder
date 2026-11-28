# Sample runs

Two real outputs from my laptop (Windows, CPU only), saved as TrailBirder wrote them. The audio clips are left out.

**Both runs used BirdNET's sample recording (`soundscape.wav`), not birds I recorded.** The place name and notes are what I typed on the command line. Every detection comes from the sample file (see the `source` column in `detections.csv`).

| Run | Notes typed | Audio | What it shows |
|---|---|---|---|
| [`2026-10-10_fish-creek`](2026-10-10_fish-creek/journal.md) | 1 °C, light wind, sunny | the 2-min sample | 5 species, 13 detections. The journal matches the table. |
| [`2026-10-11_fish-creek`](2026-10-11_fish-creek/journal.md) | 1 °C, light wind, snowy | the 2-min sample plus my own ~25 s recording in the snow | Same 5 species, all from the sample file. **My own recording produced no detections.** |

## What the second run's journal got wrong

The journal is written by a small local model (`gemma3:4b`), and these runs show why TrailBirder keeps the raw table and a clip for every species:

- **It misread a number.** The table says 1 Black-capped Chickadee clip; the journal says "11 clips".
- **It used general knowledge that's wrong for the season.** It suggests looking for the Goldfinch's "bright yellow plumage", but American Goldfinches are olive-brown by October.

Neither mistake came from BirdNET. The table and `detections.csv` are the source of truth; the journal is a summary.
