# VRoid Climber

A mod for the Steam version of **A Difficult Game About Climbing** that replaces the climber with your own VRoid avatar.

## Install

1. Download [`dist/VRoidClimber.zip`](dist/VRoidClimber.zip).
2. In Steam, right-click the game > **Manage** > **Browse local files**.
3. Extract everything in the zip into that folder, so `winhttp.dll` sits next to the game's `.exe`.
4. Put your `.vrm` file in the **VRoid Avatars** folder that is now there.
5. Start the game from Steam as usual.

In VRoid Studio you get a `.vrm` with **Export > Export as VRM**. VRM 0.0 and 1.0 both work.

Steam Deck / Linux only: set the game's Steam launch options to `WINEDLLOVERRIDES="winhttp=n,b" %command%`.

If you already use BepInEx 5, you only need `BepInEx/plugins/VRoidClimber` from the zip.

## In the game

- **F8** opens the menu and pauses the game: pick an avatar, open the avatar folder, change dot or avatar size, or switch back to the normal climber.
- The avatar moves with the climber's animations, keeps its own proportions, and is scaled to the climber's height.
- A **small glowing dot** marks each real grab point. Arms reach for it as far as they can; if they are too short, trust the dot.
- Physics and grabbing are not changed. Hair and clothes sway, and the avatar blinks.

Settings (dot colour, menu key, ...) are in `BepInEx/config/vroid.climber.cfg` after the first start.

## Problems

- **Nothing changes:** check that `BepInEx/LogOutput.log` exists. If not, the zip was extracted to the wrong folder.
- **The avatar replaces the wrong character:** F8 > *Wrong character? Try next*.
- **The climber is not found or a limb is wrong:** `BepInEx/VRoidClimber-report.txt` lists what the mod saw. Bones can be corrected with `BoneOverrides` in the config file.

## Uninstall

Delete `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, `BepInEx` and `VRoid Avatars` from the game folder.

## Building from source

Put BepInEx 5 (x64) in `lib/BepInEx`, then run `dotnet build -c Release` in `src`.

The zip includes [BepInEx](https://github.com/BepInEx/BepInEx) 5.4.23.5 (LGPL-2.1), which loads the mod.
