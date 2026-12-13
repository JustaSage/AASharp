"""Check the explicit source inventory and optionally export a small standalone example.

Developer tool for Python 3.11+. It never downloads, relicenses or rewrites a source file.
"""
# SPDX-License-Identifier: CC0-1.0
import argparse
from collections import Counter
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import subprocess
import sys
import tomllib
from zipfile import ZIP_STORED, ZipFile, ZipInfo


ROOT = Path(__file__).resolve().parents[1]
APP = "maa-arknights-assistant/"
NOTICES = APP + "references/notices/"
CC0 = "CC0-1.0"
AGPL = "AGPL-3.0-only"
CHOICE = f"{CC0} OR {AGPL}"
MARKS = f"{CC0} AND LicenseRef-ThirdPartyMarks"
# REUSE excludes these from the source census. The exception about logos
# is original prose, while the copied FSF notice is subject to its own terms.
META = {
    "LICENSE": CC0,
    "REUSE.toml": CC0,
    "LICENSES/CC0-1.0.txt": CC0,
    "LICENSES/AGPL-3.0-only.txt": "LicenseRef-FSF-Verbatim",
    "LICENSES/BSD-2-Clause.txt": "BSD-2-Clause",
    "LICENSES/LicenseRef-FSF-Verbatim.txt": "LicenseRef-FSF-Verbatim",
    "LICENSES/LicenseRef-ThirdPartyMarks.txt": CC0,
}
REVIEWED = {
    # LF-normalised UTF-8 for documents, original bytes for the generated image.
    "LICENSE": "a2010f343487d3f7618affe54f789f5487602331c0a8d03f49e9a7c547cf0499",
    "LICENSES/AGPL-3.0-only.txt": "8486a10c4393cee1c25392769ddd3b2d6c242d6ec7928e1414efff7dfb2f07ef",
    NOTICES + "SimpleLauncher.txt": "91ca1e6dd4d5adced02089d708dd009a977122f389b3ca8a89192a3de9f9ba44",
    "site/keycap.webp": "33a791585e6e8a20b1222656a573ff6943962acf706f6a1c4b6a544fd61ca766",
}
ADAPTERS = {
    APP + "bridge/windows/" + file for file in (
        "Announcements.cs", "Connection.cs", "HostPage.cs", "MaaGuiAdapter.cs", "Onboarding.cs",
        "Profiles.cs", "ResourceUpdates.cs", "Schedule.cs", "StartupUpdates.cs",
    )
}
LAYOUT = APP + "cli/MaaAccountLayout.json"
SAMPLE = {
    APP + "cli/QueueReview.cs",
    APP + "cli/DailyTimeline.cs",
    APP + "cli/RunProgress.cs",
    APP + "cli/BatchSequence.cs",
    APP + "cli/ToolArguments.cs",
    APP + "cli/RunTimeline.cs",
    APP + "cli/ReceiptBook.cs",
    APP + "cli/ServiceDay.cs",
    APP + "cli/SelectionOrder.cs",
    APP + "cli/LatestSnapshot.cs",
    APP + "cli/VerifiedTransfer.cs",
    APP + "cli/McpProgress.cs",
    APP + "cli/JsonLineRpc.cs",
    APP + "cli/SourceZip.cs",
    APP + "cli/ReviewWindow.cs",
    APP + "bridge/windows/RemainingReview.cs",
    APP + "bridge/windows/KeyReservation.cs",
    APP + "cli/AccountsNames.cs", APP + "bridge/windows/ResourceWatch.cs",
    APP + "bridge/windows/WindowLabels.cs",
    "tests/standalone/Program.cs", "tests/standalone/Standalone.csproj", "tests/standalone/README.md",
}


def check(valid, message):
    if not valid:
        raise ValueError(message)


def files(root):
    if (root / ".git").exists():
        # Pass the full mapping explicitly. On Windows restoring a temporary
        # test environment can drop empty Git config values from the native
        # process environment while Python still has the correct entries.
        data = subprocess.check_output(
            ["git", "-C", str(root), "ls-files", "-z", "--cached", "--others", "--exclude-standard"],
            env=os.environ.copy(),
        )
        return {p.decode() for p in data.split(b"\0") if p}
    # A clean source archive has no .git directory. Avoid build output.
    ignored = {"bin", "obj", ".build", ".work", "__pycache__"}
    return {p.relative_to(root).as_posix() for p in root.rglob("*")
            if p.is_file() and not ignored.intersection(p.relative_to(root).parts)}


def inventory(data):
    doc = tomllib.loads(data)
    check(doc["version"] == 1, "Unknown REUSE.toml format")
    result = {}
    for group in doc["annotations"]:
        check(group.get("precedence", "aggregate") == "aggregate", "Do not override existing file notices")
        license_id = group["SPDX-License-Identifier"]
        check(license_id in {CC0, CHOICE, AGPL, MARKS, "LicenseRef-FSF-Verbatim", "BSD-2-Clause"},
              f"Unreviewed expression {license_id}")
        names = group["SPDX-FileCopyrightText"]
        if isinstance(names, str):
            names = [names]
        check(isinstance(names, list) and names and all(isinstance(n, str) and n.strip() for n in names),
              "Missing attribution")
        check(isinstance(group["path"], list) and group["path"], "Expected explicit file list")
        for name in group["path"]:
            path = PurePosixPath(name)
            check(not path.is_absolute() and ".." not in path.parts and path.as_posix() == name and
                  not any(c in name for c in "*?[]\\:"), f"Expected a single relative file path: {name}")
            check(name not in result and name not in META, f"Duplicate or reserved entry: {name}")
            result[name] = license_id
    return result


