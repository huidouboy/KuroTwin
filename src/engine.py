"""库洛游戏双渠道（共享包体版）。只改本地启动器的游戏列表、界面素材及侧栏状态。"""
import base64, copy, hashlib, io, json, os, re, subprocess, sys, tempfile, zipfile
from pathlib import Path
from urllib.parse import urlsplit
P=None
ACTIVE_VERSION=None
CONF = Path('Assets/KRApp.conf')
WEB = Path('krfeapp.dat')
ICON = Path('Assets/GameIcons/haru_bilibili.ico')
STATE = Path('kr_game_cache/platform_ui_state.bin')
IDENT = 'HaruBili'
GID = 'G148B'
FIELDS = set('pkgId resId appKey serverCode gameIcon enableRoleComponent configUrl iconConfigUrl backUpConfigUrl backUpIconConfigUrl'.split())

def check(ok, message):
    if not ok:
        raise ValueError(message)

def sha(data):
    return hashlib.sha256(data).hexdigest()

def md5(data):
    return hashlib.md5(data).hexdigest()

def conv(data):
    return bytes(n ^ 99 for n in data)

def decode(data):
    return json.loads(conv(base64.b64decode(data.strip(), validate=True)).decode('utf-8-sig'))

def encode(obj):
    return base64.b64encode(conv(json.dumps(obj,ensure_ascii=False,indent=4).replace('\n','\r\n').encode()))

def readjson(path):
    return json.loads(path.read_text('utf-8-sig'))

def contents(path):
    return path.read_bytes() if path.exists() else None

def write_atomic(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as f:
        tmp=Path(f.name); f.write(data)
    try:
        os.replace(tmp, path)
    finally:
        tmp.unlink(missing_ok=True)

def check_path(path, old):
    check(not path.is_symlink() and contents(path)==old, '文件变化，请重试：'+str(path))

def replace(path, old, data):
    check_path(path, old)
    if data is None:
        path.unlink()
        return
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent,delete=False) as f:
        tmp=Path(f.name)
        f.write(data)
    try:
        check(tmp.read_bytes()==data, '写入验证失败')
        check_path(path,old)
        os.replace(tmp,path)
    finally:
        tmp.unlink(missing_ok=True)

def commit(changes):
    done=[]
    try:
        for f,old,new in changes:
            if old==new: continue
            replace(f,old,new)
            done.append((f,old,new))
            check_path(f,new)
    except BaseException:
        for f,old,new in reversed(done):
            replace(f,new,old)
        raise

def verified(root, rel, data):
    entry=readjson(root/'filechecklist.json')[str(rel)]
    return data is not None and len(data)==int(entry['size']) and md5(data)==entry['md5'].lower()

def one(obj,name,gid):
    matches=[g for g in obj['games'] if g['gameIdentity']==name or g['gameId']==gid]
    check(len(matches)==1 and matches[0]['gameIdentity']==name and matches[0]['gameId']==gid,'游戏标识已变化：'+name)
    return matches[0]

import winreg
DATA=Path('kr_game_cache/kr_game_temp.bin')
DEFAULT_CN='Punishing Gray Raven Game'
DEFAULT_B='Punishing Gray Raven bilibili Game'
CHANNEL_HASH='6e664e23831dc0d08add4177450de55c120f0a9fc895864156a635be9dae7f39'
CHANNEL_DATA='ewogICJhcHBLZXkiOiAicTdMbTJYdjlQejRSYUs4dE55NUJjSDNXc0Y2RWpEMEciLAogICJiYWNrVXBDb25maWdVcmwiOiAiaHR0cHM6Ly9wcm9kLXZvbGNkbi1nYW1lc3RhcnRlci5rdXJvZ2FtZS54eXovbGF1bmNoZXIvZ2FtZS8xMDAxMV9xN0xtMlh2OVB6NFJhSzh0Tnk1QmNIM1dzRjZFakQwRy9HMTQ4L2JpbGliaWxpL2luZGV4Lmpzb24iLAogICJiYWNrVXBJY29uQ29uZmlnVXJsIjogImh0dHBzOi8vcHJvZC12b2xjZG4tZ2FtZXN0YXJ0ZXIua3Vyb2dhbWUueHl6L2xhdW5jaGVyL2dhbWUvMTAwMTFfcTdMbTJYdjlQejRSYUs4dE55NUJjSDNXc0Y2RWpEMEcvRzE0OC9iaWxpYmlsaS9pY29uLmpzb24iLAogICJjb25maWdVcmwiOiAiaHR0cHM6Ly9wcm9kLWNuLWFsaWNkbi1nYW1lc3RhcnRlci5rdXJvZ2FtZS5jb20vbGF1bmNoZXIvZ2FtZS8xMDAxMV9xN0xtMlh2OVB6NFJhSzh0Tnk1QmNIM1dzRjZFakQwRy9HMTQ4L2JpbGliaWxpL2luZGV4Lmpzb24iLAogICJlbmFibGVSb2xlQ29tcG9uZW50IjogIjAiLAogICJpY29uQ29uZmlnVXJsIjogImh0dHBzOi8vcHJvZC1jbi1hbGljZG4tZ2FtZXN0YXJ0ZXIua3Vyb2dhbWUuY29tL2xhdW5jaGVyL2dhbWUvMTAwMTFfcTdMbTJYdjlQejRSYUs4dE55NUJjSDNXc0Y2RWpEMEcvRzE0OC9iaWxpYmlsaS9pY29uLmpzb24iLAogICJwa2dJZCI6ICJBMTUwOCIsCiAgInJlc0lkIjogIjEwMDExIiwKICAic2VydmVyQ29kZSI6ICJiaWxpYmlsaSIKfQ=='

def barrier(action):
    print('!'+action,flush=True)
    response=sys.stdin.readline().strip()
    check(response=='ok',response or '未能完成启动器状态检查。')

def ensure_closed():
    barrier('commit')

def current(root):
    v=versions.get(root)
    if v and re.fullmatch(r'\d+\.\d+\.\d+\.\d+',v):
        return root/v

def absolute(value):
    if not value or not isinstance(value,str):return None
    value=os.path.expandvars(value.strip().strip('"'))
    path=Path(value)
    if not path.is_absolute() or len(path.drive)!=2:return None
    return path

def cache(data):
    model=decode(data) if data else {}
    resources=model.get('resources') or '[]'
    entries=json.loads(resources) if isinstance(resources,str) else resources
    check(isinstance(entries,list) and all(isinstance(v,dict) for v in entries),'资源缓存格式变化')
    return model,entries

def matches(entries,rid):
    return [r for r in entries if str(r.get('resId',''))==rid and (r.get('bundleName') or 'default')=='default']

def confirmed(folder):
    f=folder/'launcherDownloadConfig.json'
    if f.is_file():
        try:return str(readjson(f)['appId'])
        except (ValueError,KeyError):return 'unknown'
    return None

def is_bili(folder):
    return (folder/'PGR.exe').is_file() and confirmed(folder)=='10011'

def is_wave(folder):
    return (folder/WEXE).is_file() and confirmed(folder)=='10004'

def overlaps(a,b):
    a,b=a.resolve(),b.resolve()
    return a==b or a in b.parents or b in a.parents

def vkey(v):
    return tuple(int(x) for x in v.split('.')) if isinstance(v,str) and re.fullmatch(r'\d+(\.\d+)+',v) else ()

def installed_info(folder, game):
    info={'installed':False,'version':None,'bundles':[]}
    exe = WEXE if game=='ww' else 'PGR.exe'
    if folder is None or not (folder/exe).is_file(): return info
    cfg=folder/'launcherDownloadConfig.json'
    if not cfg.is_file(): return info
    try: obj=readjson(cfg)
    except Exception: return info
    if not isinstance(obj,dict): return info
    if str(obj.get('state') or ''): return info
    bundles=obj.get('bundles') if isinstance(obj.get('bundles'),dict) else {}
    vers=[]; names=[]
    for k,v in bundles.items():
        if isinstance(v,dict):
            ver=str(v.get('version') or ''); st=str(v.get('state') or '')
            if ver and not st:
                vers.append(ver); names.append(k)
    top_ver=str(obj.get('version') or '')
    if top_ver and not vers: vers=[top_ver]
    pack_name='common.json' if game=='ww' else 'default.json'
    pack_ver=None
    pf=folder/'launcherDownloadConfig'/pack_name
    if pf.is_file():
        try: pack_ver=str(readjson(pf).get('version') or '') or None
        except Exception: pack_ver=None
    if not vers and not pack_ver: return info
    version=pack_ver if pack_ver in vers or not vers else max(vers,key=vkey)
    if not version: version=max(vers,key=vkey)
    info.update(installed=True,version=version,bundles=names)
    return info

def dirs_from_cache(raw):
    out={}
    if not raw: return out
    try: model,entries=cache(raw)
    except Exception: return out
    for val,is_model in [(model,True)]+[(e,False) for e in entries]:
        d=absolute(val.get('installDirPath'))
        if not d: continue
        rid='*' if is_model else str(val.get('resId',''))
        if d not in out.setdefault(rid,[]): out[rid].append(d)
    return out

