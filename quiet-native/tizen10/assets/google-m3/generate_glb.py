#!/usr/bin/env python3
"""Generate a lightweight, valid binary glTF 2.0 (.glb) 3D PBR sculpture for Tizen.NUI.Scene3D.

Contains:
- Outer smooth metallic-glass torus ring (Material 3 sapphire/cobalt PBR)
- Inner faceted crystal prism octahedron (iridescent violet-cyan PBR)
- Built-in looping 360-degree dual-axis quaternion rotation animation
"""
import json
import math
import struct
from pathlib import Path


def make_torus(major_r=0.72, minor_r=0.14, seg_u=44, seg_v=20):
    positions, normals, indices = [], [], []
    for i in range(seg_u + 1):
        u = (i / seg_u) * 2.0 * math.pi
        cu, su = math.cos(u), math.sin(u)
        for j in range(seg_v + 1):
            v = (j / seg_v) * 2.0 * math.pi
            cv, sv = math.cos(v), math.sin(v)
            r = major_r + minor_r * cv
            x = r * cu
            y = minor_r * sv
            z = r * su
            nx = cv * cu
            ny = sv
            nz = cv * su
            positions.extend((x, y, z))
            normals.extend((nx, ny, nz))
    stride = seg_v + 1
    for i in range(seg_u):
        for j in range(seg_v):
            a = i * stride + j
            b = (i + 1) * stride + j
            c = (i + 1) * stride + (j + 1)
            d = i * stride + (j + 1)
            indices.extend((a, b, d, b, c, d))
    return positions, normals, indices


def make_octahedron(scale=0.40):
    verts = [
        (0.0, scale, 0.0),
        (scale, 0.0, 0.0),
        (0.0, 0.0, scale),
        (-scale, 0.0, 0.0),
        (0.0, 0.0, -scale),
        (0.0, -scale, 0.0),
    ]
    faces = [
        (0, 2, 1), (0, 3, 2), (0, 4, 3), (0, 1, 4),
        (5, 1, 2), (5, 2, 3), (5, 3, 4), (5, 4, 1),
    ]
    positions, normals, indices = [], [], []
    for fi, (a, b, c) in enumerate(faces):
        va, vb, vc = verts[a], verts[b], verts[c]
        ux, uy, uz = vb[0] - va[0], vb[1] - va[1], vb[2] - va[2]
        vx, vy, vz = vc[0] - va[0], vc[1] - va[1], vc[2] - va[2]
        nx, ny, nz = uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx
        ln = math.sqrt(nx * nx + ny * ny + nz * nz) or 1.0
        nx, ny, nz = nx / ln, ny / ln, nz / ln
        base = fi * 3
        for p in (va, vb, vc):
            positions.extend(p)
            normals.extend((nx, ny, nz))
        indices.extend((base, base + 1, base + 2))
    return positions, normals, indices


def quat_from_euler(rx, ry, rz):
    cx, sx = math.cos(rx / 2), math.sin(rx / 2)
    cy, sy = math.cos(ry / 2), math.sin(ry / 2)
    cz, sz = math.cos(rz / 2), math.sin(rz / 2)
    x = sx * cy * cz - cx * sy * sz
    y = cx * sy * cz + sx * cy * sz
    z = cx * cy * sz - sx * sy * cz
    w = cx * cy * cz + sx * sy * sz
    return (x, y, z, w)


def bounds3(arr):
    xs, ys, zs = arr[0::3], arr[1::3], arr[2::3]
    return [min(xs), min(ys), min(zs)], [max(xs), max(ys), max(zs)]


