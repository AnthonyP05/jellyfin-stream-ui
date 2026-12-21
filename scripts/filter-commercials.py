"""
Commercial quality scanner & quarantine filter for Jellyfin Stream UI Live TV.

Detects and quarantines ruined commercials:
  - TV static / VHS snow (uncorrelated high frame-to-frame pixel noise across the clip)
  - Mostly black / blank / dead-air screens
  - Frozen / stuck single-frame slates
  - Silent, corrupt, or missing-track files

Short valid spots/bumpers (e.g. 4-10s) are intentionally KEPT because they help
fill short gaps cleanly before the next scheduled program.

Usage:
  python scripts/filter-commercials.py [--dry-run] [--dir <commercials_dir>] [--workers 6]
"""

import argparse
import concurrent.futures
import json
import os
import re
import shutil
import statistics
import subprocess
import sys

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEFAULT_DIR = os.path.join(REPO_ROOT, "test-server", "commercials")
_local_ffmpeg = os.path.join(REPO_ROOT, "test-server", "bin", "jellyfin", "ffmpeg.exe")
_local_ffprobe = os.path.join(REPO_ROOT, "test-server", "bin", "jellyfin", "ffprobe.exe")
FFMPEG = _local_ffmpeg if os.path.isfile(_local_ffmpeg) else (shutil.which("ffmpeg") or "ffmpeg")
FFPROBE = _local_ffprobe if os.path.isfile(_local_ffprobe) else (shutil.which("ffprobe") or "ffprobe")

YDIF_RE = re.compile(r"lavfi\.signalstats\.YDIF=([0-9.]+)")
YAVG_RE = re.compile(r"lavfi\.signalstats\.YAVG=([0-9.]+)")
YMIN_RE = re.compile(r"lavfi\.signalstats\.YMIN=([0-9.]+)")
YMAX_RE = re.compile(r"lavfi\.signalstats\.YMAX=([0-9.]+)")
UAVG_RE = re.compile(r"lavfi\.signalstats\.UAVG=([0-9.]+)")
VAVG_RE = re.compile(r"lavfi\.signalstats\.VAVG=([0-9.]+)")
SATAVG_RE = re.compile(r"lavfi\.signalstats\.SATAVG=([0-9.]+)")
MEAN_VOL_RE = re.compile(r"mean_volume:\s*([-0-9.]+)\s*dB")
MAX_VOL_RE = re.compile(r"max_volume:\s*([-0-9.]+)\s*dB")
ZCR_RE = re.compile(r"Zero crossings rate:\s*([0-9.]+)")
CREST_RE = re.compile(r"Crest factor:\s*([0-9.]+)")


def percentile(sorted_vals, pct):
    if not sorted_vals:
        return 0.0
    k = (len(sorted_vals) - 1) * pct
    f = int(k)
    c = min(f + 1, len(sorted_vals) - 1)
    return sorted_vals[f] + (sorted_vals[c] - sorted_vals[f]) * (k - f)


def probe_streams(path):
    r = subprocess.run(
        [
            FFPROBE,
            "-v",
            "error",
            "-print_format",
            "json",
            "-show_format",
            "-show_streams",
            path,
        ],
        capture_output=True,
        text=True,
        timeout=20,
    )
    if r.returncode != 0:
        return None
    try:
        data = json.loads(r.stdout)
    except Exception:
        return None
    streams = data.get("streams", [])
    fmt = data.get("format", {})
    has_video = any(s.get("codec_type") == "video" for s in streams)
    has_audio = any(s.get("codec_type") == "audio" for s in streams)
    try:
        duration = float(fmt.get("duration", 0))
    except (TypeError, ValueError):
        duration = 0.0
    return {"has_video": has_video, "has_audio": has_audio, "duration": duration}


