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

def resolve_game_dir(game, raw, manual):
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
    infos={d:installed_info(d,game) for d in cands}
    complete=[d for d in cands if infos[d]['installed']]
    if manual_dir is not None:
        chosen=manual_dir
    elif complete:
        official_default=valid_game_dir(defaults[0])
        def rank(d):
            return (vkey(infos[d]['version']), 1 if d==official_default else 0)
        chosen=max(complete,key=rank)
    else:
        chosen=valid_game_dir(defaults[0]) or defaults[0]
    legacy=[d for d in cands if d!=chosen and d.exists()]
    info=infos.get(chosen) or installed_info(chosen,game)
    return {'dir':chosen,'legacy':legacy,'installed':info['installed'],'version':info['version'],'bundles':info['bundles'],'manual':manual_dir==chosen}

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

def update_cache(raw, ww_dir, pgr_dir, extras=None):
    extras=extras or []
    if raw is None and not extras and ww_dir==valid_game_dir(P/WOFFICIAL) and pgr_dir==valid_game_dir(P/DEFAULT_CN):
        return None
    model,entries=cache(raw) if raw else ({},[])
    base_ids={'10003','10004','10011','10012'}
    def stale_extra(rid):
        return rid.isdigit() and int(rid)>=20001
    keep=[e for e in entries if str(e.get('resId')) not in base_ids and not stale_extra(str(e.get('resId','')))]
    added=[]
    for lvl in ('HD','UHD','SD'):
        added.append({'resId':'10003','bundleName':lvl,'installDirPath':str(ww_dir)})
    added.append({'resId':'10012','bundleName':'default','installDirPath':str(pgr_dir)})
    added.append({'resId':'10011','bundleName':'default','installDirPath':str(pgr_dir)})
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

def frontend(original):
    # 只编辑本机 WebView 的展示资源。网络内容仍从原客户端自带的渠道地址读取。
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
        check('harubili' not in code.lower() and 'akibili' not in code.lower() and '/src/assets/games/aki/game-icon.png' in code and '/src/assets/games/haru/game-icon.png' in code and
              'launcher-sidebar-game-item__icon' in style,'界面素材结构已变化')
        # 复用原版图标、徽标、默认背景；额外添加的客户端身份以 Aki/Haru 开头即可复用同一套素材。
        def icon(m):
            v=m.group(1)
            return '/src/assets/games/${'+v+'.startsWith("haru")?"haru":'+v+'.startsWith("aki")?"aki":'+v+'}/'
        code,n=re.subn(r'/src/assets/games/\$\{(\w+)\}/',icon,code)
        check(n==3,'内置图片定位逻辑变化')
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

def layout(raw,remove=False,level='HD',installed=None,extras=None):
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
        d['sidebarGames']=[i for i in items if i.get('gameIdentity') in keep]
        for k in list(recent.keys()):
            if k not in keep: recent.pop(k,None)
        scope=d.get('activeGameScope') or {}
        if scope.get('gameIdentity') not in keep or scope.get('gameId') not in ('G152','G148'):
            ident=str(scope.get('gameIdentity','')); gid=str(scope.get('gameId',''))
            if ident.lower().startswith('haru') or gid.startswith('G148'):
                d['activeGameScope']={'gameIdentity':'Haru','gameId':'G148','bundleName':'default'}
            else:
                last=(recent.get('Aki') or {}).get('bundleName')
                d['activeGameScope']=dict(gameIdentity='Aki',gameId='G152',bundleName=last if last in LEVELS else 'HD')
        return raw if raw and decode(raw)==d else encode(d)
    avail=[x for x in LEVELS if installed and x in installed]
    if not avail: avail=[level if level in LEVELS else 'HD']
    base_names=['Aki','Haru',IDENT,WAVE]
    extra_names=[e['identity'] for e in extras]
    canonical=base_names+extra_names
    check(len(set(x.lower() for x in canonical))==len(canonical),'额外客户端标识与已有入口冲突')
    fresh=not any(i.get('gameIdentity')==WAVE for i in items)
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
    recent[IDENT]={'gameId':GID,'bundleName':'default'}
    prior_aki=(recent.get('Aki') or {}).get('bundleName')
    pref=prior_aki if prior_aki in avail else avail[0]
    recent[WAVE]=dict(gameId=WID,bundleName=pref)
    for e in extras:
        av=[x for x in (e.get('avail') or [])]
        if not av: av=avail if e['game']=='ww' else ['default']
        prior=(recent.get(e['identity']) or {}).get('bundleName')
        bundle=prior if prior in av else av[0]
        recent[e['identity']]={'gameId':e['gameId'],'bundleName':bundle}
    scope=d.get('activeGameScope') or {}
    if fresh or not scope:
        d['activeGameScope']=dict(gameIdentity=WAVE,gameId=WID,bundleName=pref)
    elif scope.get('gameIdentity')==WAVE or scope.get('gameId')==WID:
        if scope.get('bundleName') not in avail:
            d['activeGameScope']=dict(gameIdentity=WAVE,gameId=WID,bundleName=pref)
    elif scope.get('gameIdentity') in extra_names:
        e=next(x for x in extras if x['identity']==scope.get('gameIdentity'))
        av=[x for x in (e.get('avail') or [])]
        if not av: av=avail if e['game']=='ww' else ['default']
        if scope.get('gameId')!=e['gameId'] or scope.get('bundleName') not in av:
            d['activeGameScope']=dict(gameIdentity=e['identity'],gameId=e['gameId'],bundleName=d['recentGames'][e['identity']]['bundleName'])
    cur=d.get('activeGameScope') or {}
    if cur.get('gameIdentity') not in canonical:
        d['activeGameScope']=dict(gameIdentity=WAVE,gameId=WID,bundleName=pref)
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