def valid_game_dir(d):
    if d is None: return None
    try: d=d.resolve()
    except OSError: return None
    if len(d.parts)<=1 or d==P or d in P.parents: return None
    for area in [P/'kr_game_cache', P/'KuroBiliBackup', P/ACTIVE_VERSION]:
        if overlaps(d,area): return None
    return d

def resolve_game_dir(game, raw, manual, override=None):
    dirs=dirs_from_cache(raw)
    if game=='ww':
        defaults=[P/WOFFICIAL, P/WDIR]
        rids=['10003','10004','*']
        exe=WEXE
    else:
        defaults=[P/DEFAULT_CN, P/DEFAULT_B]
        rids=['10012','10011','*']
        exe='PGR.exe'
    cands=[]; seen=set()
    def add(d):
        d=valid_game_dir(d)
        if d is None or d in seen: return
        seen.add(d); cands.append(d)
    for d in defaults: add(d)
    for rid in rids:
        for d in dirs.get(rid,[]): add(d)
    manual_dir=None
    if manual is not None:
        md=Path(manual)
        if (md/exe).is_file():
            manual_dir=valid_game_dir(md)
            check(manual_dir is not None,'游戏目录位置不受支持：'+str(md))
            check((manual_dir/'launcherDownloadConfig.json').is_file(),'所选目录不是完整的游戏客户端：'+str(manual_dir))
            add(manual_dir)
    override_dir=None
    if override is not None:
        # 自适应复用：用户在官方启动器之外已经下载了 B 服（或官服）客户端目录。
        od=Path(override)
        check((od/exe).is_file(),'指定的游戏目录缺少游戏程序：'+str(od))
        override_dir=valid_game_dir(od)
        check(override_dir is not None,'指定的游戏目录位置不受支持：'+str(od))
        check((override_dir/'launcherDownloadConfig.json').is_file(),'指定的目录不是完整的游戏客户端：'+str(override_dir))
        add(override_dir)
    infos={d:installed_info(d,game) for d in cands}
    complete=[d for d in cands if infos[d]['installed']]
    if manual_dir is not None:
        chosen=manual_dir
    elif override_dir is not None:
        chosen=override_dir
    elif complete:
        official_default=valid_game_dir(defaults[0])
        def rank(d):
            return (vkey(infos[d]['version']), 1 if d==official_default else 0)
        chosen=max(complete,key=rank)
    else:
        chosen=valid_game_dir(defaults[0]) or defaults[0]
    legacy=[d for d in cands if d!=chosen and d.exists()]
    info=infos.get(chosen) or installed_info(chosen,game)
    return {'dir':chosen,'legacy':legacy,'installed':info['installed'],'version':info['version'],'bundles':info['bundles'],'manual':(manual_dir is not None and manual_dir==chosen) or override_dir is not None}

def load_extras():
    path=P/'KuroBiliBackup'/'extras.json'
    if not path.is_file(): return []
    try: obj=readjson(path)
    except Exception as e: raise ValueError('额外客户端配置无法读取：'+str(e))
    items=obj.get('items') if isinstance(obj,dict) else None
    if not isinstance(items,list): return []
    out=[]
    for it in items:
        if not isinstance(it,dict): continue
        game=str(it.get('game','')); channel=str(it.get('channel',''))
        if game not in ('ww','pgr') or channel not in ('official','bilibili'): raise ValueError('额外客户端配置中存在未知游戏或渠道。')
        for k in ('dir','identity','gameId','resId','name'):
            check(isinstance(it.get(k),str) and it.get(k),'额外客户端配置缺少字段：'+k)
        check(re.fullmatch(r'\d+',str(it.get('uid',''))) is not None and int(it['uid'])>0,'额外客户端编号异常')
        check(re.fullmatch(r'[A-Za-z0-9_]+',it['identity']) and re.fullmatch(r'[A-Za-z0-9_]+',it['gameId']) and re.fullmatch(r'\d+',it['resId']),'额外客户端标识异常')
        out.append(dict(it,uid=int(it['uid'])))
    return out

def update_cache(raw, ww_dir, pgr_dir, extras=None, ww_bili=False, pgr_bili=False, ww_official=True, pgr_official=True, active=True):
    extras=extras or []
    if not active and raw is None:
        return None
    if not ww_bili: ww_official=True
    if not pgr_bili: pgr_official=True
    model,entries=cache(raw) if raw else ({},[])
    base_ids={'10003','10004','10011','10012'}
    def stale_extra(rid):
        return rid.isdigit() and int(rid)>=20001
    if not active:
        # 关闭全部附加入口时，只有旧缓存里确实写过 B 服 / 额外客户端条目才需要清理；
        # 原版启动器自己的缓存保持不动。
        if not any(str(e.get('resId')) in ('10004','10011') or stale_extra(str(e.get('resId',''))) for e in entries):
            return None
    keep=[e for e in entries if str(e.get('resId')) not in base_ids and not stale_extra(str(e.get('resId','')))]
    added=[]
    if ww_official:
        for lvl in ('HD','UHD','SD'):
            added.append({'resId':'10003','bundleName':lvl,'installDirPath':str(ww_dir)})
    if pgr_official:
        added.append({'resId':'10012','bundleName':'default','installDirPath':str(pgr_dir)})
    if pgr_bili:
        added.append({'resId':'10011','bundleName':'default','installDirPath':str(pgr_dir)})
    if ww_bili:
        for lvl in ('HD','UHD','SD'):
            added.append({'resId':'10004','bundleName':lvl,'installDirPath':str(ww_dir)})
    for ex in extras:
        if ex['game']=='ww':
            for lvl in ('HD','UHD','SD'):
                added.append({'resId':str(ex['resId']),'bundleName':lvl,'installDirPath':str(ex['dir'])})
        else:
            added.append({'resId':str(ex['resId']),'bundleName':'default','installDirPath':str(ex['dir'])})
    new_entries=keep+added
    model['resources']=json.dumps(new_entries,ensure_ascii=False,separators=(',',':')) if isinstance(model.get('resources',''),str) else new_entries
    return encode(model)

def strip_managed_cache(raw):
    # 还原原版时移除此前写入缓存的 B 服 / 额外客户端资源映射，保留官服条目。
    if raw is None: return None
    model,entries=cache(raw)
    def managed(rid):
        return rid in ('10004','10011') or (rid.isdigit() and int(rid)>=20001)
    if not any(managed(str(e.get('resId',''))) for e in entries): return None
    kept=[e for e in entries if not managed(str(e.get('resId','')))]
    model['resources']=json.dumps(kept,ensure_ascii=False,separators=(',',':')) if isinstance(model.get('resources',''),str) else kept
    return encode(model)

def source_for(base,paths,ico,pgr_shared):
    # 渠道参数来自本机 B 服启动器 3.2.0.0 的出厂游戏条目，只包含公共产品配置。
    a=one(base,'Haru','G148')
    raw=base64.b64decode(CHANNEL_DATA,validate=True)
    check(sha(raw)==CHANNEL_HASH,'内置渠道参数已变化')
    fields=json.loads(raw)
    newicon=None
    for candidate in paths:
        if candidate==P or not (candidate/'launcher.exe').is_file(): continue
        root=current(candidate)
        if not root:continue
        blob=(root/CONF).read_bytes()
        if not verified(root,CONF,blob):continue
        obj=decode(blob)
        if str(obj.get('appId'))!='10011':continue
        game=one(obj,'Haru','G148')
        check(game['serverCode']=='bilibili' and game['resId']=='10011','B 服本地配置已变化')
        fields={k:game[k] for k in FIELDS if k!='gameIcon'}
        check(fields['appKey']==obj.get('appKey'),'B 服渠道标识变化')
        data=contents(root/ICON)
        if data and verified(root,ICON,data):newicon=data
        print('使用本地 B 服启动器的渠道信息。')
        break
    else:
        print('使用内置 B 服渠道信息，无需安装单独的 B 服启动器。')
    b=copy.deepcopy(a)
    b.update(fields,gameIcon='GameIcons/haru_bilibili.ico')
    return build_game(base,{'appId':'10011','appKey':fields['appKey'],'games':[b]},pgr_shared),newicon or ico

