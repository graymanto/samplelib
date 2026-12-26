# Roadmap

Where SampleLib is, and where it is going. The REAPER browser has its own
roadmap for interface work; anything that needs catalogue knowledge is built
here first.

## Done

**Catalogue**
- Logical libraries with per-machine roots and prefix mappings. Search works with drives disconnected.
- Incremental scanning of headers and supported patches.
- Inference of type, instrument, root, tempo and key, with corrections and rules that survive rescans.
- Non-destructive display-name plans.
- Catalogue snapshots for moving between machines.

**Search**
- FTS5 search with fuzzy word matching and typed fields.
- Facets for autocomplete.
- Favourites (`fav:yes`) and saved searches.

**Instruments**
- Discovery of pitched multisamples, one-shot banks and patches.
- Native SFZ export, referenced or portable.
- Batch conversion through ConvertWithMoss, with conservative fallbacks and history.

**Kits and jams**
- Drum folder trees and complete-kit detection.
- Random kits from a pack, query or folder.
- Jams of loops at one tempo and key.
- Exact copies skipped in both.

**Analysis (opt-in, incremental, versioned)**
- Sound profiles, audio fingerprints, and cautious tempo and key detection for loops whose names give none.
- Measured values never override named or manual ones, and are marked `detected`.

**Similar sounds and duplicates**
- `similar` ranks by weighted distance over the profiles, with one or several seeds and any search as a filter.
- `duplicates` groups identical audio.

**Slicing**
- Transient, grid or manual cuts.
- A guess at the kind of each hit.
- Order or General MIDI kit layouts, and beat positions for MIDI patterns.

## Next

1. **Better listening.** Classify one-shots by sound where names say nothing,
   detect loops that are not labelled as loops, and improve key detection for
   short loops (currently given only when clear). Measure pitch and cents for
   tonal one-shots. Keep every result versioned with its confidence.
2. **Similarity you can steer.** Weights for timbre against rhythm, "same pack"
   or "anywhere" scopes, and a 2-D layout of a seed's neighbourhood for a
   map-style browser, inspired by XO.
3. **Varied instruments.** `instrument vary SEED --keys 16 --seed 42`: similar
   but distinct sounds across keys, reproducible from the seed, with available
   files only, then exported like any other mapping.
4. **Getting audio into projects safely.** A command that copies the files a kit,
   jam or project uses into a chosen folder, or into a managed audio pool on this
   machine. It would record where each copy came from, so the catalogue still
   knows the original. Never automatic, never a move.
5. **Slicing extras.** Choke groups for hats, trimming silence, and exporting a
   sliced kit to SFZ with per-region offsets.
6. **Ratings and notes,** if favourites and tags are not enough.

## Hardening

- More embedded metadata: ID3, BWF, iXML and vendor sidecars. Formats beyond WAV for headers and analysis.
- Real ConvertWithMoss versions and formats on macOS and Windows; parse patch references instead of inferring them.
- Large catalogues: streamed results, batched writes, cancellation and resume, scan summaries.
- Missing, archived and cloud-placeholder files, and conflicting copies across roots. Never remove records automatically.

## Later

- Catalogue sync between machines, as a merge over SSH or an exchange file rather than a shared live database. Manual edits are kept separate from inferred values, conflicts are reported, and nothing is deleted because a file is missing locally. Rules and saved searches are shared; root mappings stay per machine.
- Optional external analysers (aubio, Essentia, FFmpeg), if their accuracy beats the built-in measures enough to justify the install.
- Sample transforms that write new files: trims, fades, tuning, loop points. Each records where it came from, and originals are never touched.

## Not planned

Commercial distribution, a playback engine, cloud dependencies, forced
renaming, a server, ORM or DI framework, copies of other products' interfaces,
or GPU requirements.
