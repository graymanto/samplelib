"""Integration tests using synthetic WAVs; no audio library or converter required."""
import json
import math
import os
import pathlib
import shutil
import subprocess
import sys
import tempfile
import wave

APP = sys.argv[1:] or ["dotnet", "run", "--project", "src/SampleLib", "--"]
def invoke(home, *args, status=0):
    p = subprocess.run([*APP, "--home", str(home), "--json", *map(str,args)], capture_output=True, text=True)
    if p.returncode != status:
        raise AssertionError(f"{args}: expected {status}, got {p.returncode}\n{p.stdout}\n{p.stderr}")
    if p.stdout.strip():
        return json.loads(p.stdout)

def wav(path):
    path.parent.mkdir(parents=True,exist_ok=True)
    with wave.open(str(path),"wb") as f:
        f.setnchannels(1);f.setsampwidth(2);f.setframerate(44100);f.writeframes(b"\0\0"*4410)

with tempfile.TemporaryDirectory() as tmp:
    base=pathlib.Path(tmp);root=base/"store";home=base/"app"
    help_home = base / "help-home"
    for topic in (
        "init", "doctor", "config", "config set",
        "library", "library add", "library map", "library list", "library unmap",
        "scan", "search", "sample", "sample show", "sample set",
        "rule", "rule add", "rule list", "discover", "instrument",
        "instrument show", "instrument build", "convert", "rename", "rename plan",
        "rename apply", "catalog", "catalog stats", "catalog export", "catalog import",
        "slice", "copy", "origin", "map", "analyze", "similar", "duplicates", "saved", "saved add", "saved list", "saved remove",
    ):
        for flag in ("--help", "-h"):
            result = subprocess.run(
                [*APP, "--home", str(help_home), *topic.split(), flag],
                capture_output=True, text=True, check=True,
            )
            usage = [line for line in result.stdout.splitlines() if line.startswith("Usage:")]
            prefix = f"Usage: samplib {topic}"
            assert usage and all(line == prefix or line.startswith(prefix + " ") for line in usage), result.stdout

    for arguments, expected in (
        (["--help"], "Usage: samplib [--home DIR]"),
        (["help", "discover"], "4. Local samples / total samples (0/0 for a patch-only candidate)"),
        (["search", "--help"], "6. Library ID and relative path (LIBRARY:PATH)"),
        (["search", "--help"], "With --instruments, the text output columns are\n1. Candidate ID"),
        (["help", "catalog", "import"], "Usage: samplib catalog import FILE"),
        (["catalog", "--help", "export"], "Usage: samplib catalog export FILE"),
    ):
        result = subprocess.run(
            [*APP, "--home", str(help_home), *arguments],
            capture_output=True, text=True, check=True,
        )
        assert expected in result.stdout, result.stdout

    invalid = subprocess.run(
        [*APP, "--home", str(help_home), "catalog", "missing", "--help"],
        capture_output=True, text=True,
    )
    assert invalid.returncode == 1 and "Unknown help topic: catalog missing" in invalid.stderr
    assert not help_home.exists()

    for note in ["C4","F4","A4"]:
        for rr in [1,2]:
            wav(root/"Pack"/"One Shots"/f"Flute_{note}_RR{rr:02}.wav")
    wav(root/"Pack"/"Loops"/"Flute_120bpm_Dm.wav")
    wav(root/"Pack"/"Other"/"unknown.wav")
    wav(root/"Pack"/"One Shots"/"Kick_1.wav")
    wav(root/"Pack"/"One Shots"/"Snare_2.wav")
    invoke(home,"init")
    invoke(home,"library","add","test","--root",root,"--source","Example")
    scan=invoke(home,"scan");assert scan["addedOrUpdated"]==10,scan
    assert invoke(home,"scan")["unchanged"]==10
    assert invoke(home,"scan","--fast")["unchanged"]==10
    flute=invoke(home,"search","flute type:oneshot","--local");assert len(flute)==6,flute
    assert {s["note"] for s in flute}=={60,65,69}
    assert all(s["audio"]["duration"]==0.1 for s in flute)
    assert len(invoke(home,"search","flute bpm:119..121"))==1
    assert len(invoke(home,"search","flute -type:loop"))==6
    unknown=invoke(home,"search","unknown")[0]["id"]
    invoke(home,"sample","set",unknown,"type","oneshot")
    invoke(home,"sample","set",unknown,"note","72")
    invoke(home,"sample","set",unknown,"name","Reclassified")
    invoke(home,"scan","--force")
    assert invoke(home,"search","reclassified")[0]["note"]==72
    invoke(home,"rule","add","unknown\\.wav","--tag","special")
    invoke(home,"scan")
    assert invoke(home,"search","special")[0]["id"]==unknown
    c=invoke(home,"discover","flute");assert len(c)==1,c
    assert len(c[0]["samples"])==6
    output=base/"out"
    result=invoke(home,"instrument","build","--candidate",c[0]["id"],"--output",output,"--name","Flute","--portable")
    sfz=pathlib.Path(result["output"]);text=sfz.read_text()
    assert text.count("<region>")==6 and "pitch_keycenter=60" in text and "seq_length=2" in text
    assert len(list((output/"Flute Samples").glob("*.wav")))==6
    assert len(invoke(home,"rename","plan","flute"))==6
    plan=base/"plan.json";invoke(home,"rename","plan","flute","--output",plan)
    invoke(home,"rename","apply",plan)
    assert len(list(root.rglob("Flute_*.wav")))==7
    assert len(invoke(home,"search","flute type:oneshot"))==6
    snapshot=base/"snapshot.db";invoke(home,"catalog","export",snapshot)
    offline=base/"offline";invoke(offline,"catalog","import",snapshot)
    assert len(invoke(offline,"search","flute"))==7
    assert invoke(offline,"search","flute","--local")==[]
    invoke(offline,"library","map","test",root)
    assert len(invoke(offline,"search","flute","--local"))==7
    root.rename(base/"detached")
    assert invoke(home,"scan")["offlineRoots"]==1
    assert len(invoke(home,"search","flute","--offline"))==7
    assert invoke(home,"search","flute","--local")==[]
    (base/"detached").rename(root)
    # Unsupported patch, matched with samples by conservative stem and scope.
    fallback=root/"Fallback";wav(fallback/"Samples"/"Bass_C4.wav");wav(fallback/"Samples"/"Bass_G4.wav")
    (fallback/"HALion").mkdir();(fallback/"HALion"/"Bass.fxp").write_bytes(b"dummy")
    invoke(home,"scan")
    candidate=invoke(home,"discover","bass")[0]
    report=invoke(home,"convert","--candidate",candidate["id"],"--output",base/"converted")
    assert report[0]["status"]=="built",report
    report=invoke(home,"convert","--candidate",candidate["id"],"--output",base/"converted")
    assert report[0]["status"]=="skipped",report
    # External converter integration with a deterministic substitute executable.
    # Real ConvertWithMoss is not required for the test.
    if os.name != "nt":
        fake=base/"fake-converter"
        fake.write_text("""#!/usr/bin/env python3
import pathlib,sys,shutil
assert sys.argv[1:5] == ['-s','nki','-d','sfz']
source,target=map(pathlib.Path,sys.argv[5:7])
assert (source/'Piano.nki').exists()
(target/'Samples').mkdir()
shutil.copyfile(source.parent/'Samples'/'Piano_C4.wav',target/'Samples'/'C4.wav')
(target/'Piano.sfz').write_text('<region> sample=Samples/C4.wav pitch_keycenter=60 lokey=0 hikey=127\\n')
(target/'Other.sfz').write_text('<region> sample=broken.wav')
print('mock success')
""")
        fake.chmod(0o755)
        invoke(home,"config","set","converter",fake)
        doctor=invoke(home,"doctor")
        assert doctor["converterOnPath"] and pathlib.Path(doctor["converterPath"]).samefile(fake)
        if sys.platform == "darwin":
            standard=pathlib.Path("/Applications/ConvertWithMoss.app/Contents/MacOS/ConvertWithMoss")
            if standard.is_file():
                env={**os.environ,"PATH":os.defpath}
                dotnet=shutil.which(APP[0])
                command=[dotnet or APP[0],*APP[1:],"--home",str(base/"default converter"),"--json","doctor"]
                doctor=json.loads(subprocess.check_output(command,env=env,text=True))
                assert doctor["converterOnPath"] and pathlib.Path(doctor["converterPath"]).samefile(standard)
            bundle=base/"Custom ConvertWithMoss.app"
            launcher=bundle/"Contents"/"MacOS"/"ConvertWithMoss"
            launcher.parent.mkdir(parents=True)
            fake.rename(launcher)
            fake=launcher
            invoke(home,"config","set","converter",bundle)
            doctor=invoke(home,"doctor")
            assert doctor["converterOnPath"] and pathlib.Path(doctor["converterPath"]).samefile(launcher)
        piano=root/"Piano"
        wav(piano/"Samples"/"Piano_C4.wav");wav(piano/"Samples"/"Piano_F4.wav")
        (piano/"Kontakt").mkdir();(piano/"Kontakt"/"Piano.nki").write_bytes(b"dummy")
        invoke(home,"scan")
        candidate=invoke(home,"discover","piano")[0]
        planned=invoke(home,"convert","--candidate",candidate["id"],"--output",base/"patched","--dry-run")
        assert planned[0]["status"]=="planned" and not (base/"patched").exists()
        report=invoke(home,"convert","--candidate",candidate["id"],"--output",base/"patched")
        assert report[0]["status"]=="converted",report
        generated=pathlib.Path(report[0]["output"])
        assert generated.exists() and (generated.parent/"Samples"/"C4.wav").exists()
        assert not (generated.parent/"Other.sfz").exists()
        assert (generated.parent/"conversion.log").exists()
        fake.write_text(fake.read_text().replace("sample=Samples/C4.wav","sample=Samples/MISSING.wav"))
        report=invoke(home,"convert","--candidate",candidate["id"],"--output",base/"invalid","--no-fallback",status=2)
        assert report[0]["status"]=="failed" and not (base/"invalid").exists(),report
        # Preserve inputs.
        assert len(list(root.rglob("*.wav")))==14
    else:
        assert len(list(root.rglob("*.wav")))==12
    # Source filenames unchanged throughout.

