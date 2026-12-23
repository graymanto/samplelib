# SampleLib project instructions

This is Ian's private, offline-first sample catalogue and instrument construction
CLI. Preserve the user's sample files and their source systems. Read README.md
and docs/ROADMAP.md before extending the app.

## Principles

- C#/.NET 10, direct parameterized SQLite SQL, simple modules, no ORM, container,
  server, DI framework or speculative abstractions. One project is sufficient.
- CLI first. Modules must remain callable independently of invocation and
  presentation. External tools behind small adapters using ProcessStartInfo
  ArgumentList, never shell interpolation.
- Stable catalogue identities use logical library ID plus normalized relative
  path. Absolute paths are machine-local and never primary identities.
- Scanning is additive/updating, never destructive; unplugging a disk or deleting
  a temporary local download must never remove its global catalogue record.
- Manual overrides must survive scan/rule changes. Maintain explicit metadata
  provenance. Do not use duration as primary one-shot classification.
- Do not rename, edit or move original sample files. Logical names only, or
  separately exported derivatives. Never overwrite existing instrument exports.
- SFZ is a portable interchange format, MSoundFactory the preferred destination.
  Keep full patch conversion separate from the native sample mapping engine.
- Be conservative with duplicate/group inference. Different mappings are not
  duplicates. If uncertain, report it and ask for mapping information.
- Avoid reading complete audio files during metadata scans. Audio analysis is
  opt-in, incremental and versioned. Do not sacrifice fast CLI startup.
- Human-friendly CLI, machine-readable JSON stdout, progress/diagnostics stderr.
  Keep existing command semantics stable. For new commands use explicit option
  validation. Use scoped test directories and synthetic audio.
- Do not claim cross-platform or real sampler/converter compatibility without
  testing. Record untested integrations and limitations in documentation.

## Source organization

src/SampleLib/Program.cs: command parsing, dispatch, configuration.
Models.cs: lightweight records and filesystem helpers.
Catalog.cs: schema, search, overrides, snapshot.
Scanner.cs: incremental indexing.
Metadata.cs: filename/folder/embedded WAV analysis.
Instruments.cs: grouping, mapping, SFZ generation, external conversion.
tests/smoke.py: process-level integration tests.
docs/ROADMAP.md: accepted feature direction and limitations.

Build and run tests as in README before handoff. Add regression tests for every
repaired behavior. No audio content, runtime outputs or private catalogue data
in Git. Use Git worktrees normally; no special agent framework required.
