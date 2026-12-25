#!/usr/bin/env python3
"""KotH speed samples (KF_KOTH_DIAG=1, v=12500): steady speed inside/outside and time to 90 % of each change.

Usage: koth_speed_read.py LOGCAT [--settle MS] [--state N]
steady = median speed of moving samples at least --settle ms after the last zone crossing (default 1000).
t90 = time from the first sample on the new side to the first one past 90 % of the way to that segment's steady speed.
"""
import argparse
import re
from statistics import median

LINE = re.compile(r"v=12500 t=(\d+) who=([LB]) x=(-?\d+) z=(-?\d+) spd=(-?\d+) rate=(-?\d+) inside=(\d) sync=(\d) "
                  r"alive=(\d) state=(-?\d+)")
KEYS = ("t", "who", "x", "z", "spd", "rate", "inside", "sync", "alive", "state")


def parse(text):
    return [dict(zip(KEYS, (v if i == 1 else int(v) for i, v in enumerate(m.groups())))) for m in LINE.finditer(text)]


def segments(samples):
    """Runs of one zone side; death or a gap over 1 s ends a run."""
    run = []
    for s in samples:
        if run and (s["inside"] != run[-1]["inside"] or s["t"] - run[-1]["t"] > 1000 or s["alive"] != run[-1]["alive"]):
            yield run
            run = []
        run.append(s)
    if run:
        yield run


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("logcat")
    ap.add_argument("--settle", type=int, default=1000)
    ap.add_argument("--state", type=int, help="use only samples in this player state")
    args = ap.parse_args()
    samples = parse(open(args.logcat, errors="replace").read())
    if not samples:
        raise SystemExit("no v=12500 lines")
    for who in "LB":
        mine = [s for s in samples if s["who"] == who]
        if not mine:
            continue
        print(f"{'local player' if who == 'L' else 'bot'}: {len(mine)} samples")
        runs = [r for r in segments(mine) if r[0]["alive"]]

        def usable(s):
            return s["spd"] > 0 and (args.state is None or s["state"] == args.state)

        for side in (0, 1):
            steady = [s for r in runs if r[0]["inside"] == side for s in r
                      if usable(s) and s["t"] - r[0]["t"] >= args.settle]
            label = "inside " if side else "outside"
            if steady:
                states = sorted({s["state"] for s in steady})
                print(f"  {label}: {median(s['spd'] for s in steady):.0f} cm/s, rate {median(s['rate'] for s in steady):.0f}, "
                      f"n={len(steady)}, states={states}")
            else:
                print(f"  {label}: no steady moving samples")
        for before, after in zip(runs, runs[1:]):
            if before[0]["inside"] == after[0]["inside"] or after[0]["t"] - before[-1]["t"] > 1000:
                continue
            old = [s["spd"] for s in before[-10:] if usable(s)]
            new = [s["spd"] for s in after if usable(s) and s["t"] - after[0]["t"] >= args.settle]
            way = "enter" if after[0]["inside"] else "leave"
            if not old or not new:
                print(f"  {way} at t={after[0]['t']}: too short to measure")
                continue
            a, b = median(old), median(new)
            goal = a + 0.9 * (b - a)
            hit = next((s for s in after if usable(s) and ((s["spd"] <= goal) if b < a else (s["spd"] >= goal))), None)
            took = f"{hit['t'] - after[0]['t']} ms" if hit else "not reached"
            print(f"  {way} at t={after[0]['t']}: {a:.0f} -> {b:.0f} cm/s, t90 {took} (+/- one 100 ms sample)")


if __name__ == "__main__":
    main()
