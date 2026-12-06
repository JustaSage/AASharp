#!/usr/bin/env python3
"""Build a local, sandboxed, ad-hoc-signed MAA.app. No installer, login item or global configuration."""
import argparse
import hashlib
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
TAG = "v6.23.3"
GUI = "55ebcaf0f32be2df64b28405eed1bb4f6218fa34"
GUI_SHA = "844adbf7d8a45557b4b819476a405b470c842ee6e80a973a6ac91901bcabc10b"
CORE_SHA = "454bd2988589410fff60e5d1ed34d681c051aeb7a095a277f31089542073aa5e"
HEADER_SHA = {
    "AsstCaller.h": "8f1245d55198364bc15beaa2ff91456c747e258beb7a7547f80751563f8c94b7",
    "AsstCallerExtra.h": "9229054cf8cd6a36eb4ae59e4927fb3e16de89800bf922f96b67d0c672450737",
    "AsstPort.h": "1c99ea5ceb121e323fefbd4116e344efa73640b719474b738aad1b15b6de4a64",
    "MaaCore.h": "a5ba43629a4e1f7d0eccf27f8a4d12e3e43ec86c6c820736f3b2f9a41b295d3b",
    "module.modulemap": "080e98d51a81fab3cda8fbde89ee7a3222cf5dba0e841c7f55d61a4c6e45fbf4",
}
FRAMEWORKS = {"MaaCore": "MaaCore", "MaaUtils": "MaaUtils", "fastdeploy_ppocr": "fastdeploy_ppocr",
              "webgpu_dawn": "Dawn", "onnxruntime": "ONNXRuntime", "opencv": "OpenCV"}
REPO = "MaaAssistantArknights/MaaAssistantArknights"


def fetch(url, file, expected):
    if not file.exists():
        print("下载", file.name, flush=True)
        subprocess.run(["/usr/bin/curl", "-fsSL", "--retry", "3", "--connect-timeout", "20",
                        "--proto", "=https", "--max-time", "900", "-o", str(file), url], check=True)
    digest = hashlib.sha256()
    with file.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            digest.update(chunk)
    if digest.hexdigest() != expected:
        raise ValueError(f"SHA-256 不匹配，已中止构建 {file}")


def build(work, destination, runtime_zip=None):
    def run(*args):
        subprocess.run(list(map(str, args)), check=True, cwd=work)
    source = work / "src"
    include = work / "include"
    builddir = work / "build"
    for p in (source, include, builddir):
        p.mkdir()
    archive = work / "gui.tar.gz"
    fetch(f"https://codeload.github.com/MaaAssistantArknights/MaaMacGui/tar.gz/{GUI}", archive, GUI_SHA)
    run("/usr/bin/tar", "-xzf", archive, "-C", source)
    gui = source / "MaaMacGui"
    (source / f"MaaMacGui-{GUI}").rename(gui)
    run(sys.executable, HERE / "apply.py", gui)
    project = gui / "MeoAsstMac.xcodeproj"
    lockfile = project / "project.xcworkspace/xcshareddata/swiftpm/Package.resolved"
    lockfile.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(HERE / "Package.resolved", lockfile)
    for name, sha in HEADER_SHA.items():
        fetch(f"https://raw.githubusercontent.com/{REPO}/{TAG}/include/{name}", include / name, sha)
    base = f"MAA-{TAG}-macos-runtime-universal"
    package = runtime_zip or work / (base + ".zip")
    if runtime_zip and not package.is_file():
        raise ValueError("指定的运行库压缩包不存在")
    fetch(f"https://github.com/{REPO}/releases/download/{TAG}/{base}.zip", package, CORE_SHA)
    run("/usr/bin/ditto", "-x", "-k", package, work / "runtime")
    runtime = work / "runtime" / base
    (runtime / "resource").rename(work / "resource")
    for lib, framework in FRAMEWORKS.items():
        dylib, = [p for p in runtime.glob("lib" + lib + "*.dylib") if not p.is_symlink()]
        headers = ["-headers", include] if lib == "MaaCore" else []
        run("xcodebuild", "-create-xcframework", "-library", dylib, *headers,
            "-output", builddir / (framework + ".xcframework"))
    derived = work / "dd"
    print("使用 Xcode 编译本机架构及已锁定版本的 Swift 依赖。", flush=True)
    # The sole dependency macro is JBird, locked in Package.resolved. No persistent
    # Xcode defaults are changed. Keep the upstream Debug sandbox entitlements.
    run("xcodebuild", "-quiet", "-project", project, "-scheme", "MAA", "-configuration", "Debug",
        "-destination", "platform=macOS,arch=" + platform.machine(), "-derivedDataPath", derived,
        "-clonedSourcePackagesDirPath", work / "pkgs", "-onlyUsePackageVersionsFromResolvedFile",
        "-skipMacroValidation", "-jobs", "4", "CODE_SIGN_IDENTITY=-", "CODE_SIGN_STYLE=Manual",
        "DEVELOPMENT_TEAM=", "PROVISIONING_PROFILE_SPECIFIER=", "ONLY_ACTIVE_ARCH=YES",
        "MARKETING_VERSION=6.23.3", "CURRENT_PROJECT_VERSION=62303", "REGISTER_APP_WITH_LAUNCH_SERVICES=NO", "build")
    product = derived / "Build/Products/Debug/MAA.app"
    for name in ["MacOS/adb", "MacOS/MAA", "Resources/resource/config.json", "Frameworks/libMaaCore.dylib"]:
        if not (product / "Contents" / name).is_file():
            raise RuntimeError("产物缺少 " + name)
    run("/usr/bin/codesign", "--verify", "--deep", "--strict", product)
    if destination.exists() or destination.is_symlink():
        raise FileExistsError(destination)
    product.rename(destination)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path.cwd() / "MAA-Bridge.app", help="新 .app 的路径")
    parser.add_argument("--runtime-zip", type=Path, help="复用已下载的 v6.23.3 macOS runtime universal ZIP")
    args = parser.parse_args()
    if sys.platform != "darwin" or not shutil.which("xcodebuild"):
        parser.error("请在 macOS 上使用完整 Xcode")
    destination = args.output.expanduser().absolute()
    if destination.suffix != ".app" or destination.exists() or destination.is_symlink():
        parser.error("请指定尚不存在的 .app，保留原有应用")
    if not destination.parent.is_dir():
        parser.error("输出父目录不存在")
    subprocess.run(["xcodebuild", "-version"], check=True)
    with tempfile.TemporaryDirectory(prefix=".maa-mac-", dir=destination.parent) as tmp:
        build(Path(tmp).resolve(), destination, args.runtime_zip.expanduser().resolve() if args.runtime_zip else None)
    print(f"已生成 {destination}，未安装或启动。请关闭其他 MAA 后仅运行这个副本。")


if __name__ == "__main__":
    main()
