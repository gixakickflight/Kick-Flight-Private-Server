# Festival

The original game's team event (it was called "Flying Fes"; the mode is named "Scramble" here): pick one of two teams, play festival matches, and the team with more points wins. The
client still has every screen of it; the server and the event's pictures were missing. Off by default.

## Turning it on

1. Edit `config/festival_settings.json`, or put a file of that name in the masters override directory (it wins).
2. Set `KF_FESTIVAL_ENABLED=true` in the NAS `deploy/.env` and recreate the API. The VPS compose file does not pass it.
3. The log says `Festival <event_id> enabled`, or `stays OFF` with the reason. A bad file never stops the server.

Settings are read at startup. A change reaches the app as a small data update at its next title screen.

| Setting | Meaning |
|---|---|
| `event_id` | Identifies the event in player saves. **Use a new one for every event**, or old teams and points carry over |
| `start`, `end` | Team choice and matches. Dates need their UTC offset: the client reads a bare date in the phone's own zone |
| `result_at`, `result_until` | Results open; everything disappears. Between `end` and `result_at` the client shows "Counting points" |
| `fields` | Arenas: 102, 302 and 402 are the ones with a 100-crystal layout |
| `crystals` | 1 to 100 |
| `win_points`, `loss_points` | Our numbers. The original's are not known. A draw pays `loss_points` |
| `winner_discs`, `other_discs` | Discs in the prize capsule, 1 to 5: the winning team, and everyone else (also in a draw) |
| `featured_discs` | Five disc ids, only for the picture on the last page. What the capsule holds is the pool below |
| `teams`, `theme`, `rules` | Two teams, one line of theme, five explanation pages |

Team names, points, the crystal count and the prize are also drawn into the pictures. After changing them:

    python scripts/make-festival-art.py <folder with the font and sprites> assets/generated/festival
    python scripts/build-festival-bundles.py --regenerate-catalog

The folder needs `RoGSanSrfStd-UB.ttf` from the client and the game's own `ui_goods_thumbnail_5010006.png` and
`ui_disc_thumbnail_<id>.png`. The teams have plain name plates: there is no team art.

## The prize

Everyone who finished at least one match gets one Festival Capsule when the results open. It holds the event's featured
discs. A player with three capsules gets it on the first visit to Home with a free slot, also after the event.

The discs are the pool `capsule.festival` in kf-otomo's `economy.gacha`, and the capsule sizes are the classes
`match.capsule.festival.1` to `.5` in `economy.rules`. **Publish both before turning a festival on**: without them the prize
stays owed and the log says so. The results window has no place for prizes, so its text mentions the capsule.

Both files are part of kf-otomo (since `6df166f`), so every publish carries them, including the one each deploy runs.
Before turning a festival on, or after changing `featured_discs`, check the installed fork against these settings:

```sh
python3 scripts/otomo/check_festival_capsules.py /opt/kf-otomo
```

`featured_discs` is not read by the server: the pool has its own list, so change both. An owed capsule is granted on the
player's next visit to Home once the class is published. A missing pool is worse: the capsule is granted, opening it
takes the discs' tokens and fails. The API keeps that capsule pending in the player's save and offers it on Home until
the pool exists and the open succeeds.

## How it works

- Battle rule 6 (`matchType` 4) is the festival rule. `FestivalEvent.ApplyTo` writes the event over the served tables.
- S rank and up. The client hides the match below S; the server also refuses the choice, and an entry without a team.
- A player's team and points are in their saved document (`Festival`). Team totals are the sum over all players.
- A match counts once per entry, and only when the server accepted its result. Rank points never move.
- `/home/index` opens the team choice (`festivalMatchTeamSelectionNotificationFlag`) and, once per player, the results
  (`festivalMatchResultNotification`). The client has no "seen" request, so the results count as seen when sent.
- Shares in the results are percentages, 0 to 100.
- `/festival/follow` lists the players the caller follows; `/battleSummary/festival` is the history tab, newest event only.

## Not done

- The per-match point multiplier (`lotteryFestivalPointId`) and festival missions.
- Pictures exist in English only. Other client languages show the windows without them.
- The pictures are new, except the capsule and the discs. None of the original event's art was preserved.
- iOS is untested.

Tested on 2026-12-28 with the 2.11.900 Android client against NAS staging: all five pages, team choice, full matches in 302
and 102 and a match started in 402, points, counting, results, replays and history.
