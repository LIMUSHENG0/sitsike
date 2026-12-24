"""Local Windows signing. Never upload private material. Requires cryptography and pywin32."""
from pathlib import Path
import base64,hashlib,json,os,sys,subprocess,re
from cryptography.hazmat.primitives import serialization,hashes
from cryptography.hazmat.primitives.asymmetric import rsa,padding
import win32crypt
root=Path(__file__).resolve().parents[1]
home=Path(os.environ['LOCALAPPDATA'])/'sitsike-oss-publisher'
keyfile=home/'stable-v1.dpapi'
public=root/'src/UpdateKey.local.cs'
def b64(data):return base64.b64encode(data).decode('ascii')
def big(n):return b64(n.to_bytes((n.bit_length()+7)//8,'big'))
if sys.argv[1:] not in ([],['--init']):raise SystemExit('Usage: python ops/sign_release.py [--init]')
if not keyfile.exists():
 if sys.argv[1:]!=['--init'] or public.exists():raise SystemExit('The matching release key is not available on this Windows profile.')
 home.mkdir(exist_ok=True)
 if os.path.islink(home) or home.stat().st_file_attributes&1024:raise SystemExit('Invalid key folder')
 key=rsa.generate_private_key(public_exponent=65537,key_size=3072)
 blob=key.private_bytes(serialization.Encoding.DER,serialization.PrivateFormat.PKCS8,serialization.NoEncryption())
 protected=win32crypt.CryptProtectData(blob,'sitsike OSS stable updates',None,None,None,1)
 with keyfile.open('xb') as f:f.write(protected)
key=serialization.load_der_private_key(win32crypt.CryptUnprotectData(keyfile.read_bytes(),None,None,None,1)[1],None)
pub=key.public_key().public_numbers()
xml='<RSAKeyValue><Modulus>'+big(pub.n)+'</Modulus><Exponent>'+big(pub.e)+'</Exponent></RSAKeyValue>'
code='namespace PcLink { internal static partial class UpdateKey { static partial void SetLocalKey(ref string value) { value="'+xml+'"; } } }\n'
if sys.argv[1:]==['--init'] and not public.exists():public.write_text(code,'utf8')
if not public.is_file() or public.read_text('utf8').strip()!=code.strip():raise SystemExit('Signing key mismatch')
print('Verified public key',hashlib.sha256(xml.encode('ascii')).hexdigest()[:16])
if sys.argv[1:]==['--init']:sys.exit(0)
src=(root/'installer/sitsike.iss').read_text('utf-8-sig')
v=re.search(r'#define ProductVersion "(\d+\.\d+\.\d+)"',src)[1]
notes=(root/'release-notes.txt').read_text('utf8').strip()
exe=root/'dist/sitsike-Setup.exe'
if not 0<len(notes)<1000 or not 0<exe.stat().st_size<134217728:raise SystemExit('Invalid notes or installer size')
version=subprocess.check_output(['powershell.exe','-NoProfile','-Command',"(Get-Item -LiteralPath '.\\dist\\sitsike-Setup.exe').VersionInfo.ProductVersion"],cwd=root).decode('ascii').strip()
if version!=v:raise SystemExit('Unexpected installer version')
payload=json.dumps(dict(version=v,notes=notes,sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),size=exe.stat().st_size,channel='stable',platform='windows-x64'),ensure_ascii=False,separators=(',',':')).encode()
sig=key.sign(payload,padding.PKCS1v15(),hashes.SHA256())
key.public_key().verify(sig,payload,padding.PKCS1v15(),hashes.SHA256())
(root/'dist/stable.json').write_text(json.dumps(dict(payload=b64(payload),signature=b64(sig)),separators=(',',':')),'utf8')
print('Signed',v,exe.stat().st_size)
