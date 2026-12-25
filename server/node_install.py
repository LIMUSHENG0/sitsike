"""One-time, first-host installer. Only the authenticated local operator runs this."""
import ipaddress
import json
import os
from pathlib import Path
import re
import secrets
import socket
import ssl
import subprocess
import sys
import tempfile
import time
from urllib import request
from urllib.parse import urlsplit
import zipfile

APP = Path('/opt/sitsike-node')
CONF = Path('/etc/sitsike-node')
UNITS = Path('/etc/systemd/system')
AUTH = 18762
STATS = 18763
HYSTERIA = Path('/usr/local/bin/hysteria')
AGENT = 'sitsike-node.service'
RELAY = 'sitsike-relay.service'
FILES = ('node_agent.py', 'stream.py', 'requirements-rocky.txt')
TOKEN = re.compile(r'[A-Za-z0-9_-]{43}')
NAME = re.compile(r'[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?')


def require(test, message):
    if not test:
        raise SystemExit(message)


def host_name(host):
    require(isinstance(host, str) and len(host) <= 253 and '.' in host and
            not host.split('.')[-1].isdigit() and
            all(NAME.fullmatch(label) for label in host.split('.')), '域名格式无效。')
    return host


def parse_origin(origin):
    url = urlsplit(origin)
    host = host_name(url.hostname)
    port = url.port
    require(port is not None and 1024 <= port <= 65535 and port not in (AUTH, STATS)
            and origin == f'https://{host}:{port}', '主站 HTTPS 地址无效。')
    return port


def enroll(origin, ticket):
    parse_origin(origin)
    require(isinstance(ticket, str) and TOKEN.fullmatch(ticket), '接入票据格式无效。')
    req = request.Request(origin + '/yunqiao/api/node/enroll', data=b'{}', headers={
        'Content-Type': 'application/json', 'Authorization': 'Bearer ' + ticket})
    # No proxies, redirects, custom CAs or persistent cookies.
    opener = request.OpenerDirector()
    opener.add_handler(request.HTTPSHandler(context=ssl.create_default_context()))
    with opener.open(req, timeout=15) as response:
        require(response.status == 200, '主站拒绝接入。请检查票据是否过期或已使用。')
        body = response.read(16385)
    require(len(body) <= 16384, '主站返回数据过长。')
    return json.loads(body)


def settings(origin, answer):
    https = parse_origin(origin)
    require(isinstance(answer, dict) and answer.get('ok') is True, '节点接入未获确认。')
    node_id, port = answer['node_id'], answer['port']
    require(type(node_id) is int and node_id > 1 and type(port) is int and
            1024 <= port <= 65535 and TOKEN.fullmatch(answer['token']), '节点参数无效。')
    host = host_name(answer['host'])
    ip = ipaddress.IPv4Address(answer['address'])
    require(isinstance(answer['address'], str) and ip.is_global and not ip.is_reserved
            and not ip.is_multicast, '请使用可公开路由的 IPv4 地址。')
    secret = secrets.token_urlsafe(40)
    agent = dict(origin=origin, node_id=node_id, host=host, port=port,
                 https_port=https, auth_port=AUTH, stats_port=STATS,
                 stats_secret=secret, token=answer['token'])
    deny = ['0.0.0.0/8', '10.0.0.0/8', '100.64.0.0/10', '127.0.0.0/8',
            '169.254.0.0/16', '172.16.0.0/12', '192.168.0.0/16', '224.0.0.0/4',
            '240.0.0.0/4', '::/128', '::1/128', 'fe80::/10', 'fc00::/7',
            'ff00::/8', str(ip)]
    relay = {
        'listen': f':{port}',
        'tls': {'sniGuard': 'strict'},  # The launcher injects credential paths.
        'auth': {'type': 'http', 'http': {
            'url': f'http://127.0.0.1:{AUTH}/authenticate'}},
        'trafficStats': {'listen': f'127.0.0.1:{STATS}', 'secret': secret},
        'bandwidth': {'up': '60 mbps', 'down': '10 mbps'},
        'acl': {'inline': [f'reject({n})' for n in deny] +
                ['reject(all, tcp/25)', 'reject(all, tcp/465)', 'reject(all, tcp/587)']},
    }
    return agent, relay


