"""Build sitsike 2.3 for Windows x64 with Python 3.9+, .NET Framework 4.8 and Inno Setup 6."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parent
PAYLOAD = ROOT / "payload"
FRAMEWORK = Path(os.environ.get("WINDIR", r"C:\Windows")) / "Microsoft.NET/Framework64/v4.0.30319"
ISCC = Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Inno Setup 6/ISCC.exe"
ISS = ROOT / "installer/sitsike.iss"
REFERENCES = (
    "System", "System.Core", "System.Xaml", "System.Security", "System.Web.Extensions",
    "System.Net.Http", "WPF/PresentationCore", "WPF/PresentationFramework", "WPF/WindowsBase",
    "System.Drawing", "System.Windows.Forms", "System.Xml", "System.Configuration",
    "System.IO.Compression", "System.IO.Compression.FileSystem", "System.Management",
)
FILES = (
    "sitsike.exe", "xray.exe", "sing-box.exe", "geoip.dat", "geosite.dat",
    "LICENSE-Xray.txt", "LICENSE-sing-box.txt", "SOURCE-sing-box.txt",
    "LICENSE-Rules.txt", "使用说明.txt",
)
PINNED = {
    "xray.exe": "1ca7a2cf61ba2c5d20b21a80d405b57933939751081cb289f07bd8ddf7cc3185",
    "LICENSE-Xray.txt": "1f256ecad192880510e84ad60474eab7589218784b9a50bc7ceee34c2b91f1d5",
    "sing-box.exe": "3b05bed4dcbfcaf2cea3de786486d8bcc0354582b104a31db67c3a7c27ff9b2c",
    "geoip.dat": "4064cc58855d525b7f6b6bb0f9dbda5ec3776f5963b18bfe3d5ee28ef7248c16",
    "geosite.dat": "06143a0ed0081d0a092f5cd50c4c50f7a04dd227f5ef79c98cde0777821983b4",
}
RULE_SOURCES = {
    "geoip.dat": ("geoip-only-cn-private.dat", "8925adb05d5a1be26ddf057197806bc805c12c46d87ebf304ee808cffd9e8bc7"),
    "geosite.dat": ("dlc.dat", "618b981e18d85caeeadc52c2d85b1bfc52af34698859807c122baa38719db520"),
}


def checked(path):
    if not path.is_file() or not path.stat().st_size:
        raise SystemExit(f"缺少文件或文件为空 {path}")
    return path


def sha256(path):
    h = hashlib.sha256()
    with checked(path).open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def cn_record(data):
    """Keep the original encoded CN entry from a pinned GeoIPList or GeoSiteList."""
    pos = 0
    while pos < len(data):
        start = pos
        if data[pos] != 0x0A:  # repeated entry = 1, length-delimited
            break
        pos += 1
        size = 0
        for shift in range(0, 35, 7):
            if pos == len(data):
                raise SystemExit("规则记录长度缺失")
            value = data[pos]
            pos += 1
            size |= (value & 0x7F) << shift
            if value < 128:
                break
        else:
            raise SystemExit("规则记录长度无效")
        end = pos + size
        if end > len(data):
            break
        if data.startswith(b"\x0a\x02CN", pos, end):
            return data[start:end]
        pos = end
    raise SystemExit("规则格式异常或未找到 CN 记录")


def prepare(directory):
    """Validate local upstream artifacts before replacing any bundled dependencies."""
    if not directory.is_dir():
        raise SystemExit("请指定已解压的依赖目录")
    PAYLOAD.mkdir(exist_ok=True)
    if PAYLOAD.resolve() != PAYLOAD:
        raise SystemExit("依赖输出目录不能是链接")
    with tempfile.TemporaryDirectory(dir=PAYLOAD) as staging:
        staged = []
        for name in ("xray.exe", "sing-box.exe", *RULE_SOURCES):
            raw, digest = RULE_SOURCES.get(name, (name, PINNED[name]))
            source = directory / raw
            if name in RULE_SOURCES and not source.exists():
                # Also accept exact, previously verified CN-only data files.
                source, digest = directory / name, PINNED[name]
            data = checked(source).read_bytes()
            if hashlib.sha256(data).hexdigest() != digest:
                raise SystemExit(f"原始依赖校验失败 {source.name}")
            if name in RULE_SOURCES and source.name == raw:
                data = cn_record(data)
            target = Path(staging) / name
            target.write_bytes(data)
            if sha256(target) != PINNED[name]:
                raise SystemExit(f"输出依赖校验失败 {name}")
            staged.append(target)
        for target in staged:
            target.replace(PAYLOAD / target.name)
            print("OK", target.name, PINNED[target.name])


def compile_app(test=False):
    exe = PAYLOAD / ("QA.exe" if test else "sitsike.exe")
    icon = checked(ROOT / "installer/sitsike.ico")
    args = [
        str(checked(FRAMEWORK / "csc.exe")), "/nologo", "/platform:x64",
        "/codepage:65001", "/optimize+", "/win32icon:" + str(icon),
        "/target:exe" if test else "/target:winexe",
        "/main:PcLink.QATest" if test else "/main:PcLink.Program",
        "/out:" + str(exe),
    ]
    for lib in REFERENCES:
        args.append("/reference:" + str(checked(FRAMEWORK / (lib + ".dll"))))
    for name in ("mark.png", "globe.png"):
        source = checked(ROOT / "assets" / name)
        args.append("/resource:" + str(source.relative_to(ROOT)) + ",PcLink." + name)
    args += [str(p) for p in sorted((ROOT / "src").glob("*.cs"))]
    if test:
        args.append("/define:SITS_TEST")
        args.append(str(checked(ROOT / "tests/QA.cs")))
    PAYLOAD.mkdir(exist_ok=True)
    subprocess.run(args, cwd=ROOT, check=True)
    print(exe.relative_to(ROOT), "SHA256", sha256(exe), flush=True)


def check_installer():
    text = checked(ISS).read_text(encoding="utf-8-sig")
    section = text.split("[Files]", 1)[1].split("[Icons]", 1)[0]
    sources = re.findall(r'^Source:\s*"([^"]+)"', section, re.MULTILINE)
    if sources != ["..\\payload\\" + name for name in FILES]:
        raise SystemExit("安装脚本文件清单与允许打包的文件不同。")
    for name in FILES:
        path = checked(PAYLOAD / name)
        if path.resolve().parent != PAYLOAD.resolve() or path.is_symlink():
            raise SystemExit(f"安装文件位置异常 {name}")
        if name in PINNED:
            # Git can convert text line endings on Windows. Keep binary checks byte-exact.
            digest = (hashlib.sha256(path.read_bytes().replace(b"\r\n", b"\n")).hexdigest()
                      if name.endswith(".txt") else sha256(path))
            if digest != PINNED[name]:
                raise SystemExit(f"安装文件校验失败 {name}")


def pack():
    check_installer()
    checked(ROOT / "installer/sitsike.ico")
    (ROOT / "dist").mkdir(exist_ok=True)
    subprocess.run([str(checked(ISCC)), "/Q", str(ISS)], cwd=ROOT, check=True)
    exe = ROOT / "dist/sitsike-Setup.exe"
    manifest = {
        "InstallerSHA256": sha256(exe),
        "PayloadSHA256": {name: sha256(PAYLOAD / name) for name in FILES},
    }
    (ROOT / "tests/payload-manifest.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(exe.relative_to(ROOT), "SHA256", manifest["InstallerSHA256"], flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="构建 sitsike 客户端与统一安装包")
    action = parser.add_mutually_exclusive_group()
    action.add_argument("--prepare", metavar="DIR", type=Path, help="仅校验并导入本地内核与 CN 路由数据")
    action.add_argument("--compile", action="store_true", help="仅编译 payload/sitsike.exe")
    action.add_argument("--test", action="store_true", help="仅编译 payload/QA.exe")
    action.add_argument("--pack", action="store_true", help="使用已有的客户端文件生成安装包")
    options = parser.parse_args()
    if options.prepare:
        prepare(options.prepare)
        raise SystemExit(0)
    if os.name != "nt":
        raise SystemExit("请在 Windows x64 上运行本构建脚本。")
    if not options.pack:
        compile_app(options.test)
    if not options.test and not options.compile:
        pack()
