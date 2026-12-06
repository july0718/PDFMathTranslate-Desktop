"""JSON Lines protocol v1 framing and stdout fd isolation (F-08)."""
import json
import os
import sys
import threading
from typing import Any, IO, Optional

from redact import Redactor

PROTOCOL_VERSION = 1
MAX_LINE_BYTES = 1024 * 1024


class ProtocolChannel:
    def __init__(self, stream: IO[str], redactor: Redactor) -> None:
        self._stream = stream
        self._redactor = redactor
        self._lock = threading.Lock()
        self._seq = 0

    @classmethod
    def take_stdout_fd(cls, redactor: Redactor) -> "ProtocolChannel":
        """Duplicate original fd 1 for protocol frames and route fd 1 to stderr (F-08)."""
        proto_fd = os.dup(1)
        os.dup2(2, 1)
        sys.stdout = sys.stderr
        stream = os.fdopen(proto_fd, "w", encoding="utf-8", newline="\n", buffering=1)
        return cls(stream, redactor)

    def emit(self, msg_type: str, bypass_redact: bool = False, **fields: Any) -> None:
        with self._lock:
            self._seq += 1
            msg = {"v": PROTOCOL_VERSION, "type": msg_type, "seq": self._seq}
            msg.update(fields)
            line = json.dumps(msg, ensure_ascii=False, default=str)
            # Redact user-profile paths only in log/error frames so result/importConfig file paths stay valid.
            if bypass_redact:
                masked = line
            elif msg_type in ("log", "error"):
                masked = self._redactor.mask(line)
            else:
                masked = self._redactor.mask_secrets(line)
            if len(masked.encode("utf-8")) > MAX_LINE_BYTES:
                if "detail" in msg and isinstance(msg["detail"], str):
                    msg["detail"] = msg["detail"][:4096] + "…(truncated)"
                line = json.dumps(msg, ensure_ascii=False, default=str)
                masked = line if bypass_redact else (
                    self._redactor.mask(line) if msg_type in ("log", "error") else self._redactor.mask_secrets(line)
                )
            self._stream.write(masked + "\n")
            self._stream.flush()

    def close(self) -> None:
        try:
            self._stream.flush()
        except Exception:
            pass