def unit(relay):
    name = 'relay' if relay else 'node'
    config = 'relay.json' if relay else 'agent.json'
    dependencies = (f'After={AGENT}\nBindsTo={AGENT}\nPartOf={AGENT}'
                    if relay else f'After=network-online.target\nWants=network-online.target {RELAY}')
    runtime = ('RuntimeDirectory=sitsike-relay\nRuntimeDirectoryMode=0700'
               if relay else 'StateDirectory=sitsike-node\nStateDirectoryMode=0700')
    return f'''[Unit]
Description=sitsike {name}
{dependencies}

[Service]
DynamicUser=yes
User=sitsike-{name}
{runtime}
WorkingDirectory={APP}
LoadCredential={config}:{CONF}/{config}
LoadCredential=fullchain.pem:{CONF}/fullchain.pem
LoadCredential=privkey.pem:{CONF}/privkey.pem
ExecStart={APP}/venv/bin/python -E -s -B {APP}/node_agent.py{' relay' if relay else ''}
NoNewPrivileges=true
ProtectHome=true
PrivateTmp=true
ProtectSystem=strict
PrivateDevices=true
UMask=0077
LimitNOFILE=32768
LimitCORE=0
Restart=on-failure
RestartSec=4

[Install]
WantedBy=multi-user.target
'''


def run(*args, timeout=30):
    return subprocess.run(args, check=True, timeout=timeout, stdin=subprocess.DEVNULL,
                          stdout=subprocess.PIPE, stderr=subprocess.STDOUT).stdout


def missing_service(name):
    # systemctl can return 4 even when --value successfully prints not-found.
    result = subprocess.run(['systemctl', 'show', '-p', 'LoadState', '--value', name],
                            timeout=10, stdin=subprocess.DEVNULL,
                            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
    return result.returncode in (0, 4) and result.stdout.strip() == b'not-found'


def trusted(path):
    info = path.stat()
    require(path.is_file() and info.st_uid == 0 and not info.st_mode & 0o022,
            '依赖文件和证书必须由 root 持有，其他用户不可写。')


def accessible(path, execute=False):
    """Dynamic service users have neither the installer's uid nor its groups."""
    needed = 0o005 if execute else 0o004
    require(path.stat().st_mode & needed == needed and
            all(p.stat().st_mode & 0o001 for p in path.parents),
            f'服务用户无法读取或执行 {path}。请核对文件及上级目录权限。')


def free_port(host, port, kind=socket.SOCK_STREAM):
    with socket.socket(socket.AF_INET, kind) as handle:
        handle.bind((host, port))


def preflight():
    require(sys.platform == 'linux' and os.geteuid() == 0 and sys.version_info[:2] == (3, 11)
            and Path('/run/systemd/system').is_dir(), '需要 systemd、root 和 Python 3.11。')
    import pwd
    import grp
    for path in (APP, CONF, UNITS / AGENT, UNITS / RELAY, Path('/var/lib/sitsike-node'),
                 Path('/var/lib/private/sitsike-node')):
        require(not os.path.lexists(path), f'{path} 已存在。安装器不会覆盖已有服务。')
    for lookup in (pwd.getpwnam, grp.getgrnam):
        for name in ('sitsike-node', 'sitsike-relay'):
            try:
                lookup(name)
            except KeyError:
                continue
            raise SystemExit('节点专用的动态账号名称已被占用。')
    require(int(run('systemctl', '--version').split()[1]) >= 247, '需要支持 LoadCredential 的 systemd。')
    for service in (AGENT, RELAY):
        require(missing_service(service), '检测到已有同名服务或无法检查服务状态。')
    require(HYSTERIA.is_file() and os.access(HYSTERIA, os.X_OK),
            '请先核验并安装 /usr/local/bin/hysteria。')
    trusted(HYSTERIA)
    accessible(HYSTERIA, True)
    require(re.search(rb'\bv?2\.\d+\.\d+', run(HYSTERIA, 'version')), '需要 Hysteria 2。')
    free_port('127.0.0.1', AUTH)
    free_port('127.0.0.1', STATS)
    run('/usr/bin/openssl', 'version')


def write(path, data, mode=0o600):
    with path.open('xb') as handle:
        handle.write(data)
        os.fchmod(handle.fileno(), mode)


def prepare_app(staging):
    # Zipapp was hash-checked before execution. Never extract arbitrary paths.
    with zipfile.ZipFile(sys.argv[0]) as archive:
        for filename in FILES:
            write(staging / filename, archive.read(filename), 0o644)
    python = staging / 'venv/bin/python'
    run(sys.executable, '-I', '-m', 'venv', staging / 'venv', timeout=120)
    run(python, '-I', '-m', 'pip', '--isolated', '--disable-pip-version-check',
        'install', '--no-cache-dir', '--only-binary=:all:', '--no-deps',
        '-r', staging / 'requirements-rocky.txt', timeout=300)
    run(python, '-I', '-m', 'pip', '--isolated', '--disable-pip-version-check', 'check')
    run(python, '-I', '-c', 'import aiohttp')
    run(python, '-I', '-m', 'py_compile', staging / 'node_agent.py', staging / 'stream.py')
    staging.chmod(0o755)


def certificates(host, target):
    source = Path('/etc/letsencrypt/live') / host_name(host)
    for name in ('fullchain.pem', 'privkey.pem'):
        trusted(source / name)
        write(target / name, (source / name).read_bytes())
    cert, key = target / 'fullchain.pem', target / 'privkey.pem'
    ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER).load_cert_chain(cert, key, password=b'')
    run('/usr/bin/openssl', 'x509', '-in', cert, '-noout', '-checkend', '86400')
    run('/usr/bin/openssl', 'verify', '-purpose', 'sslserver', '-verify_hostname',
        host, '-untrusted', cert, cert)


