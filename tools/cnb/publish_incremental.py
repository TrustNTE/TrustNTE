#!/usr/bin/env python3
"""TrustNTE CNB 旁路清单式增量发布脚本。

流程（默认）：
1. 读取 GitHub 最新 Release（或 --version 指定版本），只取完整更新包 zip 与安装包 exe；
2. 确保 CNB 对应 tag/Release 存在，只把这两类资产同步到 CNB Releases；
3. 解压完整包逐文件计算 SHA256，与 updates 分支上一版 files.json 比对；
4. 只把变化文件提交到 updates 孤儿分支的 v{version}/files/...，并重写根目录 files.json；
5. 用固定到该 commit 的 raw 地址与清单 SHA256 回写 main 分支 notice.json。

用法：
  python tools/cnb/publish_incremental.py --cnb-token <token>
  python tools/cnb/publish_incremental.py --cnb-token <token> --seed-only --version 0.0.13
"""
import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import urllib.parse
import zipfile

import requests

GITHUB_API = "https://api.github.com"
CNB_API = "https://api.cnb.cool"
CNB_WEB = "https://cnb.cool"

# 必须与更新器 Program.cs 的 SkipFileNames / SkipDirNames 保持一致：
# 跳过的文件/目录不进入清单，避免玩家侧替换时被静默忽略
SKIP_FILE_NAMES = {
    "config.json",
    "TrustNTE.update.exe",
    "TrustNTE.update.pdb",
    "resource.version",
    ".ds_store",
    "thumbs.db",
}
SKIP_DIR_NAMES = {"logs", "log", "userdata", "data"}


def log(*args):
    print(*args, flush=True)


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def cnb_headers(token):
    return {
        "Accept": "application/json",
        "Authorization": f"Bearer {token}",
        "Content-Type": "application/json",
    }


# ===================== GitHub =====================

def github_headers(gh_token=""):
    h = {"Accept": "application/vnd.github+json", "User-Agent": "TrustNTE-Publisher/1.0"}
    if gh_token:
        h["Authorization"] = f"Bearer {gh_token}"
    return h


def get_github_release(gh_repo, gh_token, version=None):
    if version:
        url = f"{GITHUB_API}/repos/{gh_repo}/releases/tags/v{version}"
    else:
        url = f"{GITHUB_API}/repos/{gh_repo}/releases/latest"
    r = requests.get(url, headers=github_headers(gh_token), timeout=30)
    r.raise_for_status()
    return r.json()


def pick_release_assets(release, version):
    """只认完整更新包 zip 和安装包 exe，其它资产一律不同步到 CNB Release。"""
    zip_name = f"TrustNTE_v{version}.zip"
    zip_asset = None
    exe_asset = None
    for a in release.get("assets", []):
        name = a.get("name", "")
        if name == zip_name:
            zip_asset = a
        elif name.lower().endswith(".exe") and "installer" in name.lower():
            exe_asset = a
    if zip_asset is None:
        raise SystemExit(f"GitHub Release v{version} 中找不到完整包 {zip_name}")
    return zip_asset, exe_asset


