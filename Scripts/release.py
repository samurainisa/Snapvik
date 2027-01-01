#!/usr/bin/env python3
"""Build a signed Snapvik release from a clean main branch on the maintainer's Mac."""
import argparse
import base64
import hashlib
import io
import json
import os
from pathlib import Path
import platform
import plistlib
import re
import subprocess
import sys
import time
import urllib.error
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parents[1]
OWNER, REPO = "samurainisa", "Snapvik"
WEB = f"https://github.com/{OWNER}/{REPO}"
API = f"/repos/{OWNER}/{REPO}"
SIGNER = ROOT / ".build/ReleaseSigner"
PLIST = Path("Resources/Info.plist")
PROJECT = Path("Windows/Snapvik.csproj")
MANIFEST = Path("Windows/app.manifest")
README = Path("README.md")
ARCHES = {"macos-arm64": "zip", "windows-x64": "exe", "windows-x86": "exe"}


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def command(*args, **kwargs):
    return subprocess.check_output(args, **kwargs).decode().strip()


def git(*args):
    return command("git", *args)


def version(text):
    require(isinstance(text, str) and re.fullmatch(r"(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}", text),
            f"Нужна версия X.Y.Z без ведущих нулей. Получено {text!r}")
    parts = tuple(map(int, text.split(".")))
    require(max(parts) <= 65534, "Компонент версии превышает 65534.")
    return parts


def file_name(number, arch):
    return f"Snapvik-{number}-{arch}.{ARCHES[arch]}"


