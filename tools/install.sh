#!/usr/bin/env bash
# DotNetCloud — Linux Install & Upgrade Script
# Usage: curl -fsSL https://raw.githubusercontent.com/LLabmik/DotNetCloud/main/tools/install.sh | bash
#
# This script installs or upgrades DotNetCloud on Debian-based Linux distributions.
# It detects existing installations and handles upgrades safely:
#   - Stops the running service before replacing binaries
#   - Cleans stale files from previous versions
#   - Runs database migrations after upgrade
#   - Restarts the service automatically
#
# Requirements:
#   - Debian-based Linux (Ubuntu 22.04+, Debian 12+, Linux Mint 21+)
#   - curl or wget
#   - Root or sudo access
#
# License: AGPL-3.0 — https://github.com/LLabmik/DotNetCloud

set -euo pipefail

# --- Configuration ---
REPO="LLabmik/DotNetCloud"
INSTALL_DIR="/opt/dotnetcloud"
CONFIG_DIR="/etc/dotnetcloud"
DATA_DIR="/var/lib/dotnetcloud"
LOG_DIR="/var/log/dotnetcloud"
RUN_DIR="/run/dotnetcloud"
SERVICE_USER="dotnetcloud"
SERVICE_GROUP="dotnetcloud"
REQUIRED_CONFIG_SCHEMA_VERSION=2

# --- State (set during execution) ---
IS_UPGRADE=false
HAS_PARTIAL_INSTALL=false
INSTALLED_VERSION=""
LATEST_VERSION=""
SETUP_MODE=""     # "beginner", "normal", or "demo"; set by parse_install_args or ask_setup_mode
DEMO_PUBLIC_DOMAIN=""
DEMO_INTERNAL_HOST=""
DEMO_TRUSTED_PROXIES=""
DEMO_ALLOW_CIDR=""

# --- Colors ---
RED='\033[0;31m'
GREEN='\033[0;32m'
YELLOW='\033[1;33m'
BLUE='\033[0;34m'
NC='\033[0m' # No Color

info()  { echo -e "${BLUE}[INFO]${NC} $*"; }
ok()    { echo -e "${GREEN}[OK]${NC} $*"; }
warn()  { echo -e "${YELLOW}[WARN]${NC} $*"; }
error() { echo -e "${RED}[ERROR]${NC} $*" >&2; }
fatal() { error "$*"; exit 1; }

# Set when install_dotnetcloud creates its private download directory.
TEMP_INSTALL_DIR=""

# --- Cleanup on unexpected exit ---
cleanup_on_error() {
    local EXIT_CODE=$?
    if [[ -n "$TEMP_INSTALL_DIR" && -d "$TEMP_INSTALL_DIR" ]]; then
        rm -rf "$TEMP_INSTALL_DIR" 2>/dev/null || true
    fi
    if [[ $EXIT_CODE -ne 0 ]]; then
        echo ""
        error "Installation failed (exit code: $EXIT_CODE)."
        echo ""
        if [[ "$IS_UPGRADE" == true ]]; then
            error "Upgrade was interrupted. The previous version's data and config are intact."
            info  "Try re-running the installer to resume the upgrade."
        else
            info  "If this is a network issue, check your connection and try again."
            info  "For help, open an issue: https://github.com/${REPO}/issues"
        fi
    fi
}
trap cleanup_on_error EXIT

# --- Diagnostics: show recent systemd logs for startup failures ---
show_recent_service_logs() {
    if command -v journalctl >/dev/null 2>&1; then
        warn "Recent dotnetcloud service logs (last 30 lines):"
        $SUDO journalctl -u dotnetcloud -n 30 --no-pager 2>/dev/null || true
    else
        warn "journalctl is not available on this system."
    fi
}

get_runtime_config_file() {
    local config_file="${CONFIG_DIR}/config.json"
    if [[ -f "$config_file" ]]; then
        echo "$config_file"
        return 0
    fi

    config_file="/root/.config/dotnetcloud/config.json"
    if [[ -f "$config_file" ]]; then
        echo "$config_file"
        return 0
    fi

    return 1
}

build_local_health_probe_urls() {
    local enable_https="true"
    local https_port="5443"
    local http_port="5080"
    local config_file=""

    if config_file=$(get_runtime_config_file); then
        local parsed_enable_https
        parsed_enable_https=$(grep -oP '"(?:enableHttps|EnableHttps)"\s*:\s*\K(true|false)' "$config_file" 2>/dev/null | head -n1 || true)
        local parsed_https_port
        parsed_https_port=$(grep -oP '"(?:httpsPort|HttpsPort)"\s*:\s*\K[0-9]+' "$config_file" 2>/dev/null | head -n1 || true)
        local parsed_http_port
        parsed_http_port=$(grep -oP '"(?:httpPort|HttpPort)"\s*:\s*\K[0-9]+' "$config_file" 2>/dev/null | head -n1 || true)

        if [[ -n "$parsed_enable_https" ]]; then
            enable_https="$parsed_enable_https"
        fi
        if [[ -n "$parsed_https_port" ]]; then
            https_port="$parsed_https_port"
        fi
        if [[ -n "$parsed_http_port" ]]; then
            http_port="$parsed_http_port"
        fi
    fi

    if [[ "$enable_https" == "true" ]]; then
        echo "https://localhost:${https_port}/health/live"
    fi

    echo "http://localhost:${http_port}/health/live"
}

build_local_access_urls() {
    local enable_https="true"
    local https_port="5443"
    local http_port="5080"
    local config_file=""

    if config_file=$(get_runtime_config_file); then
        local parsed_enable_https
        parsed_enable_https=$(grep -oP '"(?:enableHttps|EnableHttps)"\s*:\s*\K(true|false)' "$config_file" 2>/dev/null | head -n1 || true)
        local parsed_https_port
        parsed_https_port=$(grep -oP '"(?:httpsPort|HttpsPort)"\s*:\s*\K[0-9]+' "$config_file" 2>/dev/null | head -n1 || true)
        local parsed_http_port
        parsed_http_port=$(grep -oP '"(?:httpPort|HttpPort)"\s*:\s*\K[0-9]+' "$config_file" 2>/dev/null | head -n1 || true)

        if [[ -n "$parsed_enable_https" ]]; then
            enable_https="$parsed_enable_https"
        fi
        if [[ -n "$parsed_https_port" ]]; then
            https_port="$parsed_https_port"
        fi
        if [[ -n "$parsed_http_port" ]]; then
            http_port="$parsed_http_port"
        fi
    fi

    if [[ "$enable_https" == "true" ]]; then
        echo "https://localhost:${https_port}"
    fi

    echo "http://localhost:${http_port}"
}

print_runtime_endpoint_summary() {
    local access_urls=()
    local health_urls=()
    mapfile -t access_urls < <(build_local_access_urls)
    mapfile -t health_urls < <(build_local_health_probe_urls)

    info "Direct local access endpoints:"
    local url
    for url in "${access_urls[@]}"; do
        echo "  ${url}"
    done
    echo ""

    info "Local health probe endpoints:"
    for url in "${health_urls[@]}"; do
        echo "  ${url}"
    done
    echo ""

    info "Port note: 5080/5443 are DotNetCloud's internal Kestrel ports."
    info "If you use a reverse proxy, the public HTTPS port can differ (for example 15443)."
}

upgrade_requires_setup_review() {
    [[ -f "${CONFIG_DIR}/.setup-required" ]]
}

print_upgrade_summary() {
    echo ""
    ok "Upgrade complete! v${INSTALLED_VERSION} → v${LATEST_VERSION}"
    echo ""
    info "Your existing DotNetCloud data and configuration were preserved."

    if systemctl is-active --quiet dotnetcloud.service 2>/dev/null; then
        info "DotNetCloud service status: running"
    else
        warn "DotNetCloud service status: not confirmed running"
    fi

    if upgrade_requires_setup_review; then
        warn "This upgrade introduced new settings that still need your review."
        info "Run this once to confirm the new options using your existing values as defaults:"
        echo "  sudo dotnetcloud setup"
    else
        info "No additional setup steps are required for this upgrade."
    fi

    echo ""
    print_runtime_endpoint_summary
    echo ""

    if systemctl is-active --quiet dotnetcloud.service 2>/dev/null; then
        info "Next step: open one of the direct local access URLs above, or use your normal reverse-proxy/public URL if you already have one."
    else
        warn "If DotNetCloud is not responding yet, check:"
        echo "  sudo systemctl status dotnetcloud"
        echo "  sudo journalctl -u dotnetcloud -f"
    fi
}