def build_game(base,bili,shared_name):
    check(str(base['appId'])=='10003' and base['launcherIdentity']=='Platform' and str(bili['appId'])=='10011','渠道不匹配')
    check(one(base,'Aki','G152')['serverCode']=='official','鸣潮渠道不匹配')
    a=one(base,'Haru','G148')
    b=copy.deepcopy(one(bili,'Haru','G148'))
    check(a['serverCode']=='official' and a['resId']=='10012' and b['serverCode']=='bilibili' and b['resId']=='10011','战双渠道不匹配')
    for x in base['games']+base.get('reservationGames',[]):
        check(x['gameIdentity'].lower()!=IDENT.lower() and x['gameId'].lower()!=GID.lower() and x.get('resId')!='10011','官方列表已有相同条目，请先检查')
    check(a.get('gameStatus')=='online' and b.get('gameStatus','online')=='online','游戏状态异常')
    check(all(a.get(k)==b.get(k) for k in (a.keys()|b.keys())-FIELDS-{'gameStatus'}),'出现未知渠道字段差异')
    check(b['gameIcon']=='GameIcons/haru_bilibili.ico' and b['gameExeName']=='PGR.exe' and b['appKey']==bili['appKey'],'渠道参数已变化')
    for k in FIELDS:
        check(k in b,'缺少字段 '+k)
        if k.endswith('Url'):
            u=urlsplit(b[k])
            check(u.scheme=='https' and (u.hostname or '').endswith(('.kurogame.com','.kurogame.xyz')) and
                  u.path=='/launcher/game/10011_'+b['appKey']+'/G148/bilibili/'+('icon.json' if 'icon' in k.lower() else 'index.json'),'渠道资源地址已变化：'+k)
    b.update(gameId=GID,gameIdentity=IDENT,gameStatus='online')
    check(a['gameDirName']==DEFAULT_CN and not b.get('bundles'),'战双安装布局变化，需要重新核对')
    b['gameDirName']=shared_name
    b['gameProfilePath']=''
    b['gameName']['zh-Hans']='战双帕弥什（B服）'
    return b

WAVE='AkiBili'
WID='G152B'
WICON=Path('Assets/GameIcons/aki_bilibili.ico')
WDIR='Wuthering Waves bilibili Game'
WOFFICIAL='Wuthering Waves Game'
WEXE='Wuthering Waves.exe'
LEVELS=('UHD','HD','SD')
def wave_channel():
    bundlefile=Path(__file__).with_name('waves.json')
    channel=bundlefile.read_bytes()
    check(sha(channel)=='d5373225dc7319243059a5d9be86995303018a5229c0361532f45692934c64e5','鸣潮渠道配置校验失败')
    return json.loads(channel)

def wave_entry(base,paths,shared_name):
    a=one(base,'Aki','G152')
    check(a['resId']=='10003' and a['serverCode']=='official' and a['gameExeName']==WEXE and a['gameDirName']==WOFFICIAL,'鸣潮官服布局变化')
    check(not any(x['gameIdentity'].lower()==WAVE.lower() or x['gameId'].lower()==WID.lower() or x.get('resId')=='10004' for x in base['games']+base.get('reservationGames',[])),'启动器已含鸣潮 B 服或存在同名条目')
    b=wave_channel()
    icon=Path(__file__).with_name('aki_bilibili.ico').read_bytes()
    check(sha(icon)=='bcc5b99157561376039aa841cfa528c925b229e38109b85bc18e475e9af7ed47','鸣潮 B 服图标校验失败')
    for root in paths:
        if root==P or not current(root):continue
        v=current(root)
        local=contents(v/CONF)
        if local is None or not verified(v,CONF,local):continue
        obj=decode(local)
        if str(obj.get('appId'))!='10004':continue
        local_game=one(obj,'Aki','G152')
        check(local_game.get('appKey')==obj.get('appKey'),'鸣潮 B 服本地字段不一致')
        b=copy.deepcopy(local_game)
        break
    check(b['gameId']=='G152' and b['gameIdentity']=='Aki' and b['serverCode']=='bilibili' and b['resId']=='10004' and b['pkgId']=='A1421' and b.get('gameStatus','online')=='online','鸣潮 B 服标识变化')
    check(b['gameDirName']==WOFFICIAL and b['gameExeName']==WEXE and b.get('enableRoleComponent')=='0','鸣潮 B 服客户端布局变化')
    check(all(b.get(k)==a.get(k) for k in set(a)|set(b) if k not in FIELDS|{'gameStatus','prefetchIndexOnCheckUpdate'}),'鸣潮启动配置差异变化，已停止以避免混用')
    check(re.fullmatch('[A-Za-z0-9]{32}',b['appKey']),'渠道参数异常')
    for key in ['configUrl','backUpConfigUrl']:
        u=urlsplit(b[key])
        check(u.scheme=='https' and (u.hostname or '').endswith(('.kurogame.com','.kurogame.xyz')) and u.path=='/launcher/game/10004_'+b['appKey']+'/G152/bilibili/index.json','鸣潮 B 服下载地址变化')
        b['backUpIconConfigUrl' if key.startswith('back') else 'iconConfigUrl']=b[key].rsplit('/',1)[0]+'/icon.json'
    check({x['name'] for x in b['bundles']}==set(LEVELS) and b['defaultBundleName'] in LEVELS,'鸣潮资源档位发生变化')
    b.update(gameId=WID,gameIdentity=WAVE,gameStatus='online',gameDirName=shared_name,gameIcon='GameIcons/aki_bilibili.ico')
    b['gameName']['zh-Hans']='鸣潮（B服）'
    for pack in b['bundles']:
        check(pack['bundleDirName']==WOFFICIAL and pack['launchArgs']==['-krqlv='+pack['name'].lower()],'未知画质包')
        pack['bundleDirName']=shared_name
    return b,icon

def frontend(original,adaptive=False):
    # 只编辑本机 WebView 的展示资源。网络内容仍从原客户端自带的渠道地址读取。
    # adaptive=True 时修改的是单游戏 B 服启动器的界面包：保留原版素材，添加原 B 服入口与新增官服入口的角标。
    out=io.BytesIO()
    with zipfile.ZipFile(io.BytesIO(original)) as z, zipfile.ZipFile(out,'w') as result:
        names=z.namelist()
        check(len(set(names))==len(names) and sum(x.file_size for x in z.infolist())<100_000_000,'界面包结构异常')
        def single(suffix):
            a=[n for n in names if re.fullmatch('assets/index-[A-Za-z0-9_-]+[.]'+suffix,n)]
            check(len(a)==1,'界面资源结构变更：'+suffix)
            return a[0]
        js,css=single('js'),single('css')
        code=z.read(js).decode('utf8')
        style=z.read(css).decode('utf8')
        if adaptive:
            check('harubili' not in code.lower() and 'akibili' not in code.lower() and
                  ('/src/assets/games/aki/game-icon.png' in code or '/src/assets/games/haru/game-icon.png' in code) and
                  'launcher-sidebar-game-item__icon' in style,'B 服启动器界面素材结构已变化，暂未适配')
        else:
            check('harubili' not in code.lower() and 'akibili' not in code.lower() and '/src/assets/games/aki/game-icon.png' in code and '/src/assets/games/haru/game-icon.png' in code and
                  'launcher-sidebar-game-item__icon' in style,'界面素材结构已变化')
        # 复用原版图标、徽标、默认背景；额外添加的客户端身份以 Aki/Haru 开头即可复用同一套素材。
        def icon(m):
            v=m.group(1)
            return '/src/assets/games/${'+v+'.startsWith("haru")?"haru":'+v+'.startsWith("aki")?"aki":'+v+'}/'
        code,n=re.subn(r'/src/assets/games/\$\{(\w+)\}/',icon,code)
        check(n>=1 if adaptive else n==3,'内置图片定位逻辑变化')
        store=re.findall(r'const (\w+)=\w+\("multiGame",\(\)=>',code)
        check(len(store)==1 and 'servers:' in code and 'gameKey:' in code,'多游戏状态结构变化')
        # 仅展示类请求使用真实渠道路径；G148B/G152B 以及额外客户端的合成 gameId 都不能直接当 CDN 目录。
        def path(m):
            typ,v,action=m.groups()
            js=('(()=>{const k='+v+'.gameId||"";const w=k.indexOf("G152")===0,p=k.indexOf("G148")===0;'
                'if(!w&&!p)return '+v+'.appId+"_"+'+v+'.appKey+"/"+'+v+'.gameId+"/"+'+v+'.serverCode;'
                'let s=null;try{for(const g of '+store[0]+'().games)for(const x of g.servers)if(x.gameId==='+v+'.gameId)s=x}catch(err){}'
                'const ak=(s&&s.appKey)||'+v+'.appKey;'
                'return '+v+'.serverCode==="bilibili"?((w?"10004":"10011")+"_"+ak+"/"+(w?"G152":"G148")+"/bilibili"):("10003_"+ak+"/"+(w?"G152":"G148")+"/"+'+v+'.serverCode)})()')
            return '/launcher/'+typ+'/${'+js+'}/'+action
        pat=r'/launcher/(app|game)/\$\{(\w+)\.appId\}_\$\{\2\.appKey\}/\$\{\2\.gameId\}/\$\{\2\.serverCode\}/(social|information|background|switch\.json)'
        check(sorted(m[2] for m in re.findall(pat,code))==['background','information','social','switch.json'],'展示资源地址结构变化')
        code=re.sub(pat,path,code)
        if adaptive:
            # 单游戏 B 服启动器里：原入口身份是 Aki/Haru，新增官服入口身份为 AkiOfficial/HaruOfficial。
            # 注意顺序：官服规则写在后面，覆盖前缀同样匹配 Haru/Aki 的 B 服角标规则。
            style+="""
.launcher-sidebar-game-item[data-entry-key^="Haru" i]::after,
.launcher-sidebar-game-item[data-entry-key^="Aki" i]::after {
 content:"B";position:absolute;bottom:1px;right:0;pointer-events:none;z-index:20;
 width:16px;height:16px;border-radius:6px;border:1.5px solid #151728;
 display:grid;place-items:center;color:white;background:#008db9;
 font:bold 12px/1 Arial,sans-serif;box-shadow:0 1px 3px #0006
}
.launcher-sidebar-game-item[data-entry-key^="HaruOfficial" i]::after,
.launcher-sidebar-game-item[data-entry-key^="AkiOfficial" i]::after {
 content:"官";background:#b07a2a;font:bold 10px/1 "Microsoft YaHei UI",Arial,sans-serif
}
"""
        else:
            style+="""
.launcher-sidebar-game-item[data-entry-key^="HaruBili" i]::after,
.launcher-sidebar-game-item[data-entry-key^="AkiBili" i]::after {
 content:"B";position:absolute;bottom:1px;right:0;pointer-events:none;z-index:20;
 width:16px;height:16px;border-radius:6px;border:1.5px solid #151728;
 display:grid;place-items:center;color:white;background:#008db9;
 font:bold 12px/1 Arial,sans-serif;box-shadow:0 1px 3px #0006
}
"""
        for item in z.infolist():
            data=code.encode() if item.filename==js else style.encode() if item.filename==css else z.read(item)
            result.writestr(copy.copy(item),data)
    out.seek(0)
    with zipfile.ZipFile(out) as z:
        check(z.testzip() is None,'界面包验证失败')
    return out.getvalue()

