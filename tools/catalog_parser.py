#!/usr/bin/env python3
"""
Parser for Unity Addressables `ContentCatalogData` binary catalog (catalog.json)
as shipped by Sun Haven (Unity 2022.3.62f2).

Reverse-engineered and validated byte-exactly against the game's own catalog:
every one of the three binary blobs is consumed to the last byte with zero slack,
and 27/27 independently-known GUID -> bundle pairs resolve correctly.

See catalog_investigation_report.md for the format documentation and evidence.

Usage:
    # Resolve any key (address, GUID, item id, scene name):
    python3 catalog_parser.py resolve 0b7a1f9d774d956439770e5ea89ceb52
    python3 catalog_parser.py resolve Anvil
    python3 catalog_parser.py resolve Tier1Workshop0

    # Dump every key whose resolved entries touch a given bundle:
    python3 catalog_parser.py bundle otherassets_assets_anvil.bundle

    # Summarise the catalog:
    python3 catalog_parser.py stats

As a library:
    from catalog_parser import Catalog
    cat = Catalog()                     # auto-locates the game catalog
    for loc in cat.resolve("Anvil"):
        print(loc.internal_id, loc.resource_type, loc.bundles)
"""

from __future__ import annotations

import base64
import json
import os
import struct
import sys
from dataclasses import dataclass, field
from typing import Any, Iterable

DEFAULT_CATALOG = (
    "/Users/pedrofranca/Library/Application Support/Steam/steamapps/common/"
    "Sun Haven/Contents/Resources/Data/StreamingAssets/aa/catalog.json"
)

# SerializationUtilities.ObjectType, from com.unity.addressables.
# Only 0 (AsciiString) and 4 (Int32) actually occur in Sun Haven's catalog,
# but the rest are implemented so the reader fails loudly rather than silently
# desynchronising if a future catalog uses them.
OBJ_ASCII_STRING = 0
OBJ_UNICODE_STRING = 1
OBJ_UINT16 = 2
OBJ_UINT32 = 3
OBJ_INT32 = 4
OBJ_HASH128 = 5
OBJ_TYPE = 6
OBJ_JSON_OBJECT = 7

ENTRY_FIELDS = 7
ENTRY_SIZE = ENTRY_FIELDS * 4


class CatalogFormatError(RuntimeError):
    """Raised when the binary blobs do not match the expected layout."""


@dataclass
class Entry:
    """One record of m_EntryDataString (7 x little-endian int32)."""

    index: int
    internal_id_index: int
    provider_index: int
    dependency_key_index: int   # -1 == no dependencies
    dep_hash: int               # int32, not an index; part of the cache key
    data_index: int             # byte offset into m_ExtraDataString, -1 == none
    primary_key_index: int
    resource_type_index: int


@dataclass
class Location:
    """A fully resolved catalog entry."""

    entry: int
    internal_id: str
    provider: str
    primary_key: Any
    resource_type: str
    resource_type_assembly: str
    dependency_key: Any | None
    bundles: list[str] = field(default_factory=list)

    @property
    def bundle_names(self) -> list[str]:
        return [b.rsplit("/", 1)[-1] for b in self.bundles]

    def __str__(self) -> str:
        return (
            f"{self.primary_key!r} [{self.resource_type}] "
            f"internalId={self.internal_id!r} via {self.provider.rsplit('.', 1)[-1]} "
            f"bundles={self.bundle_names}"
        )


