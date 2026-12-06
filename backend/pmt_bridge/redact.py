"""Secret and user-path redaction helpers for pmt_bridge."""
import os
import re
from typing import Iterable, List

_BEARER_RE = re.compile(r"(?i)(Bearer\s+)[A-Za-z0-9\-._~+/]+=*")
_SK_RE = re.compile(r"(?i)\bsk-[A-Za-z0-9\-_*•]{4,}")
_GOOGLE_KEY_RE = re.compile(r"\bAIza[0-9A-Za-z\-_]{20,}")
_KV_SECRET_RE = re.compile(r"(?i)((?:api[_-]?key|auth[_-]?key|secret[_-]?key|access[_-]?token)[\"']?\s*[:=]\s*[\"']?)([^\s\"',}\]]{4,})")
_QUERY_SECRET_RE = re.compile(r"(?i)([?&](?:api[_-]?key|key|token|secret)=)([^&\s\"']+)")
_WIN_USER_BS_RE = re.compile(r"(?i)[A-Za-z]:\\{1,2}Users\\{1,2}[^\\/\s\"'<>|,;:\)\]]+")
_WIN_USER_FS_RE = re.compile(r"(?i)[A-Za-z]:/Users/[^/\s\"'<>|,;:\)\]]+")


class Redactor:
    def __init__(self) -> None:
        self._secrets: List[str] = []
        self._user_profile = os.environ.get("USERPROFILE") or os.path.expanduser("~")

    def add_secrets(self, values: Iterable[str]) -> None:
        for val in values:
            if isinstance(val, str) and len(val) >= 3 and val not in self._secrets:
                self._secrets.append(val)
        # Replace longer secrets first to prevent partial leaks.
        self._secrets.sort(key=len, reverse=True)

    def mask_secrets(self, text: str) -> str:
        if not isinstance(text, str) or not text:
            return text
        result = text
        for secret in self._secrets:
            result = result.replace(secret, "[REDACTED]")
        result = _BEARER_RE.sub(r"\1[REDACTED]", result)
        result = _SK_RE.sub("sk-***", result)
        result = _GOOGLE_KEY_RE.sub("AIza***", result)
        result = _KV_SECRET_RE.sub(r"\1[REDACTED]", result)
        result = _QUERY_SECRET_RE.sub(r"\1[REDACTED]", result)
        return result

    def mask(self, text: str) -> str:
        result = self.mask_secrets(text)
        if not isinstance(result, str) or not result:
            return result
        if self._user_profile and len(self._user_profile) > 3:
            result = result.replace(self._user_profile, "<USER>")
            alt = self._user_profile.replace("\\", "/")
            if alt != self._user_profile:
                result = result.replace(alt, "<USER>")
        result = _WIN_USER_BS_RE.sub("<USER>", result)
        result = _WIN_USER_FS_RE.sub("<USER>", result)
        return result