def riff(path, frames, chunks=b""):
    """Mono 16-bit 44.1 kHz WAV with optional extra RIFF chunks."""
    import struct
    path.parent.mkdir(parents=True, exist_ok=True)
    fmt = b"fmt " + struct.pack("<IHHIIHH", 16, 1, 1, 44100, 88200, 2, 16)
    data = b"data" + struct.pack("<I", frames * 2) + b"\0\0" * frames
    body = b"WAVE" + fmt + chunks + data
    path.write_bytes(b"RIFF" + struct.pack("<I", len(body)) + body)

def smpl(root):
    import struct
    return b"smpl" + struct.pack("<I9I", 36, 0, 0, 22676, root, 0, 0, 0, 0, 0)

def acid(tempo, beats, oneshot=False):
    import struct
    return b"acid" + struct.pack("<IIHHfIHHf", 24, 1 if oneshot else 0, 60, 0, 0.0, beats, 4, 4, tempo)

# Tempo, type, root and instrument inference (regression for names like
# "STCR2_90DH_124_Bass_Loop", drum hits with a default WAV root, ACID chunks).
with tempfile.TemporaryDirectory() as tmp:
    base = pathlib.Path(tmp); root = base / "store"; home = base / "app"
    riff(root / "Deep House" / "Bass" / "STCR2_90DH_124_Bass_Loop_01_Dmin.wav", round(44100 * 8 * 60 / 124))
    riff(root / "DrumRacks" / "Detroit" / "01_ATH_Snares.wav", 4410, smpl(60))
    riff(root / "DrumRacks" / "Detroit" / "01_ATH_HiHat.wav", 4410, smpl(60))
    riff(root / "DrumRacks" / "Detroit" / "Bass Drum 1.wav", 4410)
    riff(root / "Misc" / "Groove.wav", round(44100 * 4 * 60 / 98), acid(98.0, 4))
    riff(root / "Misc" / "Stab 128.wav", 4410, acid(128.0, 0, oneshot=True))
    # A stale default ACID tempo: 16 beats in 8.89 s is 108 BPM, as the name says.
    riff(root / "Melodic" / "RP4_108_Bb_STRING_4.wav", round(44100 * 16 * 60 / 108), acid(120.0, 16))
    riff(root / "Melodic" / "Pad_Texture.wav", round(44100 * 8 * 60 / 93), acid(120.0, 8))
    riff(root / "Keys" / "Piano_C3.wav", 4410, smpl(64))
    riff(root / "Loops" / "HL_TOP_LOOP_125_023.wav", round(44100 * 8 * 60 / 125) + 3000)
    riff(root / "XRC_SINGLE_SOUNDS" / "XRC_Ab_Dilruba_String_01.wav", 4410)
    invoke(home, "init")
    if os.name != "nt":
        riff(root / "Keys" / "PathForward_134_Am_Piano_Chords_[3:4].wav", 4410)
    invoke(home, "library", "add", "infer", "--root", root)
    assert invoke(home, "scan")["errors"] == 0
    by = {s["name"]: s for s in invoke(home, "search", "")}
    loop = by["STCR2 90DH 124 Bass Loop 01 Dmin"]
    assert loop["bpm"] == 124 and loop["instrument"] == "bass" and loop["type"] == "loop", loop
    snare = by["01 ATH Snares"]
    assert snare["instrument"] == "snare" and snare["type"] == "oneshot" and snare["note"] is None, snare
    assert snare["audio"]["root"] == 60
    assert by["01 ATH Hi Hat"]["instrument"] == "hat"
    assert by["Bass Drum 1"]["instrument"] == "kick"
    groove = by["Groove"]
    assert groove["bpm"] == 98 and groove["type"] == "loop", groove
    stab = by["Stab 128"]
    assert stab["type"] == "oneshot" and stab["bpm"] is None, stab
    assert by["Piano C3"]["note"] == 64 and by["Piano C3"]["instrument"] == "piano"
    assert by["HL TOP LOOP 125 023"]["bpm"] == 125
    stale = by["RP4 108 Bb STRING 4"]
    assert stale["bpm"] == 108 and stale["key"] == "Bb major", stale
    assert by["Pad Texture"]["bpm"] == 93 and "beat count" in by["Pad Texture"]["evidence"], by["Pad Texture"]
    assert by["XRC Ab Dilruba String 01"]["type"] == "oneshot"
    assert len(invoke(home, "search", "bpm:123..124")) == 1
    assert len(invoke(home, "search", "instrument:snare")) == 1

