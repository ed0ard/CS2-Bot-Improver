"""Build the managed server plug-in against an exact, user-supplied upstream ZIP."""
import argparse
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile

from practice import BIN, HERE, atomic, tagzip


REFERENCES = (
    "addons/counterstrikesharp/api/CounterStrikeSharp.API.dll",
    "addons/counterstrikesharp/api/Microsoft.Extensions.Logging.Abstractions.dll",
    "addons/counterstrikesharp/shared/BotControllerApi/BotControllerApi.dll",
)
PRODUCTS = ("FairPractice.dll", "FairPractice.deps.json")


def build(archive: Path, dotnet: str) -> None:
    version = tagzip(archive)  # Reject unknown archives before reading DLLs or writing output.
    with tempfile.TemporaryDirectory(prefix="fairpractice-build-") as temp:
        tmp = Path(temp)
        with zipfile.ZipFile(archive) as release:
            for entry in REFERENCES:
                (tmp / Path(entry).name).write_bytes(release.read(entry))
        out = tmp / "out"
        env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
        env.setdefault("DOTNET_CLI_HOME", str(tmp / "cli"))
        subprocess.run([
            dotnet, "build", str(HERE / "src" / "FairPractice.csproj"),
            "-t:Rebuild", "-c", "Release", "-o", str(out),
            f"-p:RefsDir={tmp}", f"-p:BaseIntermediateOutputPath={tmp / 'obj'}/",
            f"-p:RestoreConfigFile={HERE / 'NuGet.Config'}",
        ], cwd=HERE, env=env, check=True)
        products = {name: (out / name).read_bytes() for name in PRODUCTS}
        for name, data in products.items():
            atomic(HERE / "bin" / BIN[version] / name, data)
    print(f"Built {version} server plug-in in bin/{BIN[version]}/ (no game files installed).")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("official_zip", type=Path, nargs="+")
    parser.add_argument("--dotnet", default="dotnet", help="path to a .NET 10 SDK executable")
    args = parser.parse_args()
    try:
        for archive in args.official_zip:
            build(archive, args.dotnet)
    except (OSError, ValueError, KeyError, zipfile.BadZipFile, subprocess.CalledProcessError) as exc:
        sys.exit(f"STOP: {exc}")
