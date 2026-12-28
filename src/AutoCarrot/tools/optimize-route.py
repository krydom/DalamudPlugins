#!/usr/bin/env python3
"""Solve the full closed X/Z tour offline; never imported by the plugin.

Python 3.10+; pip install -r tools/route-requirements.txt
Run from any directory: python tools/optimize-route.py
--check recomputes and compares with the embedded report without changing it.
"""

import argparse
import hashlib
import itertools
import json
import math
from pathlib import Path
import struct

import numpy as np
import scipy
from scipy.optimize import Bounds, LinearConstraint, milp

ROOT = Path(__file__).resolve().parents[1]
DATA = ROOT / "Data/south-horn.carrots.json"
REPORT = ROOT / "Data/south-horn.route.json"
OLD_ORDER = [22, 11, 10, 21, 8, 9, 3, 4, 7, 12, 6, 24, 5, 13, 17, 20, 19, 16, 25, 23, 18, 15, 2, 14, 1]


def float32(value):
    # Match JsonElement.GetSingle / Vector3 in the plugin, then use double costs.
    return struct.unpack("<f", struct.pack("<f", value))[0]


def solve(points):
    ids = sorted(points)
    n = len(ids)
    edges = list(itertools.combinations(range(n), 2))
    costs = np.array([math.dist(points[ids[a]], points[ids[b]]) for a, b in edges])
    # One binary variable per undirected edge; degree two at every vertex.
    rows = [[int(vertex in edge) for edge in edges] for vertex in range(n)]
    lower, upper = [2.0] * n, [2.0] * n
    trace = []
    added_cuts = set()
    for iteration in range(100):
        result = milp(
            costs,
            integrality=np.ones(len(edges)),
            bounds=Bounds(0, 1),
            constraints=LinearConstraint(np.array(rows), lower, upper),
            options={"mip_rel_gap": 0.0, "time_limit": 60.0},
        )
        if not result.success or result.status != 0 or result.mip_gap != 0:
            raise RuntimeError(f"Optimality not established; leaving the report unchanged: {result}")
        adjacency = [[] for _ in ids]
        if np.max(np.abs(result.x - np.round(result.x))) > 1e-6:
            raise RuntimeError("Nonintegral solver output")
        for index in np.flatnonzero(result.x > 0.5):
            a, b = edges[index]
            adjacency[a].append(b)
            adjacency[b].append(a)
        if any(len(neighbors) != 2 for neighbors in adjacency):
            raise RuntimeError("A selected vertex does not have degree two")

        unseen, components = set(range(n)), []
        while unseen:
            component, stack = [], [min(unseen)]
            while stack:
                vertex = stack.pop()
                if vertex not in unseen:
                    continue
                unseen.remove(vertex)
                component.append(vertex)
                stack.extend(adjacency[vertex])
            components.append(component)
        trace.append({
            "iteration": iteration + 1,
            "component_sizes": [len(group) for group in components],
            "objective": float(result.fun),
            "lower_bound": float(result.mip_dual_bound),
            "relative_gap": float(result.mip_gap),
        })
        print(f"Pass {iteration + 1}: {result.fun:.9f}; cycles {[len(g) for g in components]}")
        if len(components) == 1:
            tour, previous, current = [0], -1, 0
            while True:
                following = next(v for v in adjacency[current] if v != previous)
                if following == 0:
                    break
                tour.append(following)
                previous, current = current, following
            if len(tour) != n or len(set(tour)) != n:
                raise RuntimeError("Invalid Hamiltonian cycle")
            order = [ids[i] for i in tour]
            # Canonical orientation: minimum ID first, then lexicographically smaller.
            order = min(order, order[:1] + order[:0:-1])
            return order, trace, result

        # Every Hamiltonian cycle obeys these cuts. Each intermediate model is
        # therefore a relaxation of TSP. When its optimum is one connected tour,
        # its lower bound equals the feasible tour cost (within solver precision).
        for component in components:
            group = frozenset(component)
            if group in added_cuts:
                continue
            added_cuts.add(group)
            rows.append([int(a in group and b in group) for a, b in edges])
            lower.append(-np.inf)
            upper.append(len(group) - 1)
    raise RuntimeError("Subtour elimination did not converge; report unchanged")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    raw = DATA.read_bytes()
    data = json.loads(raw)
    points = {p["id"]: (float32(p["x"]), float32(p["z"])) for p in data["carrots"]}
    if len(points) != 25 or set(points) != set(OLD_ORDER):
        raise RuntimeError("Expected the original 25 candidate IDs")
    if not all(math.isfinite(v) for p in points.values() for v in p):
        raise RuntimeError("Nonfinite point coordinates")
    order, trace, result = solve(points)

    def length(cycle):
        return math.fsum(math.dist(points[a], points[b]) for a, b in zip(cycle, cycle[1:] + cycle[:1]))

    distance, old_distance = length(order), length(OLD_ORDER)
    if abs(distance - result.fun) > 1e-7 or abs(distance - result.mip_dual_bound) > 1e-7:
        raise RuntimeError("Independently summed closed tour and solver bounds disagree")
    report = {
        "schema_version": 1,
        "territory_id": data["territoryId"],
        "source_sha256": hashlib.sha256(raw).hexdigest(),
        "metric": "Euclidean X/Z; coordinates rounded to binary32 as loaded by the plugin; double edge costs",
        "closed_cycle": True,
        "order": order,
        "length": distance,
        "solver": {
            "name": "SciPy milp / bundled HiGHS",
            "scipy_version": scipy.__version__,
            "numpy_version": np.__version__,
            "method": "Undirected binary edge model, degree-two constraints, iterative subtour elimination",
            "status": int(result.status),
            "message": str(result.message),
            "lower_bound": float(result.mip_dual_bound),
            "relative_gap": float(result.mip_gap),
            "scope": "Global optimum for all 25 centers and the closing edge, within floating-point solver tolerances; excludes approach from player, radius-7 arrival shortcuts, live carrot/chest detours, terrain paths, disabled subsets and refresh timing",
            "reference": "https://docs.scipy.org/doc/scipy-1.15.3/reference/generated/scipy.optimize.milp.html",
            "iterations": trace,
        },
        "previous_1_1_4": {"order": OLD_ORDER, "length": old_distance},
        "saved_distance": old_distance - distance,
        "saved_percent": (1 - distance / old_distance) * 100,
    }
    if args.check:
        existing = json.loads(REPORT.read_text(encoding="utf-8"))
        if existing["source_sha256"] != report["source_sha256"] or existing["order"] != order:
            raise RuntimeError("Embedded data/order differs from the newly solved optimum")
        if abs(existing["length"] - distance) > 1e-7 or existing["solver"]["relative_gap"] != 0:
            raise RuntimeError("Embedded length/optimality report differs")
        print("Embedded optimal route verified")
    else:
        REPORT.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"Closed tour: {distance:.9f}; old: {old_distance:.9f}; saved: {old_distance-distance:.9f} ({report['saved_percent']:.6f}%)")
    print(" -> ".join(map(str, order + order[:1])))


if __name__ == "__main__":
    main()
