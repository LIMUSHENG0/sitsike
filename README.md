<p align="center"><img src="assets/mark.png" alt="sitsike" width="76"></p>

# sitsike

面向自建服务的 Windows 代理客户端、Web 管理面板和账号服务。用户在客户端注册，管理员在网页上开通权限、设置流量额度和到期时间。客户端首选 Hysteria 2，UDP 验证失败时可通过 TLS WebSocket 使用 TCP 备用通道。

**开源版 2.3.0** 提供源码和构建工具。仓库没有可直接使用的线路、默认管理员或共享账号。默认构建可以离线预览界面，登录与软件更新须由部署者自行配置。

![使用模拟账号展示的连接概览](docs/overview.png)

## 2.3.0 更新

- 新版管理台包含总览、用户、服务器和访问日志。单独设置上下行限速和到期时间，按用户分配在线服务器。
- 客户端新增一键切至系统全局。切换会保存配置，连接时才会应用。全局模式不会沿用其他代理遗留的绕过列表，断开后恢复原有例外。忽略系统代理的应用可选择 TUN。
- 登录和注册前需要勾选服务与隐私条款。可选的目标诊断默认关闭，详见[隐私说明](SECURITY.md)。
- 新版控制服务要求登录和注册请求提交当前条款版本。升级服务前请准备好新客户端。已连接的旧客户端可以保持主服务器会话，新登录须升级至 2.3.0。

![模拟数据展示的管理总览](docs/admin.png)

## 快速开始

在 Windows x64 上准备 Python 3.9+ 和 .NET Framework 4.8，在 PowerShell 中执行以下命令。

~~~powershell
git clone https://github.com/LIMUSHENG0/sitsike.git
Set-Location sitsike
python -B -X utf8 build.py --compile
~~~

输出为 `payload/sitsike.exe`。仅编译或预览无需下载网络内核。运行以下命令可检查客户端、代理恢复、备用通道和更新校验，并在 `tests/` 中生成演示截图。测试仅使用隔离状态、模拟接口和本机回环网络。

~~~powershell
.\tests\offline.ps1
~~~

## 部署自己的服务

1. 按[服务端部署说明](server/README.md)准备 Linux 主机、域名、TLS 证书和 Hysteria 2。初始化时在服务器本地设置管理员账号和密码。
2. 执行 `Copy-Item config/Deployment.local.cs.example src/Deployment.local.cs`，填写同一域名、服务器公网 IPv4、端口和线路名。独立出口可另填出口 IPv4。客户端会校验线路参数及出口。
3. 按[Windows 构建说明](docs/BUILD.md)在本地准备 Xray、sing-box 和两份分流数据，核对摘要后编译并打包。需要在线更新时，在首个安装包发布前配置[自己的更新签名](docs/UPDATES.md)。
4. 用户注册后，在管理面板审批并设置额度。新增节点请参考[独立服务器接入指南](docs/NODES.md)。可先用「本地代理」仅接入一个应用，确认连接和流量统计正常，再根据需求开启系统代理或 TUN。

## 功能和目录

| 目录 | 内容 |
| --- | --- |
| [src](src/) | C# 和 WPF 客户端。支持托盘常驻、系统代理、本地 HTTP 和 SOCKS5、TUN、智能分流、全局代理和自定义规则 |
| [web](web/) | 数据总览、审批、额度与有效期、双向限速、服务器接入和分配、访问记录、修改密码 |
| [server](server/) | Python、aiohttp、SQLite 账号服务，提供会话、用量统计、TCP 备用通道和更新下载接口 |
| [installer](installer/) · [ops](ops/) | Inno Setup 安装脚本与 Windows 本地更新签名工具 |
| [tests](tests/) | 离线检查、路由和 TUN 配置测试、签名校验、安装回归测试 |

开源版安装在 `%LOCALAPPDATA%\Programs\sitsike-oss`，使用独立的用户状态、托盘实例、开机启动项和更新缓存。系统代理和 TUN 会影响同一台电脑上的其他应用。详见[隐私和安全说明](SECURITY.md)。

## 许可证

原创代码按 [MIT 许可证](LICENSE) 发布。分发时请保留版权声明和许可文本。第三方组件及数据继续适用各自的许可，详见 [Xray](payload/LICENSE-Xray.txt)、[sing-box](payload/LICENSE-sing-box.txt)、[sing-box 对应源码](payload/SOURCE-sing-box.txt)和[分流数据来源](payload/LICENSE-Rules.txt)。地球插图使用 Natural Earth 1:110m 陆地数据。仓库不附带第三方可执行文件和分流数据库。
