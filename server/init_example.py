"""Interactive, first-time Linux setup. Never replace an existing installation."""
import getpass
import ipaddress
import json
import os
from pathlib import Path
import re
import secrets
import sys

from main import Fail, connect, password, setup, user_name
from sync_cert import validate

CONF = Path('/etc/yunqiao')
STATE = Path('/var/lib/yunqiao')
AUTH, STATS = 18762, 18763


def read_port(label, default):
    value = input(f'{label} [{default}]  ').strip() or str(default)
    if not re.fullmatch(r'[0-9]{1,5}', value) or not 1024 <= int(value) <= 65535:
        raise SystemExit('端口必须在 1024 至 65535 之间。')
    return int(value)


def settings():
    host = input('服务域名（证书覆盖的完整域名，不含协议、端口及路径）  ').strip().lower()
    labels = host.split('.')
    if (len(host) > 253 or len(labels) < 2 or labels[-1].isdigit() or
            not all(re.fullmatch(r'[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?', part)
                    for part in labels)):
        raise SystemExit('请填写有效的 ASCII 域名。')
    try:
        address = ipaddress.IPv4Address(input('服务器公网 IPv4  ').strip())
    except ValueError:
        raise SystemExit('IPv4 地址格式无效。') from None
    if not address.is_global or address.is_multicast or address.is_reserved:
        raise SystemExit('请填写可公开路由的 IPv4 单播地址。')
    https_port = read_port('HTTPS 端口', 2087)
    if https_port in (AUTH, STATS):
        raise SystemExit('HTTPS 端口与内部服务冲突。')
    port = read_port('Hysteria 2 UDP 端口', 54501)
    return dict(origin=f'https://{host}:{https_port}', https_port=https_port,
                auth_port=AUTH, stats_port=STATS, stats_secret=secrets.token_urlsafe(40),
                sni=host, port=port, address=str(address),
                cert_source=f'/etc/letsencrypt/live/{host}')


def relay_config(cfg):
    blocked = ['0.0.0.0/8', '100.64.0.0/10', '10.0.0.0/8', '127.0.0.0/8',
               '169.254.0.0/16', '172.16.0.0/12', '192.168.0.0/16', '224.0.0.0/4',
               '240.0.0.0/4', '::1/128', '::/128', 'fe80::/10', 'fc00::/7',
               'ff00::/8', cfg['address']]
    return {
        'listen': f":{cfg['port']}",
        'tls': {'cert': str(CONF / 'fullchain.pem'), 'key': str(CONF / 'privkey.pem'),
                'sniGuard': 'strict'},
        'auth': {'type': 'http', 'http': {
            'url': f"http://127.0.0.1:{cfg['auth_port']}/authenticate"}},
        'trafficStats': {'listen': f"127.0.0.1:{cfg['stats_port']}",
                         'secret': cfg['stats_secret']},
        'bandwidth': {'up': '60 mbps', 'down': '10 mbps'},
        'acl': {'inline': [f'reject({n})' for n in blocked] +
                ['reject(all, tcp/25)', 'reject(all, tcp/465)', 'reject(all, tcp/587)']},
    }


def main():
    import grp
    import pwd
    import subprocess
    import ssl

    os.umask(0o077)
    app, relay, database = CONF / 'app.json', CONF / 'relay.json', STATE / 'main.db'
    if os.getuid() != 0 or not sys.stdin.isatty() or any(
            os.path.lexists(f) for f in (app, relay, database)):
        raise SystemExit('仅供新服务器首次初始化，需 root 交互终端，目标文件必须不存在。')
    identity = pwd.getpwnam('yunqiao')
    relay_group = grp.getgrnam('yqrelay')
    tls_group = grp.getgrnam('yqtls')
    if (not STATE.is_dir() or STATE.is_symlink() or STATE.stat().st_uid != identity.pw_uid
            or STATE.stat().st_mode & 0o077):
        raise SystemExit('请按说明创建 yunqiao 专用数据库目录，权限为 0700。')
    if not CONF.is_dir() or CONF.is_symlink() or CONF.stat().st_uid != 0 or CONF.stat().st_mode & 0o022:
        raise SystemExit('配置目录必须由 root 独占写入权限。')
    for name in ('fullchain.pem', 'privkey.pem'):
        path = CONF / name
        if (not path.is_file() or path.is_symlink() or path.stat().st_uid != 0
                or path.stat().st_gid != tls_group.gr_gid or path.stat().st_mode & 0o777 != 0o640):
            raise SystemExit('请先按说明安装域名证书和私钥，属主为 root:yqtls，权限为 0640。')
    cfg = settings()
    try:
        validate(CONF, cfg['sni'])
    except (OSError, ssl.SSLError, subprocess.SubprocessError):
        raise SystemExit('证书校验失败，请检查证书链、私钥、域名及有效期。') from None
    try:
        owner = user_name(input('管理员账号（3 至 32 位）  ').strip())
        pw = password(getpass.getpass('管理员初始密码（10 至 128 个字符）  '))
        if pw != getpass.getpass('重复输入  '):
            raise SystemExit('两次输入不一致。')
    except Fail as exc:
        raise SystemExit(exc.msg) from None
    for filename, body, gid in [(app, cfg, identity.pw_gid),
                                (relay, relay_config(cfg), relay_group.gr_gid)]:
        with filename.open('x', encoding='utf-8') as f:
            json.dump(body, f, indent=2)
            os.fchown(f.fileno(), 0, gid)
            os.fchmod(f.fileno(), 0o640)
    os.setgroups([])
    os.setgid(identity.pw_gid)
    os.setuid(identity.pw_uid)
    db = connect(database)
    try:
        setup(db, owner, pw)
    finally:
        db.close()
    print('首次初始化完成。请检查服务和端口。')


if __name__ == '__main__':
    main()
