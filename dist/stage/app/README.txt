BIMTECH Revit MCP 0.5.0

Add-in : %APPDATA%\Autodesk\Revit\Addins\2025\Bimtech.RevitMcp.addin and Bimtech.RevitMcp\
Server : this folder (node\node.exe, Node.js 24.20.0, and server\index.mjs)

Claude Desktop config (%APPDATA%\Claude\claude_desktop_config.json) gets, inside "mcpServers":

  "bimtech-revit-mcp": {
    "command": "<this folder>\\node\\node.exe",
    "args": ["<this folder>\\server\\index.mjs"],
    "env": { "REVIT_MCP_HOST": "127.0.0.1", "REVIT_MCP_PORT": "8081", "REVIT_MCP_TIMEOUT_MS": "15000" }
  }

The installer adds it (with a backup of the file) and the uninstaller removes it. If it could not, add it by hand.
Use: restart Claude Desktop, open Revit 2025, Add-Ins > BIMTECH MCP > MCP Bridge, then ask Claude "ping revit".