def build_plan(config,ww,pgr,entry,waveinfo,extras=None):
    aki=one(config,'Aki','G152'); haru=one(config,'Haru','G148')
    wave=wave_channel()
    return {
        'schema':2,
        'launcherRoot':str(P),
        'launcherVersion':ACTIVE_VERSION,
        'games':{
            'ww':{
                'title':'鸣潮','exe':WEXE,'dir':str(ww['dir']),
                'legacyDirs':[str(d) for d in ww['legacy']],
                'installed':bool(ww['installed']),'version':ww['version'],'bundles':list(ww['bundles'] or []),
                'identities':{'official':['Aki'],'bilibili':[WAVE]},
                'gameIds':{'official':['G152'],'bilibili':[WID]},
                'processNames':['Wuthering Waves','Client-Win64-Shipping'],
                'packFile':'common.json',
                'configUrl':{'official':aki['configUrl'],'bilibili':wave['configUrl']},
                'backupUrl':{'official':aki['backUpConfigUrl'],'bilibili':wave['backUpConfigUrl']},
            },
            'pgr':{
                'title':'战双帕弥什','exe':'PGR.exe','dir':str(pgr['dir']),
                'legacyDirs':[str(d) for d in pgr['legacy']],
                'installed':bool(pgr['installed']),'version':pgr['version'],'bundles':list(pgr['bundles'] or []),
                'identities':{'official':['Haru'],'bilibili':[IDENT]},
                'gameIds':{'official':['G148'],'bilibili':[GID]},
                'processNames':['PGR'],
                'packFile':'default.json',
                'configUrl':{'official':haru['configUrl'],'bilibili':entry['configUrl']},
                'backupUrl':{'official':haru['backUpConfigUrl'],'bilibili':entry['backUpConfigUrl']},
            },
        },
        'extras':extras or [],
    }

