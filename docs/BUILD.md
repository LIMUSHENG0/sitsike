# 在 Windows 上构建 sitsike-oss

以下命令在仓库根目录的 PowerShell 中运行。构建脚本只使用本地文件，不需要服务器凭据，也不会启动客户端或安装程序。

## 只编译桌面客户端

准备 Windows x64、Python 3.9 或更高版本、.NET Framework 4.8。脚本使用系统自带的 Framework64 C# 编译器和 WPF 程序集。若找不到编译器，请检查 Windows 的 .NET Framework 组件。

~~~powershell
python -B -X utf8 build.py --compile
~~~

生成文件为 `payload/sitsike.exe`。此步骤不需要代理内核、路由数据、签名密钥或 Inno Setup。源码默认保留示例地址，供离线编译和界面检查使用。登录、连接和在线更新需要配置自建服务。

## 配置自己的发行版

1. 复制 `config/Deployment.local.cs.example` 到 `src/Deployment.local.cs`。填写服务域名、公网 IPv4、出站 IPv4、HTTPS 端口、UDP 端口和线路名。若出站地址与服务地址相同，可将出站地址留空。
2. 如需在线更新，在专用发布环境中准备 `cryptography` 和 `pywin32`，首次运行 `python -B -X utf8 ops/sign_release.py --init`，生成本地签名密钥和 `src/UpdateKey.local.cs`。请妥善保管这套密钥，以便后续版本沿用。无需在线更新时跳过这一步。
3. 重新编译。构建会包含 `src/` 下所有 C# 文件，编入的域名和公钥对所有拿到程序的人可见。服务器密码、管理员账号、节点凭据、签名私钥和会话令牌均不应写入客户端。请保留 Git 对本地配置与构建产物的忽略规则。

## 准备安装包依赖

在仓库外新建一个依赖目录。下表列出当前构建锁定的上游版本。请从对应版本下载，核验上游发布的校验信息，再将两个 Windows x64 压缩包中的程序和两份原始规则放到该目录的同一层。

| 上游发布页 | 需要的文件 | 用途 |
| --- | --- | --- |
| [XTLS/Xray-core v26.11.9](https://github.com/XTLS/Xray-core/releases/tag/v26.11.9) | xray.exe | Windows 64 位代理内核 |
| [SagerNet/sing-box v1.14.9](https://github.com/SagerNet/sing-box/releases/tag/v1.14.9) | sing-box.exe | Windows amd64 虚拟网卡组件 |
| [v2fly/domain-list-community 20261221094014](https://github.com/v2fly/domain-list-community/releases/tag/20261221094014) | dlc.dat | 域名列表 |
| [Loyalsoldier/geoip 202612170015](https://github.com/Loyalsoldier/geoip/releases/tag/202612170015) | geoip-only-cn-private.dat | IP 地址列表 |

~~~powershell
$deps = Join-Path $HOME 'sitsike-deps'
python -B -X utf8 build.py --prepare $deps
~~~

`--prepare` 对照 `build.py` 内的 `PINNED` 和 `RULE_SOURCES` 核验 SHA-256，只提取两份规则中完整的 CN 记录，再核验输出。也可以提供上次构建已通过校验的 `geosite.dat` 和 `geoip.dat`。如果同时提供原始文件和提取结果，优先验证原始文件。请勿把完整的 GeoIP 或 GeoSite 文件直接改名使用。

只有四项全部校验通过才会写入 `payload/`。若校验失败，检查版本、架构和下载文件，避免直接用失败文件的摘要替换锁定值。更换上游版本时，同时复核 `payload/` 中的许可证、源码位置、规则来源和版本声明。

## 生成安装包

使用 Inno Setup 6 的近期版本，在默认位置安装并确认存在 `%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe`。安装界面复用编译器内置的 Default.isl，常用页面在脚本中提供中文文案，少数系统提示保留英文。

~~~powershell
python -B -X utf8 build.py
~~~

默认命令重新编译并生成 `dist/sitsike-Setup.exe`。已有最新客户端时也可直接运行 `python -B -X utf8 build.py --pack`。打包前会核对安装脚本中的十项文件清单及依赖摘要，成功后写入本机测试清单 `tests/payload-manifest.json`。

默认安装位置为 `%LOCALAPPDATA%\Programs\sitsike-oss`，用户状态存入 `%LOCALAPPDATA%\sitsike-oss\State`。开源版使用独立的应用标识、开始菜单、桌面快捷方式、互斥锁和启动项。系统代理和虚拟网卡仍会影响其他应用，联网测试建议使用独立的 Windows 测试环境。

## 验证

- `python -B -X utf8 build.py --test` 只编译 `payload/QA.exe`，不会执行测试。
- 打包后运行 `python -B -X utf8 tests/desktop_regression.py` 可在测试子目录中构建并实际安装、卸载隔离版。它将开始菜单和桌面重定向到测试目录，覆盖桌面缺失、快捷方式冲突等场景。结果保存在 `tests/desktop-regression.json`。
- `tests/InstallCheck.ps1` 会执行真实安装和卸载，期间写入当前用户的卸载注册项。请仅在无现有安装或用户状态的临时 Windows 测试账户中运行。
