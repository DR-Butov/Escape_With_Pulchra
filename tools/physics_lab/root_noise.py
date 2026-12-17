import sys, numpy as np, lab
rec = lab.read_record(sys.argv[1])
p, dt = rec["root_p"], rec["dt"]
v = np.diff(p, axis=0) / dt[1:, None]
a = np.diff(v, axis=0) / dt[2:, None]
sp = np.linalg.norm(v, axis=1)
print("speed p50/p95", np.percentile(sp, [50, 95]))
an = np.linalg.norm(a, axis=1)
print("raw accel m/s2 p50/p90/p99", np.round(np.percentile(an, [50, 90, 99]), 1))
print("first 30 frames step lengths mm:", np.round(np.linalg.norm(np.diff(p[1000:1031],axis=0),axis=1)*1000,1))
print("dt ms:", np.round(dt[1001:1031]*1000,1))
# vertical component
print("vertical speed p50/p95", np.percentile(np.abs(v[:,1]),[50,95]))
