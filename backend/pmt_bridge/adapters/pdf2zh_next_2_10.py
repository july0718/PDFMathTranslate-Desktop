"""Adapter for PDFMathTranslate-next 2.10.x / BabelDOC 0.7.x (protocol v1).

Uses the Phase 0 verified configuration path:
  build_args_parser() -> parse_dict_vars() -> CLIEnvSettingsModel.to_settings_model() -> validate_settings()
Never reads or writes config.v3.toml during translation or selftest.
"""
import asyncio
import json
import os
import re
import time
from typing import Any, Callable, Dict, List, Optional, Tuple

try:
    import tomllib  # Python 3.11+ stdlib
except ImportError:
    tomllib = None  # type: ignore


_SECRET_FIELD_HINTS = ("api_key", "apikey", "secret", "token", "password", "auth_key", "access_key")
# F-03 / F-04: deprecated or non-functional in BabelDOC 0.7.1 — do not expose in UI schema.
_HIDDEN_OPTION_FIELDS = {"watermark_output_mode", "table_model"}


def _load_error_rules() -> List[Dict[str, Any]]:
    path = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "error_patterns.json")
    try:
        with open(path, "r", encoding="utf-8") as fh:
            data = json.load(fh)
            return list(data.get("rules", []))
    except Exception:
        return []


_ERROR_RULES = _load_error_rules()


def classify_error(engine_error_type: Optional[str], message: str, detail: str = "") -> Tuple[str, bool]:
    combined = f"{engine_error_type or ''}\n{message or ''}\n{detail or ''}"
    for rule in _ERROR_RULES:
        etypes = rule.get("engineErrorTypes") or []
        if engine_error_type and engine_error_type in etypes:
            return rule["code"], bool(rule.get("retryable", True))
        pattern = rule.get("pattern")
        if pattern and re.search(pattern, combined):
            return rule["code"], bool(rule.get("retryable", True))
    return "UNEXPECTED", True


def _is_secret_field(name: str) -> bool:
    low = name.lower()
    return any(hint in low for hint in _SECRET_FIELD_HINTS)


def _json_safe(value: Any) -> Any:
    if value is None or isinstance(value, (bool, int, float, str)):
        return value
    if isinstance(value, (list, tuple)):
        return [_json_safe(v) for v in value]
    if isinstance(value, dict):
        return {str(k): _json_safe(v) for k, v in value.items()}
    return str(value)


def _path_or_none(value: Any) -> Optional[str]:
    if not value:
        return None
    s = str(value).strip()
    return s if s else None


