import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import zipfile
import zlib


def git_delta(work, original, patched):
    a, b = work / "original.bin", work / "patched.bin"
    a.write_bytes(b"\0" + original)
    b.write_bytes(b"\0" + patched)
    result = subprocess.run(
        ["git", "-c", "core.autocrlf=false", "diff", "--no-index",
         "--no-ext-diff", "--no-textconv", "--binary", a.name, b.name],
        cwd=work, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    )
    if result.returncode != 1:
        raise RuntimeError(result.stderr.decode(errors="replace") or "git did not produce a patch")
    _, forward = result.stdout.split(b"GIT binary patch\n", 1)
    header, *encoded = forward.split(b"\n\n", 1)[0].splitlines()
    kind, length = header.split()
    packed = bytearray()
    for line in encoded:
        count = line[0] - 64 if line[0] < 97 else line[0] - 70
        packed.extend(base64.b85decode(line[1:])[:count])
    delta = zlib.decompress(packed)
    assert len(delta) == int(length) and kind in (b"delta", b"literal")
    return kind[:1] + delta


def digest(data):
    return hashlib.sha256(data).hexdigest().upper()


def build(backup, output):
    source = Path(__file__).resolve().parent
    framework = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319"
    original_manifest = json.loads((backup / "manifest.json").read_text(encoding="utf-8-sig"))
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="BaikalBuild-") as directory:
        work = Path(directory)
        table = []
        with zipfile.ZipFile(work / "payload.zip", "w", zipfile.ZIP_DEFLATED) as payload:
            for package in original_manifest:
                name = package["name"]
                with zipfile.ZipFile(backup / name) as original:
                    changed = package["changed"]
                    for entry in changed:
                        before = original.read(entry)
                        after = (backup / "mod-assets" / name / entry).read_bytes()
                        patch = git_delta(work, before, after)
                        table.append((name, entry, digest(before), digest(after)))
                        payload.writestr(name + "/" + entry, patch)
                        print(f"{Path(entry).name}: {len(patch):,} patch bytes", flush=True)
                    if name in ("default_other.pak", "default_tpl_3.pak"):
                        truck_directories = tuple({entry.rsplit("/", 1)[0] + "/" for entry in changed})
                        for item in original.infolist():
                            if not item.is_dir() and item.filename.startswith(truck_directories) and item.filename not in changed:
                                stock = digest(original.read(item))
                                table.append((name, item.filename, stock, stock))
        (work / "entries.tsv").write_text("\n".join("\t".join(row) for row in table), encoding="ascii")
        references = ["System.Drawing", "System.Windows.Forms", "System.IO.Compression", "System.IO.Compression.FileSystem"]
        subprocess.run(
            [str(framework / "csc.exe"), "/nologo", "/target:winexe", "/optimize+",
             "/platform:anycpu", "/codepage:65001", f"/out:{output}",
             f"/win32manifest:{source / 'installer.manifest'}",
             *(f"/reference:{framework / (ref + '.dll')}" for ref in references),
             f"/resource:{work / 'payload.zip'},payload.zip",
             f"/resource:{work / 'entries.tsv'},entries.tsv",
             str(source / "Installer.cs")],
            check=True,
        )


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Build the Windows installer from the matching Steam backup and mod assets.")
    parser.add_argument("backup", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    build(args.backup.resolve(), args.output.resolve())
