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
- A guess at the kind of each hit: kick, snare, hat, open hat or percussion for drums; note or other for tonal loops.
- Pitch per slice (YIN, checked against the spectrum so a melody over a drone is not read as their common low note), and whether a loop is tonal.
- Layouts: every slice in order, a General MIDI kit, each pitch on its own note (`notes`), or each distinct sound on its own note from C2 (`sounds`, with `--distinct`).
- Beat positions for MIDI patterns.

- Cuts where the pitch changes in tonal loops, and where each slice's sound ends (`tail`).

**Copies**
- `copy` puts sample files in a project folder or the shared pool, reusing identical audio, and `origin` traces a copy back to its sample.

**Map**
- `map` lays a seed and its nearest sounds out on a plane by how alike they sound (classical scaling over the similarity distances).

## Next

1. **Better listening.** Classify one-shots by sound where names say nothing,
   detect loops that are not labelled as loops, and improve key detection for
   short loops (currently given only when clear). Store pitch and cents for
   tonal one-shots in the catalogue (slices already measure them). Keep every
   result versioned with its confidence.
2. **Similarity you can steer.** Weights for timbre against rhythm, and "same
   pack" or "anywhere" scopes, for both `similar` and `map`.
3. **Varied instruments.** `instrument vary SEED --keys 16 --seed 42`: similar
   but distinct sounds across keys, reproducible from the seed, with available
   files only, then exported like any other mapping.
4. **Slicing extras.** Rendering slices to files of their own (for round robins
   and samplers without offsets), recorded like copies.
5. **Ratings and notes,** if favourites and tags are not enough.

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
