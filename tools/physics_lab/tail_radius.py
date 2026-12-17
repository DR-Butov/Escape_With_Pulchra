import sys, numpy as np, lab
from read_mesh import read
m = read(sys.argv[1]); skel = lab.read_skeleton(sys.argv[1]); J = [j for j in lab.chains(skel) if j["group"] == "Tail"]
names = [p.split("/")[-1] for p in m["paths"]]
dom = np.array(names)[m["idx"][np.arange(len(m["pos"])), m["w"].argmax(1)]]
W = skel["world"]
out = []
for j in J:
    head = W[j["name"]][:3, 3]; tail = (W[j["name"]] @ np.append(j["tail"], 1))[:3]
    s = dom == j["name"]
    if not s.any(): out.append(None); continue
    d = lab.segment_distance(m["pos"][s], head[None], tail[None])
    out.append((s.sum(), np.percentile(d, 50), np.percentile(d, 80)))
for j, o in zip(J, out):
    print(j["name"], o if o is None else f"n={o[0]} r50={o[1]*1000:.0f} r80={o[2]*1000:.0f} mm")
