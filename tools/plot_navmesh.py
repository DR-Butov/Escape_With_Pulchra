"""Draws the hideout navmesh dumped by the mod from above, over a plan of the hideout, to check it without the game.

Usage (numpy, matplotlib):
  plot_navmesh.py <navmesh_dump.obj> <hideout.npz> <output.png> [<cut height> [<x0> <x1> <z0> <z1>]]

The plan is the extracted hideout geometry cut at the given height (default 1.0 m, above furniture but below the
ceiling): grey lines are where walls and tall things stand. The navmesh is filled, coloured by height, so surfaces
above the floor stand out. Unity coordinates, x to the right and z up on the image.
"""
import sys

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np
from matplotlib.collections import LineCollection, PolyCollection


def read_obj(path):
    vertices, faces = [], []
    for line in open(path, encoding="utf8"):
        parts = line.split()
        if not parts:
            continue
        if parts[0] == "v":
            vertices.append([float(p) for p in parts[1:4]])
        elif parts[0] == "f":
            faces.append([int(p.split("/")[0]) - 1 for p in parts[1:4]])
    return np.array(vertices), np.array(faces)


def cut(npz_path, height):
    """Segments where the hideout's triangles cross the horizontal plane y = height."""
    data = np.load(npz_path)
    vertices, triangles = data["vertices"], data["triangles"]
    vo, to = data["vertex_offsets"], data["triangle_offsets"]
    segments = []
    for mesh_id, matrix in zip(data["instances"], data["matrices"]):
        local = vertices[vo[mesh_id]:vo[mesh_id + 1]]
        world = local @ matrix[:3, :3].T + matrix[:3, 3]
        tris = world[triangles[to[mesh_id]:to[mesh_id + 1]]]
        above = tris[:, :, 1] > height
        crossing = above.any(1) & ~above.all(1)
        for tri, up in zip(tris[crossing], above[crossing]):
            points = []
            for a, b in ((0, 1), (1, 2), (2, 0)):
                if up[a] != up[b]:
                    t = (height - tri[a, 1]) / (tri[b, 1] - tri[a, 1])
                    points.append(tri[a] + t * (tri[b] - tri[a]))
            if len(points) == 2:
                segments.append([(points[0][0], points[0][2]), (points[1][0], points[1][2])])
    return segments


def main():
    obj, npz, out = sys.argv[1:4]
    height = float(sys.argv[4]) if len(sys.argv) > 4 else 1.0
    vertices, faces = read_obj(obj)
    fig, ax = plt.subplots(figsize=(16, 22), dpi=110)
    ax.add_collection(LineCollection(cut(npz, height), colors="0.35", linewidths=0.5))
    polygons = vertices[faces][:, :, [0, 2]]
    heights = vertices[faces][:, :, 1].mean(1)
    collection = PolyCollection(polygons, array=heights, cmap="viridis", alpha=0.7, edgecolors="none")
    ax.add_collection(collection)
    fig.colorbar(collection, ax=ax, shrink=0.4, label="height, m")
    if len(sys.argv) > 8:
        ax.set_xlim(float(sys.argv[5]), float(sys.argv[6]))
        ax.set_ylim(float(sys.argv[7]), float(sys.argv[8]))
    else:
        ax.set_xlim(vertices[:, 0].min() - 2, vertices[:, 0].max() + 2)
        ax.set_ylim(vertices[:, 2].min() - 2, vertices[:, 2].max() + 2)
    ax.set_aspect("equal")
    ax.grid(True, linewidth=0.3)
    ax.set_xlabel("x, m")
    ax.set_ylabel("z, m")
    fig.savefig(out, bbox_inches="tight")
    print("@@", out, len(faces), "triangles")


if __name__ == "__main__":
    main()
