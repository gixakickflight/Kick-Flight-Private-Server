# Festival

The original game's team event (it was called "Flying Fes"; the mode is named "Scramble" here): pick one of two teams, play festival matches, and the team with more points wins. The
client still has every screen of it; the server and the event's pictures were missing. Off by default.

## Deployment checklist

1. Publish kf-otomo with the capsule pool and classes (see "The prize") and the mission tracks. On the VPS, follow
   "Before turning a festival on" in `docs/otomo-vps-cutover.md`: `/opt/kf-otomo` pinned to `64f70a0` from the fork until
   https://github.com/tanukifurhire/kf-otomo/pull/1 merges. Then check the installed checkout:

   ```sh
   python3 scripts/otomo/check_festival_capsules.py /opt/kf-otomo
   ```

2. Check `config/festival_settings.json` (a file of that name in the masters override directory wins): dates, `event_id`,
   `featured_discs`.
3. `missions_enabled` ships `true`: publish kf-otomo with the festival mission tracks **before** deploying this server
   with the festival on, otherwise progress is lost (see "Festival missions").
4. Set `KF_FESTIVAL_ENABLED=true` in the API's env file (`/opt/kickflight/.env` on the VPS, `deploy/.env` on the NAS)
   and recreate the API. Both compose files pass it (default
   off). The log says `Festival <event_id> enabled`, or `stays OFF` with the reason. A bad file never stops the server.
5. Device checks still pending: see "Device checks".

## Settings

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
| `point_lottery` | Point multiplier outcomes: `id`, `name`, `coefficient` (whole, 1 to 10), `weight` (1 to 1000). Empty or absent: no lottery |
| `missions_enabled`, `missions` | Festival missions, see below. Shipped on; economy must hold their tracks first |
| `featured_discs` | Five disc ids, only for the picture on the last page. What the capsule holds is the pool below |
| `teams`, `theme`, `rules` | Two teams, one line of theme, five explanation pages |

Team names, points, the crystal count and the prize are also drawn into the pictures. After changing them:

    python scripts/make-festival-art.py <folder with the font and sprites> assets/generated/festival
    python scripts/build-festival-bundles.py --regenerate-catalog

The pictures exist in en (`assets/generated/festival`), ja, es, pt and zh (a folder each); the client asks for its own
language's `ui/localize/<language>/banner/festival/6/`. Team and event names come from `config/i18n/masters.psv`; the
words that are only in pictures are `WORDS` in the script. They show no dates.

The folder needs `RoGSanSrfStd-UB.ttf` (client font of `font/localize/ja`), `FOTC-arnewheib5heavy.otf` (the client's zh
font, from `font/localize/zh`), and the game's own `ui_goods_thumbnail_5010006.png` and
`ui_disc_thumbnail_<id>.png`. The teams have plain name plates: there is no team art.

## The prize

Everyone who finished at least one match gets one Festival Capsule, on their first visit to Home once the results are
open. It holds the event's featured
discs. A player with three capsules gets it on the first visit to Home with a free slot, also after the event.

The discs are the pool `capsule.festival` in kf-otomo's `economy.gacha`, and the capsule sizes are the classes
`match.capsule.festival.1` to `.5` in `economy.rules`. **Publish both before turning a festival on**: without them the prize
stays owed and the log says so. The results window has no place for prizes, so its text mentions the capsule.

Both files are part of kf-otomo (since `6df166f`), so every publish carries them, including the one each deploy runs.
Run the check (checklist step 1) before turning a festival on, and after changing `featured_discs`.

`featured_discs` is not read by the server: the pool has its own list, so change both. An owed capsule is granted on the
player's next visit to Home once the class is published. A missing pool is worse: the capsule is granted, opening it
takes the discs' tokens and fails. The API keeps that capsule pending in the player's save and offers it on Home until
the pool exists and the open succeeds.

## How it works

- Battle rule 6 (`matchType` 4) is the festival rule. `FestivalEvent.ApplyTo` writes the event over the served tables.
- S rank and up, on the Scramble ladder (`battleRuleType` 1). Everyone gets the rule and the card; below S the
  client draws it locked. The server refuses the choice, `/battle/entry`, `teamCreate`, `teamJoin` and `teamRejoin`
  below S, without a team or outside the event, and `teamEntry` after it closes. Refusals use the client's error
  window (status 2502). The team choice is only offered from S.
