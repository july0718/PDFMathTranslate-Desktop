"""Unit and protocol tests (IT-BR-01 Python side) for backend/pmt_bridge using a fake engine."""
import json
import os
import subprocess
import sys
import tempfile
import unittest

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
BRIDGE_SCRIPT = os.path.join(REPO_ROOT, "backend", "pmt_bridge", "pmt_bridge.py")


def _write_file(path: str, content: str) -> None:
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(content)


def _create_fake_engine(root: str, version: str = "2.10.2", scenario: str = "ok") -> str:
    sp = os.path.join(root, "site-packages")
    _write_file(os.path.join(sp, "babeldoc", "__init__.py"), '__version__ = "0.7.1"\n')
    _write_file(os.path.join(sp, "pdf2zh_next", "__init__.py"), f'__version__ = "{version}"\n')
    _write_file(
        os.path.join(sp, "pdf2zh_next", "config", "__init__.py"),
        "",
    )
    _write_file(
        os.path.join(sp, "pdf2zh_next", "config", "model.py"),
        """
class _FieldInfo:
    def __init__(self, annotation, default=None, description=None, required=False):
        self.annotation = annotation
        self.default = default
        self.description = description
        self._required = required
    def is_required(self):
        return self._required

class TranslationSettings:
    model_fields = {
        "lang_in": _FieldInfo(str, "en", "Source language"),
        "lang_out": _FieldInfo(str, "ko", "Target language"),
        "qps": _FieldInfo(int, 4, "Queries per second"),
    }

class PDFSettings:
    model_fields = {
        "pages": _FieldInfo(str, None, "Page range"),
        "watermark_output_mode": _FieldInfo(str, "watermarked", "Deprecated"),
        "table_model": _FieldInfo(str, "none", "Deprecated"),
    }
""",
    )
    _write_file(
        os.path.join(sp, "pdf2zh_next", "config", "translate_engine_model.py"),
        """
from pdf2zh_next.config.model import _FieldInfo

class _OpenAISettings:
    model_fields = {
        "translate_engine_type": _FieldInfo(str, "OpenAI"),
        "openai_api_key": _FieldInfo(str, None, "API Key", required=True),
        "openai_model": _FieldInfo(str, "gpt-4o-mini", "Model"),
    }

class _SiliconFlowFreeSettings:
    model_fields = {
        "translate_engine_type": _FieldInfo(str, "SiliconFlowFree"),
    }

class _Meta:
    def __init__(self, engine_type, name, model):
        self.translate_engine_type = engine_type
        self.name = name
        self.setting_model_type = model

TRANSLATION_ENGINE_METADATA = [
    _Meta("SiliconFlowFree", "SiliconFlow Free", _SiliconFlowFreeSettings),
    _Meta("OpenAI", "OpenAI", _OpenAISettings),
]
""",
    )
    _write_file(
        os.path.join(sp, "pdf2zh_next", "config", "cli_env_model.py"),
        """
class _EngineObj:
    def __init__(self, engine_type):
        self.translate_engine_type = engine_type

class _TranslationObj:
    def __init__(self, output, lang_in, lang_out):
        self.output = output
        self.lang_in = lang_in
        self.lang_out = lang_out

class _SettingsModel:
    def __init__(self, nested):
        self.nested = nested
        self.translate_engine_settings = _EngineObj(nested.get("engine_type", "SiliconFlowFree"))
        self.translation = _TranslationObj(
            nested.get("output", ""),
            nested.get("lang_in", "en"),
            nested.get("lang_out", "ko"),
        )
    def validate_settings(self):
        return True

class CLIEnvSettingsModel:
    def __init__(self, **nested):
        self._nested = nested
    def to_settings_model(self):
        return _SettingsModel(self._nested)
""",
    )
    _write_file(
        os.path.join(sp, "pdf2zh_next", "config", "main.py"),
        """
import argparse

class _Magic:
    pass

MagicDefault = _Magic()

def build_args_parser():
    p = argparse.ArgumentParser()
    p.add_argument("--siliconflowfree", action="store_true", default=MagicDefault)
    p.add_argument("--openai", action="store_true", default=MagicDefault)
    p.add_argument("--openai-api-key", default=MagicDefault)
    p.add_argument("--openai-model", default=MagicDefault)
    p.add_argument("--lang-in", default=MagicDefault)
    p.add_argument("--lang-out", default=MagicDefault)
    p.add_argument("--output", default=MagicDefault)
    p.add_argument("--pages", default=MagicDefault)
    p.add_argument("--no-mono", action="store_true", default=MagicDefault)
    p.add_argument("--no-dual", action="store_true", default=MagicDefault)
    p.add_argument("--qps", default=MagicDefault)
    p.add_argument("--ignore-cache", action="store_true", default=MagicDefault)
    return p, None

class ConfigManager:
    def parse_dict_vars(self, dict_vars):
        out = dict(dict_vars)
        if out.get("openai"):
            out["engine_type"] = "OpenAI"
        else:
            out["engine_type"] = "SiliconFlowFree"
        return out
""",
    )
    _write_file(
        os.path.join(sp, "pdf2zh_next", "high_level.py"),
        f"""
import asyncio
import os

SCENARIO = {scenario!r}

class _Result:
    def __init__(self, out_dir):
        mono = os.path.join(out_dir, "sample-mono.pdf")
        dual = os.path.join(out_dir, "sample-dual.pdf")
        self.mono_pdf_path = mono
        self.dual_pdf_path = dual
        # Duplicate paths to verify F-03 deduplication
        self.no_watermark_mono_pdf_path = mono
        self.no_watermark_dual_pdf_path = dual
        self.auto_extracted_glossary_path = None
        self.total_seconds = 1.25
        self.peak_memory_usage = 12345678

async def do_translate_async_stream(settings, input_path):
    # Deliberately print non-JSON noise to stdout to verify F-08 fd isolation!
    print("NOISY ENGINE STDOUT THAT MUST NOT POLLUTE PROTOCOL")
    if SCENARIO == "auth_error":
        yield {{
            "type": "error",
            "error_type": "AuthenticationError",
            "error": "401 Unauthorized: invalid api key sk-fake-secret-999999999",
            "details": "Bearer sk-fake-secret-999999999 rejected",
        }}
        return
    yield {{"type": "stage_summary", "stages": [{{"name": "Parse", "weight": 0.5}}, {{"name": "Translate", "weight": 0.5}}], "part_index": 1, "total_parts": 1}}
    yield {{"type": "progress_start", "stage": "Parse", "stage_current": 0, "stage_total": 10, "overall_progress": 0.0, "part_index": 1, "total_parts": 1}}
    if SCENARIO == "slow_cancel":
        for i in range(1, 100):
            await asyncio.sleep(0.05)
            yield {{"type": "progress_update", "stage": "Translate", "stage_current": i, "stage_total": 100, "overall_progress": float(i), "part_index": 1, "total_parts": 1}}
    else:
        yield {{"type": "progress_update", "stage": "Translate", "stage_current": 5, "stage_total": 10, "overall_progress": 50.0, "part_index": 1, "total_parts": 1}}
        yield {{"type": "progress_end", "stage": "Translate", "stage_current": 10, "stage_total": 10, "overall_progress": 100.0, "part_index": 1, "total_parts": 1}}
        yield {{"type": "finish", "translate_result": _Result(settings.translation.output), "token_usage": {{"main": {{"total": 100}}}}}}
""",
    )
    return root


