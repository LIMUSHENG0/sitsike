"""Compile a disposable derivative and exercise the real Inno desktop handlers.
No registration, external shortcuts, application launch, or access to the live profile.
Run with python -B -X utf8 tests/desktop_regression.py after packaging.
"""
import concurrent.futures
import hashlib
import json
import os
import re
import subprocess
import time
import uuid
from pathlib import Path

tests = Path(__file__).resolve().parent
root = tests.parent
run_id = uuid.uuid4().hex[:10]
base = tests / ('desktop-' + run_id)
iscc = Path(os.environ['ProgramFiles(x86)']) / 'Inno Setup 6/ISCC.exe'
manifest = json.loads((tests / 'payload-manifest.json').read_text('utf-8-sig'))
files = {name: digest.lower() for name, digest in manifest['PayloadSHA256'].items()}
source = root / 'installer/sitsike.iss'
marker_name = '.sitsike-oss-desktop.sha256'
cases = ['ok', 'empty', 'missing', 'resolve-error', 'write-error', 'existing',
         'unchecked', 'modified', 'removed-before-uninstall', 'same-directory']

def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()

def require(value, label):
    if not value:
        raise RuntimeError(label)

def contained(path):
    return path.resolve().is_relative_to(base) and path.resolve() == path

def invoke(command, work, output):
    require(contained(work) and contained(output), 'unexpected working directory')
    tmp = work / 'tmp'
    tmp.mkdir(exist_ok=True)
    env = dict(os.environ, TMP=str(tmp), TEMP=str(tmp))
    startup = subprocess.STARTUPINFO()
    startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    startup.wShowWindow = subprocess.SW_HIDE
    with output.open('wb') as out:
        result = subprocess.run([str(x) for x in command], cwd=work, env=env,
                                creationflags=subprocess.CREATE_NO_WINDOW,
                                startupinfo=startup, stdout=out, stderr=subprocess.STDOUT, timeout=130)
    require(result.returncode == 0, f'{work.name}/{output.name} failed with {result.returncode}')
    return result.returncode

def derive():
    text = source.read_text('utf-8-sig')
    def change(a,b):
        nonlocal text
        require(text.count(a)==1, 'unexpected production source: ' + a)
        text = text.replace(a, b)
    change('AppId=sitsike.OpenSource.x64', 'AppId=sitsike.qa.'+run_id+'\nCreateUninstallRegKey=no\nUsePreviousTasks=no\nUsePreviousGroup=no\nUpdateUninstallLogAppName=no')
    change(r'Local\sitsikeOpenDesktopSingle_v2', 'Local\\sitsike.qa.'+run_id)
    change('DefaultGroupName=sitsike-oss','DefaultGroupName=sitsike-qa-'+run_id)
    change(r'DefaultDirName={localappdata}\Programs\sitsike-oss','DefaultDirName='+str(base/'fallback'))
    change(r'OutputDir=..\dist','OutputDir='+str(base))
    change('OutputBaseFilename=sitsike-Setup','OutputBaseFilename=isolated-setup')
    change('SetupIconFile=sitsike.ico','SetupIconFile='+str(root/'installer/sitsike.ico'))

    text = text.replace(r'..\payload',str(root/'payload')).replace('{group}',r'{app}\TestMenu')
    text = text[:text.index('[Run]')] + '[UninstallDelete]\nType: files; Name: "{app}\\'+marker_name+'"\n\n' + text[text.index('[Code]'):]
    text = text[:text.index('  if CurUninstallStep = usPostUninstall')] + 'end;\n'
    text = text.replace('var\n  RunKey, Current, Expected: String;\n','')
    change('  Result := GetShellFolderByCSIDL($0010, False);',r"""  Result := AddBackslash(ExtractFileDir(ExpandConstant('{app}'))) + 'Desktop';
  if ExtractFileName(ExtractFileDir(ExpandConstant('{app}'))) = 'empty' then Result := '';
  if ExtractFileName(ExtractFileDir(ExpandConstant('{app}'))) = 'resolve-error' then
    RaiseException('QA simulated shell lookup error');""")
    change("    SavedLink := CreateShellLink(LinkName, 'sitsike-oss',", """    if ExtractFileName(ExtractFileDir(ExpandConstant('{app}'))) = 'write-error' then
      LinkName := LinkName + '?invalid.lnk';
    SavedLink := CreateShellLink(LinkName, 'sitsike-oss',""")
    for banned in ['{localappdata}', '{userdesktop}', '{desktop}', '{group}', '[Run]', '[UninstallRun]', '[Registry]',
                   'RegDelete', 'RegQuery', 'GetShellFolderByCSIDL', 'sitsike.OpenSource.x64','sitsikeOpenDesktopSingle_v2']:
        require(banned.casefold() not in text.casefold(), 'unsafe token '+banned)
    require('if CurUninstallStep = usUninstall then RemoveOwnedDesktopLink();' in text, 'uninstall hook missing')
    require('CreateUninstallRegKey=no' in text and 'UsePreviousTasks=no' in text and 'UsePreviousAppDir=no' in text, 'isolation')
    require(all(f'DestDir: "{{app}}"' in l for l in text.splitlines() if l.startswith('Source:')), 'destination')
    require(all('"{app}\\TestMenu\\' in l for l in text.split('[Icons]')[1].split('[UninstallDelete]')[0].strip().splitlines() if l.startswith('Name:')), 'group')
    require(len(re.findall(r'(?m)^Source: ', text))==len(files)==10, 'file count')
    iss = base / 'isolated.iss'
    iss.write_text(text,'utf-8-sig')
    invoke([iscc,iss], base,base/'compiler.log')