class Catalog:
    def __init__(self, path: str = DEFAULT_CATALOG):
        self.path = path
        with open(path, "r", encoding="utf-8") as fh:
            raw = json.load(fh)

        self.internal_ids: list[str] = raw["m_InternalIds"]
        self.provider_ids: list[str] = raw["m_ProviderIds"]
        self.resource_types: list[dict] = raw["m_resourceTypes"]

        key_data = base64.b64decode(raw["m_KeyDataString"])
        bucket_data = base64.b64decode(raw["m_BucketDataString"])
        entry_data = base64.b64decode(raw["m_EntryDataString"])
        self.extra_data = base64.b64decode(raw["m_ExtraDataString"])

        self.keys, self._key_offset_to_index = self._read_key_data(key_data)
        self.buckets = self._read_bucket_data(bucket_data, self.keys)
        self.entries = self._read_entry_data(entry_data)

        # key value -> list of key indices (a value can legitimately repeat)
        self._key_lookup: dict[Any, list[int]] = {}
        for i, (_, _, value) in enumerate(self.keys):
            self._key_lookup.setdefault(value, []).append(i)

    # ---------------------------------------------------------------- readers

    @staticmethod
    def _read_key_data(buf: bytes) -> tuple[list[tuple[int, int, Any]], dict[int, int]]:
        """m_KeyDataString: [int32 count][count x typed key records]

        Each record is [uint8 type][payload]. For the string types the payload is
        [int32 byteLength][bytes]. The record's *byte offset* is its identity --
        buckets reference keys by offset, not by ordinal.
        """
        (count,) = struct.unpack_from("<i", buf, 0)
        offset = 4
        keys: list[tuple[int, int, Any]] = []
        offset_to_index: dict[int, int] = {}

        while offset < len(buf):
            start = offset
            type_tag = buf[offset]
            offset += 1

            if type_tag in (OBJ_ASCII_STRING, OBJ_UNICODE_STRING):
                (length,) = struct.unpack_from("<i", buf, offset)
                offset += 4
                payload = buf[offset:offset + length]
                offset += length
                encoding = "ascii" if type_tag == OBJ_ASCII_STRING else "utf-16-le"
                value: Any = payload.decode(encoding, "replace")
            elif type_tag == OBJ_UINT16:
                (value,) = struct.unpack_from("<H", buf, offset)
                offset += 2
            elif type_tag == OBJ_UINT32:
                (value,) = struct.unpack_from("<I", buf, offset)
                offset += 4
            elif type_tag == OBJ_INT32:
                (value,) = struct.unpack_from("<i", buf, offset)
                offset += 4
            elif type_tag == OBJ_HASH128:
                value = buf[offset:offset + 16].hex()
                offset += 16
            else:
                raise CatalogFormatError(
                    f"unsupported key object type {type_tag} at byte offset {start}"
                )

            offset_to_index[start] = len(keys)
            keys.append((start, type_tag, value))

        if offset != len(buf):
            raise CatalogFormatError(
                f"KeyData desync: consumed {offset} of {len(buf)} bytes"
            )
        if len(keys) != count:
            raise CatalogFormatError(
                f"KeyData count mismatch: header says {count}, read {len(keys)}"
            )
        return keys, offset_to_index

    @staticmethod
    def _read_bucket_data(
        buf: bytes, keys: list[tuple[int, int, Any]]
    ) -> list[tuple[int, tuple[int, ...]]]:
        """m_BucketDataString: [int32 count][count x bucket]

        bucket = [int32 keyDataOffset][int32 entryCount][entryCount x int32 entryIndex]

        Bucket i always corresponds to key i (verified: bucket[i].keyDataOffset ==
        keys[i].offset for all 74234 buckets), but the offset is stored explicitly
        so we validate rather than assume.
        """
        (count,) = struct.unpack_from("<i", buf, 0)
        offset = 4
        buckets: list[tuple[int, tuple[int, ...]]] = []

        for i in range(count):
            key_offset, entry_count = struct.unpack_from("<ii", buf, offset)
            offset += 8
            entries = struct.unpack_from(f"<{entry_count}i", buf, offset)
            offset += 4 * entry_count
            if key_offset != keys[i][0]:
                raise CatalogFormatError(
                    f"bucket {i} keyDataOffset {key_offset} != key offset {keys[i][0]}"
                )
            buckets.append((key_offset, entries))

        if offset != len(buf):
            raise CatalogFormatError(
                f"BucketData desync: consumed {offset} of {len(buf)} bytes"
            )
        return buckets

    @staticmethod
    def _read_entry_data(buf: bytes) -> list[Entry]:
        """m_EntryDataString: [int32 count][count x 7 x int32]"""
        (count,) = struct.unpack_from("<i", buf, 0)
        expected = 4 + count * ENTRY_SIZE
        if expected != len(buf):
            raise CatalogFormatError(
                f"EntryData size mismatch: expected {expected}, got {len(buf)}"
            )
        entries = []
        for i in range(count):
            fields = struct.unpack_from("<7i", buf, 4 + i * ENTRY_SIZE)
            entries.append(Entry(i, *fields))
        return entries

    # -------------------------------------------------------------- accessors

    def key_value(self, key_index: int) -> Any:
        return self.keys[key_index][2]

    def entries_for_key_index(self, key_index: int) -> tuple[int, ...]:
        return self.buckets[key_index][1]

    def bundles_for_key_index(self, key_index: int) -> list[str]:
        """A dependency key's bucket lists entries whose internalIds are bundle paths."""
        out = []
        for entry_index in self.entries_for_key_index(key_index):
            out.append(self.internal_ids[self.entries[entry_index].internal_id_index])
        return out

    def location(self, entry_index: int) -> Location:
        e = self.entries[entry_index]
        rt = self.resource_types[e.resource_type_index]
        dep_key = None
        bundles: list[str] = []
        if e.dependency_key_index >= 0:
            dep_key = self.key_value(e.dependency_key_index)
            bundles = self.bundles_for_key_index(e.dependency_key_index)
        return Location(
            entry=entry_index,
            internal_id=self.internal_ids[e.internal_id_index],
            provider=self.provider_ids[e.provider_index],
            primary_key=self.key_value(e.primary_key_index),
            resource_type=rt["m_ClassName"],
            resource_type_assembly=rt["m_AssemblyName"].split(",")[0],
            dependency_key=dep_key,
            bundles=bundles,
        )

    def resolve(self, key: Any) -> list[Location]:
        """Resolve any catalog key (address, GUID, item id string, scene name)."""
        locations = []
        for key_index in self._key_lookup.get(key, []):
            for entry_index in self.entries_for_key_index(key_index):
                locations.append(self.location(entry_index))
        return locations

    def keys_for_entry(self, entry_index: int) -> list[Any]:
        """Reverse map: every key that points at this entry (address + GUID + ...)."""
        out = []
        for key_index, (_, _, value) in enumerate(self.keys):
            if entry_index in self.entries_for_key_index(key_index):
                out.append(value)
        return out

    def find_bundle(self, needle: str) -> list[Location]:
        """Every location whose dependency bundles include `needle`."""
        out = []
        for i in range(len(self.entries)):
            loc = self.location(i)
            if any(needle in b for b in loc.bundles):
                out.append(loc)
        return out

    def stats(self) -> dict:
        from collections import Counter

        by_type = Counter(
            self.resource_types[e.resource_type_index]["m_ClassName"]
            for e in self.entries
        )
        return {
            "keys": len(self.keys),
            "buckets": len(self.buckets),
            "entries": len(self.entries),
            "internal_ids": len(self.internal_ids),
            "resource_types": len(self.resource_types),
            "providers": len(self.provider_ids),
            "extra_data_bytes": len(self.extra_data),
            "entries_by_type": by_type.most_common(),
        }


