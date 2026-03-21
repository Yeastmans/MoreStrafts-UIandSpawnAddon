# MoreStrafts UI and Spawn Fixes Addon

An addon for the MoreStrafts mod that fixes lobby UI layout and spawn overlapping for 10 players.

## Requirements
- The main MoreStrafts mod must be installed
- Visual Studio 2019 or later (or any C# compiler)
- STRAFTAT game installed

## Folder Structure

```
MoreStrafts_UISpawnAddon/
├── MoreStrafts_UISpawnAddon.cs       (the mod source code)
├── MoreStrafts_UISpawnAddon.csproj   (Visual Studio project file)
└── README.md                          (this file)
```

## Building Instructions

### Method 1: Visual Studio

1. **Set up the project:**
   - Open `MoreStrafts_UISpawnAddon.csproj` in Visual Studio
   - Right-click the project → Properties
   - Go to Build → General
   - Set "Output path" to where you want the DLL

2. **Configure game directory:**
   - Edit the `.csproj` file
   - Replace `$(GameDir)` with your game path, OR
   - Set an environment variable: `GameDir=C:\Program Files (x86)\Steam\steamapps\common\STRAFTAT`

3. **Build:**
   - Build → Build Solution (or press Ctrl+Shift+B)
   - The DLL will be in `bin\Release\MoreStrafts_UISpawnAddon.dll`

4. **Install:**
   - Copy `MoreStrafts_UISpawnAddon.dll` to `STRAFTAT\BepInEx\plugins\`

### Method 2: Command Line (MSBuild)

```bash
# Set game directory environment variable
set GameDir=C:\Program Files (x86)\Steam\steamapps\common\STRAFTAT

# Build the project
msbuild MoreStrafts_UISpawnAddon.csproj /p:Configuration=Release

# Copy to game
copy bin\Release\MoreStrafts_UISpawnAddon.dll "C:\Program Files (x86)\Steam\steamapps\common\STRAFTAT\BepInEx\plugins\"
```

### Method 3: Manual DLL References

If you don't want to use the project file:

1. Create a new Class Library project in Visual Studio (.NET Framework 4.7.2)
2. Add these DLL references from your game folder:
   - `BepInEx\core\BepInEx.dll`
   - `BepInEx\core\0Harmony.dll`
   - `STRAFTAT_Data\Managed\Assembly-CSharp.dll`
   - `STRAFTAT_Data\Managed\UnityEngine.dll`
   - `STRAFTAT_Data\Managed\UnityEngine.CoreModule.dll`
   - `STRAFTAT_Data\Managed\UnityEngine.UI.dll`
   - `STRAFTAT_Data\Managed\Unity.TextMeshPro.dll`
3. Set all references to "Copy Local: False"
4. Add `MoreStrafts_UISpawnAddon.cs` to the project
5. Build

## Adjusting Spawn Distance

To change how far apart players spawn, edit line 100 in `MoreStrafts_UISpawnAddon.cs`:

```csharp
float distance = 0.5f; // Change this number
```

- `0.2` = Very close (barely separated)
- `0.3` = Default (touching but visible)
- `0.7` = Slightly more spread out
- `1.0` = More space between players

Rebuild after changing.

## Features

✅ 2x5 grid layout for 10 players in lobby
✅ Left-aligned player names
✅ Hidden steam icons (saves space)
✅ Properly positioned "Ready" text
✅ Circular spawn offset (no more visual overlap)

## Troubleshooting

**"The type or namespace name 'BepInEx' could not be found"**
- Make sure DLL references point to your actual game installation
- Check that `$(GameDir)` is set correctly

**"Could not load file or assembly '0Harmony'"**
- Make sure BepInEx is installed in your game
- Check that all DLL references have "Copy Local: False"

**Mod doesn't load in game**
- Check BepInEx\LogOutput.log for errors
- Make sure the main MoreStrafts mod is installed first
- Verify the DLL is in `BepInEx\plugins\`

## License

Free to use and modify.
