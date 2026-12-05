#!/usr/bin/env bash
# 发布 Linux 自包含单文件（桌面端 + CLI）
# 用法: ./scripts/publish-linux.sh [linux-x64|linux-arm64]
set -euo pipefail

RUNTIME="${1:-linux-x64}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
OUT="$ROOT/dist/$RUNTIME"

echo "发布桌面端 -> $OUT"
dotnet publish "$ROOT/src/PgSave.Desktop/PgSave.Desktop.csproj" \
  -c Release -r "$RUNTIME" --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=none \
  -o "$OUT"

echo "发布 CLI -> $OUT/cli"
dotnet publish "$ROOT/src/PgSave.Cli/PgSave.Cli.csproj" \
  -c Release -r "$RUNTIME" --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=none \
  -o "$OUT/cli"

chmod +x "$OUT/PgSave" "$OUT/cli/pgsave" 2>/dev/null || true
echo "完成："
ls -lh "$OUT" | grep -E "PgSave|pgsave" || ls -lh "$OUT"
