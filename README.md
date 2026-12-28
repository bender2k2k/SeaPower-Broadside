# Broadside for Sea Power

Fighting under sail: broadside gunnery, raking fire, line of battle, mortars, fireships and striking the colours in Sea Power.

- **Steam Workshop:** https://steamcommunity.com/sharedfiles/filedetails/?id=3843060406
- **Version:** 0.5.10
- **Requires:** Keel (or Anchor Chain), Sailing
- **Manual:** [docs/MANUAL.md](docs/MANUAL.md)

This repository holds the source code of `Broadside.dll`. To play, subscribe on the Workshop: you do not need anything from here.

## Building

You need the .NET SDK 8 (see `global.json`), Sea Power with BepInEx 5, and Anchor Chain from the Workshop.

```
dotnet build src/Broadside/Broadside.csproj -c Release
```

If the game is not in the default Steam folder:

```
dotnet build src/Broadside/Broadside.csproj -c Release /p:GameDir="D:\SteamLibrary\steamapps\common\Sea Power"
```

The result is in `src/<project>/bin/Release/netstandard2.1/`. The build is deterministic: the same source, the same game and Anchor Chain versions and the same SDK give the same file. No game, BepInEx or Anchor Chain files are included here; they are read from your own installation.

## Published builds

The DLL on the Workshop is the one this source gives. Its SHA-256:

| Version | File | SHA-256 |
|---|---|---|
| 0.5.10 | `Broadside.dll` | `4299b5e6a4f3f6535471822d7e1e04452c440976b7070aca1d072bda707d8251` |
| 0.5.9 | `Broadside.dll` | `6f2b0bb38e35fd86d767926b998cd365371b9436d29cf67f5075f99992fac0a7` |
| 0.5.8 | `Broadside.dll` | `9453172763ff220f520a134bc12e26cd565522e88ae00fb7b43d8e3d4044345f` |
| 0.5.7 | `Broadside.dll` | `b9c7a115beba7c7e1adf956fc1662109648a33c6c5fed4ed981c71994a8e04a5` |
| 0.5.6 | `Broadside.dll` | `97f7946e120f4682ae2517a21883054060e1de55b11408d2c2ab3dc00a6bc5df` |

## License

[MIT](LICENSE). Sea Power is by Triassic Games and published by MicroProse; this is an unofficial mod.