def download_file(url, dest, token="", label="", timeout=1800):
    headers = {"User-Agent": "TrustNTE-Publisher/1.0"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    log(f"下载 {label or os.path.basename(dest)} ...")
    with requests.get(url, headers=headers, stream=True, timeout=timeout, allow_redirects=True) as r:
        r.raise_for_status()
        total = int(r.headers.get("content-length") or 0)
        done = 0
        last_report = -1
        with open(dest, "wb") as f:
            for chunk in r.iter_content(chunk_size=1024 * 512):
                if not chunk:
                    continue
                f.write(chunk)
                done += len(chunk)
                mb = done // (1024 * 1024)
                if total and (mb // 32) != last_report:
                    last_report = mb // 32
                    log(f"  {mb}MB / {total // (1024 * 1024)}MB")
    log(f"下载完成：{dest}（{os.path.getsize(dest) / 1024 / 1024:.1f}MB）")


# ===================== CNB Releases =====================

def find_cnb_release(token, cnb_repo, tag_name):
    r = requests.get(f"{CNB_API}/{cnb_repo}/-/releases", headers=cnb_headers(token), timeout=30)
    if not r.ok:
        log(f"列出 CNB Release 失败: HTTP {r.status_code} {r.text[:200]}")
        return None
    releases = r.json()
    if isinstance(releases, dict):
        releases = releases.get("data") or releases.get("items") or []
    for rel in releases:
        if rel.get("tag_name") == tag_name:
            return rel
    return None


def ensure_cnb_tag(token, cnb_repo, tag_name):
    r = requests.post(
        f"{CNB_API}/{cnb_repo}/-/git/tags",
        headers=cnb_headers(token),
        json={"name": tag_name, "message": f"release {tag_name}", "target": "main"},
        timeout=30,
    )
    if not r.ok:
        log(f"CNB tag {tag_name} 已存在或创建失败: HTTP {r.status_code} {r.text[:150]}")


def get_or_create_cnb_release(token, cnb_repo, tag_name, name, body):
    ensure_cnb_tag(token, cnb_repo, tag_name)
    rel = find_cnb_release(token, cnb_repo, tag_name)
    if rel:
        return rel
    r = requests.post(
        f"{CNB_API}/{cnb_repo}/-/releases",
        headers=cnb_headers(token),
        json={"tag_name": tag_name, "name": name, "body": body},
        timeout=30,
    )
    if r.ok:
        rel = r.json()
        log(f"CNB Release 创建成功: id={rel.get('id')} tag={tag_name}")
        return rel
    rel = find_cnb_release(token, cnb_repo, tag_name)
    if rel:
        return rel
    raise SystemExit(f"创建 CNB Release 失败: HTTP {r.status_code} {r.text[:300]}")


def upload_cnb_asset(token, cnb_repo, release_id, file_path):
    name = os.path.basename(file_path)
    size = os.path.getsize(file_path)
    r = requests.post(
        f"{CNB_API}/{cnb_repo}/-/releases/{release_id}/asset-upload-url",
        headers=cnb_headers(token),
        json={"asset_name": name, "overwrite": True, "size": size},
        timeout=60,
    )
    if not r.ok:
        raise SystemExit(f"申请上传地址失败 [{name}]: HTTP {r.status_code} {r.text[:300]}")
    info = r.json()
    upload_url = info.get("upload_url")
    if not upload_url:
        raise SystemExit(f"申请上传地址响应缺少 upload_url: {str(info)[:300]}")
    log(f"上传 {name}（{size / 1024 / 1024:.1f}MB）到 CNB Releases ...")
    with open(file_path, "rb") as f:
        put = requests.put(upload_url, data=f, timeout=3600)
    if not put.ok:
        raise SystemExit(f"上传失败 [{name}]: HTTP {put.status_code} {put.text[:300]}")
    verify_url = info.get("verify_url")
    if verify_url:
        v = requests.post(verify_url, headers=cnb_headers(token), timeout=120)
        if not v.ok:
            raise SystemExit(f"确认上传失败 [{name}]: HTTP {v.status_code} {v.text[:300]}")
    log(f"上传完成：{name}")


def sync_release_assets(token, cnb_repo, release, assets, tmp_dir, gh_token):
    """把完整包 zip 与安装包 exe 同步到 CNB Release；返回本地 zip 路径。"""
    rel = get_or_create_cnb_release(
        token, cnb_repo, release["tag_name"],
        release.get("name") or release["tag_name"], release.get("body") or "")
    release_id = rel.get("id")
    if release_id is None:
        raise SystemExit(f"CNB Release 响应缺少 id: {str(rel)[:200]}")

    existing = {}
    rel2 = find_cnb_release(token, cnb_repo, release["tag_name"])
    if rel2:
        existing = {a.get("name"): a for a in rel2.get("assets", []) if a.get("name")}

    zip_path = None
    for asset in assets:
        if asset is None:
            continue
        name = asset["name"]
        pre = existing.get(name)
        if pre and int(pre.get("size") or pre.get("size_bytes") or 0) == int(asset.get("size") or 0) > 0:
            log(f"CNB Release 已存在资产，跳过上传：{name}")
            continue
        local = os.path.join(tmp_dir, name)
        download_file(asset["browser_download_url"], local, token=gh_token, label=name)
        upload_cnb_asset(token, cnb_repo, release_id, local)
        if name == assets[0]["name"]:
            zip_path = local
    return rel, zip_path


# ===================== 清单生成与分支操作 =====================

def extract_and_hash(zip_path, extract_dir):
    """解压完整包并返回 {rel_path: (size, sha256)}，排除更新器跳过规则的文件。"""
    with zipfile.ZipFile(zip_path) as zf:
        zf.extractall(extract_dir)
    files = {}
    for root, dirs, names in os.walk(extract_dir):
        for fn in names:
            full = os.path.join(root, fn)
            rel = os.path.relpath(full, extract_dir).replace("\\", "/")
            parts = rel.split("/")
            if len(parts) > 1 and parts[0].lower() in SKIP_DIR_NAMES:
                continue
            if parts[-1].lower() in SKIP_FILE_NAMES:
                continue
            if parts[-1].lower().endswith(".pdb"):
                continue
            if parts[-1].startswith("."):
                continue
            files[rel] = (os.path.getsize(full), sha256_file(full))
    return files


def git(args, cwd, check=True):
    env = dict(os.environ)
    env["GIT_TERMINAL_PROMPT"] = "0"
    # 清单通道必须按字节原样托管：禁止 Windows 全局 core.autocrlf 在入库时改写文本文件换行，
    # 否则玩家下载到的 runtimeconfig 等文本文件哈希与清单不一致会校验失败
    env["GIT_CONFIG_COUNT"] = "1"
    env["GIT_CONFIG_KEY_0"] = "core.autocrlf"
    env["GIT_CONFIG_VALUE_0"] = "false"
    r = subprocess.run(["git"] + args, cwd=cwd, env=env, capture_output=True, text=True)
    if check and r.returncode != 0:
        log(f"git {' '.join(args[:2])} 失败: {r.stderr.strip()[:500]}")
        raise SystemExit(1)
    return r


def repo_url(token, cnb_repo):
    return f"https://cnb:{urllib.parse.quote(token, safe='')}@cnb.cool/{cnb_repo}.git"


def branch_exists(url, branch):
    r = git(["ls-remote", "--heads", url, branch], cwd=None, check=False)
    return r.returncode == 0 and bool(r.stdout.strip())


def open_updates_worktree(token, cnb_repo, work_dir):
    url = repo_url(token, cnb_repo)
    if branch_exists(url, "updates"):
        log("克隆 updates 分支 ...")
        git(["clone", "--depth", "1", "--branch", "updates", url, work_dir], cwd=None)
    else:
        log("updates 分支不存在，初始化 orphan 分支 ...")
        os.makedirs(work_dir, exist_ok=True)
        git(["init", "-q"], cwd=work_dir)
        git(["checkout", "-q", "--orphan", "updates"], cwd=work_dir)
        git(["remote", "add", "origin", url], cwd=work_dir)
    git(["config", "user.name", "TrustNTE Bot"], cwd=work_dir)
    git(["config", "user.email", "TrustNTE@users.noreply.github.com"], cwd=work_dir)
    git(["config", "core.autocrlf", "false"], cwd=work_dir)
    git(["config", "core.safecrlf", "false"], cwd=work_dir)
    attrs = os.path.join(work_dir, ".gitattributes")
    if not os.path.exists(attrs):
        with open(attrs, "w", encoding="utf-8", newline="\n") as f:
            f.write("* -text\n")
    return url


def commit_and_push(work_dir, branch, message):
    git(["add", "-A"], cwd=work_dir)
    r = git(["diff", "--cached", "--quiet"], cwd=work_dir, check=False)
    if r.returncode == 0:
        log("工作区无变化，不产生新提交")
    else:
        git(["commit", "-q", "-m", message], cwd=work_dir)
        log(f"已提交：{message}")
    for attempt in range(3):
        r = git(["push", "-q", "origin", f"HEAD:refs/heads/{branch}"], cwd=work_dir, check=False)
        if r.returncode == 0:
            break
        log(f"push 失败（第 {attempt + 1} 次）：{r.stderr.strip()[:300]}")
        if branch == "main":
            git(["pull", "-q", "--rebase", "origin", "main"], cwd=work_dir, check=False)
        else:
            git(["pull", "-q", "--rebase", "origin", "updates"], cwd=work_dir, check=False)
    else:
        raise SystemExit(f"推送到 {branch} 分支失败")
    sha = git(["rev-parse", "HEAD"], cwd=work_dir).stdout.strip()
    return sha


def file_url(cnb_repo, version, rel_path):
    return (f"{CNB_WEB}/{cnb_repo}/-/git/raw/updates/v{version}/files/"
            f"{urllib.parse.quote(rel_path, safe='/')}")


def build_manifest(upd_dir, extract_dir, files, prev_manifest, version, full_info, cnb_repo):
    """按上一版清单做文件级 diff：只复制变化文件进 updates 分支，未变化条目沿用旧 URL。"""
    prev_map = {}
    if prev_manifest:
        for f in prev_manifest.get("files", []):
            if f.get("path"):
                prev_map[f["path"]] = f

    entries = []
    changed = 0
    reused = 0
    for rel in sorted(files.keys()):
        size, sha = files[rel]
        prev = prev_map.get(rel)
        if prev and prev.get("sha256") == sha and prev.get("size") == size:
            entry = dict(prev)
            entry.setdefault("url", "")
            if entry.get("url") is None:
                entry["url"] = ""
            entries.append(entry)
            reused += 1
            continue

        src = os.path.join(extract_dir, rel.replace("/", os.sep))
        dst = os.path.join(upd_dir, "v" + version, "files", rel.replace("/", os.sep))
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        # 始终覆盖：工作树里的旧副本可能被 autocrlf 改写过换行，必须用完整包里的原始字节
        shutil.copy2(src, dst)
        entries.append({
            "path": rel,
            "size": size,
            "sha256": sha,
            "url": file_url(cnb_repo, version, rel),
        })
        changed += 1

    removed = sum(1 for p in prev_map if p not in files)
    manifest = {
        "version": version,
        "full": full_info,
        "files": entries,
    }
    manifest_path = os.path.join(upd_dir, "files.json")
    with open(manifest_path, "w", encoding="utf-8", newline="\n") as f:
        json.dump(manifest, f, ensure_ascii=False, indent=1)
        f.write("\n")
    log(f"清单生成：共 {len(entries)} 个文件，变化 {changed} 个，沿用 {reused} 个，删除 {removed} 个")
    return manifest_path


def update_notice(main_dir, version, zip_sha, zip_size, manifest_url, manifest_sha,
                  cnb_repo, gh_repo, release_body):
    notice_path = os.path.join(main_dir, "notice.json")
    with open(notice_path, "r", encoding="utf-8") as f:
        data = json.load(f)

    cnb_tpl = f"{CNB_WEB}/{cnb_repo}/-/releases/download/v{{version}}/TrustNTE_v{{version}}.zip"
    gh_tpl = f"https://github.com/{gh_repo}/releases/download/v{{version}}/TrustNTE_v{{version}}.zip"
    data["version"] = version
    data["download_url_template"] = cnb_tpl
    urls = data.get("download_urls") if isinstance(data.get("download_urls"), dict) else {}
    urls["cnb"] = cnb_tpl
    urls["github"] = gh_tpl
    data["download_urls"] = urls
    data.setdefault("sha256", {})[version] = zip_sha
    data["manifest"] = {"url": manifest_url, "sha256": manifest_sha}
    data.pop("code_diff", None)
    data.pop("resource", None)
    if release_body and release_body.strip():
        data["release_note"] = release_body.strip()

    with open(notice_path, "w", encoding="utf-8", newline="\n") as f:
        json.dump(data, f, ensure_ascii=False, indent=2)
        f.write("\n")
    log(f"notice.json 已更新：version={version}, manifest={manifest_url}")


def fetch_cnb_notice(cnb_repo):
    url = f"{CNB_WEB}/{cnb_repo}/-/git/raw/main/notice.json"
    try:
        r = requests.get(url, timeout=20, headers={"User-Agent": "TrustNTE-Publisher/1.0"})
        if r.ok:
            return r.json()
    except Exception:
        pass
    return None


def prepare_zip_from_cnb_or_github(token, cnb_repo, release, zip_asset, local_zip, tmp_dir, gh_token):
    """拿到本地完整包 zip：上传阶段下载过就直接用，否则优先从 CNB Release 下载（更快）。"""
    if local_zip and os.path.exists(local_zip):
        return local_zip
    dest = os.path.join(tmp_dir, zip_asset["name"])
    tag = release["tag_name"]
    cnb_url = f"{CNB_WEB}/{cnb_repo}/-/releases/download/{tag}/{zip_asset['name']}"
    try:
        download_file(cnb_url, dest, label=zip_asset["name"])
        return dest
    except Exception as ex:
        log(f"从 CNB 下载完整包失败，改用 GitHub：{ex}")
    download_file(zip_asset["browser_download_url"], dest, token=gh_token, label=zip_asset["name"])
    return dest


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--cnb-token", default=os.environ.get("CNB_TOKEN", ""))
    p.add_argument("--github-token", default=os.environ.get("GITHUB_TOKEN", ""))
    p.add_argument("--cnb-repo", default="TrustNTE/TrustNTE")
    p.add_argument("--github-repo", default="TrustNTE/TrustNTE")
    p.add_argument("--version", default="")
    p.add_argument("--seed-only", action="store_true",
                   help="只根据指定版本完整包建立 updates 分支基线清单，不改 notice.json")
    p.add_argument("--work-dir", default="")
    args = p.parse_args()

    if not args.cnb_token:
        raise SystemExit("缺少 --cnb-token")

    tmp_dir = args.work_dir or tempfile.mkdtemp(prefix="trustnte_publish_")
    os.makedirs(tmp_dir, exist_ok=True)
    extract_dir = os.path.join(tmp_dir, "extract")
    upd_dir = os.path.join(tmp_dir, "updates_repo")
    main_dir = os.path.join(tmp_dir, "main_repo")
    log(f"工作目录：{tmp_dir}")

    # ---- 解析版本 ----
    release = get_github_release(args.github_repo, args.github_token, args.version or None)
    version = args.version or release["tag_name"].lstrip("vV")
    tag = f"v{version}"
    log(f"目标版本：{version}")

    if not args.seed_only:
        notice = fetch_cnb_notice(args.cnb_repo)
        if notice and str(notice.get("version")) == version and isinstance(notice.get("manifest"), dict):
            log(f"CNB notice.json 已是 v{version} 且含 manifest，无需重复发布。")
            return

    zip_asset, exe_asset = pick_release_assets(release, version)

    # ---- 同步 CNB Release（只放 zip + exe）----
    rel, local_zip = sync_release_assets(
        args.cnb_token, args.cnb_repo, release, [zip_asset, exe_asset], tmp_dir, args.github_token)

    zip_path = prepare_zip_from_cnb_or_github(
        args.cnb_token, args.cnb_repo, release, zip_asset, local_zip, tmp_dir, args.github_token)
    zip_size = os.path.getsize(zip_path)
    zip_sha = sha256_file(zip_path)
    gh_sha = (zip_asset.get("hash_value") or zip_asset.get("sha256") or "").lower()
    if gh_sha and gh_sha != zip_sha:
        raise SystemExit(f"完整包 SHA256 与 GitHub Release 记录不一致：{zip_sha} != {gh_sha}")
    log(f"完整包 SHA256：{zip_sha}（{zip_size} 字节）")

    # ---- 解压并计算文件哈希 ----
    if os.path.exists(extract_dir):
        shutil.rmtree(extract_dir, ignore_errors=True)
    log("解压完整包并计算逐文件哈希 ...")
    files = extract_and_hash(zip_path, extract_dir)
    log(f"完整包共 {len(files)} 个可更新文件")

    full_url = None
    rel_now = find_cnb_release(args.cnb_token, args.cnb_repo, tag)
    if rel_now:
        for a in rel_now.get("assets", []):
            if a.get("name") == zip_asset["name"]:
                full_url = a.get("browser_download_url") or a.get("brower_download_url")
                break
    if not full_url:
        full_url = f"{CNB_WEB}/{args.cnb_repo}/-/releases/download/{tag}/{zip_asset['name']}"
    full_info = {"url": full_url, "sha256": zip_sha, "size": zip_size}

    # ---- updates 分支：只存变化文件 + 根目录 files.json ----
    open_updates_worktree(args.cnb_token, args.cnb_repo, upd_dir)
    prev_manifest = None
    prev_path = os.path.join(upd_dir, "files.json")
    if os.path.exists(prev_path):
        with open(prev_path, "r", encoding="utf-8") as f:
            prev_manifest = json.load(f)

    if args.seed_only:
        if prev_manifest:
            log(f"updates 分支已有基线清单 v{prev_manifest.get('version')}，跳过 seed。")
            return
        manifest = {
            "version": version,
            "full": full_info,
            "files": [
                {"path": rel, "size": files[rel][0], "sha256": files[rel][1], "url": ""}
                for rel in sorted(files.keys())
            ],
        }
        with open(prev_path, "w", encoding="utf-8", newline="\n") as f:
            json.dump(manifest, f, ensure_ascii=False, indent=1)
            f.write("\n")
        log(f"写入基线清单 v{version}（{len(manifest['files'])} 个文件，仅记录哈希不托管文件）")
        commit_and_push(upd_dir, "updates", f"updates: 建立 v{version} 基线清单")
        return

    manifest_path = build_manifest(
        upd_dir, extract_dir, files, prev_manifest, version, full_info, args.cnb_repo)
    updates_sha = commit_and_push(
        upd_dir, "updates",
        f"updates: v{version} 清单与变化文件（{len(files)} 个文件）")
    manifest_sha = sha256_file(manifest_path)
    manifest_url = f"{CNB_WEB}/{args.cnb_repo}/-/git/raw/{updates_sha}/files.json"
    log(f"清单固定地址：{manifest_url}（SHA256 {manifest_sha}）")

    # ---- 回写 main 的 notice.json ----
    url = repo_url(args.cnb_token, args.cnb_repo)
    git(["clone", "--depth", "1", "--branch", "main", url, main_dir], cwd=None)
    git(["config", "user.name", "TrustNTE Bot"], cwd=main_dir)
    git(["config", "user.email", "TrustNTE@users.noreply.github.com"], cwd=main_dir)
    git(["config", "core.autocrlf", "false"], cwd=main_dir)
    update_notice(main_dir, version, zip_sha, zip_size, manifest_url, manifest_sha,
                  args.cnb_repo, args.github_repo, release.get("body") or "")
    commit_and_push(main_dir, "main", f"chore: notice.json 更新到 {tag}")
    log("发布完成！")


if __name__ == "__main__":
    main()