def layout(raw,remove=False,level='HD',installed=None,extras=None,ww_bili=False,pgr_bili=False,ww_official=True,pgr_official=True,active=True):
    if not active and not remove: return raw
    if remove and raw is None:return None
    d=decode(raw) if raw else {}
    d.setdefault('sidebarGames',[])
    d.setdefault('activeGameScope',{})
    d.setdefault('recentGames',{})
    d.setdefault('pcDevicePromptSuppressions',[])
    items=d['sidebarGames']
    recent=d['recentGames']
    extras=extras or []
    if remove:
        keep={'Aki','Haru'}
        existing_items={}
        for it in items:
            n=it.get('gameIdentity')
            if n in keep and n not in existing_items: existing_items[n]=it
        d['sidebarGames']=[existing_items.get(n,{'gameIdentity':n}) for n in ('Aki','Haru')]
        for k in list(recent.keys()):
            if k not in keep: recent.pop(k,None)
        if 'Aki' not in recent: recent['Aki']={'gameId':'G152','bundleName':'HD'}
        if 'Haru' not in recent: recent['Haru']={'gameId':'G148','bundleName':'default'}
        scope=d.get('activeGameScope') or {}
        if scope.get('gameIdentity') not in keep or scope.get('gameId') not in ('G152','G148'):
            ident=str(scope.get('gameIdentity','')); gid=str(scope.get('gameId',''))
            if ident.lower().startswith('haru') or gid.startswith('G148'):
                d['activeGameScope']={'gameIdentity':'Haru','gameId':'G148','bundleName':'default'}
            else:
                last=(recent.get('Aki') or {}).get('bundleName')
                d['activeGameScope']=dict(gameIdentity='Aki',gameId='G152',bundleName=last if last in LEVELS else 'HD')
        return raw if raw and decode(raw)==d else encode(d)
    # 官服入口隐藏只在对应 B 服入口启用时生效；未启用 B 服时始终保留官服入口。
    if not ww_bili: ww_official=True
    if not pgr_bili: pgr_official=True
    avail=[x for x in LEVELS if installed and x in installed]
    if not avail: avail=[level if level in LEVELS else 'HD']
    base_names=[]
    if ww_official: base_names.append('Aki')
    if pgr_official: base_names.append('Haru')
    if pgr_bili: base_names.append(IDENT)
    if ww_bili: base_names.append(WAVE)
    extra_names=[e['identity'] for e in extras]
    canonical=base_names+extra_names
    check(len(set(x.lower() for x in canonical))==len(canonical),'额外客户端标识与已有入口冲突')
    new_items=[]; seen=set()
    for it in items:
        n=it.get('gameIdentity')
        if n in canonical and n not in seen:
            new_items.append(it); seen.add(n)
    for name in canonical:
        if name not in seen:
            new_items.append({'gameIdentity':name}); seen.add(name)
    d['sidebarGames']=new_items
    canonical_set=set(canonical)
    for k in list(recent.keys()):
        if k not in canonical_set: recent.pop(k,None)
    prior_aki=(recent.get('Aki') or {}).get('bundleName')
    pref=prior_aki if prior_aki in avail else avail[0]
    if ww_official:
        recent['Aki']=dict(gameId='G152',bundleName=pref)
    if pgr_official:
        recent['Haru']=dict(gameId='G148',bundleName='default')
    if pgr_bili:
        recent[IDENT]={'gameId':GID,'bundleName':'default'}
    if ww_bili:
        recent[WAVE]=dict(gameId=WID,bundleName=pref)
    for e in extras:
        av=[x for x in (e.get('avail') or [])]
        if not av: av=avail if e['game']=='ww' else ['default']
        prior=(recent.get(e['identity']) or {}).get('bundleName')
        bundle=prior if prior in av else av[0]
        recent[e['identity']]={'gameId':e['gameId'],'bundleName':bundle}
    scope=d.get('activeGameScope') or {}
    sid=scope.get('gameIdentity')
    chosen=None
    if sid=='Aki' and ww_official and scope.get('gameId')=='G152' and scope.get('bundleName') in avail:
        chosen=dict(gameIdentity='Aki',gameId='G152',bundleName=scope.get('bundleName'))
    elif sid=='Haru' and pgr_official and scope.get('gameId')=='G148':
        chosen=dict(gameIdentity='Haru',gameId='G148',bundleName='default')
    elif pgr_bili and sid==IDENT and scope.get('gameId')==GID:
        chosen=dict(gameIdentity=IDENT,gameId=GID,bundleName='default')
    elif ww_bili and sid==WAVE and scope.get('gameId')==WID and scope.get('bundleName') in avail:
        chosen=dict(gameIdentity=WAVE,gameId=WID,bundleName=scope.get('bundleName'))
    elif sid in extra_names:
        e=next(x for x in extras if x['identity']==sid)
        av=[x for x in (e.get('avail') or [])]
        if not av: av=avail if e['game']=='ww' else ['default']
        if scope.get('gameId')==e['gameId'] and scope.get('bundleName') in av:
            chosen=dict(gameIdentity=e['identity'],gameId=e['gameId'],bundleName=scope.get('bundleName'))
    if chosen is None:
        # 当前选中的入口被隐藏 / 关闭时，优先回到同一游戏仍然可见的入口，再考虑另一个游戏。
        def entry_for(ident):
            if ident=='Aki': return dict(gameIdentity='Aki',gameId='G152',bundleName=pref)
            if ident=='Haru': return dict(gameIdentity='Haru',gameId='G148',bundleName='default')
            if ident==IDENT: return dict(gameIdentity=IDENT,gameId=GID,bundleName='default')
            if ident==WAVE: return dict(gameIdentity=WAVE,gameId=WID,bundleName=pref)
            return None
        gid=str(scope.get('gameId','')) if scope else ''
        sid_s=str(sid or '')
        if sid==IDENT or gid.startswith('G148') or sid_s.lower().startswith('haru'):
            order=[IDENT,'Haru',WAVE,'Aki']
        elif sid==WAVE or gid.startswith('G152') or sid_s.lower().startswith('aki'):
            order=[WAVE,'Aki',IDENT,'Haru']
        else:
            order=['Aki','Haru',IDENT,WAVE]
        for ident in order+base_names:
            if ident in canonical_set:
                e=entry_for(ident)
                if e is not None:
                    chosen=e; break
        if chosen is None:
            for ident in extra_names:
                if ident in canonical_set:
                    chosen=dict(gameIdentity=ident,gameId=next(x['gameId'] for x in extras if x['identity']==ident),bundleName=d['recentGames'][ident]['bundleName'])
                    break
    if chosen is None:
        chosen=dict(gameIdentity='Aki',gameId='G152',bundleName=pref)
    d['activeGameScope']=chosen
    return raw if raw and decode(raw)==d else encode(d)


def extra_entries(config,wave,entry,extras):
    aki=one(config,'Aki','G152'); haru=one(config,'Haru','G148')
    result=[]
    for item in extras:
        game=item['game']; ch=item['channel']; d=Path(item['dir'])
        if game=='ww' and ch=='official': e=copy.deepcopy(aki)
        elif game=='ww': e=copy.deepcopy(wave)
        elif game=='pgr' and ch=='official': e=copy.deepcopy(haru)
        else: e=copy.deepcopy(entry)
        e['gameId']=item['gameId']; e['gameIdentity']=item['identity']; e['resId']=str(item['resId'])
        e['gameStatus']='online'; e['gameDirName']=d.name
        e['gameName']={'zh-Hans':item['name']}
        if game=='pgr':
            e['gameProfilePath']=''
        else:
            for pack in e.get('bundles',[]):
                pack['bundleDirName']=d.name
        result.append(e)
    return result

