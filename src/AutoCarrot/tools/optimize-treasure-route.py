#!/usr/bin/env python3
"""Solve all South Horn bronze/silver centers offline (same exact MILP as carrots)."""
import argparse
import hashlib
import importlib.util
import json
import math
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("carrot_tsp", ROOT / "tools/optimize-route.py")
tsp = importlib.util.module_from_spec(spec)
spec.loader.exec_module(tsp)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    raw = (ROOT / "Data/south-horn.treasures.json").read_bytes()
    data = json.loads(raw)
    rows = data["treasures"]
    assert data["territoryId"] == 1252 and len(rows) == 68
    assert sum(p["sgbId"] == 1597 for p in rows) == 8
    assert sum(p["sgbId"] == 1596 for p in rows) == 60
    points = {p["id"]: (tsp.float32(p["x"]), tsp.float32(p["z"])) for p in rows}
    assert len(points) == len(rows) and all(math.isfinite(v) for p in points.values() for v in p)
    order, trace, result = tsp.solve(points)
    length = math.fsum(math.dist(points[a], points[b]) for a, b in zip(order, order[1:] + order[:1]))
    assert abs(length - result.fun) < 1e-7 and abs(length - result.mip_dual_bound) < 1e-7
    report = {
        "schema_version": 1, "territory_id": 1252,
        "source_sha256": hashlib.sha256(raw).hexdigest(),
        "source_revision": "OhKannaDuh/BOCCHI@5f3d33a5d72cb5dee373d10dcc3a74f600fdac74",
        "metric": "Euclidean X/Z, binary32 coordinates, double edge costs",
        "closed_cycle": True, "order": order, "length": length,
        "solver": {
            "name": "SciPy milp / bundled HiGHS", "scipy_version": tsp.scipy.__version__,
            "numpy_version": tsp.np.__version__, "status": int(result.status),
            "lower_bound": float(result.mip_dual_bound), "relative_gap": float(result.mip_gap),
            "method": "Binary undirected edges, degree-two constraints, iterative subtour elimination",
            "scope": "All 68 centers including closing edge, within floating-point solver tolerances. Runtime breaks the best cycle edge and direction for player entry, visits each center once, then Demi Returns; this derived open traversal and live chest detours are not separately certified optimal.",
            "iterations": trace,
        },
    }
    output = ROOT / "Data/south-horn.treasure-route.json"
    if args.check:
        old = json.loads(output.read_text())
        assert old["source_sha256"] == report["source_sha256"] and old["order"] == order
        assert abs(old["length"] - length) < 1e-7 and old["solver"]["relative_gap"] == 0
    else:
        output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"Verified optimal closed tour: {length:.9f}, {len(order)} centers")


if __name__ == "__main__":
    main()
