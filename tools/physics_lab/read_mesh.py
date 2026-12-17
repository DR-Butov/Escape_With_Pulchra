"""Reads pulchra.mesh (PLCH v3) into numpy arrays."""
import struct
import numpy as np


def read(path):
    with open(path, "rb") as f:
        data = f.read()
    o = 0

    def take(fmt):
        nonlocal o
        vals = struct.unpack_from(fmt, data, o)
        o += struct.calcsize(fmt)
        return vals

    def string():
        (n,) = take("<i")
        nonlocal o
        s = data[o:o + n].decode("utf8")
        o += n
        return s

    assert data[:4] == b"PLCH"
    o = 4
    version, nv, nb = take("<iii")
    paths, binds = [], []
    for _ in range(nb):
        paths.append(string())
        binds.append(np.array(take("<16f")).reshape(4, 4))
    (nf,) = take("<i")
    factors = {}
    for _ in range(nf):
        p = string()
        factors[p] = take("<f")[0]
    offsets = {}
    if version >= 5:
        (no,) = take("<i")
        for _ in range(no):
            p = string()
            offsets[p] = take("<3f")
    pos = np.array(take(f"<{nv*3}f")).reshape(nv, 3)
    nrm = np.array(take(f"<{nv*3}f")).reshape(nv, 3)
    uv = np.array(take(f"<{nv*2}f")).reshape(nv, 2)
    idx = np.zeros((nv, 4), int)
    w = np.zeros((nv, 4))
    for i in range(nv):
        vals = take("<4i4f")
        idx[i] = vals[:4]
        w[i] = vals[4:]
    (ns,) = take("<i")
    subs = []
    for _ in range(ns):
        tex = string()
        cut, n = take("<ii")
        tris = np.array(take(f"<{n}i")).reshape(-1, 3)
        subs.append((tex, cut, tris))
    return dict(version=version, paths=paths, binds=binds, factors=factors, offsets=offsets, pos=pos, nrm=nrm, uv=uv, idx=idx, w=w, subs=subs)
