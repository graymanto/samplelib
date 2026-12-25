# Roadmap

## v0.1 delivered — first CLI

- Logical libraries, multiple root paths and prefix mappings; offline search.
- Incremental passive audio/header scan and supported patch discovery.
- SQLite FTS5 with structured filters; user overrides and grouping rules.
- Non-destructive logical filename normalization.
- Pitched and kit mapping, velocity groups, round robin, WAV loop points.
- SFZ referenced/portable native exports, batch conversion adapter with
  conservative fallback, history and per-candidate status.
- Catalogue snapshot export/import, no server or concurrent remote access.
- CLI JSON output and process-level tests.

## v0.1.x — validate and harden on Ian's real library

1. Test real Loopcloud/LANDR sample pack naming and metadata (including vendor
   tags and proprietary external metadata). Collect anonymized filename/header
   examples. Add fixture-based regressions. Support more embedded tags (ID3,
   BWF, iXML, ACID, metadata sidecars) and additional audio headers; distinguish
   root pitch from musical key. Bare filename BPM numbers are accepted only
   on loops or when the length fits a whole number of beats; add provider-specific
   rules where that is not enough. Allow per-library octave rules.
2. Validate real ConvertWithMoss CLI versions/format IDs, exact patch/sample
   references and outputs on macOS and Windows. Current adapter matches by
   stem/scope and validates a simple SFZ subset; improve mapping identity by
   parsing patch references, constrain directory scans per batch, skip duplicate
   external conversions and preserve only referenced audio. Never attempt
   to bypass encrypted formats. Add optional legacy HALion converter adapter if
   a working installed utility is available.
3. Audition SFZ in sfizz, DecentSampler conversion and MSoundFactory. Verify
   loop points, velocity, paths, RR behavior; add exporter compatibility flags.
   Explore user-authorized Melda batch import automation only if stable API exists.
4. Add sample sets, explicit user-defined candidate memberships, richer
   grouping overrides (articulation, vendor aliases, naming captures), candidate
   persistence, ID files/lists and preview/approve plans. Add configurable
   instrument key range, velocity thresholds, exclusive groups for hats, etc.
5. Performance tests on million-file indexes. Stream SQL results; batch
   prepared upserts, measure scan time, add cancellation and resume. Discovery
   currently loads catalogue metadata, and may need a persistent group index.
   Add indexed normalized path tokens, ranking, facets, aliases, substring/fuzzy
   search, saved queries, favourites, ratings, source-pack registration and
   user annotation. Current search is AND/prefix/exclusion/typed filters.
6. Strengthen conversion signatures (content hashes only when beneficial,
   converter version, actual sample references instead of inferred candidates,
   local output verification). Make conversion records explicitly per-machine.
   Add partial failure reporting per instrument and structured progress events.
7. Explicitly manage missing/archived state, cloud placeholder availability and
   multiple roots with conflicting copies. Add scan completeness/error summaries,
   archive listing without extraction and safe restoration of selected files.
   Never auto-remove catalogue records. Improve fast-scan semantics: unchanged
   rich metadata is retained; changing rules with --fast can discard header
   data, so use a normal scan when changing rules. Add atomic multi-item override
   transactions and robust snapshot replacement locks.

## v0.2 — Audio analysis, optional Python/native tools

Independent versioned analysis records per sample/content signature, containing
algorithm version, confidence, observations and timestamp. Keep existing manual
values authoritative. Header scan must remain cheap and usable without optional
tools. Only analyze selected available audio; persist results even if later offline.

- Fundamental pitch / note detection and cents deviation, confidence for
  polyphonic/unpitched material. BPM/key detection where meaningful.
- Transients, silence, loudness, peak/RMS, spectral features, waveform
  thumbnails, loop point suggestions. Tag inference based on acoustic features.
- Optional aubio/librosa/Essentia/FFmpeg adapters: evaluate accuracy, licensing,
  install size, speed and cross-platform availability. Prefer one persistent
  batch worker over interpreter startup per sample. Cache decoded features.

## v0.3 — Similarity search and creative instrument generation

A particularly important requested feature: find samples that sound alike
and assign related but different samples to adjacent sampler keys, inspired
by the workflow of LANDR's sampler (not its interface or proprietary assets).

- Compute versioned compact feature vectors (e.g. timbre/MFCC, spectral
  envelope, transient character, pitch, duration) or evaluate an audio
  embedding model. Keep vector normalization and provenance.
- Index independent of local audio; query against all or available-only,
  filter by pack, category, note, length, BPM etc. Start with exact vector
  distance for a narrow filtered pool before considering ANN/vector extension.
- `samplib similar SAMPLE_ID --local --limit 50 --type oneshot` (proposed).
- `samplib instrument vary SAMPLE_ID --keys 16 --seed 42 --similarity 0.8
  --mapping kit --dry-run` (proposed). Seeded random selection from filtered
  nearest neighbors, no repeats, optional diversity threshold. Return candidate
  distances, assignments and selection rationale. Save seed and chosen sample
  IDs to reproduce an instrument. Preview/replace individual selections, then
  generate SFZ. For pitched material, allow root-aware mapping and optional
  pitch correction; kit mode always maps each sample to its own key. Offer
  multiple strategies: tight similarity, exploration, matching transients,
  same pitch, spread across pitch. No audio modification by default.
- Audio fingerprints/exact content duplicate detection, then near-duplicates.
- Similarity-based multi-sample selection must never silently use an offline
  file for exports. A catalogue search may show offline neighbors for later
  retrieval, but actual instrument generation verifies availability.

## v0.4 — Sample transforms and creative utilities

Transient slicing with kit output, grid-based chops, optional silence
trimming, gain/normalization, fades, tuning, loop finding/crossfades, round
robin suggestions, automatic velocity estimates. Every edit generates a
derived sample rather than overwriting an original. Record provenance and
transform settings. Provide dry-run and waveform preview data.

## v0.5 — Catalogue portability and sync

Current users copy a consistent SQLite snapshot between hosts when necessary.
No need for a server or shared writable database.
Future merge/sync over SSH/scp or a local exchange file. Stable logical path IDs
already permit deterministic reconciliation. Add persistent library UUIDs or
document immutable logical IDs; add per-record revision metadata, per-machine
IDs, edit timestamps and tombstones for explicit removals. Keep inferred
metadata separate from manual edits; design field-level merge with conflict
report, no last-write-wins deletion on missing local files. Export versioned
changes or reconcile two complete snapshots; start with dry-run and backup.
Share rules and saved searches, but leave root mappings, executable paths and
machine-specific state local. Do not copy a live SQLite database while open.

## v0.6 — GUI

A separate UI consuming CLI JSON or shared C# services. Fast faceted search,
offline indicator, source pack retrieval, audition and tempo sync, waveform
and transient views, drag and drop to REAPER, instrument candidate browse,
key/velocity grid editing, one-click SFZ exports and similarity-driven
random sampler construction. The GUI must not own business logic or require
reindexing. Consider Avalonia, a local web UI or another lightweight cross-
platform toolkit when the interaction model is clearer.

## Architectural non-goals

No commercial product requirements, proprietary playback engine, cloud-only
dependency, forced renaming, server/ORM/DI framework, exact recreation of
another product's proprietary UI, premature ANN index or GPU prerequisite.