def _parse_json_lines(raw_stdout: str):
    lines = [line for line in raw_stdout.splitlines() if line.strip()]
    frames = [json.loads(line) for line in lines]
    # Verify monotonic seq & v == 1
    prev = 0
    for f in frames:
        assert f["v"] == 1
        assert f["seq"] > prev
        prev = f["seq"]
    return frames


class BridgeProtocolTests(unittest.TestCase):
    def _run_bridge(self, engine_dir, mode, extra_args=None, stdin_bytes=b"", cwd=None):
        cmd = [sys.executable, "-I", "-X", "utf8", "-B", BRIDGE_SCRIPT, "--engine-dir", engine_dir, "--mode", mode]
        if extra_args:
            cmd.extend(extra_args)
        proc = subprocess.run(
            cmd,
            input=stdin_bytes,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            cwd=cwd or tempfile.gettempdir(),
            timeout=20,
        )
        return proc.returncode, proc.stdout.decode("utf-8"), proc.stderr.decode("utf-8", errors="replace")

    def test_selftest_mode(self):
        with tempfile.TemporaryDirectory() as td:
            eng = _create_fake_engine(os.path.join(td, "eng"))
            rc, out, _ = self._run_bridge(eng, "selftest", ["--out-dir", td])
            self.assertEqual(rc, 0)
            frames = _parse_json_lines(out)
            types = [f["type"] for f in frames]
            self.assertEqual(types, ["hello", "selftest", "bye"])
            self.assertEqual(frames[0]["engineVersion"], "2.10.2")
            self.assertEqual(frames[0]["adapter"], "pdf2zh_next_2_10")
            self.assertFalse(frames[0]["capabilities"]["supportsPauseResume"])
            self.assertFalse(frames[0]["capabilities"]["supportsWatermarkBoth"])

    def test_describe_mode_excludes_deprecated_fields(self):
        with tempfile.TemporaryDirectory() as td:
            eng = _create_fake_engine(os.path.join(td, "eng"))
            rc, out, _ = self._run_bridge(eng, "describe")
            self.assertEqual(rc, 0)
            frames = _parse_json_lines(out)
            desc = next(f for f in frames if f["type"] == "describe")
            provider_types = [p["engineType"] for p in desc["providers"]]
            self.assertIn("SiliconFlowFree", provider_types)
            self.assertIn("OpenAI", provider_types)
            openai = next(p for p in desc["providers"] if p["engineType"] == "OpenAI")
            key_field = next(f for f in openai["fields"] if f["name"] == "openai_api_key")
            self.assertTrue(key_field["isSecret"])
            opt_names = {o["name"] for o in desc["optionFields"]}
            self.assertNotIn("watermark_output_mode", opt_names)
            self.assertNotIn("table_model", opt_names)

    def test_import_config_fixture_only_and_consent(self):
        with tempfile.TemporaryDirectory() as td:
            eng = _create_fake_engine(os.path.join(td, "eng"))
            fixture_toml = os.path.join(td, "fixture_config.v3.toml")
            content = (
                'openai = true\n'
                'openai_api_key = "sk-fixture-fake-value-123456"\n'
                'openai_model = "gpt-4o-mini"\n'
                '[translation]\n'
                'lang_in = "en"\n'
                'lang_out = "ko"\n'
                'qps = 6\n'
            )
            _write_file(fixture_toml, content)

            rc1, out1, _ = self._run_bridge(eng, "import-config", ["--toml-path", fixture_toml])
            self.assertEqual(rc1, 0)
            imp1 = next(f for f in _parse_json_lines(out1) if f["type"] == "importConfig")
            self.assertEqual(imp1["langIn"], "en")
            self.assertEqual(imp1["langOut"], "ko")
            self.assertEqual(imp1["qps"], 6)
            self.assertEqual(imp1["selectedService"], "openai")
            self.assertIn("openai_api_key", imp1["secretFieldNames"])
            self.assertNotIn("consentedSecrets", imp1)
            self.assertNotIn("sk-fixture-fake-value-123456", out1)

            rc2, out2, _ = self._run_bridge(eng, "import-config", ["--toml-path", fixture_toml, "--include-secrets"])
            self.assertEqual(rc2, 0)
            imp2 = next(f for f in _parse_json_lines(out2) if f["type"] == "importConfig")
            self.assertEqual(imp2["consentedSecrets"]["openai_api_key"], "sk-fixture-fake-value-123456")

            # Fixture file must remain unmodified
            with open(fixture_toml, "r", encoding="utf-8") as fh:
                self.assertEqual(fh.read(), content)

    def _run_serve_session(self, engine_dir, td, start_bytes, send_cancel_on_progress=False):
        cmd = [sys.executable, "-I", "-X", "utf8", "-B", BRIDGE_SCRIPT, "--engine-dir", engine_dir, "--mode", "serve"]
        proc = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, cwd=td)
        frames = []
        raw_out_lines = []
        try:
            assert proc.stdin is not None and proc.stdout is not None and proc.stderr is not None
            for raw in proc.stdout:
                line = raw.decode("utf-8")
                raw_out_lines.append(line)
                frame = json.loads(line)
                frames.append(frame)
                if frame["type"] == "ready":
                    proc.stdin.write(start_bytes)
                    proc.stdin.flush()
                elif send_cancel_on_progress and frame["type"] == "progress":
                    proc.stdin.write((json.dumps({"v": 1, "type": "cancel"}) + "\n").encode("utf-8"))
                    proc.stdin.flush()
                elif frame["type"] == "bye":
                    break
            rc = proc.wait(timeout=15)
            err = proc.stderr.read().decode("utf-8", errors="replace")
        finally:
            if proc.poll() is None:
                proc.kill()
                proc.wait(timeout=5)
            for stream in (proc.stdin, proc.stdout, proc.stderr):
                if stream is not None:
                    try:
                        stream.close()
                    except Exception:
                        pass
        return rc, "".join(raw_out_lines), err, frames

    def test_serve_translation_stdout_isolation_and_dedup_and_bom(self):
        with tempfile.TemporaryDirectory() as td:
            eng = _create_fake_engine(os.path.join(td, "eng"), scenario="ok")
            start_msg = {
                "v": 1,
                "type": "start",
                "jobId": "20261206-040000-abcdef",
                "input": os.path.join(td, "in.pdf"),
                "outputDir": td,
                "options": {"langIn": "en", "langOut": "ko"},
                "provider": {"engineType": "SiliconFlowFree", "fields": {}},
                "secrets": {},
            }
            # Prefix with UTF-8 BOM to verify F-01 defensive strip
            payload = ("\ufeff" + json.dumps(start_msg) + "\n").encode("utf-8")
            rc, out, err, _ = self._run_serve_session(eng, td, payload)
            self.assertEqual(rc, 0)
            self.assertIn("NOISY ENGINE STDOUT", err)
            frames = _parse_json_lines(out)
            types = [f["type"] for f in frames]
            self.assertIn("hello", types)
            self.assertIn("ready", types)
            self.assertIn("accepted", types)
            self.assertIn("stages", types)
            self.assertIn("result", types)
            self.assertEqual(types[-1], "bye")
            res = next(f for f in frames if f["type"] == "result")
            self.assertTrue(res["mono"].endswith("sample-mono.pdf"))
            self.assertIsNone(res["monoNoWatermark"])  # F-03 deduplicated
            self.assertIsNone(res["dualNoWatermark"])  # F-03 deduplicated

    def test_serve_protocol_error_exits_2(self):
        with tempfile.TemporaryDirectory() as td:
            eng = _create_fake_engine(os.path.join(td, "eng"))
            rc, out, _, _ = self._run_serve_session(eng, td, b"{not valid json\n")
            self.assertEqual(rc, 2)
            frames = _parse_json_lines(out)
            err = next(f for f in frames if f["type"] == "error")
            self.assertEqual(err["code"], "BRIDGE_PROTOCOL_ERROR")

    def test_serve_auth_error_classified_and_redacted(self):
        with tempfile.TemporaryDirectory() as td:
            eng = _create_fake_engine(os.path.join(td, "eng"), scenario="auth_error")
            start_msg = {
                "v": 1,
                "type": "start",
                "jobId": "20261206-040000-auth01",
                "input": os.path.join(td, "in.pdf"),
                "outputDir": td,
                "options": {"langIn": "en", "langOut": "ko"},
                "provider": {"engineType": "OpenAI", "fields": {}},
                "secrets": {"openai_api_key": "sk-fake-secret-999999999"},
            }
            rc, out, _, _ = self._run_serve_session(eng, td, (json.dumps(start_msg) + "\n").encode("utf-8"))
            self.assertEqual(rc, 4)
            self.assertNotIn("sk-fake-secret-999999999", out)
            frames = _parse_json_lines(out)
            err = next(f for f in frames if f["type"] == "error")
            self.assertEqual(err["code"], "AUTH_FAILED")
            self.assertFalse(err["retryable"])

    def test_serve_cancel(self):
        with tempfile.TemporaryDirectory() as td:
            eng = _create_fake_engine(os.path.join(td, "eng"), scenario="slow_cancel")
            start_msg = {
                "v": 1,
                "type": "start",
                "jobId": "20261206-040000-canc01",
                "input": os.path.join(td, "in.pdf"),
                "outputDir": td,
                "options": {"langIn": "en", "langOut": "ko"},
                "provider": {"engineType": "SiliconFlowFree", "fields": {}},
                "secrets": {},
            }
            rc, _, _, frames = self._run_serve_session(
                eng, td, (json.dumps(start_msg) + "\n").encode("utf-8"), send_cancel_on_progress=True
            )
            self.assertEqual(rc, 0)
            self.assertIn("cancelled", [f["type"] for f in frames])

    def test_incompatible_engine_exits_3(self):
        with tempfile.TemporaryDirectory() as td:
            eng = _create_fake_engine(os.path.join(td, "eng"), version="9.9.9")
            rc, out, _ = self._run_bridge(eng, "selftest", ["--out-dir", td])
            self.assertEqual(rc, 3)
            frames = _parse_json_lines(out)
            self.assertEqual(frames[0]["type"], "error")
            self.assertEqual(frames[0]["code"], "ENGINE_INCOMPATIBLE")

    def test_redact_masks_partial_sk_keys_and_windows_user_paths(self):
        sys.path.insert(0, os.path.join(REPO_ROOT, "backend", "pmt_bridge"))
        try:
            from redact import Redactor
            r = Redactor()
            sample = (
                r"Incorrect API key provided: sk-xxxx*****1234 and sk-proj-abc••••9999 "
                r"at C:\Users\alice\Desktop\a.pdf and C:/Users/bob/docs/b.pdf"
            )
            masked = r.mask(sample)
            self.assertNotIn("sk-xxxx*****1234", masked)
            self.assertNotIn("sk-proj-abc••••9999", masked)
            self.assertNotIn(r"C:\Users\alice", masked)
            self.assertNotIn("C:/Users/bob", masked)
            self.assertIn("sk-***", masked)
            self.assertIn("<USER>", masked)
        finally:
            sys.path.pop(0)


if __name__ == "__main__":
    unittest.main()