def tone(path, hz, seconds=0.6, decay=3.0):
    """Mono 16-bit sine with an exponential decay, like a plucked one-shot."""
    import math, struct
    path.parent.mkdir(parents=True, exist_ok=True)
    frames = int(44100 * seconds)
    samples = b"".join(struct.pack("<h", int(20000 * math.exp(-decay * i / 44100) * math.sin(2 * math.pi * hz * i / 44100))) for i in range(frames))
    with wave.open(str(path), "wb") as f:
        f.setnchannels(1); f.setsampwidth(2); f.setframerate(44100); f.writeframes(samples)

# Sampler patches, pitch detection, kit folders, random kits and jams.
with tempfile.TemporaryDirectory() as tmp:
    base = pathlib.Path(tmp); root = base / "store"; home = base / "app"
    # SFZ with inheritance, a default path, note names, transpose and sound shaping.
    for name in ["Cello A2", "Cello A3"]:
        wav(root / "Strings" / "Samples" / f"{name}.wav")
    (root / "Strings" / "SFZ").mkdir(parents=True)
    (root / "Strings" / "SFZ" / "Cello.sfz").write_text(
        "// comment\n<control> default_path=..\\Samples\\\n<global> ampeg_release=0.4\n"
        "<group> lovel=1 hivel=127\n<region> sample=Cello A2.wav lokey=c2 hikey=c3 pitch_keycenter=a2\n"
        "<region> sample=Cello A3.wav lokey=c#3 hikey=127 pitch_keycenter=57 transpose=12\n"
        "<region> sample=Cello A3.wav lokey=0 hikey=127 trigger=release\n")
    # The same patch in another format folder is one instrument, not two.
    (root / "Strings" / "EXS24").mkdir(); (root / "Strings" / "EXS24" / "Cello.exs").write_bytes(b"dummy")
    # One key per zone: a bank of hits for pads.
    wav(root / "Kit" / "Samples" / "Kick.wav"); wav(root / "Kit" / "Samples" / "Snare.wav")
    (root / "Kit" / "Pads.sfz").write_text("<region> sample=Samples/Kick.wav key=36\n<region> sample=Samples/Snare.wav key=38\n")
    # Unusable patches never appear: key switches, and missing audio.
    (root / "Kit" / "Switch.sfz").write_text("<region> sample=Samples/Kick.wav key=36 sw_last=24\n")
    (root / "Kit" / "Missing.sfz").write_text("<region> sample=Samples/Nothing.wav key=36\n")
    # Tonal one-shots get a detected root; drum hits never do.
    tone(root / "Synth" / "Lead Synth One Shot.wav", 220.0)
    tone(root / "Synth" / "Kick One Shot Tuned.wav", 55.0)
    # A folder holding a whole kit, and one that is only cymbals.
    for name in ["Kick 1", "Snare 1", "Clap 1", "Hat Closed", "Open Hat 1"]:
        wav(root / "Pack A" / "One Shots" / "Kit 1" / f"{name}.wav")
    for i in range(5):
        wav(root / "Pack A" / "One Shots" / "Cymbals" / f"Crash {i}.wav")
    # Loops for a jam: drums at 120, tonal loops in compatible and incompatible keys.
    wav(root / "Pack B" / "Loops" / "Drum Loop 120bpm.wav")
    wav(root / "Pack B" / "Loops" / "Bass Loop 120bpm Am.wav")
    wav(root / "Pack B" / "Loops" / "Piano Loop 120bpm Cmaj.wav")
    wav(root / "Pack B" / "Loops" / "Synth Loop 120bpm Dm.wav")
    wav(root / "Pack B" / "Loops" / "Bass Loop 90bpm Am.wav")
    invoke(home, "init")
    invoke(home, "library", "add", "gen", "--root", root)
    scan = invoke(home, "scan")
    assert scan["errors"] == 0 and scan["patches"]["ready"] == 2 and scan["patches"]["failed"] == 2, scan
    assert invoke(home, "scan")["patches"]["unchanged"] == 4
    maps = {pathlib.Path(m["source"]).stem: m for m in invoke(home, "patches", "list")}
    assert maps["Switch"]["reason"] == "uses key switches" and "Nothing.wav" in maps["Missing"]["reason"], maps
    assert maps["Cello"]["layout"] == "keys" and maps["Pads"]["layout"] == "pads"
    assert "Release samples left out" in maps["Cello"]["notes"]
    assert any("amp envelope" in n for n in maps["Cello"]["notes"]), maps["Cello"]
    found = invoke(home, "discover")
    assert sorted(c["name"] for c in found) == ["Cello", "Pads"], found
    cello = next(c for c in found if c["name"] == "Cello")
    assert cello["mode"] == "patch" and len(cello["samples"]) == 2 and len(cello["patches"]) == 2
    plan = invoke(home, "instrument", "build", "--candidate", cello["id"], "--dry-run")
    regions = sorted((r["root"], r["low"], r["high"]) for r in plan["regions"])
    assert regions == [(45, 36, 48), (45, 49, 127)], regions  # a2 = 45; 57 transposed up 12 plays as root 45
    assert plan["layout"] == "keys" and plan["layers"] is False
    by = {s["name"]: s for s in invoke(home, "search", "one shot")}
    lead = by["Lead Synth One Shot"]
    assert lead["note"] == 57 and abs(lead["audio"]["pitch"] - 220) < 2 and "detected pitch" in lead["evidence"], lead
    assert by["Kick One Shot Tuned"]["note"] is None
    kits = invoke(home, "kit", "folders")
    assert [k["name"] for k in kits] == ["Kit 1"] and kits[0]["mode"] == "kit", kits
    pool = invoke(home, "kit", "random", "--seed", "4")
    assert pool["scope"] == "Pack A" and {"kick", "snare", "clap", "hat", "open hat", "cymbal"} <= set(pool["roles"]), pool
    assert len(invoke(home, "kit", "random", "kit 1", "--seed", "1")["roles"]["kick"]) == 1
    jam = invoke(home, "jam", "--bpm", "120", "--key", "A minor", "--seed", "2")
    names = {r: sorted(s["name"] for s in l) for r, l in jam["roles"].items()}
    assert names == {"drums": ["Drum Loop 120bpm"], "bass": ["Bass Loop 120bpm Am"], "music": ["Piano Loop 120bpm Cmaj"]}, names
    free = invoke(home, "jam", "--seed", "5")
    assert free["low"] <= 120 <= free["high"] or free["low"] <= 90 <= free["high"], free
    invoke(home, "jam", "--key", "H minor", status=1)
    # Tonal loops without a key still make a jam when no key is asked for.
    wav(root / "Pack C" / "Harmonium Loop 100bpm.wav")
    invoke(home, "scan")
    # Searches match word prefixes, stems and name fragments; sound: is instrument:.
    wav(root / "Pack C" / "XRC_Dilruba_String_01.wav")
    wav(root / "Pack C" / "Loops" / "XRC 110 Db Harmonium Keys.wav")
    invoke(home, "scan")
    assert [x["name"] for x in invoke(home, "search", "XRC string")] == ["XRC Dilruba String 01"]
    assert len(invoke(home, "search", "dilrub")) == 1
    assert "XRC Dilruba String 01" in [x["name"] for x in invoke(home, "search", "strings")]
    assert len(invoke(home, "search", "ruba")) == 1
    assert len(invoke(home, "search", "sound:kick")) == len(invoke(home, "search", "instrument:kick")) > 0
    wav(root / "Pack C" / "Loops" / "Kit5_Bass_120_F#m.wav")
    invoke(home, "scan")
    sharp = invoke(home, "search", "Kit5")
    assert [x["name"] for x in sharp] == ["Kit5 Bass 120 F#m"] and sharp[0]["key"] == "F# minor", sharp
    db = next(x for x in invoke(home, "search", "harmonium") if x["name"] == "XRC 110 Db Harmonium Keys")
    assert db["key"] == "Db major" and db["bpm"] == 110, db
    facets = invoke(home, "facets")
    assert {"sound", "type", "key", "bpm", "pack"} <= set(facets)
    kick = next(v for v in facets["sound"] if v["label"] == "kick")
    assert kick["count"] == len(invoke(home, "search", kick["token"]))
    bpm = next(v for v in facets["bpm"] if v["label"] == "120")
    assert bpm["count"] == len(invoke(home, "search", bpm["token"])) == 5, bpm
    pack = next(v for v in facets["pack"] if v["label"] == "Pack A")
    assert pack["count"] == len(invoke(home, "search", pack["token"]))
    tree = invoke(home, "kit", "tree")
    kicks = invoke(home, "kit", "tree", "kick")
    assert any(f["path"].endswith("Kit 1") and f["complete"] and f["hits"] == 5 for f in kicks), kicks
    kit1 = next(f for f in tree if f["path"].endswith("Kit 1"))
    assert kit1["complete"] and kit1["hits"] == 5 and not next(f for f in tree if f["path"].endswith("Cymbals"))["complete"], tree
    scoped = invoke(home, "kit", "random", "--library", "gen", "--folder", "Pack A/One Shots/Cymbals", "--seed", "1")
    assert scoped["scope"] == "Cymbals" and set(scoped["roles"]) == {"cymbal"}, scoped
    pack = invoke(home, "kit", "random", "--library", "gen", "--folder", "Pack A", "--seed", "1")
    assert pack["scope"] == "Pack A" and "kick" in pack["roles"], pack
    plain = invoke(home, "jam", "harmonium", "--seed", "1")
    assert [s["name"] for s in plain["roles"]["music"]] in (["Harmonium Loop 100bpm"], ["XRC 110 Db Harmonium Keys"]), plain
    # Jams from one folder; a BPM range settles on one tempo inside it.
    inpack = invoke(home, "jam", "--library", "gen", "--folder", "Pack C", "--seed", "1")
    picked = [x for l in inpack["roles"].values() for x in l]
    assert picked and all(x["relative"].startswith("Pack C/") for x in picked), inpack
    for seed in range(1, 6):
        ranged = invoke(home, "jam", "--bpm", "85..125", "--seed", str(seed))
        tempos = {round(x["bpm"]) for l in ranged["roles"].values() for x in l}
        assert len(tempos) == 1 and ranged["high"] - ranged["low"] == 1, ranged
    trees = invoke(home, "folders", "type:loop")
    loops = {f["path"]: f for f in trees}
    assert loops["Pack B/Loops"]["hits"] == 5 and "drums" in loops["Pack B/Loops"]["roles"], trees
    assert all(f["hits"] > 0 for f in trees) and "Pack A/One Shots/Cymbals" not in loops, trees

