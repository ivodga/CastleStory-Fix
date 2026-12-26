# Building the Mod Manager

## Requirements

- Castle Story (Steam) with **BepInEx 5.4** installed in the game folder (`BepInEx\core\BepInEx.dll` must exist).
- The **.NET SDK** 6 or later (`dotnet --version`). No .NET 3.5 targeting pack is needed: the SDK downloads the
  reference assemblies from NuGet.

## Build

Tell the build where the game is, either on the command line:

```
dotnet build -c Release -p:GameDir="C:\Program Files (x86)\Steam\steamapps\common\Castle Story"
```

or once, in a file `GameDir.props.user` next to the `.csproj` (ignored by git):

```xml
<Project>
  <PropertyGroup>
    <GameDir>D:\Games\Castle Story</GameDir>
  </PropertyGroup>
</Project>
```

Without either, the default Steam folder is used. The game assemblies are referenced from
`<GameDir>\Castle Story_Data\Managed` and BepInEx from `<GameDir>\BepInEx\core`; none of them is copied to the output.

The result is `bin\Release\mm.dll`. **The assembly name must stay `mm`**: every mod references the Mod Manager by that
name, and a different name breaks them. Install it as
`<GameDir>\BepInEx\plugins\CastleStoryFix\ModManager\CastleStoryFix.ModManager.dll`, next to `manifest.json`.

Offline, or on Linux with Mono, use local reference assemblies instead of NuGet:

```
dotnet build -c Release -p:GameDir=/path/to/Castle\ Story -p:FrameworkPathOverride=/usr/lib/mono/2.0-api
```

## Target

.NET Framework 3.5 (the game runs Unity 5.6 on Mono). Avoid APIs newer than .NET 3.5 (`Task`, `Lazy<T>`,
`string.Join(IEnumerable)`, etc.).

## Release package

`installer/` holds the scripts of the release package (`Install.bat`, `Uninstall.bat`, `README.txt`, `install.ps1`).
To build the package, put them at the root next to `installer/install.ps1`, add BepInEx 5.4.23.3 (win x64) in
`installer/bepinex/` and the built `CastleStoryFix.ModManager.dll` with `manifest.json`, `MODDING.md` and the license
files in `mods/ModManager/`. Releases ship that package as `CastleStoryFix_ModManager.zip`.