class Pdf2zhNext210Adapter:
    id = "pdf2zh_next_2_10"
    verified_versions = ("2.10.2",)

    def matches(self, version: str) -> bool:
        return isinstance(version, str) and version.startswith("2.10.")

    def capabilities(self) -> Dict[str, Any]:
        return {
            "supportsCancel": True,
            "supportsStructuredProgress": True,
            "supportsTokenUsage": True,
            "supportsGlossary": True,
            "supportsAutoGlossary": True,
            "supportsWatermarkBoth": False,  # F-03: BabelDOC 0.7.1 no longer applies watermarks
            "supportsPartSplit": True,
            "supportsTableTranslation": True,
            "supportsPauseResume": False,
        }

    def describe(self) -> Dict[str, Any]:
        from pdf2zh_next.config.translate_engine_model import TRANSLATION_ENGINE_METADATA

        providers: List[Dict[str, Any]] = []
        for meta in TRANSLATION_ENGINE_METADATA:
            engine_type = getattr(meta, "translate_engine_type", None) or str(meta)
            display_name = getattr(meta, "name", None) or engine_type
            setting_model = getattr(meta, "setting_model_type", None) or getattr(meta, "model", None)
            fields: List[Dict[str, Any]] = []
            model_fields = getattr(setting_model, "model_fields", None) if setting_model is not None else None
            if isinstance(model_fields, dict):
                for fname, finfo in model_fields.items():
                    if fname == "translate_engine_type":
                        continue
                    annotation = getattr(finfo, "annotation", str)
                    type_name = getattr(annotation, "__name__", str(annotation))
                    default_val = getattr(finfo, "default", None)
                    is_required = False
                    if hasattr(finfo, "is_required"):
                        try:
                            is_required = bool(finfo.is_required())
                        except Exception:
                            is_required = False
                    if str(type(default_val).__name__) == "PydanticUndefinedType":
                        default_val = None
                    fields.append({
                        "name": fname,
                        "type": type_name,
                        "required": is_required,
                        "isSecret": _is_secret_field(fname),
                        "defaultValue": _json_safe(default_val),
                        "description": getattr(finfo, "description", None),
                    })
            providers.append({
                "engineType": engine_type,
                "displayName": display_name,
                "fields": fields,
            })

        option_fields: List[Dict[str, Any]] = []
        try:
            from pdf2zh_next.config.model import PDFSettings, TranslationSettings
            for section, model_cls in (("translation", TranslationSettings), ("pdf", PDFSettings)):
                mfields = getattr(model_cls, "model_fields", None)
                if isinstance(mfields, dict):
                    for fname, finfo in mfields.items():
                        if fname in _HIDDEN_OPTION_FIELDS:
                            continue
                        annotation = getattr(finfo, "annotation", str)
                        type_name = getattr(annotation, "__name__", str(annotation))
                        default_val = getattr(finfo, "default", None)
                        if str(type(default_val).__name__) == "PydanticUndefinedType":
                            default_val = None
                        option_fields.append({
                            "section": section,
                            "name": fname,
                            "type": type_name,
                            "defaultValue": _json_safe(default_val),
                            "description": getattr(finfo, "description", None),
                        })
        except Exception:
            pass

        return {
            "providers": providers,
            "optionFields": option_fields,
        }

    def build_settings(self, start: Dict[str, Any]) -> Any:
        """Build validated SettingsModel in-memory without touching config.v3.toml."""
        from pdf2zh_next.config.cli_env_model import CLIEnvSettingsModel
        from pdf2zh_next.config.main import ConfigManager, MagicDefault, build_args_parser

        opts = start.get("options") or {}
        provider = start["provider"]
        engine_type = provider["engineType"]
        argv: List[str] = ["--" + engine_type.lower()]

        for key, value in list((provider.get("fields") or {}).items()) + list((start.get("secrets") or {}).items()):
            if value is None:
                continue
            if str(key).startswith("term__"):
                continue
            cli_key = "--" + str(key).replace("_", "-")
            if isinstance(value, bool):
                if value:
                    argv.append(cli_key)
            else:
                argv += [cli_key, str(value)]

        term_provider = start.get("termProvider")
        if isinstance(term_provider, dict) and term_provider.get("engineType"):
            term_engine = str(term_provider["engineType"])
            argv.append("--term-" + term_engine.lower())
            for key, value in (term_provider.get("fields") or {}).items():
                if value is None:
                    continue
                cli_key = "--term-" + str(key).replace("_", "-")
                if isinstance(value, bool):
                    if value:
                        argv.append(cli_key)
                else:
                    argv += [cli_key, str(value)]
            for key, value in (start.get("secrets") or {}).items():
                if value is None or not str(key).startswith("term__"):
                    continue
                raw_field = str(key)[len("term__"):]
                argv += ["--term-" + raw_field.replace("_", "-"), str(value)]
            if term_provider.get("qpsOverride") is not None:
                argv += ["--term-qps", str(term_provider["qpsOverride"])]
            if term_provider.get("poolMaxWorkersOverride") is not None:
                argv += ["--term-pool-max-workers", str(term_provider["poolMaxWorkersOverride"])]

        argv += ["--lang-in", str(opts.get("langIn") or "en")]
        argv += ["--lang-out", str(opts.get("langOut") or "ko")]
        argv += ["--output", str(start["outputDir"])]

        def add_val(opt_key: str, cli_flag: str) -> None:
            v = opts.get(opt_key)
            if v is not None and v != "":
                argv.extend([cli_flag, str(v)])

        def add_flag(opt_key: str, cli_flag: str, invert: bool = False) -> None:
            v = opts.get(opt_key)
            if v is None:
                return
            flag_on = (not bool(v)) if invert else bool(v)
            if flag_on:
                argv.append(cli_flag)

        add_val("pages", "--pages")
        add_flag("outputMono", "--no-mono", invert=True)
        add_flag("outputDual", "--no-dual", invert=True)
        add_flag("dualTranslateFirst", "--dual-translate-first")
        add_flag("useAlternatingPagesDual", "--use-alternating-pages-dual")
        add_val("qps", "--qps")
        add_val("poolMaxWorkers", "--pool-max-workers")
        add_flag("ignoreCache", "--ignore-cache")
        add_val("customSystemPrompt", "--custom-system-prompt")
        glossaries = opts.get("glossaryPaths")
        if isinstance(glossaries, list) and glossaries:
            argv += ["--glossaries", ",".join(str(p) for p in glossaries)]
        add_flag("autoExtractGlossary", "--no-auto-extract-glossary", invert=True)
        add_flag("saveAutoExtractedGlossary", "--save-auto-extracted-glossary")
        add_val("minTextLength", "--min-text-length")
        add_val("primaryFontFamily", "--primary-font-family")
        add_flag("onlyIncludeTranslatedPage", "--only-include-translated-page")
        add_val("maxPagesPerPart", "--max-pages-per-part")
        add_flag("translateTableText", "--translate-table-text")
        add_flag("skipScannedDetection", "--skip-scanned-detection")
        add_flag("ocrWorkaround", "--ocr-workaround")
        add_flag("autoEnableOcrWorkaround", "--auto-enable-ocr-workaround")
        add_flag("enhanceCompatibility", "--enhance-compatibility")
        add_flag("skipClean", "--skip-clean")
        add_flag("disableRichTextTranslate", "--disable-rich-text-translate")
        add_flag("splitShortLines", "--split-short-lines")
        add_val("shortLineSplitFactor", "--short-line-split-factor")
        add_val("formularFontPattern", "--formular-font-pattern")
        add_val("formularCharPattern", "--formular-char-pattern")
        add_flag("mergeAlternatingLineNumbers", "--no-merge-alternating-line-numbers", invert=True)
        add_flag("removeNonFormulaLines", "--no-remove-non-formula-lines", invert=True)
        add_val("nonFormulaLineIouThreshold", "--non-formula-line-iou-threshold")
        add_val("figureTableProtectionThreshold", "--figure-table-protection-threshold")
        add_flag("skipFormulaOffsetCalculation", "--skip-formula-offset-calculation")
        add_val("rpcDoclayout", "--rpc-doclayout")

        extra = opts.get("extra")
        if isinstance(extra, dict):
            for k, v in extra.items():
                if k in _HIDDEN_OPTION_FIELDS or v is None:
                    continue
                flag = "--" + str(k).replace("_", "-")
                if isinstance(v, bool):
                    if v:
                        argv.append(flag)
                else:
                    argv += [flag, str(v)]

        parser, _ = build_args_parser()
        args = parser.parse_args(argv)
        flat = {k.replace("-", "_"): v for k, v in vars(args).items() if v is not MagicDefault}
        nested = ConfigManager().parse_dict_vars(dict_vars=flat)
        settings = CLIEnvSettingsModel(**nested).to_settings_model()
        settings.validate_settings()
        return settings

    def import_config(self, toml_path: str, include_secrets: bool = False) -> Dict[str, Any]:
        """Read-only import of a legacy TOML config file (never modifies the file)."""
        if not os.path.isfile(toml_path):
            raise FileNotFoundError(f"Config file not found: {toml_path}")

        if tomllib is not None:
            with open(toml_path, "rb") as fh:
                data = tomllib.load(fh)
        else:
            import tomlkit
            with open(toml_path, "r", encoding="utf-8") as fh:
                data = dict(tomlkit.load(fh))

        translation = data.get("translation") if isinstance(data.get("translation"), dict) else {}
        lang_in = translation.get("lang_in") or data.get("lang_in")
        lang_out = translation.get("lang_out") or data.get("lang_out")
        qps = translation.get("qps") or data.get("qps")

        selected_service = None
        non_secret: Dict[str, Any] = {}
        secret_names: List[str] = []
        consented_secrets: Dict[str, str] = {}

        # Scan top-level or [translate_engine] / service sections without writing anything.
        for key, val in data.items():
            if key in ("translation", "pdf", "gui", "basic"):
                continue
            if isinstance(val, bool) and val and selected_service is None:
                selected_service = key
            elif isinstance(val, dict):
                for fk, fv in val.items():
                    full_key = f"{key}.{fk}"
                    if _is_secret_field(fk):
                        if fv:
                            secret_names.append(full_key)
                            if include_secrets:
                                consented_secrets[full_key] = str(fv)
                    else:
                        non_secret[full_key] = _json_safe(fv)
            else:
                if _is_secret_field(key):
                    if val:
                        secret_names.append(key)
                        if include_secrets:
                            consented_secrets[key] = str(val)
                else:
                    non_secret[key] = _json_safe(val)

        result: Dict[str, Any] = {
            "sourcePath": os.path.abspath(toml_path),
            "langIn": lang_in,
            "langOut": lang_out,
            "qps": int(qps) if isinstance(qps, int) else None,
            "selectedService": selected_service,
            "nonSecretFields": non_secret,
            "secretFieldNames": secret_names,
        }
        if include_secrets:
            result["consentedSecrets"] = consented_secrets
        return result

    async def run(
        self,
        start: Dict[str, Any],
        emit: Callable[..., None],
        cancel_event: Any,
    ) -> str:
        from pdf2zh_next.high_level import do_translate_async_stream

        settings = self.build_settings(start)
        emit("accepted", jobId=start.get("jobId"))

        last_progress = 0.0
        agen = do_translate_async_stream(settings, start["input"])

        def progress_fields(ev: Dict[str, Any]) -> Dict[str, Any]:
            return {
                "stage": ev.get("stage") or "",
                "stageCurrent": ev.get("stage_current") or 0,
                "stageTotal": ev.get("stage_total") or 0,
                "overall": ev.get("overall_progress") or 0.0,
                "partIndex": ev.get("part_index") or 1,
                "totalParts": ev.get("total_parts") or 1,
            }

        async def consume() -> str:
            nonlocal last_progress
            async for ev in agen:
                et = ev.get("type")
                if et == "stage_summary":
                    emit(
                        "stages",
                        stages=ev.get("stages") or [],
                        partIndex=ev.get("part_index") or 1,
                        totalParts=ev.get("total_parts") or 1,
                    )
                elif et in ("progress_start", "progress_end"):
                    emit("progress", **progress_fields(ev))
                elif et == "progress_update":
                    now = time.monotonic()
                    if now - last_progress >= 0.2:
                        last_progress = now
                        emit("progress", **progress_fields(ev))
                elif et == "finish":
                    r = ev.get("translate_result")
                    mono = _path_or_none(getattr(r, "mono_pdf_path", None))
                    dual = _path_or_none(getattr(r, "dual_pdf_path", None))
                    mono_nw = _path_or_none(getattr(r, "no_watermark_mono_pdf_path", None))
                    dual_nw = _path_or_none(getattr(r, "no_watermark_dual_pdf_path", None))
                    # F-03: deduplicate no_watermark paths when identical to mono/dual
                    if mono_nw and mono and os.path.normcase(os.path.abspath(mono_nw)) == os.path.normcase(os.path.abspath(mono)):
                        mono_nw = None
                    if dual_nw and dual and os.path.normcase(os.path.abspath(dual_nw)) == os.path.normcase(os.path.abspath(dual)):
                        dual_nw = None
                    emit(
                        "result",
                        mono=mono,
                        dual=dual,
                        monoNoWatermark=mono_nw,
                        dualNoWatermark=dual_nw,
                        autoGlossary=_path_or_none(getattr(r, "auto_extracted_glossary_path", None)),
                        totalSeconds=getattr(r, "total_seconds", 0.0) or 0.0,
                        peakMemory=getattr(r, "peak_memory_usage", None),
                        tokenUsage=_json_safe(ev.get("token_usage")),
                    )
                    return "finished"
                elif et == "error":
                    etype = ev.get("error_type")
                    emsg = str(ev.get("error") or "Translation error")
                    edetail = str(ev.get("details") or "")[:4000]
                    code, retryable = classify_error(etype, emsg, edetail)
                    emit(
                        "error",
                        code=code,
                        engineErrorType=etype,
                        message=emsg,
                        detail=edetail,
                        retryable=retryable,
                    )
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
        except Exception as exc:
            code, retryable = classify_error(type(exc).__name__, str(exc))
            emit(
                "error",
                code=code,
                engineErrorType=type(exc).__name__,
                message=f"{type(exc).__name__}: {exc}",
                detail="",
                retryable=retryable,
            )
            return "error"
