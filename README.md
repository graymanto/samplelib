# SampleLib

A personal catalogue for your sample packs. Point it at the folders where your
samples live and it learns what each file is: one-shot or loop, which
instrument, root note, tempo and key. It also learns what each sample sounds
like. Then you can search everything at once, even packs on a drive that is not
connected, and build instruments, drum kits and jams from them.

SampleLib is a small command-line program with a SQLite database. It never
moves, renames or edits your sample files. Everything it learns, and every
correction you make, lives in its own catalogue.

It is also the engine behind [SampleLib for REAPER](../ReaperSampleLib), which
puts all of this in a browser inside REAPER. This README covers the command
line.

## Getting started

Install the .NET 11 SDK (see `global.json`), then from this folder:

```sh
./dev.sh setup
./dev.sh publish      # builds publish/samplib for this machine
./publish/samplib help
```

`./dev.sh deploy` publishes and copies the executable to `SAMPLELIB_DEPLOY_DIR`.
Set that in your environment or in a local `.env` file, for example
`SAMPLELIB_DEPLOY_DIR=~/bin`. On Windows use `./dev.ps1` with PowerShell 7; the
executable is `samplib.exe`. The published program is a single self-contained file.

Every command takes `--help`, for example `samplib slice --help`, and `--json` for
machine-readable output.

### Add your first library

```sh
samplib init
samplib library add loopmasters --name "Loopmasters" --root "/Volumes/Samples/Loopmasters"
samplib scan loopmasters
samplib search flute
```

A library is a name for a collection, not a folder. The same library can live in
different places on different machines, or be split across folders:

```sh
samplib library map loopmasters "$HOME/Samples/Loopmasters"
samplib library map loopmasters "$HOME/Downloads/Organic House" --prefix "Organic House"
samplib library list
```

SampleLib uses whichever location exists on this machine; a more specific
prefix wins over a broader root. A sample's identity comes from its library and
its path within it, so a library ID should never change once set.

The catalogue lives in your user application-data folder (`samplib init` prints
where). Use `--home DIR` or `SAMPLIB_HOME` to keep a separate one, for example
for testing.

## Finding sounds

```sh
samplib search "flute type:oneshot -distorted"
samplib search "bass loop bpm:120..128" --local
samplib search 'key:"D minor" instrument:pad'
samplib search "fav:yes"
```

Words are combined, and a leading minus excludes. Each word matches the start
of words after simple stemming, so `hindustan` finds "Hindustani" and `strings`
finds "String". Words of three letters or more also match inside names.
Underscores, hyphens and camelCase split names into words, so `XRC string`
finds `XRC_Ab_Dilruba_String_01`.

The fields are `type`, `library`, `pack` (part of the path), `instrument` (or `sound`), `key`, `kind`, `note`, `bpm`, `duration`, `channels` and `fav`. Numbers take ranges such as `bpm:120..128` and comparisons such as `duration:>=1`.

Results are audio only unless you add `--patches`. Add `--local` or `--offline`
to see only what is, or is not, on this machine.

A few helpers sit around search:

```sh
samplib facets kick --local           # the sounds, types, keys, tempos and packs in the results, with counts
samplib sample set ID favourite yes   # mark a favourite; --clear to unmark
samplib saved add "Dark kicks" "kick dark type:oneshot"
samplib saved list
samplib saved remove "Dark kicks"
```

## Listening to your library

Scanning reads only file names and headers, so it stays fast. To know what
things sound like, SampleLib measures the audio separately:

```sh
samplib analyze            # everything on this machine that has not been measured
samplib analyze --limit 300
```

For each sample this records:

- a short sound profile, used to find similar sounds;
- a fingerprint of the audio, used to find exact copies;
- for loops whose names give none, a tempo and a key.

About 5,000 samples take a minute or so. Only new or changed files are measured
next time, and the results stay usable when a drive is disconnected.

```sh
samplib similar --to ID --local                       # closest first, with a similarity score
samplib similar --to ID "type:oneshot instrument:snare"
samplib similar --to ID1,ID2 --limit 10               # one list per seed
samplib duplicates --local                            # the same audio shipped twice
samplib map ID                                        # it and its 80 nearest sounds on a plane
samplib map ID "type:oneshot" --limit 150
```

`similar` compares timbre, brightness, attack and decay, and for loops their
rhythm. Unless the query names a type, loops find loops and one-shots find
one-shots. Exact copies of the seed are left out. `map` places the same
neighbours on a plane (x and y from -1 to 1, the seed at 0,0) so that how far
apart two sounds sit is as close as possible to how different they sound, for a
browser to draw. Treat it as a way of exploring
rather than a verdict. On a real library of about 5,000 samples, six in ten of a
one-shot's ten nearest neighbours were the same instrument, against about one in
eight by chance.

