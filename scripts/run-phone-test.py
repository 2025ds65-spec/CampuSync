import json
import os
import shutil
import subprocess
import sys
import time
import urllib.error
import urllib.request
from datetime import datetime, timezone
from pathlib import Path
from typing import List, Optional, Tuple


ROOT = Path(__file__).resolve().parent.parent
API_URL = "http://127.0.0.1:5076"
HEALTH_URL = f"{API_URL}/api/v1/health"
CREATE_NEW_CONSOLE = getattr(subprocess, "CREATE_NEW_CONSOLE", 0x10)


def fail(message: str) -> int:
    print(f"\nERROR: {message}", file=sys.stderr)
    return 1


def find_adb() -> Optional[str]:
    adb = shutil.which("adb")
    if adb:
        return adb

    sdk = os.environ.get("ANDROID_SDK_ROOT") or os.environ.get("ANDROID_HOME")
    candidates = []
    if sdk:
        candidates.append(Path(sdk) / "platform-tools" / "adb.exe")
    local_app_data = os.environ.get("LOCALAPPDATA")
    if local_app_data:
        candidates.append(
            Path(local_app_data) / "Android" / "Sdk" / "platform-tools" / "adb.exe"
        )
    return str(next((path for path in candidates if path.is_file()), "")) or None


def connected_android_devices(adb: str) -> Tuple[List[str], List[str]]:
    result = subprocess.run(
        [adb, "devices"],
        capture_output=True,
        text=True,
        check=False,
    )
    if result.returncode != 0:
        raise RuntimeError(result.stderr.strip() or "Could not run adb devices.")

    connected = []
    unavailable = []
    for line in result.stdout.splitlines()[1:]:
        fields = line.split()
        if len(fields) >= 2:
            if fields[1] == "device":
                connected.append(fields[0])
            else:
                unavailable.append(f"{fields[0]} ({fields[1]})")
    return connected, unavailable


def api_health() -> Optional[dict]:
    try:
        with urllib.request.urlopen(HEALTH_URL, timeout=2) as response:
            if response.status != 200:
                return None
            payload = json.loads(response.read().decode("utf-8"))
            return payload if isinstance(payload, dict) and payload.get("status") == "ok" else None
    except (OSError, urllib.error.URLError, json.JSONDecodeError):
        return None


def api_is_ready() -> bool:
    return api_health() is not None


def has_saved_database_secret() -> bool:
    app_data = os.environ.get("APPDATA")
    if not app_data:
        return False
    secret_file = (
        Path(app_data)
        / "Microsoft"
        / "UserSecrets"
        / "CampusSync.Api-LocalDevelopment"
        / "secrets.json"
    )
    try:
        with secret_file.open(encoding="utf-8") as file:
            secrets = json.load(file)
    except (OSError, json.JSONDecodeError):
        return False
    flat_value = secrets.get("ConnectionStrings:CampusSync")
    nested = secrets.get("ConnectionStrings", {})
    nested_value = nested.get("CampusSync") if isinstance(nested, dict) else None
    return bool(flat_value or nested_value)


def api_started_after_source_changes(health: dict) -> bool:
    started_at = health.get("startedAtUtc")
    if not isinstance(started_at, str):
        return False
    try:
        started = datetime.fromisoformat(started_at.replace("Z", "+00:00"))
        started = started.astimezone(timezone.utc)
    except ValueError:
        return False

    source_files = [
        ROOT / "server" / "CampusSync.Api.csproj",
        ROOT / "database" / "schema.sql",
    ]
    source_files.extend(
        path
        for path in (ROOT / "server").rglob("*.cs")
        if "bin" not in path.parts and "obj" not in path.parts
    )
    newest_source_change = max(path.stat().st_mtime for path in source_files if path.is_file())
    return started.timestamp() >= newest_source_change


def quote_powershell(value: str) -> str:
    return "'" + value.replace("'", "''") + "'"


def main() -> int:
    if os.name != "nt":
        return fail("This launcher is for Windows.")

    flutter = shutil.which("flutter")
    if not flutter:
        return fail("Flutter was not found on PATH. Open a terminal where `flutter` works.")

    adb = find_adb()
    if not adb:
        return fail("ADB was not found. Install Android platform-tools or configure ANDROID_SDK_ROOT.")

    run_local = ROOT / "scripts" / "run-local.ps1"
    if not run_local.is_file():
        return fail(f"Could not find the API launcher: {run_local}")

    try:
        devices, unavailable = connected_android_devices(adb)
    except RuntimeError as error:
        return fail(str(error))

    if not devices:
        detail = f" Detected: {', '.join(unavailable)}." if unavailable else ""
        return fail(
            "No authorized Android phone found. Connect it by USB, enable USB "
            f"debugging, and approve the computer prompt.{detail}"
        )

    device = devices[0]
    print(f"Using Android device: {device}")

    api_process = None
    existing_health = api_health()
    if existing_health and not api_started_after_source_changes(existing_health):
        return fail(
            "An older CampusSync API is already responding on port 5076. Stop "
            "that API terminal with Ctrl+C, then rerun this launcher so it can "
            "start the current server code."
        )

    if existing_health is None:
        powershell = shutil.which("powershell.exe") or "powershell.exe"
        use_user_secrets = has_saved_database_secret()
        launch_args = [
            powershell,
            "-NoExit",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            str(run_local),
        ]
        if use_user_secrets:
            launch_args.append("-UseUserSecrets")
            setup_message = "using the saved .NET User Secrets"
        elif os.environ.get("ConnectionStrings__CampusSync"):
            setup_message = "using ConnectionStrings__CampusSync from the environment"
        else:
            setup_message = "asking for local PostgreSQL credentials"
        print(
            f"Starting the API in a new terminal, {setup_message}; "
            "this launcher will wait for the API health check.",
            flush=True,
        )
        try:
            api_process = subprocess.Popen(
                launch_args,
                cwd=ROOT,
                creationflags=CREATE_NEW_CONSOLE,
            )
        except OSError as error:
            return fail(f"Could not start the API terminal: {error}")

        deadline = time.monotonic() + 240
        while time.monotonic() < deadline:
            if api_is_ready():
                break
            if api_process.poll() is not None:
                return fail(
                    "The API launcher exited before the health check succeeded. "
                    "Check its terminal for the error."
                )
            time.sleep(2)
        else:
            return fail(
                "The API did not become ready within 4 minutes. Check its terminal "
                "for database or email configuration errors."
            )
    else:
        print("API health check already succeeds; reusing the running API.")

    reverse = subprocess.run(
        [adb, "-s", device, "reverse", "tcp:5076", "tcp:5076"],
        capture_output=True,
        text=True,
        check=False,
    )
    if reverse.returncode != 0:
        return fail(reverse.stderr.strip() or "Could not forward API port over USB.")

    mobile = ROOT / "mobile"
    flutter_command = (
        f"& {quote_powershell(flutter)} run -d {quote_powershell(device)} "
        f"--dart-define=CAMPUSSYNC_API_URL={API_URL}"
    )
    powershell = shutil.which("powershell.exe") or "powershell.exe"
    try:
        subprocess.Popen(
            [powershell, "-NoExit", "-Command", flutter_command],
            cwd=mobile,
            creationflags=CREATE_NEW_CONSOLE,
        )
    except OSError as error:
        return fail(f"Could not start the Flutter terminal: {error}")

    print(
        "USB forwarding is ready. Flutter is building and installing the app; "
        "leave both terminal windows open."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
