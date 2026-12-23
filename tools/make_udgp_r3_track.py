#!/usr/bin/env python3
"""Build the VelociDrone course for UDGP 2026 R3, a two-storey former factory whose gates are LED tubes on pillars and drums.

Every gate is the invisible DefaultSquare (see make_r7_track.py for its measurements), stretched from the light out to the
next thing the pilot cannot fly through, and from the floor to the ceiling of that storey. The flag-pole prefab R7 uses is
16 m tall and would reach through both floors. The start is the gap between the two yellow lights. The magenta light on the
upper floor is circled, so it gets a plate on three sides. One more square fills the edge where the high bay opens into 2F.

There are two ways down, and the game's gate order has no branches. Most laps rounded the blue light by the 2F office and
dropped back through the high bay; Saqoosha dived through the well in the floor (x 3.6-8, z -5.7 to -3.5), four times in
the Grand Final. So neither way has a gate of its own: the last 2F gate stands at x = 2, which both lines cross, past the two
other wells, and both come together again at the first green light.

Positions were read off the scan's own coloured splats (page frame: x east, y up, z south, 1F floor at y = -0.1).

    python3 tools/make_udgp_r3_track.py <out.track.json> [--check <heats dir>]

--check flies every tracked lap of the day (ghostline's <heat>/race.json) through the gates and prints how many fire them all
in order, and for each gate how many of the laps that reached it missed it.
"""
import glob
import json
import math
import sys

import numpy as np

import make_r7_track as r7

NAME = "VDGS+UDGP+2026+R3"
r7.OFFSET[:] = [0.0, 0.5, 0.0]   # placement of the scan in the game: its 1F floor runs from -0.05 to -0.37, all of it above the game's ground
F1, C1 = -0.1, 4.4               # 1F floor and the underside of the beams
F2, C2 = 5.0, 9.5                # 2F floor and as high as anyone flies there

# name, one edge of the plate (x, z), the other edge, the direction flown through it (x, z), floor, ceiling.
GATES = [
    ("start, yellow pair", (-12.60, 9.10), (-13.60, 12.50), (-1, 0), F1, C1),
    ("blue, NW pillar", (-13.50, -7.76), (-18.0, -12.2), (1, -1), F1, C1),
    ("blue, north row", (-5.41, -7.68), (-5.41, -14.0), (1, 0), F1, C1),
    ("purple, north row", (3.56, -7.53), (3.56, -4.10), (1, 0), F1, C1),
    ("drum", (8.70, -7.60), (8.70, -14.0), (1, 0), F1, C1),
    ("up into 2F", (12.80, -14.80), (12.80, -4.00), (-1, 0), F2, C2),
    ("magenta, west", (12.45, -10.25), (8.45, -10.25), (0, -1), F2, C2),
    ("magenta, north", (12.45, -10.25), (12.45, -14.50), (1, 0), F2, C2),
    ("magenta, east", (12.45, -10.25), (16.45, -10.25), (0, 1), F2, C2),
    ("purple, 2F west", (-13.80, -5.75), (-18.6, -5.75), (0, 1), F2, C2),
    ("2F, before the well", (2.0, -3.40), (2.0, 4.0), (1, 0), F2, C2),
    ("green, first", (-1.08, -0.51), (-5.40, -0.51), (0, 1), F1, C1),
    ("green, second", (-0.95, 5.76), (3.45, 5.76), (0, 1), F1, C1),
]
# The drones leave east, away from the start gate, and turn back round this pillar. Flown once, before the first lap.
FIRST = ("first lap only", (3.43, 12.75), (10.0, 12.75), (0, -1), F1, C1)
PAD, PAD_AIM = (0.2, -0.05, 17.0), (0.93, -0.37)   # where the drones stood, and square to their row


def build():
    gates = []
    for n, (_, a, b, d, lo, hi) in enumerate([FIRST] + GATES):
        a, b = np.array(a, float), np.array(b, float)
        along = b - a
        across = np.array([-along[1], along[0]])
        if across @ np.array(d, float) < 0:
            across = -across
        c = (a + b) / 2
        sy = np.linalg.norm(along) / r7.SQUARE_W
        sz = (hi - lo) / (r7.SQUARE_TOP - r7.SQUARE_BOTTOM)
        tr = r7.trans(r7.to_unity(c[0], lo, c[1]), r7.rot_for([across[0], 0, -across[1]]),
                      [100, int(round(sy * 100)), int(round(sz * 100))])
        gates.append(r7.gate(r7.SQUARE, tr, n, start=n == 1, finish=n == 1, lap1only=n == 0))
    ang = math.atan2(PAD_AIM[0], -PAD_AIM[1]) / 2
    rot = [int(round(math.cos(ang) * 1000)), 0, int(round(math.sin(ang) * 1000)), 0]
    return gates, {"prefab": r7.GRID, "trans": r7.trans(r7.to_unity(*PAD), rot, [100, 100, 100])}


