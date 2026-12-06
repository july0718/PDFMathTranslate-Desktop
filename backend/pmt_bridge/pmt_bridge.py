"""PDFMathTranslate Desktop v2 Python Bridge (protocol v1, docs/design/v2.0.0/08).

Executed with the engine's embedded interpreter, never with engineDir as cwd:
    <engine>\\runtime\\python.exe -I -X utf8 -B pmt_bridge.py
        --engine-dir "<engineDir>" --mode (serve|selftest|describe|import-config)

Exit codes (08 B.4):
    0 = normal (completed, cancelled, or clean shutdown)
    2 = protocol or CLI argument error
    3 = engine incompatible or import failure
    4 = translation failed (error event emitted)
    5 = unexpected unhandled exception
"""
import argparse
import asyncio
import json
import os
import queue
import sys
import threading
import time
from typing import Any, Dict, Tuple

# Ensure sibling modules under backend/pmt_bridge/ are importable even under python -I.
_BRIDGE_DIR = os.path.dirname(os.path.abspath(__file__))
if _BRIDGE_DIR not in sys.path:
    sys.path.insert(0, _BRIDGE_DIR)

from adapters import select_adapter  # noqa: E402
from adapters.pdf2zh_next_2_10 import InvalidProviderFieldError, classify_error  # noqa: E402
from protocol import ProtocolChannel  # noqa: E402
from redact import Redactor  # noqa: E402

DEFAULT_BRIDGE_VERSION = "2.0.0"


def _setup_engine(engine_dir: str) -> Dict[str, Any]:
    site_packages = os.path.join(engine_dir, "site-packages")
    if os.path.isdir(site_packages) and site_packages not in sys.path:
        sys.path.insert(0, site_packages)

    import multiprocessing

    pythonw = os.path.join(engine_dir, "runtime", "pythonw.exe")
    if os.path.isfile(pythonw):
        multiprocessing.set_executable(pythonw)

    t0 = time.monotonic()
    restored = False
    if os.path.isdir(engine_dir):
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


def _load_engine_and_adapter(
    engine_dir: str,
    channel: ProtocolChannel,
) -> Tuple[Any, Dict[str, Any], Any]:
    try:
        info = _setup_engine(engine_dir)
    except Exception as exc:
        channel.emit(
            "error",
            code="ENGINE_INCOMPATIBLE",
            engineErrorType=type(exc).__name__,
            message=f"Failed to import engine: {exc}",
            detail="",
            retryable=False,
        )
        return None, {}, None

    adapter, warnings = select_adapter(info["engineVersion"])
    if adapter is None:
        channel.emit(
            "error",
            code="ENGINE_INCOMPATIBLE",
            engineErrorType="UnsupportedEngineVersion",
            message=f"No adapter for engine version {info['engineVersion']}",
            detail="",
            retryable=False,
        )
        return None, info, warnings
    return adapter, info, warnings


def _run_selftest(engine_dir: str, out_dir: str, bridge_version: str, channel: ProtocolChannel) -> int:
    t0 = time.monotonic()
    adapter, info, warnings = _load_engine_and_adapter(engine_dir, channel)
    if adapter is None:
        return 3

    caps = adapter.capabilities()
    caps["warnings"] = warnings
    settings = adapter.build_settings({
        "provider": {"engineType": "SiliconFlowFree", "fields": {}},
        "outputDir": out_dir,
        "options": {"langIn": "en", "langOut": "ko"},
        "secrets": {},
    })

    channel.emit(
        "hello",
        bridgeVersion=bridge_version,
        engineVersion=info["engineVersion"],
        babeldocVersion=info["babeldocVersion"],
        adapter=adapter.id,
        capabilities=caps,
        pid=os.getpid(),
        offlineAssetsRestored=info["offlineAssetsRestored"],
        assetSeconds=info["assetSeconds"],
        importSeconds=info["importSeconds"],
    )
    channel.emit(
        "selftest",
        ok=True,
        seconds=round(time.monotonic() - t0, 2),
        engineType=getattr(getattr(settings, "translate_engine_settings", None), "translate_engine_type", "SiliconFlowFree"),
        output=getattr(getattr(settings, "translation", None), "output", out_dir),
    )
    channel.emit("bye", exitCode=0)
    return 0


