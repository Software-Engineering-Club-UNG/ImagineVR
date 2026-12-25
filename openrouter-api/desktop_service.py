"""Starts the ImagineVR service for the desktop app, and for nothing else: docs/desktop-service.md is the contract.

    python desktop_service.py          from any folder, with no arguments; the first line of its input says the rest
    python desktop_service.py mcp      an MCP server for the one that is running (imagine/claude_mcp.py)

A developer starts the server as README.md says. This one takes nothing from the environment and reads no .env, writes nothing
beside itself, and goes when whoever started it is gone.
"""

import json
import os
import sys


def main() -> None:
    sys.dont_write_bytecode = True      # the installation may be read-only, and is signed
    for name in [name for name in os.environ if name.startswith(("IMAGINE_", "OPENROUTER_", "ELEVENLABS_", "FASTAPI_", "OTEL_"))]:
        del os.environ[name]
    os.environ["PYTHON_DOTENV_DISABLED"] = "1"
    os.environ["ORT_DISABLE_TELEMETRY"] = "1"   # config.py says why; here nobody can have it otherwise
    os.environ["HF_HUB_OFFLINE"] = "1"  # weights are fetched when somebody says so, by weights.py, and never by a library that misses them
    sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
    if sys.argv[1:2] == ["mcp"]:        # the other way: a small program that a Claude starts (#325). It speaks on its output, so nothing else does
        from imagine import claude_mcp
        claude_mcp.main(sys.argv[2:])
        return
    try:
        from imagine import service
    except Exception as exc:  # noqa: BLE001 - whatever is missing, there is no service without it
        missing = getattr(exc, "name", None)
        print(json.dumps({"event": "failed", "code": "damaged_installation", "message": "ImagineVR is not installed completely. Install it again.",
                          "retry": False, "detail": type(exc).__name__ + (f" {missing}" if missing else "")}), flush=True)
        os._exit(1)
    service.main()


if __name__ == "__main__":
    main()