probe_health_url() {
    local url="$1"
    if [[ "$url" == https://* ]]; then
        curl -ksf "$url" >/dev/null 2>&1
    else
        curl -sf "$url" >/dev/null 2>&1
    fi
}

wait_for_local_health() {
    local max_retries="${1:-15}"
    local retries=0
    mapfile -t health_urls < <(build_local_health_probe_urls)

    while [[ $retries -lt $max_retries ]]; do
        local url
        for url in "${health_urls[@]}"; do
            if probe_health_url "$url"; then
                return 0
            fi
        done

        sleep 2
        retries=$((retries + 1))
    done

    return 1
}

# --- Pre-flight checks ---
check_prerequisites() {
    info "Checking prerequisites..."

    # Must be Linux
    if [[ "$(uname -s)" != "Linux" ]]; then
        fatal "This installer only supports Linux. For Windows, see: https://github.com/${REPO}#windows"
    fi

    # Must be root or have sudo
    if [[ $EUID -ne 0 ]]; then
        if command -v sudo &>/dev/null; then
            warn "Not running as root. Will use sudo for privileged operations."
            SUDO="sudo"
        else
            fatal "This script must be run as root or with sudo available."
        fi
    else
        SUDO=""
    fi

    # Check for Debian-based distro
    if [[ ! -f /etc/debian_version ]] && [[ ! -f /etc/lsb-release ]]; then
        warn "This installer is designed for Debian-based distributions (Ubuntu, Debian, Linux Mint)."
        warn "It may work on other distributions but is not tested."
    fi

    # Check for required tools
    for cmd in curl tar gpg; do
        if ! command -v "$cmd" &>/dev/null; then
            info "Installing $cmd..."
            $SUDO apt-get update -qq && $SUDO apt-get install -y -qq "$cmd"
        fi
    done

    # Media tooling (Video module: thumbnails via ffmpegthumbnailer, metadata via ffprobe)
    if ! command -v ffmpegthumbnailer &>/dev/null; then
        info "Installing ffmpegthumbnailer..."
        $SUDO apt-get update -qq && $SUDO apt-get install -y -qq ffmpegthumbnailer
    fi
    if ! command -v ffprobe &>/dev/null; then
        info "Installing ffmpeg..."
        $SUDO apt-get update -qq && $SUDO apt-get install -y -qq ffmpeg
    fi

    # ── .NET 10 Runtime ──────────────────────────────────────────
    # DotNetCloud server, CLI, and modules are all framework-dependent on .NET 10.
    if ! command -v dotnet &>/dev/null; then
        warn ".NET 10 is required but 'dotnet' was not found."
        if $SUDO apt-get update -qq && $SUDO apt-get install -y -qq dotnet-sdk-10.0 2>/dev/null; then
            ok "Installed .NET 10 SDK."
        else
            warn "Could not install dotnet-sdk-10.0 via APT."
            info "Install it manually, then re-run this installer:"
            echo "  https://learn.microsoft.com/dotnet/core/install/linux"
            echo ""
        fi
    fi

    if command -v dotnet &>/dev/null; then
        if dotnet --list-runtimes 2>/dev/null | grep -q 'Microsoft.NETCore.App 10\.'; then
            ok ".NET 10 runtime detected."
        else
            error ".NET 10 runtime is required but was not found."
            info "  Run: dotnet --list-runtimes  to see installed runtimes."
            info "  Install .NET 10: https://learn.microsoft.com/dotnet/core/install/linux"
            fatal "Install .NET 10 and re-run this installer."
        fi
    else
        fatal "dotnet command not available after installation attempt. Install .NET 10 manually."
    fi

    # ── FUSE filesystem (Files On-Demand for SyncTray desktop client) ────
    if ! command -v fusermount3 &>/dev/null; then
        info "Installing fuse3 for virtual file system support..."
        $SUDO apt-get update -qq && $SUDO apt-get install -y -qq fuse3
    fi

    local fuse_check_user="${SUDO_USER:-$USER}"
    if ! groups "$fuse_check_user" | grep -q '\bfuse\b' 2>/dev/null; then
        warn "The desktop user '$fuse_check_user' is not in the 'fuse' group."
        warn "Virtual file system (Files On-Demand) will not work until that user is added:"
        warn "  sudo usermod -a -G fuse $fuse_check_user"
        warn "  (log out and back in for this to take effect)"
    fi

    ok "Prerequisites satisfied."
}

# --- Semantic version comparison ---
# Returns: 0 if equal, 1 if $1 > $2, 2 if $1 < $2
# Handles pre-release suffixes: 1.0.0 > 1.0.0-alpha; 1.0.0-alpha < 1.0.0-beta.
version_compare() {
    if [[ "$1" == "$2" ]]; then
        return 0
    fi

    # Split each version into a numeric core and an optional pre-release suffix.
    local a_core="${1%%[-+]*}"
    local b_core="${2%%[-+]*}"
    local a_pre="${1#"$a_core"}"
    local b_pre="${2#"$b_core"}"
    a_pre="${a_pre#[+-]}"
    b_pre="${b_pre#[+-]}"

    local IFS=.
    local i ver1=($a_core) ver2=($b_core)

    # Pad shorter version with zeros
    for ((i=${#ver1[@]}; i<${#ver2[@]}; i++)); do
        ver1[i]=0
    done
    for ((i=${#ver2[@]}; i<${#ver1[@]}; i++)); do
        ver2[i]=0
    done

    for ((i=0; i<${#ver1[@]}; i++)); do
        # Base-10 arithmetic guards against empty components and leading zeros.
        local v1="${ver1[i]:-0}"
        local v2="${ver2[i]:-0}"
        if ((10#$v1 > 10#$v2)); then
            return 1
        fi
        if ((10#$v1 < 10#$v2)); then
            return 2
        fi
    done

    # Core versions are equal — compare pre-release suffixes.
    if [[ -z "$a_pre" && -n "$b_pre" ]]; then
        return 1   # 1.0.0 > 1.0.0-alpha
    fi
    if [[ -n "$a_pre" && -z "$b_pre" ]]; then
        return 2   # 1.0.0-alpha < 1.0.0
    fi
    if [[ "$a_pre" == "$b_pre" ]]; then
        return 0
    fi
    if [[ "$a_pre" > "$b_pre" ]]; then
        return 1
    fi
    return 2
}

# --- Detect existing installation ---
detect_existing_install() {
    # A completed setup writes config.json. Binaries alone (the VERSION file or
    # the CLI DLL) remain behind when the setup wizard is cancelled mid-way —
    # that is an INCOMPLETE install, not an upgrade, so we re-run setup instead
    # of claiming "already installed".
    local has_config=false
    if get_runtime_config_file >/dev/null 2>&1; then
        has_config=true
    fi

    if [[ -f "${INSTALL_DIR}/VERSION" ]]; then
        INSTALLED_VERSION=$(cat "${INSTALL_DIR}/VERSION" | tr -d '[:space:]')
        if [[ "$has_config" == true ]]; then
            IS_UPGRADE=true
            info "Existing installation detected: v${INSTALLED_VERSION}"
        else
            HAS_PARTIAL_INSTALL=true
            warn "DotNetCloud binaries found but setup was never completed (no config.json)."
            warn "Re-running setup as a fresh install."
        fi
    elif [[ -f "${INSTALL_DIR}/dotnetcloud.dll" ]]; then
        # Binary exists but no VERSION file (pre-VERSION-file install)
        if [[ "$has_config" == true ]]; then
            INSTALLED_VERSION="unknown"
            IS_UPGRADE=true
            warn "Existing installation detected (version unknown — no VERSION file)."
        else
            HAS_PARTIAL_INSTALL=true
            warn "DotNetCloud binaries found but setup was never completed (no config.json)."
            warn "Re-running setup as a fresh install."
        fi
    fi
}

# --- Check if upgrade is needed ---
check_version_skip() {
    if [[ "$IS_UPGRADE" == true ]] && [[ "$INSTALLED_VERSION" != "unknown" ]]; then
        set +e
        version_compare "$INSTALLED_VERSION" "$LATEST_VERSION"
        local result=$?
        set -e

        if [[ $result -eq 0 ]]; then
            ok "Already running v${LATEST_VERSION}. Nothing to do."
            exit 0
        elif [[ $result -eq 1 ]]; then
            warn "Installed version (v${INSTALLED_VERSION}) is NEWER than latest release (v${LATEST_VERSION})."
            warn "This would be a downgrade. If intentional, uninstall first:"
            echo "  sudo systemctl stop dotnetcloud"
            echo "  sudo rm -rf ${INSTALL_DIR}"
            echo "  # Then re-run this script"
            exit 1
        fi

        info "Upgrading: v${INSTALLED_VERSION} → v${LATEST_VERSION}"
    fi
}

# --- Stop running service before upgrade ---
stop_existing_service() {
    if [[ "$IS_UPGRADE" != true ]]; then
        return
    fi

    if systemctl is-active --quiet dotnetcloud.service 2>/dev/null; then
        info "Stopping DotNetCloud service..."
        $SUDO systemctl stop dotnetcloud.service
        ok "Service stopped."
    else
        info "Service is not running."
    fi
}

# --- Detect latest release version ---
get_latest_version() {
    info "Checking latest DotNetCloud release..."

    local HTTP_CODE
    local RESPONSE
    RESPONSE=$(curl -sL -w "\n%{http_code}" "https://api.github.com/repos/${REPO}/releases/latest" 2>/dev/null) || true
    HTTP_CODE=$(echo "$RESPONSE" | tail -n1)
    RESPONSE=$(echo "$RESPONSE" | sed '$d')

    if [[ "$HTTP_CODE" == "404" ]]; then
        echo ""
        error "No releases have been published yet."
        error "DotNetCloud is still in early development and has no downloadable release packages."
        echo ""
        info "To install from source instead, run:"
        echo ""
        echo "  git clone https://github.com/${REPO}.git"
        echo "  cd DotNetCloud"
        echo "  dotnet publish src/Core/DotNetCloud.Core.Server/DotNetCloud.Core.Server.csproj \\"
        echo "    --configuration Release --runtime linux-x64 --self-contained true \\"
        echo "    --output /opt/dotnetcloud/server"
        echo ""
        info "See the full guide: https://github.com/${REPO}/blob/main/docs/admin/server/INSTALLATION.md"
        echo ""
        exit 1
    fi

    LATEST_VERSION=$(echo "$RESPONSE" \
        | grep '"tag_name"' \
        | sed -E 's/.*"tag_name":\s*"v?([^"]+)".*/\1/')

    if [[ -z "${LATEST_VERSION:-}" ]]; then
        fatal "Could not determine latest version. Check https://github.com/${REPO}/releases"
    fi

    ok "Latest version: ${LATEST_VERSION}"
}

# --- Download and install ---
install_dotnetcloud() {
    local ARCHIVE_NAME="dotnetcloud-${LATEST_VERSION}-linux-x64.tar.gz"
    local ARCHIVE_URL="https://github.com/${REPO}/releases/download/v${LATEST_VERSION}/${ARCHIVE_NAME}"
    local CHECKSUM_URL="${ARCHIVE_URL}.sha256"
    # A predictable /tmp name lets a local user pre-create a symlink that curl follows as root.
    TEMP_INSTALL_DIR="$(mktemp -d "${TMPDIR:-/tmp}/dotnetcloud-install.XXXXXXXX")" \
        || fatal "Could not create a temporary download directory."
    local TEMP_FILE="${TEMP_INSTALL_DIR}/${ARCHIVE_NAME}"
    local TEMP_CHECKSUM="${TEMP_INSTALL_DIR}/${ARCHIVE_NAME}.sha256"

    info "Downloading DotNetCloud v${LATEST_VERSION}..."
    curl -fSL --retry 3 --retry-delay 5 "$ARCHIVE_URL" -o "$TEMP_FILE" \
        || fatal "Download failed after 3 attempts. Check your network connection and try again."

    info "Verifying checksum..."
    curl -fSL "$CHECKSUM_URL" -o "$TEMP_CHECKSUM" 2>/dev/null \
        || fatal "Checksum could not be downloaded; refusing to install an unverified release."
    (cd "$TEMP_INSTALL_DIR" && sha256sum --check "$TEMP_CHECKSUM") \
        || fatal "Checksum verification failed! The download may be corrupted."
    ok "Checksum verified."

    info "Creating service user..."
    if ! id "$SERVICE_USER" &>/dev/null; then
        # --user-group explicitly creates a matching group (not all distros do
        # this by default for --system users — depends on USERGROUPS_ENAB in
        # login.defs). Without it, chown with :dotnetcloud fails on some systems.
        $SUDO useradd --system --user-group --shell /usr/sbin/nologin --home-dir "$DATA_DIR" "$SERVICE_USER"
    fi

    # Ensure the group exists even if the user was created by a previous run
    # that didn't use --user-group (upgrade from older installer version).
    if ! getent group "$SERVICE_GROUP" &>/dev/null; then
        $SUDO groupadd --system "$SERVICE_GROUP"
        $SUDO usermod -g "$SERVICE_GROUP" "$SERVICE_USER"
    fi

    info "Creating directory structure..."
    $SUDO mkdir -p "$INSTALL_DIR" "$CONFIG_DIR" "$DATA_DIR" "$LOG_DIR" "$RUN_DIR"
    $SUDO mkdir -p "${DATA_DIR}/files"
    $SUDO mkdir -p "${DATA_DIR}/storage/chat-uploads" "${DATA_DIR}/storage/.video-posters" "${DATA_DIR}/storage/.video-screenshots" "${DATA_DIR}/storage/.media-cache/images"

    # On upgrade (or after an interrupted first install): remove old binaries to
    # prevent stale files.
    if [[ "$IS_UPGRADE" == true || "$HAS_PARTIAL_INSTALL" == true ]]; then
        if [[ "$IS_UPGRADE" == true ]]; then
            info "Removing old binaries (config and data are preserved)..."
        else
            info "Removing incomplete-install binaries (setup never completed)..."
        fi
        # Remove old binary directories but preserve VERSION for rollback reference
        $SUDO rm -rf "${INSTALL_DIR}/server" "${INSTALL_DIR}/modules"
        # Remove old top-level binaries (CLI, DLLs, etc.) but not directories we just cleaned
        $SUDO find "$INSTALL_DIR" -maxdepth 1 -type f -delete
    fi

    info "Extracting to ${INSTALL_DIR}..."
    $SUDO tar -xzf "$TEMP_FILE" -C "$INSTALL_DIR" --strip-components=1 \
        || fatal "Extraction failed. The archive may be corrupted — try running the installer again."

    rm -rf "$TEMP_INSTALL_DIR"
    TEMP_INSTALL_DIR=""

    # Ensure the packaged development fallback certificate is in the server runtime path.
    # Some existing configs still reference certs/dotnetcloud-localhost.pfx (relative to
    # ${INSTALL_DIR}/server), while release packaging stores this cert under publish/certs.
    # Copy it into server/certs so upgrades cannot crash-loop on missing cert files.
    if [[ -f "${INSTALL_DIR}/publish/certs/dotnetcloud-localhost.pfx" ]]; then
        $SUDO mkdir -p "${INSTALL_DIR}/server/certs"
        $SUDO install -m 640 -o root -g "${SERVICE_GROUP}" \
            "${INSTALL_DIR}/publish/certs/dotnetcloud-localhost.pfx" \
            "${INSTALL_DIR}/server/certs/dotnetcloud-localhost.pfx"
    fi

    # Pre-create the server log directory. Serilog writes logs/ relative to the
    # server working directory, and the hardened unit mounts /opt read-only
    # except the paths listed in ReadWritePaths.
    $SUDO mkdir -p "${INSTALL_DIR}/server/logs"

    # Ensure module discovery path matches runtime expectations.
    # Core server discovers modules from ${INSTALL_DIR}/server/modules, while
    # release archives place module payloads under ${INSTALL_DIR}/modules.
    # Create a symlink so module APIs (files/chat/etc.) are available immediately
    # after setup without extra manual steps.
    if [[ -d "${INSTALL_DIR}/modules" ]]; then
        if [[ -d "${INSTALL_DIR}/server/modules" && ! -L "${INSTALL_DIR}/server/modules" ]]; then
            $SUDO rm -rf "${INSTALL_DIR}/server/modules"
        fi
        if [[ ! -e "${INSTALL_DIR}/server/modules" ]]; then
            $SUDO ln -s "${INSTALL_DIR}/modules" "${INSTALL_DIR}/server/modules"
        fi
    fi

    # Verify critical files were extracted
    if [[ ! -f "${INSTALL_DIR}/dotnetcloud.dll" ]]; then
        fatal "Extraction succeeded but CLI DLL (${INSTALL_DIR}/dotnetcloud.dll) is missing. The release archive may be corrupted or have an unexpected layout."
    fi

    if [[ ! -f "${INSTALL_DIR}/server/DotNetCloud.Core.Server" ]]; then
        fatal "Extraction succeeded but server binary is missing (${INSTALL_DIR}/server/DotNetCloud.Core.Server). The release archive may be corrupted or have an unexpected layout."
    fi

    # Default user content template. This lives in the DATA directory (never under /opt) and is
    # seeded exactly once: the marker file means "administrator-owned". Upgrades replace the
    # packaged ${INSTALL_DIR}/seed copy but must never touch the data-directory template.
    local template_root="${DATA_DIR}/default-user-content"
    local seed_root="${INSTALL_DIR}/seed/default-user-content"
    $SUDO mkdir -p "${template_root}"
    if [[ ! -f "${template_root}/.dotnetcloud-template" ]]; then
        if [[ -z "$(ls -A "${template_root}" 2>/dev/null)" ]]; then
            info "Seeding default user content template..."
            if [[ -d "$seed_root" ]]; then
                $SUDO cp -r "${seed_root}/." "${template_root}/"
            fi
            for d in Documents Photos Music Templates Videos; do
                $SUDO mkdir -p "${template_root}/${d}"
            done
        fi
        printf 'schema=1\nseeded=%s\n' "$(date -u +%FT%TZ)" | $SUDO tee "${template_root}/.dotnetcloud-template" >/dev/null
    else
        info "Default user content template preserved (no changes)."
    fi

    # The CLI publish output includes a dependency copy of the server apphost
    # at the install root. Remove it so `dotnetcloud start` resolves the real
    # server under server/ — not this stray copy, whose content root is
    # read-only under systemd and crashes on startup.
    $SUDO rm -f "${INSTALL_DIR}/DotNetCloud.Core.Server" "${INSTALL_DIR}/DotNetCloud.Core.Server.exe"

    info "Setting permissions..."
    # Only chown RUN_DIR if it already exists (it's a tmpfs created at runtime)
    local chown_targets="$DATA_DIR $LOG_DIR $CONFIG_DIR"
    if [[ -d "$RUN_DIR" ]]; then
        chown_targets="$chown_targets $RUN_DIR"
    fi
    $SUDO chown -R "${SERVICE_USER}:${SERVICE_GROUP}" $chown_targets
    $SUDO chown -R "${SERVICE_USER}:${SERVICE_GROUP}" "$INSTALL_DIR"
    $SUDO chmod 755 "$INSTALL_DIR"

    # Hidden module-install roots: a hardened service stages admin-UI installs under
    # modules/.staging and retains rollback copies under modules/.previous, so both must
    # be writable by the service account (root-run CLI installs otherwise own them).
    $SUDO mkdir -p "${INSTALL_DIR}/modules/.staging" "${INSTALL_DIR}/modules/.previous" || true
    $SUDO chown -R "${SERVICE_USER}:${SERVICE_GROUP}" \
        "${INSTALL_DIR}/modules/.staging" "${INSTALL_DIR}/modules/.previous" || true

    # Ensure server binary is executable (permissions may be lost if archive
    # was built on Windows or transferred through a non-Unix-aware tool)
    if [[ -f "${INSTALL_DIR}/server/DotNetCloud.Core.Server" ]]; then
        $SUDO chmod 755 "${INSTALL_DIR}/server/DotNetCloud.Core.Server"
    fi

    # Ensure module host binaries are executable in packaged module directories
    if [[ -d "${INSTALL_DIR}/modules" ]]; then
        $SUDO find "${INSTALL_DIR}/modules" -maxdepth 2 -type f -name 'dotnetcloud.*' \
            ! -name '*.dll' ! -name '*.json' ! -name '*.xml' ! -name '*.pdb' \
            -exec chmod 755 {} +
    fi

    # Symlink CLI to PATH
    # Create a wrapper script so 'dotnetcloud' works from anywhere
    # using the system .NET runtime (framework-dependent deployment).
    $SUDO tee /usr/local/bin/dotnetcloud > /dev/null <<'DCNWRAPPER'
#!/usr/bin/env bash
exec /usr/bin/dotnet /opt/dotnetcloud/dotnetcloud.dll "$@"
DCNWRAPPER
    $SUDO chmod 755 /usr/local/bin/dotnetcloud

    rm -f "$TEMP_FILE"

    ok "DotNetCloud v${LATEST_VERSION} installed to ${INSTALL_DIR}"
}

# --- Create systemd service ---
install_service() {
    info "Installing systemd service..."

    # Always hardened. 'dotnetcloud setup' runs as root directly (not via systemd),
    # so NoNewPrivileges/ProtectSystem don't block the setup wizard. The hardening
    # only takes effect when the service STARTS, which happens after setup completes.
    $SUDO tee /etc/systemd/system/dotnetcloud.service > /dev/null <<EOF
[Unit]
Description=DotNetCloud Core Server
Documentation=https://github.com/LLabmik/DotNetCloud
After=network.target postgresql.service mssql-server.service
Requires=network.target

[Service]
Type=forking
PIDFile=${RUN_DIR}/dotnetcloud.pid
GuessMainPID=no
User=${SERVICE_USER}
Group=${SERVICE_GROUP}
RuntimeDirectory=dotnetcloud
Delegate=yes
WorkingDirectory=${INSTALL_DIR}/server
ExecStart=${INSTALL_DIR}/dotnetcloud start
Restart=always
RestartSec=10
TimeoutStartSec=60
TimeoutStopSec=30

# Security hardening
NoNewPrivileges=true
ProtectSystem=strict
ProtectHome=true
ReadWritePaths=${DATA_DIR} ${LOG_DIR} ${RUN_DIR} ${CONFIG_DIR} ${INSTALL_DIR}/server/logs ${INSTALL_DIR}/modules
PrivateTmp=true

# Environment
Environment=DOTNET_ENVIRONMENT=Production
Environment=DOTNET_ROOT=/usr/lib/dotnet
Environment=DOTNETCLOUD_CONFIG_DIR=${CONFIG_DIR}
Environment=DOTNETCLOUD_DATA_DIR=${DATA_DIR}
Environment=DOTNETCLOUD_LOG_DIR=${LOG_DIR}
EnvironmentFile=-${CONFIG_DIR}/env

[Install]
WantedBy=multi-user.target
EOF

    $SUDO systemctl daemon-reload

    # Only enable auto-start if this is an upgrade (config already exists).
    # Fresh installs must run 'dotnetcloud setup' first.
    if [[ "$IS_UPGRADE" == true ]]; then
        $SUDO systemctl enable dotnetcloud.service
    fi

    ok "Systemd service installed."
}

# --- Plain-language failure block when migrations fail during upgrade ---
print_upgrade_migration_failure() {
    local MIGRATE_LOG="$1"

    echo ""
    echo "════════════════════════════════════════════════════════════════"
    echo "  DotNetCloud was updated, but the database upgrade did not finish."
    echo "════════════════════════════════════════════════════════════════"
    echo ""
    echo "What happened:"
    echo "  • The new DotNetCloud program files were copied onto this machine."
    echo "  • The step that updates the database to match them did not complete."
    echo "  • DotNetCloud was left STOPPED so it won't start with a half-updated database."
    echo ""
    echo "Good news:"
    echo "  • No data was lost or deleted. Your existing data is exactly as it was before."
    echo ""
    echo "The database error was (last lines from ${MIGRATE_LOG}):"
    $SUDO tail -n 15 "$MIGRATE_LOG" 2>/dev/null | sed 's/^/    /' || true
    echo ""
    echo "Common causes and fixes:"
    echo "  • The database is not running"
    echo "      Start it:  sudo systemctl start postgresql   (or mssql-server for SQL Server)"
    echo "  • The database connection details are wrong"
    echo "      Fix them:  sudo dotnetcloud setup"
    echo "  • The database user does not have permission"
    echo "      See the 'Database Permissions Notice' shown during setup"
    echo "  • The disk is full"
    echo "      Check:     df -h"
    echo ""
    echo "To try again:"
    echo "  1. Fix the cause above."
    echo "  2. Run:  sudo dotnetcloud migrate"
    echo "     (repeat until it finishes without errors)"
    echo "  3. Then: sudo systemctl start dotnetcloud"
    echo ""
    echo "  If you're stuck, open an issue:"
    echo "      https://github.com/${REPO}/issues"
    echo "════════════════════════════════════════════════════════════════"
}

# --- Post-upgrade: migrate database and restart ---
post_upgrade() {
    if [[ "$IS_UPGRADE" != true ]]; then
        return
    fi

    info "Running database migrations..."
    local MIGRATE_LOG="${LOG_DIR}/install-migrate.log"
    $SUDO mkdir -p "${LOG_DIR}" 2>/dev/null || true

    # Run as root (via sudo when this script is not already root). Capture the
    # full output to a log and echo it to the terminal — never suppress stderr,
    # so a failed migration is visible instead of surfacing later as a startup
    # crash-loop.
    if $SUDO /usr/bin/dotnet "${INSTALL_DIR}/dotnetcloud.dll" migrate 2>&1 | $SUDO tee "$MIGRATE_LOG"; then
        ok "Database migrations complete."
    else
        print_upgrade_migration_failure "$MIGRATE_LOG"
        exit 1
    fi

    info "Starting DotNetCloud service..."
    $SUDO systemctl start dotnetcloud.service

    # Wait for the service to become healthy before declaring success
    info "Waiting for service to become healthy..."
    local HEALTHY=false
    if wait_for_local_health 15; then
        HEALTHY=true
    fi

    if [[ "$HEALTHY" == true ]]; then
        ok "Service is healthy."
    elif systemctl is-active --quiet dotnetcloud.service 2>/dev/null; then
        ok "Service started (health check not yet responding — may still be running migrations)."
    else
        warn "Service may have failed to start. Check with:"
        echo "  sudo systemctl status dotnetcloud"
        echo "  sudo journalctl -u dotnetcloud -f"
        show_recent_service_logs
    fi
}

# --- Upgrade config migration: normalize legacy relative TLS cert paths ---
migrate_legacy_tls_certificate_path() {
    local config_file="${CONFIG_DIR}/config.json"
    if [[ ! -f "$config_file" ]]; then
        return
    fi

    local tls_path
    tls_path=$(grep -oP '"(?:tlsCertificatePath|TlsCertificatePath)"\s*:\s*"\K[^"]+' "$config_file" 2>/dev/null | head -n1 || true)
    if [[ -z "$tls_path" ]]; then
        return
    fi

    # Already absolute; nothing to do.
    if [[ "$tls_path" = /* ]]; then
        return
    fi

    local self_signed_enabled
    self_signed_enabled=$(grep -oP '"(?:useSelfSignedTls|UseSelfSignedTls)"\s*:\s*\K(true|false)' "$config_file" 2>/dev/null | head -n1 || true)

    local preferred_selfsigned="${CONFIG_DIR}/certs/dotnetcloud-selfsigned.pfx"
    local resolved_path=""

    # Prefer persisted setup-generated self-signed cert for self-signed installs.
    if [[ "$self_signed_enabled" == "true" && -f "$preferred_selfsigned" ]]; then
        resolved_path="$preferred_selfsigned"
    # Otherwise resolve relative path against server working directory.
    elif [[ -f "${INSTALL_DIR}/server/${tls_path}" ]]; then
        resolved_path="${INSTALL_DIR}/server/${tls_path}"
    fi

    if [[ -z "$resolved_path" ]]; then
        warn "Legacy relative tlsCertificatePath '${tls_path}' detected in ${config_file}, but no resolvable file was found."
        warn "Run 'sudo dotnetcloud setup' to regenerate or reconfigure TLS certificate paths."
        return
    fi

    local escaped_old
    local escaped_new
    escaped_old=$(printf '%s' "$tls_path" | sed 's/[.[\*^$()+?{|]/\\&/g; s#/#\\/#g')
    escaped_new=$(printf '%s' "$resolved_path" | sed 's/[&/]/\\&/g')

    if $SUDO sed -E -i "s#(\"(?:tlsCertificatePath|TlsCertificatePath)\"\s*:\s*\")${escaped_old}(\")#\1${escaped_new}\2#" "$config_file"; then
        ok "Migrated legacy TLS certificate path in ${config_file}: ${tls_path} -> ${resolved_path}"
    else
        warn "Failed to migrate legacy TLS certificate path in ${config_file}."
    fi
}

# --- Upgrade gate: run setup when config schema is outdated ---
maybe_run_setup_on_schema_upgrade() {
    local config_file="${CONFIG_DIR}/config.json"
    local setup_required_marker="${CONFIG_DIR}/.setup-required"

    if [[ ! -f "$config_file" ]]; then
        return
    fi

    local current_schema
    current_schema=$(grep -oP '"(?:configSchemaVersion|ConfigSchemaVersion)"\s*:\s*\K[0-9]+' "$config_file" 2>/dev/null | head -n1 || true)
    if [[ -z "$current_schema" ]]; then
        current_schema=0
    fi

    if (( current_schema >= REQUIRED_CONFIG_SCHEMA_VERSION )); then
        rm -f "$setup_required_marker" 2>/dev/null || true
        return
    fi

    warn "Configuration schema update detected: ${current_schema} -> ${REQUIRED_CONFIG_SCHEMA_VERSION}"
    warn "Your existing settings are still in place, but this upgrade adds new options that should be reviewed once in the setup wizard."

    if [[ -t 0 ]]; then
        local response
        read -r -p "Run setup wizard now to review the new settings? [Y/n]: " response
        if [[ -z "$response" || "$response" =~ ^[Yy]$ ]]; then
            info "Running setup wizard..."
            if $SUDO /usr/bin/dotnet "${INSTALL_DIR}/dotnetcloud.dll" setup; then
                rm -f "$setup_required_marker" 2>/dev/null || true
            else
                warn "Setup wizard did not complete successfully."
                warn "Please run: sudo dotnetcloud setup"
                $SUDO touch "$setup_required_marker"
                $SUDO chown root:"${SERVICE_GROUP}" "$setup_required_marker" 2>/dev/null || true
                $SUDO chmod 640 "$setup_required_marker" 2>/dev/null || true
            fi
        else
            warn "Skipping setup wizard for now."
            warn "Run 'sudo dotnetcloud setup' later to review the new configuration options."
            $SUDO touch "$setup_required_marker"
            $SUDO chown root:"${SERVICE_GROUP}" "$setup_required_marker" 2>/dev/null || true
            $SUDO chmod 640 "$setup_required_marker" 2>/dev/null || true
        fi
    else
        warn "Non-interactive upgrade: the setup review step cannot be shown automatically."
        warn "Run 'sudo dotnetcloud setup' after the upgrade to review the new settings once."
        $SUDO touch "$setup_required_marker"
        $SUDO chown root:"${SERVICE_GROUP}" "$setup_required_marker" 2>/dev/null || true
        $SUDO chmod 640 "$setup_required_marker" 2>/dev/null || true
    fi
}

# --- Install or upgrade Collabora CODE via APT ---
install_collabora() {
    local KEYRING_PATH="/usr/share/keyrings/collaboraonline-release-keyring.gpg"
    local SOURCES_PATH="/etc/apt/sources.list.d/collaboraonline.sources"

    # Ensure the Collabora APT repository is configured
    if [[ ! -f "$SOURCES_PATH" ]]; then
        info "Importing Collabora signing key..."
        curl -fsSL "https://keyserver.ubuntu.com/pks/lookup?op=get&search=0xD8915E456E7C440E" \
            | $SUDO gpg --dearmor -o "$KEYRING_PATH" 2>/dev/null \
            || { error "Failed to import Collabora signing key."; return 1; }

        $SUDO tee "$SOURCES_PATH" > /dev/null <<COLEOF
Types: deb
URIs: https://www.collaboraoffice.com/repos/CollaboraOnline/CODE-deb
Suites: ./
Signed-By: ${KEYRING_PATH}
COLEOF
        info "Collabora APT repository added."
    fi

    # apt-get install is idempotent: installs if missing, upgrades if newer available, no-op if current
    info "Checking Collabora CODE packages (install/upgrade as needed)..."
    $SUDO apt-get update -qq -o Dir::Etc::sourcelist="$SOURCES_PATH" -o Dir::Etc::sourceparts="-" 2>/dev/null \
        || $SUDO apt-get update -qq

    local BEFORE_VERSION=""
    if dpkg -s coolwsd &>/dev/null; then
        BEFORE_VERSION=$(dpkg-query -W -f='${Version}' coolwsd 2>/dev/null || true)
    fi

    $SUDO apt-get install -y -qq coolwsd code-brand \
        || { error "Failed to install Collabora CODE packages."; return 1; }

    local AFTER_VERSION
    AFTER_VERSION=$(dpkg-query -W -f='${Version}' coolwsd 2>/dev/null || true)

    if [[ -z "$BEFORE_VERSION" ]]; then
        ok "Collabora CODE v${AFTER_VERSION} installed."
    elif [[ "$BEFORE_VERSION" == "$AFTER_VERSION" ]]; then
        ok "Collabora CODE v${AFTER_VERSION} is already the latest version."
    else
        ok "Collabora CODE upgraded: v${BEFORE_VERSION} → v${AFTER_VERSION}"
    fi

    # Keep coolwsd managed by systemd so it auto-starts after host reboots.
    $SUDO systemctl enable coolwsd 2>/dev/null || true
    $SUDO systemctl start coolwsd 2>/dev/null || true
}

# --- Derive DotNetCloud public origin from persisted setup config ---
resolve_public_origin_from_config() {
    local config_file="$1"

    # Prefer authoritative runtime env override when available.
    # This captures single-origin deployments where public HTTPS differs from
    # internal setup-wizard HTTP/HTTPS port defaults.
    local env_file=""
    if [[ -f "${CONFIG_DIR}/env" ]]; then
        env_file="${CONFIG_DIR}/env"
    elif [[ -f "${CONFIG_DIR}/dotnetcloud.env" ]]; then
        env_file="${CONFIG_DIR}/dotnetcloud.env"
    fi

    if [[ -n "$env_file" ]]; then
        local collabora_server_url
        collabora_server_url=$(grep -oP '^Files__Collabora__ServerUrl=\K.*' "$env_file" 2>/dev/null | head -n1 || true)
        if [[ -n "$collabora_server_url" ]] && [[ "$collabora_server_url" =~ ^https?:// ]]; then
            echo "$collabora_server_url" | sed -E 's#^((https?)://[^/]+).*$#\1#'
            return 0
        fi
    fi

    local enable_https
    enable_https=$(grep -oP '"(?:enableHttps|EnableHttps)"\s*:\s*\K(true|false)' "$config_file" 2>/dev/null | head -n1 || true)
    if [[ -z "$enable_https" ]]; then
        enable_https="true"
    fi

    local https_port
    https_port=$(grep -oP '"(?:httpsPort|HttpsPort)"\s*:\s*\K[0-9]+' "$config_file" 2>/dev/null | head -n1 || true)
    if [[ -z "$https_port" ]]; then
        https_port="5443"
    fi

    local http_port
    http_port=$(grep -oP '"(?:httpPort|HttpPort)"\s*:\s*\K[0-9]+' "$config_file" 2>/dev/null | head -n1 || true)
    if [[ -z "$http_port" ]]; then
        http_port="5080"
    fi

    local host letsencrypt_host=""
    # Prefer selfSignedTlsHost (matches the CLI's hostname resolution order),
    # then letsEncryptDomain, then system hostname.
    host=$(grep -oP '"(?:selfSignedTlsHost|SelfSignedTlsHost)"\s*:\s*"\K[^"]+' "$config_file" 2>/dev/null | head -n1 || true)
    if [[ -z "$host" ]]; then
        letsencrypt_host=$(grep -oP '"(?:letsEncryptDomain|LetsEncryptDomain)"\s*:\s*"\K[^"]+' "$config_file" 2>/dev/null | head -n1 || true)
        host="$letsencrypt_host"
    fi
    if [[ -z "$host" ]]; then
        host=$(hostname -f 2>/dev/null || true)
    fi
    if [[ -z "$host" ]]; then
        host=$(hostname 2>/dev/null || true)
    fi
    if [[ -z "$host" ]]; then
        return 1
    fi

    local scheme
    local port
    if [[ "$enable_https" == "true" ]]; then
        scheme="https"
        port="$https_port"
    else
        scheme="http"
        port="$http_port"
    fi

    # When a public Let's Encrypt domain is configured the server sits behind a
    # reverse proxy / NAT that terminates the standard HTTPS port (443). The public
    # origin must NOT include the internal Kestrel port (:5443) — otherwise the
    # Collabora editor iframe points at an unreachable host:port (blank frame).
    # Mirrors the CLI publicOrigin logic in ServiceCommands.cs.
    if [[ -n "$letsencrypt_host" ]]; then
        echo "${scheme}://${letsencrypt_host}"
        return 0
    fi

    if [[ "$scheme" == "https" && "$port" == "443" ]] || [[ "$scheme" == "http" && "$port" == "80" ]]; then
        echo "${scheme}://${host}"
    else
        echo "${scheme}://${host}:${port}"
    fi
}

# --- Prompt for Collabora deployment topology + hostnames (BuiltIn mode only) ---
# Generic for any server/domain: asks how DotNetCloud is exposed (standard-port
# reverse proxy/NAT vs direct custom-port access) and which hostnames to authorize.
# Non-interactive installs fall back to the config-derived public origin.
ask_collabora_deployment() {
    local default_origin="$1"
    local public_origin="${default_origin}"
    local internal_host=""

    # Mirror ask_setup_mode: interactive when stdin is a terminal or a tty exists.
    local interactive=false
    if [[ -t 0 ]]; then
        interactive=true
    elif { exec 3</dev/tty; } 2>/dev/null; then
        interactive=true
        exec 3<&-
    fi

    if [[ "$interactive" != true ]]; then
        info "Non-interactive: using configured public origin '${default_origin}' for Collabora."
        COLLABORA_PUBLIC_ORIGIN="${public_origin}"
        COLLABORA_INTERNAL_HOST=""
        return 0
    fi

    echo ""
    echo -e "${BLUE}Collabora document-editing setup${NC}"
    echo "Users open documents in a browser through Collabora. DotNetCloud must be"
    echo "reachable over HTTPS, and the hostname(s) used must be allowed."
    echo ""
    read -r -p "Public URL/domain users type to reach this server (e.g., https://cloud.example.com) [${default_origin}]: " answer < /dev/tty
    if [[ -n "$answer" ]]; then
        # Normalize: keep scheme://host[:port], strip any path.
        public_origin=$(echo "$answer" | sed -E 's#^((https?)://[^/]+).*$#\1#')
    fi
    echo ""
    echo "Optional: an internal/LAN hostname for this server can also be allowed to"
    echo "open documents (e.g., cloud.lan). Blank to skip."
    read -r -p "  Internal hostname: " internal_host < /dev/tty
    internal_host=$(echo "$internal_host" | sed -E 's#^[a-zA-Z]+://##; s#/.*$##; s#:.*$##')
    echo ""

    COLLABORA_PUBLIC_ORIGIN="${public_origin}"
    COLLABORA_INTERNAL_HOST="${internal_host}"
}

# --- Ensure coolwsd allows DotNetCloud public single-origin WOPI host ---
configure_collabora_wopi_alias_groups() {
    local public_origin="$1"
    local internal_host="${2:-}"
    local coolwsd_config="/etc/coolwsd/coolwsd.xml"

    if [[ -z "$public_origin" ]]; then
        warn "Public origin is empty; skipping coolwsd WOPI alias_groups configuration."
        return
    fi

    if [[ ! -f "$coolwsd_config" ]]; then
        warn "${coolwsd_config} not found; skipping coolwsd WOPI alias_groups configuration."
        return
    fi

    local scheme host_with_port host_only port_only
    scheme=$(echo "$public_origin" | sed -E 's#^([a-zA-Z]+)://.*#\1#')
    host_with_port=$(echo "$public_origin" | sed -E 's#^[a-zA-Z]+://##; s#/.*$##')
    host_only=$(echo "$host_with_port" | sed -E 's#:[0-9]+$##')
    port_only=$(echo "$host_with_port" | grep -oP ':\K[0-9]+$' || echo "443")

    # The WOPI host/alias values are regexes matched by Collabora against the full
    # "scheme://host:port" of the WOPISrc URL (the default port, e.g. :443, is included).
    # Escape regex metacharacters (dots) and include the port so the configured origin
    # actually matches. A bare "https://cloud.example.net" (no port) does NOT match the
    # "https://cloud.example.net:443" string Collabora compares against, which silently
    # rejects every document load (blank editor frame).
    local host_regex escaped_host
    # Hostnames only contain dots (plus alphanumerics/hyphens), so escaping the
    # dots is sufficient to turn the host into a regex-safe pattern.
    escaped_host=$(echo "$host_only" | sed 's#\.#\\.#g')
    host_regex="${scheme}://${escaped_host}:${port_only}"

    # Optional internal/LAN hostname — Collabora parses each host as a URI and
    # matches the hostname, so use the same scheme://host:port form.
    local internal_regex="" internal_escaped=""
    if [[ -n "$internal_host" ]]; then
        internal_escaped=$(echo "$internal_host" | sed 's#\.#\\.#g')
        internal_regex="${scheme}://${internal_escaped}:${port_only}"
        info "Also allowing internal hostname: ${internal_host}"
    fi

    local tmp_without_managed
    tmp_without_managed=$(mktemp)
    local tmp_rewritten
    tmp_rewritten=$(mktemp)
    local managed_block
    managed_block=$(mktemp)

    # Remove any prior DotNetCloud-managed block to keep this idempotent.
    awk '
        /<!--[[:space:]]*dotnetcloud-managed-start[[:space:]]*-->/ { skip=1; next }
        /<!--[[:space:]]*dotnetcloud-managed-end[[:space:]]*-->/ { skip=0; next }
        skip == 0 { print }
    ' "$coolwsd_config" > "$tmp_without_managed"

    # Ensure alias_groups mode is groups so explicit host aliases are honored.
    sed -E 's#(<alias_groups[^>]*mode=")([^"]+)("[^>]*>)#\1groups\3#' "$tmp_without_managed" > "$tmp_rewritten"

    cat > "$managed_block" <<EOF
        <!-- dotnetcloud-managed-start -->
        <group>
            <host desc="DotNetCloud single-origin public host" allow="true">${host_regex}</host>
            <alias>${host_regex}</alias>
            <alias>${scheme}://${escaped_host}</alias>
            <alias>http://${escaped_host}:80</alias>
            <alias>http://${escaped_host}</alias>
            <alias>https://localhost:${port_only}</alias>
            <alias>https://127.0.0.1:${port_only}</alias>
            <alias>http://localhost:5080</alias>
            <alias>http://127.0.0.1:5080</alias>
        </group>
EOF
    if [[ -n "$internal_regex" ]]; then
        cat >> "$managed_block" <<EOF
        <group>
            <host desc="DotNetCloud internal LAN host" allow="true">${internal_regex}</host>
            <alias>${internal_regex}</alias>
            <alias>${scheme}://${internal_escaped}</alias>
        </group>
EOF
    fi
    cat >> "$managed_block" <<EOF
        <!-- dotnetcloud-managed-end -->
EOF

    local tmp_final
    tmp_final=$(mktemp)

    if ! awk -v blockfile="$managed_block" '
        /<\/alias_groups>/ && !done {
            while ((getline line < blockfile) > 0) {
                print line
            }
            close(blockfile)
            done=1
        }
        { print }
        END {
            if (!done) {
                exit 2
            }
        }
    ' "$tmp_rewritten" > "$tmp_final"; then
        warn "Could not locate </alias_groups> in ${coolwsd_config}; leaving existing file unchanged."
        rm -f "$tmp_without_managed" "$tmp_rewritten" "$managed_block" "$tmp_final"
        return
    fi

    $SUDO cp "$coolwsd_config" "${coolwsd_config}.dotnetcloud.bak"
    $SUDO cp "$tmp_final" "$coolwsd_config"

    rm -f "$tmp_without_managed" "$tmp_rewritten" "$managed_block" "$tmp_final"

    local cool_group="cool"
    if ! getent group "$cool_group" >/dev/null 2>&1; then
        warn "Group 'cool' not found; using root:root ownership for ${coolwsd_config}."
        $SUDO chown root:root "$coolwsd_config"
        $SUDO chmod 644 "$coolwsd_config"
    else
        $SUDO chown root:"$cool_group" "$coolwsd_config"
        $SUDO chmod 640 "$coolwsd_config"
    fi

    ok "Updated ${coolwsd_config} with DotNetCloud-managed WOPI alias group for ${public_origin}."
}

# --- Restart + verify Collabora service after config changes ---
validate_collabora_runtime() {
    info "Restarting Collabora CODE service..."
    $SUDO systemctl enable coolwsd >/dev/null 2>&1 || true
    if ! $SUDO systemctl restart coolwsd; then
        warn "Failed to restart coolwsd. Check: sudo systemctl status coolwsd"
        return
    fi

    local retries=0
    while [[ $retries -lt 10 ]]; do
        if $SUDO systemctl is-active --quiet coolwsd 2>/dev/null; then
            break
        fi
        sleep 1
        retries=$((retries + 1))
    done

    if ! $SUDO systemctl is-active --quiet coolwsd 2>/dev/null; then
        warn "coolwsd is not active after restart. Check: sudo journalctl -u coolwsd -n 80 --no-pager"
        return
    fi

    if curl -ksf --max-time 5 https://localhost:9980/hosting/discovery >/dev/null 2>&1; then
        ok "Collabora CODE is running and responding on https://localhost:9980/hosting/discovery"
    else
        warn "coolwsd is active but /hosting/discovery probe failed. Verify TLS/certificate settings in /etc/coolwsd/coolwsd.xml."
    fi
}

# --- Check config for Collabora and install/upgrade if requested ---
# --- Pre-generate WOPI token signing key in config.json ---
# The CLI auto-generates at startup, but cannot persist it when config.json
# is owned by root. Pre-generating here (as root) avoids that race condition.
ensure_wopi_token_signing_key() {
    local config_file="$1"

    if [[ ! -f "$config_file" ]]; then
        return
    fi

    # Check if a key already exists in config.
    local existing_key
    existing_key=$(grep -oP '"(?:wopiTokenSigningKey|WopiTokenSigningKey)"\s*:\s*"\K[^"]+' "$config_file" 2>/dev/null | head -n1 || true)
    if [[ -n "$existing_key" ]]; then
        return
    fi

    # Generate a 32-byte random key as base64.
    local signing_key
    signing_key=$(openssl rand -base64 32 2>/dev/null || head -c 32 /dev/urandom | base64 2>/dev/null || true)
    if [[ -z "$signing_key" ]]; then
        warn "Could not generate WOPI token signing key (no openssl or /dev/urandom)."
        return
    fi

    # Insert the key into config.json. Use python3 (virtually always present on
    # modern Linux) for safe JSON manipulation; fall back to sed if unavailable.
    local inserted=false
    if command -v python3 &>/dev/null; then
        if $SUDO python3 -c "
import json, sys
with open('$config_file', 'r') as f:
    cfg = json.load(f)
cfg['wopiTokenSigningKey'] = '$signing_key'
with open('$config_file', 'w') as f:
    json.dump(cfg, f, indent=2)
    f.write('\n')
" 2>/dev/null; then
            inserted=true
        fi
    fi

    if [[ "$inserted" != "true" ]]; then
        # Fallback: use sed to insert before the final closing brace.
        if $SUDO sed -i '$ s/}$/,\n  "wopiTokenSigningKey": "'"${signing_key}"'"\n}/' "$config_file" 2>/dev/null; then
            inserted=true
        fi
    fi

    if [[ "$inserted" == "true" ]]; then
        # Restore config file permissions for the service group.
        $SUDO chown root:${SERVICE_GROUP} "$config_file" 2>/dev/null || true
        $SUDO chmod 640 "$config_file" 2>/dev/null || true
        ok "Pre-generated WOPI token signing key in ${config_file}."
    else
        warn "Failed to write WOPI token signing key to ${config_file}."
        warn "The CLI will auto-generate one at startup, but it may not persist across restarts."
    fi
}

# --- Ensure coolwsd trusts DotNetCloud's self-signed TLS certificate ---
# --- Write Collabora environment variables consumed by the systemd unit ---
# The dotnetcloud.service unit references this file via EnvironmentFile=/etc/dotnetcloud/env.
# It is also written by 'dotnetcloud setup' (SetupCommand.cs) on every setup run.
write_collabora_env_file() {
    local config_file="$1"

    if [[ ! -f "$config_file" ]]; then
        return
    fi

    local public_origin
    public_origin=$(resolve_public_origin_from_config "$config_file" 2>/dev/null || true)
    if [[ -z "$public_origin" ]]; then
        warn "Could not resolve public origin; skipping Collabora env file."
        return
    fi

    local wopi_key
    wopi_key=$(grep -oP '"(?:wopiTokenSigningKey|WopiTokenSigningKey)"\s*:\s*"\K[^"]+' "$config_file" 2>/dev/null | head -n1 || true)

    # Read admin email and username from config.json
    local admin_email
    admin_email=$(grep -oP '"(?:adminEmail|AdminEmail)"\s*:\s*"\K[^"]+' "$config_file" 2>/dev/null | head -n1 || true)
    local admin_username
    admin_username=$(grep -oP '"(?:adminUsername|AdminUsername)"\s*:\s*"\K[^"]+' "$config_file" 2>/dev/null | head -n1 || true)

    # Preserve keys the installer does not manage (e.g. AdminMfaEnabled,
    # EnableProofKeyValidation, TmdbApiKey) so upgrades don't silently drop them.
    local preserved=""
    if [[ -f "${CONFIG_DIR}/env" ]]; then
        preserved=$(grep -E '^[A-Za-z][A-Za-z0-9_]*=' "${CONFIG_DIR}/env" 2>/dev/null \
            | grep -vE '^DotNetCloud__AdminEmail=|^DotNetCloud__AdminUsername=|^Files__Collabora__(Enabled|UseBuiltInCollabora|ServerUrl|DiscoveryUrl|ProxyUpstreamUrl|AllowInsecureTls|TokenSigningKey|WopiBaseUrl)=' \
            || true)
    fi

    {
        cat <<EOF
# DotNetCloud runtime environment (generated by installer)

# Admin credentials (used by AdminSeeder)
DotNetCloud__AdminEmail=${admin_email}
DotNetCloud__AdminUsername=${admin_username}

# Collabora Online
Files__Collabora__Enabled=true
Files__Collabora__UseBuiltInCollabora=false
Files__Collabora__ServerUrl=${public_origin}
Files__Collabora__DiscoveryUrl=https://localhost:5443
Files__Collabora__ProxyUpstreamUrl=https://localhost:9980
Files__Collabora__AllowInsecureTls=true
Files__Collabora__TokenSigningKey=${wopi_key}
Files__Collabora__WopiBaseUrl=${public_origin}
EOF
        if [[ -n "$preserved" ]]; then
            echo ""
            echo "# Preserved custom settings"
            echo "$preserved"
        fi
    } | $SUDO tee "${CONFIG_DIR}/env" > /dev/null

    $SUDO chown root:${SERVICE_GROUP} "${CONFIG_DIR}/env" 2>/dev/null || true
    $SUDO chmod 640 "${CONFIG_DIR}/env" 2>/dev/null || true
    ok "Collabora env file written to ${CONFIG_DIR}/env."
}

configure_coolwsd_ssl_verification() {
    local config_file="$1"
    local coolwsd_config="/etc/coolwsd/coolwsd.xml"

    if [[ ! -f "$coolwsd_config" ]]; then
        return
    fi

    # Only disable SSL verification for self-signed setups.
    local use_self_signed
    use_self_signed=$(grep -oP '"(?:useSelfSignedTls|UseSelfSignedTls)"\s*:\s*\K(true|false)' "$config_file" 2>/dev/null | head -n1 || true)

    if [[ "$use_self_signed" != "true" ]]; then
        return
    fi

    # Check current ssl_verification value in coolwsd's main ssl section.
    # The setting at xpath /config/ssl/ssl_verification controls outbound verification.
    if grep -q '<ssl_verification[^>]*>true</ssl_verification>' "$coolwsd_config" 2>/dev/null; then
        # Find the main ssl section's ssl_verification (not languagetool's).
        # The main one is inside <ssl desc="SSL settings"> block.
        $SUDO sed -i '/<ssl desc="SSL settings">/,/<\/ssl>/ s|<ssl_verification\([^>]*\)>true</ssl_verification>|<ssl_verification\1>false</ssl_verification>|' "$coolwsd_config"
        ok "Disabled coolwsd SSL verification for self-signed TLS environment."
    fi
}

# --- Let the DotNetCloud service account read Collabora's config for backups ---
# coolwsd.xml and the public certificates are root:cool 640. The hardened service account is NOT
# added to the 'cool' group, because that group also owns the TLS private key
# (/etc/coolwsd/key.pem) and the proof key. Instead grant a read-only ACL on exactly the files a
# backup needs: the config and the public certificate chain.
grant_coolwsd_backup_read_access() {
    local files=(
        "/etc/coolwsd/coolwsd.xml"
        "/etc/coolwsd/cert.pem"
        "/etc/coolwsd/ca-chain.cert.pem"
    )
    local existing=()
    local file
    for file in "${files[@]}"; do
        [[ -f "$file" ]] && existing+=("$file")
    done

    if [[ ${#existing[@]} -eq 0 ]]; then
        return 0
    fi

    if ! command -v setfacl >/dev/null 2>&1; then
        warn "setfacl not found; Admin UI backups will not include Collabora configuration."
        info "Install the 'acl' package (sudo apt-get install acl) and re-run the installer to enable it."
        return 0
    fi

    if $SUDO setfacl -m "u:${SERVICE_USER}:r" "${existing[@]}" 2>/dev/null; then
        ok "Granted ${SERVICE_USER} read access to Collabora config/certificates for backups."
    else
        warn "Could not grant ${SERVICE_USER} read access to Collabora configuration."
    fi
}

maybe_install_collabora() {
    local CONFIG_FILE="${CONFIG_DIR}/config.json"

    # Also check the user-level config path used by the CLI
    if [[ ! -f "$CONFIG_FILE" ]]; then
        CONFIG_FILE="/root/.config/dotnetcloud/config.json"
    fi

    if [[ ! -f "$CONFIG_FILE" ]]; then
        return
    fi

    # Read collaboraMode from config (simple grep — no jq dependency).
    # Setup wizard persists config using camelCase; keep legacy PascalCase support too.
    local MODE
    MODE=$(grep -oP '"(?:collaboraMode|CollaboraMode)"\s*:\s*"\K[^"]+' "$CONFIG_FILE" 2>/dev/null || true)

    if [[ -z "$MODE" ]]; then
        warn "Could not determine Collabora mode from ${CONFIG_FILE}; skipping Collabora CODE install."
        return
    fi

    if [[ "$MODE" == "BuiltIn" ]]; then
        info "Collabora mode is BuiltIn in ${CONFIG_FILE}; installing/upgrading Collabora CODE..."
        install_collabora

        local public_origin
        if public_origin=$(resolve_public_origin_from_config "$CONFIG_FILE"); then
            local internal_host=""
            if [[ "$SETUP_MODE" == "demo" ]]; then
                info "Demo mode: using configured public origin '${public_origin}' for Collabora."
                COLLABORA_PUBLIC_ORIGIN="${public_origin}"
                COLLABORA_INTERNAL_HOST=""
            else
                ask_collabora_deployment "$public_origin"
                public_origin="${COLLABORA_PUBLIC_ORIGIN:-$public_origin}"
                internal_host="${COLLABORA_INTERNAL_HOST:-}"
            fi
            info "Configuring coolwsd WOPI allowlist for DotNetCloud origin: ${public_origin}"
            configure_collabora_wopi_alias_groups "$public_origin" "$internal_host"
        else
            warn "Could not derive DotNetCloud public origin from ${CONFIG_FILE}; skipping coolwsd alias_groups automation."
        fi

        # Pre-generate WOPI token signing key so the service doesn't need
        # write access to config.json at runtime.
        ensure_wopi_token_signing_key "$CONFIG_FILE"

        # For self-signed TLS environments, ensure coolwsd doesn't reject
        # WOPI callbacks to DotNetCloud over the self-signed certificate.
        configure_coolwsd_ssl_verification "$CONFIG_FILE"

        # Write Collabora environment file for the systemd unit's EnvironmentFile reference.
        write_collabora_env_file "$CONFIG_FILE"

        # A coolwsd package upgrade replaces coolwsd.xml, dropping any ACL, so (re)apply it every run.
        grant_coolwsd_backup_read_access

        validate_collabora_runtime
    else
        info "Collabora mode is ${MODE}; skipping built-in Collabora CODE install."
    fi
}

# --- Usage / argument parsing ---
usage() {
    cat <<'EOF'
DotNetCloud Linux Installer

Usage: install.sh [options]

Setup mode options:
  --mode <beginner|normal|demo>  Select the setup mode
  --demo                         Shorthand for --mode demo
  --beginner                     Shorthand for --mode beginner
  --public-domain <hostname>     Public hostname served by the reverse proxy (demo mode)
  --internal-host <hostname>     Internal hostname for the self-signed certificate (demo mode)
  --trusted-proxy <ip>           Reverse proxy IP allowed to supply forwarded headers
                                 (repeatable or comma-separated; demo mode)
  --allow-cidr <cidr>            Allow this CIDR to reach TCP 5080/5443 via ufw (demo mode)

Demo mode configures self-signed internal HTTPS, a public reverse-proxy origin,
Demo Mode (restricted trial accounts), and all optional modules except Email and AI.
EOF
}

parse_install_args() {
    while [[ $# -gt 0 ]]; do
        case "$1" in
            --mode)
                [[ $# -ge 2 ]] || fatal "--mode requires a value (beginner, normal, or demo)."
                case "$2" in
                    beginner|normal|demo) SETUP_MODE="$2" ;;
                    *) fatal "Unknown --mode value: $2 (expected beginner, normal, or demo)." ;;
                esac
                shift 2
                ;;
            --demo)
                SETUP_MODE="demo"
                shift
                ;;
            --beginner)
                SETUP_MODE="beginner"
                shift
                ;;
            --public-domain)
                [[ $# -ge 2 ]] || fatal "--public-domain requires a hostname."
                DEMO_PUBLIC_DOMAIN="$2"
                shift 2
                ;;
            --internal-host)
                [[ $# -ge 2 ]] || fatal "--internal-host requires a hostname."
                DEMO_INTERNAL_HOST="$2"
                shift 2
                ;;
            --trusted-proxy)
                [[ $# -ge 2 ]] || fatal "--trusted-proxy requires an IP address."
                if [[ -n "$DEMO_TRUSTED_PROXIES" ]]; then
                    DEMO_TRUSTED_PROXIES+=","
                fi
                DEMO_TRUSTED_PROXIES+="$2"
                shift 2
                ;;
            --allow-cidr)
                [[ $# -ge 2 ]] || fatal "--allow-cidr requires a CIDR (for example 192.0.2.0/24)."
                DEMO_ALLOW_CIDR="$2"
                shift 2
                ;;
            -h|--help)
                usage
                exit 0
                ;;
            *)
                fatal "Unknown installer option: $1 (use --help for usage)."
                ;;
        esac
    done
}

# Reads a value from the terminal, returning the default when the user presses Enter.
ask_value() {
    local prompt="$1"
    local default_value="$2"
    local input=""

    if [[ -n "$default_value" ]]; then
        prompt="${prompt} [${default_value}]: "
    else
        prompt="${prompt}: "
    fi

    if [[ -t 0 ]]; then
        read -r -p "$prompt" input || true
    elif { exec 3</dev/tty; } 2>/dev/null; then
        read -r -p "$prompt" input <&3 || true
        exec 3<&-
    else
        return 1
    fi

    if [[ -z "$input" ]]; then
        input="$default_value"
    fi
    printf '%s' "$input"
}

ensure_demo_settings() {
    [[ "$SETUP_MODE" == "demo" ]] || return 0

    if [[ -z "$DEMO_PUBLIC_DOMAIN" ]]; then
        DEMO_PUBLIC_DOMAIN="$(ask_value "Public domain name for the reverse proxy (for example demo.example.com)" "" || true)"
    fi
    [[ -n "$DEMO_PUBLIC_DOMAIN" ]] || fatal "--demo requires --public-domain <hostname>."

    if [[ -z "$DEMO_INTERNAL_HOST" ]]; then
        local default_host
        default_host="$(hostname -f 2>/dev/null || hostname 2>/dev/null || true)"
        DEMO_INTERNAL_HOST="$(ask_value "Internal hostname for the self-signed certificate and proxy origin" "$default_host" || true)"
    fi
    [[ -n "$DEMO_INTERNAL_HOST" ]] || fatal "--demo requires --internal-host <hostname>."

    if [[ -z "$DEMO_TRUSTED_PROXIES" ]]; then
        DEMO_TRUSTED_PROXIES="$(ask_value "Reverse proxy IP address(es) allowed to send forwarded headers (comma-separated)" "" || true)"
    fi
    [[ -n "$DEMO_TRUSTED_PROXIES" ]] || fatal "--demo requires --trusted-proxy <ip>."

    info "Demo mode: public https://${DEMO_PUBLIC_DOMAIN} -> internal https://${DEMO_INTERNAL_HOST}:5443"
    info "Trusted reverse proxy: ${DEMO_TRUSTED_PROXIES}"
    if [[ -n "$DEMO_ALLOW_CIDR" ]]; then
        info "Firewall: allow ${DEMO_ALLOW_CIDR} to TCP 5080 and 5443."
    fi
}

configure_demo_firewall() {
    [[ "$SETUP_MODE" == "demo" ]] || return 0
    [[ -n "$DEMO_ALLOW_CIDR" ]] || return 0

    if command -v ufw >/dev/null 2>&1; then
        if $SUDO ufw status 2>/dev/null | grep -q "Status: active"; then
            local port
            for port in 5080 5443; do
                $SUDO ufw allow from "$DEMO_ALLOW_CIDR" to any port "$port" proto tcp >/dev/null \
                    || warn "Could not add ufw rule for TCP ${port}."
            done
            ok "ufw: allowed ${DEMO_ALLOW_CIDR} to TCP 5080 and 5443."
            return 0
        fi
        warn "ufw is installed but not active; allow ${DEMO_ALLOW_CIDR} to TCP 5080/5443 manually:"
    else
        warn "ufw was not found; allow ${DEMO_ALLOW_CIDR} to TCP 5080/5443 in your firewall:"
    fi

    echo "  ufw allow from ${DEMO_ALLOW_CIDR} to any port 5080 proto tcp"
    echo "  ufw allow from ${DEMO_ALLOW_CIDR} to any port 5443 proto tcp"
}

setup_retry_command() {
    if [[ "$SETUP_MODE" == "normal" ]]; then
        echo "sudo dotnetcloud setup"
    elif [[ "$SETUP_MODE" == "demo" ]]; then
        printf 'sudo dotnetcloud setup --demo --public-domain %q --internal-host %q --trusted-proxy %q' \
            "$DEMO_PUBLIC_DOMAIN" "$DEMO_INTERNAL_HOST" "$DEMO_TRUSTED_PROXIES"
    else
        echo "sudo dotnetcloud setup --beginner"
    fi
}

print_demo_summary() {
    [[ "$SETUP_MODE" == "demo" ]] || return 0

    echo ""
    info "Demo install summary:"
    echo "  Public URL:        https://${DEMO_PUBLIC_DOMAIN} (after the reverse proxy is configured)"
    echo "  Internal origin:   https://${DEMO_INTERNAL_HOST}:5443"
    echo "  Root CA download:  http://${DEMO_INTERNAL_HOST}:5080/root-ca.crt"
    echo "  Trusted proxy:     ${DEMO_TRUSTED_PROXIES}"
    echo "  Demo Mode:         enabled (self-registered accounts are trial accounts)"
    echo "  Next step:         configure the reverse proxy to forward https://${DEMO_PUBLIC_DOMAIN}"
    echo "                     to https://${DEMO_INTERNAL_HOST}:5443 and trust the DotNetCloud root CA."
    echo ""
}

# --- Ask the user which setup mode to run ---
# Prompts at the beginning of a fresh install. The wizard will run
# with --beginner for beginner mode, --demo for demo mode, or without for normal/advanced mode.
ask_setup_mode() {
    # Only prompt for fresh installs, not upgrades
    if [[ "$IS_UPGRADE" == true ]]; then
        SETUP_MODE="beginner"
        return
    fi

    # Command-line mode already selected
    if [[ -n "$SETUP_MODE" ]]; then
        info "Using setup mode selected on the command line: ${SETUP_MODE}."
        return
    fi

    # Non-interactive: default to beginner
    if [[ ! -t 0 ]] && ! { exec 3</dev/tty; } 2>/dev/null; then
        SETUP_MODE="beginner"
        return
    fi

    local mode_choice
    echo ""
    echo -e "${BLUE}How would you like to configure DotNetCloud?${NC}"
    echo "  1. Beginner — Recommended for local/home-server installs. Uses safe defaults,"
    echo "     guides you through the essential settings with fewer questions."
    echo "  2. Normal  — Full interactive setup with all options. Best for production"
    echo "     servers, custom database configurations, Let's Encrypt TLS, etc."
    echo "  3. Demo    — Public demo server behind an existing reverse proxy (self-signed"
    echo "     internal TLS; enables Demo Mode and the demo module preset)."
    echo ""

    if [[ -t 0 ]]; then
        # stdin is a terminal
        read -r -p "Choice [1]: " mode_choice
    else
        # stdin is piped — read from /dev/tty
        read -r -p "Choice [1]: " mode_choice < /dev/tty
    fi

    if [[ "$mode_choice" == "2" ]]; then
        SETUP_MODE="normal"
        info "Normal/advanced mode selected. You will be guided through all setup options."
    elif [[ "$mode_choice" == "3" ]]; then
        SETUP_MODE="demo"
        info "Demo mode selected. Configuring self-signed internal HTTPS, external reverse-proxy origin, and Demo Mode."
    else
        SETUP_MODE="beginner"
        info "Beginner mode selected. Using recommended defaults for a quick setup."
    fi
    echo ""
}

# --- Main ---
main() {
    parse_install_args "$@"

    echo ""
    echo -e "${BLUE}╔══════════════════════════════════════╗${NC}"
    echo -e "${BLUE}║     DotNetCloud Linux Installer      ║${NC}"
    echo -e "${BLUE}╚══════════════════════════════════════╝${NC}"
    echo ""

    check_prerequisites
    detect_existing_install
    get_latest_version
    check_version_skip

    # Ask setup mode for fresh installs
    ask_setup_mode
    ensure_demo_settings

    if [[ "$IS_UPGRADE" == true ]]; then
        info "Upgrade mode: v${INSTALLED_VERSION} → v${LATEST_VERSION}"
        stop_existing_service
        install_dotnetcloud
        install_service
        migrate_legacy_tls_certificate_path
        maybe_run_setup_on_schema_upgrade
        post_upgrade
        maybe_install_collabora
        print_upgrade_summary
    else
        install_dotnetcloud
        install_service

        echo ""
        ok "Binaries installed. Starting setup wizard..."
        echo ""

        # ── Database Permissions Notice ──────────────────────────────────────
        # Show provider-specific permissions so the installing user knows what
        # the database user must be granted before and after setup.
        # ─────────────────────────────────────────────────────────────────────
        if [[ -t 0 ]] || { exec 3</dev/tty; } 2>/dev/null; then
            echo ""
            echo -e "${BLUE}┌────────────────────────────────────────────────────────┐${NC}"
            echo -e "${BLUE}│              Database Permissions Notice                │${NC}"
            echo -e "${BLUE}└────────────────────────────────────────────────────────┘${NC}"
            echo ""
            echo -e "${YELLOW}If you choose PostgreSQL:${NC}"
            echo ""
            echo "  Required during install:"
            echo "    CREATEDB  (or database must already exist)"
            echo "    CREATE    (tables, indexes, constraints)"
            echo "    Temporary: CREATEROLE  (needed by setup wizard only)"
            echo ""
            echo "  After install (ongoing operation):"
            echo "    CONNECT     on the database"
            echo "    SELECT, INSERT, UPDATE, DELETE  on all tables"
            echo ""
            echo -e "${YELLOW}If you choose SQL Server:${NC}"
            echo ""
            echo "  Required during install:"
            echo "    CREATE DATABASE  (or database must already exist)"
            echo "    CREATE TABLE, CREATE SCHEMA, CREATE INDEX"
            echo ""
            echo "  After install (ongoing operation):"
            echo "    CONNECT     on the database"
            echo "    SELECT, INSERT, UPDATE, DELETE  on all tables"
            echo ""
            echo -e "${BLUE}──────────────────────────────────────────────────────────${NC}"
            echo ""
            read -r -p "Press Enter to continue with setup... " < /dev/tty
        else
            warn "Database permissions notice:"
            info  "PostgreSQL needs CREATEDB + CREATE during install; CONNECT + CRUD after."
            info  "SQL Server needs CREATE DATABASE/TABLE/SCHEMA during install; CONNECT + CRUD after."
            echo ""
        fi

        # Run setup wizard immediately — no prompt needed.
        # The wizard handles database config, admin user, TLS, modules, and
        # starts the service via systemctl enable --now.
        #
        # CRITICAL: When invoked via 'curl | bash', stdin is the pipe — not the
        # terminal. The setup wizard uses Console.ReadLine() which reads stdin.
        # Redirect stdin from /dev/tty so the wizard can read user input.
        #
        # NOTE: The '|| SETUP_EXIT=$?' pattern is required because 'set -e' is
        # active. Without it, a non-zero exit from setup (user cancels, bad DB
        # password, etc.) would abort the entire script before we can handle it
        # gracefully. The '||' makes it a compound command that set -e ignores.
        SETUP_EXIT=0
        SETUP_SKIPPED_NONINTERACTIVE=false
        local setup_args=()
        if [[ "$SETUP_MODE" == "normal" ]]; then
            setup_args=()
        elif [[ "$SETUP_MODE" == "demo" ]]; then
            setup_args=(--demo --public-domain "$DEMO_PUBLIC_DOMAIN" --internal-host "$DEMO_INTERNAL_HOST" --trusted-proxy "$DEMO_TRUSTED_PROXIES")
        else
            setup_args=(--beginner)
        fi

        if [[ -t 0 ]]; then
            # stdin is already a terminal (script was downloaded then run)
            $SUDO /usr/bin/dotnet "${INSTALL_DIR}/dotnetcloud.dll" setup "${setup_args[@]}" || SETUP_EXIT=$?
        else
            # stdin is a pipe (curl | bash) — try redirecting from the controlling terminal
            if { exec 3</dev/tty; } 2>/dev/null; then
                $SUDO /usr/bin/dotnet "${INSTALL_DIR}/dotnetcloud.dll" setup "${setup_args[@]}" <&3 || SETUP_EXIT=$?
                exec 3<&-
            else
                SETUP_EXIT=1
                SETUP_SKIPPED_NONINTERACTIVE=true
                warn "No interactive terminal detected (stdin is piped and /dev/tty is unavailable)."
                info "Skipping setup wizard in non-interactive environment."
                if [[ "$SETUP_MODE" == "normal" ]]; then
                    info "Run the full setup wizard manually in an interactive shell:"
                    echo "  $(setup_retry_command)"
                elif [[ "$SETUP_MODE" == "demo" ]]; then
                    info "Run the demo setup wizard manually in an interactive shell:"
                    echo "  $(setup_retry_command)"
                else
                    info "Run the beginner-friendly setup wizard manually in an interactive shell:"
                    echo "  $(setup_retry_command)"
                fi
            fi
        fi

        # Ensure config is readable by the service user (setup writes as root)
        if [[ -f "${CONFIG_DIR}/config.json" ]]; then
            $SUDO chown root:${SERVICE_GROUP} "${CONFIG_DIR}/config.json"
            $SUDO chmod 640 "${CONFIG_DIR}/config.json"
        fi

        if [[ $SETUP_EXIT -eq 0 ]]; then
            echo ""
            configure_demo_firewall
            maybe_install_collabora
            echo ""

            # The setup wizard calls 'systemctl enable --now' and waits for
            # the health check. Double-check here for the user's peace of mind.
            info "Verifying service is running..."
            local HEALTHY=false
            if wait_for_local_health 15; then
                HEALTHY=true
            fi

            if [[ "$HEALTHY" == true ]]; then
                ok "DotNetCloud is installed, configured, and running."
                echo ""
                info "Open your browser to access DotNetCloud."
                echo ""
                print_runtime_endpoint_summary
                print_demo_summary
            elif systemctl is-active --quiet dotnetcloud.service 2>/dev/null; then
                ok "DotNetCloud is running (health check not yet responding — may still be initializing)."
                echo ""
                print_runtime_endpoint_summary
                print_demo_summary
            else
                warn "Service may still be starting. Check with:"
                echo "  sudo systemctl status dotnetcloud"
                echo "  sudo journalctl -u dotnetcloud -f"
                echo "  sudo dotnetcloud setup"
                show_recent_service_logs
            fi
        else
            echo ""
            if [[ "$SETUP_SKIPPED_NONINTERACTIVE" == true ]]; then
                warn "Setup wizard was skipped because no interactive terminal is available."
                info "Re-run setup from an interactive shell:"
                echo "  $(setup_retry_command)"
            else
                warn "Setup did not complete (exit code: $SETUP_EXIT)."
                info "You can re-run it at any time:"
                echo "  $(setup_retry_command)"
            fi
        fi
        echo ""
    fi

    info "If setup did not complete or the service is not running, run:"
    echo "  $(setup_retry_command)"
    echo ""

    info "Documentation: https://github.com/${REPO}"
    echo ""
}

main "$@"
