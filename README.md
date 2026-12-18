# Splits Sum of Best

A BepInEx mod for Flipping is Hard's built-in speedrun splits. It adds an `SOB` column beside `PB`. Each row shows the cumulative Sum of Best through that split. The mod stores the fastest time for each segment across runs; a row shows `--:--` until every segment through that row has a recorded time.

The first time a map's splits appear, the mod seeds its data from the game's existing personal best. Later completed segments can improve the Sum of Best even if the whole run does not beat the personal best. The mod follows the game's internal splits PB reset routine if it is called, but the current game UI does not expose a Reset Splits button.

When a completed segment beats its previous segment best, that row's time, difference, and SOB value turn gold for the rest of the run.

When the local Steam lobby member reports trainer use through `fih_trainer_used_v1=1`, the mod keeps displaying saved SOB times and skips recording new segment bests for that lobby membership. Another player's flag does not affect your saves. Detection requires the reporting trainer and an active Steam lobby.

Data is stored separately in the game's `BepInEx/config/fih.sumofbest/<map id>.json`. The mod does not change the game's personal best file.

Build with `dotnet build SumOfBestMod.csproj -c Release`. By default, the project looks for the game at `D:\SteamLibrary\steamapps\common\Flipping is Hard`; pass `-p:GameDir="<game directory>"` if it is installed elsewhere. For live reload, use Discovery with ScriptEngine or install `bin/Release/net6.0/SumOfBestMod.dll` in `BepInEx/scripts/SumOfBestMod/`. Keep only one copy. If updating an existing plugins installation, uninstall the old copy, restart and reinstall through Discovery to switch to scripts. Back up `BepInEx/config/fih.sumofbest/` first.
