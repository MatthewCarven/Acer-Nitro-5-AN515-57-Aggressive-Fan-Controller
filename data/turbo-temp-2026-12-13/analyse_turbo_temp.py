"""Summarise turbo-temp.ps1: per run, temperatures, clock, fans and work, early and settled."""
import csv
import json
import pathlib
import statistics
import sys

BASE_MHZ = 2496
data = pathlib.Path(sys.argv[1])
rows = list(csv.DictReader(open(data / "samples.csv", encoding="utf-8-sig")))
phases = ["A1-turbo-on", "B-turbo-off", "A2-turbo-on"]


def mean(xs):
    return statistics.fmean(xs) if xs else float("nan")


bench = {p: json.load(open(data / f"bench-{p}.json", encoding="utf-8")) for p in phases}
duration = int(bench[phases[0]]["duration"])
windows = [("first 30 s", 0, 30), ("last 60 s", duration - 60, duration), ("all", 0, duration)]

print(f"{'run':<12} {'window':<11} {'CPU C':>6} {'max':>4} {'sys C':>6} {'MHz':>6} {'work M/s':>9} "
      f"{'CPU fan':>8} {'CPU %':>6} {'GPU fan':>8} {'n':>4}")
summary = {}
for phase in phases:
    t0, per_s = bench[phase]["t0"], bench[phase]["per_second"]
    samples = [r for r in rows if r["phase"] == phase]
    summary[phase] = {}
    for name, lo, hi in windows:
        win = [r for r in samples if t0 + lo + 1 <= float(r["unix"]) <= t0 + hi]
        temps = [float(r["cpu_t"]) for r in win]
        s = {
            "cpu_t": mean(temps),
            "cpu_max": max(temps) if temps else float("nan"),
            "sys_t": mean([float(r["sys_t"]) for r in win]),
            "mhz": mean([float(r["perf"]) for r in win]) / 100 * BASE_MHZ,
            "work": mean(per_s[lo:hi]) / 1e6,
            "cpu_rpm": mean([float(r["cpu_rpm"]) for r in win]),
            "cpu_pct": mean([float(r["cpu_pct"]) for r in win if r["cpu_mode"] == "3"]),
            "gpu_rpm": mean([float(r["gpu_rpm"]) for r in win]),
            "n": len(win),
        }
        summary[phase][name] = s
        print(f"{phase:<12} {name:<11} {s['cpu_t']:>6.1f} {s['cpu_max']:>4.0f} {s['sys_t']:>6.1f} {s['mhz']:>6.0f} "
              f"{s['work']:>9.1f} {s['cpu_rpm']:>8.0f} {s['cpu_pct']:>6.1f} {s['gpu_rpm']:>8.0f} {s['n']:>4}")

print()
on = lambda k, w: mean([summary["A1-turbo-on"][w][k], summary["A2-turbo-on"][w][k]])
for w in ["last 60 s", "all"]:
    off = summary["B-turbo-off"][w]
    print(f"{w:<10} turbo off vs the mean of the two turbo-on runs: "
          f"CPU {off['cpu_t'] - on('cpu_t', w):+.1f} C, system {off['sys_t'] - on('sys_t', w):+.1f} C, "
          f"clock {off['mhz'] / on('mhz', w) - 1:+.0%}, work {off['work'] / on('work', w) - 1:+.0%}, "
          f"CPU fan {off['cpu_rpm'] - on('cpu_rpm', w):+.0f} rpm   "
          f"(turbo-on runs differ by {summary['A2-turbo-on'][w]['cpu_t'] - summary['A1-turbo-on'][w]['cpu_t']:+.1f} C)")