Measured tempos and keys are deliberately cautious. SampleLib gives one only
when the audio clearly points to it, so many loops stay unknown rather than
being wrong. A measured value is marked as `detected` in the JSON. It never
replaces a value from the name, the file's header or your own correction.

## Slicing loops

```sh
samplib slice ID
samplib slice ID --layout kit
samplib slice ID --mode grid --division 16
samplib slice ID --sensitivity 0.8
samplib slice ID --at 0,0.48,0.97,1.45
samplib slice ./some/loop.wav
```

`slice` finds the hits in a loop and gives each slice's start and end, its pitch
when it has one clear note (`hz`, `pitch`), a guess at what it is, and the note to
play it on. A drum loop's slices are kick, snare, hat, open hat or percussion. A
tonal loop's (`"tonal": true`) are `note` or `other` (chords, noise), except with
`--layout kit`, which always treats a loop as drums. Pitch comes from YIN; when
the note it finds has no energy of its own (two notes at once, such as a melody
over a drone, repeat at a lower period that is not sounding), the strongest note
in the spectrum with its own harmonics is used instead. A loop counts as tonal when
it is catalogued as an instrument other than a drum sound, unless fewer than two
slices in five hold a clear note and they sound like a beat (two or more of kick,
snare and hats); with no sound in the catalogue, when at least two slices in five
hold a clear note. In a tonal loop cut by its hits, a cut also goes where the
pitch moves from one held note to another (each held for 160 ms) with no new
attack, as in a legato line, and is kept only when the notes either side differ.
Each slice also has a `tail`: where its sound ends (48 dB below its peak), so a
front end can trim the silence before the next cut.
With a tempo, it also gives the slice's beat in the loop, so a front end can write
a MIDI pattern that replays the loop. The file itself is not touched.

- **`--layout order`** (the default) puts every slice on its own note from `--start-note` (36).
- **`--layout kit`** keeps the cleanest one or two hits of each kind on General
  MIDI drum notes, and tells every other slice which of those to play. Cleanest
  means its energy sits most in its own kind's range, so a kick with a clap on
  top loses to a kick on its own even though it is louder.
- **`--layout notes`** puts each pitch found on its own MIDI note, using the
  longest take of it; the other takes play that note, and slices with no clear
  pitch are left out (`plays` is -1).
- **`--layout sounds`** puts each distinct sound on its own note from
  `--start-note` (36), lowest sounding first, and every other slice plays the
  closest. **`--distinct`** (0–1, default 0.5) sets how readily slices count as
  different sounds: higher finds more.
- **`--mode grid`** cuts every 1/`--division` note instead of at the hits.
- **`--at`** takes your own cut points in seconds.

The kind of each hit is a guess from its sound: right about three times in four
on a mixed set of drum hits.

## Kits and jams

```sh
samplib kit tree --local                      # folders of drum hits; "complete" marks a whole kit
samplib kit folders --local                   # whole-kit folders, ready to load
samplib kit random --seed 7                   # a kick, snare, hats and more from one pack
samplib kit random "dark" --library loopmasters --folder "Pack/Drums"
samplib jam --bpm 120 --key "A minor"         # loops at one tempo, in the key or its relative
samplib jam --bpm 118..124 --library loopmasters --folder "Pack/Loops"
samplib folders "type:loop" --local           # folders of matching samples, with counts
```

A jam picks one tempo inside a range, because loops play at their own speed.
Random kits and jams skip samples that are exact copies of each other.

## Building instruments

SampleLib groups samples that belong together into instrument candidates: a
pitched multisample, a one-shot bank, or an existing sampler patch.

```sh
samplib discover flute --local
samplib instrument show CANDIDATE_ID
samplib instrument build --candidate CANDIDATE_ID --dry-run      # the mapping as JSON
samplib instrument build --candidate CANDIDATE_ID --output ./Instruments
samplib instrument build ./Drums --mapping kit --start-note 36 --name "Vintage Kit"
```

- **Pitched mappings:** these split the keyboard halfway between root notes. Velocity layers are spread evenly over 1–127, and round robins become SFZ sequences.
- **Kit mappings:** each sample gets its own note.
- **SFZ output:** this refers to the original files by default. Add `--portable` to copy the audio beside the SFZ.

Check a dry run or a test instrument before bulk exports; SFZ players differ.

### Converting sampler patches

