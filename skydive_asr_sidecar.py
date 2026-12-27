# -*- coding: utf-8 -*-
"""
Skydive v9 Hybrid Local ASR Sidecar (Pure ONNX Silero VAD v6 + Lazy faster-whisper int8).

Security & resource invariants:
- ONLY anonymous stdin/stdout JSONL pipes (UTF-8, no BOM). Zero TCP/UDP sockets, zero HTTP servers.
- Zero temporary audio files on disk; raw PCM is processed strictly in RAM.
- Top-level imports are strictly stdlib + numpy + onnxruntime (NO top-level faster_whisper/ctranslate2/torch)
  so startup stays ~2s and vad_only footprint stays ~38 MB Private / ~60 MB RSS.
- Diagnostics go strictly to stderr; recognized speech text is NEVER logged to stderr.
"""

import os

# Apply thread/memory guards BEFORE importing numpy or onnxruntime (-354 MB OpenBLAS commit savings).
os.environ.setdefault("OPENBLAS_NUM_THREADS", "1")
os.environ.setdefault("OMP_NUM_THREADS", "4")
os.environ.setdefault("MKL_NUM_THREADS", "4")
os.environ.setdefault("KMP_BLOCKTIME", "0")
os.environ.setdefault("OMP_WAIT_POLICY", "PASSIVE")
os.environ.setdefault("HF_HUB_OFFLINE", "1")
os.environ.setdefault("TRANSFORMERS_OFFLINE", "1")
os.environ.setdefault("HF_HUB_DISABLE_TELEMETRY", "1")
os.environ.setdefault("DO_NOT_TRACK", "1")
os.environ.setdefault("CT2_VERBOSE", "0")

import argparse
import base64
import ctypes
import gc
import importlib.util
import json
import math
import sys
import threading
import time

import numpy as np
import onnxruntime as ort


SAMPLE_RATE = 16000
VAD_WINDOW_SAMPLES = 512
VAD_CONTEXT_SAMPLES = 64
MAX_PCM_BYTES = 2112000          # 66s @ 16kHz mono s16le (matches WaveInRecorder 60s + 1.2s grace + pre-roll)
MAX_PCM_B64_CHARS = 2900000
MAX_OUT_LINE_BYTES = 8192
ALLOWED_MODELS = ("auto", "base", "tiny")

STANDBY_VAD_THRESHOLD = 0.50
STANDBY_MIN_VOICED_MS = 180
DIALOG_VAD_THRESHOLD = 0.36
DIALOG_MIN_VOICED_MS = 120

STANDBY_MIN_LOCAL_AVG_LOGPROB = -0.38
STANDBY_MAX_LOCAL_NO_SPEECH_PROB = 0.50
DIALOG_MIN_LOCAL_AVG_LOGPROB = -0.35
DIALOG_MAX_LOCAL_NO_SPEECH_PROB = 0.15
DIALOG_MAX_LOCAL_WORDS = 3


# Preserve raw binary stdout pipe so accidental print() calls in lazy-loaded libs cannot corrupt JSONL.
_REAL_STDOUT_BUF = sys.stdout.buffer
sys.stdout = sys.stderr


def _log(msg):
    try:
        sys.stderr.write("[sidecar] " + str(msg) + "\n")
        sys.stderr.flush()
    except Exception:
        pass