# Converted patches whose samples live elsewhere in the pack: the converter is run again with
# the samples linked beside the patch, and zones point back at the original files.
if os.name != "nt":
    with tempfile.TemporaryDirectory() as tmp:
        base = pathlib.Path(tmp); root = base / "store"; home = base / "app"
        wav(root / "Pack" / "WAV" / "Hits" / "Hit & Run.wav")
        (root / "Pack" / "Patches" / "EXS24").mkdir(parents=True)
        (root / "Pack" / "Patches" / "EXS24" / "Drum.exs").write_bytes(b"dummy")
        fake = base / "fake-converter"
        fake.write_text("""#!/usr/bin/env python3
import pathlib, shutil, sys
assert sys.argv[1:5] == ['-s', 'exs24', '-d', 'sfz']
source, target = map(pathlib.Path, sys.argv[5:7])
folder = source if source.is_dir() else source.parent
sample = folder / 'Hit & Run.wav'
if not sample.exists():
    print('Sample file does not exist: ' + str(folder / 'Hit & Run.wav'))
    sys.exit(0)
(target / 'Drum Samples').mkdir(parents=True)
shutil.copyfile(sample, target / 'Drum Samples' / 'Hit _ Run.wav')
(target / 'Drum.sfz').write_text('<region> sample=Drum Samples/Hit _ Run.wav key=36\\n')
""")
        fake.chmod(0o755)
        invoke(home, "init")
        invoke(home, "config", "set", "converter", fake)
        invoke(home, "library", "add", "conv", "--root", root)
        assert invoke(home, "scan")["patches"]["ready"] == 1
        drum = invoke(home, "discover")[0]
        assert drum["layout"] == "pads" and drum["samples"][0]["relative"] == "Pack/WAV/Hits/Hit & Run.wav", drum
        assert not (home / "generated").exists()

