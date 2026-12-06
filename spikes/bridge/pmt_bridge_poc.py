"""Phase 0 proof-of-concept for the v2 Python bridge (protocol v1, see docs/design/v2.0.0/08).

Run with the engine's embedded interpreter, never from the engine directory as cwd:
    <engine>\\runtime\\python.exe -I -X utf8 -B pmt_bridge_poc.py --engine-dir <engine> --mode selftest|serve

Everything executes under the __main__ guard: multiprocessing (spawn) re-imports this
file in the translation child process.
"""
import json
import os
import sys
import threading
import time

PROTOCOL_VERSION = 1
BRIDGE_VERSION = "0.0.0-phase0"
_proto = None
_proto_lock = threading.Lock()
_seq = 0
_redact = []


def _take_protocol_fd():
    """Reserve the original stdout for protocol frames; route fd 1 to stderr."""
    global _proto
    proto_fd = os.dup(1)
    os.dup2(2, 1)
    sys.stdout = sys.stderr
    _proto = os.fdopen(proto_fd, "w", encoding="utf-8", newline="\n", buffering=1)


def _mask(text):
    if not isinstance(text, str):
        return text
    for secret in _redact:
        if secret:
            text = text.replace(secret, "***")
    return text


def emit(msg_type, **fields):
    global _seq
    with _proto_lock:
        _seq += 1
        msg = {"v": PROTOCOL_VERSION, "type": msg_type, "seq": _seq}
        msg.update(fields)
        line = json.dumps(msg, ensure_ascii=False, default=str)
        _proto.write(_mask(line) + "\n")
        _proto.flush()


def _setup_engine(engine_dir):
    site_packages = os.path.join(engine_dir, "site-packages")
    if site_packages not in sys.path:
        sys.path.insert(0, site_packages)
    import multiprocessing

    multiprocessing.set_executable(os.path.join(engine_dir, "runtime", "pythonw.exe"))
    t0 = time.monotonic()
    restored = False
    for name in os.listdir(engine_dir):
        if name.startswith("offline_assets_") and name.endswith(".zip"):
            import pathlib
            import babeldoc.assets.assets as assets

            assets.restore_offline_assets_package(pathlib.Path(engine_dir))
            restored = True
            break
    asset_seconds = time.monotonic() - t0
    t1 = time.monotonic()
    import babeldoc
    import pdf2zh_next

    import_seconds = time.monotonic() - t1
    return {
        "engineVersion": getattr(pdf2zh_next, "__version__", "?"),
        "babeldocVersion": getattr(babeldoc, "__version__", "?"),
        "offlineAssetsRestored": restored,
        "assetSeconds": round(asset_seconds, 2),
        "importSeconds": round(import_seconds, 2),
    }


# ---- adapter: pdf2zh_next 2.10.x -------------------------------------------------

def adapter_matches(version):
    return version.startswith("2.10.")


def build_settings(start):
    """start: dict with input/outputDir/options/provider/secrets. Never reads config.v3.toml."""
    from pdf2zh_next.config.cli_env_model import CLIEnvSettingsModel
    from pdf2zh_next.config.main import ConfigManager, MagicDefault, build_args_parser

    opts = start.get("options", {})
    provider = start["provider"]
    argv = ["--" + provider["engineType"].lower()]
    for key, value in list(provider.get("fields", {}).items()) + list(start.get("secrets", {}).items()):
        argv += ["--" + key.replace("_", "-"), str(value)]
    argv += ["--lang-in", opts.get("langIn", "en"), "--lang-out", opts.get("langOut", "ko")]
    argv += ["--output", start["outputDir"]]
    if opts.get("pages"):
        argv += ["--pages", opts["pages"]]
    if opts.get("outputMono") is False:
        argv.append("--no-mono")
    if opts.get("outputDual") is False:
        argv.append("--no-dual")
    if opts.get("qps"):
        argv += ["--qps", str(opts["qps"])]
    if opts.get("ignoreCache"):
        argv.append("--ignore-cache")
    if opts.get("watermarkMode"):
        argv += ["--watermark-output-mode", opts["watermarkMode"]]

    parser, _ = build_args_parser()
    args = parser.parse_args(argv)
    flat = {k.replace("-", "_"): v for k, v in vars(args).items() if v is not MagicDefault}
    nested = ConfigManager().parse_dict_vars(dict_vars=flat)
    settings = CLIEnvSettingsModel(**nested).to_settings_model()
    settings.validate_settings()
    return settings


def _progress_fields(ev):
    return {
        "stage": ev.get("stage"),
        "stageCurrent": ev.get("stage_current"),
        "stageTotal": ev.get("stage_total"),
        "overall": ev.get("overall_progress"),
        "partIndex": ev.get("part_index"),
        "totalParts": ev.get("total_parts"),
    }


def _path_or_none(value):
    return str(value) if value else None