def _write_json_line(obj):
    raw = json.dumps(obj, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    if len(raw) + 1 > MAX_OUT_LINE_BYTES and isinstance(obj, dict) and "text" in obj:
        trimmed = dict(obj)
        text = str(trimmed.get("text") or "")
        # Trim text conservatively so UTF-8 JSON line stays strictly <= 8192 bytes.
        while len(text) > 0:
            text = text[: max(0, len(text) - 64)]
            trimmed["text"] = text
            raw = json.dumps(trimmed, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
            if len(raw) + 1 <= MAX_OUT_LINE_BYTES:
                break
    _REAL_STDOUT_BUF.write(raw + b"\n")
    _REAL_STDOUT_BUF.flush()


class _PROCESS_MEMORY_COUNTERS_EX(ctypes.Structure):
    _fields_ = [
        ("cb", ctypes.c_uint32),
        ("PageFaultCount", ctypes.c_uint32),
        ("PeakWorkingSetSize", ctypes.c_size_t),
        ("WorkingSetSize", ctypes.c_size_t),
        ("QuotaPeakPagedPoolUsage", ctypes.c_size_t),
        ("QuotaPagedPoolUsage", ctypes.c_size_t),
        ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
        ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
        ("PagefileUsage", ctypes.c_size_t),
        ("PeakPagefileUsage", ctypes.c_size_t),
        ("PrivateUsage", ctypes.c_size_t),
    ]


_WIN_KERNEL32 = None
_GET_CURRENT_PROCESS = None
_K32_GET_MEM_INFO = None
_SET_WORKING_SET = None

if os.name == "nt":
    try:
        _WIN_KERNEL32 = ctypes.WinDLL("kernel32", use_last_error=True)
        _GET_CURRENT_PROCESS = _WIN_KERNEL32.GetCurrentProcess
        _GET_CURRENT_PROCESS.argtypes = []
        _GET_CURRENT_PROCESS.restype = ctypes.c_void_p

        _K32_GET_MEM_INFO = _WIN_KERNEL32.K32GetProcessMemoryInfo
        _K32_GET_MEM_INFO.argtypes = [
            ctypes.c_void_p,
            ctypes.POINTER(_PROCESS_MEMORY_COUNTERS_EX),
            ctypes.c_uint32,
        ]
        _K32_GET_MEM_INFO.restype = ctypes.c_int

        _SET_WORKING_SET = _WIN_KERNEL32.SetProcessWorkingSetSize
        _SET_WORKING_SET.argtypes = [
            ctypes.c_void_p,
            ctypes.c_size_t,
            ctypes.c_size_t,
        ]
        _SET_WORKING_SET.restype = ctypes.c_int
    except Exception:
        _WIN_KERNEL32 = None


def _get_memory_mb():
    if _K32_GET_MEM_INFO is not None and _GET_CURRENT_PROCESS is not None:
        try:
            pmc = _PROCESS_MEMORY_COUNTERS_EX()
            pmc.cb = ctypes.sizeof(_PROCESS_MEMORY_COUNTERS_EX)
            if _K32_GET_MEM_INFO(_GET_CURRENT_PROCESS(), ctypes.byref(pmc), pmc.cb):
                rss_mb = pmc.WorkingSetSize / (1024.0 * 1024.0)
                priv_mb = pmc.PrivateUsage / (1024.0 * 1024.0)
                return round(rss_mb, 1), round(priv_mb, 1)
        except Exception:
            pass
    return 0.0, 0.0


def _trim_working_set():
    if _SET_WORKING_SET is not None and _GET_CURRENT_PROCESS is not None:
        try:
            neg_one = ctypes.c_size_t(-1)
            _SET_WORKING_SET(_GET_CURRENT_PROCESS(), neg_one, neg_one)
        except Exception:
            pass


def _parse_bool(val, default=False):
    if isinstance(val, bool):
        return val
    if val is None:
        return default
    if isinstance(val, (int, float)):
        return bool(val)
    if isinstance(val, str):
        low = val.strip().lower()
        if low in ("true", "1", "yes", "on"):
            return True
        if low in ("false", "0", "no", "off", ""):
            return False
    return default


def _parse_float(val, default):
    if val is None or isinstance(val, bool):
        return default
    try:
        f = float(val)
        return f if math.isfinite(f) else default
    except Exception:
        return default


def _parse_int(val, default):
    if val is None or isinstance(val, bool):
        return default
    try:
        return int(val)
    except Exception:
        return default


def _remove_dc_offset(audio_f32):
    """Zero-dependency numpy DC-offset removal (mean subtract) prior to Silero VAD."""
    if audio_f32 is None or audio_f32.size == 0:
        return audio_f32
    dc_offset = float(np.mean(audio_f32, dtype=np.float64))
    if not math.isfinite(dc_offset) or abs(dc_offset) <= 1e-6:
        return audio_f32
    cleaned = audio_f32 - np.float32(dc_offset)
    np.clip(cleaned, -1.0, 1.0, out=cleaned)
    return cleaned


def _count_speech_words(text):
    if not text:
        return 0
    count = 0
    for tok in str(text).split():
        if any(ch.isalnum() for ch in tok):
            count += 1
    return count


def _evaluate_whisper_escalation(text, avg_logprob, no_speech_prob, dialog_active):
    """Decide whether local Whisper result should escalate to dedicated Cloud STT."""
    word_count = _count_speech_words(text)
    if dialog_active:
        ultra_confident_short = (
            word_count >= 1
            and word_count <= DIALOG_MAX_LOCAL_WORDS
            and avg_logprob >= DIALOG_MIN_LOCAL_AVG_LOGPROB
            and no_speech_prob <= DIALOG_MAX_LOCAL_NO_SPEECH_PROB
        )
        if ultra_confident_short:
            return False, "ok", word_count
        return True, "dialog_noisy_escalate", word_count

    low_conf = (
        word_count == 0
        or avg_logprob < STANDBY_MIN_LOCAL_AVG_LOGPROB
        or no_speech_prob >= STANDBY_MAX_LOCAL_NO_SPEECH_PROB
    )
    if low_conf:
        return True, "low_conf_escalate", word_count
    return False, "ok", word_count


def _find_vad_onnx_path(explicit_path):
    candidates = []
    if explicit_path:
        candidates.append(explicit_path)

    script_dir = os.path.dirname(os.path.abspath(__file__))
    candidates.append(os.path.join(script_dir, "silero_vad_v6.onnx"))
    candidates.append(os.path.join(script_dir, "assets", "silero_vad_v6.onnx"))

    # Discover faster_whisper/assets/silero_vad_v6.onnx WITHOUT importing faster_whisper or torch.
    try:
        spec = importlib.util.find_spec("faster_whisper")
        if spec is not None:
            pkg_dirs = []
            if spec.origin:
                pkg_dirs.append(os.path.dirname(os.path.abspath(spec.origin)))
            if spec.submodule_search_locations:
                for loc in spec.submodule_search_locations:
                    if loc and loc not in pkg_dirs:
                        pkg_dirs.append(os.path.abspath(loc))
            for pdir in pkg_dirs:
                candidates.append(os.path.join(pdir, "assets", "silero_vad_v6.onnx"))
                candidates.append(os.path.join(pdir, "assets", "silero_vad.onnx"))
    except Exception:
        pass

    for cand in candidates:
        try:
            if cand and os.path.isfile(cand):
                return cand
        except Exception:
            continue
    return None


class PureOnnxSileroVad:
    """Runs Silero VAD v6 (input[N,576], h, c -> speech_probs, hn, cn) or v5 (input, state, sr -> output, stateN)."""

    def __init__(self, onnx_path):
        opts = ort.SessionOptions()
        opts.intra_op_num_threads = 2
        opts.inter_op_num_threads = 1
        opts.enable_cpu_mem_arena = True
        opts.log_severity_level = 4

        self.path = onnx_path
        self.session = ort.InferenceSession(
            onnx_path,
            providers=["CPUExecutionProvider"],
            sess_options=opts,
        )
        self.input_names = [inp.name for inp in self.session.get_inputs()]
        self.output_names = [out.name for out in self.session.get_outputs()]
        self.is_v6_hc = ("h" in self.input_names and "c" in self.input_names)
        self.is_v5_state = ("state" in self.input_names)

        if not self.is_v6_hc and not self.is_v5_state:
            raise RuntimeError("Unsupported Silero VAD ONNX signature: " + str(self.input_names))

        # Warm up 1 silent frame so ONNX arena/kernels initialize during startup health check.
        self._run_probs(np.zeros(VAD_WINDOW_SAMPLES, dtype=np.float32))

    def _run_probs(self, audio_f32):
        n = int(audio_f32.shape[0])
        if n == 0:
            return np.zeros(0, dtype=np.float32)

        rem = n % VAD_WINDOW_SAMPLES
        if rem != 0:
            padded = np.pad(audio_f32, (0, VAD_WINDOW_SAMPLES - rem), mode="constant")
        else:
            padded = audio_f32

        batched = padded.reshape(-1, VAD_WINDOW_SAMPLES)
        num_chunks = batched.shape[0]

        if self.is_v6_hc:
            context = np.zeros((num_chunks, VAD_CONTEXT_SAMPLES), dtype=np.float32)
            if num_chunks > 1:
                context[1:] = batched[:-1, -VAD_CONTEXT_SAMPLES:]
            inp = np.ascontiguousarray(np.concatenate([context, batched], axis=1), dtype=np.float32)

            h = np.zeros((1, 1, 128), dtype=np.float32)
            c = np.zeros((1, 1, 128), dtype=np.float32)

            batch_limit = 10000
            outs = []
            for start in range(0, num_chunks, batch_limit):
                chunk_inp = inp[start : start + batch_limit]
                out, h, c = self.session.run(
                    None,
                    {"input": chunk_inp, "h": h, "c": c},
                )
                outs.append(np.asarray(out, dtype=np.float32).reshape(-1))
            return np.concatenate(outs, axis=0) if len(outs) > 1 else outs[0]

        # Silero VAD v5 fallback (input, state, sr -> output, stateN)
        state = np.zeros((2, 1, 128), dtype=np.float32)
        sr_arr = np.array(SAMPLE_RATE, dtype=np.int64)
        ctx = np.zeros((1, VAD_CONTEXT_SAMPLES), dtype=np.float32)
        probs = np.empty(num_chunks, dtype=np.float32)

        expected_width = 576
        try:
            in_shape = self.session.get_inputs()[0].shape
            if len(in_shape) >= 2 and isinstance(in_shape[1], int) and in_shape[1] == VAD_WINDOW_SAMPLES:
                expected_width = VAD_WINDOW_SAMPLES
        except Exception:
            pass

        for idx in range(num_chunks):
            frame = batched[idx : idx + 1]
            if expected_width == VAD_WINDOW_SAMPLES + VAD_CONTEXT_SAMPLES:
                model_in = np.concatenate([ctx, frame], axis=1)
                ctx = frame[:, -VAD_CONTEXT_SAMPLES:]
            else:
                model_in = frame
            feed = {"input": model_in, "state": state}
            if "sr" in self.input_names:
                feed["sr"] = sr_arr
            out, state = self.session.run(None, feed)
            probs[idx] = float(np.asarray(out).reshape(-1)[0])
        return probs

    def analyze(self, audio_f32, threshold, min_voiced_ms):
        audio_f32 = _remove_dc_offset(audio_f32)
        probs = self._run_probs(audio_f32)
        if probs.size == 0:
            return False, 0, 0.0, 0, 0

        max_prob = float(probs.max())
        neg_th = max(threshold - 0.15, 0.01)

        triggered = False
        voiced_frames = 0
        first_idx = -1
        last_idx = -1

        for idx in range(probs.size):
            p = float(probs[idx])
            if p >= threshold:
                triggered = True
                voiced_frames += 1
                if first_idx < 0:
                    first_idx = idx
                last_idx = idx
            elif triggered and p >= neg_th:
                voiced_frames += 1
                last_idx = idx
            else:
                triggered = False

        voiced_ms = int(round((voiced_frames * VAD_WINDOW_SAMPLES * 1000.0) / float(SAMPLE_RATE)))
        has_speech = (max_prob >= threshold) and (voiced_ms >= min_voiced_ms) and (first_idx >= 0)

        if not has_speech:
            return False, voiced_ms, max_prob, 0, 0

        pad_samples = int(SAMPLE_RATE * 0.120)  # +120ms safety pad around VAD boundaries
        total_samples = int(audio_f32.shape[0])
        start_sample = max(0, (first_idx * VAD_WINDOW_SAMPLES) - pad_samples)
        end_sample = min(total_samples, ((last_idx + 1) * VAD_WINDOW_SAMPLES) + pad_samples)
        return True, voiced_ms, max_prob, start_sample, end_sample


class SidecarEngine:
    def __init__(self, vad_onnx_path, preferred_model):
        self.preferred_model = preferred_model if preferred_model in ALLOWED_MODELS else "auto"
        self.vad = None
        self.vad_error = None

        resolved_vad = _find_vad_onnx_path(vad_onnx_path)
        if not resolved_vad:
            self.vad_error = "silero_vad_onnx_not_found"
            _log("VAD ONNX not found")
        else:
            try:
                t0 = time.perf_counter()
                self.vad = PureOnnxSileroVad(resolved_vad)
                dt_ms = (time.perf_counter() - t0) * 1000.0
                _log("VAD loaded (" + ("v6" if self.vad.is_v6_hc else "v5") + ") in %.1fms" % dt_ms)
            except Exception as ex:
                self.vad_error = "vad_init_failed: " + str(ex)
                _log("VAD init error: " + str(ex))

        self._whisper_lock = threading.Lock()
        self._whisper_model = None
        self._whisper_model_name = "none"
        self._whisper_loading = False
        self._whisper_unavailable_reason = None

    def _ensure_whisper_loaded_locked(self):
        if self._whisper_model is not None:
            return True
        if self._whisper_unavailable_reason is not None:
            return False

        try:
            t0 = time.perf_counter()
            from faster_whisper import WhisperModel  # Lazy import strictly on demand!

            if self.preferred_model == "tiny":
                order = ("tiny",)
            elif self.preferred_model == "base":
                order = ("base", "tiny")
            else:
                order = ("base", "tiny")

            last_err = None
            for candidate in order:
                try:
                    model = WhisperModel(
                        candidate,
                        device="cpu",
                        compute_type="int8",
                        cpu_threads=4,
                        local_files_only=True,
                    )
                    self._whisper_model = model
                    self._whisper_model_name = candidate + "-int8"
                    dt_ms = (time.perf_counter() - t0) * 1000.0
                    _log("Whisper loaded model=" + self._whisper_model_name + (" in %.1fms" % dt_ms))
                    return True
                except Exception as ex:
                    last_err = ex

            self._whisper_unavailable_reason = "whisper_model_not_cached"
            _log("Whisper unavailable offline: " + str(last_err))
            return False
        except Exception as ex:
            self._whisper_unavailable_reason = "whisper_import_failed"
            _log("Whisper import failed: " + str(ex))
            return False

    def start_background_warmup(self):
        with self._whisper_lock:
            if self._whisper_model is not None or self._whisper_loading or self._whisper_unavailable_reason is not None:
                return False
            self._whisper_loading = True

        def _worker():
            try:
                with self._whisper_lock:
                    self._ensure_whisper_loaded_locked()
            finally:
                with self._whisper_lock:
                    self._whisper_loading = False

        th = threading.Thread(target=_worker, name="SkydiveWhisperWarmup", daemon=True)
        th.start()
        return True

    def handle_health(self, req_id):
        rss_mb, priv_mb = _get_memory_mb()
        vad_ok = self.vad is not None
        model_loaded = self._whisper_model is not None
        resp = {
            "id": req_id,
            "ok": vad_ok,
            "ready": vad_ok,
            "mode": "full" if model_loaded else "vad_only",
            "model": self._whisper_model_name if model_loaded else "none",
            "model_loaded": model_loaded,
            "model_loading": bool(self._whisper_loading),
            "vad_loaded": vad_ok,
            "rss_mb": rss_mb,
            "priv_mb": priv_mb,
        }
        if not vad_ok and self.vad_error:
            resp["error"] = self.vad_error
        return resp

    def handle_warmup(self, req_id):
        started = self.start_background_warmup()
        rss_mb, priv_mb = _get_memory_mb()
        return {
            "id": req_id,
            "ok": True,
            "loading": bool(started or self._whisper_loading),
            "model_loaded": self._whisper_model is not None,
            "model": self._whisper_model_name,
            "rss_mb": rss_mb,
            "priv_mb": priv_mb,
        }

    def handle_unload(self, req_id):
        with self._whisper_lock:
            if self._whisper_model is not None:
                del self._whisper_model
                self._whisper_model = None
                self._whisper_model_name = "none"
        gc.collect()
        _trim_working_set()
        rss_mb, priv_mb = _get_memory_mb()
        _log("Whisper unloaded rss_mb=%.1f priv_mb=%.1f" % (rss_mb, priv_mb))
        return {
            "id": req_id,
            "ok": True,
            "unloaded": True,
            "model_loaded": False,
            "rss_mb": rss_mb,
            "priv_mb": priv_mb,
        }

    def handle_transcribe(self, req_id, req):
        if self.vad is None:
            return {
                "id": req_id,
                "ok": False,
                "error": self.vad_error or "vad_not_loaded",
                "fallback": "cloud",
            }

        sr = int(req.get("sr", SAMPLE_RATE) or SAMPLE_RATE)
        if sr != SAMPLE_RATE:
            return {
                "id": req_id,
                "ok": False,
                "error": "unsupported_sample_rate",
                "fallback": "cloud",
            }

        pcm_b64 = req.get("pcm_b64")
        if not isinstance(pcm_b64, str) or not pcm_b64 or len(pcm_b64) > MAX_PCM_B64_CHARS:
            return {
                "id": req_id,
                "ok": False,
                "error": "invalid_pcm_payload",
                "fallback": "cloud",
            }

        try:
            pcm_bytes = base64.b64decode(pcm_b64.encode("ascii"), validate=False)
        except Exception:
            return {
                "id": req_id,
                "ok": False,
                "error": "invalid_base64",
                "fallback": "cloud",
            }

        pcm_len = len(pcm_bytes) & ~1
        if pcm_len <= 0 or pcm_len > MAX_PCM_BYTES:
            return {
                "id": req_id,
                "ok": False,
                "error": "pcm_size_out_of_bounds",
                "fallback": "cloud",
            }

        audio_i16 = np.frombuffer(pcm_bytes, dtype="<i2", count=pcm_len // 2)
        audio_f32 = audio_i16.astype(np.float32) * (1.0 / 32768.0)
        audio_f32 = _remove_dc_offset(audio_f32)

        dialog_active = _parse_bool(req.get("dialog_active", False), False)

        req_vad_th = _parse_float(req.get("vad_th", STANDBY_VAD_THRESHOLD), STANDBY_VAD_THRESHOLD)
        if req_vad_th < 0.05:
            req_vad_th = 0.05
        elif req_vad_th > 0.95:
            req_vad_th = 0.95

        req_min_voiced_ms = _parse_int(req.get("min_voiced_ms", STANDBY_MIN_VOICED_MS), STANDBY_MIN_VOICED_MS)
        if req_min_voiced_ms < 0:
            req_min_voiced_ms = 0

        if dialog_active:
            vad_th = min(req_vad_th, DIALOG_VAD_THRESHOLD)
            min_voiced_ms = min(req_min_voiced_ms, DIALOG_MIN_VOICED_MS)
        else:
            vad_th = req_vad_th
            min_voiced_ms = req_min_voiced_ms

        vad_only = _parse_bool(req.get("vad_only", False), False)
        lang = str(req.get("lang", "ru") or "ru")[:8]
        req_prompt = req.get("prompt")
        if not isinstance(req_prompt, str):
            req_prompt = ""
        elif len(req_prompt) > 256:
            req_prompt = req_prompt[:256]

        t_vad0 = time.perf_counter()
        has_speech, voiced_ms, max_prob, start_sample, end_sample = self.vad.analyze(
            audio_f32, vad_th, min_voiced_ms
        )
        vad_ms = (time.perf_counter() - t_vad0) * 1000.0

        if not has_speech:
            return {
                "id": req_id,
                "ok": True,
                "speech": False,
                "reason": "vad_silence",
                "needs_cloud_escalation": False,
                "dialog_active": dialog_active,
                "vad_th": round(vad_th, 3),
                "min_voiced_ms": int(min_voiced_ms),
                "vad_ms": round(vad_ms, 2),
                "asr_ms": 0.0,
                "voiced_ms": int(voiced_ms),
                "max_prob": round(max_prob, 4),
                "text": "",
                "avg_logprob": 0.0,
                "no_speech_prob": 1.0,
            }

        if vad_only:
            return {
                "id": req_id,
                "ok": True,
                "speech": True,
                "reason": "vad_only",
                "needs_cloud_escalation": True,
                "dialog_active": dialog_active,
                "vad_th": round(vad_th, 3),
                "min_voiced_ms": int(min_voiced_ms),
                "vad_ms": round(vad_ms, 2),
                "asr_ms": 0.0,
                "voiced_ms": int(voiced_ms),
                "max_prob": round(max_prob, 4),
                "text": "",
                "avg_logprob": 0.0,
                "no_speech_prob": 0.0,
            }

        # Stage 2: Lazy faster-whisper int8 on VAD-trimmed audio (+120ms pad).
        trimmed_audio = audio_f32[start_sample:end_sample]
        if trimmed_audio.shape[0] < 160:
            trimmed_audio = audio_f32

        t_asr0 = time.perf_counter()
        with self._whisper_lock:
            if not self._ensure_whisper_loaded_locked():
                return {
                    "id": req_id,
                    "ok": True,
                    "speech": True,
                    "reason": "vad_only",
                    "needs_cloud_escalation": True,
                    "dialog_active": dialog_active,
                    "vad_th": round(vad_th, 3),
                    "min_voiced_ms": int(min_voiced_ms),
                    "vad_ms": round(vad_ms, 2),
                    "asr_ms": 0.0,
                    "voiced_ms": int(voiced_ms),
                    "max_prob": round(max_prob, 4),
                    "text": "",
                    "avg_logprob": 0.0,
                    "no_speech_prob": 0.0,
                }

            try:
                seg_iter, _info = self._whisper_model.transcribe(
                    trimmed_audio,
                    beam_size=1,
                    language=lang,
                    without_timestamps=True,
                    condition_on_previous_text=False,
                    vad_filter=False,
                    max_new_tokens=64,
                    initial_prompt=req_prompt if req_prompt else None,
                )
                segments = list(seg_iter)
            except Exception as ex:
                _log("Whisper transcribe failed: " + str(ex))
                return {
                    "id": req_id,
                    "ok": False,
                    "error": "whisper_transcribe_failed",
                    "fallback": "cloud",
                }

        asr_ms = (time.perf_counter() - t_asr0) * 1000.0
        parts = []
        lp_sum = 0.0
        nsp_sum = 0.0
        seg_count = 0

        for seg in segments:
            seg_text = (getattr(seg, "text", "") or "").strip()
            if seg_text:
                parts.append(seg_text)
            seg_lp = _parse_float(getattr(seg, "avg_logprob", -1.0), -1.0)
            seg_nsp = _parse_float(getattr(seg, "no_speech_prob", 0.0), 0.0)
            lp_sum += seg_lp
            nsp_sum += seg_nsp
            seg_count += 1

        full_text = " ".join(parts).strip()
        if seg_count > 0:
            avg_logprob = lp_sum / float(seg_count)
            no_speech_prob = nsp_sum / float(seg_count)
        else:
            avg_logprob = -1.0
            no_speech_prob = 1.0

        avg_logprob_r = round(avg_logprob, 4)
        no_speech_prob_r = round(no_speech_prob, 4)
        needs_escalation, reason, word_count = _evaluate_whisper_escalation(
            full_text, avg_logprob_r, no_speech_prob_r, dialog_active
        )

        rss_mb, _priv_mb = _get_memory_mb()
        return {
            "id": req_id,
            "ok": True,
            "speech": True,
            "reason": reason,
            "needs_cloud_escalation": bool(needs_escalation),
            "dialog_active": dialog_active,
            "word_count": int(word_count),
            "vad_th": round(vad_th, 3),
            "min_voiced_ms": int(min_voiced_ms),
            "vad_ms": round(vad_ms, 2),
            "asr_ms": round(asr_ms, 2),
            "voiced_ms": int(voiced_ms),
            "max_prob": round(max_prob, 4),
            "text": full_text,
            "avg_logprob": avg_logprob_r,
            "no_speech_prob": no_speech_prob_r,
            "rss_mb": rss_mb,
        }


def main():
    parser = argparse.ArgumentParser(add_help=False)
    parser.add_argument("--vad-onnx", dest="vad_onnx", default="")
    parser.add_argument("--model", dest="model", default="auto")
    args, _unknown = parser.parse_known_args()

    model_arg = args.model if args.model in ALLOWED_MODELS else "auto"
    engine = SidecarEngine(args.vad_onnx, model_arg)

    stdin_buf = sys.stdin.buffer
    while True:
        try:
            raw_line = stdin_buf.readline()
        except Exception:
            break
        if not raw_line:
            break

        line = raw_line.strip()
        if not line:
            continue

        req_id = 0
        try:
            text_line = line.decode("utf-8-sig", errors="replace").lstrip("\ufeff").strip()
            if not text_line:
                continue
            req = json.loads(text_line)
            if not isinstance(req, dict):
                _write_json_line({"id": 0, "ok": False, "error": "invalid_json_object"})
                continue
            req_id = int(req.get("id", 0) or 0)
            op = str(req.get("op", "") or "")
        except Exception:
            _write_json_line({"id": 0, "ok": False, "error": "json_parse_error"})
            continue

        if op == "health":
            _write_json_line(engine.handle_health(req_id))
        elif op == "transcribe":
            _write_json_line(engine.handle_transcribe(req_id, req))
        elif op == "warmup":
            _write_json_line(engine.handle_warmup(req_id))
        elif op == "unload":
            _write_json_line(engine.handle_unload(req_id))
        elif op == "shutdown":
            try:
                if engine._whisper_model is not None:
                    engine.handle_unload(req_id)
            except Exception:
                pass
            _write_json_line({"id": req_id, "ok": True, "shutdown": True})
            break
        else:
            _write_json_line({"id": req_id, "ok": False, "error": "unknown_op"})

    return 0


if __name__ == "__main__":
    sys.exit(main())
