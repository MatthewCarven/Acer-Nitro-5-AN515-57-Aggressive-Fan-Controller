"""Summarise a clock-compare run: per phase, work done and clocks, early (turbo) vs sustained."""
import csv
import json
import pathlib
import statistics
import sys

BASE_MHZ = 2496
data = pathlib.Path(sys.argv[1])
rows = list(csv.DictReader(open(data / "samples.csv", encoding="utf-8-sig")))
phases = ["A1-auto", "B-fanctl", "A2-auto"]
WINDOWS = [("0-20 s", 0, 20), ("20-60 s", 20, 60), ("all 60 s", 0, 60)]

def mean(xs):
    return statistics.fmean(xs) if xs else float("nan")

summary = {}
print(f"{'phase':<9} {'window':<9} {'work/s (M)':>10} {'perf %':>7} {'eff MHz':>8} {'CPU C':>6} {'CPU rpm':>8} {'GPU rpm':>8} {'n':>3}")
for phase in phases:
    bench = json.load(open(data / f"bench-{phase}.json", encoding="utf-8"))
    t0, per_s = bench["t0"], bench["per_second"]
    samples = [r for r in rows if r["phase"] == phase]
    summary[phase] = {}
    for name, lo, hi in WINDOWS:
        # A counter sample at time t covers the second before it.
        win = [r for r in samples if t0 + lo + 1 <= float(r["unix"]) <= t0 + hi]
        work = mean(per_s[lo:hi]) / 1e6
        perf = mean([float(r["perf"]) for r in win])
        row = {
            "work_m": work,
            "perf": perf,
            "mhz": perf / 100 * BASE_MHZ,
            "cpu_t": mean([float(r["cpu_t"]) for r in win]),
            "cpu_rpm": mean([float(r["cpu_rpm"]) for r in win]),
            "gpu_rpm": mean([float(r["gpu_rpm"]) for r in win]),
            "n": len(win),
        }
        summary[phase][name] = row
        print(f"{phase:<9} {name:<9} {row['work_m']:>10.1f} {row['perf']:>7.1f} {row['mhz']:>8.0f} "
              f"{row['cpu_t']:>6.1f} {row['cpu_rpm']:>8.0f} {row['gpu_rpm']:>8.0f} {row['n']:>3}")

print()
for name, _, _ in WINDOWS:
    a = mean([summary["A1-auto"][name]["work_m"], summary["A2-auto"][name]["work_m"]])
    b = summary["B-fanctl"][name]["work_m"]
    drift = summary["A2-auto"][name]["work_m"] / summary["A1-auto"][name]["work_m"] - 1
    print(f"{name:<9} fanctl vs mean of the auto runs: {b / a - 1:+.1%} work   (auto run 2 vs run 1: {drift:+.1%})")