def scenario(name):
    case = base / name
    case.mkdir()
    app = case / 'App'
    desktop = case / 'Desktop'
    link = desktop / 'sitsike-oss.lnk'
    ownership = app / marker_name
    require(all(contained(x) for x in [app,desktop,link,ownership]),'unexpected test location')
    if name != 'missing': desktop.mkdir()
    fixture = b'QA pre-existing link placeholder'
    if name == 'existing': link.write_bytes(fixture)
    if name == 'same-directory': link.mkdir()
    flags = ['/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOCLOSEAPPLICATIONS','/NORESTARTAPPLICATIONS']
    task = '!desktopicon' if name == 'unchecked' else 'desktopicon'
    log=case/'install.log'
    setup=invoke([base/'isolated-setup.exe',*flags,'/DIR='+str(app),'/TASKS='+task,'/LOG='+str(log)],case,case/'setup.stdout')
    uninstaller=app/'unins000.exe'
    require(contained(uninstaller) and uninstaller.is_file(),'uninstaller path')
    hashes={k:sha(app/k) for k in files}
    require(hashes==files, 'payload mismatch')
    require(len(list((app/'TestMenu').glob('*.lnk')))==3, 'test menu shortcut count')
    raw=log.read_bytes()
    txt=raw.decode('utf16' if raw[:2] in [b'\xff\xfe',b'\xfe\xff'] else 'utf-8-sig', errors='replace')
    messages=[l.split('   ')[-1] for l in txt.splitlines() if any(k in l for k in ['Desktop shortcut created.', 'Desktop unavailable.', 'Existing desktop entry', 'Optional desktop shortcut skipped.'])]
    expected={'ok':'Desktop shortcut created.', 'empty':'Desktop unavailable.', 'missing':'Desktop unavailable.',
              'resolve-error':'Optional desktop shortcut skipped.', 'write-error':'Optional desktop shortcut skipped.',
              'existing':'Existing desktop entry', 'modified':'Desktop shortcut created.', 'removed-before-uninstall':'Desktop shortcut created.',
              'same-directory':'Existing desktop entry'}
    if name == 'unchecked':require(not messages,'unexpected creation attempt')
    else:require(any(expected[name] in m for m in messages), 'unexpected handler log '+repr(messages))
    if name in ('ok','modified','removed-before-uninstall'):
        require(link.is_file() and link.read_bytes()[:4]==b'L\x00\x00\x00','not a .lnk')
        require(ownership.read_text('ascii').lower()==sha(link),'wrong marker')
        if name=='modified':
            fixture=link.read_bytes()+b'QA edit'
            link.write_bytes(fixture)
        if name=='removed-before-uninstall':
            desktop.rename(case/'Desktop-moved')
    else:
        require(not ownership.exists(),'unexpected ownership')
        if name=='existing':require(link.read_bytes()==fixture,'replaced file')
        elif name=='same-directory':require(link.is_dir(),'replaced directory')
        else:require(not link.exists(),'unexpected shortcut')
    if name=='missing':require(not desktop.exists(),'unexpected folder creation')
    uninstall=invoke([uninstaller,*flags,'/LOG='+str(case/'uninstall.log')],case,case/'uninstall.stdout')
    for _ in range(80):
        if not app.exists():break
        time.sleep(.1)
    if app.exists():raise RuntimeError('application directory remained: '+str(list(app.iterdir())))
    if name in ('existing','modified'):require(link.read_bytes()==fixture,'uninstall removed unrelated entry')
    elif name=='same-directory':require(link.is_dir(),'removed directory')
    elif name=='removed-before-uninstall':require((case/'Desktop-moved/sitsike-oss.lnk').is_file(),'moved desktop touched')
    else:require(not link.exists(),'shortcut remained')
    return dict(case=name,installExit=setup,uninstallExit=uninstall,matchedFiles=len(hashes),menuItems=3,
                cleanup=True,desktopOutcome=messages or ['Task unchecked'])

if __name__=='__main__':
    require(os.name=='nt' and tests.name=='tests' and (root/'installer').is_dir() and tests.parent==root,'unexpected workspace')
    require(sha(root/'dist/sitsike-Setup.exe')==manifest['InstallerSHA256'].lower(), 'release hash')
    require(all(Path(n).name==n and sha(root/'payload'/n)==h for n,h in files.items()),'input payload')
    base.mkdir()
    print(base,flush=True)
    derive()
    print('Isolated compile OK',flush=True)
    report=dict(installerSource=sha(source),productionPackage=manifest['InstallerSHA256'],testPackage=sha(base/'isolated-setup.exe'),
                isolated=True,workspace=base.name,files=files,results=[])
    with concurrent.futures.ThreadPoolExecutor(max_workers=3) as executor:
        jobs={executor.submit(scenario,c):c for c in cases}
        for job in concurrent.futures.as_completed(jobs):
            try:row=job.result()
            except Exception as e:row=dict(case=jobs[job],error=repr(e))
            print(row,flush=True)
            report['results'].append(row)
            (base/'report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),'utf8')
    require(len(report['results'])==len(cases) and not any('error' in r for r in report['results']),'case failed; see report.json')
    (tests/'desktop-regression.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),'utf8')
    print('PASS all cases',flush=True)
