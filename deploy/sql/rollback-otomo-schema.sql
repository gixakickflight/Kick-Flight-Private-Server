-- Manual rollback of the player database from schema version 9 to version 3, the schema `main` expects.
--
-- Stop the API first, take a dump, then run:
--   psql -v ON_ERROR_STOP=1 -U kickflight -d kickflight -f rollback-otomo-schema.sql
--
-- Restored from the legacy_archive_* tables: the dropped tables and columns, and the document fields the newer server
-- no longer writes, exactly as they were when the migration ran.
--
-- NOT restored: anything done after the migration that lives in otomo (balances, discs, rank, decks, gears, badges,
-- follows, friends, capsules, chat, replays) and old session tokens' validity beyond what the archive holds. Players
-- created after the migration get main's default currency counters, deck 1 and no rank or badges.
--
-- The archive tables are renamed with a timestamp afterwards, so a later upgrade archives the data afresh.

begin;

do $$
begin
    if (select coalesce(max(version), 0) from schema_meta) <> 9 then
        raise exception 'schema version is not 9; nothing was changed';
    end if;
    if to_regclass('legacy_archive_players') is null then
        raise exception 'legacy_archive_players does not exist (migrated without an archive); restore a dump instead';
    end if;
end $$;

-- Columns (v5, v8).
alter table players
    add column item_jet_coins      integer not null default 208754,
    add column item_paid_jet_coins integer not null default 10000,
    add column item_disc_force     integer not null default 999999,
    add column item_kick_points    integer not null default 50000,
    add column active_deck_number  integer not null default 1;

update players p set
    item_jet_coins = a.item_jet_coins, item_paid_jet_coins = a.item_paid_jet_coins,
    item_disc_force = a.item_disc_force, item_kick_points = a.item_kick_points
from legacy_archive_player_items a where a.id = p.id;

update players p set active_deck_number = a.active_deck_number
from legacy_archive_player_active_deck a where a.id = p.id;

alter table players
    alter column item_jet_coins drop default,
    alter column item_paid_jet_coins drop default,
    alter column item_disc_force drop default,
    alter column item_kick_points drop default,
    alter column active_deck_number drop default;

-- Document fields: what the newer server still writes wins, what it dropped comes back.
update players p set state = a.state || p.state from legacy_archive_players a where a.id = p.id;

-- Identity (v4). The account mapping is kept for reference.
create table if not exists legacy_archive_otomo_identity as
    select id, legacy_device_uuid, otomo_player_id from players where otomo_player_id is not null;
alter table players drop column otomo_player_id;
alter table players rename column legacy_device_uuid to uuid;

create table sessions (
    access_token text primary key,
    player_id    bigint not null references players(id) on delete cascade,
    session_key  bytea  not null,
    created_at   timestamptz not null default now()
);
create index sessions_player_id_idx on sessions (player_id);
insert into sessions select * from legacy_archive_sessions s where s.player_id in (select id from players);

-- Ranks (v7).
create table player_ranks (
    player_id       bigint  not null references players(id) on delete cascade,
    battle_rule_type integer not null,
    battle_point    integer not null,
    rank            integer not null,
    updated_at      timestamptz not null default now(),
    primary key (player_id, battle_rule_type)
);
insert into player_ranks select * from legacy_archive_player_ranks a where a.player_id in (select id from players);

-- Social (v6).
create table player_follows (
    follower_id bigint not null references players(id) on delete cascade,
    followed_id bigint not null references players(id) on delete cascade,
    created_at  timestamptz not null default now(),
    read_at     timestamptz,
    primary key (follower_id, followed_id),
    check (follower_id <> followed_id)
);
create index player_follows_followed_created_idx on player_follows (followed_id, created_at desc, follower_id);
create index player_follows_follower_created_idx on player_follows (follower_id, created_at desc, followed_id);
create table real_friend_tokens (
    player_id bigint primary key references players(id) on delete cascade,
    token     text not null unique,
    created_at timestamptz not null default now()
);
create table player_real_friends (
    player_low_id  bigint not null references players(id) on delete cascade,
    player_high_id bigint not null references players(id) on delete cascade,
    created_at     timestamptz not null default now(),
    primary key (player_low_id, player_high_id),
    check (player_low_id < player_high_id)
);
create index player_real_friends_high_idx on player_real_friends (player_high_id, player_low_id);
insert into player_follows select * from legacy_archive_player_follows;
insert into real_friend_tokens select * from legacy_archive_real_friend_tokens;
insert into player_real_friends select * from legacy_archive_player_real_friends;

-- Badges (v9).
create table player_badge_ledger (
    player_id   bigint not null references players(id) on delete cascade,
    ledger_kind text   not null,
    entry_key   text   not null,
    created_at  timestamptz not null default now(),
    payload     jsonb  not null default '{}'::jsonb,
    primary key (player_id, ledger_kind, entry_key)
);
create index player_badge_ledger_recent_idx on player_badge_ledger (player_id, ledger_kind, created_at desc);
create table player_badge_counters (
    player_id   bigint not null references players(id) on delete cascade,
    counter_key text   not null,
    value       bigint not null check (value >= 0),
    updated_at  timestamptz not null default now(),
    primary key (player_id, counter_key)
);
create table player_badge_streaks (
    player_id      bigint not null references players(id) on delete cascade,
    streak_key     text   not null,
    current_streak integer not null check (current_streak >= 0),
    best_streak    integer not null check (best_streak >= 0),
    battles        bigint  not null check (battles >= 0),
    updated_at     timestamptz not null default now(),
    primary key (player_id, streak_key)
);
create table player_honors (
    player_id  bigint  not null references players(id) on delete cascade,
    honor_id   integer not null,
    source     text    not null default 'rule',
    awarded_at timestamptz not null default now(),
    primary key (player_id, honor_id)
);
insert into player_badge_ledger select * from legacy_archive_player_badge_ledger;
insert into player_badge_counters select * from legacy_archive_player_badge_counters;
insert into player_badge_streaks select * from legacy_archive_player_badge_streaks;
insert into player_honors select * from legacy_archive_player_honors;

delete from schema_meta where version >= 4;

do $$
declare
    name text;
    suffix text := '_' || to_char(clock_timestamp(), 'YYYYMMDDHH24MISS');
begin
    foreach name in array array['players', 'sessions', 'player_items', 'player_follows', 'real_friend_tokens',
        'player_real_friends', 'player_ranks', 'player_active_deck', 'player_badge_ledger',
        'player_badge_counters', 'player_badge_streaks', 'player_honors', 'otomo_identity']
    loop
        execute format('alter table legacy_archive_%I rename to %I', name, 'legacy_archive_' || name || suffix);
    end loop;
end $$;

commit;
