# Build the Windows installer

Use 64-bit Windows with the .NET Framework 4 compiler, Python 3, Git for Windows, 7‑Zip, and a clean Steam installation of RoadCraft 8.2 (patch 806124).

1. Copy `default_other.pak`, `default_tpl_3.pak`, and `default_td.pak` from `RoadCraft/root/paks/client/default` to a new `stock` folder outside the game.
2. Extract the manual ZIP from the [latest release](https://github.com/budok42/roadcraft-shortened-baikal/releases/latest) to a separate working folder. Run its `Commands.txt` from that folder. Set `$gamePaks` to the `stock` folder and `$seven` to your 7‑Zip executable. The `assets` folder will contain the patched resources.
3. Copy the `manifest.json` from this directory into `stock`. Copy the manual patch's `assets` folder into `stock` as `mod-assets`.
4. Open PowerShell in this source directory and run `python build.py "C:\path\to\stock" Baikal-Installer.exe`.
5. To test with copies of the game archives, run `python smoke_test.py Baikal-Installer.exe "C:\path\to\stock" "C:\path\to\Roadcraft - Retail.exe"`.

The build embeds the patch and expected resource hashes. At installation, the executable uses 7‑Zip installed in a standard Windows Program Files folder. It works offline.
