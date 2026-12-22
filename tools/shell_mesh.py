#!/usr/bin/env python3
"""Collision shell for an indoor scan, on a Mac: every surface becomes a wall of a set thickness.

    python3 tools/shell_mesh.py scene.ply out.ply --voxel 0.06 --radius 0.09 --bounds x0,y0,z0,x1,y1,z1 [--clear track.json]

The same idea as the OpenVDB level set in docs/SCENES.ja.md section 4 (spheres on the points), without vdb_tool: splats are
sampled over their two long axes, the distance to the nearest sample is taken on a grid, and the surface at --radius is meshed.
A wall ends up about 2 x radius thick; at 400 Hz and 150 km/h a drone moves 0.10 m a step, so keep it above that.

Free-standing blobs smaller than --min-size metres are dropped. --clear takes flown paths (a json list of [x, y, z] lists): what
is left within --clear-radius of a flown path is haze, not a wall, and is cut out before meshing. --clear-visits counts cells
visited in a 3x3x3 neighbourhood, summed over the flights, so one flight straight through is enough. Asking for several flights
was tried on UDGP 2026 R3 and left invisible walls where only one or two had flown. The price is that a path tracked slightly
too low cuts the floor it skims: use --close on an upper storey.

--floor takes a json list of six numbers, the height y = c . (1, X, Z, X^2, XZ, Z^2) with X = x/20 and Z = z/20. Bare concrete
trains into haze with no surface to find, so the ground floor is given as this fitted sheet: the shell is cut off at it, and
--floor-out writes the sheet as its own mesh, to be joined on after decimation.

--close x0,z0,x1,z1,y0,y1,area is for an upper storey: inside that rectangle, a hole in what stands between heights y0 and y1
that is smaller than area square metres is a gap in the scan, and is filled level with its rim. A real opening is larger.
"""
import argparse
import json

import numpy as np
from plyfile import PlyData
from scipy import ndimage as nd
from skimage.measure import marching_cubes


def samples(v, voxel, min_opacity, max_sigma):
    op = 1 / (1 + np.exp(-v["opacity"].astype(np.float64)))
    s = np.exp(np.c_[v["scale_0"], v["scale_1"], v["scale_2"]].astype(np.float64))
    keep = (op > min_opacity) & (s.max(1) < max_sigma)
    x = np.c_[v["x"], v["y"], v["z"]].astype(np.float64)[keep]
    s = s[keep]
    q = np.c_[v["rot_0"], v["rot_1"], v["rot_2"], v["rot_3"]].astype(np.float64)[keep]
    q /= np.linalg.norm(q, axis=1, keepdims=True)
    w, a, b, c = q.T
    R = np.stack([1 - 2 * (b * b + c * c), 2 * (a * b - c * w), 2 * (a * c + b * w),
                  2 * (a * b + c * w), 1 - 2 * (a * a + c * c), 2 * (b * c - a * w),
                  2 * (a * c - b * w), 2 * (b * c + a * w), 1 - 2 * (a * a + b * b)], 1).reshape(-1, 3, 3)
    order = np.argsort(-s, axis=1)
    idx = np.arange(len(x))
    ax = [R[idx, :, order[:, k]] * s[idx, order[:, k]][:, None] for k in (0, 1)]
    out = [x]
    # +-1.5 sigma along the two long axes, as densely as the grid needs
    n = np.clip(np.ceil(1.5 * np.sort(s, 1)[:, ::-1][:, :2] / voxel), 0, 12).astype(int)
    for na, nb in np.unique(n, axis=0):
        m = (n[:, 0] == na) & (n[:, 1] == nb)
        for i in range(-na, na + 1):
            for j in range(-nb, nb + 1):
                u, t = (1.5 * i / na if na else 0), (1.5 * j / nb if nb else 0)
                if (i or j) and u * u + t * t <= 2.3:
                    out.append(x[m] + u * ax[0][m] + t * ax[1][m])
    return np.concatenate(out)


def floor_height(c, x, z):
    X, Z = x / 20, z / 20
    return c[0] + c[1] * X + c[2] * Z + c[3] * X * X + c[4] * X * Z + c[5] * Z * Z


def write_mesh(path, V, F):
    with open(path, "wb") as f:
        f.write((f"ply\nformat binary_little_endian 1.0\nelement vertex {len(V)}\nproperty float x\nproperty float y\nproperty float z\n"
                 f"element face {len(F)}\nproperty list uchar int vertex_indices\nend_header\n").encode())
        f.write(V.astype("<f4").tobytes())
        r = np.empty(len(F), np.dtype([("c", "u1"), ("i", "<i4", 3)]))
        r["c"], r["i"] = 3, F
        f.write(r.tobytes())


