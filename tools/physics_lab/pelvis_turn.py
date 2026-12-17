import sys, numpy as np, lab
rec = lab.read_record(sys.argv[1])
for b in ["Base HumanPelvis","Base HumanHead","Base HumanSpine3"]:
    R = rec["rot"][b]
    rel = np.einsum("fji,fjk->fik", R[:-1], R[1:])
    ang = np.degrees(np.arccos(np.clip((np.trace(rel, axis1=1, axis2=2)-1)/2, -1, 1)))
    det = np.linalg.det(R)
    print(b, "turn/frame deg p50/p90/p99/max", np.round(np.percentile(ang,[50,90,99,100]),2), "det range", det.min().round(3), det.max().round(3))
    print("   pos step mm p50/p99", np.round(np.percentile(np.linalg.norm(np.diff(rec['pos'][b],axis=0),axis=1)*1000,[50,99]),1))
