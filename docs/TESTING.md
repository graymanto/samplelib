# Testing

## Automated

`./dev.sh test` builds SampleLib, then runs `tests/smoke.py` against the real
executable. The script makes temporary synthetic WAVs, including a synthesized
120 BPM drum loop and a few drum hits, plus a fake ConvertWithMoss-compatible
converter. It checks the following, and removes everything it made afterwards:

- **Catalogue:** scanning (full, incremental and fast) and inference.
- **Search:** search and typed filters, facets, favourites and saved searches.
- **Corrections:** corrections and rules surviving rescans.
- **Instruments:** discovery, SFZ export (referenced, portable and round-robin), and conversion with a HALion fallback and repeat skipping.
- **Machines:** renames that leave files alone, catalogue export and import, and remapping on a second simulated machine with storage disconnected.
- **Kits and jams:** kit trees, random kits and jams, with exact copies skipped.
- **Slicing:** 16 hits found within 12 ms, beats, kinds and notes; kit layout, grid, manual cuts, the slice limit, and errors.
- **Analysis:** limits and progress, a tempo measured for an unnamed loop, named tempos left alone, and duplicate groups.
- **Similar:** the closer of two kicks ranked first, the exact copy left out, multiple seeds, and typed queries.

## On a real library (macOS, Apple Silicon, December 2026)

On a catalogue of 4,976 samples:

- **Analysis:** about 80 s in full. It measured 9 tempos and 16 keys where names gave none.
- **Tempo and key accuracy:** tuned against loops whose names do give one, so those served as the answer. Measured tempos were exact about nine times in ten, and given for about 40% of those loops. Keys were given only when clear, and about 87% of those agreed with the name.
- **Similar:** six in ten of a one-shot's ten nearest neighbours were the same instrument, against about one in eight by chance. For loops it was 37% against 6%.
- **Slicing:** a 124 BPM drum loop gave 34 slices on the beat grid, with kicks, snares and hats on their GM notes. Hit classification was right about three times in four on labelled one-shots.
- **Duplicates:** 31 groups of identical audio, for example the same sax loop in two folders.

## Not yet tested

Real ConvertWithMoss conversions across formats, MSoundFactory playback,
Windows, and catalogues far larger than the one above. No external converter or
sample content is bundled.
