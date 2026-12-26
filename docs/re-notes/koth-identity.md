# KotH identity outside battle

KotH (BattleRule 9 unranked, 10 ranked) reuses Flag Flight's `battleRuleType` 2. `src/native/kfpatch/hooks_koth_ui.c`
(libkfpatch slots 44-61, list in `KF_KOTH_UI_HOOKS`) changes screens for KotH only; other rules run the original code.
Art number 4 is only passed to path helpers, never stored. Without a bundle the image is hidden, never Flag's art.

## Own rank

The server keeps KotH's standing under progression key 10. `/home/index` sends it as a fourth `userBattleRankList`
entry only to Android clients at or above `Harness:KothRankMinClientVersion` (env `Harness__KothRankMinClientVersion`).
It is empty by default. **Set it at release** to the first version that ships these hooks; while empty, KotH shows no
rank. The hooks redirect type 2 to 10 for the lobby card, result rank row, published room rank and rank-up popup.
Unlocks follow the client rule for every mode: the highest rank over all entries, KotH included.

## Gained and blocked (result screen)

`koth_stats.c` (host tests `tests/test_koth_stats.c`). Working definition, pending confirmation:

- gained: score of the player's team credited while the player was capturing, split equally among the capturers;
- blocked: score the enemy would have made while the player contested their zone, split equally among contesters.

Only the authority credits; it publishes the table in the room property `KothStats` with its normal writes. Players are
keyed by a hash of `UserId` (bots: `AI<index>`). Displayed gained values of a team add up to the team percentage
unless part of the score could not be credited.

## Catalog

Revision 48 adds two bundles (`scripts/build-koth-identity-bundles.py`), additive over 46/47.

## Open

- Invite window (`InviteListCellView.SetData`): three fixed rank slots hardcoded to types 1-3; no KotH slot.
- Profile and friend screens: three fixed rank cards; a fourth needs prefab/UI work.
- Ranked-open popup: fills `min(rows, slots)`; with more rows than slots one row is not shown. No crash.
- Rank-up pending state is kept in memory: lost if the app closes before reaching Home.
- Assumed, not proven: the flag image sits on the distance track of the result banner; `TeamType` in
  `PlayerBattleInfo` matches the battle team ids; bot `UserId`s are the same on every client.
