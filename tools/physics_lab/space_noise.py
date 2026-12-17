import sys, numpy as np, lab
rec = lab.read_record(sys.argv[1])
Rr = lab.quat_to_matrix(rec["root_q"])
for bone in ["Base HumanHead", "Base HumanPelvis", "Base HumanSpine3"]:
    loc = rec["pos"][bone]
    world = rec["root_p"] + np.einsum("fij,fj->fi", Rr, loc)
    for name, x in (("root space", loc), ("world", world)):
        e = x[1:-1] - (x[:-2] + x[2:]) / 2
        n = np.linalg.norm(e, axis=1) * 1000
        print(f"{bone:18s} {name:10s} 2nd-diff mm p50 {np.percentile(n,50):6.2f} p90 {np.percentile(n,90):6.2f} p99 {np.percentile(n,99):6.2f}")
# head relative to pelvis in pelvis frame
rel = np.einsum("fji,fj->fi", rec["rot"]["Base HumanPelvis"], rec["pos"]["Base HumanHead"] - rec["pos"]["Base HumanPelvis"])
e = rel[1:-1] - (rel[:-2] + rel[2:]) / 2
print("head in pelvis frame p50/p90/p99 mm", np.round(np.percentile(np.linalg.norm(e,axis=1)*1000,[50,90,99]),2))
q = rec["root_q"]; ang = np.degrees(2*np.arccos(np.clip(np.abs(np.sum(q[1:]*q[:-1],1)),0,1)))
print("root turn per frame deg p50/p90/p99", np.round(np.percentile(ang,[50,90,99]),2))
