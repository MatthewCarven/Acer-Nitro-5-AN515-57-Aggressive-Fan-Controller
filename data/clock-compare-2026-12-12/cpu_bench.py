"""Busy every logical CPU for a fixed time and count the work done in each second.

usage: python cpu_bench.py <delay s> <duration s> <out.json>
Writes {"t0": unix start, "duration": s, "workers": n, "per_second": [work units per second]}.
The work unit is one empty Python loop iteration: meaningless alone, comparable between runs.
"""
import json
import multiprocessing as mp
import sys
import time

CHUNK = 1 << 16


def spin(t0: float, duration: float, queue) -> None:
    buckets = [0] * (int(duration) + 1)
    time.sleep(max(0.0, t0 - time.time()))
    end = t0 + duration
    while True:
        for _ in range(CHUNK):
            pass
        now = time.time()
        if now >= end:
            break
        buckets[int(now - t0)] += CHUNK
    queue.put(buckets)


if __name__ == "__main__":
    delay, duration, out = float(sys.argv[1]), float(sys.argv[2]), sys.argv[3]
    time.sleep(delay)
    n = mp.cpu_count()
    queue = mp.Queue()
    t0 = time.time() + 2.0  # time for the workers to spawn
    workers = [mp.Process(target=spin, args=(t0, duration, queue)) for _ in range(n)]
    for w in workers:
        w.start()
    results = [queue.get() for _ in workers]
    for w in workers:
        w.join()
    per_second = [sum(col) for col in zip(*results)][: int(duration)]
    with open(out, "w", encoding="utf-8") as f:
        json.dump({"t0": t0, "duration": duration, "workers": n, "per_second": per_second}, f)
