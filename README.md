# SampleLib — v0.1.0

Personal, offline-first sample catalogue and instrument builder. A small C# CLI,
SQLite database and optional ConvertWithMoss adapter. No server, ORM, DI container,
or required Python runtime. The original sample packs remain untouched.

## Quick start

Install the .NET 11 SDK (see `global.json`). From the repository root:

```sh
./dev.sh setup
./dev.sh build
./dev.sh run help
./dev.sh publish
./publish/samplib help
```

With PowerShell 7, use `./dev.ps1` with the same commands. On Windows the
published executable is `publish/samplib.exe`. Publish builds a self-contained
single-file executable for the current OS and architecture, including native SQLite.
Native AOT and trimming remain disabled pending SQLite and serialization testing.

Run `./dev.sh deploy` to publish and copy the executable to `SAMPLELIB_DEPLOY_DIR`.
Set it in the environment or add this line to a local, Git-ignored `.env` file:

```dotenv
SAMPLELIB_DEPLOY_DIR=~/bin
```

An environment value takes precedence. The scripts expand a leading `~/` to your
home directory and resolve relative deployment paths from the repository root.

Use `./dev.sh --help` to list development commands and `./dev.sh test --help`
for help with a specific command. SampleLib accepts `--help` and `-h` on
commands and verbs, for example `samplib instrument build --help` or
`./dev.sh run instrument build --help`.

## Your first library

Use a separate test folder to start.

```sh
samplib init
samplib library add loopmasters --name "Loopmasters" --root "/Volumes/Samples/Loopmasters"
samplib scan loopmasters
samplib search "flute"
samplib search "flute type:oneshot" --local
samplib discover flute
```

A library is a logical ID, not a folder. File identity is a stable SHA-256 of the
logical library ID and exact relative path, not the absolute path or a content hash.
Case is preserved. Do not change an existing library ID when moving the library.

Map another root or even a single pack on your MacBook:

```sh
samplib library map loopmasters "$HOME/Samples/Loopmasters"
samplib library map loopmasters "$HOME/Downloads/Organic House" --prefix "Organic House"
samplib library list
```

Prefixes take priority over broader roots, then configuration order breaks ties.
An alternate location is used if the preferred path does not exist.
Different content with the same logical path is not intended to represent two
different samples; use separate library IDs for that.

The defaults are stored in the OS local application-data directory under
`samplib` (run `samplib init` to see exact path). Set `SAMPLIB_HOME` or use
`--home DIR` on any command for a separate catalogue, e.g. for testing.
Configuration is JSON to avoid another dependency.

```sh
samplib library unmap loopmasters "$HOME/Downloads/Organic House" --prefix "Organic House"
samplib catalog stats
samplib doctor
```

## Search

```sh
samplib search "flute type:oneshot -distorted"
samplib search "bass duration:1..5"
samplib search "kick note:41"
samplib search "percussion bpm:120..128"
samplib search 'key:"D minor"'
samplib search "pad* channels:2"
samplib search "flute library:loopmasters" --offline
samplib search "flute pack:Organic" --json
samplib search "flute" --instruments
samplib search "type:unknown" --limit 500
```

Free words are ANDed and a leading minus excludes. Every word matches as a
prefix of a stemmed word, so `hindustan` finds "Hindustani" and `strings` finds
"String"; words of three or more letters also match inside sample names.
Underscores, hyphens and camelCase split words, so `XRC string` finds
`XRC_Ab_Dilruba_String_01`. Use quoted phrases within the query string.
Fields: type, library, pack (path substring), instrument (or sound), key, kind, note (MIDI number), bpm, duration (seconds),
channels. Numeric fields accept ranges and comparison operators. Unknown fields
are errors. Search results include only audio by default; `--patches` includes
sampler patches as well. Default display limit is 100; use `--limit N`.

The full catalogue stays searchable with all drives disconnected. `--local`
and `--offline` check current file existence via the local mappings, not stale
availability state. Cloud placeholders may appear to exist despite not being
downloaded; provider-specific hydration checks are future work. Unknown metadata
does not match numeric filters. The CLI returns full sample objects in JSON.

### Filters, folders and generated kits

```sh
samplib facets [QUERY] [--local] [--limit N]   # sound, type, key, bpm and pack values with counts
samplib kit tree [QUERY] [--local]             # folders of drum hits; complete marks a whole kit
samplib kit folders [QUERY] [--local]          # complete kit folders as candidates
samplib kit random [QUERY] [--library ID --folder PATH] [--seed N]
samplib jam [QUERY] [--bpm N|A..B] [--key "A minor"] [--library ID --folder PATH] [--seed N]
samplib folders [QUERY] [--local]              # folders holding matching samples, with counts and jam roles
```

