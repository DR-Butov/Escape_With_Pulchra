import sys, numpy as np, lab
from sim_anchor import axis_angle_matrix, log_rotation
rec = lab.read_record(sys.argv[1])
a = "Base HumanPelvis"; tau = 0.12
sp, sR = rec["pos"][a][0].copy(), rec["rot"][a][0].copy()
angs, trans, lagang = [], [], []
for f in range(1, 1500):
    dt = rec["dt"][f]; P, R = rec["pos"][a][f], rec["rot"][a][f]
    blend = 1 - np.exp(-dt / tau)
    nR = sR @ axis_angle_matrix(log_rotation(sR.T @ R) * blend); np_ = sp + (P - sp) * blend
    M = nR.T @ sR
    angs.append(np.degrees(np.linalg.norm(log_rotation(M)))); trans.append(np.linalg.norm(nR.T @ (sp - np_)) * 1000)
    lagang.append(np.degrees(np.linalg.norm(log_rotation(nR.T @ R))))
    sp, sR = np_, nR
print("carry turn deg/frame p50/p99/max", np.round(np.percentile(angs,[50,99,100]),3))
print("carry move mm/frame p50/p99/max", np.round(np.percentile(trans,[50,99,100]),2))
print("smoothed vs real pelvis deg p50/p99/max", np.round(np.percentile(lagang,[50,99,100]),2))