def flights(folder):
    """Unbroken stretches of tracked positions, gaps up to half a second bridged by a straight line."""
    for f in sorted(glob.glob(folder + "/*/race.json")):
        race = json.load(open(f))
        for p in race["pilots"]:
            rows = [(i, q) for i, q in enumerate(p["pos"]) if q]
            if not rows:
                continue
            t = np.array([r[0] for r in rows])
            q = np.array([r[1] for r in rows], float)
            for s in np.split(np.arange(len(t)), np.flatnonzero(np.diff(t) > race["fps"] / 2) + 1):
                if len(s) > 60:
                    yield p["name"], np.array([r7.to_unity(*v) for v in q[s]])


def fired(pts, g, slack=0.0):
    """Every point where a flight goes through a gate's plate, as (index along the flight, place). r7.crossings for a whole
    flight at once; slack widens the plate on both sides, in metres."""
    t = g["trans"]
    s = np.array(t["scale"], float) / 100
    q = (pts - np.array(t["pos"], float) / 100) @ r7.matrix_from_quat(t["rot"])
    a, b = q[:-1], q[1:]
    i = np.flatnonzero((a[:, 0] > 0) & (b[:, 0] <= 0))   # squares only count along local -X
    f = a[i, 0] / (a[i, 0] - b[i, 0])
    p = a[i] + (b[i] - a[i]) * f[:, None]
    ok = (np.abs(p[:, 1]) <= r7.SQUARE_W / 2 * s[1] + slack) & (p[:, 2] >= r7.SQUARE_BOTTOM * s[2]) & (p[:, 2] <= r7.SQUARE_TOP * s[2])
    return [(k + u, pts[k] + (pts[k + 1] - pts[k]) * u) for k, u in zip(i[ok], f[ok])]


def check(gates, folder):
    """Cut each flight where it fires the start gate; between two starts, every gate should fire, in order."""
    first, gates = gates[0], gates[1:]
    launched = turned = 0
    done = total = 0
    missed = np.zeros(len(gates), int)
    where = [[] for _ in gates]
    for _, pts in flights(folder):
        pad = np.flatnonzero(np.hypot(*(pts - r7.to_unity(*PAD))[:, [0, 2]].T) < 2.2)
        go = [at for at, _ in fired(pts, gates[0]) if len(pad) and pad[0] < at < pad[0] + 900]
        if go:
            launched += 1
            turned += any(pad[0] < at < go[0] for at, _ in fired(pts, first))
        hits = [(at, g["gate"] - 1, p) for g in gates for at, p in fired(pts, g)]
        hits.sort(key=lambda h: h[0])
        starts = [k for k, h in enumerate(hits) if h[1] == 0]
        for a, b in zip(starts, starts[1:]):
            if not 12 < (hits[b][0] - hits[a][0]) / 30 < 40:   # a crash or a skipped start, not a lap
                continue
            total += 1
            nxt = 1
            for _, n, p in hits[a + 1:b]:
                if nxt < len(gates) and n == nxt:
                    where[n].append(p)
                    nxt += 1
            if nxt == len(gates):
                done += 1
            else:
                missed[nxt] += 1
    print(f"{turned} of {launched} launches go through the first-lap gate before the start gate")
    print(f"{done} of {total} laps fire all {len(gates)} gates in order")
    for g, m, w, spec in zip(gates, missed, where, GATES):
        if not w:
            continue
        edge = r7.to_unity(spec[1][0], 0, spec[1][1])
        d = np.hypot(*(np.array(w) - edge)[:, [0, 2]].T)
        y = np.array(w)[:, 1] - r7.OFFSET[1]
        print(f"  {g['gate']:2d} {spec[0]:20s} missed first {m:3d}  from the light p2 {np.percentile(d, 2):.2f} p50 {np.median(d):.2f} "
              f"p98 {np.percentile(d, 98):.2f} of {np.hypot(*np.subtract(spec[1], spec[2])):.2f} m   height {np.percentile(y, 2):.1f}-{np.percentile(y, 98):.1f}")
    return done, total


if __name__ == "__main__":
    gates, grid = build()
    if "--check" in sys.argv:
        check(gates, sys.argv[sys.argv.index("--check") + 1])
    value = json.dumps({"gates": gates, "barriers": [grid]}, separators=(",", ":"))
    json.dump({"name": NAME, "scene_id": r7.SCENE_ID, "type": 0, "value": value}, open(sys.argv[1], "w"), indent=2)
    print(f"{len(gates)} gates -> {sys.argv[1]}, placement position {r7.OFFSET.tolist()}")
