import argparse
import ctypes
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import zipfile


def checksum(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def run(executable, command, root, success=True):
    completed = subprocess.run(
        [str(executable), command, str(root)], capture_output=True,
        creationflags=subprocess.CREATE_NO_WINDOW, timeout=120,
    )
    if (completed.returncode == 0) != success:
        raise AssertionError((completed.returncode, completed.stdout, completed.stderr))
    return (completed.stdout + completed.stderr).decode(errors="replace").strip()


def test(executable, backup, retail):
    packages = json.loads((backup / "manifest.json").read_text(encoding="utf-8-sig"))
    names = [p["name"] for p in packages]
    with tempfile.TemporaryDirectory(prefix="BaikalTest-") as directory:
        root = Path(directory) / "Игра Steam" / "common" / "RoadCraft"
        game_bin = root / "root/bin/pc"
        paks = root / "root/paks/client/default"
        game_bin.mkdir(parents=True)
        paks.mkdir(parents=True)
        retail_copy = game_bin / "Roadcraft - Retail.exe"
        shutil.copyfile(retail, retail_copy)
        state = root.parent.parent / "appmanifest_2104890.acf"
        state.write_text('"StateFlags" "4"\n', encoding="ascii")
        for name in names:
            shutil.copyfile(backup / name, paks / name)
            shutil.copyfile(backup / (name + ".cache"), paks / (name + ".cache"))

        def hashes():
            return {file.name: checksum(file) for file in paks.iterdir() if file.is_file()}

        original = hashes()
        run(executable, "--check", root)
        state.write_text('"StateFlags" "6"\n', encoding="ascii")
        run(executable, "--install", root, success=False)
        assert hashes() == original
        state.write_text('"StateFlags" "4"\n', encoding="ascii")

        # An open cache with no FILE_SHARE_DELETE forces rollback mid-install.
        open_file = ctypes.windll.kernel32.CreateFileW
        open_file.argtypes = [ctypes.c_wchar_p, ctypes.c_uint, ctypes.c_uint, ctypes.c_void_p,
                              ctypes.c_uint, ctypes.c_uint, ctypes.c_void_p]
        open_file.restype = ctypes.c_void_p
        cache = paks / (names[1] + ".cache")
        handle = open_file(str(cache), 0x80000000, 1, None, 3, 0, None)
        assert handle and handle != ctypes.c_void_p(-1).value
        try:
            run(executable, "--install", root, success=False)
        finally:
            close = ctypes.windll.kernel32.CloseHandle
            close.argtypes = [ctypes.c_void_p]
            close(handle)
        assert hashes() == original
        attempts = set((root / "Baikal-65206-backups").iterdir())
        assert any((folder / names[0]).exists() for folder in attempts), "The locked cache must interrupt a real replacement"

        current_version = "8.2.PATCH.806124 Art: 806285".encode("utf-16le")
        future_version = "8.9.PATCH.999999 Art: 999999".encode("utf-16le")
        binary = retail_copy.read_bytes()
        assert current_version in binary
        retail_copy.write_bytes(binary.replace(current_version, future_version))

        materials = paks / "default_td.pak"
        repacked = paks / "materials.new"
        cable = "td/winch_trail_01.td"
        with zipfile.ZipFile(materials) as old, zipfile.ZipFile(repacked, "w") as new:
            for entry in old.infolist():
                method = zipfile.ZIP_STORED if entry.filename == cable else entry.compress_type
                new.writestr(entry, old.read(entry), compress_type=method)
            new.writestr("td/unrelated_steam_update.td", b"unrelated change")
        repacked.replace(materials)
        original = hashes()
        run(executable, "--check", root)
        warning = run(executable, "--install", root, success=False)
        assert "8.9.PATCH.999999" in warning and "8.2.PATCH.806124" in warning
        assert hashes() == original

        changed_companion = "auto_baikal_65206_heavy_dumptruck_res_truck_info.sso"
        classes = paks / "default_other.pak"
        untouched_classes = paks / "classes.stock"
        classes.rename(untouched_classes)
        with zipfile.ZipFile(untouched_classes) as old, zipfile.ZipFile(classes, "w") as new:
            for entry in old.infolist():
                if "/auto_baikal_65206_heavy_dumptruck_res/" in entry.filename or "/auto_base_baikal_65206_heavy_dumptruck_res/" in entry.filename:
                    suffix = b"\n" if entry.filename.endswith(changed_companion) else b""
                    new.writestr(entry, old.read(entry) + suffix)
        incompatible = hashes()
        error = run(executable, "--install-unverified", root, success=False)
        assert changed_companion in error
        assert hashes() == incompatible
        untouched_classes.replace(classes)
        assert hashes() == original

        run(executable, "--install-unverified", root)
        completed, = set((root / "Baikal-65206-backups").iterdir()) - attempts
        for package in packages:
            name = package["name"]
            assert checksum(completed / name) == original[name]
            assert checksum(completed / (name + ".cache")) == original[name + ".cache"]
            assert not (paks / (name + ".cache")).exists()
            with zipfile.ZipFile(completed / name) as old, zipfile.ZipFile(paks / name) as new:
                before = {i.filename: (i.CRC, i.file_size, i.compress_type) for i in old.infolist()}
                after = {i.filename: (i.CRC, i.file_size, i.compress_type) for i in new.infolist()}
                assert before.keys() == after.keys()
                assert {n for n in before if before[n] != after[n]} == set(package["changed"])
                for entry in package["changed"]:
                    assert new.read(entry) == (backup / "mod-assets" / name / entry).read_bytes()

        installed = hashes()
        run(executable, "--install", root)
        assert hashes() == installed
        assert len(list((root / "Baikal-65206-backups").iterdir())) == len(attempts) + 1
        assert not list(root.glob(".baikal-*"))
        print("Verified update-in-progress refusal, rollback, newer-version consent, changed-truck rejection, archive format preservation, and repeat install.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Exercise the installer on a temporary copy of the game archives.")
    parser.add_argument("installer", type=Path)
    parser.add_argument("backup", type=Path)
    parser.add_argument("retail_executable", type=Path)
    args = parser.parse_args()
    test(args.installer.resolve(), args.backup.resolve(), args.retail_executable.resolve())