def analyze_commercial(path):
    """
    Analyze a single commercial file and return a dict:
      {
        "path": path,
        "ok": bool,
        "reasons": [str, ...],
        "metrics": {...}
      }
    """
    if not os.path.isfile(path) or os.path.getsize(path) < 30_000:
        return {"path": path, "ok": False, "reasons": ["CORRUPT_TINY"], "metrics": {}}

    info = probe_streams(path)
    if not info:
        return {"path": path, "ok": False, "reasons": ["CORRUPT_PROBE"], "metrics": {}}
    if info["duration"] < 1.0:
        return {"path": path, "ok": False, "reasons": ["CORRUPT_EMPTY"], "metrics": info}
    if not info["has_video"]:
        return {"path": path, "ok": False, "reasons": ["NO_VIDEO"], "metrics": info}
    if not info["has_audio"]:
        return {"path": path, "ok": False, "reasons": ["NO_AUDIO"], "metrics": info}

    # Single fast ffmpeg pass:
    # - Video: 10 fps @ 160x90 -> signalstats (YDIF, YAVG, YMIN, YMAX, SATAVG)
    # - Audio: volumedetect + astats (zero crossings rate / crest factor)
    # Cap analysis to first 45s so odd long files don't stall.
    cmd = [
        FFMPEG,
        "-hide_banner",
        "-nostats",
        "-t",
        "45",
        "-i",
        path,
        "-vf",
        "fps=10,scale=160:90,signalstats,metadata=print:file=-",
        "-af",
        "volumedetect,astats=metadata=0:reset=0",
        "-f",
        "null",
        "-",
    ]
    try:
        r = subprocess.run(cmd, capture_output=True, text=True, timeout=30)
    except subprocess.TimeoutExpired:
        return {"path": path, "ok": False, "reasons": ["DECODE_TIMEOUT"], "metrics": info}

    stdout = r.stdout or ""
    stderr = r.stderr or ""

    ydifs = [float(x) for x in YDIF_RE.findall(stdout)]
    yavgs = [float(x) for x in YAVG_RE.findall(stdout)]
    ymins = [float(x) for x in YMIN_RE.findall(stdout)]
    ymaxs = [float(x) for x in YMAX_RE.findall(stdout)]
    uavgs = [float(x) for x in UAVG_RE.findall(stdout)]
    vavgs = [float(x) for x in VAVG_RE.findall(stdout)]
    sats = [float(x) for x in SATAVG_RE.findall(stdout)]

    if len(ydifs) < 5:
        return {"path": path, "ok": False, "reasons": ["DECODE_FEW_FRAMES"], "metrics": info}

    # Skip frame 0 (YDIF is always 0 on first frame)
    ydifs_nz = sorted(ydifs[1:]) if len(ydifs) > 1 else sorted(ydifs)
    sats_sorted = sorted(sats) if sats else [0.0]

    med_ydif = statistics.median(ydifs_nz)
    p25_ydif = percentile(ydifs_nz, 0.25)
    p75_ydif = percentile(ydifs_nz, 0.75)
    p90_ydif = percentile(ydifs_nz, 0.90)
    med_sat = statistics.median(sats_sorted)

    # Fraction of frames that look like TV snow / heavy VHS tearing
    snow_frames = sum(1 for v in ydifs_nz if v >= 22.0)
    snow_ratio = snow_frames / max(1, len(ydifs_nz))
    heavy_snow_frames = sum(1 for v in ydifs_nz if v >= 32.0)
    heavy_snow_ratio = heavy_snow_frames / max(1, len(ydifs_nz))

    # Fraction of frames that are black, blank/flat, or VCR no-signal blue screen
    n_frames = min(len(yavgs), len(ymins), len(ymaxs), len(uavgs), len(vavgs))
    black_frames = 0
    flat_frames = 0
    blue_frames = 0
    for i in range(n_frames):
        spread = ymaxs[i] - ymins[i]
        if yavgs[i] < 22.0 and spread < 30.0:
            black_frames += 1
        if spread < 14.0:
            flat_frames += 1
        # Solid VCR no-signal blue screen dropout: high U (blue chroma), low V (red chroma),
        # and low luma spread (solid blue, unlike blue logo cards which have bright white text).
        if uavgs[i] >= 175.0 and vavgs[i] <= 114.0 and yavgs[i] <= 95.0 and spread < 50.0:
            blue_frames += 1
    black_ratio = black_frames / max(1, n_frames)
    flat_ratio = flat_frames / max(1, n_frames)
    blue_ratio = blue_frames / max(1, n_frames)

    # Frozen frames (almost zero frame-to-frame motion)
    frozen_frames = sum(1 for v in ydifs_nz if v < 0.35)
    frozen_ratio = frozen_frames / max(1, len(ydifs_nz))

    m_mean = MEAN_VOL_RE.search(stderr)
    m_max = MAX_VOL_RE.search(stderr)
    mean_vol = float(m_mean.group(1)) if m_mean else -91.0
    max_vol = float(m_max.group(1)) if m_max else -91.0

    # Overall audio zero-crossings rate (last match is Overall summary)
    zcrs = [float(x) for x in ZCR_RE.findall(stderr)]
    overall_zcr = zcrs[-1] if zcrs else 0.0
    crests = [float(x) for x in CREST_RE.findall(stderr)]
    overall_crest = crests[-1] if crests else 0.0

    metrics = {
        "duration": round(info["duration"], 1),
        "med_ydif": round(med_ydif, 2),
        "p25_ydif": round(p25_ydif, 2),
        "p75_ydif": round(p75_ydif, 2),
        "p90_ydif": round(p90_ydif, 2),
        "snow_ratio": round(snow_ratio, 2),
        "heavy_snow_ratio": round(heavy_snow_ratio, 2),
        "blue_ratio": round(blue_ratio, 2),
        "med_sat": round(med_sat, 2),
        "black_ratio": round(black_ratio, 2),
        "flat_ratio": round(flat_ratio, 2),
        "frozen_ratio": round(frozen_ratio, 2),
        "mean_vol": round(mean_vol, 1),
        "max_vol": round(max_vol, 1),
        "zcr": round(overall_zcr, 3),
        "crest": round(overall_crest, 2),
    }

    fname = os.path.basename(path)
    is_text_bumper = bool(re.search(r"bumper|intermission|slate", fname, re.IGNORECASE))

    reasons = []
    # 1. TV Static / VHS Snow / Severe VHS Tracking Tearing
    if (med_ydif >= 22.0 and p25_ydif >= 13.0) or (med_ydif >= 16.0 and med_sat < 8.0 and p25_ydif >= 11.0):
        reasons.append(f"TV_STATIC(ydif={med_ydif:.1f},p25={p25_ydif:.1f},sat={med_sat:.1f})")
    elif heavy_snow_ratio >= 0.30 or (heavy_snow_ratio >= 0.26 and p25_ydif >= 7.0):
        reasons.append(f"VHS_STATIC(heavy={heavy_snow_ratio*100:.0f}%,snow={snow_ratio*100:.0f}%,ydif={med_ydif:.1f})")
    elif snow_ratio >= 0.44 and p25_ydif >= 10.0:
        reasons.append(f"HIGH_SNOW(snow={snow_ratio*100:.0f}%,ydif={med_ydif:.1f})")
    elif overall_zcr >= 0.30 and med_ydif >= 14.0:
        reasons.append(f"AUDIO_VIDEO_STATIC(zcr={overall_zcr:.2f},ydif={med_ydif:.1f})")

    # 2. Solid VCR no-signal blue dropout screen (>= 3% of frames, ~1s+ of dead VCR blue)
    if blue_ratio >= 0.03:
        reasons.append(f"VCR_BLUE_DROPOUT({blue_ratio*100:.0f}%)")

    # 3. Mostly black / blank / dead-air screen (don't flag intentional text bumpers unless truly dead)
    if black_ratio >= (0.80 if is_text_bumper else 0.55):
        reasons.append(f"BLACK_SCREEN({black_ratio*100:.0f}%)")
    elif flat_ratio >= (0.80 if is_text_bumper else 0.60):
        reasons.append(f"BLANK_SCREEN({flat_ratio*100:.0f}%)")

    # 4. Frozen / stuck static slide (skip intentional text bumpers)
    if not is_text_bumper and frozen_ratio >= 0.85 and p75_ydif < 0.25:
        reasons.append(f"FROZEN_SLIDE({frozen_ratio*100:.0f}%)")

    # 5. Dead / silent audio
    if mean_vol < -48.0 or max_vol < -32.0:
        reasons.append(f"SILENT_AUDIO(mean={mean_vol:.1f}dB,max={max_vol:.1f}dB)")

    return {"path": path, "ok": len(reasons) == 0, "reasons": reasons, "metrics": metrics}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", default=DEFAULT_DIR, help="Commercials root directory (contains general/ and kids/)")
    ap.add_argument("--quarantine", default=None, help="Quarantine output directory")
    ap.add_argument("--apply", action="store_true", help="Move flagged files to quarantine (default is dry-run)")
    ap.add_argument("--workers", type=int, default=6, help="Parallel ffmpeg workers")
    ap.add_argument("--top", type=int, default=15, help="Show top N highest-YDIF / highest-frozen clips for calibration")
    ap.add_argument("--json-out", default=None, help="Optional JSON report output path")
    args = ap.parse_args()

    root = os.path.abspath(args.dir)
    qdir = os.path.abspath(args.quarantine) if args.quarantine else os.path.join(os.path.dirname(root), "commercials_quarantine")

    files = []
    for sub in ("general", "kids"):
        d = os.path.join(root, sub)
        if os.path.isdir(d):
            for name in sorted(os.listdir(d)):
                if name.lower().endswith((".mp4", ".mkv", ".webm", ".mov", ".m4v")):
                    files.append((sub, os.path.join(d, name)))

    print(f"Scanning {len(files)} commercials in {root} with {args.workers} workers...", flush=True)
    results = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=args.workers) as ex:
        fut_map = {ex.submit(analyze_commercial, p): (sub, p) for sub, p in files}
        for i, fut in enumerate(concurrent.futures.as_completed(fut_map), 1):
            sub, p = fut_map[fut]
            res = fut.result()
            res["sub"] = sub
            res["name"] = os.path.basename(p)
            results.append(res)
            if i % 50 == 0 or i == len(files):
                bad_so_far = sum(1 for r in results if not r["ok"])
                print(f"  Progress: {i}/{len(files)} ({bad_so_far} flagged)", flush=True)

    results.sort(key=lambda r: (r["sub"], r["name"]))
    flagged = [r for r in results if not r["ok"]]
    kept = [r for r in results if r["ok"]]

    print(f"\n=== SUMMARY: {len(kept)} clean, {len(flagged)} flagged out of {len(results)} ===")
    for r in flagged:
        print(f"  [FLAG] {r['sub']}/{r['name']} -> {', '.join(r['reasons'])} | {r['metrics']}")

    if args.top > 0:
        with_metrics = [r for r in results if "med_ydif" in r["metrics"]]
        print(f"\n--- Top {args.top} highest median YDIF (most noisy/static-like) ---")
        for r in sorted(with_metrics, key=lambda x: x["metrics"]["med_ydif"], reverse=True)[: args.top]:
            m = r["metrics"]
            tag = "FLAG" if not r["ok"] else "OK  "
            print(f"  [{tag}] ydif={m['med_ydif']:5.1f} p25={m['p25_ydif']:5.1f} snow={m['snow_ratio']*100:4.0f}% sat={m['med_sat']:5.1f} zcr={m['zcr']:.2f} vol={m['mean_vol']:5.1f} | {r['sub']}/{r['name']}")

        print(f"\n--- Top {args.top} highest audio ZCR (most hiss/static audio) ---")
        for r in sorted(with_metrics, key=lambda x: x["metrics"]["zcr"], reverse=True)[: args.top]:
            m = r["metrics"]
            tag = "FLAG" if not r["ok"] else "OK  "
            print(f"  [{tag}] zcr={m['zcr']:.3f} crest={m['crest']:5.1f} ydif={m['med_ydif']:5.1f} vol={m['mean_vol']:5.1f} | {r['sub']}/{r['name']}")

        print(f"\n--- Top {args.top} highest frozen / black ratio ---")
        for r in sorted(with_metrics, key=lambda x: max(x["metrics"]["frozen_ratio"], x["metrics"]["black_ratio"]), reverse=True)[: args.top]:
            m = r["metrics"]
            tag = "FLAG" if not r["ok"] else "OK  "
            print(f"  [{tag}] frozen={m['frozen_ratio']*100:4.0f}% black={m['black_ratio']*100:4.0f}% flat={m['flat_ratio']*100:4.0f}% p75={m['p75_ydif']:5.2f} | {r['sub']}/{r['name']}")

    if args.json_out:
        with open(args.json_out, "w", encoding="utf-8") as f:
            json.dump({"kept": len(kept), "flagged": flagged, "all": results}, f, indent=2)
        print(f"\nWrote JSON report to {args.json_out}")

    if args.apply and flagged:
        for r in flagged:
            dst_dir = os.path.join(qdir, r["sub"])
            os.makedirs(dst_dir, exist_ok=True)
            dst = os.path.join(dst_dir, r["name"])
            shutil.move(r["path"], dst)
        print(f"\nQuarantined {len(flagged)} files into {qdir}")
    elif flagged:
        print(f"\n(Dry-run only — re-run with --apply to move {len(flagged)} flagged files into {qdir})")


if __name__ == "__main__":
    main()