def floor_mesh(c, lo, hi, step=1.0):
    gx, gz = np.arange(lo[0], hi[0] + step, step), np.arange(lo[2], hi[2] + step, step)
    X, Z = np.meshgrid(gx, gz, indexing="ij")
    V = np.c_[X.ravel(), floor_height(c, X, Z).ravel(), Z.ravel()]
    i = (np.arange(len(gx) - 1)[:, None] * len(gz) + np.arange(len(gz) - 1)).ravel()
    n = len(gz)
    return V, np.r_[np.c_[i, i + 1, i + n], np.c_[i + 1, i + n + 1, i + n]]   # the cross product points up


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("src")
    ap.add_argument("out")
    ap.add_argument("--voxel", type=float, default=0.06)
    ap.add_argument("--radius", type=float, default=0.09)
    ap.add_argument("--bounds", required=True)
    ap.add_argument("--min-opacity", type=float, default=0.35)
    ap.add_argument("--max-sigma", type=float, default=0.6)
    ap.add_argument("--min-hits", type=int, default=2, help="samples a cell needs before it counts")
    ap.add_argument("--min-size", type=float, default=0.5)
    ap.add_argument("--clear")
    ap.add_argument("--clear-radius", type=float, default=0.15)
    ap.add_argument("--clear-visits", type=int, default=3)
    ap.add_argument("--close")
    ap.add_argument("--floor")
    ap.add_argument("--floor-out")
    a = ap.parse_args()

    lo, hi = np.array([float(t) for t in a.bounds.split(",")]).reshape(2, 3)
    pts = samples(PlyData.read(a.src)["vertex"].data, a.voxel, a.min_opacity, a.max_sigma)
    shape = np.ceil((hi - lo) / a.voxel).astype(int)

    def cells(p):
        i = np.floor((p - lo) / a.voxel).astype(int)
        return i[np.all((i >= 0) & (i < shape), axis=1)]

    c = np.ravel_multi_index(cells(pts).T, shape)
    solid = (np.bincount(c, minlength=shape.prod()) >= a.min_hits).reshape(shape)
    print(f"{len(pts):,} samples, grid {shape.tolist()}, {solid.sum():,} cells")

    lab, n = nd.label(solid, np.ones((3, 3, 3)))
    big = np.zeros(n + 1, bool)
    for k, sl in enumerate(nd.find_objects(lab), 1):
        big[k] = max(s.stop - s.start for s in sl) * a.voxel >= a.min_size
    solid = big[lab]
    print(f"{n:,} blobs, {big.sum():,} at least {a.min_size} m long; {solid.sum():,} cells left")
    del lab

    if a.clear:
        count = np.zeros(shape, np.uint8)
        for path in json.load(open(a.clear)):
            i = np.unique(np.ravel_multi_index(cells(np.array(path)).T, shape))
            count.reshape(-1)[i] = np.minimum(count.reshape(-1)[i].astype(int) + 1, 250)
        dense = nd.uniform_filter(count.astype(np.float32), 3) * 27 >= a.clear_visits
        near = nd.distance_transform_edt(~dense) * a.voxel < a.clear_radius
        print(f"cells cut from the flown paths: {(solid & near).sum():,} of {near.sum():,}")
        solid &= ~near

    if a.close:
        x0, z0, x1, z1, y0, y1, area = [float(t) for t in a.close.split(",")]
        i0, k0, i1, k1 = [int(round((t - o) / a.voxel)) for t, o in zip((x0, z0, x1, z1), (lo[0], lo[2]) * 2)]
        j0, j1 = [int(round((t - lo[1]) / a.voxel)) for t in (y0, y1)]
        band = solid[i0:i1, j0:j1, k0:k1]          # a view: filling it fills solid
        col = band.any(1)
        top = band.shape[1] - 1 - band[:, ::-1].argmax(1)
        lab, n = nd.label(~col)
        size = np.bincount(lab.ravel(), minlength=n + 1) * a.voxel ** 2
        filled = 0
        for m, sl in enumerate(nd.find_objects(lab), 1):
            if size[m] >= area or any(s.start == 0 or s.stop == w for s, w in zip(sl, col.shape)):
                continue
            box = tuple(slice(max(s.start - 4, 0), s.stop + 4) for s in sl)
            hole = lab[box] == m
            rim = nd.binary_dilation(hole, np.ones((3, 3)), 3) & col[box]
            i, k = np.nonzero(hole)
            band[box[0].start + i, int(np.median(top[box][rim])), box[1].start + k] = True
            filled += size[m]
        print(f"closed {filled:.1f} m2 of gaps; left open: {', '.join('%.1f' % t for t in sorted(size[1:][size[1:] >= area]))} m2")

    if a.floor:
        coef = json.load(open(a.floor))
        g = [lo[k] + (np.arange(shape[k]) + 0.5) * a.voxel for k in range(3)]
        top = floor_height(coef, g[0][:, None], g[2][None, :]) + a.radius
        solid &= g[1][None, :, None] > top[:, None, :]
        if a.floor_out:
            write_mesh(a.floor_out, *floor_mesh(coef, lo, hi))

    dist = nd.distance_transform_edt(~solid).astype(np.float32) * a.voxel
    V, F, _, _ = marching_cubes(dist, a.radius)
    V = (V + 0.5) * a.voxel + lo
    # Unity draws and collides on the side a clockwise triangle faces; the converted frame is left-handed. The normals must
    # point away from the solid, which is where the distance grows.
    t = V[F]
    nrm = np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0])
    g = np.clip(np.round((t.mean(1) + nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-9) * a.voxel - lo) / a.voxel - .5).astype(int), 0, shape - 1)
    out = np.mean(dist[tuple(g.T)] > a.radius)
    if out < 0.5:
        F = F[:, ::-1]
    print(f"{len(V):,} vertices, {len(F):,} triangles; {max(out, 1 - out):.3f} of the cross products point into the room")
    write_mesh(a.out, V, F)


if __name__ == "__main__":
    main()