def build_plan(config,ww,pgr,entry,waveinfo,extras=None,ww_bili=False,pgr_bili=False):
    aki=one(config,'Aki','G152'); haru=one(config,'Haru','G148')
    wave=wave_channel()
    return {
        'schema':3,
        'launcherRoot':str(P),
        'launcherVersion':ACTIVE_VERSION,
        'features':{'wwBili':bool(ww_bili),'pgrBili':bool(pgr_bili)},
        'games':{
            'ww':{
                'title':'鸣潮','exe':WEXE,'dir':str(ww['dir']),
                'legacyDirs':[str(d) for d in ww['legacy']],
                'installed':bool(ww['installed']),'version':ww['version'],'bundles':list(ww['bundles'] or []),
                'biliEnabled':bool(ww_bili),
                'identities':{'official':['Aki'],'bilibili':[WAVE] if ww_bili else []},
                'gameIds':{'official':['G152'],'bilibili':[WID] if ww_bili else []},
                'processNames':['Wuthering Waves','Client-Win64-Shipping'],
                'packFile':'common.json',
                'configUrl':{'official':aki['configUrl'],'bilibili':wave['configUrl']},
                'backupUrl':{'official':aki['backUpConfigUrl'],'bilibili':wave['backUpConfigUrl']},
            },
            'pgr':{
                'title':'战双帕弥什','exe':'PGR.exe','dir':str(pgr['dir']),
                'legacyDirs':[str(d) for d in pgr['legacy']],
                'installed':bool(pgr['installed']),'version':pgr['version'],'bundles':list(pgr['bundles'] or []),
                'biliEnabled':bool(pgr_bili),
                'identities':{'official':['Haru'],'bilibili':[IDENT] if pgr_bili else []},
                'gameIds':{'official':['G148'],'bilibili':[GID] if pgr_bili else []},
                'processNames':['PGR'],
                'packFile':'default.json',
                'configUrl':{'official':haru['configUrl'],'bilibili':entry['configUrl'] if entry else None},
                'backupUrl':{'official':haru['backUpConfigUrl'],'bilibili':entry['backUpConfigUrl'] if entry else None},
            },
        },
        'extras':extras or [],
    }

