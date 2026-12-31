# Otomo cutover checklist (PR 110)

Otomo is installed on the VPS next to the live game and is not used by it until PR 110 is merged.
Commands run as root on the VPS unless marked "laptop". No secret belongs in this file.

## What is on the VPS

| Item | Path |
| --- | --- |
| Fork (kf-otomo `6df166f`) | `/opt/kf-otomo`, with memory and CPU limits added to `deploy/compose.kf.yaml` |
| Start or restart without building on the host | `/opt/kf-otomo-local/up.sh` |
| Manual checkout from the install, not used by the pipeline (remove after cutover) | `/opt/kickflight-new` |
| Service keys read by the API | `/opt/kickflight/.local/otomo-keys` |
| API settings | `KF_OTOMO_TOKEN_SECRET`, `KF_OTOMO_KEYS_DIR`, `KF_LEGACY_IMPORT=off` in `/opt/kickflight/.env` |
| Otomo backup, daily 02:30 | `/etc/cron.d/kf-otomo-backup`, output in `/var/backups/kf-otomo` |

Never change `KF_OTOMO_TOKEN_SECRET`: changing it signs every player out.
Do not run `kf/deploy/up.sh` directly on the VPS: it would build the images there and start the registry and dashboard.

## Publishing masters and balance

Nobody runs `publish.sh` by hand after the cutover. `scripts/otomo/kf_publish.py` wraps it, for two callers:

- **The deploy** publishes the release's `config/` with the panel's overrides on top, before it replaces anything. A
  field the release itself changed wins; every other panel edit stays.
- **The balance panel's Apply** publishes the deployed release's masters with the overrides, then restarts the API.
  The deploy installs what it needs: `/usr/local/sbin/kf-otomo-publish` (no arguments), a root-owned copy of the release
  under `/usr/local/lib/kf-otomo-publish`, and `/etc/sudoers.d/kf-otomo-publish`.

Both validate first, publish nothing when the content is unchanged, hold `.ci/deploy.lock` so they cannot overlap, check
that the served release has every table the API reads, and put the channel back if that check or the publish fails.

| Failing step | Result |
| --- | --- |
| Preflight, image build, validation or publish | Deploy stops. Containers, files and the live channel are unchanged. |
| Anything later in the deploy (CDN, merge, containers, health) | The channel is put back to the release it served before, then the usual source rollback runs. |
| Installing the Apply helper (last step) | The new release stays live, the workflow is red, and Apply reports an error until a deploy succeeds. |
| Apply: validation or publish | No restart; the previous balance stays; the panel shows the reason. |
| Apply: restart or health after a publish | The new balance is already published; the panel shows the restart error. |

Things to know:

- A running API takes a new release within about 30 seconds. During a deploy the old server therefore runs the new
  masters until its container is replaced.
- A new disc or costume needs its item in kf-otomo first, or the publish (and the deploy) fails validation.
- Publishing also re-publishes kf-otomo's own documents (economy, shop, draws, missions, rank, chat). Edits made to
  those in the Otomo admin interface are overwritten.
- `publish.sh --dry-run` lists some balance namespaces as "would cut a version" even when nothing changed; the real run
  answers "already serves this content".

## Before turning a festival on

