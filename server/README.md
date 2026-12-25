# sitsike 服务端

账号服务和管理网页由 Python 提供，SQLite 保存用户、配额和会话。Hysteria 2 提供 UDP 连接。TCP 备用通道通过同一 HTTPS 端口的 `/yunqiao/api/stream` 转发到本机 Hysteria 2，共用账号和流量统计。服务名、目录及协议路径沿用 `yunqiao`。

## 新服务器准备

以下示例面向使用 systemd 的 Linux，按 Rocky Linux 的路径编写。需要 Python 3.11、venv、pip、OpenSSL、系统 CA 证书和 Hysteria 2。自行从可信渠道取得与服务器架构匹配的 Hysteria 2 可执行文件，核验后安装到 `/usr/local/bin/hysteria`。准备指向服务器公网 IPv4 的域名和有效的受信任 TLS 证书。此示例直接提供 HTTPS，默认使用 TCP 2087 和 UDP 54501。

在**全新主机**上以 root 从已检查且只有 root 能修改的仓库根目录执行。已有安装请先备份并按升级流程处理，跳过以下初始化步骤。

```bash
set -eu
groupadd --system yqtls
useradd --system --user-group --no-create-home --shell /sbin/nologin yunqiao
useradd --system --user-group --no-create-home --shell /sbin/nologin yqrelay
install -d -o root -g yqtls -m 0750 /etc/yunqiao
install -d -o yunqiao -g yunqiao -m 0700 /var/lib/yunqiao
install -d -m 0755 /opt/yunqiao/{server,web}
install -m 0644 server/*.py server/requirements-rocky.txt /opt/yunqiao/server/
install -m 0644 web/index.html web/admin.css web/admin.js /opt/yunqiao/web/
install -m 0644 server/*.service server/*.timer /etc/systemd/system/
python3.11 -m venv /opt/yunqiao/venv
/opt/yunqiao/venv/bin/python -m pip install -r /opt/yunqiao/server/requirements-rocky.txt
```

## 证书与初始化

下例按 Certbot 的目录布局复制完整证书链和私钥。将示例域名改为你拥有的域名。私钥须能由服务无交互读取。两个 systemd 服务通过附加组 `yqtls` 读取证书，各自的配置文件分别由对应的服务组读取。

```bash
DOMAIN=vpn.example.com
CERT_DIR="/etc/letsencrypt/live/$DOMAIN"
install -o root -g yqtls -m 0640 "$CERT_DIR/fullchain.pem" /etc/yunqiao/fullchain.pem
install -o root -g yqtls -m 0640 "$CERT_DIR/privkey.pem" /etc/yunqiao/privkey.pem
/opt/yunqiao/venv/bin/python -B /opt/yunqiao/server/init_example.py
```

依次输入服务域名、公网 IPv4、HTTPS 端口、UDP 端口、管理员账号和两次密码。管理员账号限 3 至 32 位，首位为英文字母或数字，其余可包含点、下划线和连字符。请用密码管理器生成唯一的长密码，支持 10 至 128 个字符。脚本会验证证书与域名、有效期和私钥，随机生成统计接口密钥，并在降权后保存管理员密码的 Argon2 哈希。发现已有配置或数据库会退出。

- `/etc/yunqiao/app.json` 和 `/etc/yunqiao/relay.json` 含内部密钥。不要上传它们、证书、私钥、数据库、SQLite 日志、备份或客户端登录数据。
- `/var/lib/yunqiao/main.db` 由单个账号服务写入。备份时使用 SQLite 在线备份工具或停服备份，备份文件也需要访问控制。
- 防火墙仅按需放行对外 HTTPS 和 UDP 端口，保留你原有的管理通道。认证和统计默认使用回环 TCP 18762 和 18763，禁止对外映射。复核出口 ACL，按本机内网和云服务环境补充限制。
- 客户端应配置相同的域名、IPv4、HTTPS 和 UDP 端口。若调整 UDP 端口，同步修改 `app.json` 的 `port` 和 `relay.json` 的 `listen`。修改 HTTPS 端口需同步修改 `https_port` 和 `origin`。

## 启动与验收

```bash
systemctl daemon-reload
systemctl enable --now yunqiao.service yunqiao-relay.service
systemctl is-active yunqiao.service yunqiao-relay.service
ss -lntup
curl --fail --silent --show-error "https://$DOMAIN:2087/yunqiao/admin/" -o /dev/null
```

自定义 HTTPS 端口时替换上面的 2087。在浏览器打开相同地址并登录。用客户端注册独立测试账号，确认待审核时不能连接，管理员设置流量及有效期并开通后可以连接。检查用量、停用断开和重新登录。另用仅允许 TCP 的测试网络验证备用通道。排障可在本机运行 `journalctl -u yunqiao -u yunqiao-relay -n 80`，对外分享前先脱敏。

在线更新文件是可选项。服务从 `/opt/yunqiao/dist/` 读取 `stable.json`、`sitsike-版本号.exe` 和兼容旧客户端的 `Yunqiao-Setup.exe`。仅投放由你自己的发布流程签名并校验过的文件，签名私钥留在发布机。未部署更新文件时对应接口返回 404。

## 可选的证书同步

续期由独立的证书工具负责。默认从 `/etc/letsencrypt/live/域名` 读取续期结果，可在 `app.json` 中将 `cert_source` 设置为其他受 root 控制的绝对目录，包含同名证书和私钥。确认来源后执行以下命令。

```bash
systemctl start yunqiao-cert.service
systemctl enable --now yunqiao-cert.timer
```

同步任务只在证书内容变化时校验、切换并重启服务。重启会短暂中断连接，若服务未成功启动会尝试回退。请另行监控证书有效期和定时任务执行状态。

## 多服务器和限速

按[独立服务器接入指南](../docs/NODES.md)登记主机后，在目标服务器执行安装命令。新主机上报心跳后，才可以在用户详情中分配。限速以 Mbps 为单位，0 表示不额外设置该方向的账号上限。实际速率也受线路、节点带宽及客户端传输设置影响。只要任一方向设置了限速，账号就走 TCP 备用通道，服务器按账号共享上下行两组发送时钟。更改策略会撤销旧连接授权，用户须重新连接。

从旧版本升级时请先备份 SQLite、应用目录与服务配置。先在副本上运行迁移测试，再更新服务与客户端。启动时会自动为既有账号分配主服务器并保留原额度，初始账号限速为 0。旧客户端登录请求缺少条款版本，请同步发布带有新条款的客户端。

## 本地自测

安装依赖后在 `server/` 目录执行。测试使用内存数据库、临时目录、模拟统计和本机回环网络，无需管理员权限、真实账号或公网服务器。

```bash
python -B -m unittest -v selftest test_stream test_init test_fleet test_node_agent
```

测试覆盖注册审批、会话、配额、停用、WebSocket 转发、更新文件路由和初始化输入。真实 TLS、systemd、外部 Hysteria 2 进程与线路性能需在目标环境另行验收。