# Slicing, analysis, similarity, duplicates, favourites and saved searches on synthetic audio.
def render(path, seconds, events, rate=44100):
    """events: (start seconds, kind) with kind kick, snare, hat, or ("tone", hz, length)."""
    import math, random, struct
    rnd = random.Random(7)
    out = [0.0] * int(seconds * rate)
    for start, kind in events:
        at = int(start * rate)
        if isinstance(kind, tuple):
            _, hz, length = kind
            for i in range(int(length * rate)):
                if at + i < len(out):
                    out[at + i] += 0.25 * math.sin(2 * math.pi * hz * i / rate) * min(1, i / 200) * min(1, (length * rate - i) / 400)
            continue
        length = {"kick": 0.3, "snare": 0.2, "hat": 0.05}[kind]
        prev = 0.0
        for i in range(int(length * rate)):
            t = i / rate
            if kind == "kick":
                v = 0.9 * math.sin(2 * math.pi * (50 + 120 * math.exp(-t * 30)) * t) * math.exp(-t * 9)
            elif kind == "snare":
                v = (0.5 * (rnd.random() * 2 - 1) + 0.4 * math.sin(2 * math.pi * 190 * t)) * math.exp(-t * 22)
            else:
                n = rnd.random() * 2 - 1
                v = 0.45 * (n - prev) * math.exp(-t * 70)
                prev = n
            if at + i < len(out):
                out[at + i] += v
    path.parent.mkdir(parents=True, exist_ok=True)
    with wave.open(str(path), "wb") as f:
        f.setnchannels(1); f.setsampwidth(2); f.setframerate(rate)
        f.writeframes(b"".join(struct.pack("<h", int(max(-1, min(1, v)) * 32000)) for v in out))