The festival missions need kf-otomo commit `64f70a002fc587e32fe0424d321e5939581578a0`
(https://github.com/tanukifurhire/kf-otomo/pull/1). Until that PR merges, `/opt/kf-otomo` takes it from the fork
`https://github.com/Gixarde3/kf-otomo` (public: the VPS needs no credentials). It differs from `6df166f` only in
`economy.tasks.json`, `economy.rules.json` and `RUNBOOK.md`: no image rebuild or restart of Otomo.

Do this before the merge that puts the festival on `main`, and not while a deploy is running (`publish.sh` run by hand
does not take `.ci/deploy.lock`). PR 121 is stacked (110, 115, 119, 121): merging it into its base deploys nothing.

1. Check the installed checkout. `HEAD` must be `6df166f`; the only local change expected is the memory and CPU limits
   in `deploy/compose.kf.yaml`. Stop if it is not a git checkout or shows anything else.

   ```sh
   cd /opt/kf-otomo
   git rev-parse HEAD
   git status --short
   ```

2. Pin the exact commit and verify it:

   ```sh
   git remote add fork https://github.com/Gixarde3/kf-otomo.git
   git fetch fork feat/festival-missions
   git checkout --detach 64f70a002fc587e32fe0424d321e5939581578a0
   git rev-parse HEAD                  # 64f70a002fc587e32fe0424d321e5939581578a0
   git diff --stat 6df166f HEAD        # RUNBOOK.md, economy.rules.json, economy.tasks.json
   git status --short                  # same as in step 1
   ```

3. Publish kf-otomo's own documents. This overwrites edits made to them in the Otomo admin interface.

   ```sh
   /opt/kf-otomo/kf/deploy/publish.sh --economy --dry-run
   /opt/kf-otomo/kf/deploy/publish.sh --economy
   sh /opt/kf-otomo/kf/deploy/check.sh /opt/kickflight
   ```

4. Check the capsules with the checker of the release being deployed (it is not on `main` before the merge):

   ```sh
   git clone --depth 1 --branch feat/festival-complete \
     https://github.com/gixakickflight/Kick-Flight-Private-Server.git /root/kf-festival-check
   python3 /root/kf-festival-check/scripts/otomo/check_festival_capsules.py /opt/kf-otomo   # must print OK
   ```

   If the masters override directory has its own `festival_settings.json`, pass its path as the second argument.

- [ ] The check prints `OK`. Do not set `KF_FESTIVAL_ENABLED=true` otherwise.
- [ ] Set it, then merge. The deploy publishes again from `/opt/kf-otomo`, so leave the checkout pinned.

   ```sh
   cp -a /opt/kickflight/.env /opt/kickflight/.env.bak-festival-$(date -u +%Y%m%dT%H%M%SZ)
   sed -i '/^KF_FESTIVAL_ENABLED=/d' /opt/kickflight/.env
   printf '\nKF_FESTIVAL_ENABLED=true\n' >> /opt/kickflight/.env
   rm -rf /root/kf-festival-check
   ```

   After the deploy: `docker logs deploy-api-1 2>&1 | grep -E 'Festival .* (enabled|stays OFF)'`.

### Returning kf-otomo to `6df166f`

Turn the festival off first, otherwise the server keeps sending counters that no track names and that progress is lost:
set `KF_FESTIVAL_ENABLED=false` in `/opt/kickflight/.env` and run the `Deploy VPS (main)` workflow again (laptop). Then:

```sh
cd /opt/kf-otomo
git checkout --detach 6df166f59d2bbc51c9d397d4556053e75e3a17f2
/opt/kf-otomo/kf/deploy/publish.sh --economy
sh /opt/kf-otomo/kf/deploy/check.sh /opt/kickflight
```

### Back to tanukifurhire/kf-otomo after its PR merges

```sh
cd /opt/kf-otomo
git fetch origin main
git merge-base --is-ancestor 64f70a002fc587e32fe0424d321e5939581578a0 origin/main && echo contained
git diff --stat 64f70a002fc587e32fe0424d321e5939581578a0 origin/main    # review before moving
git checkout main && git merge --ff-only origin/main
git remote remove fork
/opt/kf-otomo/kf/deploy/publish.sh --economy --dry-run
/opt/kf-otomo/kf/deploy/publish.sh --economy
sh /opt/kf-otomo/kf/deploy/check.sh /opt/kickflight
```

Without `contained` (squash or rebase merge), move only if this prints nothing:
`git diff 64f70a0 origin/main -- kf/tenant/namespaces/economy.tasks.json kf/tenant/namespaces/economy.rules.json`.
If `main` also changed anything outside `kf/tenant` and the runbook, review it first: it may need images rebuilt.

## What players see at the cutover

Observed on two emulators with the published 2.11.900 APK (not on phones or iOS).

- **App open:** local screens keep working until the next server call, which answers 401. The app returns to the title
  screen by itself; one tap signs in again, then it may ask to download game data. No restart is needed. The download
  prompt of that one session can show a literal `{0}`.
- **What an existing player keeps:** name and account. **What is reset:** level, currencies, disc levels, selected
  kicker and ranked rank. `KF_LEGACY_IMPORT` is off.
- **Ranked Match:** closed to everyone until they climb back to rank S. This is a deliberate owner decision; say so in
  the player announcement.
- **Still-open app, currencies:** an app that stayed open across the cutover shows 0 coins and 0 Disc Force until it is
  closed and opened again. Nothing is lost. Say "close and reopen the game" in the announcement. (The client looks the
  currency item ids up once per process. Do not add rows under the old ids 1 to 4: they are not in the Item master, and
  the client throws when such a row's amount goes up.)

## Before the merge

1. The VPS deploy uses `main`: everything must be on the PR branch before the merge.
2. Check the client release gate in `AGENTS.md` if this release needs a new APK or IPA.
3. Pick a quiet hour. The API restarts and the player database is migrated from schema 3 to 9.
4. Check that Otomo is up and ready (the deploy runs its own preflight and publish):

   ```sh
   /opt/kf-otomo-local/up.sh
   sh /opt/kf-otomo/kf/deploy/check.sh /opt/kickflight
   ```

5. Fresh backups of both databases:

   ```sh
   systemctl start kickflight-db-backup.service && systemctl status kickflight-db-backup.service --no-pager
   sh /opt/kf-otomo/kf/deploy/backup.sh
   install -d -m 700 /opt/kickflight/.local/otomo-predeploy-backup
   umask 077
   docker exec deploy-postgres-1 pg_dump -U kickflight -d kickflight -Fc \
     > /opt/kickflight/.local/otomo-predeploy-backup/kickflight-$(date -u +%Y%m%dT%H%M%SZ).dump
   cp -a /opt/kickflight/.env /opt/kickflight/.env.bak-cutover-$(date -u +%Y%m%dT%H%M%SZ)
   ```

6. Record the current state:

   ```sh
   cat /opt/kickflight/.ci/current-sha
   docker ps --format '{{.Names}} {{.ID}} {{.Status}}'
   free -m
   ```

## Merge order

1. kf-otomo stays at `6df166f`, or at the commit in "Before turning a festival on" for a festival release. It is
   installed and checked before the merge, never during it.
2. Merge PR 110 into `main` (laptop). The deploy workflow runs the preflight, publishes to Otomo and replaces the
   containers. No manual step on the VPS.

   ```sh
   gh pr merge 110 --repo gixakickflight/Kick-Flight-Private-Server --merge
   gh run watch --repo gixakickflight/Kick-Flight-Private-Server
   ```

## Verification

```sh
curl -fsS http://127.0.0.1:18080/health/ready
sh /opt/kf-otomo/kf/deploy/check.sh /opt/kickflight
ls -l /usr/local/sbin/kf-otomo-publish /etc/sudoers.d/kf-otomo-publish
docker exec deploy-postgres-1 psql -U kickflight -d kickflight -Atc 'select max(version) from schema_meta'   # 9
docker logs --since 10m deploy-api-1 2>&1 | grep -ciE 'otomo.*(fail|unavailable|401|403)'
docker stats --no-stream; free -m
docker logs deploy-api-1 2>&1 | grep 'King of the Hill enabled'   # must print; see below
```

King of the Hill is on in production (`KF_KOTH_ENABLED=true`). After the cutover it also needs otomo's published
`session.rank` to list `king_of_the_hill`. If that line is missing, or the tables did not load at start, the mode turns
off with only a log message and players lose it. It is read at API start: fix the publish, then recreate the API.

Then, with the release client on a phone or emulator (do not wipe its data):

1. An existing account keeps its id and name and receives the starter discs once. Log in twice and compare.
2. A new account finishes the tutorial.
3. Deck save, disc upgrade, gacha, shop, capsule and mission claim.
4. One casual and one ranked battle to the result screen, plus a King of the Hill battle.
5. A room with two clients, and chat between them.
6. Restart the API (`docker restart deploy-api-1`) and check that both clients stay signed in.
7. In the balance panel, change one value, Apply, confirm it in a match, then revert it and Apply again.

Outside the VPS, ports 5000, 8090, 18091 and 18093 must stay closed (laptop):

```sh
for p in 5000 8090 18091 18093; do timeout 5 bash -c "</dev/tcp/<VPS address>/$p" && echo "$p OPEN" || echo "$p closed"; done
```

## Rollback

The migration and the rollback were rehearsed on a copy of the player database (869 players): each took under
3 seconds, data and schema matched the original after the rollback, and the server then on `main` started on it.

Use it when verification fails and cannot be fixed forward. What players did in Otomo after the cutover (balances,
discs, rank, decks, social) does not return to the old server.

**A failed deploy recovers by itself** (`scripts/deploy-vps-ci.sh`). It dumps the database to `.ci/db-backups/` before
the new API starts. If the new release never answered `/health/ready`, it returns the schema (rollback SQL, else the
dump) before starting the previous code. Once it did answer, nothing is rolled back automatically. The last
`DEPLOY FAILED` line in the run log states which happened. A copy of the SQL stays in `.ci/rollback/`, because a
release without the file removes it from `deploy/sql/`.

The steps below are for a rollback after a successful deploy. The revert must keep the resource catalog (clients on
the new revision get 404 from a server on the old one) and therefore its bundles in `content/`.

1. Stop the API so nothing writes, then dump the migrated database:

   ```sh
   docker stop deploy-api-1
   umask 077
   docker exec deploy-postgres-1 pg_dump -U kickflight -d kickflight -Fc \
     > /opt/kickflight/.local/otomo-predeploy-backup/kickflight-v9-$(date -u +%Y%m%dT%H%M%SZ).dump
   ```

2. Return the schema to version 3 with the script from the PR:

   ```sh
   docker exec -i deploy-postgres-1 psql -v ON_ERROR_STOP=1 -U kickflight -d kickflight \
     < /opt/kickflight/deploy/sql/rollback-otomo-schema.sql
   ```

3. Revert the merge on `main` through a pull request (laptop), and merge it. The deploy workflow restores the old
   server.

   ```sh
   git fetch origin && git switch -c revert-pr-110 origin/main
   git revert -m 1 --no-commit <merge commit of PR 110>
   git restore --source=origin/main --staged --worktree -- config/resources config/fixtures content/resources \
     deploy/sql scripts/deploy-vps-ci.sh
   git commit -m "Revert the Otomo cutover, keeping the resource catalog"
   git push -u origin revert-pr-110 && gh pr create --fill && gh pr merge --merge
   ```

4. Check `/health/ready` and a login with an existing account. Otomo can keep running; the old server ignores it.
5. Remove the Apply helper (the old panel does not call it):

   ```sh
   python3 /usr/local/lib/kf-otomo-publish/kf_publish.py uninstall
   ```

If the script refuses or fails (it is one transaction, so it changes nothing), restore the pre-cutover dump instead,
with the API stopped:

```sh
umask 077
{ echo 'drop schema public cascade; create schema public;'
  docker exec -i deploy-postgres-1 pg_restore --no-owner --no-comments -f - \
    < /opt/kickflight/.local/otomo-predeploy-backup/<pre-cutover file>.dump; } > /tmp/kf-restore.sql
docker exec -i deploy-postgres-1 psql -v ON_ERROR_STOP=1 --single-transaction -U kickflight -d kickflight \
  < /tmp/kf-restore.sql && rm /tmp/kf-restore.sql
```

This loses everything since that dump.

## Removing Otomo (only if the cutover is abandoned)

```sh
rm -f /etc/sudoers.d/kf-otomo-publish /usr/local/sbin/kf-otomo-publish; rm -rf /usr/local/lib/kf-otomo-publish
docker compose -p otomo down            # add -v to delete its data too
docker network rm kf-otomo              # only while deploy-api-1 is the old server
rm /etc/cron.d/kf-otomo-backup
rm -rf /opt/kf-otomo /opt/kf-otomo-local /opt/kickflight-new /opt/kickflight/.local/otomo-keys
```

To put the live channel on an earlier release by hand, use Rollback on the channel `live` in the Otomo admin interface
(`127.0.0.1:8090`, through an SSH tunnel). The next Apply or deploy publishes the current content again.
