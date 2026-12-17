"""Where glasses sit on her head, shared by the eyewear scene's builder and reader (numpy only).

The game parents the glasses model to the head bone with no offset and this rotation (PlayerBody.SlotView.
CreateAndParent). A fit is the model's local transform under the head bone instead, kept in a text file the mod reads:
    EWFIT 1
    position x y z
    rotation x y z w
    scale x y z
"""
import numpy as np

MIRROR = np.diag([-1.0, 1.0, 1.0, 1.0])  # Blender is the game's space with x mirrored


def quat_matrix(x, y, z, w):
    return np.array([
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def matrix_quat(r):
    """Unit quaternion (x, y, z, w) of a rotation matrix."""
    t = np.trace(r)
    if t > 0:
        s = 2 * np.sqrt(t + 1)
        q = [(r[2, 1] - r[1, 2]) / s, (r[0, 2] - r[2, 0]) / s, (r[1, 0] - r[0, 1]) / s, s / 4]
    elif r[0, 0] > r[1, 1] and r[0, 0] > r[2, 2]:
        s = 2 * np.sqrt(1 + r[0, 0] - r[1, 1] - r[2, 2])
        q = [s / 4, (r[0, 1] + r[1, 0]) / s, (r[0, 2] + r[2, 0]) / s, (r[2, 1] - r[1, 2]) / s]
    elif r[1, 1] > r[2, 2]:
        s = 2 * np.sqrt(1 + r[1, 1] - r[0, 0] - r[2, 2])
        q = [(r[0, 1] + r[1, 0]) / s, s / 4, (r[1, 2] + r[2, 1]) / s, (r[0, 2] - r[2, 0]) / s]
    else:
        s = 2 * np.sqrt(1 + r[2, 2] - r[0, 0] - r[1, 1])
        q = [(r[0, 2] + r[2, 0]) / s, (r[1, 2] + r[2, 1]) / s, s / 4, (r[1, 0] - r[0, 1]) / s]
    q = np.array(q)
    return q / np.linalg.norm(q)


def compose(position, rotation, scale):
    m = np.eye(4)
    m[:3, :3] = quat_matrix(*rotation) * np.asarray(scale, float)
    m[:3, 3] = position
    return m


def decompose(m):
    scale = np.linalg.norm(m[:3, :3], axis=0)
    r = m[:3, :3] / scale
    if np.linalg.det(r) < 0:
        raise ValueError("the glasses were mirrored: a mirrored model cannot be shown")
    if np.abs(r.T @ r - np.eye(3)).max() > 1e-3:
        raise ValueError("the glasses were sheared (scaled along a turned axis): scale them only along their own axes")
    return m[:3, 3].copy(), matrix_quat(r), scale


GAME = compose([0, 0, 0], [0.5, -0.5, -0.5, -0.5], [1, 1, 1])


def head_rest(bones, binds):
    heads = [i for i, b in enumerate(bones) if b.split("/")[-1] == "Base HumanHead"]
    if len(heads) != 1:
        raise SystemExit(f"{len(heads)} head bones in the model")
    return np.linalg.inv(np.array(binds[heads[0]]))


def to_blender(game):
    return MIRROR @ game @ MIRROR


def from_blender(blender):
    return MIRROR @ blender @ MIRROR


def read(path):
    with open(path, encoding="utf8") as f:
        lines = [line.split() for line in f if line.strip()]
    if lines[0] != ["EWFIT", "1"]:
        raise SystemExit(f"{path} is not an eyewear fit file of version 1")
    values = {line[0]: [float(v) for v in line[1:]] for line in lines[1:]}
    return compose(values["position"], values["rotation"], values["scale"])


def write(path, local):
    position, rotation, scale = decompose(local)
    with open(path, "w", encoding="utf8", newline="\n") as f:
        f.write("EWFIT 1\n")
        f.write("position " + " ".join(f"{v:.6f}" for v in position) + "\n")
        f.write("rotation " + " ".join(f"{v:.7f}" for v in rotation) + "\n")
        f.write("scale " + " ".join(f"{v:.6f}" for v in scale) + "\n")


def difference(a, b):
    """How far local transform a is from b: millimetres moved at the far end of the glasses (~10 cm)."""
    corners = np.array([[x, y, z, 1] for x in (-0.1, 0.1) for y in (-0.1, 0.1) for z in (-0.1, 0.1)])
    return float(np.linalg.norm((corners @ a.T - corners @ b.T)[:, :3], axis=1).max() * 1000)
