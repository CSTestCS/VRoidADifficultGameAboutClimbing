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

## Water and materials

- In water, hair and clothing float up towards the surface. Afterwards they hang heavy, and everything is darker and shinier. It all fades back to normal over 60 seconds. Only the parts that went under get wet.
- **F8 > Materials**: pick a texture, say what it is made of (cloth, hair, skin, leather, plastic, metal, unaffected) and adjust the dry and wet look. *Preview wet look* shows the result at once.
- **F8 > Water**: drying time, float strength, float bend limit (180 = none, about 15 stops skirts and sleeves turning inside out), *Soak now* / *Dry now* to try it anywhere, and an on/off switch.

The same values are in a text file next to your avatar, `VRoid Avatars/<avatar> - materials.txt`, with one block per texture. Save it while the game runs and the change shows immediately.

| Setting | Meaning |
| --- | --- |
| `WetRoughness`, `DryRoughness` | 0 mirror smooth, 1 matt |
| `WetMetallic`, `DryMetallic` | 0 not metal, 1 metal |
| `WetSpecular`, `DrySpecular` | highlight strength, 0.5 is natural |
| `WetDarkening` | 0 same colour, 1 black |
| `WetOpacity`, `DryOpacity` | 1 solid, 0 invisible |
| `WetGravityMultiplier` | 1 as light as dry, 3 default, up to 10 |

## Update from an older version

Extract the new zip into the game folder and replace the files. Your avatars and settings stay.

## Problems

- **Nothing changes:** check that `BepInEx/LogOutput.log` exists. If not, the zip was extracted to the wrong folder.
- **The avatar replaces the wrong character:** F8 > *Wrong character? Try next*.
- **The climber is not found or a limb is wrong:** `BepInEx/VRoidClimber-report.txt` lists what the mod saw. Bones can be corrected with `BoneOverrides` in the config file.
- **Hair or cloth floats too high or too low:** stand in the water and open F8 > Water. A bright line shows where the mod believes the surface is; drag the slider below it until the line lies on the water. This is remembered.
- **Hair or cloth keeps floating outside water:** open F8 > Water while it happens. It shows which object the mod takes for water; click *is not water, ignore it*.
- **Water has no effect:** stand in it and click F8 > Water > *Search for water again*. If it still finds nothing, add the water object's name to `WaterNames` in `BepInEx/config/vroid.climber.cfg`. What was found is listed at the end of `BepInEx/VRoidClimber-report.txt`.

## Uninstall

Delete `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, `BepInEx` and `VRoid Avatars` from the game folder.

## Building from source

Put BepInEx 5 (x64) in `lib/BepInEx`, then run `dotnet build -c Release` in `src`.

The zip includes [BepInEx](https://github.com/BepInEx/BepInEx) 5.4.23.5 (LGPL-2.1), which loads the mod.