def process(p,paths,mode,manual=None):
    global P,ACTIVE_VERSION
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
    config=decode(orig)
    check(config['feappMD5'].lower()==md5(origweb),'原版界面与配置不配套')
    plan=None
    extras_plan=[]
    if mode=='restore':
        newconfig,newweb=orig,origweb
        newicon=None if known(ICON,ico) else ico
        wicon=None if known(WICON,waveico) else waveico
        newui=layout(ui,True)
        lastui=store/'ui-last.json'
        if lastui.exists() and ui and sha(ui)==readjson(lastui).get('after'):
            prev=readjson(lastui)['before']
            newui=layout(base64.b64decode(prev),True) if prev else None
    else:
        ww_manual=manual if manual and (manual/WEXE).is_file() else None
        pgr_manual=manual if manual and (manual/'PGR.exe').is_file() else None
        if manual is not None:
            check(ww_manual is not None or pgr_manual is not None,'请选择 Wuthering Waves.exe 或 PGR.exe。')
        ww=resolve_game_dir('ww',olddata,ww_manual)
        pgr=resolve_game_dir('pgr',olddata,pgr_manual)
        check(not overlaps(ww['dir'],pgr['dir']),'鸣潮与战双的游戏目录不能相同或相互包含。')
        # 额外客户端：独立目录、固定渠道，保留各自的画面设置文件
        extras_raw=load_extras()
        layout_extras=[]; seen_ident=set(); seen_gid=set(); seen_rid=set(); seen_dirs=[]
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
        wave,wicon=wave_entry(config,paths,ww['dir'].name)
        check(waveico is None or known(WICON,waveico) or waveico==wicon,'已有未识别的鸣潮 B 服图标')
        entry,newicon=source_for(config,paths,ico,pgr['dir'].name)
        if not newicon:
            relative=Path('Assets/GameIcons/haru.ico')
            newicon=(p/relative).read_bytes()
            check(verified(p,relative,newicon),'原版战双图标校验不符')
        # 两个渠道的游戏程序共用本地资料，禁止卸载器清理另一服的截图和个人文件。
        one(config,'Haru','G148')['gameProfilePath']=''
        extras_built=extra_entries(config,wave,entry,extras_raw)
        config['games'].extend([entry,wave]+extras_built)
        newweb=frontend(origweb)
        config['feappMD5']=md5(newweb)
        newconfig=encode(config)
        decoded=decode(newconfig)
        for ex_built in reversed(extras_built):
            check(decoded['games'].pop()==ex_built,'额外客户端条目校验失败')
        check(decoded['games'].pop()==wave and decoded['games'].pop()==entry,'B 服条目校验失败')
        decoded['feappMD5']=decode(orig)['feappMD5']
        expected=decode(orig)
        one(expected,'Haru','G148')['gameProfilePath']=''
        check(decoded==expected,'其他游戏配置发生变化')
        newdata=update_cache(olddata,ww['dir'],pgr['dir'],extras_plan)
        if newdata is None: newdata=olddata
        newui=layout(ui,level=(ww['bundles'][0] if ww['bundles'] else 'HD'),installed=ww['bundles'],extras=layout_extras)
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
            hist=record.setdefault(rel.name,[])
            if sha(data) not in hist: hist.append(sha(data))
        if before!=record:
            backups.append((meta,contents(meta),json.dumps(record,indent=2).encode()))
        plan=build_plan(config,ww,pgr,entry,wave,extras_plan)
    changes=[(p/WICON,waveico,wicon),(p/ICON,ico,newicon),(p/WEB,web,newweb),(p/CONF,cfg,newconfig),(p.parent/STATE,ui,newui)]
    if newdata!=olddata:
        changes.append((P/DATA,olddata,newdata))
    def summary():
        print('共享包体目录：')
        print('  鸣潮：',ww['dir'],'（'+('已识别 '+str(ww['version']) if ww['installed'] else '未安装')+'）')
        print('  战双：',pgr['dir'],'（'+('已识别 '+str(pgr['version']) if pgr['installed'] else '未安装')+'）')
        for ex in extras_plan:
            print('  额外：',ex['name'],'（'+('官服' if ex['channel']=='official' else 'B 服')+'，'+('已识别 '+str(ex['version']) if ex['installed'] else '未安装')+'）：',ex['dir'])
    if mode=='check':
        print('需要应用双服配置。' if any(x!=y for _,x,y in changes) else '双服配置已就绪。')
        summary()
        return
    if mode=='apply' and not any(x!=y for _,x,y in changes) and not backups:
        write_atomic(P/'KuroBiliBackup'/'channels'/'plan.json',json.dumps(plan,ensure_ascii=False,indent=1).encode('utf-8'))
        print('双服配置已就绪。')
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
        print('已确认双服配置：鸣潮官服、战双官服、战双 B 服、鸣潮 B 服（共用游戏目录）。')
        summary()
    print('备份目录：',store)


if __name__=='__main__':
    try:
        args=json.loads(sys.stdin.readline())
        versions={Path(r):v for r,v in args['versions'].items()}
        p=current(Path(args['root']))
        check(p,'未找到当前版本的启动器。')
        manual=Path(args['manual']) if args.get('manual') else None
        check(args['mode'] in ('check','apply','restore'),'未知模式')
        process(p,list(versions.keys()),args['mode'],manual)
    except PermissionError as e:
        print('!access',flush=True)
        print('没有写入权限：',e.filename)
        sys.exit(3)
    except Exception as e:
        print(str(e))
        sys.exit(1)
