# KotH identity outside battle

KotH (BattleRule 9 unranked, 10 ranked) reuses Flag Flight's `battleRuleType` 2. `src/native/kfpatch/hooks_koth_ui.c`
(libkfpatch slots 44-62, list in `KF_KOTH_UI_HOOKS`) changes screens for KotH only; other rules run the original code.
Art number 4 is only passed to path helpers, never stored. Without a bundle the image is hidden, never Flag's art.

## Own rank

The server keeps KotH's standing under progression key 10. `/home/index` sends it as a fourth `userBattleRankList`
entry only to Android clients at or above `Harness:KothRankMinClientVersion` (env `Harness__KothRankMinClientVersion`).
It defaults to `2.11.900`, the first APK with these hooks. Without the entry the KotH row shows "-" (the hooked lookup
of key 10 finds nothing). The hooks redirect type 2 to 10 for the lobby card, result rank row, published room rank and rank-up popup.
Unlocks follow the client rule for every mode: the highest rank over all entries, KotH included.

## Gained and blocked (result screen)

`koth_stats.c` (host tests `tests/test_koth_stats.c`). Working definition, pending confirmation:

- gained: score of the player's team credited while the player was capturing, split equally among the capturers;
- blocked: score the enemy would have made while the player contested their zone, split equally among contesters.

Only the authority credits; it publishes the table in the room property `KothStats` with its normal writes. Players are
keyed by a hash of `UserId` (bots: `bot-<n>`). Displayed gained values of a team add up to the team percentage
unless part of the score could not be credited.

## Result screen

- Team score: the battle HUD's bars (`kf_kothhud_result`), at 2x, both at their final values; after 1.6 s the winner
  grows to the full width and the loser disappears. Draw: no animation. Winner = authoritative KotH result. DOTween
  auto-play is off in this game, so the sequence needs `SafePlay` (0x147C2A4).
- Player table: icon over percentage, no text; white art tinted black, shrunk around a low pivot.
  `koth_icon_result` = gained, `koth_icon_blocked` = blocked (outline thickened in the derived copy).
- The native hooks log under tag `KFHUD`.

## Rotation art

`LoadManager.LoadSprite` disables its Image and re-enables it when an async load ends, so hiding after the original does
not stick. The thumbnail and ranked-open banner hooks pass art number 4 per row instead (row in x23 in the schedule
window, `*x26` in the ranked-open window).

## Catalog

Revision 47 adds the logo and the two table icons (`scripts/build-koth-identity-bundles.py`), alongside the HUD bundle (`ui/koth/koth_ui.unity3d`), additive over `origin/main` revision 46.

## Open

- Rotation popup: the KotH row draws the exp arc but no rank letter (other rows show S). Not diagnosed; candidates:
  the sprite path for that row yields nothing (`thumbnail_league_<id>` or `..._1` in `BattleRuleSelectCellView.SetData`
  0x1897654).
- Invite window (`InviteListCellView.SetData`): three fixed rank slots hardcoded to types 1-3; no KotH slot.
- Profile and friend screens: three fixed rank cards; a fourth needs prefab/UI work.
- Ranked-open popup: fills `min(rows, slots)`; with more rows than slots one row is not shown. No crash.
- Rank-up pending state is kept in memory: lost if the app closes before reaching Home.
- Assumed, not proven: `TeamType` in
  `PlayerBattleInfo` matches the battle team ids; bot `UserId`s are the same on every client.
