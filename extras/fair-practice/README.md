# FairPractice (opt-in, Windows LAN practice)

This optional competitive 5v5 preset trades perfect shots and scripted grenades for a practice opponent whose mistakes make sense. It leaves the stock release, matchmaking and human-controlled players alone. It is **not** a new default or a measured matchmaking rank.

- **Aim:** The bot must actually see its opponent, wait through a variable reaction window, and settle after a large change of view before a native shot is allowed. The plug-in can block fire; it never sets an aim point, writes camera angles or requests a shot. The profile changes also soften the stock snap. A visually fast turn can still happen without an instant hit.
- **Movement:** On the planting side, up to two separated, same-floor bots stay near the team’s plant instead of all following a chase. They brake or backtrack only to a short, recently traversed position. Other bots keep native navigation. Damage, nearby fire, ladders and the end of the timer release the hold. This is not a replacement navigation mesh.
- **Utility:** Bots buy, equip and throw using the game’s inventory. Before the pin is pulled, the plug-in can veto a throw through a teammate or defer a duplicate. It never gives items or spawns projectiles. Apart from the opt-in practice preset, other difficulties/installs are unaffected.

The runtime requires `sv_lan 1`, conventional competitive mode and the stock `botcontroller:api`; it ignores humans and bots a human has taken over. Normal rounds use game purchases and inventory limits, not synthetic grenade lineups. Aim, buy, reveal and grenade components that conflict with this preset are disabled **only in the user-selected private copy**.

## Build locally

Requirements: Python 3.10+, .NET SDK 10 and the **original standard Windows** `CS2BotImprover.zip` from [v1.4.7](https://github.com/ed0ard/CS2-Bot-Improver/releases/tag/v1.4.7) or [v1.4.10](https://github.com/ed0ard/CS2-Bot-Improver/releases/tag/v1.4.10). Other versions, repacked archives and the alternative rules package are rejected. No NuGet packages, Valve content, third-party DLLs or prebuilt plug-in are included here. Keep generated files local and respect the original assets’ licenses.

From this directory, with an original ZIP you already have:

```sh
python build_plugin.py "path/to/CS2BotImprover.zip"
python practice.py build "path/to/CS2BotImprover.zip" --out "path/to/fresh-local-practice.zip"
```

This builds against the exact managed APIs in that ZIP. The second command creates a **new** package for a **fresh isolated practice installation**, never overwrites existing output and does not run or install CS2. Do not overlay the fresh ZIP on a previously modified installation.

For a **separate, clean private installation** of the same supported release, close CS2 first and use the reversible workflow instead. The path must end in `game/csgo`; below, replace it with the actual absolute directory:

```sh
python practice.py check "/path/to/private/game/csgo"
python practice.py apply "/path/to/private/game/csgo" --private-copy
python practice.py status "/path/to/private/game/csgo"
python practice.py restore "/path/to/private/game/csgo"
```

The installer refuses unknown plug-ins, edits to fingerprinted files, and symlinks/junctions. It verifies the originals before use, stores backups alongside a SHA-256 manifest, and checks readback. Undo with the same tool; restore refuses unexpected edits and retains the backup. For other versions or previously modified installs, use a fresh private copy rather than forcing the hashes.

## Verification

To reproduce the CPU checks, run from this directory with the standard Windows archives for **both** versions:

```sh
python build_plugin.py path/to/v1.4.7.zip path/to/v1.4.10.zip
dotnet run -c Release --project tests/PolicyTests.csproj
dotnet run -c Release --project binary-audit/BinaryAudit.csproj -- . path/to/v1.4.7.zip path/to/v1.4.10.zip
python tests/packaging.py path/to/v1.4.7.zip path/to/v1.4.10.zip
```

The tests distinguish policy simulation, compiled API use (metadata inspection) and the actual check/apply/status/restore/build entry points against both release ZIPs. Online play, Windows loading and a real map are **not** tested by these suites. Neither an in-game C+ rating nor a win-rate improvement is established.

For a manual test, start **private LAN competitive** practice and run `fp_status` in the server console. Confirm `private=True api=True armed=True` with uncontrolled bots. Compare the fraction of empty-site samples after planting, first-shot delay on a visible target, and shots during a veto. For grenade auditing, compare throw events with matched projectiles from the same bot; check unmatched events, unresolved owners and pending counts before treating a zero as success. Test human takeover and map changes too. Geometry and play feel need a real session.

The independent overlay source is under the [MIT license](LICENSE-overlay.txt). The upstream project and its components retain [their applicable licenses](../../LICENSE).