def install(origin, enrollment_token):
    """Root-only one-shot installer. Never replace an existing deployment."""
    previous = os.umask(0o022)
    stage = '检查运行环境'
    try:
        parse_origin(origin)
        preflight()
        free_port('0.0.0.0', parse_origin(origin))
        with tempfile.TemporaryDirectory(dir='/opt') as app_stage, \
                tempfile.TemporaryDirectory(dir='/etc') as conf_stage:
            app, conf = Path(app_stage) / 'app', Path(conf_stage) / 'conf'
            app.mkdir()
            conf.mkdir(mode=0o700)
            stage = '在独立环境安装锁定的 Python 依赖'
            prepare_app(app)
            stage = '提交一次性票据'
            agent, relay = settings(origin, enroll(origin, enrollment_token))
            stage = '核验节点证书和 UDP 端口'
            free_port('0.0.0.0', agent['port'], socket.SOCK_DGRAM)
            certificates(agent['host'], conf)
            write(conf / 'agent.json', json.dumps(agent).encode())
            write(conf / 'relay.json', json.dumps(relay).encode())
            stage = '写入专用目录和服务单元'
            require(not os.path.lexists(APP) and not os.path.lexists(CONF), '检测到已有安装。')
            app.rename(APP)
            conf.rename(CONF)
            accessible(APP / 'venv/bin/python', True)
            for name in FILES:
                accessible(APP / name)
            write(UNITS / AGENT, unit(False).encode(), 0o644)
            write(UNITS / RELAY, unit(True).encode(), 0o644)
        stage = '启动服务'
        if Path('/usr/sbin/restorecon').is_file():
            run('/usr/sbin/restorecon', '-R', APP, CONF, UNITS / AGENT, UNITS / RELAY)
        run('systemctl', 'daemon-reload')
        run('systemctl', 'enable', '--now', AGENT)
        stage = '等待主站确认首次心跳'
        for _ in range(25):
            if Path('/var/lib/sitsike-node/ready').is_file():
                run('systemctl', 'is-active', '--quiet', AGENT)
                run('systemctl', 'is-active', '--quiet', RELAY)
                print('主站已确认首次心跳，请用测试账号验证 UDP 与 TCP。')
                return
            time.sleep(1)
        raise SystemExit('服务已写入，尚未收到主站确认。请检查本机服务和网络，不要重复安装。')
    except Exception as error:
        raise SystemExit(f'{stage}失败（{type(error).__name__}）。请检查环境和本机服务状态。') from None
    finally:
        os.umask(previous)
