#!/usr/bin/env bash
set -euo pipefail

REPO="${LIUNIUM_REPO:-MacroSTAR-Org/LiuniumAgent}"
VERSION="${LIUNIUM_VERSION:-latest}"
INSTALL_DIR="${LIUNIUM_INSTALL_DIR:-$HOME/.local/share/liunium-agent}"
BIN_DIR="${LIUNIUM_BIN_DIR:-$HOME/.local/bin}"

log() { printf '\033[1;36m[liunium-agent]\033[0m %s\n' "$*"; }
err() { printf '\033[1;31m[liunium-agent]\033[0m %s\n' "$*" >&2; exit 1; }

detect_rid() {
  local os arch
  os="$(uname -s | tr '[:upper:]' '[:lower:]')"
  arch="$(uname -m | tr '[:upper:]' '[:lower:]')"
  case "$os" in
    linux)
      case "$arch" in
        x86_64|amd64) echo "linux-x64" ;;
        *) err "暂不支持的 Linux 架构: $arch（当前提供 linux-x64 / osx-arm64 / osx-x64 / win-x64）" ;;
      esac
      ;;
    darwin)
      case "$arch" in
        arm64|aarch64) echo "osx-arm64" ;;
        x86_64|amd64) echo "osx-x64" ;;
        *) err "暂不支持的 macOS 架构: $arch" ;;
      esac
      ;;
    *)
      err "暂不支持的系统: $os（Windows 请使用 install.ps1）"
      ;;
  esac
}

verify_sha256() {
  local file="$1" expected="$2" actual=""
  if command -v sha256sum >/dev/null 2>&1; then
    actual="$(sha256sum "$file" | awk '{print $1}')"
  elif command -v shasum >/dev/null 2>&1; then
    actual="$(shasum -a 256 "$file" | awk '{print $1}')"
  else
    log "警告: 未找到 sha256sum / shasum，跳过校验"
    return 0
  fi
  [ "$actual" = "$expected" ] || err "SHA-256 校验失败: 期望 $expected，实际 $actual"
  log "SHA-256 校验通过"
}

main() {
  command -v curl >/dev/null 2>&1 || err "需要 curl 才能下载安装包"
  command -v tar >/dev/null 2>&1 || err "需要 tar 才能解压安装包"

  local rid archive base_url tmp_dir sums_url archive_url
  rid="$(detect_rid)"
  archive="liunium-agent-${rid}.tar.gz"

  if [ "$VERSION" = "latest" ]; then
    base_url="https://github.com/${REPO}/releases/latest/download"
  else
    base_url="https://github.com/${REPO}/releases/download/${VERSION}"
  fi

  archive_url="${base_url}/${archive}"
  sums_url="${base_url}/SHA256SUMS.txt"

  tmp_dir="$(mktemp -d)"
  trap 'rm -rf "$tmp_dir"' EXIT

  log "检测到平台: ${rid}"
  log "下载完整版安装包: ${archive_url}"
  curl -fSL --progress-bar "$archive_url" -o "${tmp_dir}/${archive}" \
    || err "下载失败。请确认仓库 Release 中存在 ${archive}（私有仓库请先配置网络/权限或下载离线包）。"

  if curl -fsSL "$sums_url" -o "${tmp_dir}/SHA256SUMS.txt"; then
    local expected
    expected="$(grep -E "[[:space:]]${archive}\$" "${tmp_dir}/SHA256SUMS.txt" | awk '{print $1}' | head -n 1 || true)"
    if [ -n "$expected" ]; then
      verify_sha256 "${tmp_dir}/${archive}" "$expected"
    fi
  fi

  log "安装到: ${INSTALL_DIR}"
  rm -rf "$INSTALL_DIR"
  mkdir -p "$INSTALL_DIR" "$BIN_DIR"
  tar -xzf "${tmp_dir}/${archive}" -C "$INSTALL_DIR" --strip-components=1

  chmod +x "$INSTALL_DIR/liunium-agent" "$INSTALL_DIR/bin/liunium-agent" "$INSTALL_DIR/toolhost/LiuniumAgent.ToolHost" "$INSTALL_DIR/kernel/Liunium.Api" 2>/dev/null || true

  if [ "$(uname -s)" = "Darwin" ] && command -v xattr >/dev/null 2>&1; then
    xattr -dr com.apple.quarantine "$INSTALL_DIR" 2>/dev/null || true
  fi

  ln -sf "$INSTALL_DIR/liunium-agent" "$BIN_DIR/liunium-agent"

  log "安装完成！"
  echo ""
  echo "  一键体检:  liunium-agent doctor"
  echo "  一键启动:  liunium-agent start"
  echo "  查看模型:  liunium-agent models"
  echo "  单次运行:  liunium-agent run --prompt \"你好\""
  echo ""
  case ":${PATH}:" in
    *":${BIN_DIR}:"*) ;;
    *)
      echo "  提示: 请将 ${BIN_DIR} 加入 PATH："
      echo "    export PATH=\"${BIN_DIR}:\$PATH\""
      echo ""
      ;;
  esac
}

main "$@"
