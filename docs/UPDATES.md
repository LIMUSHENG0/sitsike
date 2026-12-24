# 为自建服务启用在线更新

开源版默认不检查更新。需要在线更新的发行者应在受控的 Windows 发布机上操作。更新签名用于客户端核验更新清单和安装包，与 Windows Authenticode 签名相互独立。

## 首次配置

先按[构建说明](BUILD.md)填写服务信息并准备本地依赖。在安装了 Python 的发布环境中运行以下命令。

~~~powershell
python -m pip install cryptography pywin32
python -B -X utf8 ops/sign_release.py --init
~~~

首次初始化会在 `%LOCALAPPDATA%\sitsike-oss-publisher` 下创建受当前用户 DPAPI 保护的签名私钥，并将公钥写入 `src/UpdateKey.local.cs`。同一 Windows 用户在同一发布环境重新检出源码后，可再次运行初始化命令恢复公钥文件。不要把私钥或 DPAPI 文件放进 Git、安装包或服务端。请制定发布机恢复方案，丢失密钥后旧客户端无法自动信任新密钥。

## 构建和验证

新版本需要同步修改 `src/Program.cs` 的程序集版本、`installer/sitsike.iss` 的版本、`web/index.html` 的下载版本和 `release-notes.txt`。保持三段数字版本递增。先完成安装包的全部修改，再签署更新清单。

~~~powershell
python -B -X utf8 build.py
python -B -X utf8 ops/sign_release.py
$compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $compiler /nologo /platform:x64 /codepage:65001 /r:System.Web.Extensions.dll /r:System.Net.Http.dll /out:tests\Verify.exe src\Deployment.cs src\UpdateKey.cs src\UpdateKey.local.cs src\Updater.cs tests\UpdateTests.cs
.\tests\Verify.exe dist\stable.json dist\sitsike-Setup.exe
~~~

仅在每一步都成功后发布。脚本签署版本、平台、通道、更新说明、大小和 SHA-256。客户端验证签名并校验下载内容，安装前会要求用户确认。

## 发布到自建服务器

1. 将验证通过的安装包放进 `/opt/yunqiao/dist/`，按版本命名，例如 `sitsike-2.2.2.exe`。给账号服务读取权限，避免服务账号写入此目录。
2. 更新管理页中的下载版本。需要兼容无版本参数的下载时，额外提供同一安装包的 `Yunqiao-Setup.exe` 副本。
3. 最后将 `stable.json` 以同目录临时文件原子替换的方式发布。保留旧版文件供正在下载的客户端使用。
4. 使用配置相同且带原公钥的旧版测试客户端，检查发现更新、下载校验、取消和安装流程。确认无误后再面向实际用户发布。

只有部署者自己的 HTTPS 服务承载这些文件。向 GitHub 推送源码不会触发客户端更新。
