#!/usr/bin/env python3
"""Gets the WPF NT template pack (IceTeaGroup.WPF-NT.Templates, dotnet new templates) that the Visual Studio extension bundles: the
extension installs it, so the templates show in File > New > Project and Add > New Item without dotnet new install.

  python3 hosts/visualstudio/fetch-templates.py [--version 1.0.0-preview.1] [--pack-from ../WPF-NT] [--out hosts/visualstudio/templates]

Downloads the newest version from nuget.org, prereleases included, or --version. With --pack-from (a checkout of
WPF-NT), packs the templates project (templates/*.Templates.csproj) instead when nuget.org has no version yet, or always with --pack.
Writes one IceTeaGroup.WPF-NT.Templates.<version>.nupkg into --out, after removing older ones.
"""
import argparse
import glob
import json
import os
import shutil
import subprocess
import sys
import tempfile
import urllib.error
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
PACKAGE = "IceTeaGroup.WPF-NT.Templates"
FEED = "https://api.nuget.org/v3-flatcontainer/" + PACKAGE.lower()


def download(version, out):
    try:
        if not version:
            with urllib.request.urlopen(f"{FEED}/index.json", timeout=60) as r:
                versions = json.load(r)["versions"]
            if not versions:
                return None
            version = versions[-1]
        url = f"{FEED}/{version.lower()}/{PACKAGE.lower()}.{version.lower()}.nupkg"
        path = os.path.join(out, f"{PACKAGE}.{version}.nupkg")
        with urllib.request.urlopen(url, timeout=120) as r, open(path, "wb") as f:
            f.write(r.read())
        return path
    except urllib.error.HTTPError as e:
        if e.code == 404:
            return None
        raise


def pack(repo, version, out):
    templates = os.path.join(repo, "templates")
    # The templates project, whatever its file name (WPF-NT.Templates.csproj before the rename); its PackageId is PACKAGE.
    projects = sorted(glob.glob(os.path.join(templates, "*.Templates.csproj")))
    if len(projects) != 1:
        raise SystemExit(f"No single {templates}/*.Templates.csproj.")
    project = os.path.basename(projects[0])
    # Packed from a copy outside both repositories: neither one's global.json (an SDK this machine may not have) nor
    # its Directory.Build files apply. The pack is netstandard2.0 and needs any .NET SDK.
    with tempfile.TemporaryDirectory() as work:
        copy = os.path.join(work, "templates")
        shutil.copytree(templates, copy, ignore=shutil.ignore_patterns("bin", "obj"))
        for name in ("Directory.Build.props", "Directory.Build.targets"):
            with open(os.path.join(work, name), "w") as f:
                f.write("<Project />\n")
        command = ["dotnet", "pack", os.path.join(copy, project), "-c", "Release", "-o", os.path.abspath(out), "--nologo", "-v", "q"]
        if version:
            command.append(f"-p:PackageVersion={version}")
        subprocess.run(command, check=True, cwd=work)
    packed = sorted(glob.glob(os.path.join(out, f"{PACKAGE}.[0-9]*.nupkg")), key=os.path.getmtime)
    if not packed:
        raise SystemExit(f"dotnet pack wrote no {PACKAGE} package (the PackageId of {project} must be {PACKAGE}).")
    return packed[-1]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--version")
    parser.add_argument("--pack-from", help=f"a checkout of WPF-NT to pack the templates from")
    parser.add_argument("--pack", action="store_true", help="pack from --pack-from even when nuget.org has the package")
    parser.add_argument("--out", default=os.path.join(HERE, "templates"))
    args = parser.parse_args()
    os.makedirs(args.out, exist_ok=True)
    for old in glob.glob(os.path.join(args.out, f"{PACKAGE}.*.nupkg")):
        os.remove(old)

    path = None if args.pack else download(args.version, args.out)
    if path is None:
        if not args.pack_from:
            raise SystemExit(f"{PACKAGE} {args.version or ''} is not on nuget.org; pass --pack-from <WPF-NT checkout>.")
        path = pack(args.pack_from, args.version, args.out)
    print(path)


if __name__ == "__main__":
    sys.exit(main())
