#!/usr/bin/env python3
"""Validate and vendor an exact ARSS contract snapshot.

The source is a normal checkout, not a Git submodule.  Validation is completed
before the destination is touched.  A successful update replaces the whole
vendored directory and records the source commit and manifest digest.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import subprocess
import sys
import tempfile
from typing import Any
import xml.etree.ElementTree as ET


CONTRACT_REPOSITORY = "https://github.com/vlcekapps/arss-contract"
CONSUMER_VERSION = (1, 0, 0)
REQUIRED_PATHS = frozenset(
    {
        "version.json",
        "catalogs/guide_stations.json",
        "catalogs/guide_sources.json",
        "catalogs/default_feeds.json",
        "catalogs/rss_directory.opml",
        "fixtures/feeds/rss2.xml",
        "fixtures/feeds/atom1.xml",
        "fixtures/feeds/tn_nova_atom.xml",
        "golden/feeds/rss2.json",
        "golden/feeds/atom1.json",
        "golden/feeds/tn_nova_atom.json",
        "fixtures/guide/centrum_channels.json",
        "fixtures/guide/rozhlas_stations.json",
        "golden/guide/centrum_channels.json",
        "golden/guide/rozhlas_stations.json",
        "golden/guide/stations.normalized.json",
    }
)
MANIFEST_LINE = re.compile(r"^([0-9a-f]{64})  ([^\\]+)$")
SEMANTIC_VERSION = re.compile(r"^[0-9]+\.[0-9]+\.[0-9]+$")
GIT_COMMIT = re.compile(r"^[0-9a-f]{40}$")
STABLE_ID = re.compile(r"^(?:tv|radio)\.[a-z0-9]+(?:[._-][a-z0-9]+)*$")


class ContractError(ValueError):
    """The source contract is invalid or cannot be pinned exactly."""


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def load_json(path: Path) -> dict[str, Any]:
    try:
        value = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError) as error:
        raise ContractError(f"Invalid JSON in {path.name}: {error}") from error
    if not isinstance(value, dict):
        raise ContractError(f"{path.name} must contain a JSON object")
    return value


def safe_manifest_path(value: str) -> str:
    path = PurePosixPath(value)
    if (
        not value
        or path.is_absolute()
        or ".." in path.parts
        or "." in path.parts
        or value.startswith("/")
        or "\\" in value
        or str(path) != value
    ):
        raise ContractError(f"Unsafe manifest path: {value!r}")
    return value


def read_manifest(source: Path) -> dict[str, str]:
    manifest_path = source / "manifest.sha256"
    try:
        lines = manifest_path.read_text(encoding="utf-8").splitlines()
    except (OSError, UnicodeError) as error:
        raise ContractError(f"Cannot read manifest.sha256: {error}") from error
    if not lines:
        raise ContractError("manifest.sha256 is empty")

    entries: dict[str, str] = {}
    for line_number, line in enumerate(lines, start=1):
        match = MANIFEST_LINE.fullmatch(line)
        if match is None:
            raise ContractError(
                f"manifest.sha256 line {line_number} must be '<lowercase sha256>  <POSIX path>'"
            )
        digest, raw_path = match.groups()
        relative = safe_manifest_path(raw_path)
        if relative == "manifest.sha256":
            raise ContractError("manifest.sha256 must not contain itself")
        if relative in entries:
            raise ContractError(f"Duplicate manifest path: {relative}")
        entries[relative] = digest

    missing = REQUIRED_PATHS.difference(entries)
    if missing:
        raise ContractError(f"Manifest omits required files: {', '.join(sorted(missing))}")

    for relative, expected in entries.items():
        path = source.joinpath(*PurePosixPath(relative).parts)
        if not path.is_file():
            raise ContractError(f"Manifest file does not exist: {relative}")
        actual = sha256(path)
        if actual != expected:
            raise ContractError(
                f"SHA-256 mismatch for {relative}: expected {expected}, got {actual}"
            )
    return entries


def require_string(value: Any, label: str) -> str:
    if not isinstance(value, str) or not value.strip():
        raise ContractError(f"{label} must be a non-empty string")
    return value


def validate_version(source: Path) -> str:
    value = load_json(source / "version.json")
    contract_version = require_string(value.get("contractVersion"), "contractVersion")
    if SEMANTIC_VERSION.fullmatch(contract_version) is None:
        raise ContractError("contractVersion must use MAJOR.MINOR.PATCH")
    minimum = require_string(value.get("minimumConsumerVersion"), "minimumConsumerVersion")
    if SEMANTIC_VERSION.fullmatch(minimum) is None:
        raise ContractError("minimumConsumerVersion must use MAJOR.MINOR.PATCH")
    if tuple(map(int, minimum.split("."))) > CONSUMER_VERSION:
        raise ContractError(
            f"Contract requires consumer {minimum}, but this Windows port supports 1.0.0"
        )
    require_string(value.get("releasedAt"), "releasedAt")
    reference = value.get("reference")
    if not isinstance(reference, dict):
        raise ContractError("reference must be an object")
    for key in ("repository", "tag", "commit"):
        require_string(reference.get(key), f"reference.{key}")
    return contract_version


def validate_guide_sources(source: Path) -> None:
    value = load_json(source / "catalogs" / "guide_sources.json")
    schema_version = require_string(value.get("schemaVersion"), "guide sources schemaVersion")
    if SEMANTIC_VERSION.fullmatch(schema_version) is None:
        raise ContractError("guide sources schemaVersion must use MAJOR.MINOR.PATCH")
    sources = value.get("sources")
    if not isinstance(sources, list) or not sources:
        raise ContractError("guide_sources.json sources must be a non-empty array")
    identifiers: set[str] = set()
    for index, item in enumerate(sources):
        label = f"sources[{index}]"
        if not isinstance(item, dict):
            raise ContractError(f"{label} must be an object")
        identifier = require_string(item.get("id"), f"{label}.id")
        if identifier in identifiers:
            raise ContractError(f"Duplicate guide source id: {identifier}")
        identifiers.add(identifier)
        if item.get("medium") not in ("television", "radio"):
            raise ContractError(f"{label}.medium must be television or radio")
        for key in ("role", "baseUrl", "format"):
            require_string(item.get(key), f"{label}.{key}")
        if not item["baseUrl"].startswith("https://"):
            raise ContractError(f"{label}.baseUrl must use HTTPS")
        priority = item.get("priority")
        if not isinstance(priority, int) or isinstance(priority, bool) or priority < 0:
            raise ContractError(f"{label}.priority must be a non-negative integer")
        if not isinstance(item.get("enabled"), bool):
            raise ContractError(f"{label}.enabled must be a boolean")


def validate_station_catalog(source: Path) -> None:
    value = load_json(source / "catalogs" / "guide_stations.json")
    schema_version = require_string(value.get("schemaVersion"), "guide schemaVersion")
    if SEMANTIC_VERSION.fullmatch(schema_version) is None:
        raise ContractError("guide schemaVersion must use MAJOR.MINOR.PATCH")
    stations = value.get("stations")
    if not isinstance(stations, list) or not stations:
        raise ContractError("guide_stations.json stations must be a non-empty array")

    identifiers: set[str] = set()
    sort_orders: set[tuple[str, int]] = set()
    legacy_identifiers: set[str] = set()
    sort_orders_by_medium: dict[str, set[int]] = {
        "television": set(),
        "radio": set(),
    }
    for index, station in enumerate(stations):
        label = f"stations[{index}]"
        if not isinstance(station, dict):
            raise ContractError(f"{label} must be an object")
        identifier = require_string(station.get("id"), f"{label}.id")
        if STABLE_ID.fullmatch(identifier) is None or identifier in identifiers:
            raise ContractError(f"{label}.id is invalid or duplicated: {identifier}")
        identifiers.add(identifier)
        medium = station.get("medium")
        if medium not in ("television", "radio"):
            raise ContractError(f"{label}.medium must be television or radio")
        require_string(station.get("displayName"), f"{label}.displayName")
        require_string(station.get("family"), f"{label}.family")
        sort_order = station.get("sortOrder")
        if not isinstance(sort_order, int) or isinstance(sort_order, bool) or sort_order < 0:
            raise ContractError(f"{label}.sortOrder must be a non-negative integer")
        sort_key = (medium, sort_order)
        if sort_key in sort_orders:
            raise ContractError(f"Duplicate station sortOrder for {medium}: {sort_order}")
        sort_orders.add(sort_key)
        sort_orders_by_medium[medium].add(sort_order)
        aliases = station.get("aliases")
        if (
            not isinstance(aliases, list)
            or any(not isinstance(alias, str) or not alias.strip() for alias in aliases)
            or len(set(aliases)) != len(aliases)
        ):
            raise ContractError(f"{label}.aliases must contain unique non-empty strings")
        providers = station.get("providers")
        if not isinstance(providers, dict) or not providers:
            raise ContractError(f"{label}.providers must be a non-empty object")
        unknown = set(providers).difference({"centrum", "ct", "rozhlas", "sms"})
        if unknown:
            raise ContractError(f"{label}.providers has unknown keys: {', '.join(sorted(unknown))}")
        if medium == "television" and "rozhlas" in providers:
            raise ContractError(f"{label} television station cannot use a rozhlas provider")
        if medium == "radio" and ({"centrum", "ct"} & set(providers)):
            raise ContractError(f"{label} radio station cannot use centrum or ct providers")
        for provider_name, provider in providers.items():
            if not isinstance(provider, dict):
                raise ContractError(f"{label}.providers.{provider_name} must be an object")
            required_key = "channel" if provider_name == "ct" else "name" if provider_name == "sms" else "id"
            provider_value = require_string(
                provider.get(required_key), f"{label}.providers.{provider_name}.{required_key}"
            )
            if provider_name == "centrum":
                legacy = f"centrum:{provider_value}"
            elif provider_name == "rozhlas":
                legacy = f"rozhlas:{provider_value}"
            elif provider_name == "sms":
                legacy = f"sms:{provider_value}"
            else:
                continue
            if legacy in legacy_identifiers:
                raise ContractError(f"Duplicate legacy station id: {legacy}")
            legacy_identifiers.add(legacy)

    for medium, orders in sort_orders_by_medium.items():
        expected = set(range(len(orders)))
        if orders != expected:
            raise ContractError(
                f"Station sortOrder for {medium} must be contiguous 0..{len(orders) - 1}"
            )


def validate_default_feeds(source: Path) -> None:
    value = load_json(source / "catalogs" / "default_feeds.json")
    schema_version = require_string(value.get("schemaVersion"), "default feeds schemaVersion")
    if SEMANTIC_VERSION.fullmatch(schema_version) is None:
        raise ContractError("default feeds schemaVersion must use MAJOR.MINOR.PATCH")
    locales = value.get("locales")
    if not isinstance(locales, dict) or set(locales) != {"cs", "en"}:
        raise ContractError("default feeds must define exactly cs and en locales")
    urls: set[str] = set()
    for locale, feeds in locales.items():
        if not isinstance(feeds, list) or len(feeds) != 5:
            raise ContractError(f"default feeds locale {locale} must contain exactly five feeds")
        identifiers: set[str] = set()
        for index, feed in enumerate(feeds):
            if not isinstance(feed, dict):
                raise ContractError(f"default feed {locale}[{index}] must be an object")
            identifier = require_string(feed.get("id"), f"default feed {locale}[{index}].id")
            if identifier in identifiers:
                raise ContractError(f"duplicate default feed id for {locale}: {identifier}")
            identifiers.add(identifier)
            require_string(feed.get("title"), f"default feed {locale}[{index}].title")
            url = require_string(feed.get("url"), f"default feed {locale}[{index}].url")
            if not url.startswith("https://"):
                raise ContractError(f"default feed URL must use HTTPS: {url}")
            urls.add(url)
            if feed.get("format") not in ("rss", "atom"):
                raise ContractError(f"default feed {locale}[{index}].format must be rss or atom")


def validate_opml(source: Path) -> None:
    path = source / "catalogs" / "rss_directory.opml"
    try:
        root = ET.fromstring(path.read_bytes())
    except (OSError, ET.ParseError) as error:
        raise ContractError(f"Invalid RSS directory OPML: {error}") from error
    if root.tag.rsplit("}", 1)[-1].lower() != "opml":
        raise ContractError("RSS directory root element must be opml")
    outlines = [node for node in root.iter() if node.tag.rsplit("}", 1)[-1].lower() == "outline"]
    urls = {
        value
        for node in outlines
        if (value := node.attrib.get("xmlUrl") or node.attrib.get("xmlurl"))
    }
    if not urls:
        raise ContractError("RSS directory OPML contains no feeds")
    if len(urls) != 118:
        raise ContractError(f"RSS directory must contain 118 unique feeds, found {len(urls)}")


def require_nullable_string(value: Any, label: str) -> None:
    if value is not None and not isinstance(value, str):
        raise ContractError(f"{label} must be a string or null")


def validate_feed_golden(path: Path) -> None:
    value = load_json(path)
    if value.get("schemaVersion") != "1.0.0":
        raise ContractError(f"{path.name} golden schemaVersion must be 1.0.0")
    require_string(value.get("sourceUrl"), f"{path.name}.sourceUrl")
    require_string(value.get("title"), f"{path.name}.title")
    items = value.get("items")
    if not isinstance(items, list):
        raise ContractError(f"{path.name}.items must be an array")
    for index, item in enumerate(items):
        label = f"{path.name}.items[{index}]"
        if not isinstance(item, dict):
            raise ContractError(f"{label} must be an object")
        if not isinstance(item.get("title"), str):
            raise ContractError(f"{label}.title must be a string")
        require_string(item.get("url"), f"{label}.url")
        for key in ("sourceId", "publishedText", "mediaUrl", "mediaType", "durationText"):
            require_nullable_string(item.get(key), f"{label}.{key}")
        millis = item.get("publishedAtMillis")
        if millis is not None and (not isinstance(millis, int) or isinstance(millis, bool)):
            raise ContractError(f"{label}.publishedAtMillis must be an integer or null")


def guide_projection(value: dict[str, Any], label: str) -> list[dict[str, Any]]:
    stations = value.get("stations")
    if not isinstance(stations, list):
        raise ContractError(f"{label}.stations must be an array")
    result: list[dict[str, Any]] = []
    for index, station in enumerate(stations):
        item_label = f"{label}.stations[{index}]"
        if not isinstance(station, dict):
            raise ContractError(f"{item_label} must be an object")
        identifier = require_string(station.get("id"), f"{item_label}.id")
        medium = station.get("medium")
        if medium not in ("television", "radio"):
            raise ContractError(f"{item_label}.medium must be television or radio")
        display_name = require_string(station.get("displayName"), f"{item_label}.displayName")
        sort_order = station.get("sortOrder")
        if not isinstance(sort_order, int) or isinstance(sort_order, bool) or sort_order < 0:
            raise ContractError(f"{item_label}.sortOrder must be a non-negative integer")
        result.append(
            {
                "id": identifier,
                "medium": medium,
                "displayName": display_name,
                "sortOrder": sort_order,
            }
        )
    return result


def validate_golden_files(source: Path) -> None:
    for name in ("rss2", "atom1", "tn_nova_atom"):
        validate_feed_golden(source / "golden" / "feeds" / f"{name}.json")
    for name in ("centrum_channels", "rozhlas_stations"):
        value = load_json(source / "golden" / "guide" / f"{name}.json")
        if value.get("schemaVersion") != "1.0.0":
            raise ContractError(f"{name} golden schemaVersion must be 1.0.0")
        guide_projection(value, name)

    catalog = load_json(source / "catalogs" / "guide_stations.json")
    expected = load_json(source / "golden" / "guide" / "stations.normalized.json")
    if expected.get("schemaVersion") != "1.0.0":
        raise ContractError("stations.normalized golden schemaVersion must be 1.0.0")
    actual_projection = [
        {
            "id": station["id"],
            "medium": station["medium"],
            "displayName": station["displayName"],
            "sortOrder": station["sortOrder"],
        }
        for station in catalog["stations"]
    ]
    expected_projection = guide_projection(expected, "stations.normalized")
    if expected_projection != actual_projection:
        raise ContractError("stations.normalized golden does not match guide_stations.json")


def source_commit(source: Path, contract_version: str) -> str:
    try:
        result = subprocess.run(
            ["git", "-C", str(source), "rev-parse", "HEAD"],
            check=True,
            capture_output=True,
            text=True,
        )
        commit = result.stdout.strip().lower()
        dirty = subprocess.run(
            ["git", "-C", str(source), "status", "--porcelain", "--untracked-files=all"],
            check=True,
            capture_output=True,
            text=True,
        ).stdout
        tag_commit = subprocess.run(
            ["git", "-C", str(source), "rev-parse", f"refs/tags/v{contract_version}^{{commit}}"],
            check=True,
            capture_output=True,
            text=True,
        ).stdout.strip().lower()
    except (OSError, subprocess.CalledProcessError) as error:
        raise ContractError("The contract source must be a committed Git checkout") from error
    if GIT_COMMIT.fullmatch(commit) is None:
        raise ContractError("Cannot determine the exact 40-character contract commit")
    if dirty.strip():
        raise ContractError("The contract source checkout must be clean before synchronization")
    if tag_commit != commit:
        raise ContractError(f"Tag v{contract_version} does not identify the checked out contract commit")
    return commit


def validate_source(source: Path) -> tuple[dict[str, str], str, str]:
    if not source.is_dir():
        raise ContractError(f"Contract source does not exist: {source}")
    manifest = read_manifest(source)
    contract_version = validate_version(source)
    validate_station_catalog(source)
    validate_guide_sources(source)
    validate_default_feeds(source)
    validate_opml(source)
    validate_golden_files(source)
    commit = source_commit(source, contract_version)
    return manifest, contract_version, commit


def create_snapshot(
    source: Path,
    destination_parent: Path,
    manifest: dict[str, str],
    contract_version: str,
    commit: str,
) -> Path:
    snapshot = Path(tempfile.mkdtemp(prefix=".arss-contract-", dir=destination_parent))
    for relative in sorted(manifest):
        source_path = source.joinpath(*PurePosixPath(relative).parts)
        target_path = snapshot.joinpath(*PurePosixPath(relative).parts)
        target_path.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source_path, target_path)
    shutil.copyfile(source / "manifest.sha256", snapshot / "manifest.sha256")
    lock = {
        "contractVersion": contract_version,
        "manifestSHA256": sha256(source / "manifest.sha256"),
        "sourceCommit": commit,
        "sourceRepository": CONTRACT_REPOSITORY,
        "sourceTag": f"v{contract_version}",
    }
    (snapshot / "Contract.lock.json").write_text(
        json.dumps(lock, ensure_ascii=False, indent=2, sort_keys=True) + "\n",
        encoding="utf-8",
        newline="\n",
    )
    return snapshot


def relative_files(root: Path) -> list[str]:
    if not root.is_dir():
        return []
    return sorted(path.relative_to(root).as_posix() for path in root.rglob("*") if path.is_file())


def snapshots_equal(left: Path, right: Path) -> bool:
    files = relative_files(left)
    if files != relative_files(right):
        return False
    return all(
        left.joinpath(*PurePosixPath(path).parts).read_bytes()
        == right.joinpath(*PurePosixPath(path).parts).read_bytes()
        for path in files
    )


def replace_destination(snapshot: Path, destination: Path) -> None:
    backup = destination.with_name(f".{destination.name}.backup-{os.getpid()}")
    if backup.exists():
        shutil.rmtree(backup)
    try:
        if destination.exists():
            os.replace(destination, backup)
        os.replace(snapshot, destination)
    except BaseException:
        if destination.exists():
            shutil.rmtree(destination)
        if backup.exists():
            os.replace(backup, destination)
        raise
    else:
        if backup.exists():
            shutil.rmtree(backup)


def parse_arguments() -> argparse.Namespace:
    project_root = Path(__file__).resolve().parent.parent
    default_source = os.environ.get("ARSS_CONTRACT_ROOT")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--source",
        type=Path,
        default=Path(default_source) if default_source else project_root.parent / "arss-contract",
        help="clean committed arss-contract checkout",
    )
    parser.add_argument(
        "--destination",
        type=Path,
        default=project_root / "ARSS.Core" / "Contract",
        help="vendored resource directory",
    )
    parser.add_argument(
        "--check",
        action="store_true",
        help="validate and compare without changing the destination",
    )
    return parser.parse_args()


def main() -> int:
    arguments = parse_arguments()
    source = arguments.source.resolve()
    destination = arguments.destination.resolve()
    snapshot: Path | None = None
    try:
        manifest, version, commit = validate_source(source)
        destination.parent.mkdir(parents=True, exist_ok=True)
        snapshot = create_snapshot(source, destination.parent, manifest, version, commit)
        if arguments.check:
            if not snapshots_equal(snapshot, destination):
                raise ContractError(
                    "Vendored ARSS contract differs from the exact validated source snapshot"
                )
            print(f"ARSS contract {version} ({commit}) is synchronized exactly.")
            return 0
        if snapshots_equal(snapshot, destination):
            print(f"ARSS contract {version} ({commit}) is already synchronized.")
            return 0
        replace_destination(snapshot, destination)
        snapshot = None
        print(f"Vendored ARSS contract {version} from {commit}.")
        return 0
    except ContractError as error:
        print(f"Contract synchronization failed: {error}", file=sys.stderr)
        return 1
    finally:
        if snapshot is not None and snapshot.exists():
            shutil.rmtree(snapshot)


if __name__ == "__main__":
    raise SystemExit(main())