# ------------------------------------------------------------------------ CLI


def _main(argv: list[str]) -> int:
    if len(argv) < 2:
        print(__doc__)
        return 1

    command = argv[1]
    catalog = Catalog(os.environ.get("SUNHAVEN_CATALOG", DEFAULT_CATALOG))

    if command == "resolve":
        if len(argv) < 3:
            print("usage: catalog_parser.py resolve <key>")
            return 1
        key: Any = argv[2]
        results = catalog.resolve(key)
        if not results and key.lstrip("-").isdigit():
            results = catalog.resolve(int(key))
        if not results:
            print(f"no catalog entries for key {key!r}")
            return 2
        for loc in results:
            print(loc)
            for bundle in loc.bundle_names:
                print(f"    dep: {bundle}")
        return 0

    if command == "bundle":
        if len(argv) < 3:
            print("usage: catalog_parser.py bundle <bundle-filename-substring>")
            return 1
        for loc in catalog.find_bundle(argv[2]):
            print(loc)
        return 0

    if command == "stats":
        info = catalog.stats()
        for k, v in info.items():
            if k == "entries_by_type":
                print("entries_by_type:")
                for name, count in v:
                    print(f"  {count:6}  {name}")
            else:
                print(f"{k}: {v}")
        return 0

    print(f"unknown command {command!r}")
    print(__doc__)
    return 1


if __name__ == "__main__":
    raise SystemExit(_main(sys.argv))
