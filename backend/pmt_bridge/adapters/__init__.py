"""Engine adapter selection for pmt_bridge."""
from typing import List, Optional, Tuple

from adapters.pdf2zh_next_2_10 import Pdf2zhNext210Adapter

_ADAPTERS = [
    Pdf2zhNext210Adapter(),
]


def select_adapter(engine_version: str) -> Tuple[Optional[Pdf2zhNext210Adapter], List[str]]:
    """Selects a matching adapter for engine_version and returns (adapter, warnings)."""
    warnings: List[str] = []
    for adapter in _ADAPTERS:
        if adapter.matches(engine_version):
            if engine_version not in adapter.verified_versions:
                warnings.append(f"Unverified engine patch version: {engine_version} (adapter {adapter.id})")
            return adapter, warnings
    return None, warnings