Each facet value carries the search token that selects it, e.g.
`key:"F minor"` or `bpm:123.5..124.5`, for autocomplete in a front end.
`kit tree` reports whole folders even when a query matched only some of their
hits. `kit random --folder` picks a kit from that folder and everything below it.

A jam BPM range picks one tempo inside it: loops play at their own speed, so a jam
never mixes tempos. An ACID tempo that disagrees with the chunk's own beat count
and the file length is ignored (exporters often leave it at 120); the name's
tempo, or beats over length, is used instead.

Loop names that put a bare note after the tempo ("XRC 110 Db Harmonium Keys")
are read as that major key.

## Fix metadata and create naming rules

```sh
samplib sample show SAMPLE_ID
samplib sample set SAMPLE_ID type oneshot
samplib sample set SAMPLE_ID note 60
samplib sample set SAMPLE_ID name "Soft wooden flute C4"
samplib sample set SAMPLE_ID instrument flute
samplib sample set SAMPLE_ID group wooden-flute-soft
samplib sample set SAMPLE_ID tags "acoustic airy dry"
samplib sample set SAMPLE_ID velocity 2
samplib sample set SAMPLE_ID rr 3
samplib sample set SAMPLE_ID bpm 120
samplib sample set SAMPLE_ID key "D minor"
samplib sample set SAMPLE_ID note --clear
```

Use an ID or unambiguous hexadecimal prefix (at least four characters).
Manual values override inferred ones across scans; --clear removes the manual
override rather than deleting the inferred value. Empty string can mark a
numeric field as deliberately unknown. Tags are additive to inferred tags.

```sh
samplib rule add '(^|/)Single_Hits(/|$)' --type oneshot
samplib rule add 'AB_Flt' --instrument flute --tag acoustic --group wooden-flute
samplib rule add 'AB_Flt' --name Flute
samplib rule list
samplib scan loopmasters
```

Regex rules apply case-insensitively against logical path and WAV embedded text.
Later matching rules win for singular fields. Name replacement operates on
the original filename stem. Group is a fixed group name, useful with poorly
named multisamples. Rules are machine-local in config.json for now; copy the
rules array separately when moving to another machine.

The parser uses filename root notes, explicit velocity/RR/BPM tokens, nearest
classification evidence (filename, WAV embedded text, nearest directory), and
WAV RIFF fmt/data/smpl/inst/acid plus textual tag chunks. Duration is not a classifier.
Tempo comes from, in order: `120bpm`/`bpm120` in the filename or a folder, the ACID
chunk tempo, a bare 60–200 number in the filename when the length is a whole number
of beats (or it is the only such number on a loop), and an embedded `Tempo 120` label
that fits the length. One-shots never get a bare-number tempo. Without a one-shot or
loop token, the ACID one-shot flag or beat count decides; failing that, a named drum
hit (kick, snare, clap, hat, cymbal, tom, percussion) of up to 2.5 s is a one-shot.
Instruments are normalized to one canonical name (`hat` for hi hat/hihat/HH, `kick`
for bass drum/BD, and so on), searching the filename first, then embedded text, then
folders from the nearest outwards. A WAV root on an unpitched drum is ignored, as
sample editors often write a default of 60; it stays visible under `audio.root`.
Other audio formats are catalogued by filename without header decoding in v0.1.
C4=MIDI 60 by default; set `samplib config set middle-c-octave 3` if appropriate
for your collection, then rescan. Known WAV root metadata takes precedence.
Conventions vary; inspect inferred notes/layers before exporting.

Logical naming plans never rename any physical files:

```sh
samplib rename plan "flute" --output plan.json
samplib rename apply plan.json
```

Review proposed changes before applying. The plan contains current and proposed
logical names; stale plans are refused. Original filenames and sampler references
remain intact.

## Build instruments

```sh
samplib discover flute --local
samplib instrument show CANDIDATE_ID
samplib instrument build --candidate CANDIDATE_ID --dry-run
samplib instrument build --candidate CANDIDATE_ID --output ./Instruments
samplib instrument build ./Flute --name "Wooden Flute" --mapping pitched
samplib instrument build Flute_C4.wav Flute_F4.wav --name "Flute"
samplib instrument build ./Drums --mapping kit --start-note 36 --name "Vintage Kit"
samplib instrument build --query "flute pack:Organic type:oneshot" --mapping pitched --dry-run
```