def process(p,paths,mode,manual=None,flags=None,overrides=None):
    global P,ACTIVE_VERSION
    flags=flags or {}
    overrides=overrides if isinstance(overrides,dict) else {}
    ww_bili=bool(flags.get('wwBili')); pgr_bili=bool(flags.get('pgrBili'))
    ww_official=True if flags.get('wwOfficial') is None else bool(flags.get('wwOfficial'))
    pgr_official=True if flags.get('pgrOfficial') is None else bool(flags.get('pgrOfficial'))
    if not ww_bili: ww_official=True
    if not pgr_bili: pgr_official=True
    P=p.parent
    ACTIVE_VERSION=p.name
    for path in (p,p/'Assets',p/'Assets/GameIcons',p.parent/'kr_game_cache',p.parent/'KuroBiliBackup',p.parent/'KuroBiliBackup'/p.name,p.parent/'KuroBiliBackup'/p.name/'dual'):
        check(not path.is_symlink() and not path.is_junction(), '请使用原始安装目录，不支持重定向的启动器内部目录。')
    folder=p.parent/'KuroBiliBackup'/p.name
    trial=folder/'dual-trial'
    store=folder/'dual'
    meta=store/'versions.json'
    record=readjson(meta) if meta.exists() else {}
    before=copy.deepcopy(record)
    def known(f,data):
        if data is None: return False
        h=sha(data)
        if h in record.get(f.name,[]): return True
        opts=[trial/(f.name+'.sha256')]
        if f==CONF: opts.append(folder/'applied.sha256')
        return any(x.is_file() and x.read_text().strip()==h for x in opts)
    backups=[]
    def save(f,d):
        if f.exists():
            check(f.read_bytes()==d,'备份与原件不符：'+str(f))
        else:
            backups.append((f,None,d))
    def original(f,current):
        backup=store/(f.name+'.original')
        if verified(p,f,current):
            if mode!='restore':save(backup,current)
            return current
        check(known(f,current),'发现非本脚本修改的文件：'+str(f))
        for bf in [backup,trial/(f.name+'.original'),folder/(f.name+'.original')]:
            data=contents(bf)
            if verified(p,f,data):
                if mode!='restore':save(backup,data)
                return data
        raise ValueError('找不到同版本原件：'+str(f))
    cfg=(p/CONF).read_bytes()
    web=(p/WEB).read_bytes()
    waveico=contents(p/WICON)
    ico=contents(p/ICON)
    ui=contents(P/STATE)
    olddata=contents(P/DATA)
    newdata=olddata
    orig=original(CONF,cfg)
    origweb=original(WEB,web)
    orig_config=decode(orig)
    check(orig_config['feappMD5'].lower()==md5(origweb),'原版界面与配置不配套')
    plan=None
    extras_plan=[]
    layout_extras=[]
    if mode=='restore':
        ww_bili=False; pgr_bili=False
        newconfig,newweb=orig,origweb
        newicon=None if known(ICON,ico) else ico
        wicon=None if known(WICON,waveico) else waveico
        newui=layout(ui,True)
        lastui=store/'ui-last.json'
        if lastui.exists() and ui and sha(ui)==readjson(lastui).get('after'):
            prev=readjson(lastui)['before']
            newui=layout(base64.b64decode(prev),True) if prev else None
        if olddata is not None:
            # 还原时把缓存重新整理为官方条目（含被隐藏过的官服入口对应的资源编号）。
            ww_restore=resolve_game_dir('ww',olddata,None,None)['dir']
            pgr_restore=resolve_game_dir('pgr',olddata,None,None)['dir']
            cleaned=update_cache(olddata,ww_restore,pgr_restore,[],ww_bili=False,pgr_bili=False,ww_official=True,pgr_official=True,active=True)
            if cleaned is not None: newdata=cleaned
    else:
        ww_manual=manual if manual and (manual/WEXE).is_file() else None
        pgr_manual=manual if manual and (manual/'PGR.exe').is_file() else None
        if manual is not None:
            check(ww_manual is not None or pgr_manual is not None,'请选择 Wuthering Waves.exe 或 PGR.exe。')
        ww=resolve_game_dir('ww',olddata,ww_manual,overrides.get('ww') or None)
        pgr=resolve_game_dir('pgr',olddata,pgr_manual,overrides.get('pgr') or None)
        check(not overlaps(ww['dir'],pgr['dir']),'鸣潮与战双的游戏目录不能相同或相互包含。')
        # 额外客户端：独立目录、固定渠道，保留各自的画面设置文件
        extras_raw=load_extras()
        seen_ident=set(); seen_gid=set(); seen_rid=set(); seen_dirs=[]
        base_identities={'aki','haru',IDENT.lower(),WAVE.lower()}
        base_gameids={'g152','g148',GID.lower(),WID.lower()}
        base_resids={'10003','10004','10011','10012'}
        for it in extras_raw:
            ed=absolute(it['dir'])
            check(ed is not None and len(ed.drive)==2,'额外客户端目录无效：'+str(it['dir']))
            ed=ed.resolve()
            check(len(ed.parts)>1 and len(ed.name)>0 and ed!=P and ed not in P.parents,'额外客户端目录位置不受支持：'+str(ed))
            for area in [P/'kr_game_cache',P/'KuroBiliBackup',P/ACTIVE_VERSION]:
                check(not overlaps(ed,area),'额外客户端目录与启动器内部文件冲突：'+str(ed))
            check(not overlaps(ed,ww['dir']) and not overlaps(ed,pgr['dir']),'额外客户端目录不能与默认共享目录相同或相互包含：'+str(ed))
            for other, ogame, och in seen_dirs:
                if other==ed:
                    # 同一游戏、同一目录允许官服与 B 服各一个，组成共享目录的一对入口
                    check(ogame==it['game'],'不同游戏的额外客户端不能共用同一目录：'+str(ed))
                    check(och!=it['channel'],'同一目录已经添加过同渠道的额外客户端：'+str(ed))
                else:
                    check(not overlaps(ed,other),'两个额外客户端不能使用相同或相互包含的目录：'+str(ed))
            ident=it['identity']; gid=it['gameId']; rid=str(it['resId'])
            check(ident.lower() not in base_identities and ident.lower() not in seen_ident,'额外客户端标识冲突：'+ident)
            check(gid.lower() not in base_gameids and gid.lower() not in seen_gid,'额外客户端游戏 ID 冲突：'+gid)
            check(rid not in base_resids and rid not in seen_rid,'额外客户端资源编号冲突：'+rid)
            seen_ident.add(ident.lower()); seen_gid.add(gid.lower()); seen_rid.add(rid); seen_dirs.append((ed,it['game'],it['channel']))
            info=installed_info(ed,it['game'])
            if ed.exists() and not info['installed']:
                check(ed.is_dir() and not any(ed.iterdir()),'额外客户端目录已被其他文件占用，且不是完整客户端：'+str(ed))
            ex={'uid':it['uid'],'game':it['game'],'channel':it['channel'],'dir':str(ed),'identity':ident,'gameId':gid,'resId':rid,'name':it['name'],'installed':bool(info['installed']),'version':info['version'],'bundles':list(info['bundles'] or [])}
            extras_plan.append(ex)
            av=[x for x in LEVELS if it['game']=='ww' and info['installed'] and x in (info['bundles'] or [])]
            layout_extras.append({'identity':ident,'gameId':gid,'game':it['game'],'channel':it['channel'],'avail':av})
        any_ww_extra_bili=any(e['game']=='ww' and e['channel']=='bilibili' for e in extras_plan)
        any_pgr_extra_bili=any(e['game']=='pgr' and e['channel']=='bilibili' for e in extras_plan)
        any_pgr_extra=any(e['game']=='pgr' for e in extras_plan)
        need_wave_template=ww_bili or any_ww_extra_bili
        need_pgr_template=pgr_bili or any_pgr_extra_bili
        wave=None; wicon=waveico; entry=None; newicon=ico
        if need_wave_template:
            wave,wicon=wave_entry(orig_config,paths,ww['dir'].name)
            check(waveico is None or known(WICON,waveico) or waveico==wicon,'已有未识别的鸣潮 B 服图标')
        else:
            wicon=None if known(WICON,waveico) else waveico
        if need_pgr_template:
            entry,newicon=source_for(orig_config,paths,ico,pgr['dir'].name)
            if not newicon:
                relative=Path('Assets/GameIcons/haru.ico')
                newicon=(p/relative).read_bytes()
                check(verified(p,relative,newicon),'原版战双图标校验不符')
        else:
            newicon=None if known(ICON,ico) else ico
        newcfg=copy.deepcopy(orig_config)
        # 战双官服与 B 服、或额外战双客户端会共用/共存目录，禁止卸载器清理另一服的截图和个人文件。
        if pgr_bili or any_pgr_extra:
            one(newcfg,'Haru','G148')['gameProfilePath']=''
        # 入口显示整理：只在使用 B 服时允许隐藏对应的官方入口，避免启动器同时显示用不到的官服战双 / 鸣潮。
        if not ww_official:
            newcfg['games']=[g for g in newcfg['games'] if not (g.get('gameIdentity')=='Aki' and g.get('gameId')=='G152' and g.get('serverCode')=='official')]
        if not pgr_official:
            newcfg['games']=[g for g in newcfg['games'] if not (g.get('gameIdentity')=='Haru' and g.get('gameId')=='G148' and g.get('serverCode')=='official')]
        extras_built=extra_entries(orig_config,wave,entry,extras_raw)
        if pgr_bili:
            check(entry is not None,'缺少战双 B 服配置')
            newcfg['games'].append(entry)
        if ww_bili:
            check(wave is not None,'缺少鸣潮 B 服配置')
            newcfg['games'].append(wave)
        newcfg['games'].extend(extras_built)
        need_frontend=ww_bili or pgr_bili or bool(extras_built)
        if need_frontend:
            newweb=frontend(origweb)
            newcfg['feappMD5']=md5(newweb)
        else:
            newweb=origweb
        newconfig=encode(newcfg)
        decoded=decode(newconfig)
        for ex_built in reversed(extras_built):
            check(decoded['games'].pop()==ex_built,'额外客户端条目校验失败')
        if ww_bili:
            check(wave is not None and decoded['games'].pop()==wave,'鸣潮 B 服条目校验失败')
        if pgr_bili:
            check(entry is not None and decoded['games'].pop()==entry,'战双 B 服条目校验失败')
        expected=copy.deepcopy(orig_config)
        if pgr_bili or any_pgr_extra:
            one(expected,'Haru','G148')['gameProfilePath']=''
        if not ww_official:
            expected['games']=[g for g in expected['games'] if not (g.get('gameIdentity')=='Aki' and g.get('gameId')=='G152' and g.get('serverCode')=='official')]
        if not pgr_official:
            expected['games']=[g for g in expected['games'] if not (g.get('gameIdentity')=='Haru' and g.get('gameId')=='G148' and g.get('serverCode')=='official')]
        if need_frontend:
            decoded['feappMD5']=orig_config['feappMD5']
            expected['feappMD5']=orig_config['feappMD5']
        check(decoded==expected,'其他游戏配置发生变化')
        newdata=update_cache(olddata,ww['dir'],pgr['dir'],extras_plan,ww_bili=ww_bili,pgr_bili=pgr_bili,ww_official=ww_official,pgr_official=pgr_official,active=need_frontend)
        if newdata is None: newdata=olddata
        if need_frontend:
            newui=layout(ui,level=(ww['bundles'][0] if ww['bundles'] else 'HD'),installed=ww['bundles'],extras=layout_extras,ww_bili=ww_bili,pgr_bili=pgr_bili,ww_official=ww_official,pgr_official=pgr_official,active=True)
        else:
            # 不再有任何 B 服 / 额外客户端入口时，把侧栏和当前选中入口清回官服原样。
            newui=layout(ui,True)
        if newui is None: newui=ui
        if not (store/'platform_ui_state.bin.original').exists():
            prior=contents(trial/'platform_ui_state.bin.original') or ui
            if prior:save(store/'platform_ui_state.bin.original',prior)
        if newui!=ui:
            lastui=store/'ui-last.json'
            prev=json.dumps({'before':base64.b64encode(ui).decode() if ui else None,'after':sha(newui)}).encode()
            backups.append((lastui,contents(lastui),prev))
        if newdata!=olddata and olddata:
            save(store/('kr_game_temp.'+sha(olddata)[:16]+'.original'),olddata)
        for rel,data in [(WICON,wicon),(ICON,newicon),(WEB,newweb),(CONF,newconfig)]:
            if data is None: continue
            hist=record.setdefault(rel.name,[])
            if sha(data) not in hist: hist.append(sha(data))
        if before!=record:
            backups.append((meta,contents(meta),json.dumps(record,indent=2).encode()))
        plan=build_plan(orig_config,ww,pgr,entry,wave,extras_plan,ww_bili=ww_bili,pgr_bili=pgr_bili)
    changes=[(p/WICON,waveico,wicon),(p/ICON,ico,newicon),(p/WEB,web,newweb),(p/CONF,cfg,newconfig),(p.parent/STATE,ui,newui)]
    if newdata!=olddata:
        changes.append((P/DATA,olddata,newdata))
    if mode!='restore':
        active_labels=[]
        if ww_official: active_labels.append('鸣潮官服')
        if pgr_official: active_labels.append('战双官服')
        if ww_bili: active_labels.append('鸣潮 B 服')
        if pgr_bili: active_labels.append('战双 B 服')
        for ex in extras_plan: active_labels.append(ex['name'])
    def summary():
        print('当前设置：'+ ('、'.join(active_labels) if mode!='restore' else '未启用附加入口'))
        print('游戏目录：')
        print('  鸣潮：',ww['dir'],'（'+('已识别 '+str(ww['version']) if ww['installed'] else '未安装')+'，B 服入口'+('已添加' if ww_bili else '未添加')+'）')
        print('  战双：',pgr['dir'],'（'+('已识别 '+str(pgr['version']) if pgr['installed'] else '未安装')+'，B 服入口'+('已添加' if pgr_bili else '未添加')+'）')
        for ex in extras_plan:
            print('  额外：',ex['name'],'（'+('官服' if ex['channel']=='official' else 'B 服')+'，'+('已识别 '+str(ex['version']) if ex['installed'] else '未安装')+'）：',ex['dir'])
    if mode=='check':
        print('需要应用当前设置。' if any(x!=y for _,x,y in changes) else '当前设置已生效，无需改动。')
        summary()
        return
    if mode=='apply' and not any(x!=y for _,x,y in changes) and not backups:
        write_atomic(P/'KuroBiliBackup'/'channels'/'plan.json',json.dumps(plan,ensure_ascii=False,indent=1).encode('utf-8'))
        print('当前设置已生效，无需改动。')
        summary()
        print('备份目录：',store)
        return
    ensure_closed()
    check(current(P)==p,'操作期间版本发生变化')
    check_path(P/DATA,olddata)
    check_path(P/STATE,ui)
    commit(backups+changes)
    if mode=='apply' and plan is not None:
        write_atomic(P/'KuroBiliBackup'/'channels'/'plan.json',json.dumps(plan,ensure_ascii=False,indent=1).encode('utf-8'))
    if mode=='restore':
        print('已还原原版启动器。')
    else:
        print('已确认双服配置：'+'、'.join(active_labels)+'。')
        summary()
    print('备份目录：',store)


