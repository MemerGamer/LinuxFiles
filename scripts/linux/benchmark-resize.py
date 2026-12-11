#!/usr/bin/env python3
# Copyright (c) Files Community
# Licensed under the MIT License.

"""Headless window-resize benchmark for the Linux desktop app (issue #162); run with python3,
after building Files.App. Delegates all app, input and capture work to
scripts/linux/headless-run.sh, like benchmark-folder-open.py.

On a seeded 1,500-item folder in Details view the main window is resized in repeated small
steps (a synthetic drag: 4 shrink/grow cycles of 40 `xdotool windowsize` steps each, ~12 ms
apart) while one background `ffmpeg -f x11grab -f framemd5` captures the private display at
30 fps. Reported per resize cycle and for a no-input idle control window:

  - frame-submission gaps: intervals between distinct frames (a run of identical frames is a
    stall between submitted frames). Resolution is one capture tick (~33 ms).
  - UI-thread stalls: `[files-ui] stall-ms=` probe records inside the resize window
    (UiResponsivenessProbe, FILES_TRACE=1).
  - per-resize layout time: the traced `resize.configure` and `resize.relayout` scopes added in
    WindowEx (configure events and the forced root relayout they queue).

Runner numbers are not directly comparable with the local (Ryzen 7 5800X) cohorts in
docs/linux-port/investigations/ui-slowness.md.
"""

import json
import math
import os
from pathlib import Path
import re
import signal
import statistics
import subprocess
import sys
import time


RUNS = 3
COUNT = 1500
SCREEN = "1600x1000"
CAPTURE_FPS = 30
RESIZE_CYCLES = 4
GRID_CYCLES = 2
BURST_CYCLES = 2
STEPS_PER_ROUND = 40
STEP_SLEEP = 0.012
IDLE_SECONDS = 2.0
NAV_DEADLINE = 120.0
SETTLE_DEADLINE = 90.0
SETTLE_STABLE_POLLS = 4
SETTLE_POLL_SECONDS = 0.3
WINDOW_DEADLINE = 60.0
# Shrink total per direction (12 px x 40 steps horizontally, 5 px vertically) from the fresh
# sandbox's default 1280x800 window down to ~800x600, then back.
SHRINK_X_TOTAL = 480
SHRINK_Y_TOTAL = 200
MIN_W, MIN_H = 700, 500

TRACE_PATTERN = re.compile(r"\[files-trace\] id=\d+ parent=-?\d+ operation=(\S+) ms=([0-9.]+)")
STALL_PATTERN = re.compile(r"\[files-ui\] t=(\d+) stall-ms=([0-9.]+)")