def sha(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def metadata(folder, number, notes):
    require(version(number) and 0 < len(notes.encode("utf-16-le")) <= 8192 and notes.strip(),
            "Укажите текст изменений до 4096 символов.")
    obj = {"schema": 1, "version": number, "notes": notes, "assets": {}}
    for arch in ARCHES:
        path = folder / file_name(number, arch)
        size = path.stat().st_size
        require(0 < size <= (64 if arch == "macos-arm64" else 256) * 1024 ** 2, f"Неверный размер {path}")
        obj["assets"][arch] = {"name": path.name, "size": size, "sha256": sha(path)}
    return obj


def sign(folder, obj):
    payload = json.dumps(obj, sort_keys=True, ensure_ascii=False, separators=(",", ":")).encode()
    envelope = folder / "updates.json"
    if not envelope.exists() or base64.b64decode(json.loads(envelope.read_text())["payload"]) != payload:
        signed = subprocess.check_output([SIGNER, "sign"], input=payload)
        envelope.write_bytes(signed + b"\n")
    subprocess.run([SIGNER, "verify"], input=envelope.read_bytes(), check=True)
    require(base64.b64decode(json.loads(envelope.read_text())["payload"], validate=True) == payload,
            "Подписан другой манифест.")
    (folder / "SHA256SUMS.txt").write_text("".join(
        f"{item['sha256']}  {item['name']}\n" for item in obj["assets"].values()))


def bump(current, new):
    require(version(new) > version(current), "Номер версии должен увеличиваться.")
    info = plistlib.loads(PLIST.read_bytes())
    build = int(info["CFBundleVersion"])
    edits = {
        PLIST: [(f"<string>{current}</string>", f"<string>{new}</string>"),
                (f"<key>CFBundleVersion</key><string>{build}</string>",
                 f"<key>CFBundleVersion</key><string>{build + 1}</string>")],
        PROJECT: [(f"<Version>{current}</Version>", f"<Version>{new}</Version>")],
        MANIFEST: [(f'version="{current}.0"', f'version="{new}.0"')]
    }
    changed = {}
    for path, replacements in edits.items():
        data = path.read_text()
        for old, replacement in replacements:
            require(data.count(old) == 1, f"Не удалось обновить {path}")
            data = data.replace(old, replacement)
        changed[path] = data
    changed[README] = "".join(
        line.replace(current, new) if "/releases/download/v" in line else line
        for line in README.read_text().splitlines(keepends=True))
    for path, data in changed.items():
        path.write_text(data)
    git("add", "--", *map(str, changed))
    git("commit", "-m", f"Release Snapvik {new}", "--", *map(str, changed))


class Hub:
    def __init__(self):
        # Keep Git's existing credential helper. Never put a credential in arguments, logs or redirects.
        login = f"protocol=https\nhost=github.com\nusername={OWNER}\n\n"
        raw = command("git", "credential", "fill", input=login.encode())
        self.token = dict(line.split("=", 1) for line in raw.splitlines() if "=" in line)["password"]
        require(self.request("/user")["login"] == OWNER, f"Для выпуска нужен аккаунт {OWNER}.")
        repo = self.request(API)
        require(repo["full_name"] == f"{OWNER}/{REPO}" and not repo["private"] and repo["permissions"]["push"],
                "Проверьте доступ к репозиторию.")

    def request(self, route, method="GET", obj=None, upload=None, raw=False):
        host = "uploads.github.com" if upload else "api.github.com"
        body = upload.read_bytes() if upload else None if obj is None else json.dumps(obj).encode()
        content = "application/json"
        if upload:
            content = {".txt": "text/plain", ".zip": "application/zip", ".json": "application/json"}[upload.suffix]
        request = urllib.request.Request("https://" + host + route, method=method, data=body, headers={
            "User-Agent": "Snapvik-release", "Content-Type": content, "Accept": "application/vnd.github+json"})
        request.add_unredirected_header("Authorization", "Bearer " + self.token)
        for attempt in range(3):
            try:
                with urllib.request.urlopen(request, timeout=360) as response:
                    require(response.geturl().startswith("https://"), "Ожидался адрес HTTPS.")
                    if raw:
                        return response.read()
                    return None if response.status == 204 else json.load(response)
            except urllib.error.HTTPError as ex:
                if method != "GET" or ex.code not in [502, 503, 504] or attempt == 2:
                    raise RuntimeError(f"GitHub вернул HTTP {ex.code} для {method} {route.split('?')[0]}") from None
            except (TimeoutError, urllib.error.URLError):
                if method != "GET" or attempt == 2:
                    raise RuntimeError(f"Ошибка сети для {route.split('?')[0]}. Повторите команду.") from None
            time.sleep(3 * (attempt + 1))

    def api(self, route, *args, **kwargs):
        return self.request(API + route, *args, **kwargs)

    def workflow(self, name, commit, inputs=None):
        path = f"/actions/workflows/{name}.yml"
        runs = path + f"/runs?head_sha={commit}&per_page=50"
        previous = self.api(runs)["workflow_runs"]
        current = None
        if inputs is None:
            current = next((r for r in previous if r["head_branch"] == "main" and
                            r["conclusion"] in [None, "success"] and r["event"] in ["push", "workflow_dispatch"]), None)
            if current and current["conclusion"] == "success":
                artifacts = self.api(f"/actions/runs/{current['id']}/artifacts")["artifacts"]
                if not any(a["name"] == "Snapvik-Windows" and not a["expired"] for a in artifacts):
                    current = None
        if current is None:
            seen = {r["id"] for r in previous}
            self.api(path + "/dispatches", "POST", {"ref": "main", "inputs": inputs or {}})
            for _ in range(30):
                time.sleep(4)
                current = next((r for r in self.api(runs)["workflow_runs"] if r["id"] not in seen and
                                r["event"] == "workflow_dispatch" and r["head_branch"] == "main"), None)
                if current:
                    break
        require(current, f"Не удалось найти запуск {name}.")
        print(current["html_url"], flush=True)
        for _ in range(150):
            if current["conclusion"]:
                break
            time.sleep(6)
            current = self.api("/actions/runs/" + str(current["id"]))
        require(current["conclusion"] == "success" and current["head_sha"] == commit and
                current["head_repository"]["full_name"] == f"{OWNER}/{REPO}", "Сборка не прошла проверку.")
        return current["id"]

    def binaries(self, run, folder, number):
        candidates = self.api(f"/actions/runs/{run}/artifacts")["artifacts"]
        artifact = next(a for a in candidates if a["name"] == "Snapvik-Windows" and not a["expired"])
        print("Проверяю архив с EXE из GitHub Actions.", flush=True)
        archive = self.api(f"/actions/artifacts/{artifact['id']}/zip", raw=True)
        require(artifact["digest"] == "sha256:" + hashlib.sha256(archive).hexdigest(),
                "Не совпала контрольная сумма архива.")
        jobs = self.api(f"/actions/runs/{run}/jobs")["jobs"]
        job = next(j for j in jobs if j["conclusion"] == "success" and j["name"] == "build")
        log = self.api(f"/actions/jobs/{job['id']}/logs", raw=True).decode(errors="replace")
        with zipfile.ZipFile(io.BytesIO(archive)) as bundle:
            for arch in ("x64", "x86"):
                name = file_name(number, "windows-" + arch)
                require(bundle.namelist().count(name) == 1 and bundle.getinfo(name).file_size <= 256 * 1024 ** 2,
                        f"Недопустимый артефакт {name}")
                data = bundle.read(name)
                digest = hashlib.sha256(data).hexdigest()
                require(f"PASS {arch} " in log and f"SHA256 {arch} {digest}".lower() in log.lower(),
                        f"Не совпала контрольная сумма в журнале сборки для {name}.")
                (folder / name).write_bytes(data)
            for name in bundle.namelist():
                if re.fullmatch(r"[a-zA-Z0-9_-]+\.png", name) and bundle.getinfo(name).file_size <= 5_000_000:
                    (folder / name).write_bytes(bundle.read(name))


def mac_build(folder, number):
    subprocess.run(["./Scripts/test.sh"], check=True)
    subprocess.run(["./Scripts/build.sh"], check=True)
    app = ROOT / ".build/Snapvik.app"
    info = plistlib.loads((app / "Contents/Info.plist").read_bytes())
    require(info["CFBundleShortVersionString"] == number and
            (app / "Contents/Resources/UpdatePublicKey.txt").read_bytes() == Path("Resources/UpdatePublicKey.txt").read_bytes(),
            "Неверная версия или открытый ключ Mac.")
    expected = {"Info.plist", "MacOS/Snapvik", "_CodeSignature/CodeResources", "Resources/Snapvik.icns",
                "Resources/UpdatePublicKey.txt", "Resources/Welcome.png"}
    require(not any(f.is_symlink() for f in app.rglob("*")) and
            {str(f.relative_to(app / "Contents")) for f in app.rglob("*") if f.is_file()} == expected,
            "В сборке Mac есть посторонние файлы. Проверьте .build/Snapvik.app.")
    path = folder / file_name(number, "macos-arm64")
    if not path.exists():
        temp = folder / "staging.zip"
        subprocess.run(["ditto", "-c", "-k", "--norsrc", "--noextattr", "--keepParent", app, temp], check=True)
        temp.replace(path)
    with zipfile.ZipFile(path) as archive:
        files = {f for f in app.rglob("*") if f.is_file()}
        names = {str(f.relative_to(app.parent)) for f in files}
        require({n for n in archive.namelist() if not n.endswith("/")} == names and
                all(archive.read(str(f.relative_to(app.parent))) == f.read_bytes() for f in files),
                "Существующий ZIP отличается от сборки. Проверьте каталог выпуска.")


def description(number, notes, run):
    links = []
    for arch, title in [("macos-arm64", "Mac · Apple Silicon"), ("windows-x64", "Windows x64"), ("windows-x86", "Windows x86")]:
        links.append(f"[{title}]({WEB}/releases/download/v{number}/{file_name(number, arch)})")
    return " · ".join(links) + "\n\n" + notes + f"""

### Установка

На Mac распакуйте ZIP и перенесите Snapvik в «Программы». В Windows сохраните один EXE и откройте его. Сочетания для снимка области — **⇧⌘2** на Mac и **Ctrl+Shift+2** в Windows.

При обновлении завершите старую версию. В Windows сохраните прежние путь и имя EXE для автозапуска. На Mac может потребоваться [повторное разрешение записи экрана]({WEB}#screen-access).

Установочные файлы проверяются по подписанному манифесту внутри Snapvik с версии 1.3.0. Сборка для Mac подписана локально без нотариальной проверки Apple. У EXE нет подписи издателя Windows.

[Сообщить об ошибке]({WEB}/issues/new?template=bug.yml) · [Оставить отзыв]({WEB}/issues/new?template=idea.yml) · [Контрольные суммы]({WEB}/releases/download/v{number}/SHA256SUMS.txt) · [Тесты Windows]({WEB}/actions/runs/{run})"""


def distribute(hub, folder, number, notes, commit, run, publish):
    tag = "v" + number
    releases = hub.api("/releases?per_page=100")
    draft = next((r for r in releases if r["tag_name"] == tag), None)
    if not draft:
        draft = hub.api("/releases", "POST", dict(tag_name=tag, target_commitish=commit, draft=True,
                        prerelease=False, name="Snapvik " + number, body=description(number, notes, run)))
    require(draft["draft"] and draft["target_commitish"] == commit, "Релиз уже опубликован или создан для другого коммита.")
    path = "/releases/" + str(draft["id"])
    print("Черновик", draft["html_url"], flush=True)
    local = [folder / file_name(number, arch) for arch in ARCHES] + [folder / "SHA256SUMS.txt", folder / "updates.json"]
    def verify(asset, file):
        require(asset.get("digest") == "sha256:" + sha(file) and asset["size"] == file.stat().st_size and
                asset["state"] == "uploaded", f"Проверьте вложение {file.name}. Существующий файл не заменён.")
    existing = {a["name"]: a for a in draft["assets"]}
    for file in local:
        if file.name in existing:
            verify(existing[file.name], file)
        elif file.suffix != ".exe":
            print("Загрузка", file.name, flush=True)
            result = hub.api(path + "/assets?name=" + file.name, "POST", upload=file)
            verify(result, file)
    if any(f.name not in existing for f in local if f.suffix == ".exe"):
        hub.workflow("attach-windows", commit, {"run_id": str(run), "tag": tag})
    final = hub.api(path)
    assets = {a["name"]: a for a in final["assets"]}
    require(final["draft"] and set(assets) == {f.name for f in local}, "Неполный комплект вложений.")
    for file in local:
        verify(assets[file.name], file)
    print("Все пять вложений прошли проверку.", flush=True)
    if publish:
        require(hub.api("/commits/main")["sha"] == commit, "За время сборки изменилась ветка main.")
        released = hub.api(path, "PATCH", {"draft": False, "make_latest": "true"})
        print("Опубликовано", released["html_url"], flush=True)
        require(hub.api("/releases/latest")["tag_name"] == tag and hub.api("/commits/" + tag)["sha"] == commit,
                "Проверьте тег и последний релиз.")
        with urllib.request.urlopen(WEB + "/releases/latest/download/updates.json", timeout=60) as response:
            require(response.read(131073) == (folder / "updates.json").read_bytes(), "Проверьте публичный манифест.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("version", help="patch или X.Y.Z")
    parser.add_argument("--notes", required=True, help="Текст изменений для приложения и GitHub")
    parser.add_argument("--publish", action="store_true", help="Опубликовать проверенный черновик")
    args = parser.parse_args()
    os.chdir(ROOT)
    require(platform.system() == "Darwin" and platform.machine() == "arm64", "Для ZIP нужен Mac с Apple Silicon.")
    require(0 < len(args.notes.strip().encode("utf-16-le")) <= 8192, "Введите текст изменений до 4096 символов.")
    require(git("branch", "--show-current") == "main" and not git("status", "--porcelain"), "Нужна чистая ветка main.")
    require(git("remote", "get-url", "origin") in (WEB, WEB + ".git", f"git@github.com:{OWNER}/{REPO}.git"),
            "Проверьте адрес origin.")
    SIGNER.parent.mkdir(exist_ok=True)
    if not SIGNER.exists() or Path("Scripts/ReleaseSigner.swift").stat().st_mtime > SIGNER.stat().st_mtime:
        subprocess.run(["xcrun", "swiftc", "-O", "Scripts/ReleaseSigner.swift", "-o", SIGNER], check=True)
    subprocess.run([SIGNER, "check"], check=True)
    hub = Hub()
    latest = hub.api("/releases/latest")["tag_name"]
    previous = version(latest.removeprefix("v"))
    number = args.version if args.version != "patch" else f"{previous[0]}.{previous[1]}.{previous[2] + 1}"
    require(version(number) > previous, "Эта или более новая версия уже опубликована.")
    git("fetch", "--tags", "origin", "main")
    git("merge-base", "--is-ancestor", "origin/main", "HEAD")
    require(not git("tag", "--list", "v" + number), "Тег уже существует.")
    current = plistlib.loads(PLIST.read_bytes())["CFBundleShortVersionString"]
    if current != number:
        bump(current, number)
    require(f"<Version>{number}</Version>" in PROJECT.read_text() and
            f'version="{number}.0"' in MANIFEST.read_text(), "Версии платформ расходятся.")
    commit = git("rev-parse", "HEAD")
    folder = ROOT / ".build/releases" / number / commit
    folder.mkdir(parents=True, exist_ok=True)
    print("Каталог выпуска", folder, flush=True)
    if git("rev-parse", "origin/main") != commit:
        subprocess.run(["git", "push", "origin", "main"], check=True)
    subprocess.run([sys.executable, "-m", "unittest", "discover", "-s", "Tests/Release"], check=True)
    mac_build(folder, number)
    require(not git("status", "--porcelain") and git("rev-parse", "HEAD") == commit, "Изменились исходники.")
    run = hub.workflow("windows", commit)
    hub.binaries(run, folder, number)
    sign(folder, metadata(folder, number, args.notes.strip()))
    distribute(hub, folder, number, args.notes.strip(), commit, run, args.publish)


if __name__ == "__main__":
    try:
        main()
    except (RuntimeError, ValueError, OSError, subprocess.CalledProcessError, KeyError) as error:
        sys.exit(f"Выпуск остановлен. {error}")
