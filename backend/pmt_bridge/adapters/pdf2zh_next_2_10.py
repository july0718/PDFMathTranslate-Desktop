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
# Internal metadata fields on pdf2zh_next engine models that are NOT CLI arguments.
_INTERNAL_PROVIDER_FIELDS = {"translate_engine_type", "support_llm"}


class InvalidProviderFieldError(ValueError):
    """Raised when provider or termProvider specifies an unknown engine or field outside its describe schema."""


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

    def _get_provider_registry(self) -> Tuple[List[Dict[str, Any]], Dict[str, Dict[str, Any]]]:
        """Build canonical provider metadata and case-insensitive lookup from TRANSLATION_ENGINE_METADATA."""
        from pdf2zh_next.config.translate_engine_model import TRANSLATION_ENGINE_METADATA

        entries: List[Dict[str, Any]] = []
        lookup: Dict[str, Dict[str, Any]] = {}
        for meta in TRANSLATION_ENGINE_METADATA:
            engine_type = getattr(meta, "translate_engine_type", None) or str(meta)
            display_name = getattr(meta, "name", None) or engine_type
            cli_flag = getattr(meta, "cli_flag_name", None) or engine_type.lower()
            cli_detail = getattr(meta, "cli_detail_field_name", None)
            if cli_detail is None:
                cli_detail = f"{cli_flag}_detail"
            setting_model = getattr(meta, "setting_model_type", None) or getattr(meta, "model", None)
            model_fields = getattr(setting_model, "model_fields", None) if setting_model is not None else None

            fields: List[Dict[str, Any]] = []
            allowed_fields: set = set()
            if isinstance(model_fields, dict):
                for fname, finfo in model_fields.items():
                    if fname in _INTERNAL_PROVIDER_FIELDS:
                        continue
                    allowed_fields.add(fname)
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

            entry = {
                "engineType": engine_type,
                "displayName": display_name,
                "cliFlag": cli_flag,
                "detailSection": cli_detail,
                "fields": fields,
                "allowedFields": allowed_fields,
            }
            entries.append(entry)
            for alias in (engine_type, cli_flag, display_name):
                if alias:
                    lookup[str(alias).strip().lower()] = entry

        return entries, lookup

    def describe(self) -> Dict[str, Any]:
        entries, _ = self._get_provider_registry()
        providers: List[Dict[str, Any]] = [
            {
                "engineType": e["engineType"],
                "displayName": e["displayName"],
                "fields": e["fields"],
            }
            for e in entries
        ]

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

        _, provider_lookup = self._get_provider_registry()

        opts = start.get("options") or {}
        provider = start["provider"]
        raw_engine_type = str(provider.get("engineType") or "").strip()
        provider_entry = provider_lookup.get(raw_engine_type.lower())
        if provider_entry is None:
            raise InvalidProviderFieldError(f"Unknown translation provider: '{raw_engine_type}'")

        allowed_fields = provider_entry["allowedFields"]
        argv: List[str] = ["--" + provider_entry["cliFlag"]]

        # Strictly validate every provider field & secret against this provider's describe schema allowlist.
        # Pass every valued option as a single "--key=value" token so values starting with "-"
        # (e.g. a model name like "--clitranslator-command=x") are never misparsed by argparse as flags.
        for key, value in list((provider.get("fields") or {}).items()) + list((start.get("secrets") or {}).items()):
            key_str = str(key)
            if key_str.startswith("term__"):
                continue
            if value is None:
                continue
            if key_str not in allowed_fields:
                raise InvalidProviderFieldError(
                    f"Field '{key_str}' is not valid for provider '{provider_entry['engineType']}'."
                )
            cli_key = "--" + key_str.replace("_", "-")
            if isinstance(value, bool):
                if value:
                    argv.append(cli_key)
            else:
                argv.append(f"{cli_key}={value}")

        term_provider = start.get("termProvider")
        if isinstance(term_provider, dict) and term_provider.get("engineType"):
            raw_term_engine = str(term_provider["engineType"]).strip()
            term_entry = provider_lookup.get(raw_term_engine.lower())
            if term_entry is None:
                raise InvalidProviderFieldError(f"Unknown term translation provider: '{raw_term_engine}'")
            term_allowed = term_entry["allowedFields"]
            argv.append("--term-" + term_entry["cliFlag"])
            for key, value in (term_provider.get("fields") or {}).items():
                if value is None:
                    continue
                key_str = str(key)
                if key_str not in term_allowed:
                    raise InvalidProviderFieldError(
                        f"Term field '{key_str}' is not valid for provider '{term_entry['engineType']}'."
                    )
                cli_key = "--term-" + key_str.replace("_", "-")
                if isinstance(value, bool):
                    if value:
                        argv.append(cli_key)
                else:
                    argv.append(f"{cli_key}={value}")
            for key, value in (start.get("secrets") or {}).items():
                if value is None or not str(key).startswith("term__"):
                    continue
                raw_field = str(key)[len("term__"):]
                if raw_field not in term_allowed:
                    raise InvalidProviderFieldError(
                        f"Term secret field '{raw_field}' is not valid for provider '{term_entry['engineType']}'."
                    )
                argv.append(f"--term-{raw_field.replace('_', '-')}={value}")
            if term_provider.get("qpsOverride") is not None:
                argv.append(f"--term-qps={term_provider['qpsOverride']}")
            if term_provider.get("poolMaxWorkersOverride") is not None:
                argv.append(f"--term-pool-max-workers={term_provider['poolMaxWorkersOverride']}")

        argv.append(f"--lang-in={opts.get('langIn') or 'en'}")
        argv.append(f"--lang-out={opts.get('langOut') or 'ko'}")
        argv.append(f"--output={start['outputDir']}")

        def add_val(opt_key: str, cli_flag: str) -> None:
            v = opts.get(opt_key)
            if v is not None and v != "":
                argv.append(f"{cli_flag}={v}")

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
            argv.append("--glossaries=" + ",".join(str(p) for p in glossaries))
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
                    argv.append(f"{flag}={v}")

        parser, _ = build_args_parser()
        try:
            args = parser.parse_args(argv)
        except SystemExit as exc:
            raise ValueError(f"Engine argument parsing failed (code={exc.code}).") from None
        flat = {k.replace("-", "_"): v for k, v in vars(args).items() if v is not MagicDefault}
        nested = ConfigManager().parse_dict_vars(dict_vars=flat)
        settings = CLIEnvSettingsModel(**nested).to_settings_model()
        settings.validate_settings()
        return settings

    def import_config(self, toml_path: str, include_secrets: bool = False) -> Dict[str, Any]:
        """Read-only import of a legacy TOML config file (never modifies the file).

        Extracts ONLY:
        - translation defaults (lang_in, lang_out, qps),
        - canonical selected service name from describe metadata,
        - fields from that selected service's <service>_detail section (or matching top-level keys)
          strictly intersected with that service's describe schema fields.
        Ignores gui_settings, other services' *_detail, term_*_detail, config_file, report_interval,
        and boolean service flags.
        """
        if not os.path.isfile(toml_path):
            raise FileNotFoundError(f"Config file not found: {toml_path}")

        if tomllib is not None:
            with open(toml_path, "rb") as fh:
                data = tomllib.load(fh)
        else:
            import tomlkit
            with open(toml_path, "r", encoding="utf-8") as fh:
                data = dict(tomlkit.load(fh))

        entries, provider_lookup = self._get_provider_registry()

        translation = data.get("translation") if isinstance(data.get("translation"), dict) else {}
        lang_in = translation.get("lang_in") or data.get("lang_in")
        lang_out = translation.get("lang_out") or data.get("lang_out")
        qps = translation.get("qps") or data.get("qps")

        # 1. Identify active service strictly via describe metadata (canonical engineType).
        selected_entry: Optional[Dict[str, Any]] = None
        te_settings = data.get("translate_engine_settings")
        if isinstance(te_settings, dict):
            raw_type = te_settings.get("translate_engine_type")
            if isinstance(raw_type, str) and raw_type.strip():
                selected_entry = provider_lookup.get(raw_type.strip().lower())

        if selected_entry is None:
            for entry in entries:
                flag = entry["cliFlag"]
                if data.get(flag) is True:
                    selected_entry = entry
                    break

        selected_service: Optional[str] = selected_entry["engineType"] if selected_entry is not None else None
        non_secret: Dict[str, Any] = {}
        secret_names: List[str] = []
        consented_secrets: Dict[str, str] = {}

        # 2. Extract ONLY fields belonging to the selected service intersected with its describe schema.
        if selected_entry is not None:
            allowed_fields = selected_entry["allowedFields"]
            candidate_sources: List[Dict[str, Any]] = []

            # Primary: [<service>_detail] section (actual config.v3.toml layout)
            detail_section = selected_entry.get("detailSection")
            if detail_section and isinstance(data.get(detail_section), dict):
                candidate_sources.append(data[detail_section])

            # Also support [translate_engine_settings] if fields are directly inside it
            if isinstance(te_settings, dict):
                candidate_sources.append(te_settings)

            # Secondary: flat top-level keys ONLY when they match allowed_fields for this service
            candidate_sources.append(data)

            seen_fields: set = set()
            for src in candidate_sources:
                for fk, fv in src.items():
                    if fk not in allowed_fields or fk in seen_fields:
                        continue
                    if fv is None or isinstance(fv, dict):
                        continue
                    seen_fields.add(fk)
                    if _is_secret_field(fk):
                        sval = str(fv).strip()
                        if sval:
                            secret_names.append(fk)
                            if include_secrets:
                                consented_secrets[fk] = sval
                    else:
                        non_secret[fk] = _json_safe(fv)

        result: Dict[str, Any] = {
            "sourcePath": os.path.abspath(toml_path),
            "langIn": lang_in,
            "langOut": lang_out,
            "qps": int(qps) if isinstance(qps, int) and not isinstance(qps, bool) else None,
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