async def run_translation(start, cancel_event):
    import asyncio
    from pdf2zh_next.high_level import do_translate_async_stream

    settings = build_settings(start)
    emit("accepted", jobId=start.get("jobId"))
    last_progress = 0.0
    agen = do_translate_async_stream(settings, start["input"])

    async def consume():
        nonlocal last_progress
        async for ev in agen:
            et = ev.get("type")
            if et == "stage_summary":
                emit("stages", stages=ev.get("stages"), partIndex=ev.get("part_index"),
                     totalParts=ev.get("total_parts"))
            elif et in ("progress_start", "progress_end"):
                emit("progress", **_progress_fields(ev))
            elif et == "progress_update":
                now = time.monotonic()
                if now - last_progress >= 0.2:
                    last_progress = now
                    emit("progress", **_progress_fields(ev))
            elif et == "finish":
                r = ev.get("translate_result")
                emit("result",
                     mono=_path_or_none(getattr(r, "mono_pdf_path", None)),
                     dual=_path_or_none(getattr(r, "dual_pdf_path", None)),
                     monoNoWatermark=_path_or_none(getattr(r, "no_watermark_mono_pdf_path", None)),
                     dualNoWatermark=_path_or_none(getattr(r, "no_watermark_dual_pdf_path", None)),
                     autoGlossary=_path_or_none(getattr(r, "auto_extracted_glossary_path", None)),
                     totalSeconds=getattr(r, "total_seconds", None),
                     peakMemory=getattr(r, "peak_memory_usage", None),
                     tokenUsage=ev.get("token_usage"))
                return "finished"
            elif et == "error":
                emit("error", code="ENGINE_ERROR", engineErrorType=ev.get("error_type"),
                     message=str(ev.get("error")), detail=str(ev.get("details", ""))[:4000],
                     retryable=True)
                return "error"
        return "ended"

    task = asyncio.ensure_future(consume())
    while not task.done():
        if cancel_event.is_set():
            task.cancel()
            try:
                await task
            except asyncio.CancelledError:
                pass
            emit("cancelled")
            return "cancelled"
        await asyncio.sleep(0.1)
    try:
        return task.result()
    except Exception as exc:  # engine raised after yielding its error event
        emit("log", level="warning", message="engine raised: %s: %s" % (type(exc).__name__, exc))
        return "error"


def serve(engine_dir):
    import asyncio
    import queue

    info = _setup_engine(engine_dir)
    if not adapter_matches(info["engineVersion"]):
        emit("error", code="ENGINE_INCOMPATIBLE", message="no adapter for " + info["engineVersion"],
             retryable=False)
        return 3
    emit("hello", bridgeVersion=BRIDGE_VERSION, adapter="pdf2zh_next_2_10", pid=os.getpid(),
         capabilities={"supportsCancel": True, "supportsStructuredProgress": True,
                       "supportsPauseResume": False}, **info)
    commands = queue.Queue()
    cancel_event = threading.Event()

    def reader():
        for raw in sys.stdin:
            raw = raw.lstrip("﻿").strip()
            if not raw:
                continue
            try:
                msg = json.loads(raw)
            except ValueError:
                emit("error", code="BRIDGE_PROTOCOL_ERROR", message="bad json", retryable=False)
                continue
            if msg.get("type") == "cancel":
                cancel_event.set()
            commands.put(msg)
        commands.put({"type": "eof"})
        cancel_event.set()

    threading.Thread(target=reader, daemon=True).start()
    emit("ready")
    while True:
        msg = commands.get()
        mtype = msg.get("type")
        if mtype in ("shutdown", "eof"):
            emit("bye", exitCode=0)
            return 0
        if mtype == "start":
            _redact.extend(v for v in msg.get("secrets", {}).values() if v)
            try:
                outcome = asyncio.run(run_translation(msg, cancel_event))
            except Exception as exc:
                emit("error", code="BRIDGE_EXCEPTION", message="%s: %s" % (type(exc).__name__, exc),
                     retryable=True)
                outcome = "error"
            emit("bye", exitCode=0 if outcome in ("finished", "cancelled") else 4, outcome=outcome)
            return 0 if outcome in ("finished", "cancelled") else 4


def selftest(engine_dir, out_dir):
    t0 = time.monotonic()
    info = _setup_engine(engine_dir)
    settings = build_settings({"provider": {"engineType": "SiliconFlowFree"}, "outputDir": out_dir,
                               "options": {"langIn": "en", "langOut": "ko"}})
    from pdf2zh_next.config.translate_engine_model import TRANSLATION_ENGINE_METADATA

    emit("selftest", ok=True, seconds=round(time.monotonic() - t0, 2),
         engineType=settings.translate_engine_settings.translate_engine_type,
         output=settings.translation.output, langOut=settings.translation.lang_out,
         services=[m.translate_engine_type for m in TRANSLATION_ENGINE_METADATA], **info)
    return 0


def main():
    _take_protocol_fd()
    args = sys.argv[1:]
    engine_dir = args[args.index("--engine-dir") + 1]
    mode = args[args.index("--mode") + 1]
    try:
        if mode == "selftest":
            return selftest(engine_dir, args[args.index("--out-dir") + 1])
        return serve(engine_dir)
    except Exception as exc:
        import traceback

        traceback.print_exc()
        emit("error", code="BRIDGE_EXCEPTION", message="%s: %s" % (type(exc).__name__, exc), retryable=False)
        return 5


if __name__ == "__main__":
    import multiprocessing

    multiprocessing.freeze_support()
    sys.exit(main())
