# Otomo cutover checklist (PR 110)

Otomo is installed on the VPS next to the live game and is not used by it until PR 110 is merged.
Commands run as root on the VPS unless marked "laptop". No secret belongs in this file.

## What is on the VPS

| Item | Path |
| --- | --- |
| Fork (kf-otomo `6df166f`) | `/opt/kf-otomo`, with memory and CPU limits added to `deploy/compose.kf.yaml` |
| Start or restart without building on the host | `/opt/kf-otomo-local/up.sh` |
| PR 110 checkout used to publish | `/opt/kickflight-new` |
| Service keys read by the API | `/opt/kickflight/.local/otomo-keys` |
| API settings | `KF_OTOMO_TOKEN_SECRET`, `KF_OTOMO_KEYS_DIR`, `KF_LEGACY_IMPORT=off` in `/opt/kickflight/.env` |
| Otomo backup, daily 02:30 | `/etc/cron.d/kf-otomo-backup`, output in `/var/backups/kf-otomo` |

Never change `KF_OTOMO_TOKEN_SECRET`: changing it signs every player out.
Do not run `kf/deploy/up.sh` directly on the VPS: it would build the images there and start the registry and dashboard.

After the cutover the balance panel's Apply no longer changes the game on its own: the API reads the master tables
(discs, skills, kickers and the rest listed in `deploy/docker-compose.vps.yml`) from Otomo. Run `publish.sh` after
every balance change.

## Before the merge

1. Commit and push the fixes in this branch to the PR branch, and wait for CI. The VPS deploy uses `main`, so an
   unpushed fix is not deployed.
2. Check the client release gate in `AGENTS.md` if this release needs a new APK or IPA.
3. Pick a quiet hour. The API restarts and the player database is migrated from schema 3 to 9.
4. Refresh the PR checkout and publish the current live balance:

   ```sh
   git -C /opt/kickflight-new pull --ff-only
   git -C /opt/kickflight-new log -1 --format=%H          # must equal the PR head
   /opt/kf-otomo-local/up.sh
   sh /opt/kf-otomo/kf/deploy/publish.sh /opt/kickflight /opt/kickflight-new --dry-run
   sh /opt/kf-otomo/kf/deploy/publish.sh /opt/kickflight /opt/kickflight-new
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

6. Preflight (it reads `.env`, the keys and the Otomo network, and changes nothing):

   ```sh
   python3 /opt/kickflight-new/scripts/deploy-vps-preflight.py --env-file /opt/kickflight/.env
   ```

   Stop here unless it prints `Otomo preflight passed`.

7. Record the current state:

   ```sh
   cat /opt/kickflight/.ci/current-sha
   docker ps --format '{{.Names}} {{.ID}} {{.Status}}'
   free -m
   ```

## Merge order

1. kf-otomo stays at `6df166f`. A newer fork is installed and checked before the merge, never during it.
2. Publish (step 4) with the final PR head.
3. Merge PR 110 into `main` (laptop). This starts the deploy workflow, which runs the preflight again before it
   replaces anything.

   ```sh
   gh pr merge 110 --repo gixakickflight/Kick-Flight-Private-Server --merge
   gh run watch --repo gixakickflight/Kick-Flight-Private-Server
   ```

4. After the deploy, publish once more, because the deploy merges master changes into the live overrides:

   ```sh
   git -C /opt/kickflight-new fetch origin main && git -C /opt/kickflight-new checkout FETCH_HEAD
   sh /opt/kf-otomo/kf/deploy/publish.sh /opt/kickflight /opt/kickflight-new
   ```

## Verification

```sh
curl -fsS http://127.0.0.1:18080/health/ready
sh /opt/kf-otomo/kf/deploy/check.sh /opt/kickflight
docker exec deploy-postgres-1 psql -U kickflight -d kickflight -Atc 'select max(version) from schema_meta'   # 9
docker logs --since 10m deploy-api-1 2>&1 | grep -ciE 'otomo.*(fail|unavailable|401|403)'
docker stats --no-stream; free -m
```

Then, with the release client on a phone or emulator (do not wipe its data):

1. An existing account keeps its id and name and receives the starter discs once. Log in twice and compare.
2. A new account finishes the tutorial.
3. Deck save, disc upgrade, gacha, shop, capsule and mission claim.
4. One casual and one ranked battle to the result screen, plus a King of the Hill battle.
5. A room with two clients, and chat between them.
6. Restart the API (`docker restart deploy-api-1`) and check that both clients stay signed in.

Outside the VPS, ports 5000, 8090, 18091 and 18093 must stay closed (laptop):

```sh
for p in 5000 8090 18091 18093; do timeout 5 bash -c "</dev/tcp/<VPS address>/$p" && echo "$p OPEN" || echo "$p closed"; done
```

## Rollback

The migration and the rollback were rehearsed on a copy of the player database (869 players): each took under
3 seconds, data and schema matched the original after the rollback, and the server then on `main` started on it.

Use it when verification fails and cannot be fixed forward. What players did in Otomo after the cutover (balances,
discs, rank, decks, social) does not return to the old server.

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
     < /opt/kickflight-new/deploy/sql/rollback-otomo-schema.sql
   ```

3. Revert the merge on `main` through a pull request (laptop), and merge it. The deploy workflow restores the old
   server.

   ```sh
   git fetch origin && git switch -c revert-pr-110 origin/main
   git revert -m 1 <merge commit of PR 110>
   git push -u origin revert-pr-110 && gh pr create --fill && gh pr merge --merge
   ```

4. Check `/health/ready` and a login with an existing account. Otomo can keep running; the old server ignores it.

If the script refuses or fails (it is one transaction, so it changes nothing), restore the pre-cutover dump instead,
with the API stopped:

```sh
docker exec -i deploy-postgres-1 pg_restore -U kickflight -d kickflight --clean --if-exists --single-transaction \
  < /opt/kickflight/.local/otomo-predeploy-backup/<pre-cutover file>.dump
```

This loses everything since that dump.

## Removing Otomo (only if the cutover is abandoned)

```sh
docker compose -p otomo down            # add -v to delete its data too
docker network rm kf-otomo              # only while deploy-api-1 is the old server
rm /etc/cron.d/kf-otomo-backup
rm -rf /opt/kf-otomo /opt/kf-otomo-local /opt/kickflight-new /opt/kickflight/.local/otomo-keys
```