Pitched maps divide the keyboard at midpoints between root notes. Marked
velocity groups are evenly distributed over velocities 1–127 (not original
instrument velocity thresholds). Explicit round robins get SFZ sequence
opcodes. Ambiguous duplicate notes or missing pitches are rejected in pitched
mode. Kit mode maps each sample to a distinct note in input order (folder
enumeration is deterministic, but not drum semantic/GM mapping). Explicit
--mapping pitched can combine different stems; inspect the dry run.

Default output references original sample paths relative to the SFZ where
possible, so it uses little extra space. `--portable` copies only selected audio
beside the SFZ. Native generated SFZ is a basic multisample definition. It does
not implement the full SFZ specification. WAV loop metadata is retained in
pitched mode. MSoundFactory and other SFZ players may implement different
subsets of SFZ; audition one or two test instruments before using bulk imports.
A referenced export may need regeneration when moving to another host.

## Bulk patch conversion

Install [ConvertWithMoss](https://mossgrabers.de/Software/ConvertWithMoss/ConvertWithMoss.html)
separately, then use `samplib doctor` to check which executable SampleLib found:

```sh
samplib config set output "$HOME/Samples/Generated"
samplib doctor
samplib convert "/samples/Vintage Synths" --dry-run
samplib convert "/samples/Vintage Synths"
samplib convert --query "flute" --dry-run
samplib convert --candidate CANDIDATE_ID --no-fallback
```

Windows looks for `ConvertWithMossCLI.exe` on PATH. macOS looks for
`ConvertWithMoss` on PATH, then checks `/Applications/ConvertWithMoss.app`.
Use `samplib config set converter PATH` to override discovery with an executable
path or, on macOS, a path to the ConvertWithMoss `.app` bundle.
`samplib doctor` reports the resolved executable in `converterPath`.

The ad hoc folder input works without indexing; conversion is recursive by
default. Candidates try SFZ first, then Kontakt, EXS24, DecentSampler,
SoundFont, and other adapter formats. Modern HALion is recorded as unsupported;
native fallback can only reconstruct sufficiently unambiguous WAV mappings.
The wrapper uses the converter's directory interface so it preserves original
source context. It stages output, selects an unambiguous matching SFZ, checks
its simple sample references, publishes staged files and writes conversion.log.
A converter may copy more audio than the selected patch needs, because it
operates on a directory. The referenced/portable switch applies to native
exports, not converter output. Test against your installed converter version.

Alternative representations are grouped conservatively by library, relative
scope and stem. Different same-format patches in one group are kept separate.
No content-hash deduplication yet. Successful results are recorded using a
signature of indexed inputs, paths and options; repeated unchanged conversions
are skipped if output exists. Changed sources require explicit new output or
removal of the old export, not overwriting. This is deliberately conservative.
Converter errors, unsupported formats, unmatched names, and incomplete
fallbacks are reported. Failures return exit code 2; invalid CLI usage returns 1.

Do not place generated instruments under a scanned source tree unless you want
them indexed too. Absolute output paths and the conversion history are local
to the exporting host; catalogue copying does not copy generated audio.

## Move the catalogue to another machine

```sh
samplib catalog export ./catalog-snapshot.db
# Copy the file (for example with scp or an external drive).
samplib catalog import ./catalog-snapshot.db
samplib library map loopmasters "D:/Samples/Loopmasters"
samplib search flute
```

Export uses SQLite's backup operation; imports validate a supported schema and
integrity. Existing catalogues require --replace explicitly; first back them
up. Stop other CLI processes before replacement. This is snapshot replacement,
not a merge. You can copy catalog.db directly only when the tool is closed.
Paths/configuration are independent and should not overwrite those on another
machine. No multi-machine live SQLite access. See docs/ROADMAP.md for sync plans.

## Development and verification

```sh
./dev.sh test
```

Use `./dev.sh format` (also available as `spacing`) to run the Spacing tool
imported from Ascom.Environment, then the repository-local CSharpier tool.
Setup restores the NuGet dependencies and CSharpier.

The Python smoke tests create synthetic WAV files and a fake converter (POSIX).
The .NET 11 scripts and bundle were exercised on Apple Silicon macOS.
The standard macOS ConvertWithMoss bundle was tested with a synthetic SFZ.
Other real patch formats, Windows publishing, and MSoundFactory playback remain
untested. No real sample content is bundled.
See docs/ROADMAP.md and AGENTS.md for the next development increments.