def build_glb(out_path: Path):
    buf = bytearray()
    buffer_views = []
    accessors = []

    def add_view(raw_bytes, target=None):
        while len(buf) % 4 != 0:
            buf.append(0)
        offset = len(buf)
        buf.extend(raw_bytes)
        bv = {"buffer": 0, "byteOffset": offset, "byteLength": len(raw_bytes)}
        if target is not None:
            bv["target"] = target
        idx = len(buffer_views)
        buffer_views.append(bv)
        return idx

    def add_mesh_buffers(positions, normals, indices):
        pos_b = struct.pack(f"<{len(positions)}f", *positions)
        nrm_b = struct.pack(f"<{len(normals)}f", *normals)
        idx_b = struct.pack(f"<{len(indices)}H", *indices)
        bv_p = add_view(pos_b, 34962)
        bv_n = add_view(nrm_b, 34962)
        bv_i = add_view(idx_b, 34963)
        pmin, pmax = bounds3(positions)
        acc_p = len(accessors)
        accessors.append({"bufferView": bv_p, "componentType": 5126, "count": len(positions) // 3, "type": "VEC3", "min": pmin, "max": pmax})
        acc_n = len(accessors)
        accessors.append({"bufferView": bv_n, "componentType": 5126, "count": len(normals) // 3, "type": "VEC3"})
        acc_i = len(accessors)
        accessors.append({"bufferView": bv_i, "componentType": 5123, "count": len(indices), "type": "SCALAR"})
        return acc_p, acc_n, acc_i

    t_pos, t_nrm, t_idx = make_torus()
    o_pos, o_nrm, o_idx = make_octahedron()
    tp, tn, ti = add_mesh_buffers(t_pos, t_nrm, t_idx)
    op, on, oi = add_mesh_buffers(o_pos, o_nrm, o_idx)

    # Smooth 12-second 360-degree dual-axis rotation keyframes (25 frames)
    steps = 24
    duration = 12.0
    times = [i * (duration / steps) for i in range(steps + 1)]
    torus_quats = []
    prism_quats = []
    for i in range(steps + 1):
        a = (i / steps) * 2.0 * math.pi
        torus_quats.extend(quat_from_euler(0.45 + 0.18 * math.sin(a), a, 0.28 * math.cos(a)))
        prism_quats.extend(quat_from_euler(-0.35 + 0.25 * math.cos(a), -a * 2.0, 0.22 * math.sin(a)))

    bv_time = add_view(struct.pack(f"<{len(times)}f", *times))
    acc_time = len(accessors)
    accessors.append({"bufferView": bv_time, "componentType": 5126, "count": len(times), "type": "SCALAR", "min": [0.0], "max": [duration]})

    bv_tq = add_view(struct.pack(f"<{len(torus_quats)}f", *torus_quats))
    acc_tq = len(accessors)
    accessors.append({"bufferView": bv_tq, "componentType": 5126, "count": len(times), "type": "VEC4"})

    bv_pq = add_view(struct.pack(f"<{len(prism_quats)}f", *prism_quats))
    acc_pq = len(accessors)
    accessors.append({"bufferView": bv_pq, "componentType": 5126, "count": len(times), "type": "VEC4"})

    while len(buf) % 4 != 0:
        buf.append(0)

    gltf = {
        "asset": {"version": "2.0", "generator": "Better-Tizen Material 3 Expressive Prism Generator"},
        "scene": 0,
        "scenes": [{"nodes": [0, 1]}],
        "nodes": [
            {"name": "GlassTorus", "mesh": 0, "rotation": list(quat_from_euler(0.45, 0.0, 0.28))},
            {"name": "CrystalPrism", "mesh": 1, "rotation": list(quat_from_euler(-0.35, 0.0, 0.22))},
        ],
        "materials": [
            {
                "name": "SapphireGlass",
                "pbrMetallicRoughness": {
                    "baseColorFactor": [0.38, 0.62, 0.99, 0.86],
                    "metallicFactor": 0.72,
                    "roughnessFactor": 0.16,
                },
                "emissiveFactor": [0.08, 0.16, 0.34],
                "alphaMode": "BLEND",
            },
            {
                "name": "IridescentPrism",
                "pbrMetallicRoughness": {
                    "baseColorFactor": [0.70, 0.56, 0.99, 0.94],
                    "metallicFactor": 0.85,
                    "roughnessFactor": 0.12,
                },
                "emissiveFactor": [0.14, 0.10, 0.28],
                "alphaMode": "BLEND",
            },
        ],
        "meshes": [
            {"name": "TorusMesh", "primitives": [{"attributes": {"POSITION": tp, "NORMAL": tn}, "indices": ti, "material": 0}]},
            {"name": "PrismMesh", "primitives": [{"attributes": {"POSITION": op, "NORMAL": on}, "indices": oi, "material": 1}]},
        ],
        "animations": [
            {
                "name": "Orbit",
                "channels": [
                    {"sampler": 0, "target": {"node": 0, "path": "rotation"}},
                    {"sampler": 1, "target": {"node": 1, "path": "rotation"}},
                ],
                "samplers": [
                    {"input": acc_time, "interpolation": "LINEAR", "output": acc_tq},
                    {"input": acc_time, "interpolation": "LINEAR", "output": acc_pq},
                ],
            }
        ],
        "accessors": accessors,
        "bufferViews": buffer_views,
        "buffers": [{"byteLength": len(buf)}],
    }

    json_bytes = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
    while len(json_bytes) % 4 != 0:
        json_bytes += b" "

    total_len = 12 + 8 + len(json_bytes) + 8 + len(buf)
    header = struct.pack("<III", 0x46546C67, 2, total_len)
    chunk0 = struct.pack("<II", len(json_bytes), 0x4E4F534A) + json_bytes
    chunk1 = struct.pack("<II", len(buf), 0x004E4942) + bytes(buf)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_bytes(header + chunk0 + chunk1)
    print(f"Generated valid glTF 2.0 GLB: {out_path} ({out_path.stat().st_size} B)")


if __name__ == "__main__":
    build_glb(Path(__file__).resolve().parent / "models" / "m3-prism.glb")
