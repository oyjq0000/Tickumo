# 刻豆 macOS 版本发布

日常开发使用 [本地构建与打包](README.md#验证与打包)。`-local.dmg` 只供本机验证，不能直接投放更新渠道。CI 只做检查并保存临时产物。以下步骤由维护者在受信任的 Mac 上执行。

## 版本与密钥

- 在 `macos/Tickumo/Info.plist` 同时递增三段数字的 `CFBundleShortVersionString` 和正整数 `CFBundleVersion`。每段最多四位，无前导零。保持 Bundle ID、Apple 签名团队和更新验证公钥不变。
- 仓库只保存 [Ed25519 公钥](Updates/update-key.pub)。对应的私钥默认位于 `~/Library/Application Support/Tickumo Release/update-ed25519.key`，文件权限 0600。保留独立的加密离线备份，禁止上传、提交或复制进应用与 CI。签名脚本会检查公私钥是否匹配。
- 无须为每次构建生成密钥。仅在建立全新、相互独立的发行渠道时，才能在没有原公钥的独立源码副本中运行 `xcrun swift macos/scripts/sign-update.swift init`。可用 `TICKUMO_RELEASE_KEY_DIR` 指定仓库外的独立密钥目录。旧客户端会拒绝更换公钥的包。丢失密钥后须安排可信的手动升级。
- 独立分支如要发行自己的应用，还需修改 `MacRelease.repository` 和 `MacRelease.feed`，使用独立的 Bundle ID、数据目录和签名身份。

## 本机固定签名

本机调试可在登录钥匙串里保留一份专用的代码签名身份。已有签名证书及配套私钥时，用 `security find-identity -p codesigning` 找到证书的 40 位十六进制指纹。自签名身份可能只出现在第一组结果中。将下面的占位值替换为指纹，在可信的仓库副本里执行。

```sh
git config --local tickumo.localSigningIdentity '<证书指纹>'
./macos/scripts/build.sh
codesign -d -r- artifacts/macos/Tickumo.app
```

只有这个仓库的命令行构建会读取该配置。脚本会校验两个架构的 Bundle ID 和签名证书，配置有误或无法签名时停止。要恢复默认临时签名，运行 `git config --local --unset tickumo.localSigningIdentity`。CI 忽略本机配置，Xcode 使用工程设置，发布脚本对副本单独签名。不要提交私钥或把本机证书设为系统信任根。

固定自签名证书可以保持签名身份，但[文件钥匙串还会检查应用的代码指纹](https://github.com/apple-oss-distributions/Security/blob/main/securityd/src/clientid.cpp#L267-L287)。切换证书、修改代码或资源后，系统可能需要重新授权。使用 Apple 签发的开发证书或 Developer ID 时，可按同一开发团队识别应用。正式分发仍需 Developer ID 和公证。

可运行 `./macos/scripts/test-local-signing.sh` 验证本机行为。脚本用随机测试账号创建临时钥匙串项目，按同一路径替换程序，检查重启、相同代码重建、临时签名对照和修改代码后的读取结果，退出时删除测试项。返回 0 表示改动代码后仍能读取，77 表示签名校验通过但改动代码后需要重新授权。其他非零值表示诊断异常。

## 构建验证

主线、拉取请求和 Mac 发布标签默认使用 Intel 的 macOS 26，并行执行两组检查。一组运行日历、CalDAV 和升级回滚测试，另一组验证 Xcode 工程，构建通用应用并检查挂载后的 DMG。在 GitHub Actions 的「macOS build and calendar tests」中手动选择 `macos-15` 或 `macos-latest`，可在 Apple 芯片上运行相同检查。该流程不发布版本。

## 本地预检

在仓库根目录运行。安装 PowerShell 可同时对照 Windows 历法、备份与日程格式。

```sh
TICKUMO_SOAK=1 ./macos/scripts/test.sh
./macos/scripts/test-update.sh
export TICKUMO_BUILD_DIR="$PWD/artifacts/macos/preview-$(plutil -extract CFBundleShortVersionString raw macos/Tickumo/Info.plist)"
./macos/scripts/build.sh
./macos/scripts/package.sh
./macos/scripts/verify-preview.sh
./macos/scripts/prepare-release.sh --rehearse "$TICKUMO_BUILD_DIR/Tickumo.app"
./macos/scripts/check-release.sh
```

`TICKUMO_SOAK=1` 逐分钟模拟 366 天，覆盖夏令时切换、跨年、草稿保留、唤醒后的刷新逻辑和 100 条重复日程。第二个脚本用一次性密钥、临时应用和两个镜像验证公钥不匹配、取消、正常替换、版本不符、禁止降级及启动失败后的恢复。

- `verify-preview.sh` 只读挂载镜像，将其中的应用复制到临时目录，逐文件比较。校验签名、资源、公钥、Bundle ID、版本、两种 Mach-O 的最低系统版本和动态库。使用复制出的程序测试 MCP。在带 Rosetta 的 Apple 芯片 Mac 上还会执行 Intel 分支。
- `prepare-release.sh --rehearse` 在临时目录对应用副本启用 Hardened Runtime、临时签名、封装并复核镜像，不使用正式凭据，不上传或生成发布文件。
- `check-release.sh` 检查 SDK、编译器、签名身份和更新密钥。使用独立的命令行构建时，完整 Xcode 的项目构建状态单列。源码、共享 Scheme、Release 设置和资源阶段均可单独核对，实际 Xcode 构建由有完整 Xcode 的 Mac 或 [CI](../.github/workflows/macos.yml) 执行。缺少证书或密钥时预检返回非零。

## 发布前联测

以下命令分别运行，可按需单独复核。

```sh
app="$TICKUMO_BUILD_DIR/Tickumo.app"
"$app/Contents/MacOS/Tickumo" --check-permissions
python3 macos/Tests/Integration/runtime.py "$app" --seconds 300
./macos/scripts/test.sh --snapshots
./macos/scripts/test-integrations.sh public
```

- 权限检查只返回通知授权状态和能否读取系统日历，不弹窗、不列出事件。人工验收时，在有权限的测试账户点「设置 → 日程 → 发送测试通知」，观察横幅、通知中心和检查结果。再用一条本地日程核对前后台送达、点击打开当天、推迟 5 分钟、删除后撤销。启用 Apple 日历，核对系统事件只读展示和撤销授权后的行为。
- 常驻测试需要图形会话。它为临时应用副本设置独立身份、离线偏好和测试目录，每 10 秒采样一次进程，轮换 500 条重复日程和暂时无法解析的文件。可按需延长 `--seconds`。进程存活和内存采样无法代替跨夜真机睡眠、唤醒及插拔外接屏检查。
- `public` 读取 GitHub 版本列表、今明两年调休和 Google 公开节假日 ICS。缺少下一年数据时，核对来源及应用的缺年提示，勿把未返回的年份标成通过。

### Intel 分支

以下命令可在装有 Rosetta 的 Apple 芯片 Mac 上运行。第一项将测试程序编译为单一 Intel 架构，第二项只对独立副本提取 Intel 程序并重新临时签名。两者都无法自动回退到原生 arm64。Rosetta 结果不能代替 Intel 真机或 macOS 13 的启动记录。

```sh
TICKUMO_TEST_ARCH=x86_64 TICKUMO_SOAK=1 ./macos/scripts/test.sh
python3 macos/Tests/Integration/runtime.py "$app" --arch x86_64 --seconds 420
```

### 隔离 CalDAV 测试

使用临时虚拟环境运行 Radicale 3，测试程序仅对随机端口的本机临时账户执行写入。完成后服务、日历和密码一并清理。先用环回 HTTP 测试应用的网络传输，再用 HTTPS 复核相同流程。仅测试会话信任为 127.0.0.1 临时签发的证书，钥匙串和系统信任不变。校验本地和第二个客户端各自发起的增删改、旧 ETag 冲突、双向删除确认。应用仍要求 HTTPS。

```sh
venv="$(mktemp -d)"
python3 -m venv "$venv"
"$venv/bin/python" -m pip install 'Radicale==3.9.4'
PATH="$venv/bin:$PATH" ./macos/scripts/test-integrations.sh dav
```

### 真实服务只读联测

在仓库外保存仅当前用户可读的临时 JSON 文件。数组中只放需要验证的测试账户。CalDAV 使用具体日历集合 URL 和应用密码，飞书使用已有日历 ID、App ID 和 App Secret。不要把凭据放进命令行、日志或仓库。

```json
[
  {"service":"CalDAV","endpoint":"https://example.invalid/calendar/","account":"test","secret":"APP_PASSWORD"},
  {"service":"飞书","endpoint":"CALENDAR_ID","account":"APP_ID","secret":"APP_SECRET"}
]
```

执行 `TICKUMO_TEST_ACCOUNTS="$HOME/.tickumo-test.json" ./macos/scripts/test-integrations.sh accounts`。仅发起 CalDAV 查询或请求飞书令牌并读取事件，不创建日历、不共享、不修改日程。该检查不接入正在运行的刻豆和连接库。结束后删除临时凭据文件。

## 手动下载的预览版

在完成本地预检后运行 `./macos/scripts/prepare-release.sh --preview "$TICKUMO_BUILD_DIR/Tickumo.app"`。脚本在单独副本上启用 Hardened Runtime 和临时签名，检查挂载后的文件和两种架构，再将 DMG 与 SHA-256 输出到 `artifacts/macos/prerelease/macos-vX.Y.Z-preview/`。此模式不使用正式更新私钥，不生成更新签名，不提交公证。

只将这些文件用于与提交一致的 `macos-vX.Y.Z-preview` 标签。用 GitHub CLI 创建发布时明确指定 `--prerelease --latest=false --verify-tag`，在下载页明确告知临时签名、未公证及从源码构建的方式。发布后复核下载文件、Windows 最新版入口和 Mac 正式更新列表。预览包不进入自动更新。后续正式版需要使用更高的三段版本号。

## XPC 预览版

此渠道适合尚未加入 Apple Developer Program 的维护者。它把第三方日历密钥的访问固定到应用内的 `TickumoVault.xpc`。首次从临时签名版切换时，用户可能需要再次允许访问。普通更新只重建主程序，沿用同一份已签名的服务。此方式不能取得 Apple 公证，不能保证通过 Gatekeeper，也不会改变通知或系统日历权限。

### 首次建立服务

使用受保护的构建机和项目专用的自签名代码签名身份。私钥保存在发布环境，避免日常开发、第三方代码、CI 和测试脚本使用该身份。不要将私钥放进仓库、压缩包或应用，不要要求下载者安装证书或调整系统信任。以下步骤与本机开发签名、正式 Developer ID 及更新签名相互独立。

```sh
export TICKUMO_PREVIEW_IDENTITY='<专用预览签名身份的 40 位证书指纹>'
vault="$HOME/Library/Application Support/Tickumo Release/vault-v1/TickumoVault.xpc"
./macos/scripts/vault.sh build "$vault"
```

这一步只运行一次。把输出的 `TICKUMO_VAULT_SHA256` 和已签名的通用服务包分别归档，校验值应保存在可信发布记录中。保留两个架构原件。不要从待验证的包临时提取校验值来作为信任依据。

### 每次发布预览版

沿用上述身份和路径，按正常流程递增应用版本和构建号。在仓库根目录运行。

```sh
export TICKUMO_VAULT_SHA256='<归档的 64 位 SHA-256>'
export TICKUMO_BUILD_DIR="$PWD/artifacts/macos/xpc-preview"
./macos/scripts/build.sh --xpc-preview "$vault"
./macos/scripts/prepare-release.sh --rehearse "$TICKUMO_BUILD_DIR/Tickumo.app"
./macos/scripts/prepare-release.sh --xpc-preview "$TICKUMO_BUILD_DIR/Tickumo.app"
```

输出目录和标签与上方手动预览渠道相同，同一版本只选一种。下载页应说明使用自签名、内置钥匙串服务、首次迁移提示和未公证状态。不会上传、生成更新签名或向用户推送。普通 `build.sh`、Xcode 和正式发行仍由主程序直接访问钥匙串。`--preview` 和 `--submit` 拒绝重新签署带 XPC 的输入。

- 两端通过 [NSXPCConnection 签名要求](https://developer.apple.com/documentation/foundation/nsxpcconnection/setcodesigningrequirement%28_%3A%29)核验对方的标识和证书。主程序另外限定服务两个架构的代码指纹。服务仅访问默认目录对应的 v1 项目，密钥留在服务内。首次打开先验证 AES-GCM 密文和连接结构，读取不会改写原文件。拒绝授权、身份不符或服务中断时暂停操作，可在「设置 → 日程 → 日历来源」重新读取。
- 旧版同签名主程序仍可调用兼容服务。服务源码或协议变更时构建会停止。审核兼容性，递增 `Vault/Info.plist` 的版本，在新目录生成服务并更新可信记录。涉及漏洞、签名泄漏或不再信任旧客户端时应重新评估旧客户端权限、证书轮换和用户凭据处置。勿为免提示延迟安全修复。
- `./macos/scripts/vault.sh typecheck` 无需证书，CI 会检查两端编译。另用独立的本机自签名**测试**身份执行 `./macos/scripts/test-vault.sh '<测试证书指纹>'`。脚本在临时源码副本中使用随机应用标识、独立目录和测试项目，禁用测试服务的钥匙串交互，制作两个 DMG，验证密文兼容、换版、拒绝异常签名、损坏恢复与清理。测试入口和测试密钥不会编入发布包。
- 自动测试中旧格式样例由测试服务预置密钥，无法模拟用户对旧版钥匙串访问控制的实际点击。分发前请在未安装开发证书的干净 Mac 上通过真实下载复核启动和跨版覆盖，在已有旧连接的测试账户验证拒绝、重试和「始终允许」。最低支持系统、Intel 真机和 Apple 芯片需分别验收。

## 为公开发行签名和公证

实际发行需要有效的 Developer ID Application 签名身份、与仓库公钥匹配的本地更新私钥，以及有权使用 Apple 公证服务的钥匙串配置。先核对发布环境。不要把 App 专用密码写进脚本或 shell 历史。可按 [Apple 公证工作流](https://developer.apple.com/documentation/security/customizing-the-notarization-workflow)在本机交互配置 `notarytool store-credentials`。

```sh
security find-identity -v -p codesigning
export IDENTITY="Developer ID Application: 证书上的名称 (TEAMID)"
export TICKUMO_NOTARY_PROFILE="TickumoNotary"
./macos/scripts/check-release.sh --notary
```

`--notary` 通过只读的 `notarytool history` 校验凭据和服务可用性，丢弃历史结果。不会上传安装包。确认版本和构建来源后，由发行负责人明确执行以下提交命令。这个命令会将最终签名镜像交给 Apple。

```sh
./macos/scripts/prepare-release.sh --submit "$TICKUMO_BUILD_DIR/Tickumo.app"
```

脚本依照 [Apple 的 Mac 分发打包说明](https://developer.apple.com/documentation/xcode/packaging-mac-software-for-distribution)在副本上启用 Hardened Runtime 并签名，再使用同一身份对外层 DMG 签名。提交前先挂载验证，只向 Apple 提交外层 DMG。状态必须为 `Accepted`，随后装订并验证票据，核对系统评估和镜像内容，最后对装订后的镜像生成 SHA-256 和 Ed25519 签名。任一步失败都不输出新发行目录。若被拒绝，请按输出的提交 ID 查询 `xcrun notarytool log`。

文件写入 `artifacts/macos/release/macos-vX.Y.Z/`，脚本拒绝覆盖同版目录，不向 GitHub 发布。旧的单参数命令不再用于生成正式包，以免误把仅公证内部应用的镜像当成正式产物。

## 发布检查表

1. 核对提交和已推送的 `macos-vX.Y.Z` 标签。Windows 继续使用根目录 `VERSION`、`v*` 及 `releases/latest`。
2. 记下 GitHub 当前 Latest，准备简短的 Mac 更新日志并将文件路径设置为 `NOTES_FILE`。用下面的命令创建草稿。下列操作会上传三个文件，须在正式发布时执行。根据 [GitHub CLI 的发布选项](https://cli.github.com/manual/gh_release_create)，显式指定 `--latest=false`。

```sh
version="$(plutil -extract CFBundleShortVersionString raw macos/Tickumo/Info.plist)"
tag="macos-v$version"
dmg="artifacts/macos/release/$tag/tickumo-$tag.dmg"
gh release create "$tag" --draft --verify-tag --latest=false \
  --title "刻豆 macOS $version" --notes-file "${NOTES_FILE:?set NOTES_FILE}" \
  "$dmg" "$dmg.sha256" "$dmg.sig"
```

3. 从草稿下载一次，使用 `shasum -a 256 -c` 核对文件，挂载镜像后验证应用签名、公证票据与首次启动。在干净账户和有旧设置的账户中分别测试。确认没有勾选「Set as the latest release」或预发布，然后再发布。复核 [Windows 最新版入口](https://github.com/oyjq0000/Tickumo/releases/latest) 没有变化。
4. 用旧 Mac 版本手动检查并确认版本、日志、文件大小、安装和重启。客户端只从最近 100 条公开记录中选最高的 Mac 正式版。三个资源必须标记为已上传，文件名与链接必须精确匹配，DMG 必须有 GitHub 返回的 SHA-256，大小不超过 96 MiB。缺少校验资料时只提供发布页入口。

## 恢复

安装时先校验 SHA-256 和 Ed25519，再只读挂载。应用在可写的同一磁盘暂存并复查，助手只在原进程退出后交换两个应用目录。新版启动失败或 30 秒内未确认就绪时会尝试还原并重新启动原版。如果系统阻止还原，保留应用旁的 `.tickumo-update-<UUID>/Tickumo.app`。先退出刻豆并核对版本、签名和备份，再手动恢复原版。更新器不会迁移或清除日程、连接和设置。
