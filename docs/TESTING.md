# v0.1 verification

Release build with .NET SDK 10.0.100 on Linux x64: passed, 0 warnings, 0 errors.
`tests/smoke.py`: passed against the Release DLL.

The executable test creates temporary synthetic WAV files, indexes them,
checks search/typed filters, tests incremental and fast scan, persists
manual corrections and tagging rules through rescans, discovers candidates,
validates a six-region round-robin SFZ export and portable sample copies,
checks logical renames without changing files, exports/imports a catalogue,
remaps storage on a second simulated machine, searches while the storage
is disconnected, tests a HALion unsupported-patch fallback and repeat
conversion skipping, then invokes a fake ConvertWithMoss-compatible
executable. Valid output is accepted; missing sample references are rejected.
Temporary test files are removed automatically.

The actual ConvertWithMoss binary and real-world patches, MSoundFactory
playback, macOS/Windows runtime and very large catalogues remain untested.
The adapter's source format keys were compared with the upstream
ConvertWithMoss detector prefixes (GitHub main, as available during development).
No bundled external converter or third-party sample library is included.