- Matchmaking seats as many humans as fit, then keeps each festival team on one side and the two teams apart. Bots fill
  the rest, so nobody waits for the right opponent. A party is never split.
- A player's team and points are in their saved document (`Festival`). Team totals are the sum over all players.
- A match counts once per entry, and only when the server accepted its result. Rank points never move.
- `/home/index` opens the team choice (`festivalMatchTeamSelectionNotificationFlag`) and, once per player, the results
  (`festivalMatchResultNotification`). The client has no "seen" request, so the results count as seen when sent.
- Shares in the results are percentages, 0 to 100.
- `/festival/follow` lists the players the caller follows; `/battleSummary/festival` is the history tab, newest event only.

## Point multiplier

The client has a lottery, not a choice: no request carries a multiplier and nothing is paid for one. The server draws
one `point_lottery` row per match (a hash of `event_id` and the match id, so everyone in the match gets the same one and
nothing is stored), sends its id on `/battle/start` and serves the rows as the `LotteryFestivalPointParameter` master.

- Shipped: x1 70 %, x2 25 %, x3 5 %. Our numbers.
- It multiplies `win_points` only: the client's ready screen calls it "Multiplier if you win". A loss or draw pays
  `loss_points`.
- `festivalPoint` on the result is already multiplied: the client adds it to the total as it is. Player points, follow
  ranking, team totals, results and history all come from that one saved number, credited once per entry.
- Coefficients are whole because the client truncates them on screen. From the client's code, the ready and result
  screens show the bonus only above x1.

## Festival missions

The client's Festival mission tab lists missions whose condition names the festival rule (6). Masters, progress and
claims are the normal mission path; a mission is listed and claimable from `start` until `result_until`, and moves only
with battles the festival accepted (counters `festival.play`, `festival.win`).

Limits of the client, not changeable by the server:

- The claim popup shows one reward, `receivedRewardList[0]` (callback at `0x17242A8`; element read at `0x1724D6C`), and
  the mission row's thumbnail one too. The Kicker Ticket of 402 step 1 is granted but not announced.
- The ribbon above the friends' detail window is empty: no code sets a title there.

The tab is a logo with the text of `missionListType.festival` written over it, so the event serves that key blank.

| Mission | Track | Step: target, reward |
|---|---|---|
| 401 Play festival battles | `mission.festival.xmas2026.play` | 3: 300 JetCoin; 10: 1000 JetCoin |
| 402 Win festival battles | `mission.festival.xmas2026.win` | 1: 200 JetCoin + 1 Kicker Ticket; 5: 1000 JetCoin |

**They ship on (`missions_enabled: true`).** Economy owns progress and pays claims, so kf-otomo **must be published with
the mission tracks before this server is deployed with the festival on**, otherwise progress is lost. It needs:

1. `economy.tasks.json`: the two tracks, with counters `festival.play` / `festival.win`, those targets, and a term of
   kind `window` with `start` = the event's `start` and `end` = its `result_until` (so a claim still works after the last
   match).
2. `economy.rules.json`: one class per step, named `<track>.<target>`, paying the rewards above (`jetcoin`,
   `kicker_ticket`). The table above and the config only draw the icons; the class is what is paid.
3. Publish it, with economy's `ProgressEnabled`. If the tracks cannot be published, set `missions_enabled` to `false`.

A later event needs new track ids.

## Current event

`christmas-2026`: opens 2026-12-30 00:00 UTC (09:00 JST), ends 2027-01-10 00:00 JST (last day January 9), results from 12:00 JST on January 10
until 2027-01-24 00:00 JST.

## Not done

- Pictures in ko, fr and de are missing (the server does not translate into those languages either).
- The pictures are new, except the capsule and the discs. None of the original event's art was preserved.
- iOS is untested.

## Device checks

Tested on 2026-12-28 with the 2.11.900 Android client against NAS staging: all five pages (English), team choice, full
matches in 302 and 102 and a match started in 402, points, counting, results, replays and history.

Still pending (unit tests and a reading of the client only):

- The locked card below S, the refusal windows and the team sides.
- The point multiplier (that the client loads the lottery master under that table name) and the Festival mission tab
  (that it needs nothing beyond the condition).
- The ja, es, pt and zh pictures.
- Resumed capsule openings.