with tempfile.TemporaryDirectory() as tmp:
    base = pathlib.Path(tmp); root = base / "store"; home = base / "app"
    beat = 0.5  # 120 BPM
    groove = []
    for b in range(8):
        groove.append((b * beat, "kick" if b % 2 == 0 else "snare"))
        groove.append((b * beat + beat / 2, "hat"))
    render(root / "Beats" / "Loops" / "Synth_Beat_120.wav", 4, groove)
    render(root / "Beats" / "Loops" / "Mystery_Groove_Loop.wav", 4, groove)
    # Four on the floor with a snare on top of every other kick: the layered hits are the loudest.
    layered = [(b * beat, "kick") for b in range(8)] + [(b * beat, "snare") for b in range(1, 8, 2)]
    render(base / "Loose" / "Layered_Beat.wav", 4, layered)
    # A melody, A3 C4 E4 A3, outside the library like the layered beat.
    # A louder F#4 over a D4 drone: together they repeat at D2, which is not a note that sounds.
    render(base / "Loose" / "Drone_Line.wav", 2, [(0, ("tone", 293.66, 2))] + [(t, ("tone", 369.99, 0.5)) for t in (0.5, 0.5, 1.0, 1.0, 1.5, 1.5)])
    render(base / "Loose" / "Melody_Line.wav", 2, [(i * 0.5, ("tone", hz, 0.5)) for i, hz in enumerate([220, 261.63, 329.63, 220])])
    render(root / "Hits" / "Kick_Deep.wav", 0.4, [(0, "kick")])
    render(root / "Hits" / "Kick_Round.wav", 0.4, [(0.004, "kick")])
    render(root / "Hits" / "Hat_Tight.wav", 0.2, [(0, "hat")])
    copy = root / "Other Pack" / "Hits" / "Kick_Deep_Copy.wav"
    copy.parent.mkdir(parents=True); shutil.copyfile(root / "Hits" / "Kick_Deep.wav", copy)
    invoke(home, "init")
    invoke(home, "library", "add", "syn", "--root", root)
    invoke(home, "scan")
    loop = invoke(home, "search", "synth beat")[0]
    assert loop["bpm"] == 120 and loop["type"] == "loop", loop

    # Every hit becomes a slice that starts on it, with its beat for a pattern.
    sliced = invoke(home, "slice", loop["id"])
    starts = [x["start"] for x in sliced["slices"]]
    assert len(starts) == 16, sliced
    assert all(abs(t - e[0]) < 0.012 for t, e in zip(starts, groove)), starts
    assert sliced["beats"] == 8 and [round(x["beat"] * 2) / 2 for x in sliced["slices"]] == [i / 2 for i in range(16)], sliced
    kinds = [x["kind"] for x in sliced["slices"]]
    assert kinds[0::4] == ["kick"] * 4 and kinds[1::2] == ["hat"] * 8, kinds
    assert [x["note"] for x in sliced["slices"]] == list(range(36, 52)) and all(x["plays"] == x["note"] for x in sliced["slices"])
    assert sliced["slices"][-1]["end"] == sliced["duration"]
    # A kit keeps one of each kind of hit on General MIDI notes; every slice still plays one of them.
    kit = invoke(home, "slice", loop["id"], "--layout", "kit")
    notes = {x["note"] for x in kit["slices"] if x["note"] is not None}
    assert {36, 42} <= notes and len(notes) < 16, kit
    assert all(x["plays"] in notes for x in kit["slices"]), kit
    assert all(x["plays"] == 36 for x in kit["slices"] if x["kind"] == "kick"), kit
    # The kick pad gets a kick on its own, not the louder kick with a snare on it.
    four = invoke(home, "slice", str(base / "Loose" / "Layered_Beat.wav"), "--layout", "kit", "--bpm", "120")
    pad = next(x for x in four["slices"] if x["note"] == 36)
    assert round(pad["beat"]) % 2 == 0, four
    # Fewer hits at a low sensitivity; a grid; explicit starts; and the limit.
    assert len(invoke(home, "slice", loop["id"], "--sensitivity", "0")["slices"]) <= 16
    grid = invoke(home, "slice", loop["id"], "--mode", "grid", "--division", "4")
    assert [round(x["start"], 2) for x in grid["slices"]] == [i * 0.5 for i in range(8)], grid
    manual = invoke(home, "slice", loop["id"], "--at", "0,1,2.5")
    assert [x["start"] for x in manual["slices"]] == [0, 1, 2.5] and manual["mode"] == "manual", manual
    assert invoke(home, "slice", loop["id"], "--max", "4")["truncated"]
    # A drum loop stays drums; a melody's slices are notes with their pitch, and the notes layout
    # puts each pitch on its own MIDI note, the repeated A3 playing the first take of it.
    assert not sliced["tonal"] and "note" not in kinds, sliced
    melody = invoke(home, "slice", str(base / "Loose" / "Melody_Line.wav"), "--bpm", "120")
    assert melody["tonal"] and [x["kind"] for x in melody["slices"]] == ["note"] * 4, melody
    assert [x["pitch"] for x in melody["slices"]] == [57, 60, 64, 57], melody
    assert abs(melody["slices"][1]["hz"] - 261.63) < 3, melody
    notes = invoke(home, "slice", str(base / "Loose" / "Melody_Line.wav"), "--bpm", "120", "--layout", "notes")["slices"]
    assert [x["plays"] for x in notes] == [57, 60, 64, 57] and sorted(x["note"] for x in notes if x["note"] is not None) == [57, 60, 64], notes
    # A legato line: one continuous tone that moves between notes with no new attack.
    legato = base / "Loose" / "Legato_Bass_Line.wav"
    with wave.open(str(legato), "wb") as f:
        f.setnchannels(1); f.setsampwidth(2); f.setframerate(44100)
        phase, frames = 0.0, bytearray()
        for n in range(88200):
            hz = [110, 130.81, 164.81, 110][n // 22050]
            phase += 2 * math.pi * hz / 44100
            v = 0.5 * math.sin(phase) * min(1, n / 200) * min(1, (88200 - n) / 200)
            frames += int(v * 32000).to_bytes(2, "little", signed=True)
        f.writeframes(bytes(frames))
    # At the lowest sensitivity the moves are not hits, so these cuts come from the pitch.
    line = invoke(home, "slice", legato, "--sensitivity", "0")
    assert line["tonal"] and [x["pitch"] for x in line["slices"]] == [45, 48, 52, 45], line
    assert all(abs(x["start"] - i * 0.5) < 0.05 for i, x in enumerate(line["slices"])), line
    # Where each slice's sound ends: a short hit stops well before the next cut.
    hits = invoke(home, "slice", loop["id"])["slices"]
    assert all(x["start"] < x["tail"] <= x["end"] for x in hits) and any(x["tail"] < x["end"] - 0.02 for x in hits), hits
    drone = invoke(home, "slice", str(base / "Loose" / "Drone_Line.wav"), "--at", "0,0.5,1,1.5")["slices"]
    assert [x["pitch"] for x in drone] == [62, 66, 66, 66], drone
    # Sounds: each distinct sound on its own note from C2, the rest playing the closest; more
    # distinct finds at least as many.
    sounds = invoke(home, "slice", loop["id"], "--layout", "sounds")["slices"]
    own = sorted(x["note"] for x in sounds if x["note"] is not None)
    assert own == list(range(36, 36 + len(own))) and 2 <= len(own) < 16 and all(x["plays"] in own for x in sounds), sounds
    assert next(x for x in sounds if x["kind"] == "kick")["plays"] != next(x for x in sounds if x["kind"] == "hat")["plays"], sounds
    more = invoke(home, "slice", loop["id"], "--layout", "sounds", "--distinct", "1")["slices"]
    assert sum(x["note"] is not None for x in more) >= len(own), more
    # Kit treats any loop as drums, so a melody still makes a kit.
    melodyKit = invoke(home, "slice", str(base / "Loose" / "Melody_Line.wav"), "--layout", "kit")["slices"]
    assert all(x["kind"] not in ("note", "other") for x in melodyKit) and any(x["note"] is not None for x in melodyKit), melodyKit
    kick = invoke(home, "search", "kick deep -copy")[0]
    invoke(home, "slice", kick["id"], "--mode", "grid", status=1)
    invoke(home, "slice", loop["id"], "--layout", "wrong", status=1)
    assert invoke(home, "slice", str(root / "Hits" / "Hat_Tight.wav"))["slices"][0]["kind"] == "hat"

    # Analysis is incremental, finds the copy, and measures a tempo the name does not give.
    first = invoke(home, "analyze", "--limit", "2")
    assert first["analysed"] == 2 and first["remaining"] == 4, first
    rest = invoke(home, "analyze")
    assert rest["analysed"] == 4 and rest["remaining"] == 0, rest
    assert invoke(home, "analyze")["analysed"] == 0
    mystery = invoke(home, "search", "mystery")[0]
    assert mystery["bpm"] == 120 and mystery["detected"] == ["bpm"] and "detected tempo" in mystery["evidence"], mystery
    assert invoke(home, "search", "mystery bpm:119..121")
    assert not invoke(home, "search", "synth beat")[0].get("detected"), "a named tempo is not replaced"
    dupes = invoke(home, "duplicates")
    assert len(dupes) == 2 and {len(g["samples"]) for g in dupes} == {2}, dupes
    # Similar: the other kick before the hat, never the identical copy, loops only with loops.
    similar = invoke(home, "similar", "--to", kick["id"])[0]
    names = [m["sample"]["name"] for m in similar["matches"]]
    assert names[0] == "Kick Round" and "Kick Deep Copy" not in names and "Synth Beat 120" not in names, similar
    assert similar["matches"][0]["similarity"] > similar["matches"][-1]["similarity"]
    pair = invoke(home, "similar", "--to", f"{kick['id'][:8]},{loop['id'][:8]}", "--limit", "1")
    assert [len(p["matches"]) for p in pair] == [1, 0], pair  # the only other loop is an exact copy
    typed = invoke(home, "similar", "--to", kick["id"], "type:loop")[0]["matches"]
    assert typed and all(m["sample"]["type"] == "loop" for m in typed), typed  # a type in the query decides
    # Map: the seed in the middle, the other kick nearer to it than the hat, all within -1..1.
    mapped = invoke(home, "map", kick["id"])
    assert mapped["seed"]["x"] == 0 and mapped["seed"]["y"] == 0 and mapped["seed"]["sample"]["id"] == kick["id"], mapped
    where = {p["sample"]["name"]: math.hypot(p["x"], p["y"]) for p in mapped["points"]}
    assert "Kick Deep Copy" not in where and where["Kick Round"] < where["Hat Tight"], where
    assert all(-1 <= p["x"] <= 1 and -1 <= p["y"] <= 1 for p in mapped["points"]) and max(where.values()) > 0.99, mapped
    assert len(invoke(home, "map", kick["id"], "--limit", "1")["points"]) == 1
    # Jams and random kits use one copy of identical files.
    jam = invoke(home, "jam", "--seed", "1")
    assert len([x for l in jam["roles"].values() for x in l]) == 1, jam
    picked = invoke(home, "kit", "random", "kick", "--seed", "1")["roles"]["kick"]
    assert len(picked) == 2, picked

    # Favourites and saved searches.
    invoke(home, "sample", "set", kick["id"], "favourite", "yes")
    assert [s["id"] for s in invoke(home, "search", "fav:yes")] == [kick["id"]]
    assert invoke(home, "search", "fav:yes")[0]["favourite"] is True
    assert kick["id"] not in [s["id"] for s in invoke(home, "search", "-fav:yes")]
    assert invoke(home, "facets")["favourite"] == [{"label": "Favourites", "token": "fav:yes", "count": 1}]
    invoke(home, "sample", "set", kick["id"], "favourite", "maybe", status=1)
    invoke(home, "sample", "set", kick["id"], "favourite", "--clear")
    assert invoke(home, "search", "fav:yes") == []
    saved = invoke(home, "saved", "add", "Deep kicks", "kick", "deep")
    assert saved == [{"name": "Deep kicks", "query": "kick deep"}], saved
    assert invoke(home, "saved", "add", "deep KICKS", "kick", "-copy") == [{"name": "deep KICKS", "query": "kick -copy"}]
    assert invoke(home, "saved", "list") == [{"name": "deep KICKS", "query": "kick -copy"}]
    assert invoke(home, "saved", "remove", "Deep kicks") == []
    invoke(home, "saved", "remove", "Deep kicks", status=1)

    # Copies into a project folder and into the shared pool; the originals stay where they are.
    deep = root / "Hits" / "Kick_Deep.wav"
    project = base / "Project" / "Media"
    made = invoke(home, "copy", deep, root / "Hits" / "Hat_Tight.wav", base / "Loose" / "Melody_Line.wav", "--to", project)
    assert [c["status"] for c in made] == ["copied"] * 3 and deep.exists(), made
    assert made[0]["copy"] == str(project / "Kick_Deep.wav") and made[0]["id"] == kick["id"] and made[0]["library"] == "syn", made
    assert made[2]["id"] is None and (project / "Melody_Line.wav").read_bytes() == (base / "Loose" / "Melody_Line.wav").read_bytes()
    again = invoke(home, "copy", deep, "--to", project)
    assert again[0]["status"] == "existing" and again[0]["copy"] == made[0]["copy"], again
    # Another file of the same name keeps its name; this copy takes the next one.
    shutil.copyfile(root / "Hits" / "Kick_Round.wav", base / "Kick_Deep.wav")
    other = invoke(home, "copy", base / "Kick_Deep.wav", "--to", project)
    assert other[0]["copy"] == str(project / "Kick_Deep 2.wav") and other[0]["status"] == "copied", other
    assert invoke(home, "copy", project / "Kick_Deep.wav", "--to", project)[0]["status"] == "inside"
    invoke(home, "copy", base / "nowhere.wav", "--to", project, status=2)
    invoke(home, "copy", deep, status=1)
    origin = invoke(home, "origin", project / "Kick_Deep.wav", deep)
    assert origin[0]["source"] == str(deep) and origin[0]["id"] == kick["id"] and origin[1] is None, origin
    pool = base / "Pool"
    invoke(home, "config", "set", "pool", pool)
    assert invoke(home, "doctor")["pool"] == str(pool)
    pooled = invoke(home, "copy", deep, base / "Loose" / "Melody_Line.wav", "--pool")
    assert pooled[0]["copy"] == str(pool / "syn" / "Hits" / "Kick_Deep.wav"), pooled
    assert pooled[1]["copy"].startswith(str(pool / "other")) and pooled[1]["copy"].endswith("Melody_Line.wav"), pooled
    # A copy of a copy still knows the sample.
    onward = invoke(home, "copy", pooled[0]["copy"], "--to", base / "Second")
    assert onward[0]["id"] == kick["id"] and invoke(home, "origin", onward[0]["copy"])[0]["id"] == kick["id"], onward

print("Smoke tests passed")