# ---------------------------------------------------------------------------
# 自适应模式：没有官方统一启动器，只有单游戏的 B 服启动器（战双或鸣潮各自独立）。
# 在对应的 B 服启动器配置中追加一个「官服」入口（合成身份 AkiOfficial / HaruOfficial），
# 与原有 B 服入口共用同一个游戏目录，由同一套守护在选中入口时切换登录组件。
# ---------------------------------------------------------------------------
OFFICIAL_APPKEY='oLNgHF1CESo51DGHN2odtp40e3oI1HfZ'
ADAPTIVE_SPECS={
    'ww':{
        'app_id':'10004','app_label':'鸣潮 B 服启动器','title':'鸣潮',
        'base_identity':'Aki','base_gid':'G152','base_res':'10004',
        'official_identity':'AkiOfficial','official_gid':'G152O','official_res':'10003','official_pkg':'A1381',
        'exe':WEXE,'name_b':'鸣潮（B服）','name_o':'鸣潮（官服）','default_dir':WDIR,
        'processNames':['Wuthering Waves','Client-Win64-Shipping'],'packFile':'common.json',
    },
    'pgr':{
        'app_id':'10011','app_label':'战双 B 服启动器','title':'战双帕弥什',
        'base_identity':'Haru','base_gid':'G148','base_res':'10011',
        'official_identity':'HaruOfficial','official_gid':'G148O','official_res':'10012','official_pkg':'A1393',
        'exe':'PGR.exe','name_b':'战双帕弥什（B服）','name_o':'战双帕弥什（官服）','default_dir':DEFAULT_B,
        'processNames':['PGR'],'packFile':'default.json',
    },
}

def adaptive_official_urls(spec):
    main='https://prod-cn-alicdn-gamestarter.kurogame.com/launcher/game/10003_'+OFFICIAL_APPKEY+'/'+spec['base_gid']+'/official/'
    backup='https://prod-volcdn-gamestarter.kurogame.xyz/launcher/game/10003_'+OFFICIAL_APPKEY+'/'+spec['base_gid']+'/official/'
    return {
        'configUrl':main+'index.json','backUpConfigUrl':backup+'index.json',
        'iconConfigUrl':main+'icon.json','backUpIconConfigUrl':backup+'icon.json',
    }

def prepare_adaptive_base(base,game,shared_name):
    spec=ADAPTIVE_SPECS[game]
    b=copy.deepcopy(base)
    check(b.get('serverCode')=='bilibili' and str(b.get('resId'))==spec['base_res'],'B 服启动器里的游戏条目已变化')
    b['gameDirName']=shared_name
    b['gameName']={'zh-Hans':spec['name_b']}
    b['gameStatus']='online'
    if game=='pgr':
        b['gameProfilePath']=''
    else:
        check({x.get('name') for x in b.get('bundles',[])}==set(LEVELS),'鸣潮 B 服资源档位发生变化')
        for pack in b['bundles']:
            check(pack.get('launchArgs')==['-krqlv='+pack['name'].lower()],'鸣潮 B 服画质包参数变化')
            pack['bundleDirName']=shared_name
    return b

def build_adaptive_official(base_b,game,shared_name):
    spec=ADAPTIVE_SPECS[game]
    e=copy.deepcopy(base_b)
    e.update({
        'gameIdentity':spec['official_identity'],'gameId':spec['official_gid'],
        'resId':spec['official_res'],'pkgId':spec['official_pkg'],'appKey':OFFICIAL_APPKEY,
        'serverCode':'official','gameStatus':'online','gameDirName':shared_name,
        'gameName':{'zh-Hans':spec['name_o']},'enableRoleComponent':'1',
        'prefetchIndexOnCheckUpdate':1 if game=='ww' else 0,
    })
    e.update(adaptive_official_urls(spec))
    if game=='pgr': e['gameProfilePath']=''
    return e

def layout_bili(raw,game,remove=False,bundle='HD'):
    spec=ADAPTIVE_SPECS[game]
    if remove and raw is None: return None
    d=decode(raw) if raw else {}
    d.setdefault('sidebarGames',[])
    d.setdefault('activeGameScope',{})
    d.setdefault('recentGames',{})
    d.setdefault('pcDevicePromptSuppressions',[])
    base_id=spec['base_identity']; off_id=spec['official_identity']; base_gid=spec['base_gid']; off_gid=spec['official_gid']
    items=d['sidebarGames']; recent=d['recentGames']
    bnd='default' if game!='ww' else (bundle if bundle in LEVELS else 'HD')
    if remove:
        d['sidebarGames']=[i for i in items if i.get('gameIdentity')==base_id]
        for k in list(recent.keys()):
            if k!=base_id: recent.pop(k,None)
        scope=d.get('activeGameScope') or {}
        if scope.get('gameIdentity')!=base_id or scope.get('gameId')!=base_gid:
            last=(recent.get(base_id) or {}).get('bundleName')
            d['activeGameScope']=dict(gameIdentity=base_id,gameId=base_gid,bundleName=(last if game=='ww' and last in LEVELS else bnd))
        elif game!='ww':
            d['activeGameScope']=dict(gameIdentity=base_id,gameId=base_gid,bundleName='default')
        return raw if raw and decode(raw)==d else encode(d)
    canonical=[base_id,off_id]
    new_items=[]; seen=set()
    for it in items:
        n=it.get('gameIdentity')
        if n in canonical and n not in seen:
            new_items.append(it); seen.add(n)
    for name in canonical:
        if name not in seen:
            new_items.append({'gameIdentity':name}); seen.add(name)
    d['sidebarGames']=new_items
    for k in list(recent.keys()):
        if k not in canonical: recent.pop(k,None)
    recent[base_id]={'gameId':base_gid,'bundleName':bnd}
    recent[off_id]={'gameId':off_gid,'bundleName':bnd}
    scope=d.get('activeGameScope') or {}
    chosen=None
    for ident,gid in ((base_id,base_gid),(off_id,off_gid)):
        if scope.get('gameIdentity')==ident and scope.get('gameId')==gid:
            if game=='ww':
                if scope.get('bundleName') in LEVELS: chosen=dict(gameIdentity=ident,gameId=gid,bundleName=scope.get('bundleName'))
            else:
                chosen=dict(gameIdentity=ident,gameId=gid,bundleName='default')
    if chosen is None:
        chosen=dict(gameIdentity=base_id,gameId=base_gid,bundleName=bnd)
    d['activeGameScope']=chosen
    return raw if raw and decode(raw)==d else encode(d)

def update_cache_bili(raw,game,shared_dir):
    model,entries=cache(raw) if raw else ({},[])
    added=[]
    if game=='ww':
        managed={'10003','10004'}
        for res in ('10004','10003'):
            for lvl in ('HD','UHD','SD'):
                added.append({'resId':res,'bundleName':lvl,'installDirPath':str(shared_dir)})
    else:
        managed={'10011','10012'}
        for res in ('10011','10012'):
            added.append({'resId':res,'bundleName':'default','installDirPath':str(shared_dir)})
    keep=[e for e in entries if str(e.get('resId')) not in managed]
    new_entries=keep+added
    model['resources']=json.dumps(new_entries,ensure_ascii=False,separators=(',',':')) if isinstance(model.get('resources',''),str) else new_entries
    return encode(model)

def strip_cache_bili(raw,game):
    if raw is None: return None
    model,entries=cache(raw)
    off='10003' if game=='ww' else '10012'
    kept=[e for e in entries if str(e.get('resId'))!=off]
    if len(kept)==len(entries): return None
    model['resources']=json.dumps(kept,ensure_ascii=False,separators=(',',':')) if isinstance(model.get('resources',''),str) else kept
    return encode(model)

def build_adaptive_plan(game,game_dir,base_urls,add_official,installed):
    spec=ADAPTIVE_SPECS[game]
    urls=adaptive_official_urls(spec)
    return {
        'schema':3,'launcherRoot':str(P),'launcherVersion':ACTIVE_VERSION,'adaptive':True,'baseChannel':'bilibili',
        'features':{'wwBili':bool(game=='ww' and add_official),'pgrBili':bool(game=='pgr' and add_official)},
        'games':{
            game:{
                'title':spec['title'],'exe':spec['exe'],'dir':str(game_dir),'legacyDirs':[],
                'installed':bool(installed['installed']),'version':installed['version'],'bundles':list(installed['bundles'] or []),
                'biliEnabled':bool(add_official),'baseChannel':'bilibili',
                'identities':{'official':[spec['official_identity']] if add_official else [],'bilibili':[spec['base_identity']]},
                'gameIds':{'official':[spec['official_gid']] if add_official else [],'bilibili':[spec['base_gid']]},
                'processNames':spec['processNames'],'packFile':spec['packFile'],
                'configUrl':{'official':urls['configUrl'],'bilibili':base_urls.get('configUrl')},
                'backupUrl':{'official':urls['backUpConfigUrl'],'bilibili':base_urls.get('backUpConfigUrl')},
            },
        },
        'extras':[],
    }