With [ConvertWithMoss](https://mossgrabers.de/Software/ConvertWithMoss/ConvertWithMoss.html)
installed, SampleLib can turn Kontakt, EXS24, DecentSampler, SoundFont and other
patches into SFZ:

```sh
samplib config set output "$HOME/Samples/Generated"
samplib doctor                       # shows which converter it found
samplib convert "/samples/Vintage Synths" --dry-run
samplib convert --candidate CANDIDATE_ID
```

SampleLib finds the converter on PATH, or in `/Applications` on macOS; set
another with `samplib config set converter PATH`. It prefers an existing SFZ,
checks the converter's output before publishing it, skips conversions it has
already done, and reports what it could not convert. Encrypted formats are not
attempted, and modern HALion is recorded as unsupported. Keep generated
instruments outside your scanned folders unless you want them catalogued too.

## Fixing what it got wrong

```sh
samplib sample show ID
samplib sample set ID type oneshot
samplib sample set ID note 60
samplib sample set ID instrument flute
samplib sample set ID bpm 120
samplib sample set ID key "D minor"
samplib sample set ID tags "acoustic airy"
samplib sample set ID note --clear
```

An ID can be shortened to any unambiguous prefix of four characters or more.
Your corrections survive rescans and always win. `--clear` removes your
correction; it does not delete what SampleLib inferred.

For whole folders or naming schemes, add rules:

```sh
samplib rule add '(^|/)Single_Hits(/|$)' --type oneshot
samplib rule add 'AB_Flt' --instrument flute --tag acoustic --group wooden-flute
samplib rule list
samplib scan loopmasters
```

Rules are case-insensitive regular expressions over the path and the file's
embedded text; the last matching rule wins. They are stored with this
machine's settings.

You can also plan tidier display names (the files keep theirs):

```sh
samplib rename plan "flute" --output plan.json
samplib rename apply plan.json
```

### How SampleLib reads your files

- **Root notes:** these come from the WAV header first, then the file name. C4 is MIDI 60. If your packs use C3, run `samplib config set middle-c-octave 3` and rescan. A root on an unpitched drum is ignored, because editors often write 60 by default.
- **Tempo:** SampleLib uses, in order:
  - `120bpm` or `bpm120` in the name or a folder;
  - the ACID header;
  - a bare 60–200 number in the name when the length is a whole number of beats;
  - an embedded `Tempo 120` that fits the length.

  An ACID tempo that disagrees with the file's length is ignored. One-shots never get a tempo from a bare number.
- **One-shot or loop:** a name token decides first, then the ACID header. Failing those, a named drum hit of 2.5 seconds or less counts as a one-shot.
- **Instrument:** the name is searched first, then embedded text, then folders from the nearest outwards. Instruments are normalised to one name each, such as `hat` for hi hat, hihat and HH.
- **Keys:** loop names that put a bare note after the tempo ("XRC 110 Db Harmonium Keys") are read as major keys.
- **Other formats:** audio other than WAV is catalogued by name only, for now.

## Copying audio for projects

```sh
samplib copy FILE... --to "My Song/Media/SampleLib"   # into a project's folder
samplib copy FILE... --pool                           # into the shared pool
samplib config set pool "~/Music/SampleLib Pool"
samplib origin "My Song/Media/SampleLib/Kick 01.wav"  # where a copy came from
```

`copy` copies files so a project keeps working when a drive is disconnected or the
project moves. The originals are never moved or changed. In a folder each file
keeps its own name; the pool (HOME/pool unless set) keeps the library's own paths
so every project shares one copy. A file with the same audio already there is
reused, and another file with the same name is left alone while the copy takes
"name 2". Every copy is recorded with the sample it came from, so `origin` (and a
copy of a copy) can still find it. The reply lists each source, its copy and its
status: `copied`, `existing`, `inside` (already in the folder) or `missing` (the
command then exits with 2).

## Moving to another machine

```sh
samplib catalog export ./catalog-snapshot.db
# copy it across, then on the other machine:
samplib catalog import ./catalog-snapshot.db
samplib library map loopmasters "D:/Samples/Loopmasters"
```

Export makes a consistent snapshot. Import replaces the catalogue (with
`--replace` if one exists, so back it up first). Where the samples live is set
per machine with `library map`. This is a snapshot copy, not a sync; see the
roadmap.

## Development

```sh
./dev.sh build
./dev.sh test        # builds, then runs the end-to-end smoke tests
./dev.sh format
```

The smoke tests (`tests/smoke.py`) generate synthetic WAVs, including a
synthesized drum loop for slicing, analysis and similarity, and a fake
converter. They drive the real executable through every command. No sample
content is in the repository.

Direct SQL with Microsoft.Data.Sqlite and FTS5; no ORM, DI or server. See
[AGENTS.md](AGENTS.md) for conventions and [docs/ROADMAP.md](docs/ROADMAP.md) for
what is next.
