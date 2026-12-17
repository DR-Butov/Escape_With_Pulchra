import sys, numpy as np, lab
rec = lab.read_record(sys.argv[1]); skel = lab.read_skeleton(sys.argv[2]); J = lab.chains(skel)
pos, rot, tails = lab.rest_pose(rec, J)
f = 100
print("root-space up check: head y", rec["pos"]["Base HumanHead"][f], "pelvis", rec["pos"]["Base HumanPelvis"][f], "foot", rec["pos"]["Base HumanLFoot"][f])
for n in ["外套_0_5","外套_1_5","外套_3_5","F_0_1","F_8_1","尾_0_1","尾_10_1","Ctr_L_Hair_01"]:
    d = tails[n][f]-pos[n][f]
    print(n, "head", np.round(pos[n][f],3), "dir", np.round(d/np.linalg.norm(d),2), "len", round(float(np.linalg.norm(d)),3))
