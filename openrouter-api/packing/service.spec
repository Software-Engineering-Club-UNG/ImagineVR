# How PyInstaller makes "ImagineVR Service.app". scripts/pack_service.py runs it and looks at what came of it; docs/desktop-service.md, "Packing it".
import os
from pathlib import Path

from PyInstaller.utils.hooks import collect_data_files

SERVER = Path(SPECPATH).parent
SHARED = SERVER.parent / "shared"
FINDS = "ImagineVR finds your headset on your network, and lets it in when you pair it. Nothing goes further than that network."

ours = [(str(SERVER / "imagine" / name), "imagine") for name in ("prompt.md", "known.pcm", "workshop.ndjson")]
ours += [(str(each), "imagine/prompts") for each in sorted((SERVER / "imagine" / "prompts").glob("*.md"))]
ours += [(str(SHARED / "catalog.json"), "shared"), (os.environ["PACK_NOTICES"], ".")]
ours += [(str(each), "shared/playbook") for each in sorted((SHARED / "playbook").glob("*.ndjson"))]

made = Analysis(
    [str(SERVER / "desktop_service.py")],
    pathex=[str(SERVER / "packing" / "instead"), str(SERVER)],
    # what is imported only when it is needed, or by a name that is put together
    hiddenimports=[f"imagine.{each.stem}" for each in sorted((SERVER / "imagine").glob("*.py")) if each.stem != "__init__"]
    + ["av", "faster_whisper", "uvicorn.lifespan.on", "uvicorn.loops.asyncio", "uvicorn.protocols.http.h11_impl", "uvicorn.protocols.websockets.websockets_sansio_impl"],
    datas=ours + collect_data_files("faster_whisper") + collect_data_files("certifi"),
    excludes=["tkinter", "_tkinter", "pytest", "kokoro_onnx", "PyInstaller", "pip", "setuptools"],
)
program = EXE(PYZ(made.pure), made.scripts, exclude_binaries=True, name="ImagineVR Service", console=True, strip=False, upx=False, target_arch="arm64")
BUNDLE(
    COLLECT(program, made.binaries, made.datas, name="ImagineVR Service", strip=False, upx=False),
    name="ImagineVR Service.app",
    bundle_identifier=os.environ["PACK_ID"],
    version=os.environ["PACK_VERSION"],
    info_plist={
        "CFBundleVersion": os.environ["PACK_BUILD"], "LSMinimumSystemVersion": os.environ["PACK_MINIMUM"], "LSBackgroundOnly": True,
        "NSLocalNetworkUsageDescription": FINDS, "NSBonjourServices": ["_imaginevr._tcp"],
    },
)
