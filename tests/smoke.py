"""Integration tests using synthetic WAVs; no audio library or converter required."""
import json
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
print("Smoke tests passed")
