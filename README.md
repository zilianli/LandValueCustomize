# Land Value Customize

[简体中文](README.zh-CN.md) · [Release notes](RELEASE.md) · Cities: Skylines II · v1.8.4

<img src="Properties/Thumbnail.jpg" width="360" alt="Land Value Customize cover featuring a city planner and a growing skyline">

**Set a different land value for each district from its Policies panel.** Give the waterfront a premium, lower prices in an older neighborhood, or bring two districts closer to a common target. The effect fades across district borders.

![District policy enabled at 270, with its tooltip and coin badge](Properties/Screenshots/01-policy-en.jpg)

## First district

1. Back up your city. Select a district and open **Policies** using the gavel tab.
2. Enable **Land Value Customize**. Start with the default **+80**. The slider runs from −500 to +1500 in steps of 10. These are land value points.
3. Resume the simulation and open the **Land Value** info view. Changes take time. Select the district to see the range rings if highlights are enabled.

In **Options → Land Value Customize → General**, choose how the city interprets every district slider. The mode is saved with the city.

| Mode | With an initial value of 120 and a slider setting of 80 |
| --- | --- |
| Offset | Adds 80 points, aiming for 200. Negative offsets can lower the value to zero. |
| Target Value | Aims for 80. A negative target is treated as zero. |

This example assumes full strength inside a single district and a stable baseline. Larger adjustments can reach farther beyond the border. The rings mark the boundary, one and two standard deviations, and the outer cutoff. Green and gold indicate a rise, blue a fall. Road land value can be controlled separately.

| Policy disabled | Policy enabled at 270 |
| --- | --- |
| ![Gray badge, slider hidden](Properties/Screenshots/03-land-value-off.jpg) | ![Gold badge and district slider](Properties/Screenshots/04-land-value-on.jpg) |

The same camera angle shows how to recognize the two states. The simulation ran between captures. The images illustrate the controls and do not measure the size of a land value change.

## Buildings and rent

In **Advanced**, choose a strategy for buildings in affected areas.

| Strategy | What it does |
| --- | --- |
| Coupled Level-Up | Adds progress toward the next level after a net gain and enables the rent buffer. |
| Dynamic Rent Buffer Only | Keeps normal upgrade progress and enables the rent buffer. |
| Lock Appearance | Limits further upgrades at the chosen cap from level 1 to 5. Already scheduled upgrades can finish. |
| Vanilla Simulation | Leaves upgrades and new rent adjustments to the game. The district land value policy still applies. |

The residential buffer applies once per eligible rent recalculation. If a rise in road land value adds 100 to rent, the default 40% buffer offsets **40 of the extra 100**. The base rent stays intact. Avoid combining mods that change the same leases. Separate settings can link increases to attractiveness and gradual improvements in wellbeing.

![Advanced options and the residential rent buffer](Properties/Screenshots/06-rent-en.jpg)

[District policy in Simplified Chinese](Properties/Screenshots/02-policy-zh.jpg) · [Mode selection](Properties/Screenshots/05-modes-zh.jpg)

## Install and upgrade

Tested on Windows with Cities: Skylines II **1.7.0f1**. The game language selects the English or Simplified Chinese title. Use one copy of the mod.

- **Paradox Mods** · Enable the subscription in your active playset and restart the game.
- **Manual install** · Quit the game. Extract the ZIP from the [latest release](https://github.com/zilianli/LandValueCustomize/releases/latest) into `%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods`. Keep the `Icons` folder beside `LandValueCustomize.dll` inside `LandValueCustomize`.
- **Existing cities** · Try a copy first. The policy ID and save format are unchanged from 1.8.2. Leases from 1.4 and 1.5 may need a full rent adjustment cycle. Large edits to district geometry can temporarily increase simulation work as road and grid caches refresh.

## Remove safely

1. Retain a backup of **each affected city**. With the mod still installed, open a copy and use **Options → Land Value Customize → General → Clean Up All Mod Policies & State**. This removes every policy from this mod in the current city. Previous payments, moves and upgrades remain in the city's history.
2. Resume the simulation. In `Logs\LandValueCustomize.log` under the game data directory, check the latest `Cleanup pass`. Look for zero in `policies`, `unresolvedPolicies`, `roadStates`, `rentStates`, `stateEntities` and `legacyDistricts`. Review any `skippedChangedOrForeign` entries.
3. If `pendingLegacy` is positive, stay in the city until all 16 groups have been processed and `Legacy rent check after all groups` reports `unresolved=0`. If entries remain unresolved, keep the backup and mod enabled.
4. Save to a **new slot**, quit, disable the mod, restart and load the new save. Verify that the city can run. A first reload can still list historical component types or the mod name. If in doubt, restore the mod and the backup.

## Build from source

Install the game's modding toolchain. Close the game before running the command below. The default build deploys to the local Mods folder.

```powershell
dotnet build LandValueCustomize.csproj -c Release
```