def _run_describe(engine_dir: str, bridge_version: str, channel: ProtocolChannel) -> int:
    adapter, info, warnings = _load_engine_and_adapter(engine_dir, channel)
    if adapter is None:
        return 3

    caps = adapter.capabilities()
    caps["warnings"] = warnings
    schema = adapter.describe()
    caps["optionFields"] = schema.get("optionFields", [])

    channel.emit(
        "hello",
        bridgeVersion=bridge_version,
        engineVersion=info["engineVersion"],
        babeldocVersion=info["babeldocVersion"],
        adapter=adapter.id,
        capabilities=caps,
        pid=os.getpid(),
    )
    channel.emit(
        "describe",
        engineVersion=info["engineVersion"],
        providers=schema.get("providers", []),
        optionFields=schema.get("optionFields", []),
    )
    channel.emit("bye", exitCode=0)
    return 0


def _run_import_config(
    engine_dir: str,
    toml_path: str,
    include_secrets: bool,
    bridge_version: str,
    channel: ProtocolChannel,
) -> int:
    adapter, info, warnings = _load_engine_and_adapter(engine_dir, channel)
    if adapter is None:
        return 3

    imported = adapter.import_config(toml_path, include_secrets=include_secrets)
    channel.emit(
        "hello",
        bridgeVersion=bridge_version,
        engineVersion=info["engineVersion"],
        babeldocVersion=info["babeldocVersion"],
        adapter=adapter.id,
        capabilities=adapter.capabilities(),
        pid=os.getpid(),
    )
    channel.emit("importConfig", bypass_redact=include_secrets, **imported)
    channel.emit("bye", exitCode=0)
    return 0


def _run_serve(engine_dir: str, bridge_version: str, channel: ProtocolChannel, redactor: Redactor) -> int:
    adapter, info, warnings = _load_engine_and_adapter(engine_dir, channel)
    if adapter is None:
        return 3

    caps = adapter.capabilities()
    caps["warnings"] = warnings
    channel.emit(
        "hello",
        bridgeVersion=bridge_version,
        engineVersion=info["engineVersion"],
        babeldocVersion=info["babeldocVersion"],
        adapter=adapter.id,
        capabilities=caps,
        pid=os.getpid(),
        offlineAssetsRestored=info["offlineAssetsRestored"],
        assetSeconds=info["assetSeconds"],
        importSeconds=info["importSeconds"],
    )

    commands: "queue.Queue[Dict[str, Any]]" = queue.Queue()
    cancel_event = threading.Event()

    def reader() -> None:
        for raw in sys.stdin:
            # F-01: defensively strip leading UTF-8 BOM (U+FEFF)
            line = raw.lstrip("\ufeff").strip()
            if not line:
                continue
            try:
                msg = json.loads(line)
                if not isinstance(msg, dict):
                    raise ValueError("JSON frame must be an object")
            except ValueError:
                channel.emit(
                    "error",
                    code="BRIDGE_PROTOCOL_ERROR",
                    engineErrorType="ProtocolError",
                    message="Malformed JSON frame on stdin",
                    detail="",
                    retryable=False,
                )
                commands.put({"type": "protocol_error"})
                return
            if msg.get("type") == "cancel":
                cancel_event.set()
            commands.put(msg)
        commands.put({"type": "eof"})
        cancel_event.set()

    threading.Thread(target=reader, daemon=True).start()
    channel.emit("ready")

    while True:
        msg = commands.get()
        mtype = msg.get("type")
        if mtype == "protocol_error":
            channel.emit("bye", exitCode=2)
            return 2
        if mtype in ("shutdown", "eof"):
            channel.emit("bye", exitCode=0)
            return 0
        if mtype == "start":
            secrets = msg.get("secrets") or {}
            if isinstance(secrets, dict):
                redactor.add_secrets(str(v) for v in secrets.values() if v)
            redact_extra = msg.get("redact") or []
            if isinstance(redact_extra, list):
                redactor.add_secrets(str(v) for v in redact_extra if v)
            try:
                outcome = asyncio.run(adapter.run(msg, channel.emit, cancel_event))
            except InvalidProviderFieldError as exc:
                channel.emit(
                    "error",
                    code="INVALID_PROVIDER_FIELD",
                    engineErrorType="InvalidProviderFieldError",
                    message=str(exc),
                    detail="",
                    retryable=False,
                )
                outcome = "error"
            except Exception as exc:
                code, retryable = classify_error(type(exc).__name__, str(exc))
                channel.emit(
                    "error",
                    code=code,
                    engineErrorType=type(exc).__name__,
                    message=f"{type(exc).__name__}: {exc}",
                    detail="",
                    retryable=retryable,
                )
                outcome = "error"
            exit_code = 0 if outcome in ("finished", "cancelled") else 4
            channel.emit("bye", exitCode=exit_code, outcome=outcome)
            return exit_code
        if mtype == "cancel":
            # Cancel received before start — acknowledge cleanly.
            channel.emit("cancelled")
            channel.emit("bye", exitCode=0)
            return 0