def xdotool(*args, check=True, timeout=30):
	"""Every call is time-bounded: a stuck xdotool must not hang the exec'd measure helper, whose
	own death is what lets headless-run.sh (and its 300 s `timeout` wrapper) move on."""
	try:
		return subprocess.run(["xdotool", *args], check=check, timeout=timeout,
							  stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
	except subprocess.TimeoutExpired:
		if check:
			raise
		return None


def frame_md5():
	"""Hash of the whole private display via the md5 muxer (no PNG encode, ~50 ms)."""
	result = subprocess.run(
		["ffmpeg", "-nostdin", "-loglevel", "error", "-f", "x11grab", "-video_size", SCREEN,
		 "-i", os.environ["DISPLAY"], "-frames:v", "1", "-f", "md5", "-"],
		stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, check=True, timeout=60)
	return result.stdout.decode().strip().removeprefix("MD5:").strip()


def wait_for_window():
	deadline = time.monotonic() + WINDOW_DEADLINE
	while time.monotonic() < deadline:
		result = xdotool("search", "--class", "Files", check=False)
		window_ids = result.stdout.decode().split()
		if window_ids:
			return window_ids[-1]
		time.sleep(0.5)
	raise RuntimeError("no Files window appeared")


def wait_settled(deadline_seconds, minimum_change=True):
	"""Poll whole-display hashes until the frame is unchanged for SETTLE_STABLE_POLLS polls."""
	deadline = time.monotonic() + deadline_seconds
	last_hash = None
	stable = 0
	saw_change = not minimum_change
	while time.monotonic() < deadline:
		current = frame_md5()
		if current != last_hash:
			saw_change = True
			stable = 0
		else:
			stable += 1
		last_hash = current
		if stable >= SETTLE_STABLE_POLLS and (saw_change or not minimum_change):
			return True
		time.sleep(SETTLE_POLL_SECONDS)
	return False


def navigate_to(target):
	window_id = wait_for_window()
	# No --sync here: xdotool windowfocus --sync can block forever with no window manager on the
	# private display, which once hung a whole runner job past its 45-minute limit
	xdotool("windowfocus", window_id)
	time.sleep(1.0)
	wait_settled(SETTLE_DEADLINE, minimum_change=False)
	xdotool("key", "ctrl+l")
	time.sleep(0.4)
	xdotool("type", "--delay", "12", "--", target)
	time.sleep(0.3)
	xdotool("key", "Return")
	if not wait_settled(NAV_DEADLINE):
		raise RuntimeError("navigation did not settle")
	# Details layout (the seed also pins it; the key press is belt and braces)
	xdotool("key", "ctrl+shift+1")
	time.sleep(2.0)
	wait_settled(SETTLE_DEADLINE, minimum_change=False)
	return window_id


def start_capture(rundir):
	"""One background framemd5 capture for the whole measurement window."""
	md5_path = rundir / "frames.md5"
	capture_start = time.time()
	handle = open(md5_path, "wb")
	capture_log = open(rundir / "ffmpeg-capture.log", "wb")
	proc = subprocess.Popen(
		["ffmpeg", "-nostdin", "-loglevel", "error", "-f", "x11grab", "-framerate", str(CAPTURE_FPS),
		 "-video_size", SCREEN, "-i", os.environ["DISPLAY"], "-f", "framemd5", "-"],
		stdout=handle, stderr=capture_log, stdin=subprocess.DEVNULL)
	return proc, handle, capture_start, md5_path


def stop_capture(proc, handle):
	try:
		proc.send_signal(signal.SIGINT)
		proc.wait(timeout=15)
	except subprocess.TimeoutExpired:
		proc.kill()
		proc.wait(timeout=15)
	handle.close()

def window_geometry(window_id):
	result = xdotool("getwindowgeometry", "--shell", window_id)
	values = dict(part.split("=", 1) for part in result.stdout.decode().split())
	return int(values["WIDTH"]), int(values["HEIGHT"])


def resize_round(window_id, width_from, height_from, dx, dy, step_sleep=STEP_SLEEP):
	"""STEPS_PER_ROUND windowsize steps of (dx, dy) each; step_sleep 0 makes a burst."""
	steps = 0
	start = time.time()
	for index in range(1, STEPS_PER_ROUND + 1):
		xdotool("windowsize", window_id, str(width_from + index * dx), str(height_from + index * dy))
		steps += 1
		if step_sleep:
			time.sleep(step_sleep)
	return start, time.time(), steps


def run_resize_cycles(window_id, width, height, cycles=RESIZE_CYCLES, step_sleep=STEP_SLEEP):
	"""Shrink/grow cycles; returns the list of (start, end, steps) wall windows."""
	cycles_out = []
	for _ in range(cycles):
		start, _, steps_down = resize_round(window_id, width, height, -SHRINK_X_TOTAL // STEPS_PER_ROUND, -SHRINK_Y_TOTAL // STEPS_PER_ROUND, step_sleep)
		_, end, steps_up = resize_round(window_id, width - SHRINK_X_TOTAL, height - SHRINK_Y_TOTAL, SHRINK_X_TOTAL // STEPS_PER_ROUND, SHRINK_Y_TOTAL // STEPS_PER_ROUND, step_sleep)
		cycles_out.append((start, end, steps_down + steps_up))
		time.sleep(0.5)
	return cycles_out


def parse_framemd5(path):
	"""Lines are `stream#, dts, pts, duration, size, hash` (Lavf60, Ubuntu 24.04); pts is an
	integer in the stream timebase, read from the #tb header (1/30 for x11grab at CAPTURE_FPS)."""
	frames = []
	timebase = 1.0 / CAPTURE_FPS
	try:
		with open(path, errors="replace") as handle:
			for line in handle:
				if line.startswith("#tb"):
					match = re.search(r"1/(\d+)", line)
					if match:
						timebase = 1.0 / float(match[1])
				if line.startswith("#") or not line.strip():
					continue
				cols = [col.strip() for col in line.split(",")]
				if len(cols) < 6:
					continue
				try:
					pts_time = float(cols[2]) * timebase
				except ValueError:
					continue
				frames.append((pts_time, cols[-1].split()[0].lower()))
	except FileNotFoundError:
		pass
	return frames


def pct(values, quantile):
	if not values:
		return 0.0
	ordered = sorted(values)
	index = min(len(ordered) - 1, max(0, math.ceil(quantile * len(ordered)) - 1))
	return ordered[index]


def gaps_for_window(frames, capture_start, window_start, window_end):
	"""Intervals between distinct frames inside a unix-time window, plus distinct-frame count."""
	gaps = []
	distinct = 0
	last_change = None
	prev_hash = None
	for pts_time, checksum in frames:
		now = capture_start + pts_time
		if not (window_start <= now <= window_end):
			continue
		if prev_hash is None:
			prev_hash = checksum
			last_change = now
			distinct = 1
			continue
		if checksum != prev_hash:
			gaps.append((now - last_change) * 1000.0)
			distinct += 1
			last_change = now
			prev_hash = checksum
	return gaps, distinct


def parse_app_log(path):
	stalls = []
	traces = {}
	try:
		with open(path, errors="replace") as handle:
			for line in handle:
				stall = STALL_PATTERN.search(line)
				if stall:
					stalls.append((int(stall[1]), float(stall[2])))
					continue
				trace = TRACE_PATTERN.search(line)
				if trace and trace[1].startswith("resize."):
					traces.setdefault(trace[1], []).append(float(trace[2]))
	except FileNotFoundError:
		pass
	return stalls, traces


def trace_stats(values):
	if not values:
		return {"count": 0, "ms_p50": 0.0, "ms_p95": 0.0, "ms_max": 0.0}
	return {"count": len(values), "ms_p50": pct(values, 0.5), "ms_p95": pct(values, 0.95), "ms_max": max(values)}


def write_record(jsonl, record):
	with open(jsonl, "a") as handle:
		handle.write(json.dumps(record) + "\n")
	print(f"[bench-resize] {json.dumps(record, sort_keys=True)}", flush=True)


def measure(jsonl, target, rundir, applog, run):
	# Watchdog: headless-run.sh's actions loop waits on this exec'd helper, and its `timeout 300s`
	# wrapper cannot kill it through the subshell; if any call below wedges, exit hard so the
	# run is at least marked failed and later runs still execute
	signal.signal(signal.SIGALRM, lambda *_: os._exit(97))
	signal.alarm(240)
	window_id = navigate_to(target)
	# Let the tail of the navigation's icon hydration settle so the idle control window really
	# measures idle
	time.sleep(1.5)
	width, height = window_geometry(window_id)
	write_record(jsonl, {"run": run, "kind": "meta", "window": f"{width}x{height}", "items": COUNT})

	proc, handle, capture_start, md5_path = start_capture(rundir)
	try:
		idle_start = time.time()
		time.sleep(IDLE_SECONDS)
		idle_end = time.time()
		phase_sets = {}
		phase_sets["details"] = run_resize_cycles(window_id, width, height)
		# Grid mode: AdaptiveGridView recalculates its columns on every width change, so a drag
		# exercises a different relayout path than Details
		xdotool("key", "ctrl+shift+4")
		time.sleep(2.0)
		wait_settled(SETTLE_DEADLINE, minimum_change=False)
		phase_sets["grid"] = run_resize_cycles(window_id, width, height, cycles=GRID_CYCLES)
		# Burst: no sleep between steps, so configure events stream as fast as xdotool can send
		# them, approximating a real drag's pacing
		xdotool("key", "ctrl+shift+1")
		time.sleep(2.0)
		wait_settled(SETTLE_DEADLINE, minimum_change=False)
		phase_sets["burst"] = run_resize_cycles(window_id, width, height, cycles=BURST_CYCLES, step_sleep=0.0)
		phases_end = time.time()
		time.sleep(0.5)
	finally:
		stop_capture(proc, handle)
	frames = parse_framemd5(md5_path)

	gaps, idle_distinct = gaps_for_window(frames, capture_start, idle_start, idle_end)
	write_record(jsonl, {"run": run, "kind": "idle", "seconds": round(idle_end - idle_start, 2),
						 "distinct_frames": idle_distinct, "gap_ms_p50": round(pct(gaps, 0.5), 1),
						 "gap_ms_p95": round(pct(gaps, 0.95), 1), "gap_ms_max": round(max(gaps), 1) if gaps else 0.0})

	stalls, traces = parse_app_log(applog)
	for set_name, set_cycles in phase_sets.items():
		aggregated = []
		distinct_total = 0
		total_steps = 0
		total_seconds = 0.0
		for index, (start, end, steps) in enumerate(set_cycles, start=1):
			gaps, distinct = gaps_for_window(frames, capture_start, start, end)
			total_steps += steps
			total_seconds += end - start
			write_record(jsonl, {"run": run, "kind": "cycle", "set": set_name, "phase": f"{set_name}-cycle-{index}",
								 "seconds": round(end - start, 2), "steps_sent": steps,
								 "distinct_frames": distinct, "n_gaps": len(gaps),
								 "gap_ms_p50": round(pct(gaps, 0.5), 1), "gap_ms_p95": round(pct(gaps, 0.95), 1),
								 "gap_ms_max": round(max(gaps), 1) if gaps else 0.0})
			aggregated.extend(gaps)
			distinct_total += distinct
		set_stalls = [lateness for timestamp, lateness in stalls
					   if any(set_start * 1000 <= timestamp <= set_end * 1000 for set_start, set_end, _ in set_cycles)]
		write_record(jsonl, {"run": run, "kind": "gaps", "phase": set_name,
							 "seconds": round(total_seconds, 2), "steps_sent": total_steps,
							 "distinct_frames": distinct_total,
							 "gap_ms_p50": round(pct(aggregated, 0.5), 1), "gap_ms_p95": round(pct(aggregated, 0.95), 1),
							 "gap_ms_max": round(max(aggregated), 1) if aggregated else 0.0})
		write_record(jsonl, {"run": run, "kind": "stalls", "phase": set_name, "count": len(set_stalls),
							 "sum_ms": round(sum(set_stalls), 1), "ms_p95": round(pct(set_stalls, 0.95), 1),
							 "ms_max": round(max(set_stalls), 1) if set_stalls else 0.0})

	for operation in sorted(traces):
		stats = trace_stats(traces[operation])
		write_record(jsonl, {"run": run, "kind": "trace", "operation": operation, **{key: round(value, 2) if isinstance(value, float) else value for key, value in stats.items()}})

	write_record(jsonl, {"run": run, "kind": "summary", "steps_sent": total_steps,
						 "resize_seconds": round(total_seconds, 2), "distinct_frames": distinct_total,
						 "submit_rate_hz": round(distinct_total / total_seconds, 1) if total_seconds else 0.0,
						 "gap_ms_p50": round(pct(aggregated, 0.5), 1), "gap_ms_p95": round(pct(aggregated, 0.95), 1),
						 "gap_ms_max": round(max(aggregated), 1) if aggregated else 0.0})


def seed(home, count):
	home = Path(home)
	if os.environ.get("FILES_HEADLESS") != "1" or home != Path(os.environ["HOME"]):
		raise RuntimeError("The fixture requires headless-run.sh's sandbox HOME")
	docs = home / "Documents"
	target = docs / "bench-resize"
	target.mkdir(parents=True)
	mtime = time.time() - 30 * 86400
	extensions = ("txt", "csv", "md", "bin")
	for index in range(count):
		path = str(target / f"file-{index:05d}.{extensions[index % 4]}")
		os.close(os.open(path, os.O_CREAT | os.O_WRONLY, 0o644))
		os.utime(path, (mtime, mtime))
	entries = [
		{"FilePath": str(target), "Preferences": {"LayoutMode": 0, "IsAdaptiveLayoutOverridden": True}},
	]
	data = home / ".local/share/files"
	data.mkdir(parents=True, exist_ok=True)
	(data / "layoutpreferences.json").write_text(json.dumps(entries))


def run_benchmark(output, runs):
	repo = Path(__file__).resolve().parents[2]
	script = Path(__file__).resolve()
	output.mkdir(parents=True, exist_ok=True)
	fixture = output / "seed.sh"
	fixture.write_text("#!/usr/bin/env python3\nimport os,sys\nos.execv(" + repr(sys.executable) +
					   ", [" + repr(sys.executable) + ", " + repr(str(script)) + ", 'seed', sys.argv[1], " + repr(str(COUNT)) + "])\n")
	fixture.chmod(0o755)
	failures = 0
	for run in range(1, runs + 1):
		rundir = output / f"run-{run:02d}"
		rundir.mkdir(parents=True, exist_ok=True)
		target = rundir / "home" / "Documents" / "bench-resize"
		jsonl = rundir / "timing.jsonl"
		actions = rundir / "actions.txt"
		actions.write_text("exec " + "\t".join(["nice", "-n", "19", sys.executable, str(script), "measure",
												str(jsonl), str(target), str(rundir), str(rundir / "app.log"), str(run)]) +
						   "\nsleep 1\nshot final\n")
		environment = dict(os.environ, FILES_TRACE="1", FILES_SANDBOX_SEED=str(fixture))
		environment.pop("FILES_REAL_HOME", None)
		print(f"[bench-resize] run {run}: launching (timeout 300s)", flush=True)
		result = subprocess.run(["nice", "-n", "19", "timeout", "300s",
								 str(repo / "scripts/linux/headless-run.sh"), "-s", "12",
								 "-o", str(rundir), "-a", str(actions)], cwd=repo, env=environment)
		records = read_jsonl(jsonl)
		failed = result.returncode != 0 or not any(record.get("kind") == "summary" for record in records)
		print(f"[bench-resize] run {run}: {'FAILED' if failed else 'ok'} "
			  f"(headless exit {result.returncode}, {len(records)} records)", flush=True)
		failures += failed
	return failures


def read_jsonl(path):
	records = []
	try:
		with open(path) as handle:
			for line in handle:
				line = line.strip()
				if line:
					records.append(json.loads(line))
	except FileNotFoundError:
		pass
	return records


def summarize(output):
	output = Path(output)
	run_dirs = sorted(output.glob("run-*"))
	records = [record for run_dir in run_dirs for record in read_jsonl(run_dir / "timing.jsonl")]
	lines = ["## Resize benchmark (1,500 items, Details, headless Xvfb)", "",
			 "Gap resolution is one capture tick (~33 ms); runner numbers are not comparable with local cohorts.", ""]

	# Frame-submission gaps: median across runs of each percentile, worst max.
	for kind, label in (("gaps", "Frame-submission gaps during resize (ms)"), ("idle", "Idle control window")):
		grouped = {}
		for record in records:
			if record["kind"] == kind:
				key = record.get("phase", "idle")
				grouped.setdefault(key, []).append(record)
		lines.append(f"### {label}")
		lines.append("")
		lines.append("| phase | runs | p50 | p95 | max | distinct frames (median) |")
		lines.append("| --- | --- | --- | --- | --- | --- |")
		for key in sorted(grouped):
			entries = grouped[key]
			distinct = statistics.median(entry.get("distinct_frames", 0) for entry in entries)
			lines.append(f"| {key} | {len(entries)} | "
						 f"{statistics.median(entry['gap_ms_p50'] for entry in entries):.1f} | "
						 f"{statistics.median(entry['gap_ms_p95'] for entry in entries):.1f} | "
						 f"{max(entry['gap_ms_max'] for entry in entries):.1f} | {distinct:.0f} |")
		lines.append("")

	stalls = [record for record in records if record["kind"] == "stalls"]
	if stalls:
		lines += ["### UI-thread stall probe during resize (ms)", "",
				  "| phase | count (median) | sum (median) | p95 (median) | max |", "| --- | --- | --- | --- | --- |"]
		for phase in sorted({record["phase"] for record in stalls}):
			entries = [record for record in stalls if record["phase"] == phase]
			lines.append(f"| {phase} | {statistics.median(entry['count'] for entry in entries):.0f} | "
						 f"{statistics.median(entry['sum_ms'] for entry in entries):.1f} | "
						 f"{statistics.median(entry['ms_p95'] for entry in entries):.1f} | "
						 f"{max(entry['ms_max'] for entry in entries):.1f} |")
		lines.append("")

	traces = [record for record in records if record["kind"] == "trace"]
	if traces:
		operations = sorted({record["operation"] for record in traces})
		lines += ["### Traced resize scopes (whole process; a couple of startup records included)", "",
				  "| operation | count (median) | ms p50 | ms p95 | ms max |", "| --- | --- | --- | --- | --- |"]
		for operation in operations:
			entries = [record for record in traces if record["operation"] == operation]
			lines.append(f"| {operation} | {statistics.median(entry['count'] for entry in entries):.0f} | "
						 f"{statistics.median(entry['ms_p50'] for entry in entries):.2f} | "
						 f"{statistics.median(entry['ms_p95'] for entry in entries):.2f} | "
						 f"{max(entry['ms_max'] for entry in entries):.2f} |")
		lines.append("")

	summaries = [record for record in records if record["kind"] == "summary"]
	if summaries:
		lines += ["### Submission rate during resize", "",
				  "| runs | distinct frames (median) | steps sent (median) | submit rate Hz (median) |", "| --- | --- | --- | --- |",
				  f"| {len(summaries)} | {statistics.median(entry['distinct_frames'] for entry in summaries):.0f} | "
				  f"{statistics.median(entry['steps_sent'] for entry in summaries):.0f} | "
				  f"{statistics.median(entry['submit_rate_hz'] for entry in summaries):.1f} |", ""]

	summary = "\n".join(lines)
	(output / "summary.md").write_text(summary)
	print(summary)


def main():
	# Explicit argv handling: argparse with nargs="*" swallowed the subcommand into known.args and
	# left the rest empty, so the exec'd "measure"/"seed" invocations fell through into
	# run_benchmark and recursed (each level launching another headless-run.sh)
	argv = sys.argv[1:]
	output = Path("/tmp/lf-bench/out")
	if "--output" in argv:
		index = argv.index("--output")
		output = Path(argv[index + 1])
		del argv[index:index + 2]
	if "--summarize" in argv:
		argv.remove("--summarize")
		summarize(output)
		return 0
	if not argv:
		failures = run_benchmark(output, RUNS)
		return 1 if failures == RUNS else 0
	command, *arguments = argv
	if command == "seed":
		seed(arguments[0], int(arguments[1]))
	elif command == "measure":
		measure(Path(arguments[0]), arguments[1], Path(arguments[2]), arguments[3], int(arguments[4]))
	else:
		raise SystemExit(f"unknown subcommand {command}")
	return 0


if __name__ == "__main__":
	sys.exit(main())