def audit(root=ROOT):
    def read(name):
        return (root / name).read_text(encoding="utf-8-sig")

    entries = inventory(read("REUSE.toml"))
    actual, declared = files(root), set(entries) | set(META)
    check(actual == declared, f"Unclassified {sorted(actual - declared)}. Missing {sorted(declared - actual)}.")
    for name, license_id in (entries | META).items():
        path = root / name
        check(path.is_file() and not path.is_symlink() and path.resolve().is_relative_to(root.resolve()),
              f"Expected a regular project file: {name}")
        if name in REVIEWED:
            content = path.read_bytes() if path.suffix == ".webp" else read(name).encode()
            check(hashlib.sha256(content).hexdigest() == REVIEWED[name], f"Review provenance of {name}")
        if name == "site/keycap.webp":
            continue
        for header in re.findall(r"(?m)^\s*(?:#|//|<!--)\s*SPDX-License-Identifier[:]\s*([^\n]+)", read(name)):
            check(header.removesuffix("-->").strip() == license_id, f"Conflicting SPDX header: {name}")
    check({n for n, v in entries.items() if v == AGPL} == ADAPTERS | {LAYOUT}, "Review the MAA boundaries")
    check(json.loads(read(LAYOUT))["license"] == AGPL, "Task data license changed")
    check(entries["site/index.html"] == MARKS, "Review the three inline brand marks")
    check(entries["site/keycap.webp"] == CC0, "Review keycap origin")
    check(entries[NOTICES + "CC0-1.0.txt"] == CC0, "Retain the CC0 notice")
    check(entries[NOTICES + "SimpleLauncher.txt"] == "BSD-2-Clause", "Retain the launcher notice")
    check(entries[NOTICES + "MAA-AGPL-3.0.txt"] == "LicenseRef-FSF-Verbatim", "Retain the FSF notice")
    check(read("LICENSE") == read(NOTICES + "CC0-1.0.txt") == read("LICENSES/CC0-1.0.txt"),
          "CC0 legal texts differ")
    check(read(NOTICES + "MAA-AGPL-3.0.txt") == read("LICENSES/AGPL-3.0-only.txt"), "AGPL legal texts differ")
    check(read(NOTICES + "SimpleLauncher.txt").endswith(read("LICENSES/BSD-2-Clause.txt")),
          "The historical launcher notice lost attribution or terms")
    check(all(entries.get(name) in (CC0, CHOICE) for name in SAMPLE), "Standalone example contains mixed material")
    metadata = read("tests/standalone/Export.toml")
    check(inventory(metadata) == {name: entries[name] for name in SAMPLE},
          "Embedded example manifest differs from the reviewed CC0 sample")
    check(all(item["SPDX-FileCopyrightText"] == "AA# contributors" for item in tomllib.loads(metadata)["annotations"]),
          "Review example attribution")
    return entries


def export_sample(destination, root=ROOT):
    audit(root)
    # Deliberately allow-list only code that builds alone. Never export the CLI,
    # host adapter, task data, user configuration or any binary from the checkout.
    names = SAMPLE | {"LICENSE", "LICENSES/CC0-1.0.txt", "LICENSES/AGPL-3.0-only.txt"}
    metadata = (root / "tests/standalone/Export.toml").read_bytes()
    with ZipFile(destination, "x") as z:
        for name in sorted(names | {"REUSE.toml"}):
            content = metadata if name == "REUSE.toml" else (root / name).read_bytes()
            # Match the Windows CLI's SourceZip.Create including the creator OS,
            # DOS archive attribute and fixed timestamp. Only text is exported.
            info = ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0))
            info.create_system = 0
            info.external_attr = 0x20
            z.writestr(info, content.decode("utf-8").replace("\r\n", "\n").encode("utf-8"),
                       compress_type=ZIP_STORED)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    action = parser.add_mutually_exclusive_group()
    action.add_argument("--list-cc0", action="store_true", help="Only paths reusable in full under CC0")
    action.add_argument("--json", action="store_true", help="Print the per-file license map")
    action.add_argument("--export-sample", type=Path, metavar="NEW.zip", help="New standalone example archive")
    args = parser.parse_args()
    if args.export_sample:
        export_sample(args.export_sample)
        return
    data = audit()
    if args.list_cc0:
        print("\n".join(sorted(cc0_paths(data))))
    elif args.json:
        print(json.dumps(data | META, ensure_ascii=False, indent=2, sort_keys=True))
    else:
        print(f"{len(data)} classified files + {len(META)} license and metadata files.")
        for label, count in sorted(Counter(data.values()).items()):
            print(f"{count:4}  {label}")


def cc0_paths(data):
    return {name for name, terms in (data | META).items() if terms in (CC0, CHOICE)}


if __name__ == "__main__":
    try:
        main()
    except (ValueError, KeyError, OSError, subprocess.CalledProcessError) as error:
        sys.exit(f"License audit failed: {error}")