def _parse_args(argv: Any) -> argparse.Namespace:
    parser = argparse.ArgumentParser(prog="pmt_bridge.py")
    parser.add_argument("--engine-dir", required=True)
    parser.add_argument("--mode", required=True, choices=["serve", "selftest", "describe", "import-config"])
    parser.add_argument("--out-dir", default=os.getcwd())
    parser.add_argument("--toml-path", default="")
    parser.add_argument("--include-secrets", action="store_true")
    parser.add_argument("--bridge-version", default=DEFAULT_BRIDGE_VERSION)
    return parser.parse_args(argv)


def main(argv: Any = None) -> int:
    redactor = Redactor()
    channel = ProtocolChannel.take_stdout_fd(redactor)
    try:
        try:
            args = _parse_args(sys.argv[1:] if argv is None else argv)
        except SystemExit as exc:
            code = int(exc.code) if isinstance(exc.code, int) else 2
            channel.emit(
                "error",
                code="BRIDGE_PROTOCOL_ERROR",
                engineErrorType="ArgumentError",
                message="Invalid bridge CLI arguments",
                detail="",
                retryable=False,
            )
            channel.emit("bye", exitCode=2)
            return 2 if code != 0 else 0

        if args.mode == "selftest":
            return _run_selftest(args.engine_dir, args.out_dir, args.bridge_version, channel)
        if args.mode == "describe":
            return _run_describe(args.engine_dir, args.bridge_version, channel)
        if args.mode == "import-config":
            if not args.toml_path:
                channel.emit(
                    "error",
                    code="BRIDGE_PROTOCOL_ERROR",
                    engineErrorType="ArgumentError",
                    message="--toml-path is required for import-config mode",
                    detail="",
                    retryable=False,
                )
                channel.emit("bye", exitCode=2)
                return 2
            return _run_import_config(
                args.engine_dir,
                args.toml_path,
                args.include_secrets,
                args.bridge_version,
                channel,
            )
        return _run_serve(args.engine_dir, args.bridge_version, channel, redactor)
    except Exception as exc:
        import traceback

        traceback.print_exc(file=sys.stderr)
        channel.emit(
            "error",
            code="UNEXPECTED",
            engineErrorType=type(exc).__name__,
            message=f"{type(exc).__name__}: {exc}",
            detail="",
            retryable=False,
        )
        channel.emit("bye", exitCode=5)
        return 5
    finally:
        channel.close()


if __name__ == "__main__":
    import multiprocessing

    multiprocessing.freeze_support()
    sys.exit(main())