def process_adaptive(p,paths,mode,game,add_official,game_dir_override=None):
    global P,ACTIVE_VERSION
    P=p.parent
    ACTIVE_VERSION=p.name
    spec=ADAPTIVE_SPECS[game]
    for path in (p,p/'Assets',p/'Assets/GameIcons',p.parent/'kr_game_cache',p.parent/'KuroBiliBackup',p.parent/'KuroBiliBackup'/p.name,p.parent/'KuroBiliBackup'/p.name/'dual'):
        check(not path.is_symlink() and not path.is_junction(), '请使用原始安装目录，不支持重定向的启动器内部目录。')
    folder=p.parent/'KuroBiliBackup'/p.name
    trial=folder/'dual-trial'
    store=folder/'dual'
    meta=store/'versions.json'
    record=readjson(meta) if meta.exists() else {}
    before=copy.deepcopy(record)
    def known(f,data):
        if data is None: return False
        h=sha(data)
        if h in record.get(f.name,[]): return True
        opts=[trial/(f.name+'.sha256')]
        if f==CONF: opts.append(folder/'applied.sha256')
        return any(x.is_file() and x.read_text().strip()==h for x in opts)
    backups=[]
    def save(f,d):
        if f.exists():
            check(f.read_bytes()==d,'备份与原件不符：'+str(f))
        else:
            backups.append((f,None,d))
    def original(f,current):
        backup=store/(f.name+'.original')
        if verified(p,f,current):
            if mode!='restore':save(backup,current)
            return current
        check(known(f,current),'发现非本脚本修改的文件：'+str(f))
        for bf in [backup,trial/(f.name+'.original'),folder/(f.name+'.original')]:
            data=contents(bf)
            if verified(p,f,data):
                if mode!='restore':save(backup,data)
                return data
        raise ValueError('找不到同版本原件：'+str(f))
    cfg=(p/CONF).read_bytes()
    web=(p/WEB).read_bytes()
    ui=contents(P/STATE)
    olddata=contents(P/DATA)
    newdata=olddata
    orig=original(CONF,cfg)
    origweb=original(WEB,web)
    orig_config=decode(orig)
    check(orig_config.get('feappMD5','').lower()==md5(origweb),'B 服启动器原版界面与配置不配套')
    check(str(orig_config.get('appId'))==spec['app_id'],'当前目录不是'+spec['app_label'])
    base=one(orig_config,spec['base_identity'],spec['base_gid'])
    check(base.get('serverCode')=='bilibili' and str(base.get('resId'))==spec['base_res'],'B 服启动器里的游戏条目已变化')
    base_urls={'configUrl':base.get('configUrl'),'backUpConfigUrl':base.get('backUpConfigUrl')}
    if game_dir_override:
        game_dir=resolve_game_dir(game,olddata,None,str(game_dir_override))['dir']
    else:
        game_dir=valid_game_dir(P/spec['default_dir']) or (P/spec['default_dir'])
    installed=installed_info(game_dir,game)
    shared_name=game_dir.name
    if game=='ww':
        bnd=installed['bundles'][0] if installed['installed'] and installed['bundles'] and installed['bundles'][0] in LEVELS else 'HD'
    else:
        bnd='default'
    plan=build_adaptive_plan(game,game_dir,base_urls,add_official,installed)
    if mode=='restore' or not add_official:
        newconfig,newweb=orig,origweb
        newui=layout_bili(ui,game,True,bnd)
        lastui=store/'ui-last.json'
        if lastui.exists() and ui and sha(ui)==readjson(lastui).get('after'):
            prev=readjson(lastui)['before']
            newui=layout_bili(base64.b64decode(prev),game,True,bnd) if prev else None
        cleaned=strip_cache_bili(olddata,game)
        if cleaned is not None: newdata=cleaned
    else:
        base_b=prepare_adaptive_base(base,game,shared_name)
        official=build_adaptive_official(base_b,game,shared_name)
        newcfg=copy.deepcopy(orig_config)
        replaced=False
        for idx,g in enumerate(newcfg['games']):
            if g.get('gameIdentity')==spec['base_identity'] and g.get('gameId')==spec['base_gid']:
                newcfg['games'][idx]=base_b; replaced=True; break
        check(replaced,'未找到 B 服启动器里的原游戏条目')
        newcfg['games'].append(official)
        newweb=frontend(origweb,adaptive=True)
        newcfg['feappMD5']=md5(newweb)
        newconfig=encode(newcfg)
        decoded=decode(newconfig)
        check(decoded['games'].pop()==official,'B 服启动器的官服入口校验失败')
        expected=copy.deepcopy(orig_config)
        for idx,g in enumerate(expected['games']):
            if g.get('gameIdentity')==spec['base_identity'] and g.get('gameId')==spec['base_gid']:
                expected['games'][idx]=base_b; break
        expected['feappMD5']=orig_config['feappMD5']; decoded['feappMD5']=orig_config['feappMD5']
        check(decoded==expected,'B 服启动器其他配置发生变化')
        newdata=update_cache_bili(olddata,game,game_dir)
        newui=layout_bili(ui,game,False,bnd)
        if newui is None: newui=ui
        if not (store/'platform_ui_state.bin.original').exists():
            prior=contents(trial/'platform_ui_state.bin.original') or ui
            if prior: save(store/'platform_ui_state.bin.original',prior)
        if newui!=ui:
            lastui=store/'ui-last.json'
            prev=json.dumps({'before':base64.b64encode(ui).decode() if ui else None,'after':sha(newui)}).encode()
            backups.append((lastui,contents(lastui),prev))
        if newdata!=olddata and olddata:
            save(store/('kr_game_temp.'+sha(olddata)[:16]+'.original'),olddata)
        for rel,data in [(WEB,newweb),(CONF,newconfig)]:
            hist=record.setdefault(rel.name,[])
            if sha(data) not in hist: hist.append(sha(data))
        if before!=record:
            backups.append((meta,contents(meta),json.dumps(record,indent=2).encode()))
    changes=[(p/WEB,web,newweb),(p/CONF,cfg,newconfig),(p.parent/STATE,ui,newui)]
    if newdata!=olddata:
        changes.append((P/DATA,olddata,newdata))
    def summary():
        print('启动器：'+spec['app_label']+'（'+str(P)+'）')
        print('  游戏目录：',game_dir,'（'+('已识别 '+str(installed['version']) if installed['installed'] else '未安装')+'）')
        if mode!='restore' and add_official:
            print('  入口：'+spec['name_b']+'（原有）+ '+spec['name_o']+'（新增，可与 B 服切换）')
        else:
            print('  入口：仅保留原有 '+spec['name_b'])
    if mode=='check':
        print('需要应用自适应配置。' if any(x!=y for _,x,y in changes) else '当前自适应配置已生效，无需改动。')
        print(('将添加官服切换：' if add_official else '将保持原样：')+spec['app_label'])
        summary()
        return
    if mode=='apply' and not any(x!=y for _,x,y in changes) and not backups:
        write_atomic(P/'KuroBiliBackup'/'channels'/'plan.json',json.dumps(plan,ensure_ascii=False,indent=1).encode('utf-8'))
        print('当前自适应配置已生效，无需改动。')
        summary()
        print('备份目录：',store)
        return
    ensure_closed()
    check(current(P)==p,'操作期间版本发生变化')
    check_path(P/DATA,olddata)
    check_path(P/STATE,ui)
    commit(backups+changes)
    if mode=='apply' and plan is not None:
        write_atomic(P/'KuroBiliBackup'/'channels'/'plan.json',json.dumps(plan,ensure_ascii=False,indent=1).encode('utf-8'))
    if mode=='restore' or not add_official:
        print('已还原 '+spec['app_label']+' 原样。')
    else:
        print('已为 '+spec['app_label']+' 添加官服切换入口。')
    summary()
    print('备份目录：',store)

if __name__=='__main__':
    try:
        args=json.loads(sys.stdin.readline())
        versions={Path(r):v for r,v in args['versions'].items()}
        p=current(Path(args['root']))
        check(p,'无法定位启动器版本目录，请重新检测。')
        manual=Path(args['manual']) if args.get('manual') else None
        check(args['mode'] in ('check','apply','restore'),'不支持的操作模式。')
        overrides=args.get('overrides') if isinstance(args.get('overrides'),dict) else {}
        adaptive=args.get('adaptive') if isinstance(args.get('adaptive'),dict) else {}
        ag=adaptive.get('game')
        if ag in ADAPTIVE_SPECS:
            process_adaptive(p,list(versions.keys()),args['mode'],ag,bool(adaptive.get('addOfficial')),adaptive.get('gameDir'))
        else:
            flags=args.get('features') if isinstance(args.get('features'),dict) else {}
            process(p,list(versions.keys()),args['mode'],manual,flags,overrides)
    except PermissionError as e:
        print('!access',flush=True)
        print('无权访问文件：'+str(e.filename or ''))
        sys.exit(3)
    except Exception as e:
        print(str(e))
        sys.exit(1)
