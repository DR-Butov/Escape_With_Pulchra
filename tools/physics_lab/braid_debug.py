import sys, numpy as np, lab
from sim_v4 import Swing, SWING
rec = lab.read_record(sys.argv[1]); skel = lab.read_skeleton(sys.argv[2]); J = lab.chains(skel)
caps = lab.capsules(rec) + lab.capsules(rec, [("backpack", lab.B + "Spine2", (-0.0513, -0.1640, 0.0044), lab.B + "Spine3", (-0.1526, -0.1717, -0.0018), 0.15)])
sw = Swing(rec, skel, J, "Braid", SWING["Braid"], caps)
_, _, rest_tails = lab.rest_pose(rec, J)
f = 300
shape, base = sw.shape(f)
PA, RA = rec["pos"][sw.anchor][f], rec["rot"][sw.anchor][f]
root = PA + shape @ RA.T
for i, j in enumerate(sw.chain):
    rt = rest_tails[j["name"]][f]
    d = {nm: round(float(r + 0.03 - lab.segment_distance(root[i][None], ca[f][None], cb[f][None])[0]) * 1000) for nm, ca, cb, r in caps if nm in ("chest","waist","hips","backpack")}
    print(j["name"], "blend", round(float(sw.blend[i]),2), "shape", np.round(root[i],3), "head-rest", np.round(rt,3), "depth mm", d)
print("anchor rest-check: Spine3 in game", np.round(PA,3))
