#!/usr/bin/env python3
"""Draws the logged KotH circles over a screenshot and solves the visible halo radius (KF_KOTH_DIAG=1, v=12400 lines).

Usage: koth_halo_overlay.py LOGCAT SCREENSHOT [-o OUT.png] [--frame N] [--zone 0|1] [--control-radius M]
                            [--edge x,y ...]   (screenshot pixels on the visible ring edge; prints radius and r0 advice)
The logged points are projections of a known horizontal circle, so they fix the plane-to-screen homography; mapping an edge
pixel back through it is the intersection of the camera ray with the disc plane. Needs Pillow only to draw (repo .venv).
"""
import argparse
import math
import re

LINE = re.compile(r"v=12400 frame=(\d+) t=(\d+) screen=(\d+),(\d+) camera=(\d+),(\d+) zone=(\d) kind=([zrh]) "
                  r"centre=([^ ]+) radius=([\d.]+) pts=(\S+)")


def parse(text):
    out = []
    for m in LINE.finditer(text):
        frame, t, sw, sh, cw, ch, zone, kind, centre, radius, pts = m.groups()
        points = [tuple(float(v) for v in p.split(",")) for p in pts.split(";")]
        out.append(dict(frame=int(frame), t=int(t), screen=(int(sw), int(sh)), camera=(int(cw), int(ch)), zone=int(zone),
                        kind=kind, centre=tuple(float(v) for v in centre.split(",")), radius=float(radius), points=points))
    return out


def solve(rows, n):
    """Least squares for rows of [a0..a(n-1), b] (normal equations, Gaussian elimination)."""
    m = [[sum(r[i] * r[j] for r in rows) for j in range(n)] + [sum(r[i] * r[n] for r in rows)] for i in range(n)]
    for c in range(n):
        p = max(range(c, n), key=lambda r: abs(m[r][c]))
        m[c], m[p] = m[p], m[c]
        if abs(m[c][c]) < 1e-12:
            raise SystemExit("degenerate view: the disc plane is seen edge-on")
        for r in range(n):
            if r != c:
                f = m[r][c] / m[c][c]
                m[r] = [a - f * b for a, b in zip(m[r], m[c])]
    return [m[i][n] / m[i][i] for i in range(n)]


def homography(src, dst):
    rows = []
    for (x, y), (u, v) in zip(src, dst):
        rows.append([x, y, 1, 0, 0, 0, -u * x, -u * y, u])
        rows.append([0, 0, 0, x, y, 1, -v * x, -v * y, v])
    return solve(rows, 8) + [1.0]


def apply(h, x, y):
    w = h[6] * x + h[7] * y + h[8]
    return (h[0] * x + h[1] * y + h[2]) / w, (h[3] * x + h[4] * y + h[5]) / w


def plane_maps(sample):
    """(world offset from the sample centre -> camera pixels, the inverse)."""
    n, r = len(sample["points"]), sample["radius"]
    world, pixel = [], []
    for i, (sx, sy, behind) in enumerate(sample["points"]):
        if not behind:
            a = 2 * math.pi * i / n
            world.append((r * math.cos(a), r * math.sin(a)))
            pixel.append((sx / 1000.0, sy / 1000.0))
    if len(world) < 6:
        raise SystemExit("fewer than 6 points in front of the camera")
    return homography(world, pixel), homography(pixel, world)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("logcat")
    ap.add_argument("screenshot", nargs="?")
    ap.add_argument("-o", "--out", default="koth_overlay.png")
    ap.add_argument("--frame", type=int, help="nearest logged frame (default: the last)")
    ap.add_argument("--zone", type=int, choices=(0, 1), help="zone for --edge (default: the one nearest to the edge pixels)")
    ap.add_argument("--control-radius", type=float, help="redraw the control circle with this radius")
    ap.add_argument("--edge", nargs="+", default=[], help="x,y screenshot pixels")
    ap.add_argument("--size", help="screenshot WxH, when no screenshot file is given")
    args = ap.parse_args()

    samples = parse(open(args.logcat, errors="replace").read())
    if not samples:
        raise SystemExit("no v=12400 lines")
    target = samples[-1]["frame"] if args.frame is None else args.frame
    frame = min((s["frame"] for s in samples), key=lambda f: abs(f - target))
    picked = [s for s in samples if s["frame"] == frame]

    image = None
    if args.screenshot:
        from PIL import Image, ImageDraw
        image = Image.open(args.screenshot).convert("RGB")
        width, height = image.size
    elif args.size:
        width, height = (int(v) for v in args.size.lower().split("x"))
    else:
        width, height = picked[0]["screen"]

    def to_shot(u, v):  # camera pixels, origin bottom left -> screenshot pixels, origin top left
        cw, ch = picked[0]["camera"]
        return u * width / cw, (ch - v) * height / ch

    def to_camera(x, y):
        cw, ch = picked[0]["camera"]
        return x * cw / width, ch - y * ch / height

    draw = ImageDraw.Draw(image) if image else None
    maps = {}
    for s in picked:
        forward, back = plane_maps(s)
        maps[s["zone"], s["kind"]] = (s, forward, back)
        if s["kind"] == "h":  # measuring plane only, not drawn
            continue
        radius = args.control_radius if s["kind"] == "r" and args.control_radius else s["radius"]
        outline = []
        for i in range(181):
            a = 2 * math.pi * i / 180
            x, y = radius * math.cos(a), radius * math.sin(a)
            if forward[6] * x + forward[7] * y + forward[8] > 0:
                u, v = apply(forward, x, y)
                outline.append(to_shot(u * 1000, v * 1000))
        name = "zone" if s["kind"] == "z" else "control"
        print(f"frame {frame} zone {s['zone']} {name}: radius {radius:.3f} m, centre {s['centre']}")
        if draw and len(outline) > 1:
            draw.line(outline, fill=(255, 0, 0) if s["kind"] == "z" else (0, 255, 255), width=2)
    if image:
        image.save(args.out)
        print(f"wrote {args.out} (red = capture zone, cyan = control)")

    if args.edge:
        edges = [tuple(float(v) for v in e.split(",")) for e in args.edge]
        def radii_of(back):
            out = []
            for x, y in edges:
                u, v = to_camera(x, y)
                out.append(math.hypot(*apply(back, u / 1000.0, v / 1000.0)))  # from that circle's centre
            return out

        # The halo sits on the real goal, so measure in its plane (kind h); pick the zone the pixels are closest to.
        found = [(radii_of(back), zone) for (zone, kind), (_, _, back) in maps.items()
                 if kind == "h" and (args.zone is None or zone == args.zone)]
        if not found:
            raise SystemExit("no halo-plane circle logged in this frame for that zone")
        radii, zone = min(found, key=lambda f: sum(f[0]) / len(f[0]))
        mean = sum(radii) / len(radii)
        spread = max(radii) - min(radii)
        print(f"zone {zone}: edge radius {mean:.3f} m (spread {spread:.3f} m): " + " ".join(f"{r:.2f}" for r in radii))


if __name__ == "__main__":
    main()
