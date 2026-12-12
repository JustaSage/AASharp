"""Print an MCP entry for the unpacked directory. Never edit client settings."""
from pathlib import Path
import json
import sys
if __name__ == "__main__":
    import sys
    if sys.platform != "win32":
        raise SystemExit("AA# requires Windows x64 or ARM64.")
    print(json.dumps({"mcpServers":{"maa-gui":{"command":sys.executable,
                      "args":[str(Path(__file__).resolve().with_name("mcp_server.py"))]}}},ensure_ascii=False,indent=2))
